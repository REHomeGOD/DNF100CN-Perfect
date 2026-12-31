#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class GameServer
{
    // C16: call only for an independent WDM destination, after the common
    // StoryEntry gates and before changing the session or accepting a quest.
    private bool TryQuoteTimeRift(GameSession s, uint dungeon, StoryEntry.Door? admission,
        out int[] cost, out string reason)
    {
        cost = Array.Empty<int>();
        reason = "请从对应地区的裂缝入口重新选择地下城。";
        (uint gate, int invitations) = dungeon switch
        {
            7542 => (15u, 22),
            7527 => (17u, 24),
            7530 => (19u, 26),
            7533 => (32u, 28),
            7539 => (39u, 30),
            7191 => (49u, 40),
            _ => (0u, 0)
        };
        if (gate == 0 || admission == null || admission.Gate != gate ||
            s.Phase != "Town" || s.Selected is not { } row || !CurrentPlayer(s) ||
            s.SpecialRunKind != 0 || s.SpecialRunPartyId != 0 ||
            StoryEntry.At(s.Town, s.Area)?.Id != gate)
            return false;

        if (s.PartyId != 0)
        {
            var members = _parties.Members(s.PartyId);
            if (members.Count != 1 || members[0].Item1 != s.Account || members[0].Item2 != (uint)row.Id)
            {
                reason = "请单人进入裂缝。";
                return false;
            }
        }

        // LinkedAdmission owns the level, completion, difficulty and fatigue
        // fields. The same unscaled StartCost is passed to PrepareQuestDungeon.
        if (admission.FixedDifficulty != (dungeon == 7191 ? 4 : 2) ||
            admission.StartCost != (dungeon == 7191 ? 8 : 1) ||
            StoryEntry.Check(s, admission, 1, (byte)admission.FixedDifficulty) != null)
            return false;

        int required = GmPanelRates.Cost(admission.StartCost);
        if (required > 0 && CharStore.GetFatigue(row) < required)
        {
            reason = $"本次进入裂缝需要 {required} 点疲劳值。";
            return false;
        }
        if (GmPanelRates.FreeTickets)
        {
            reason = string.Empty;
            return true;
        }
        return CharStore.TryTimeRiftPrice(row, dungeon, invitations, out cost, out reason);
    }
}

public sealed partial class CharStore
{
    private const int TimeRiftInvitation = 3330;
    private const int TimeRiftStone = 10305821;
    private const int MetroRiftPass = 490701702;

    // CN100 freepassitem.etc. Keep script order inside each cost group.
    // 单次券只代替对应消耗；超·星空使用普通星空券仍需另付两枚灵石。
    // freepassitem.etc [hell freepass item] 全 18 種，照總表順序（048 補
    // 2749403/2749501/2749535 黄金之破魔石與 10002197）。
    private static readonly int[] TimeRiftHellPasses =
        [
        10161613,10307590,10300886,8272,8376,8247,10307420,490703079,490010242,
        2749403,2749501,2682582,2749535,2749911,10002090,10002197,10002586,490000338
    ];
    private static readonly int[] TimeRiftCosmoPasses =
        [
        10310199,10313419,10313636,490703919,490704394,490705058,490705255,490013630,490013690,
        490013738,490013645,490013949,490013988,490014063,490014082,490014196,490014207,490014261,
        490013220,490014271,490705105,490014279,490014313,490014339,490014154,490013975,490705266,
        490705587,490013521,490013000,490704602,490013128,490013157,490014233,490013872
    ];
    // [hell legend freepass item] 照總表順序；10307371 無名稱不認（048），
    // 補 490703080（日刪）。
    private static readonly int[] TimeRiftStarPasses =
        [
        10306033,490703080,490703917,490704392,490013701,490011478,490011805,490012999,490013127,
        490703099,10307652
    ];
    // detectionstone.etc [detection stone list] 靈石 2 種可混扣，活動石先扣。
    private static readonly int[] TimeRiftSpiritStones = [490013823,TimeRiftStone];

    private static bool TimeRiftDaily(long item) => item is
        10161613 or 10300886 or 490703079 or 490703919 or 490704394 or
        490705058 or 490705255 or 490703917 or 490704392 or 490703080;

    private static bool TimeRiftWeekly(long item) => item == 490013630;

    private static bool TimeRiftMaterials(long item) => item is
        TimeRiftInvitation or TimeRiftStone or MetroRiftPass or
        10161613 or 10300886 or 8272 or 8376 or 10307420 or 490703079 or
        490703919 or 490704394 or 490705058 or 490705255 or 490013630 or 490013872 or
        10306033 or 490703917 or 490704392 or 490703099 or
        2749403 or 2749501 or 2749535 or 10002197 or 490703080 or 490013823;

    private static bool TimeRiftQuestItems(long item) => item is
        8247 or 2682582 or 2749911 or 10002090 or 10002586 or 490000338 or
        10305616 or 10305617 or 10305893 or 10306750 or 10309040 or 10309041;

    // Quote only. GetInventory filters expired daily/weekly stock. The normal
    // C16 transaction rechecks the unlocked stacks before its single commit.
    internal static bool TryTimeRiftPrice(CharRow row, uint dungeon, int invitations,
        out int[] cost, out string reason)
    {
        var bag = GetInventory(row);
        bool Available(int item, int count = 1)
        {
            foreach (var part in bag)
            {
                if (part.ItemId != item || part.Count <= 0 || LockedInBag(row, part.Slot)) continue;
                if (part.Count >= count) return true;
                count -= (int)part.Count;
            }
            return false;
        }

        cost = Array.Empty<int>();
        reason = string.Empty;
        if (dungeon == 7539 && Available(MetroRiftPass))
        {
            cost = [MetroRiftPass, 1];
            return true;
        }

        int stones = 0;
        int ticket = 0;
        if (dungeon == 7191)
        {
            ticket = Array.Find(TimeRiftCosmoPasses, item => Available(item));
            if (ticket != 0)
            {
                cost = [ticket, 1];
                return true;
            }
            ticket = Array.Find(TimeRiftStarPasses, item => Available(item));
            stones = ticket == 0 ? 4 : 2;
        }

        // 10161613 is restricted to areas before Metro Center by the item
        // description. WDM 49 is also explicitly excluded in freepassitem.etc.
        if (ticket == 0)
            ticket = Array.Find(TimeRiftHellPasses, item =>
                (item != 10161613 || dungeon is 7542 or 7527 or 7530 or 7533) && Available(item));

        int quantity = 1;
        if (ticket == 0)
        {
            if (!Available(TimeRiftInvitation, invitations))
            {
                reason = dungeon == 7191
                    ? "超·星空裂缝需要 40 张深渊派对邀请函和 4 个星空深渊灵石，或使用相应通行证。请检查背包锁定。"
                    : $"时空裂缝需要 {invitations} 张深渊派对邀请函或可用通行证。请检查背包锁定。";
                return false;
            }
            ticket = TimeRiftInvitation;
            quantity = invitations;
        }
        if (stones == 0)
        {
            cost = [ticket, quantity];
            return true;
        }
        // 靈石兩種可混扣、全有全無（扣費端 ConsumeQuestItems 逐項驗證）。
        var parts = new List<int> { ticket, quantity };
        int leftStones = stones;
        foreach (int stone in TimeRiftSpiritStones)
        {
            long held = bag.Where(p => p.ItemId == stone && p.Count > 0 && !LockedInBag(row,p.Slot))
                .Sum(p => Math.Min(p.Count,leftStones));
            int use = (int)Math.Min(held,leftStones);
            if (use > 0) { parts.Add(stone); parts.Add(use); leftStones -= use; }
            if (leftStones == 0) break;
        }
        if (leftStones != 0)
        {
            reason = $"本次进入超·星空裂缝还需配备 {stones} 个星空深渊灵石。请检查背包锁定。";
            return false;
        }
        cost = parts.ToArray();
        return true;
    }
}
