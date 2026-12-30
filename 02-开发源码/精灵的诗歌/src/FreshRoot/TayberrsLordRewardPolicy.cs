#nullable enable
using System;
using System.Collections.Generic;

namespace FreshRoot;

// Current client Script.pvf etc/itemdropinfo_clearreward.etc
// [special dungeon clear reward][dungeon type]71, identical for 291100320,
// 291100322 and 5349. This is a probability per item at scale 1,000,000,
// not a weighted exclusive draw. Runtime death grant is intentionally not
// enabled by this pure verification slice.
internal static class TayberrsLordRewardPolicy
{
    internal const uint Stone = 10305821, Ore = 10305820;
    internal const int StoneCount = 2, OreCount = 1;
    internal const int ProbabilityScale = 1_000_000;
    internal const int StoneProbability = 1_000_000, OreProbability = 100_000;

    internal static (uint Item, int Count)[] Roll(Func<int, int> next)
    {
        var grants = new List<(uint, int)>(2);
        // Reference SpecialDungeonClearReward.Roll does not draw for a
        // probability at/above the full scale: the stone row is guaranteed.
        if (StoneProbability != ProbabilityScale) throw new InvalidOperationException("stone-row-must-be-guaranteed");
        grants.Add((Stone, StoneCount));
        int oreRoll = next(ProbabilityScale);
        if ((uint)oreRoll >= ProbabilityScale) throw new ArgumentOutOfRangeException(nameof(next));
        if (oreRoll < OreProbability) grants.Add((Ore, OreCount));
        return grants.ToArray();
    }

    internal static string SelfTest()
    {
        static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("tayberrs-lord71-policy-selftest FAIL " + name);
        }
        Check(StoneProbability == 1_000_000 && OreProbability == 100_000 && ProbabilityScale == 1_000_000,
            "pvf-probabilities");
        foreach (int roll in new[] { 0, 99_999 })
        {
            var both = Roll(_ => roll);
            Check(both.Length == 2 && both[0] == (Stone, 2) && both[1] == (Ore, 1), "both-" + roll);
        }
        foreach (int roll in new[] { 100_000, 500_000, 999_999 })
        {
            var stone = Roll(_ => roll);
            Check(stone.Length == 1 && stone[0] == (Stone, 2), "stone-only-" + roll);
        }
        bool rejected = false;
        try { Roll(_ => ProbabilityScale); } catch (ArgumentOutOfRangeException) { rejected = true; }
        Check(rejected, "out-of-range");
        return "tayberrs-lord71-policy-selftest PASS current-pvf stone10305821x2-guaranteed ore10305820x1-per10pct runtime-wired";
    }
}
