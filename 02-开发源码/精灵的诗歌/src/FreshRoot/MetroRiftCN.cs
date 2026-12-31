#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Layout = FreshRoot.SirocoQuestChain.Layout;
using Room = FreshRoot.SirocoQuestChain.Room;

namespace FreshRoot;

// 魔界裂缝 316。单人随机两张领主图，组队固定 44158。每日 3 次，材料 10158964 × 2 或通行证。
internal sealed class MetroRiftCN
{
    internal const uint Dungeon = 316;
    internal const uint Quest = 2888;
    private const ushort Companion = 436, Bariel = 437, Alternate = 438;

    internal readonly string Receipt = Guid.NewGuid().ToString("N");
    internal readonly int Character;
    internal readonly EpicQuests.Entry Entry;

    internal MetroRiftCN(CharRow row, bool solo)
    {
        Character = row.Id;
        byte maze = solo ? (byte)Random.Shared.Next(2) : (byte)0;
        uint boss = 44158u + maze;
        Room[] rooms =
        [
            new(44150, 0, 0, false), new(44151, 0, 1, false), new(44152, 0, 2, false),
            new(44153, 1, 2, false), new(44154, 2, 2, false), new(44155, 2, 1, false),
            new(44156, 2, 0, false), new(44157, 1, 0, false), new(boss, 1, 1, false)
        ];
        Entry = new EpicQuests.Entry(Dungeon, 90, 3, 8, [10158964, 2],
            [new Layout(0, Dungeon, 44150, boss, 0, rooms, maze)]);
    }

    internal static bool OnRoute(GameSession s) =>
        s.MetroRift is { } run && s.DungeonId == Dungeon && run.Character == s.Selected?.Id &&
        s.DungeonEnteredAt != default && s.SirocoChainQuest == 0 && s.SpecialRunKind == 0 &&
        s.ActiveDungeonRoute is { Dungeon: Dungeon, Quest: 0 } route && route.Boss == run.Entry.Mazes[0].Boss &&
        SirocoQuestChain.CurrentRoom(route, s) != null;

    // 巴里埃尔倒下后同伴由脚本退场，不算击杀。
    internal static bool ScriptExit(GameSession s, uint actor, byte[] body) =>
        s.MapId == 44158 && actor == Companion && AwakeningTrial.DeathFrame(body) &&
        CombatDeathFrame.ActorFlag(body) && (CombatDeathFrame.UnownedExit(body) ||
            s.KilledByMap.TryGetValue(s.MapId, out var dead) && dead.Contains(Bariel));

    internal static bool AcceptDeath(GameSession s, uint actor, byte[] body) =>
        !(s.MapId == 44158 && actor == Companion) &&
        !s.PlayerDead && s.Phase == "Dungeon" && s.PendingRoom == null &&
        !s.SettlementStarted && !s.SettlementPublished && AwakeningTrial.DeathFrame(body) &&
        CombatDeathFrame.ActorFlag(body) && !QuestObjects.IsObjectReport(body) &&
        !CombatDeathFrame.UnownedExit(body);

    internal static bool Won(GameSession s)
    {
        if (!OnRoute(s) || s.Phase != "Dungeon" || s.PlayerDead || s.PendingRoom != null ||
            s.ActiveDungeonRoute is not { } route || route.Boss != s.MapId ||
            !s.KilledByMap.TryGetValue(s.MapId, out var dead)) return false;
        return dead.Contains(s.MapId == 44158 ? Bariel : Alternate) &&
            route.Rooms.Take(4).All(r => Packets.RoomMonsterCount(r.Id) > 0 && GameServer.StoryRoomCleared(s, r.Id));
    }
}

public sealed partial class CharStore
{
    private const int MetroDailyLimit = 3;
    private static readonly int[] MetroPasses = [10161611, 490005479, 490007329];

    internal static int MetroRiftLeft(CharRow row, DateTimeOffset now) =>
        GmPanelRates.UnlimitedEntries ? MetroDailyLimit
            : Math.Max(0, MetroDailyLimit - UsedMetroEntries(JsonNode.Parse(row.StateJson)!.AsObject(), now));

    private static int UsedMetroEntries(JsonObject root, DateTimeOffset now) =>
        root["metro_rift_day"]?.GetValue<string>() == DungeonCountsDay(now)
            ? root["metro_rift_daily"]?.GetValue<int>() ?? 0 : 0;

    internal static byte[] MetroRiftCounts(CharRow row, DateTimeOffset now) =>
        [.. BitConverter.GetBytes(MetroRiftCN.Dungeon), (byte)MetroRiftLeft(row, now), byte.MaxValue];

    // 与扣费同一笔提交。次数用完返回 null，材料和疲劳都不会扣。
    private static string? SpendMetroRiftEntry(string state, MetroRiftCN run, DateTimeOffset now)
    {
        var root = JsonNode.Parse(state)!.AsObject();
        if (!GmPanelRates.UnlimitedEntries)
        {
            int used = UsedMetroEntries(root, now);
            if (used >= MetroDailyLimit) return null;
            root["metro_rift_day"] = DungeonCountsDay(now);
            root["metro_rift_daily"] = used + 1;
        }
        root["metro_rift_entry"] = run.Receipt;
        return root.ToJsonString();
    }

    // 先用通行证，没有可用的才收原材料。
    private static int[] PassOrMaterial(CharRow row, int[] material, IEnumerable<int> passes)
    {
        var bag = GetInventory(row);
        foreach (int pass in passes)
            if (bag.Any(i => i.ItemId == pass && i.Count > 0 && !LockedInBag(row, i.Slot))) return [pass, 1];
        return material;
    }

    private static int[] ManualHellPrice(CharRow row, uint dungeon, EpicQuests.Entry rule)
    {
        // 哈林星空裂縫（star 門圖）先認星空裂缝通行证（說明限定哈林星空），
        // 沒有才用深淵票；普通深淵不認星空票（048 第2項）。
        bool star = rule.Mazes.Length==1 && Packets.HarlemStarRoom(rule.Mazes[0]);
        var passes = star
            ? TimeRiftStarPasses.Concat(TimeRiftHellPasses.Where(p => p != 10161613))
            : StoryEntry.ForSelection(row, dungeon) is { Gate: 39 or 49 }
                ? TimeRiftHellPasses.Where(p => p != 10161613) : TimeRiftHellPasses;
        return PassOrMaterial(row, rule.Cost, passes);
    }
}

public sealed partial class GameServer
{
    private async Task SendMetroRiftCountsAsync(Stream stream, GameSession s)
    {
        if (CurrentPlayer(s) && s.Selected is { } row)
            await SendAsync(stream, s, 0, 537, CharStore.MetroRiftCounts(row, DateTimeOffset.UtcNow), "metro-rift537");
    }
}

public static partial class Packets
{
    private static void LoadMetroRiftRooms(Dictionary<uint, ExtendedRoom> map)
    {
        int actor = 402;
        Place(44150, 0, 0, 63800, 63800, 63800, 63800);
        Place(44151, 0, 1, 63801, 63801, 63801, 63801);
        Place(44152, 0, 2, 63802, 63802, 63802, 63802, 63802, 63802, 63813);
        Place(44153, 1, 2, 59538);
        Place(44154, 2, 2, 63800, 63800, 63800, 63801, 63801, 63801);
        Place(44155, 2, 1, 63802, 63802, 63801, 63801, 63813);
        Place(44156, 2, 0, 59537);
        Place(44157, 1, 0, 63801, 63800, 63800, 63800, 63801, 63801);
        Place(44158, 1, 1, 63797, 63804);
        Place(44159, 1, 1, 107001626);

        void Place(uint id, byte x, byte y, params uint[] codes)
        {
            int first = actor;
            actor += codes.Length;
            map.Add(id, new ExtendedRoom(id, x, y,
                codes.Select((code, i) => new long[] { first + i, code, 92, code is 63804 or 107001626 ? 3 : 0, 0, 255 }).ToArray(),
                Enumerable.Range(first, codes.Length).ToArray()));
        }
    }
}
