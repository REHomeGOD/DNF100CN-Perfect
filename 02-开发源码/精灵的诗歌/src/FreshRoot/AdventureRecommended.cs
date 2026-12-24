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
    // 2026-12-25 整類審計補漏：三張 Lv100 支線劇情圖 400001383-385
    // （任務 12430-12432）不在表內，成長每週/戰令/土罐/公會推薦全不跳；
    // 96-99 級主線劇情圖（切斯特 291100426-434、100000006/156）同漏，
    // 且 Lv100 劇情圖原 level==100 門檻把 96-99 級通關擋在成長每週外。
    // 96 級起一律認推薦（拿門檻），95 級以下照舊不認這批圖。
    internal static bool RecommendedDungeon(uint dungeon, int level) => dungeon switch
    {
        4000 => level is >= 25 and <= 86,
        11006 => level == 60,
        11007 => level is >= 65 and <= 70,
        5109 or 5110 or 5111 or 5112 => level is >= 86 and <= 88,
        5113 or 5114 => level == 86,
        100000002 or 100000003 or 100000151 or
        100000195 or 100000196 or 100000197 or
        100000286 or 100000287 or
        100000006 or 100000156 or
        >= 291100426 and <= 291100434 => level is >= 96 and <= 100,
        // Use the 144 actual world-map 182 routes, not the numeric span:
        // there are unrelated maps and dungeons in the gaps.
        _ when StormLane.Is(dungeon) => level is >= 96 and <= 100,
        100000176 or 100000177 or
        100000178 or 100000179 or 100000180 or 100000181 or 100000199 or
        100000209 or 100000210 or 100000211 or 100000212 or 100000214 or 100000215 or
        // 希洛克劇情 325-329/336-339、流放者劇情 491-500/555-559、
        // 黑鴉劇情 618-629/655、奧茲瑪劇情 2474-2489（498 原已在表內）、
        // Lv100 支線劇情 400001383-385。
        >= 100000325 and <= 100000329 or >= 100000336 and <= 100000339 or
        >= 100000491 and <= 100000500 or >= 100000555 and <= 100000559 or
        >= 100000618 and <= 100000629 or 100000655 or
        >= 100002474 and <= 100002489 or
        100000522 or 100000523 or 100000524 or 100000525 or
        100002511 or 100002512 or
        >= 400001383 and <= 400001385 => level is >= 96 and <= 100,
        _ => false
    };

    internal static string RecommendedSelfTest()
    {
        // 2026-12-24 今日通關證據：劇情版 Lv100 圖須計入每週推薦，
        // 試煉/低等/成長資源/聖域活動本不計。
        // 2026-12-25：三張 Lv100 支線劇情 400001383-385 補入；
        // 96-99 級通關劇情本拿掉 level==100 門檻一併計（95 級不計），
        // 96-99 主線劇情圖 291100426-434、100000006/156 補入。
        uint[] proper100 =
        [
            100000325, 100000326, 100000327, 100000328, 100000329,
            100000491, 100000492, 100000493, 100000494, 100000495, 100000498,
            100000618, 100000619, 100000620, 100000621, 100000622, 100000623,
            100002474, 100002482, 100002489, 100000151, 100000214,
            400001383, 400001384, 400001385,
        ];
        foreach (uint dungeon in proper100)
            if (!RecommendedDungeon(dungeon, 100))
                throw new InvalidOperationException("growth-selftest FAIL proper100 " + dungeon);
        uint[] notProper = [51, 100000163, 100000175, 100000194, 400002101, 400002112];
        foreach (uint dungeon in notProper)
            if (RecommendedDungeon(dungeon, 100))
                throw new InvalidOperationException("growth-selftest FAIL not-proper " + dungeon);
        // 96-99 級：Lv100 劇情/支線圖與 96-99 主線劇情圖全計，95 級不計。
        uint[] proper96 =
        [
            100000326, 100000176, 100000178, 400001383, 400001384, 400001385,
            291100426, 291100430, 291100431, 291100434, 100000006, 100000156,
            100000196, 100000286,
        ];
        foreach (uint dungeon in proper96)
            foreach (int level in new[]{96, 97, 98, 99})
                if (!RecommendedDungeon(dungeon, level))
                    throw new InvalidOperationException(
                        "growth-selftest FAIL proper96 " + dungeon + "@" + level);
        if (RecommendedDungeon(100000326, 95) || RecommendedDungeon(400001383, 95) ||
            RecommendedDungeon(291100426, 95) || !RecommendedDungeon(100000286, 96))
            throw new InvalidOperationException("growth-selftest FAIL level-range");
        return "growth-selftest PASS recommended-lv100-story proper100/not-proper/level-range/side-story/96-99";
    }
}
