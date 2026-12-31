#nullable enable
using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // C main's TimeRifts.OnRoute checks the paid visit, character, route,
    // map and loaded coordinates. A matching map number alone is insufficient.
    private static bool InTimeRiftStoneRoom(GameSession s) =>
        s.DungeonId == 7530 && s.MapId == 80191 && s.Room == 1 &&
        s.ActiveDungeonRoute is { Maze: 2, First: 80189 } && TimeRifts.OnRoute(s);

    // inferno_powerstation1.dgn, maze 2, slot 0. The only placement is
    // powerstation3-3.map [special passive object] 16144 691 413 0 0.
    private async Task<bool> HandleTimeRiftObjectAsync(Stream stream, GameSession s, uint code, byte[] body)
    {
        if (s.DungeonId != 7530 || code != 16144) return false;
        if (!QuestObjects.IsObjectReport(body) || s.PlayerDead || s.SettlementStarted ||
            s.SettlementPublished || !CurrentPlayer(s) || !InTimeRiftStoneRoom(s) ||
            s.Selected is not { } row) return true;

        var key = (s.MapId, code);
        if (!s.DestroyedQuestObjects.ContainsKey(key))
        {
            if (s.PartyId != 0)
            {
                var members = _parties.Members(s.PartyId);
                if (members.Count != 1 || members[0].Item1 != s.Account || members[0].Item2 != (uint)row.Id)
                    return true;
            }

            // Slot 0 uses the power station's 15% rate. A miss consumes the
            // object too. Zero records one won stone that still needs saving.
            bool won = Random.Shared.Next(10000) < 1500;
            s.DestroyedQuestObjects[key] = won ? 0 : 1;
            if (!won) return true;
        }

        await EnsureTimeRiftStoneSavedAsync(stream, s);
        return true;
    }

    // C39 replay, C45, C42 and C7 all retry the same result. Close can
    // attempt the write under the command lock with no remaining stream.
    private async Task<bool> EnsureTimeRiftStoneSavedAsync(Stream? stream, GameSession s)
    {
        var key = (80191u, 16144u);
        if (s.DungeonId != 7530 || !s.DestroyedQuestObjects.TryGetValue(key, out int used) ||
            used != 0) return true;
        if (!CurrentPlayer(s) || !InTimeRiftStoneRoom(s) || s.Selected is not { } row) return false;

        string receipt = $"rift-object:{s.DungeonEnteredAt.UtcTicks}:7530:80191:16144";
        var saved = _store.SaveTimeRiftStone(row, receipt, out bool mailed);
        if (saved == null)
        {
            _log.Write($"DIAG rift-object-pending char={row.Id} receipt={receipt} closing={stream == null}");
            if (stream != null)
                await ActivityFeedbackAsync(stream, s, "魔刹石暂未保存，请稍后再尝试过门或回城。");
            return false;
        }

        s.DestroyedQuestObjects[key] = 1;
        if (ReferenceEquals(saved, row)) return true;
        ApplyTicketRow(s, saved);
        _log.Write($"DIAG rift-object char={row.Id} receipt={receipt} item=3341 count=1 mail={mailed}");
        if (stream == null) return true;
        if (mailed)
        {
            await FlushAdventureQueueAsync(s, CharStore.WeeklyMailQueue);
            await ActivityFeedbackAsync(stream, s, "魔刹石已转交邮件系统，请留意收件箱。");
        }
        else await SendQuestInventoryChangesAsync(stream, s, row, saved);
        return true;
    }
}

public sealed partial class CharStore
{
    // Both bag and pending-mail delivery use one committed receipt.
    internal CharRow? SaveTimeRiftStone(CharRow row, string receipt, out bool mailed) =>
        SaveSceneMaterial(row,receipt,3341,1,out mailed);

    internal CharRow? SaveSceneMaterial(CharRow row,string receipt,int item,int quantity,out bool mailed)
    {
        mailed = false;
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        if (root["dungeon_reward_receipts"] is JsonObject known && known.ContainsKey(receipt))
            return row;

        var started = DateTimeOffset.UtcNow;
        var inventory = GetInventory(row);
        bool fits = PlaceInBag(row, inventory, item, quantity, out var slot) && !LockedInBag(row, slot.Slot);
        if (fits && WriteReceivedItems(row, row.StateJson, inventory,newGrant:true) is { } state &&
            !CrossedBagExpiry(row, started, inventory))
            root = JsonNode.Parse(state)!.AsObject();
        else
        {
            if ((root[WeeklyMailQueue] ??= new JsonObject()) is not JsonObject queue) return null;
            queue.Add(Guid.NewGuid().ToString("N"), new JsonObject { [item.ToString()] = quantity });
            mailed = true;
        }
        if ((root["dungeon_reward_receipts"] ??= new JsonObject()) is not JsonObject receipts)
            return null;
        receipts[receipt] = true;
        return CommitCharacterState(row, root.ToJsonString());
    }
}
