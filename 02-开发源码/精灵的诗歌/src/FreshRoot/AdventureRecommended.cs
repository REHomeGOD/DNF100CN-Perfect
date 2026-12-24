using System;

namespace FreshRoot;

internal static partial class AdventureRules
{
    // Explicit [recommended level] in the 100CN .dgn records indexed by
    // list/dungeon.lst. Never turn a minimum or EXP basis into a range.
    // Lv100 例外（2026-12-24 實測）：原表只收了普通版 100000498/214/215 等
    // 少數圖，希洛克/流放者/黑鴉/奧茲瑪的劇情版同圖（StoryEntry 門檻
    // Lv100、basis Lv100）整批漏收，滿級角色刷劇情圖每週推薦任務永遠 0。
    // 本服計數從寬（加速本、練級主線本都已計入），劇情版與普通版同圖
    // 一併認 Lv100 推薦；試煉/場景（100000163-165、175、194）、成長資源
    // （400002101-104，自有每日任務）、活動本（聖域 400002112-117）不認。
    internal static bool RecommendedDungeon(uint dungeon, int level) => dungeon switch
    {
        4000 => level is >= 25 and <= 86,
        11006 => level == 60,
        11007 => level is >= 65 and <= 70,
        5109 or 5110 or 5111 or 5112 => level is >= 86 and <= 88,
        5113 or 5114 => level == 86,
        100000002 or 100000003 or 100000151 or
        100000195 or 100000196 or 100000197 or
        100000286 or 100000287 => level is >= 96 and <= 100,
        // Use the 144 actual world-map 182 routes, not the numeric span:
        // there are unrelated maps and dungeons in the gaps.
        _ when StormLane.Is(dungeon) => level is >= 96 and <= 100,
        100000176 or 100000177 => level is >= 98 and <= 100,
        100000178 or 100000179 or 100000180 or 100000181 or 100000199 or
        100000209 or 100000210 or 100000211 or 100000212 or 100000214 or 100000215 or
        // 希洛克劇情 325-329/336-339、流放者劇情 491-500/555-559、
        // 黑鴉劇情 618-629/655、奧茲瑪劇情 2474-2489（498 原已在表內）。
        >= 100000325 and <= 100000329 or >= 100000336 and <= 100000339 or
        >= 100000491 and <= 100000500 or >= 100000555 and <= 100000559 or
        >= 100000618 and <= 100000629 or 100000655 or
        >= 100002474 and <= 100002489 or
        100000522 or 100000523 or 100000524 or 100000525 or
        100002511 or 100002512 => level == 100,
        _ => false
    };

    internal static string RecommendedSelfTest()
    {
        // 2026-12-24 今日通關證據：劇情版 Lv100 圖須計入每週推薦，
        // 試煉/低等/成長資源/聖域活動本不計，Lv99 刷 Lv100 圖不計。
        uint[] proper100 =
        [
            100000325, 100000326, 100000327, 100000328, 100000329,
            100000491, 100000492, 100000493, 100000494, 100000495, 100000498,
            100000618, 100000619, 100000620, 100000621, 100000622, 100000623,
            100002474, 100002482, 100002489, 100000151, 100000214,
        ];
        foreach (uint dungeon in proper100)
            if (!RecommendedDungeon(dungeon, 100))
                throw new InvalidOperationException("growth-selftest FAIL proper100 " + dungeon);
        uint[] notProper = [51, 100000163, 100000175, 100000194, 400002101, 400002112];
        foreach (uint dungeon in notProper)
            if (RecommendedDungeon(dungeon, 100))
                throw new InvalidOperationException("growth-selftest FAIL not-proper " + dungeon);
        if (RecommendedDungeon(100000326, 99) || !RecommendedDungeon(100000286, 96) ||
            RecommendedDungeon(100000286, 95))
            throw new InvalidOperationException("growth-selftest FAIL level-range");
        return "growth-selftest PASS recommended-lv100-story proper100/not-proper/level-range";
    }
}
