#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// Port of 95JP-Store 0aebe724 Game/Dungeons/TayberrsDropPolicy.cs defaults.
// Only the real terminal boss of the three formal modes may roll these ground
// objects.  Nothing in this policy is an invitation source: item 3330 stays
// at rate zero unless a future explicitly configured reference rule is added.
internal static class TayberrsDropPolicy
{
    internal const uint StoryDungeonId = 291100321u;
    internal const uint PartyDungeonId = 291100320u;
    internal const uint SingleDungeonId = 291100322u;
    internal const uint GuideDungeonId = 5349u;
    internal const uint CarbonCrystalId = 10163135u;
    internal const uint PartyBossId = 59101u;
    internal const uint SingleBossId = 59110u;
    internal const int RateDenominator = 1000;
    internal const int CarbonCrystalRate = 1000;
    internal const int CarbonCrystalMinimum = 1;
    internal const int CarbonCrystalMaximum = 3;

    // Return the number of separate ground objects (each is one crystal).
    // The reference uses denominator 1000 and IndividualObjects=true; minimum
    // and maximum are inclusive counts, not stack sizes.
    internal static int RollCarbonCount(Func<int, int> next)
    {
        if (next(RateDenominator) >= CarbonCrystalRate) return 0;
        return checked(CarbonCrystalMinimum + next(CarbonCrystalMaximum - CarbonCrystalMinimum + 1));
    }

    internal static uint ExpectedBoss(uint dungeon) => dungeon switch
    {
        PartyDungeonId => PartyBossId,
        SingleDungeonId or GuideDungeonId => SingleBossId,
        _ => 0
    };

    // Verify the actor/code from the installed N29 source, not from C39.
    internal static bool IsRewardBoss(uint dungeon, uint mapId, ushort actor)
    {
        uint expected = ExpectedBoss(dungeon);
        if (expected == 0 || Packets.DungeonRooms(dungeon).ElementAtOrDefault(5) != mapId) return false;
        var boss = Packets.BaseRoomMonsters(mapId).SingleOrDefault(m => m.Item1 == actor);
        return boss.Item2 == expected && boss.Item4 == 3 && boss.Item5 == 0 &&
            boss.Item6 == byte.MaxValue && Packets.IsBossRoom(mapId);
    }
}

public sealed partial class GameServer
{
    // GroundDrops is per-character/session and survives pickup as Picked=true.
    // Therefore this same room can never roll a second set after reconnect-less
    // C39 replay, bag-full C43 retry or reverse pickup.
    private static List<DungeonGroundDrop> RollTayberrsGroundDrops(GameSession s, ushort actor,
        Func<int, int>? next = null)
    {
        var drops = new List<DungeonGroundDrop>();
        if (!RiftAdmissionPolicy.IsTayberrsFormal(s.DungeonId) || s.SpecialRunKind != 0 ||
            s.Phase != "Dungeon" || s.Selected is not { } row || s.Account != row.AccountId ||
            !TayberrsDropPolicy.IsRewardBoss(s.DungeonId, s.MapId, actor)) return drops;
        if (s.GroundDrops.Values.Any(d => d.Map == s.MapId && d.Item == TayberrsDropPolicy.CarbonCrystalId)) return drops;
        int count = TayberrsDropPolicy.RollCarbonCount(next ?? Random.Shared.Next);
        for (int i = 0; i < count; i++)
        {
            int scene = 2200 + s.GroundDrops.Count;
            while (scene < ushort.MaxValue && s.GroundDrops.Values.Any(d => d.Scene == scene)) scene++;
            if (scene >= ushort.MaxValue) break;
            uint key = checked((uint)(250000 + scene));
            while (s.GroundDrops.ContainsKey(key)) key++;
            var drop = new DungeonGroundDrop(key, checked((ushort)scene), TayberrsDropPolicy.CarbonCrystalId, 1, s.MapId);
            s.GroundDrops.Add(drop.Key, drop);
            drops.Add(drop);
        }
        return drops;
    }

    internal static string TayberrsDropSelfTest()
    {
        static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("tayberrs-drop-selftest FAIL " + name);
        }
        var row = new CharRow(32102, "tayberrs-drop-selftest", 0, "DropSelfTest", 95, 0, "{}");
        GameSession Make(uint dungeon, uint map)
        {
            return new GameSession
            {
                Selected = row, Account = row.AccountId, DungeonId = dungeon, MapId = map,
                Phase = "Dungeon", SpecialRunKind = 0, GroundDrops = new Dictionary<uint, DungeonGroundDrop>()
            };
        }
        foreach (uint dungeon in new[] { 291100320u, 291100322u, 5349u })
        {
            uint[] maps = Packets.DungeonRooms(dungeon);
            Check(maps.Length == 6, "maps-" + dungeon);
            uint bossMap = maps[5];
            var boss = Packets.BaseRoomMonsters(bossMap).Single();
            Check(boss.Item1 == 460 && boss.Item4 == 3 &&
                  boss.Item2 == TayberrsDropPolicy.ExpectedBoss(dungeon), "boss-source-" + dungeon);
            var s = Make(dungeon, bossMap);
            var low = RollTayberrsGroundDrops(s, boss.Item1, _ => 0);
            Check(low.Count == 1 && low[0].Item == 10163135 && low[0].Count == 1 &&
                  low[0].Map == bossMap && !low[0].Picked && s.GroundDrops.Count == 1, "min-one-" + dungeon);
            // Reward is rolled once per real boss room/visit even if the same
            // death report or an interaction is replayed, including after pickup.
            s.GroundDrops[low[0].Key] = low[0] with { Picked = true };
            Check(RollTayberrsGroundDrops(s, boss.Item1, b => b - 1).Count == 0 && s.GroundDrops.Count == 1,
                "boss-once-after-pickup-" + dungeon);

            var high = Make(dungeon, bossMap);
            var max = RollTayberrsGroundDrops(high, boss.Item1, b => b - 1);
            Check(max.Count == 3 && max.All(d => d.Item == 10163135 && d.Count == 1 && d.Map == bossMap) &&
                  max.Select(d => d.Key).Distinct().Count() == 3 &&
                  max.Select(d => d.Scene).Distinct().Count() == 3 && high.GroundDrops.Count == 3,
                "max-three-individual-" + dungeon);

            var normalMap = Make(dungeon, maps[0]);
            Check(RollTayberrsGroundDrops(normalMap, 402, _ => 0).Count == 0 && normalMap.GroundDrops.Count == 0,
                "normal-no-drop-" + dungeon);
            var namedMap = Make(dungeon, maps[2]);
            Check(RollTayberrsGroundDrops(namedMap, 434, _ => 0).Count == 0 && namedMap.GroundDrops.Count == 0,
                "named-no-drop-" + dungeon);
            Check(RollTayberrsGroundDrops(normalMap, boss.Item1, _ => 0).Count == 0 &&
                  RollTayberrsGroundDrops(Make(dungeon, bossMap), 402, _ => 0).Count == 0,
                "wrong-room-or-actor-" + dungeon);
            Check(TayberrsDropPolicy.RollCarbonCount(_ => 1000) == 0, "rate-boundary-" + dungeon);
            Check(TayberrsDropPolicy.RollCarbonCount(b => b == 1000 ? 999 : 2) == 3, "count-boundary-" + dungeon);
        }
        // The story map is a separate dungeon and never receives the formal reward.
        Check(!RiftAdmissionPolicy.IsTayberrsFormal(291100321u) &&
              RollTayberrsGroundDrops(Make(291100321u, 292104952u), 457, _ => 0).Count == 0, "story-no-drop");
        var wrongMode = Make(291100320u, 292104948u); wrongMode.SpecialRunKind = 5;
        Check(RollTayberrsGroundDrops(wrongMode, 460, _ => 0).Count == 0, "special-mode-no-drop");
        return "tayberrs-drop-selftest PASS formal3 boss-only carbon10163135 rate1000 count1..3 individual once-per-room story-no-drop normal-named-no-drop";
    }
}
