#nullable enable
using System;
using System.Collections.Generic;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace FreshRoot;

// The guild keeps its gates, while each character owns one shared admission ledger.
// A quit, a change of guild or a different layout never refunds an admission.
internal sealed record GuildEntryLedger(int Day,int Week,int Daily,int Weekly,Guid Ticket,uint Dungeon,bool Paid)
{
    internal static GuildEntryLedger At(GuildMember? member,DateTimeOffset now)
    {
        var (day,week,_) = GuildCN.Period(now);
        var r=member?.Entries ?? new GuildEntryLedger(day,week,0,0,Guid.Empty,0,false);
        return r with {Day=Math.Max(day,r.Day),Week=Math.Max(week,r.Week),
            Daily=r.Day<day?0:r.Daily,Weekly=r.Week<week?0:r.Weekly};
    }
    internal bool Valid(DateTimeOffset now)
    {
        var (day,week,_)=GuildCN.Period(now);
        return Day==day && Week==week && Daily is >=0 and <=3 && Weekly is >=0 and <=6;
    }
}
internal sealed record GuildPurification(Dictionary<uint,int> Cleared,Dictionary<uint,int> Solo,
    Dictionary<uint,int>? ScrollUses=null)
{
    internal static GuildPurification Empty()=>new([],[]);
    internal GuildPurification Win(uint dungeon,bool solo)
    {
        var wins=new Dictionary<uint,int>(Cleared);
        var alone=new Dictionary<uint,int>(Solo);
        wins[dungeon]=checked(wins.GetValueOrDefault(dungeon)+1);
        if(solo)alone[dungeon]=checked(alone.GetValueOrDefault(dungeon)+1);
        return this with {Cleared=wins,Solo=alone};
    }
    internal GuildPurification AddScroll(uint dungeon)
    {
        var used=new Dictionary<uint,int>(ScrollUses??[]);
        used[dungeon]=checked(used.GetValueOrDefault(dungeon)+1);
        return this with {ScrollUses=used};
    }
}
internal sealed record GuildDungeonVisit(int Character,int Guild,Guid Ticket,SirocoQuestChain.Layout Route)
{
    // 首领房已核实、但击杀包仍在发送的怪物。此刻断线时补记，不能丢掉最后一击。
    internal uint? PendingBossRoomActor { get; set; }
    internal bool Matches(GameSession s) => s.Selected is {} row && row.Id==Character &&
        row.AccountId==s.Account && s.GuildVisit==this && s.Phase=="Dungeon" && !s.PlayerDead &&
        s.DungeonId==Route.Dungeon && s.ActiveDungeonRoute==Route &&
        Route.Rooms.Any(r=>r.Id==s.MapId) && s.SpecialRunKind==0 && s.SpecialRunPartyId==0;
}
internal static partial class GuildCN
{
    // 0_2way6dungeon.etc. N731 reports gauge increments, not a percentage.
    // A scroll adds to the displayed gauge after any solo correction. It is never a win.
    internal sealed record Gate(uint Id,int Increment,int Required,int Contribution,params uint[] Parents)
    {
        internal int Need => (100*Required+Increment-1)/Increment;
    }
    internal static readonly Gate[] Gates = [
        new(8500,150,50,60), new(8504,75,50,80,8500), new(8507,50,50,100,8500),
        new(8505,50,50,100,8504), new(8503,75,50,80,8507), new(8508,30,100,150,8503,8505)
    ];
    static partial void SoloPurification(Gate gate,int soloWins,ref int effective);
    internal static int Gauge(GuildGroup? group,Gate gate)
    {
        if(group?.Purity is not {} purity)return 0;
        int n=purity.Cleared.GetValueOrDefault(gate.Id);
        if(n>0)SoloPurification(gate,purity.Solo.GetValueOrDefault(gate.Id),ref n);
        int extra=purity.ScrollUses?.GetValueOrDefault(gate.Id)??0;
        // N731 is also the client-side gate check. Keep the last step for an actual
        // clear on each prerequisite, including both parents of the final dungeon.
        int limit=n==0 && Gates.Any(g=>g.Parents.Contains(gate.Id))
            ? gate.Need-1 : (10000+gate.Increment-1)/gate.Increment;
        return (int)Math.Clamp((long)n+extra,0,limit);
    }
    internal static bool Open(GuildGroup group,uint dungeon)
    {
        var selected=Gates.FirstOrDefault(g=>g.Id==dungeon);
        return selected!=null && selected.Parents.All(id=>{
            var gate=Gates.Single(g=>g.Id==id);
            return Gauge(group,gate)>=gate.Need;
        });
    }
}
public static partial class Packets
{
    internal static byte[] GuildDungeonProgress(GuildGroup? group)
    {
        var bytes=new byte[17+8*GuildCN.Gates.Length];
        bytes[0]=group!=null?(byte)1:(byte)0;
        // CN100 loads style zero and reads three reserved words before the array.
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(13),GuildCN.Gates.Length);
        int offset=17;
        foreach(var gate in GuildCN.Gates)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset),gate.Id);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset+4),GuildCN.Gauge(group,gate));
            offset+=8;
        }
        return bytes;
    }
}

public sealed partial class CharStore
{
    internal GuildEntryLedger? GuildAttempts(CharRow row,DateTimeOffset now)
    {
        lock(_gate)
        {
            if(_file.Guilds is not {} book || !book.People.TryGetValue(row.Id,out var person) ||
                !book.Groups.ContainsKey(person.Guild) ||
                !_file.Characters.Any(c=>c.Id==row.Id && c.AccountId==row.AccountId))return null;
            return GuildEntryLedger.At(person,now);
        }
    }
    private bool CommitGuildVisit(CharRow before,CharRow after,GuildBook change,DateTimeOffset now,int points=0)
    {
        int index=_file.Characters.FindIndex(c=>c.Id==before.Id && c.AccountId==before.AccountId);
        if(PostgresUp || index<0 || _file.Characters[index]!=before)return false;
        var next=_file.StageRoster();
        next.Guilds=change;
        next.Characters[index]=after;
        StageGuildContribution(next,after,now,points);
        try { SaveFile(next);return true; }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) {return false;}
    }
    internal CharRow? EnterGuildDungeon(CharRow row,GuildDungeonVisit visit,DateTimeOffset now)
    {
        lock(_gate)
        {
            uint dungeon=visit.Route.Dungeon;
            if(visit.Ticket==Guid.Empty || row.Id!=visit.Character || row.Level<50 ||
                _file.Guilds is not {} old || !old.People.TryGetValue(row.Id,out var member) ||
                member.Guild!=visit.Guild || !old.Groups.TryGetValue(visit.Guild,out var group) ||
                !GuildCN.Open(group,dungeon))return null;
            var counts=GuildEntryLedger.At(member,now);
            if(!counts.Valid(now) || counts.Daily>=3 || counts.Weekly>=6 || counts.Ticket==visit.Ticket)return null;
            var updated=counts with {Daily=counts.Daily+1,Weekly=counts.Weekly+1,
                Ticket=visit.Ticket,Dungeon=dungeon,Paid=false};
            var change=old.Copy();
            change.People[row.Id]=member with {Entries=updated};
            return CommitGuildVisit(row,row,change,now)?row:null;
        }
    }
    internal GuildReply? ClearGuildDungeon(GameSession s,DateTimeOffset now)
    {
        lock(_gate)
        {
            if(s.Selected is not {} row || s.GuildVisit is not {} visit || !visit.Matches(s) ||
                !s.SettlementStarted || !GuildDungeonCN.Won(s) ||
                _file.Guilds is not {} old || !old.People.TryGetValue(row.Id,out var saved) ||
                saved.Guild!=visit.Guild || !old.Groups.TryGetValue(visit.Guild,out var group) ||
                saved.Entries is not {} entry || entry.Dungeon!=s.DungeonId || entry.Ticket!=visit.Ticket ||
                !_file.Characters.Any(c=>c.Id==row.Id && c.AccountId==row.AccountId && c==row))return null;
            if(entry.Paid)return new(true,"",row);
            // guildranking.etc [guild member ranking factor]/[guild dungeon clear].
            // Do not add the old gauge bracket amount to weekly member points.
            int points=GuildCN.Gates.Single(g=>g.Id==entry.Dungeon).Contribution;
            const int pouch=490011649;
            var counts=GuildEntryLedger.At(saved,now);
            if(!counts.Valid(now))return null;
            var member=GuildCN.Roll(saved,now);
            var reward=GuildGive(row,pouch,1,out int slot,out long total);
            bool mailed=reward==null;
            if(mailed)
            {
                var state=JsonNode.Parse(row.StateJson)!.AsObject();
                if((state[WeeklyMailQueue]??=new JsonObject()) is not JsonObject queue)return null;
                queue.Add(visit.Ticket.ToString("N"),JsonSerializer.SerializeToNode(new Dictionary<int,int>{{pouch,1}}));
                reward=row with {StateJson=state.ToJsonString()};
            }
            var book=old.Copy();
            book.People[row.Id]=GuildCN.Earn(member with {Entries=counts with {Paid=true},
                LastClear=Math.Max(member.LastClear,s.DungeonEnteredAt.UtcTicks)},points);
            var next=(group.Purity??GuildPurification.Empty()).Win(entry.Dungeon,s.PartyId==0);
            book.Groups[group.Id]=group with {Purity=next};
            if(!CommitGuildVisit(row,reward!,book,now,points))return null;
            bool opened=GuildCN.Gates.Any(g=>!GuildCN.Open(group,g.Id) && GuildCN.Open(book.Groups[group.Id],g.Id));
            string text=$"公会地下城通关，贡献度 +{points}，获得公会守护珠礼袋 1 个。"+
                (mailed?"背包已满，请查收邮件。":"")+(opened?"新的公会地下城已开放。":"");
            return new(true,text,reward!,slot,total,pouch,1);
        }
    }
}
public sealed partial class GameServer
{
    private static bool AtGuildGate(GameSession s) => s.Phase=="Town" && s.Town==8 && s.Area==2;
    private async Task GuildDungeonInfoAsync(Stream stream,GameSession s,bool refresh=false)
    {
        if(!CurrentPlayer(s) || s.Selected is not {} row)return;
        var now=DateTimeOffset.UtcNow;
        var guild=_store.GuildFor(row,now);
        await SendAsync(stream,s,0,731,Packets.GuildDungeonProgress(guild?.Group),"guild-purity731");
        var ledger=GuildEntryLedger.At(guild?.Self,now);
        foreach(var gate in GuildCN.Gates)
        {
            byte[] remain=new byte[6];
            BinaryPrimitives.WriteUInt32LittleEndian(remain,gate.Id);
            if(guild!=null && ledger.Valid(now))
            {
                remain[4]=(byte)(3-ledger.Daily);
                remain[5]=(byte)(6-ledger.Weekly);
            }
            await SendAsync(stream,s,0,537,remain,"guild-remaining537");
        }
        if(refresh)await SendAsync(stream,s,0,707,Array.Empty<byte>(),"guild-weekly707");
        // 8508 的两处机关分别在 (0,1) 和 (2,3)。只在本次选图扣次后提示一次。
        if(refresh && s.Phase=="DungeonSelect" && s.PartyId==0 && s.DungeonId==8508 &&
            s.GuildVisit is {} visit && visit.Character==row.Id && visit.Ticket==ledger.Ticket && !ledger.Paid)
            await ActivityTextAsync(stream,s,"永恒殿堂 · 单人可依次前往左上、右下两间岔路房，分别消灭守卫、破坏符文，再回到上方进入领主房间。");
    }
    private string GuildGateReason(GameSession s,uint dungeon,out GuildDungeonVisit? visit)
    {
        visit=null;
        if(!CurrentPlayer(s) || !AtGuildGate(s) || s.Selected is not {} row ||
            s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0 || IsAnyRaidChannel(s))
            return "请从公会大厅前往公会地下城入口。";
        if(row.Level<50)return "角色达到 50 级后可以进入公会地下城。";
        var now=DateTimeOffset.UtcNow;
        if(_store.GuildFor(row,now) is not {} view)return "请先加入公会。";
        if(!GuildCN.Open(view.Group,dungeon))return dungeon==8508
            ?"请分别通关两条分支的前置地下城，再进入最终区域。":"请先完成前置公会地下城的净化。";
        var counts=GuildEntryLedger.At(view.Self,now);
        if(!counts.Valid(now))return "请核对本机日期。";
        if(counts.Weekly>=6)return "本周已进入公会地下城 6 次。";
        if(counts.Daily>=3)return "今天已进入公会地下城 3 次。";
        if(GuildDungeonCN.Pick(dungeon,Random.Shared) is not {} route)return "当前公会地图资料不可用。";
        visit=new(row.Id,view.Group.Id,Guid.NewGuid(),route);
        return "";
    }
    private bool GuildDungeonWon(GameSession s) =>
        s.PartyId==0 && CurrentPlayer(s) && s.GuildVisit is {} visit && visit.Matches(s) && GuildDungeonCN.Won(s);

    // 断线离场时没有连接可写，只保存通关、贡献和礼袋。背包满时走原有的邮件补发。
    private void PreserveGuildClearOnClose(GameSession s)
    {
        if(s.SettlementPublished || s.PartyId!=0 || !CurrentPlayer(s) || s.GuildVisit is not {} visit ||
            !visit.Matches(s) || s.MapId!=visit.Route.Boss)return;
        if(visit.PendingBossRoomActor is {} last)
        {
            if(!s.KilledByMap.TryGetValue(s.MapId,out var dead))s.KilledByMap[s.MapId]=dead=new();
            dead.Add(last);
        }
        int count=Packets.RoomMonsterCount(s.MapId);
        if(!GuildDungeonWon(s) || count<=0 || !s.KilledByMap.TryGetValue(s.MapId,out var killed) ||
            Packets.ClearedEnemyCount(s.MapId,killed)<count)return;
        s.SettlementStarted=true;
        var result=_store.ClearGuildDungeon(s,DateTimeOffset.UtcNow);
        if(result==null)_log.Write($"guild-clear-close-pending char={s.Selected?.Id} dungeon={s.DungeonId}");
        else if(result.Row!=s.Selected)ApplyTicketRow(s,result.Row);
    }

    private async Task<bool> FinishGuildDungeonAsync(Stream stream,GameSession s)
    {
        if(s.Selected is not {} row || _store.ClearGuildDungeon(s,DateTimeOffset.UtcNow) is not {} result)return false;
        if(result.Reward>0)
        {
            await GuildInventoryAsync(stream,s,row,result);
            if(result.Row.StateJson.Contains(CharStore.WeeklyMailQueue,StringComparison.Ordinal))
                await FlushAdventureQueueAsync(s,CharStore.WeeklyMailQueue);
            if(_store.GuildFor(s.Selected,DateTimeOffset.UtcNow) is {} view)
                await GuildShowAsync(stream,s,view);
            await GuildDungeonInfoAsync(stream,s,true);
            await ActivityFeedbackAsync(stream,s,result.Message);
        }
        return true;
    }
}
