// 100CN FIX-0007 / FIX-0008. See 41-任务完成券.tsv for the original entries.
// Retain the existing solo growth tickets. Limited events are not reactivated.
using System.Collections.Generic;
namespace FreshRoot;

internal static class CompletionTickets
{
    internal sealed record Rule(int Level, int Stage, int SlotBit, uint[] Quests, bool Single, uint Jobs = 0);
    internal static readonly Dictionary<long, Rule> Active = new()
    {
        // 035C457A / 035C4652 / 035C4728 select 0xf1 for [third awaken clear].
        // The 100-level gate comes from the awakening profile. Stack limit is 100.
        [10314891] = new(0, 3, 0, [], false),
        [490009879] = new(87, 0, 0, [2900], false),
        [490009881] = new(87, 0, 0, [2900], false),
        [10158900] = new(90, 0, 16, [2635, 2636], true),
        [10303916] = new(75, 2, 0, [], true),
        [10303917] = new(60, 0, 1, [674, 649], true),
        [10303918] = new(65, 0, 2, [675, 650], true),
        [10303919] = new(90, 0, 16, [2635, 2636], true),
        [10318999] = new(50, 1, 0, [], true),
        [10319000] = new(75, 2, 0, [], true),
        [10319001] = new(60, 0, 1, [674, 649], true),
        [10319002] = new(65, 0, 2, [675, 650], true),
        [10319003] = new(90, 0, 16, [2635, 2636], true),
        [490009878] = new(90, 0, 16, [2635, 2636], true),
        [490025821] = new(50, 1, 0, [], false),
        [490025823] = new(60, 0, 1, [674, 649], true),
        [490025824] = new(65, 0, 2, [675, 650], true),
        [490025826] = new(75, 2, 0, [], false),
        [490025829] = new(90, 0, 16, [2635, 2636], true),
        [490025838] = new(100, 0, 0, [2670, 2671, 2672, 2673, 2674], false),
        [490710141] = new(50, 1, 0, [], false),
        [490710142] = new(75, 2, 0, [], false),
        [490710143] = new(60, 0, 1, [674, 649], false),
        [490710144] = new(65, 0, 2, [675, 650], false),
        [490710145] = new(90, 0, 16, [2635, 2636], false),
        [490711254] = new(50, 1, 0, [], false),
        [490711255] = new(75, 2, 0, [], false),
        [490711256] = new(60, 0, 1, [674, 649], false),
        [490711257] = new(65, 0, 2, [675, 650], false),
        [490711258] = new(90, 0, 16, [2635, 2636], false),
    };

    private static readonly HashSet<long> Reserved = new()
    {
        10005434, 10158961, 10301411, 490000153, 490006080, 490006081,
        490006082, 490016791, 490017396,
    };

    static CompletionTickets()
    {
        foreach (var row in TicketTablesCN.Completion)
            foreach (long item in row.Items)
                Active.TryAdd(item, new(row.Level, row.Stage, row.SlotBit, row.Quests, false, row.Jobs));
        foreach (long item in TicketTablesCN.Kept) Reserved.Add(item);
    }

    internal static bool JobAllowed(uint jobs, int job) => jobs == 0 || (jobs >> job & 1) != 0;
    internal static bool Kept(long item) => Reserved.Contains(item);
    internal static bool Protect(long item) => Active.ContainsKey(item) || Reserved.Contains(item);
    internal static bool Single(long item) => Active.TryGetValue(item, out var rule) && rule.Single;
}
