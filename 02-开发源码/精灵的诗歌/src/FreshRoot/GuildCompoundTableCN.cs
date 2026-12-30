#nullable enable
using System;
using System.Collections.Generic;

namespace FreshRoot;

// CN100 etc/guilddungeoncompound.etc + equipment/character/common/flag + stackable/flaggem.
// Inputs and tier coefficients only. A supply bag does not define the within-tier draw.
internal static class GuildCompoundTableCN
{
    internal readonly record struct Rule(int MaxCount, int NextGrade, int PerItem, int Product);

    // 500380000 has [flag compound impossible]. Job-specific gems are outside the common set.
    internal static int Grade(int op, long item) => (op, item) switch
    {
        (829, 90000 or 90010 or 90020 or 90030 or 90040 or 90050 or 90060 or 90070 or 90080 or 90090 or 90100 or 90110 or 90120) => 0,
        (829, 90001 or 90011 or 90021 or 90031 or 90041 or 90051 or 90061 or 90071 or 90081 or 90091 or 90101 or 90111 or 90121) => 1,
        (829, 90002 or 90012 or 90022 or 90032 or 90042 or 90052 or 90062 or 90072 or 90082 or 90092 or 90102 or 90112 or 90122) => 2,
        (829, 90003 or 90013 or 90023 or 90033 or 90043 or 90053 or 90063 or 90073 or 90083 or 90093 or 90103 or 90113 or 90123) => 3,
        (858, 100380017 or >= 100380021 and <= 100380025) => 0,
        (858, 100380018 or >= 100380026 and <= 100380030) => 1,
        (858, 100380019 or >= 100380031 and <= 100380037) => 2,
        (858, 100380020 or >= 100380038 and <= 100380050) => 3,
        (858, >= 100380051 and <= 100380063) => 6,
        (858, _) when CareerMedal(item) => CareerGrade,
        _ => -1
    };

    // 职业勋章为传说品级，客户端按品级归入同一档。
    internal const int CareerGrade = 6;
    internal static bool CareerMedal(long item) =>
        item is >= 260923001 and <= 260923329 && ModCatalog.Flag(item) is { Rarity: CareerGrade };

    internal static bool TryRule(int op, int grade, int count, out Rule rule)
    {
        rule = default;
        var (limit, next, perItem) = (op, grade) switch
        {
            (829, 0) => (4, 1, 2000),
            (829, 1) => (4, 2, 1500),
            (829, 2) => (4, 3, 750),
            (829, 3) => (2, 3, 0),
            (858, 0) => (4, 1, 2500),
            (858, 1) => (4, 2, 2000),
            (858, 2) => (4, 3, 1000),
            (858, 3) => (4, 6, 500),
            (858, 6) => (2, 6, 0),
            _ => (0, 0, 0)
        };
        if (count < 2 || count > limit) return false;
        // Preserve the value before display rounding. C829 only shows qualitative text.
        rule = new Rule(limit, next, perItem, count * perItem);
        return true;
    }

    // Use the four original indices, including holes. Do not mutate the caller's inventory.
    internal static bool TryMaterials(int op, int grade, int count, ReadOnlySpan<int> slots,
        IReadOnlyList<CharStore.MedalItem> inventory, out Rule rule)
    {
        rule = default;
        if (slots.Length != 4 || inventory is null || inventory.Count > 112 ||
            !TryRule(op, grade, count, out var expected)) return false;
        Span<byte> needed = stackalloc byte[112];
        needed.Clear();
        int pending = 0;
        foreach (int slot in slots)
        {
            if (slot == -1) continue;
            if ((uint)slot >= 112 || (op == 829) != (slot >= 56)) return false;
            if (++needed[slot] > 1 && op == 858) return false;
            ++pending;
        }
        if (pending != count) return false;
        foreach (var item in inventory)
        {
            if (item is null || (uint)item.Slot >= 112) return false;
            byte amount = needed[item.Slot];
            if (amount == byte.MaxValue) return false;
            needed[item.Slot] = byte.MaxValue;
            if (amount == 0) continue;
            if (Grade(op, item.Item) != grade || item.Count < amount ||
                item.Count > (op == 858 ? 1 : MedalDaphne.GuildGemLimit) || item.Upgrade != 0 ||
                (item.Gems != "" && (op != 858 || item.Gems != "0000000000000000"))) return false;
            pending -= amount;
        }
        if (pending != 0) return false;
        rule = expected;
        return true;
    }
}
