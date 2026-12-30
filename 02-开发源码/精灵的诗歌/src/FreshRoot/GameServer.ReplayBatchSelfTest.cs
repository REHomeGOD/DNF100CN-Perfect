using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class GameServer
{
    internal static string ReplayBatchSelfTest()
    {
        var checks = new List<(string Name, bool Ok)>();
        void Check(string name, bool ok) => checks.Add((name, ok));

        // One committed receipt per newly covered inbound action. Bodies only
        // exercise receipt identity here; handler-level validation is covered
        // by the existing gift/consumable/repair/quest suites.
        (string Name, ushort Op, byte[] Body)[] cases =
        [
            ("repair", 23, new byte[] { 3, 12, 0, 255, 255, 0, 0, 0 }),
            ("upgrade", 80, new byte[20]),
            ("forge", 430, new byte[14]),
            ("growth-action", 507, new byte[19]),
            ("growth-use", 44, new byte[15]),
            ("move", 19, new byte[28]),
            ("revival", 41, new byte[] { 7, 0 }),
            ("remodel", 1734, new byte[9]),
            ("guild-shop", 21, new byte[17]),
            ("expert-machine", 236, Array.Empty<byte>()),
            ("expert-produce", 238, new byte[8]),
            ("death-report-6", 40, new byte[6]),
            ("death-report-4", 40, new byte[4]),
            ("purgatory-roll", 1854, new byte[11]),
            ("amalgamation-reroll", 1740, new byte[5]),
            ("account-cargo-gold-in", 307, new byte[4]),
            ("account-cargo-gold-out", 308, new byte[4]),
        ];
        int seq = 0x5100;
        foreach (var c in cases)
        {
            var s = new GameSession { GoodsSequence = (ushort)seq++, GoodsFrame = 200 + seq };
            Check($"{c.Name}-first-new", !GoodsReplay(s, 81, c.Op, c.Body) && s.GoodsReceipts.Count == 0);
            Check($"{c.Name}-success-records", !GoodsReplay(s, 81, c.Op, c.Body, true) && s.GoodsReceipts.Count == 1);
            s.GoodsFrame++;
            Check($"{c.Name}-retransmit-is-replay", GoodsReplay(s, 81, c.Op, c.Body));
            Check($"{c.Name}-other-owner-new", !GoodsReplay(s, 82, c.Op, c.Body));
            byte[] changed = (byte[])c.Body.Clone();
            changed = changed.Length == 0 ? new byte[] { 1 } : changed;
            if (c.Body.Length > 0) changed[0] ^= 1;
            Check($"{c.Name}-changed-body-new", !GoodsReplay(s, 81, c.Op, changed));
            s.GoodsSequence++;
            Check($"{c.Name}-new-sequence-new", !GoodsReplay(s, 81, c.Op, c.Body));
        }

        int failed = checks.Count(c => !c.Ok);
        return $"replay-batch-selftest {(failed == 0 ? "PASS" : "FAIL")} " +
            string.Join(" ", checks.Select(c => $"{c.Name}={(c.Ok ? 1 : 0)}"));
    }
}
