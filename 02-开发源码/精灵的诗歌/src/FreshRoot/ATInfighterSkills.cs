#nullable enable
using System;
using System.Collections.Generic;

namespace FreshRoot;

// CN115 ATPriest [growtype 6]. Job 14 and the low nibble must match.
// Number 486 also exists under other job-specific tables.
internal static class ATInfighterSkills
{
    internal const int Job = 14, Branch = 5;
    internal const int First = 307, Second = 313, Third = 316, Buff = 299;

    internal static bool Owns(int job, int id) =>
        job == Job && (id is >= 284 and <= 319 or 486);

    internal static bool Available(int job, byte grow) =>
        job == Job && (grow & 15) == Branch && (grow >> 4) <= 3 &&
        SkillBranches.HasBranch(job, Branch);

    // Used by the C38 event credit path and by optional same-assembly consumers.
    // A passive, an unlearned skill or a rank from another stage cannot be cast.
    // Check a live contract only when the learned rank depends on it.
    internal static bool CanCast(CharRow row, int skill, CharStore? store = null)
    {
        if (!Owns(row.Job, skill) || Rule(skill).BaseCooldownMs == 0) return false;
        var grow = CharStore.GetGrowType(row);
        if (!Available(row.Job, grow) ||
            SkillBranches.Get(row.Job, skill, grow) is not { Active: true, GrowMax0: > 0 } def ||
            (skill == First && ((grow >> 4) < 1 || row.Level < 50)) ||
            (skill == Second && ((grow >> 4) < 2 || row.Level < 85)) ||
            (skill == Third && ((grow >> 4) != 3 || row.Level < 100))) return false;
        var learned = CharStore.GetSkills(row);
        if (!learned.TryGetValue(skill, out var rank) || rank.Level < 1) return false;
        int level = Math.Min(100, row.Level);
        if (rank.Level > SkillCatalog.Cap(def, level) &&
            (rank.Level > SkillCatalog.Cap(def, level + 5) || store == null ||
             store.PremiumExpirations(row.AccountId).GetValueOrDefault((byte)27) <=
                DateTimeOffset.UtcNow.ToUnixTimeSeconds())) return false;
        if ((def.Prereq.Length & 1) != 0) return false;
        for (int i = 0; i < def.Prereq.Length; i += 2)
            if (!learned.TryGetValue(def.Prereq[i], out var pre) || pre.Level < def.Prereq[i + 1])
                return false;
        return true;
    }

    // Base PvE values only. Gauge and Rate are the native per-skill table entries,
    // not an award for a cast. Misses, hit count and animation timing are client state.
    internal readonly record struct ActionInfo(int BaseCooldownMs, int Cubes,
        int Gauge, int Rate, bool Aggressive);

    private static ActionInfo Rule(int skill) => skill switch
    {
        286 => new(5000, 0, 94, 0, false), // 双刺拳
        287 => new(2000, 0, 75, 0, false), // 上勾拳
        288 => new(1500, 0, 0, 0, false), // 摆步
        290 => new(5000, 0, 63, 0, false), // 螺旋直拳
        291 => new(5000, 0, 63, 0, false), // 抓取重击
        292 => new(5000, 0, 63, 0, false), // 圣拳连击
        293 => new(4000, 0, 150, 0, false), // 闪避步
        294 => new(6000, 0, 225, 0, false), // 腹部重击
        295 => new(7000, 0, 60, 0, false), // 侧击拳
        297 => new(12000, 0, 357, 0, true), // 圣拳锤击
        298 => new(7000, 0, 75, 0, false), // 幻影直拳
        299 => new(5000, 0, 0, 0, false), // 神体合一
        300 => new(25000, 0, 595, 0, true), // 蓄劲轰拳
        301 => new(8000, 0, 71, 0, false), // 旋风冲拳
        302 => new(12000, 1, 40, 0, false), // 极速飓风拳
        303 => new(20000, 1, 86, 0, false), // 瞬闪袭拳
        304 => new(20000, 1, 179, 0, false), // 神圣组合拳
        305 => new(50000, 2, 714, 0, true), // 巨力炮拳
        307 => new(135000, 5, 255, 0, false), // 泯灭之怒
        308 => new(30000, 1, 58, 8, false), // 风暴猛击
        309 => new(50000, 3, 714, 0, true), // 拳震八方
        311 => new(50000, 3, 238, 0, true), // 怒气贯地击
        312 => new(50000, 5, 238, 11, true), // 致命冲拳
        313 => new(170000, 10, 74, 0, true), // 炽拳 : 以暴制暴
        315 => new(60000, 7, 238, 0, false), // 圣光三重破
        316 => new(270000, 15, 1400, 0, false), // 意志之拳 : 与神同行
        _ => default
    };

    // [consume item] 3037. Match the existing C18 receipt; never deduct here.
    internal static int CubeCost(int job, int skill) =>
        Owns(job, skill) && SkillBranches.HasBranch(Job, Branch) ? Rule(skill).Cubes : 0;

    private static bool HasPassive(CharRow row, int id)
    {
        byte grow = CharStore.GetGrowType(row);
        return Available(row.Job, grow) &&
            SkillBranches.Get(Job, id, grow) is { Active: false, GrowMax0: > 0 } def &&
            row.Level >= def.RequiredLevel && CharStore.GetSkills(row).TryGetValue(id, out var learned) &&
            learned.Level > 0 && learned.Level <= def.GrowMax0;
    }

    // For the same-assembly skill chooser. Call after resolving the real target and
    // native cooldown. This is not a C38 rejection rule: the packet has no target position.
    internal static bool TryAction(CharRow row, int skill, CharStore? store, bool hasTargetIn400Px,
        out ActionInfo action)
    {
        action = default;
        if (!CanCast(row, skill, store)) return false;
        // [MyWay] static[0] = 400. Without MyWay, BodyBlow has no target requirement.
        if (skill == 294 && !hasTargetIn400Px && HasPassive(row, 314)) return false;
        action = Rule(skill);
        if (!HasPassive(row, 285)) action = action with { Gauge = 0, Rate = 0 };
        return true;
    }

    // CancelData.cos contains two distinct categories. Follow-up uppercut 289 is
    // a passive hit, never a command. Buff 299 is outside both categories.
    private static bool InGrowthGroup(int id) => id is
        286 or 287 or 288 or 289 or 290 or 291 or 292 or 293 or 294 or 295 or
        298 or 301 or 302 or 303 or 304 or 307 or 308 or 315 or 316;

    // CN100 indices from the merged ATPriestCustomData table. Observe an existing
    // offset event; advancing a timer or just knowing a skill number is insufficient.
    private static string? CancelOffset(int skill, int motion, int eventFrame) =>
        (skill, motion, eventFrame) switch
    {
        (286, 400, 5) => "WillOfFistCancelTiming",
        (287, 407, 3) => "WillOfFistCancelTiming",
        (290, 414, 2) => "WillOfFistCancelTiming",
        (292, 415, 9) => "WillOfFistCancelTiming",
        (294, 416, 1) => "WillOfFistCancelTiming",
        (295, 418, 1) => "WillOfFistCancelTiming",
        (295, 419, 4) => "WillOfFistCancelTiming",
        (298, 426, 3) => "WillOfFistCancelTiming",
        (301, 429, 5) => "WillOfFistCancelTiming",
        (302, 433, 4) => "WillOfFistCancelTiming",
        (302, 434, 11) => "WillOfFistCancelTiming",
        (293, 436, 1) => "WillOfFistCancelTiming",
        (303, 441, 1) => "CancelHollowBack",
        (303, 442, 3) => "WillOfFistCancelTiming",
        (304, 445, 2) => "WillOfFistCancelTiming",
        (307, 463, 4) => "WillOfFistCancelTiming",
        (308, 468, 3) => "WillOfFistCancelTiming",
        (308, 469, 15) => "WillOfFistCancelTiming",
        (308, 470, 15) => "WillOfFistCancelTiming",
        (315, 471, 15) => "WillOfFistCancelTiming",
        (291, 508, 12) => "WillOfFistCancelTiming",
        _ => null
    };

    internal static bool CanCancelInto(CharRow row, int current, int next, CharStore? store,
        string? offset, int state, int substate, bool hasTargetIn400Px,
        int motion = -1, int eventFrame = -1)
    {
        if (!InGrowthGroup(current) ||
            !(InGrowthGroup(next) || Rule(next).Aggressive) ||
            !TryAction(row, next, store, hasTargetIn400Px, out _)) return false;
        if (current == 289)
        {
            if (!HasPassive(row, 289) || !CanCast(row, 287, store)) return false;
        }
        else if (!CanCast(row, current, store)) return false;
        if (current == 288) return true;
        if (next == 288 && current is
            286 or 287 or 289 or 290 or 292 or 293 or 294 or 295 or 298 or 301 or
            302 or 303 or 304 or 308 or 315) return true;
        if (offset == null || offset != CancelOffset(current, motion, eventFrame)) return false;
        if (offset == "WillOfFistCancelTiming") return true;
        return current == 303 && state == 303 && substate == 3 && offset == "CancelHollowBack";
    }
}
