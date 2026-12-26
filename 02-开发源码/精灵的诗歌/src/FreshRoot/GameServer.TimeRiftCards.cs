using System;
using System.Collections.Generic;

namespace FreshRoot;

public sealed partial class GameServer
{
    // CN100 independent_drop_card.etc, rows 553-564 and 570-574.
    // Each has identical rates across all five difficulties and quantity 1.
    // Roll once on the accepted C39, alongside the normal monster loot.
    private static void AppendTimeRiftCard(List<(long Item, long Count)> loot, GameSession s,
        ushort actor, uint monster, Random random)
    {
        // Only these three rifts have positive rows missing from the shared table.
        // Their 17 monsters each appear once, in the last room before the boss.
        // TimeRifts.OnRoute verifies this exact paid visit and loaded room.
        if (s.DungeonId is not (7527 or 7530 or 7539) || s.DungeonDifficulty > 4 ||
            s.PlayerDead || s.SettlementStarted || s.SettlementPublished ||
            loot.Count >= byte.MaxValue || !TimeRifts.OnRoute(s)) return;

        var (item, rate) = (s.DungeonId, s.MapId, actor, monster) switch
        {
            (7527, 80122, 434, 66024) => (3762, 4000), // 553
            (7527, 80128, 431, 66025) => (3764, 4000), // 554
            (7527, 80134, 438, 66026) => (3766, 150), // 555
            (7527, 80140, 421, 66027) => (3768, 1000), // 556
            (7527, 80146, 437, 66028) => (3770, 4000), // 557
            (7527, 80152, 436, 66029) => (3772, 150), // 558
            (7527, 80158, 430, 66030) => (3774, 300), // 559
            (7527, 80164, 432, 66031) => (3776, 1000), // 560
            (7530, 80182, 429, 66032) => (3794, 500), // 561
            (7530, 80188, 433, 66033) => (3796, 500), // 562
            (7530, 80194, 430, 66034) => (3798, 1000), // 563
            (7530, 80200, 443, 66035) => (3800, 500), // 564
            (7539, 80260, 435, 66041) => (10159169, 100), // 570
            (7539, 80266, 424, 66042) => (10159174, 100), // 571
            (7539, 80272, 428, 66043) => (10159177, 100), // 572
            (7539, 80278, 431, 66044) => (10159181, 100), // 573
            (7539, 80284, 440, 66045) => (10159185, 100), // 574
            _ => (0, 0)
        };
        if (rate > 0 && !loot.Exists(entry => entry.Item == item) && random.Next(1_000_000) < rate)
            loot.Add((item, 1));
    }
}
