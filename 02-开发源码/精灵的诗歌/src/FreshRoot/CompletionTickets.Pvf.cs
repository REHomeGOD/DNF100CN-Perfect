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
        foreach(var (item,extra) in NativeCouponsCN.Data)
        {
            if(extra.Page!=0)continue;
            Active.TryAdd(item,new(extra.Level,extra.Stage,extra.Slot,extra.Quests,extra.Single));
            Reserved.Remove(item);
        }
    }

    internal static bool VillageOnly(long item) => item is
        10158900 or 10314891 or >=10303916 and <=10303919 or
        >=10318999 and <=10319003 or 490009878 or 490025823 or 490025824 or 490025829 or
        >=490710143 and <=490710145 or >=490711256 and <=490711258 or
        10150752 or 10150753 or 10157473 or 10157835 or 10159052 or 10308253 or
        >=490023160 and <=490023163 or 490704510 or 490704511 or 490704545 or
        >=490705636 and <=490705638;

    internal static bool JobAllowed(long item,int job) => item switch
    {
        10006633 => job is >=0 and <=7,
        10150753 => job!=15,
        _ => true
    };

    internal static bool JobAllowed(uint jobs, int job) => jobs == 0 || (jobs >> job & 1) != 0;
    internal static bool Kept(long item) => Reserved.Contains(item);
    internal static bool Protect(long item) => Active.ContainsKey(item) || Reserved.Contains(item);
    internal static bool Single(long item) => Active.TryGetValue(item, out var rule) && rule.Single;
}
