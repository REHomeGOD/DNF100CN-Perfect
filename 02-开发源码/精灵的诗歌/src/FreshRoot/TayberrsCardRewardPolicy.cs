#nullable enable
using System;
using System.Linq;

namespace FreshRoot;

// Exact material-card roll from the current client's three booster containers,
// matching 95JP-Store 0aebe724 Game/Dungeons/TayberrsCardRewardPolicy.cs.
// PVF source (dump under %TEMP%\tayberrs-reward-pvf):
//   10305620 [etc] 1 10305616 95 36 10309040 5 36
//            [etc] 1 10305617 1100 12 10305617 3000 13 10305617 5900 14
//   10306736 [etc] 1 10305616 95 29 10309040 5 29
//            [etc] 1 10305617 5200 8 10305617 2500 9 10305617 2300 10
//   10308862 [etc] 1 10305616 95 22 10309040 5 22
//            [etc] 1 10305617 7000 6 10305617 2000 7 10305617 1000 8
// The first integer in each row is the pool id; each following triple is
// (item, weight, count).  The container is never granted directly: the two
// frozen material rows are the reward.  This is a pure policy only: the
// current isolation slice intentionally does not call it from settlement.
internal static class TayberrsMaterialCardPolicy
{
    internal const uint Fragments = 10305616u;
    internal const uint AccountFragments = 10309040u;
    internal const uint Wish = 10305617u;
    internal const int DailyLimit = 3;
    internal const int WeeklyLimit = 6;

    internal readonly record struct Drop(uint Item, int Weight, int Count);
    internal readonly record struct Reward(uint Item, int Count, int WishCount);
    internal readonly record struct Usage(int DailyUsed, int WeeklyUsed, int DailyExtra = 0, int WeeklyExtra = 0);

    internal static readonly uint[] Dungeons = { 291100320u, 291100322u, 5349u };
    internal static readonly Drop[] PrimaryPool = { new(Fragments, 95, 0), new(AccountFragments, 5, 0) };
    // 95JP DungeonCardPriceCatalog.TayberrsPaidRewards, verified by its
    // DungeonSpecificCardRewardsTests.Tayberrs.cs and current PVF type71
    // [specific goldcard group]: four rows, total weight 10000.  PaidPrice is
    // the golden-card-unavailable normal price at basis level 130 from
    // reference DungeonCardReward.PrepareOptions => prices.Price(130).
    internal const int PaidPrice = 15580;
    internal static readonly Drop[] PaidPool =
    {
        new(10158700u, 7000, 1), new(10158700u, 2000, 2),
        new(10158700u, 500, 3), new(10305821u, 500, 1)
    };

    private static readonly Drop[] PartyWish =
    {
        new(Wish, 1100, 12), new(Wish, 3000, 13), new(Wish, 5900, 14)
    };
    private static readonly Drop[] SingleWish =
    {
        new(Wish, 5200, 8), new(Wish, 2500, 9), new(Wish, 2300, 10)
    };
    private static readonly Drop[] GuideWish =
    {
        new(Wish, 7000, 6), new(Wish, 2000, 7), new(Wish, 1000, 8)
    };

    internal static int FragmentsFor(uint dungeon) => dungeon switch
    {
        291100320u => 36,
        291100322u => 29,
        5349u => 22,
        _ => 0
    };

    internal static int ContainerFor(uint dungeon) => dungeon switch
    {
        291100320u => 10305620,
        291100322u => 10306736,
        5349u => 10308862,
        _ => 0
    };

    internal static Drop[] WishPoolFor(uint dungeon) => dungeon switch
    {
        291100320u => PartyWish,
        291100322u => SingleWish,
        5349u => GuideWish,
        _ => Array.Empty<Drop>()
    };

    internal static int DailyRemaining(Usage usage) => Math.Max(0, DailyLimit + usage.DailyExtra - usage.DailyUsed);
    internal static int WeeklyRemaining(Usage usage) => Math.Max(0, WeeklyLimit + usage.WeeklyExtra - usage.WeeklyUsed);
    internal static bool AllowsMaterials(Usage usage) => DailyRemaining(usage) > 0 && WeeklyRemaining(usage) > 0;

    // next(bound) follows Random.Next(bound): returns an integer in [0,bound).
    // The first pool chooses the normal or account-bound shiny fragment stack;
    // the second independent pool chooses the wish count.  Returns null when
    // either shared limit is exhausted (caller freezes only its gold card).
    internal static Reward? Roll(uint dungeon, Usage usage, Func<int, int> next)
    {
        int fragments = FragmentsFor(dungeon);
        Drop[] wish = WishPoolFor(dungeon);
        if (fragments == 0 || wish.Length == 0 || !AllowsMaterials(usage)) return null;
        Drop primary = Draw(PrimaryPool, next);
        Drop bonus = Draw(wish, next);
        return new Reward(primary.Item, fragments, bonus.Count);
    }

    private static Drop Draw(Drop[] pool, Func<int, int> next)
    {
        int total = 0;
        foreach (Drop row in pool) total = checked(total + row.Weight);
        int roll = next(total);
        if (roll < 0 || roll >= total) throw new ArgumentOutOfRangeException(nameof(next));
        foreach (Drop row in pool)
        {
            if (roll < row.Weight) return row;
            roll -= row.Weight;
        }
        throw new InvalidOperationException("tayberrs material pool weight not hit");
    }

    // Pure paid-card draw (no charge is performed here). The reference uses
    // the same 10000-weight selector for all three modes; golden membership
    // would make UseGoldCard=true/price=0, and an active event could double
    // item counts. FreshRoot has no matching membership/event state wired in
    // this isolation slice, so none of those discounts are guessed or enabled.
    internal static Drop RollPaid(Func<int, int> next)
    {
        int total = 0;
        foreach (Drop row in PaidPool) total = checked(total + row.Weight);
        int roll = next(total);
        if (roll < 0 || roll >= total) throw new ArgumentOutOfRangeException(nameof(next));
        foreach (Drop row in PaidPool)
        {
            if (roll < row.Weight) return row;
            roll -= row.Weight;
        }
        throw new InvalidOperationException("tayberrs paid pool weight not hit");
    }

    internal static string SelfTest()
    {
        static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("tayberrs-card-policy-selftest FAIL " + name);
        }
        Check(Dungeons.Length == 3 && FragmentsFor(291100320u) == 36 && FragmentsFor(291100322u) == 29 && FragmentsFor(5349u) == 22,
            "fragment-counts");
        Check(ContainerFor(291100320u) == 10305620 && ContainerFor(291100322u) == 10306736 && ContainerFor(5349u) == 10308862,
            "container-ids");
        Check(PrimaryPool[0].Weight == 95 && PrimaryPool[1].Weight == 5 && PrimaryPool[0].Weight + PrimaryPool[1].Weight == 100,
            "primary-weights");
        Check(PartyWish.Sum(r => r.Weight) == 10000 && SingleWish.Sum(r => r.Weight) == 10000 && GuideWish.Sum(r => r.Weight) == 10000,
            "wish-total-weights");
        var free = new Usage(0, 0);
        foreach (uint dungeon in Dungeons)
        {
            int count = FragmentsFor(dungeon);
            Check(Roll(dungeon, free, b => b == 100 ? 0 : 0) is { Item:10305616u, Count:var got, WishCount:var wishMin } &&
                  got == count && wishMin == WishPoolFor(dungeon)[0].Count, "min-endpoint-" + dungeon);
            Check(Roll(dungeon, free, b => b - 1) is { Item:10309040u, Count:var gotHigh, WishCount:var wishMax } &&
                  gotHigh == count && wishMax == WishPoolFor(dungeon)[^1].Count, "max-endpoint-" + dungeon);
            int secondCut = WishPoolFor(dungeon)[0].Weight;
            Check(Roll(dungeon, free, b => b == 100 ? 94 : secondCut - 1) is { Item:10305616u, WishCount:var firstWish } &&
                  firstWish == WishPoolFor(dungeon)[0].Count, "first-last-" + dungeon);
            Check(Roll(dungeon, free, b => b == 100 ? 95 : secondCut) is { Item:10309040u, WishCount:var secondWish } &&
                  secondWish == WishPoolFor(dungeon)[1].Count,
                "second-first-" + dungeon);
        }
        Check(Roll(291100320u, free, b => b == 100 ? 0 : 1099) is { WishCount:12 }, "party-wish-1099");
        Check(Roll(291100320u, free, b => b == 100 ? 0 : 1100) is { WishCount:13 }, "party-wish-1100");
        Check(Roll(291100322u, free, b => b == 100 ? 0 : 5200) is { WishCount:9 }, "single-wish-5200");
        Check(Roll(291100322u, free, b => b == 100 ? 0 : 7699) is { WishCount:9 }, "single-wish-7699");
        Check(Roll(5349u, free, b => b == 100 ? 0 : 8999) is { WishCount:7 }, "guide-wish-8999");
        Check(Roll(291100321u, free, _ => 0) is null, "story-no-card");
        Check(AllowsMaterials(new Usage(2, 5)), "last-allowed");
        Check(!AllowsMaterials(new Usage(3, 3)) && Roll(291100320u, new Usage(3, 3), _ => 0) is null, "daily-3-exhausted");
        Check(!AllowsMaterials(new Usage(0, 6)) && Roll(5349u, new Usage(0, 6), _ => 0) is null, "weekly-6-exhausted");
        Check(AllowsMaterials(new Usage(3, 6, 1, 1)), "extra-ticket-allowance");
        Check(!AllowsMaterials(new Usage(3, 6, 1, 0)) && !AllowsMaterials(new Usage(3, 6, 0, 1)), "extra-ticket-needs-both-periods");
        Check(!AllowsMaterials(new Usage(4, 6, 1, 0)), "daily-extra-ceiling");
        Check(PaidPrice == 15580 && PaidPool.Sum(r => r.Weight) == 10000, "paid-price-weights");
        Check(RollPaid(_ => 0) == new Drop(10158700u, 7000, 1) && RollPaid(_ => 6999) == new Drop(10158700u, 7000, 1), "paid-row-1");
        Check(RollPaid(_ => 7000) is { Item:10158700u, Count:2 } && RollPaid(_ => 8999) is { Item:10158700u, Count:2 }, "paid-row-2");
        Check(RollPaid(_ => 9000) is { Item:10158700u, Count:3 } && RollPaid(_ => 9499) is { Item:10158700u, Count:3 }, "paid-row-3");
        Check(RollPaid(_ => 9500) is { Item:10305821u, Count:1 } && RollPaid(_ => 9999) is { Item:10305821u, Count:1 }, "paid-row-4");
        return "tayberrs-card-policy-selftest PASS pvf-weight95/5 counts36/29/22 wish-weights-1100/3000/5900,5200/2500/2300,7000/2000/1000 daily3 weekly6 extra";
    }
}
