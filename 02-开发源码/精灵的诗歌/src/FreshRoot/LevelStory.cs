using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class LevelStory
{
    // CN100 proximity around the target NPC includes 40 extra units
    // on each axis. Floor rectangles have their own edge convention.
    // new_westcoast.twn 的 6352 阶段沿用旧街道。12151 起改为联盟军营地，
    // 罗杰、诺顿、奥菲利亚和卡坤随地图搬迁。95 级港口副本区仍有后两人。
    internal static bool WestCoastContact(GameSession s, int npc)
    {
        if (s.Town != 40 || s.Selected == null) return false;
        var done = QuestCatalog.EffectiveCompleted(s.Selected);
        bool camp = done.Contains(12151u) || done.Contains(12301u) || done.Contains(12312u);
        return npc switch
        {
            29 => s.Area == (camp ? 0u : 3u),
            13 => s.Area == (camp ? 1u : 3u),
            11 or 19 => s.Area == (camp ? 4u : 1u) || (s.Area == 6 && s.Selected.Level >= 95),
            _ => false
        };
    }

    // 客户端从不单独交付分步任务：目标达成后直接回报主任务。
    // 因此主任务的每个分步都由服务器结案。通关地图的分步由房间记录完成，
    // 3473 的碎片与 3458 一起交付，两者不走这里。
    internal static bool ParentStep(uint id) => EventStep(id) ||
        (id != 3473 && EpicQuests.NeedsAllSteps(EpicQuests.ParentOf(id)) && !EpicQuests.IsMapStep(id));

    private const int NpcPadding = 40;
    internal static bool AtDestination(GameSession s, uint quest) =>
        (quest != 3162 || WestCoastContact(s, 13)) &&
        Destinations.Any(d => d.Quest == quest && d.Town == s.Town && d.Area == s.Area
            && Math.Abs((int)s.X - d.X) <= d.XRange + NpcPadding
            && Math.Abs((int)s.Y - d.Y) <= d.YRange + NpcPadding);

    // The past-quest button skips rewards. Keep only the quest-only tokens
    // still owed to a later step. Never issue ordinary gear, gold or XP here.
    internal static List<(long Item, long Count)> CarryForward(CharRow row,
        HashSet<uint> after, HashSet<uint> skipped)
    {
        var result = new List<(long,long)>();
        var bag = CharStore.GetInventory(row);
        foreach (var token in Transfers.GroupBy(x=>x.Item))
        {
            int earned = token.Where(x => skipped.Contains(x.Quest)).Sum(x => x.Amount);
            if (earned <= 0) continue;
            int due = token.Where(x=>after.Contains(x.Quest)).Sum(x=>x.Amount);
            long held = bag.Where(i=>i.ItemId==token.Key).Sum(i=>i.Count);
            long add = Math.Min(earned,due-held);
            if (add > 0) result.Add((token.Key,add));
        }
        // 12121 unlocks the permanent boarding item. 12122 and subsequent
        // access to the airship both rely on it. Skipping cannot give a second.
        if (skipped.Contains(12121u) && !bag.Any(i=>i.ItemId==CharStore.AirshipItem))
            result.Add((CharStore.AirshipItem,1));
        return result;
    }

    // 已接劇情代幣任務的補齊量:代幣只由前置任務獎勵發放、無怪物
    // 掉落來源(3473毀滅紀碎片10164800需3,來源3449/3456/3460/3472
    // 共5)。前置被GM一鍵完成、跳過或碎片遺失時持有量不足便永久
    // 卡關。依已完成任務的淨應得(Transfers正負合計)補到本步需求,
    // 上限=應得-持有,不超發;任務完成後不再補,後續步驟(3509需10)
    // 各自再依當時應得補差額。正常持有足夠時回空清單。
    internal static List<(long Item, long Count)> TopUpGrants(CharRow row)
    {
        var grants = new Dictionary<long,long>();
        if (row == null) return new();
        var done = CharStore.GetCompletedQuests(row).ToHashSet();
        foreach (uint quest in CharStore.GetAcceptedQuests(row))
        {
            if (done.Contains(quest)) continue;
            int[] req = NpcQuests.Handles(quest) ? NpcQuests.Items(quest)
                : QuestCollectionDrops.Get(quest)?.Requirements;
            if (req == null) continue;
            for (int i = 0; i + 1 < req.Length; i += 2)
            {
                long item = req[i], need = req[i+1];
                if (!Transfers.Any(t => t.Item == item)) continue;
                long earned = Transfers.Where(t => t.Item == item && done.Contains(t.Quest))
                    .Sum(t => (long)t.Amount);
                long held = QuestCollectionDrops.Held(row, item);
                long grant = Math.Min(need - held, earned - held);
                if (grant > 0)
                    grants[item] = Math.Max(grants.GetValueOrDefault(item), grant);
            }
        }
        return grants.Select(g => (g.Key, g.Value)).ToList();
    }
}

public sealed partial class CharStore
{
    // 補齊已接劇情代幣任務應得未得的代幣。無欠額回原row;背包放不下
    // 或落盤失敗也回原row,下次進城/接取/交付時再試,不擋主流程。
    public CharRow TopUpStoryTokens(CharRow row)
    {
        if (row == null) return row;
        var grants = LevelStory.TopUpGrants(row);
        if (grants.Count == 0) return row;
        string state = row.StateJson;
        if (!AddQuestItems(row, GetInventory(row), grants, ref state)) return row;
        return CommitCharacterState(row, state) ?? row;
    }
}

public sealed partial class GameServer
{
    // 進城/接取/會面/交付前補齊劇情代幣(見LevelStory.TopUpGrants),
    // 讓已卡住的角色不用GM介入即可繼續;有補發才下發背包變化。
    private async Task TopUpStoryTokensAsync(Stream stream, GameSession s)
    {
        if (s.Selected == null || !CurrentPlayer(s)) return;
        var before = s.Selected;
        var row = _store.TopUpStoryTokens(before);
        if (row == null || ReferenceEquals(row, before) || row.StateJson == before.StateJson) return;
        ApplyTicketRow(s, row);
        await SendQuestInventoryChangesAsync(stream, s, before, row);
        _log.Write($"DIAG story-token-topup id={row.Id} active=[{string.Join(",", s.AcceptedQuests)}]");
    }

    // Retry one already-earned child when the player revisits its parent.
    // Do not synthesize conversations, quest materials, cinematics or kills.
    private async Task<bool> ResumeStoryEventAsync(Stream stream,GameSession s,uint parent,bool refresh=true)
    {
        if (s.Phase!="Town" || !CurrentPlayer(s) || !s.AcceptedQuests.Contains(parent) ||
            !EpicQuests.NeedsAllSteps(parent) || s.Selected is not {} row) return false;
        var done=CharStore.GetCompletedQuests(row);
        uint step=EpicQuests.NextStep(parent,done);
        if (!LevelStory.ParentStep(step) || EpicQuests.ParentOf(step)!=parent ||
            !s.AcceptedQuests.Contains(step) || done.Contains(parent) ||
            !QuestCatalog.CharacterEligible(row,parent) || !QuestCatalog.RequirementsMet(row,parent) ||
            !QuestCatalog.CharacterEligible(row,step) || CharStore.QuestRemaining(row,step)!=0)
            return false;
        if (!await FinishStoryEventAsync(stream,s,step)) return false;
        if (refresh) await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
            QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"story-resumed561");
        return true;
    }

    // The client has no turn-in NPC for these substeps. Require a finished
    // objective first. A missing token or full bag keeps the step active.
    private async Task<bool> FinishStoryEventAsync(Stream stream,GameSession s,uint step)
    {
        if (!LevelStory.ParentStep(step) || s.Selected == null || !s.AcceptedQuests.Contains(step)
            || !s.AcceptedQuests.Contains(EpicQuests.ParentOf(step))
            || CharStore.QuestRemaining(s.Selected,step) != 0) return false;
        var before = s.Selected;
        var done = _store.FinishRegularQuest(before,step,ushort.MaxValue);
        if (done == null)
        {
            if (CurrentPlayer(s) && s.Selected==before)
                await ActivityFeedbackAsync(stream,s,"剧情步骤尚未保存，请检查背包空位和材料锁定，再回城重新提交本段任务。");
            return false;
        }
        ApplyTicketRow(s,done.Row);
        await SendQuestInventoryChangesAsync(stream,s,before,done.Row);
        await SendAsync(stream,s,0,342,QuestCatalog.Completed(done.Row, AccelerationAreaUnlocks(s, done.Row)),"story-event342",compressed:true);
        await SendAsync(stream,s,0,21,Packets.QuestList(done.Row.Level,QuestCatalog.Available(done.Row,Activities)),"story-event21");
        return true;
    }
}
