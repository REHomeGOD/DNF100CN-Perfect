// FIX-0008. Positive-weight items from 100CN [booster info].
using System.Collections.Generic;
namespace FreshRoot;

internal static class PalaceGifts
{
    internal static bool AdventureBox(long id) => id is 490014756 or 490015955;
    internal static bool AdventureJade(long id) =>
        id is >=400410000 and <=400410002 or >=400410009 and <=400410062;

    // The two original [etc] pools each draw one jade. Check every
    // positive-weight ID before rolling, including the gift-only templates.
    // The six zero-weight rows in the middle are not possible rewards.
    internal static bool Incomplete(long id)
    {
        if (!AdventureBox(id)) return false;
        var catalog = MiangCatalog.Current;
        for (int item = 400410000; item <= 400410062; item++)
        {
            if (!AdventureJade(item)) continue;
            if (!catalog.IsOdd(item) || catalog.FindOdd(item) is not
                { Real:false, Rarity:2, Grade:1, Attach:"sealing", Mounts.Length:1 } odd ||
                odd.ItemId != item ||
                !catalog.Data.OddPools.TryGetValue($"0:{odd.Mounts[0]}:1", out var pool) ||
                !System.Array.Exists(pool, p => p.Weight > 0)) return true;
        }
        return false;
    }
    private static readonly HashSet<long> Boxes=[
        490014756,490015913,490015914,490015915,490015916,490015917,490015918,490015919,490015920,490015921,
        490015922,490015923,490015924,490015925,490015926,490015927,490015928,490015929,490015930,
        490015931,490015932,490015933,490015934,490015935,490015936,490015955,490015956,490015957,490016662,
        490016663,490016664,490016665,490016666,490016667,490016668,490016755,490016808,490016809,
        490016810,490016811,490016812,490016813,490016814,490016815,490016816,490016817,490016818,
        490016819,490016820,490016821,490016822,490016823,490016824,490016825,490016964,490017023,
        490017024,490017308,490017338,490017339,490017340,490017341,490017502,490017503,490017504,
        490017505,490017506,490017507,490017703,490017704,490017717,490017795,490019048,490019069,
        490019742,490020215,490020349,490020357,490020368,490020564,490021218,490021284,490021653,
        490021662,490022139,490022647,490023568,490024459,490025438,490707519,490707958,490708127,
        490708246,490708567,490708842,490709358,490711039,490711114,490711115,
    ];
    internal static bool Handles(long id)=>Boxes.Contains(id);
    internal static readonly HashSet<long> TownOnly=[490016964,490017338,490017339,490017340,490017341,490017502,490017503,490017504,490017505,490017506,490017507,490017703,490017704,490017717,490019069,490019742,490020357,490020368,490020564,490021218,490021662];
    internal static readonly HashSet<long> Cooldown=[490014756,490015955,490015928,490015929,490015930,490015931,490015932,490015933,490015934,490015935,490015936];
}
