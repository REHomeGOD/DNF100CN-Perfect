#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// 外傳、成就、主線等「批次任務完成券」。一張券完成目前等級內符合種類的任務，
// 不發任務獎勵。轉職、覺醒、陣營與互斥分支仍由玩家自行選擇。
internal static class QuestTicketsCN
{
    [Flags] internal enum Kinds { Side = 1, Achievement = 2, Main = 4, Normal = 8 }
    internal sealed record Rule(Kinds Types,int Min,int Max,int QuestMin,int QuestMax,uint Jobs);
    internal sealed record LevelRule(int Min,int Max,uint Jobs,int Branch,int[] Weights);

    private static readonly Dictionary<long,Rule> Rules = TicketTablesCN.Batch
        .SelectMany(r => r.Items.Select(i => (i,new Rule((Kinds)r.Kinds,r.Min,r.Max,r.QuestMin,r.QuestMax,r.Jobs))))
        .ToDictionary(x => x.i,x => x.Item2);
    private static readonly Dictionary<long,LevelRule> Levels = TicketTablesCN.Level
        .SelectMany(r => r.Items.Select(i => (i,new LevelRule(r.Min,r.Max,r.Jobs,r.Branch,r.Weights))))
        .ToDictionary(x => x.i,x => x.Item2);

    internal static Rule? Find(long item) => Rules.GetValueOrDefault(item);
    // 冒險團商店的券另有期限與冷卻，仍走原本的流程。
    internal static LevelRule? Level(long item) =>
        AdventureRules.Product(item) != null ? null : Levels.GetValueOrDefault(item);

    // 隨機升級券：依 PVF 權重抽一次。固定券沒有權重，永遠是 1 級。
    internal static int Roll(LevelRule rule)
    {
        int total=0;
        for (int i=1;i<rule.Weights.Length;i+=2) total+=rule.Weights[i];
        if (total<=0) return 1;
        int pick=Random.Shared.Next(total);
        for (int i=0;i+1<rule.Weights.Length;i+=2)
            if ((pick-=rule.Weights[i+1])<0) return rule.Weights[i];
        return 1;
    }

    internal static string Label(Kinds types) => string.Join("、",new[]
    {
        (Kinds.Main,"主线"),(Kinds.Achievement,"成就"),(Kinds.Normal,"普通"),(Kinds.Side,"外传")
    }.Where(x => (types&x.Item1)!=0).Select(x => x.Item2));
}

public static partial class QuestCatalog
{
    private static QuestTicketsCN.Kinds TicketKind(Quest q)
    {
        var top=q;
        if (q.Grade=="`[sub]`" && (!ById.Value.TryGetValue(EpicQuests.ParentOf(q.Id),out top!) || top==null)) return 0;
        return top.Grade switch
        {
            "`[epic]`" => QuestTicketsCN.Kinds.Main,
            "`[achievement]`" => QuestTicketsCN.Kinds.Achievement,
            "`[common unique]`" => QuestTicketsCN.Kinds.Normal,
            "`[side]`" or "`[episode]`" => QuestTicketsCN.Kinds.Side,
            _ => 0
        };
    }
    internal static uint[] TicketQuests(CharRow row,ActivityControl switches,QuestTicketsCN.Rule rule) =>
        Preview(row,switches,scope:q => (TicketKind(q)&rule.Types)!=0 &&
            q.Min>=rule.QuestMin && q.Min<=rule.QuestMax && q.Event==0 && !q.EventOnly && ProtectedQuests.Reason(q.Id)==null).Ids;
}

public sealed partial class CharStore
{
    // 扣券與任務狀態一次寫入。沒有可完成的任務時回傳 null，不扣券。
    internal (CharRow Row,int Count)? UseQuestTicket(CharRow row,ushort slot,long item)
    {
        var started=DateTimeOffset.UtcNow;
        if (QuestTicketsCN.Find(item) is not {} rule || row.Level<rule.Min || row.Level>rule.Max ||
            !CompletionTickets.JobAllowed(rule.Jobs,row.Job) || !AllowedBagPosition(row,item,slot) ||
            LockedInBag(row,slot)) return null;
        var staged=PrepareBagRemoval(row,[(0u,slot,item,1L)],out var inv);
        if (staged==null || WriteDebitedInventory(row,staged,inv,started) is not {} debited) return null;
        var paid=DatedQuests(row with {StateJson=debited});
        var ids=QuestCatalog.TicketQuests(paid,ActivitySwitches,rule);
        if (ids.Length==0) return null;
        string state=LevelQuestState(paid,ids).ToJsonString();
        // 主線跳過時補齊後續任務仍要交付的劇情道具，否則之後會卡關。
        var done=GetCompletedQuests(paid with {StateJson=state}).ToHashSet();
        var carry=LevelStory.CarryForward(paid,done,ids.ToHashSet());
        if (carry.Count>0 && !AddQuestItems(paid,GetInventory(paid),carry,ref state)) return null;
        return CommitCharacterState(row,state) is {} next ? (next,ids.Length) : null;
    }
}

public sealed partial class GameServer
{
    // op44 與 op507 都可能送到這裡；依格子裡實際的道具決定效果，並回傳客戶端原本的動作編號。
    private async Task<bool> UseQuestTicketAsync(Stream stream,GameSession s,ushort slot,long item,
        ushort command,uint action,byte list=0)
    {
        if (QuestTicketsCN.Find(item) is not {} rule) return false;
        var before=s.Selected;
        bool early=(DateTimeOffset.UtcNow-s.LastTicketUse).TotalMilliseconds<1000;
        var used=!early && before!=null && CurrentPlayer(s) && s.Phase=="Town"
            ? _store.UseQuestTicket(before,slot,item) : null;
        if (used==null || before==null)
        {
            if (command==507) await SendTicket507FailAsync(stream,s,slot,action);
            else await SendAsync(stream,s,1,44,Packets.Fail(20),"quest-ticket-rejected44");
            _log.Write($"DIAG quest-ticket-refused char={before?.Id} item={item} op={command} action={action} level={before?.Level}");
            if (!early && before!=null && CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,
                s.Phase!="Town" ? "任务完成券 · 请回到城镇使用，券已保留。" :
                before.Level<rule.Min ? $"任务完成券 · 需要 {rule.Min} 级，当前 {before.Level} 级，券已保留。" :
                before.Level>rule.Max ? $"任务完成券 · 仅限 {rule.Max} 级以下使用，当前 {before.Level} 级，券已保留。" :
                !CompletionTickets.JobAllowed(rule.Jobs,before.Job) ? "任务完成券 · 当前职业不能使用这张券，券已保留。" :
                rule.Types==QuestTicketsCN.Kinds.Achievement ? "任务完成券 · 本版的成就任务只有觉醒任务，请改用一觉、二觉或三觉任务完成券，券已保留。" :
                $"任务完成券 · 当前没有可自动完成的{QuestTicketsCN.Label(rule.Types)}任务，或道具已锁定、背包已满，券已保留。");
            return true;
        }
        var row=used.Value.Row;
        ApplyTicketRow(s,row);
        s.LastTicketUse=DateTimeOffset.UtcNow;
        var ack=new List<byte>{1};
        Wire.PutU16(ack,slot);
        ack.Add(list);
        Wire.PutU32(ack,action);
        if (command==44) Wire.PutU32(ack,(uint)item);
        await SendAsync(stream,s,1,command,ack.ToArray(),"quest-ticket");
        await SendQuestInventoryChangesAsync(stream,s,before,row);
        await ProjectCompletionTicketsAsync(stream,s,Array.Empty<uint>());
        _log.Write($"DIAG quest-ticket-ok char={row.Id} job={row.Job} item={item} op={command} action={action} quests={used.Value.Count}");
        await ActivityFeedbackAsync(stream,s,$"任务完成券 · 已完成 {used.Value.Count} 个{QuestTicketsCN.Label(rule.Types)}任务。");
        return true;
    }

    // 對應任務已移除，或需要專用視窗的券：說明原因，不扣道具。
    private async Task<bool> RefuseKeptTicketAsync(Stream stream,GameSession s,ushort slot,long item,
        ushort command,uint action)
    {
        if (!CompletionTickets.Kept(item)) return false;
        if (command==507) await SendTicket507FailAsync(stream,s,slot,action);
        else await SendAsync(stream,s,1,44,Packets.Fail(20),"kept-ticket44");
        _log.Write($"DIAG kept-ticket char={s.Selected?.Id} item={item} op={command} action={action}");
        await ActivityFeedbackAsync(stream,s,"这张券对应的任务在当前版本不存在或未开放，券已保留。");
        return true;
    }
}
