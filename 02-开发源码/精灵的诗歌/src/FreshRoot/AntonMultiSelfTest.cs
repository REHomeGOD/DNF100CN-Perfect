using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace FreshRoot;

// 044 安徒恩多人自測。modern-packet-hash 是其他團本共用封包的快照：
// 改版前後必須相同，證明 AntonRaid/AntonPackets 改動不影響奧茲瑪/希洛克/獵物/普雷/超時空。
public static class AntonMultiSelfTest
{
    public static string ModernPacketHash()
    {
        var leader = new CharRow(101, "a", 0, "團長", 100, 1, "{}");
        var member = new CharRow(102, "b", 0, "隊員", 95, 2, "{}");
        var raid = new AntonRaid
        {
            Id = 0x70000065u, RaidType = 6, CharacterId = 101, Title = "測試攻堅隊",
            State = AntonState.Fighting, Phase = 1, RecruitRoles = 7,
        };
        raid.MemberOrder.AddRange(new[] { 101, 102 });
        raid.Squads[101] = 1; raid.Squads[102] = 1;
        var members = new[] { leader, member };
        var parts = new List<byte[]>
        {
            AntonPackets.Modify(raid, leader, 0, members),
            AntonPackets.Modify(raid, leader, 2),
            AntonPackets.Modify(raid, leader, 3, members),
            AntonPackets.ModifyRemove(raid.Id),
            AntonPackets.State(raid),
            AntonPackets.Directory(new[] { (raid, leader) }),
            AntonPackets.Info(raid.Id, 2, raid, leader, members),
            AntonPackets.Info(999u, 2, raid, leader, members),
            AntonPackets.SearchResults(1, 0, new[] { (raid, leader, 2) }),
            AntonPackets.Applicant(member, 1, 2, 12345),
            AntonPackets.Applicant(member, 1, 2, 12345, removed: true),
            AntonPackets.BoardParticipation(new[] { (100u, (byte)2, new[] { 101, 102 }), (200u, (byte)4, new[] { 101 }) }),
            AntonPackets.SquadStatus(new[] { ((byte)1, 100u, new[] { 101, 102 }), ((byte)2, 200u, new[] { 103 }) }),
            AntonPackets.RaidItems(leader, 2, new[] { (490014778u, 30u), (10308807u, 150u) }),
            AntonPackets.Timer(new AntonTimer(1, 219, 2000000000L, ""), 1999999000L),
            AntonPackets.Remaining(0, 1000),
            AntonPackets.Failure(20),
        };
        using var sha = SHA256.Create();
        foreach (byte[] part in parts) sha.TransformBlock(part, 0, part.Length, null, 0);
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash!).ToLowerInvariant();
    }

    private static int _checks;
    private static void Check(bool ok, string name)
    {
        _checks++;
        if (!ok) throw new InvalidOperationException("anton-multi check failed: " + name);
    }

    private static AntonRaid Fighting(int phase, long now)
    {
        var raid = new AntonRaid { Phase = phase, State = AntonState.Recruiting };
        raid.Prepare(now);
        raid.Tick(now + 10, new Random(42));
        Check(raid.State == AntonState.Fighting, "fighting-start");
        return raid;
    }

    private static void ClearDungeon(AntonRaid raid, int dungeon, byte squad,
        int[] members, long now, int[] roster)
    {
        var visit = raid.Enter(dungeon, squad, members, now);
        Check(raid.Clear(visit.Token, now + 1, new Random(7), roster), "clear-" + dungeon);
        Check(!raid.Clear(visit.Token, now + 2, new Random(7), roster),
            "clear-duplicate-" + dungeon);
    }

    public static string Run()
    {
        _checks = 0;
        string hash = ModernPacketHash();
        int[] roster = { 101, 102, 103, 104 };

        // Solo start + two squads, different dungeons, same-dungeon accumulate.
        var raid = Fighting(0, 1000);
        Check(raid.GetDungeonState(210) == 0, "210-open");
        for (int i = 0; i < 4; i++)
            ClearDungeon(raid, 210, 1, new[] { 101, 102 }, 1010 + i * 10, roster);
        Check(raid.GetSymbol(50) == 4, "symbol50-counts-up");
        Check(raid.GetDungeonState(210) == 2, "210-hide");
        Check(raid.GetDungeonState(211) == 1, "211-close");
        Check(raid.GetDungeonState(212) == 0 && raid.GetDungeonState(213) == 0
              && raid.GetDungeonState(214) == 0 && raid.GetDungeonState(215) == 0,
            "212-215-open");
        Check(raid.PulseLog.Any(p => p.Key == 122 && p.Value == 1), "pulse122");
        // Two squads in the same dungeon accumulate clears.
        var v1 = raid.Enter(213, 1, new[] { 101, 102 }, 1100);
        var v2 = raid.Enter(213, 2, new[] { 103, 104 }, 1100);
        Check(raid.Visits.Count == 2, "two-visits");
        Check(raid.Clear(v1.Token, 1101, new Random(7), roster), "213-first");
        Check(raid.GetDungeonState(213) == 0, "213-still-open");
        Check(raid.Clear(v2.Token, 1102, new Random(7), roster), "213-second");
        Check(raid.GetDungeonState(213) == 3, "213-clear-state");
        Check(raid.GetSymbol(53) == 2, "symbol53-counts-up");
        // Different dungeons per squad; 212 clear closes (1), not clear (3).
        ClearDungeon(raid, 212, 1, new[] { 101, 102 }, 1110, roster);
        Check(raid.GetDungeonState(212) == 1, "212-close1");
        ClearDungeon(raid, 215, 1, new[] { 101, 102 }, 1120, roster);
        ClearDungeon(raid, 215, 2, new[] { 103, 104 }, 1130, roster);
        Check(raid.State == AntonState.Reward, "phase1-complete-reward");
        Check(raid.RewardRoster.SequenceEqual(roster), "reward-roster-frozen");
        Check(raid.PulseLog.Any(p => p.Key == 105), "pulse105");
        // Per-member rewards: each claims once, duplicates rejected.
        foreach (int c in roster)
        {
            raid.MovieDone(c);
            foreach (int type in new[] { 0, 1, 3 })
            {
                var loot = raid.PlanFor(c, type);
                raid.RewardGranted(c, type, 1, loot);
                int before = raid.MemberRewards[c].Count;
                raid.RewardGranted(c, type, 2, loot); // duplicate: idempotent
                Check(raid.MemberRewards[c].Count == before
                      && raid.MemberSelectedCards[c][type] == 1,
                    "reward-once-" + c + "-" + type);
            }
            Check(raid.RewardsCompleteFor(c), "rewards-complete-" + c);
        }
        Check(raid.AllRewardsComplete, "all-rewards-complete");
        raid.FinishRewards(1200);
        Check(raid.State == AntonState.Intermission, "intermission");

        // Wire state: reconnect never replays pulses; 572 diff is per wire.
        var wireA = new AntonWireState();
        wireA.Reset(raid.Instance, raid.PulseSeq);
        Check(wireA.LastPulseSeq == raid.PulseSeq, "wire-no-pulse-replay");
        var wireB = new AntonWireState();
        wireB.Reset(raid.Instance, 0);
        Check(raid.PulseLog.Count(p => p.Seq > wireB.LastPulseSeq) > 0,
            "wire-old-receives-pulses");
        foreach (var kv in raid.DungeonStates) wireA.SentDungeons[kv.Key] = kv.Value;
        raid.DungeonStates[210] = 0;
        int changedRows = raid.DungeonStates.Count(kv =>
            !wireA.SentDungeons.TryGetValue(kv.Key, out int sent) || sent != kv.Value);
        Check(changedRows == 1, "572-only-changed");

        // 216 fleet-fire timeout: not a phase failure.
        var raid216 = Fighting(0, 2000);
        for (int i = 0; i < 4; i++)
            ClearDungeon(raid216, 210, 1, new[] { 101 }, 2010 + i * 10, new[] { 101 });
        raid216.Tick(2065, new Random(42)); // reserve-open 20s
        Check(raid216.GetDungeonState(216) == 0, "216-open");
        Check(raid216.PulseLog.Any(p => p.Key == 123), "pulse123");
        ClearDungeon(raid216, 212, 1, new[] { 101 }, 2070, new[] { 101 });
        ClearDungeon(raid216, 214, 1, new[] { 101 }, 2080, new[] { 101 });
        ClearDungeon(raid216, 213, 1, new[] { 101 }, 2090, new[] { 101 });
        raid216.Enter(216, 1, new[] { 101 }, 2100);
        raid216.Tick(2065 + 360, new Random(42));
        Check(raid216.State == AntonState.Fighting, "216-timeout-not-fail");
        Check(raid216.PulseLog.Any(p => p.Key == 102) && raid216.PulseLog.Any(p => p.Key == 125),
            "216-timeout-pulses");
        Check(raid216.GetSymbol(53) == 0, "216-resets-213");
        Check(raid216.GetDungeonState(213) == 0, "216-reopens-213");

        // Phase-one failure pulse order and reset.
        var raidFail = Fighting(0, 3000);
        for (int i = 0; i < 4; i++)
            ClearDungeon(raidFail, 210, 1, new[] { 101 }, 3010 + i * 10, new[] { 101 });
        long failAt = 3050 + 300;
        raidFail.Tick(failAt, new Random(42));
        var tail = raidFail.PulseLog.TakeLast(4).Select(p => (p.Key, p.Value)).ToArray();
        Check(tail.SequenceEqual(new[] { (104, 1), (102, 1), (121, 1), (104, 0) }),
            "phase-fail-pulse-order");
        Check(raidFail.GetDungeonState(210) == 0, "phase-fail-210-reopen");
        Check(raidFail.Attempt == 1, "phase-fail-attempt");
        Check(raidFail.GetSymbol(50) == 0, "phase-fail-symbol-reset");

        // Phase 2: shield dedup + hatchery 4-choose-3 + infected.
        var raid2 = Fighting(1, 4000);
        Check(raid2.GetSymbol(110) == 10000 && raid2.GetSymbol(127) == 1, "shield-full");
        var visit218 = raid2.Enter(218, 1, new[] { 101, 102 }, 4010);
        Check(raid2.ChangeBarrier(100, 2, 4011, visit218.Token, 19100, 101),
            "shield-small-applied");
        Check(!raid2.ChangeBarrier(100, 2, 4012, visit218.Token, 19100, 102),
            "shield-cross-reporter-dedup");
        Check(raid2.ChangeBarrier(100, 2, 4013, visit218.Token, 19100, 101),
            "shield-same-reporter-second-device");
        bool unknownRejected = false;
        try { raid2.ChangeBarrier(999, 2, 4014, visit218.Token, 19100, 101); }
        catch (InvalidOperationException) { unknownRejected = true; }
        Check(unknownRejected, "shield-unknown-value-rejected");
        bool op1Rejected = false;
        try { raid2.ChangeBarrier(100, 1, 4015, visit218.Token, 19100, 101); }
        catch (InvalidOperationException) { op1Rejected = true; }
        Check(op1Rejected, "shield-operation1-rejected");
        Check(raid2.GetSymbol(110) == 9800, "shield-value");
        raid2.Tick(4000 + 10 + 180, new Random(42));
        int[] opened = AntonRaidCatalog.HatcheryDungeonIds
            .Where(d => raid2.GetDungeonState(d) == 0).ToArray();
        Check(opened.Length == 3, "hatchery-three-open");
        Check(raid2.GetSymbol(7) == 1 && opened.Contains(raid2.GetSymbol(8)),
            "hatchery-infected-one");
        Check(raid2.PulseLog.Any(p => p.Key == 128), "pulse128");

        // Catalog gates: 85 / 1 member / multiplayer clear counts kept.
        Check(AntonRaidCatalog.MinimumLevel == 85, "level85");
        Check(AntonRaidCatalog.StartMinimumMember == 1, "one-member-start");
        Check(AntonRaidCatalog.RequiredClears[210] == 4
              && AntonRaidCatalog.RequiredClears[213] == 2
              && AntonRaidCatalog.RequiredClears[215] == 2
              && AntonRaidCatalog.RequiredClears[220] == 5, "multiplayer-counts");

        return $"anton-multi-selftest PASS modern-packet-hash={hash} checks={_checks}";
    }
}
