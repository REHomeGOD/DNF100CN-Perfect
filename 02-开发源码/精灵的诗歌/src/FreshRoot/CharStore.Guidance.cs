#nullable enable annotations
using System;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal const uint WisdomDungeon = 100000151;
    internal const uint WatcherDungeon = 100002511;
    internal const uint EndDungeon = 100002512;
    internal const int WatcherCap = 300000;
    internal const int EndCost = 100000;
    private const int WisdomFatigue = 8;

    internal static int WatcherGauge(CharRow row) =>
        ReadWatcherGauge(JsonNode.Parse(row.StateJson)!.AsObject());

    private static int ReadWatcherGauge(JsonObject state)
    {
        if (state["watcher_gauge"] == null) return 0;
        return state["watcher_gauge"] is JsonValue v && v.TryGetValue<int>(out int amount) &&
            amount is >= 0 and <= WatcherCap ? amount : -1;
    }

    // 12483 awards an actual usable item. It is not an automatic credit at
    // quest completion. Keep the box if the whole amount would not fit.
    internal CharRow? OpenWatcherBox(CharRow row,int slot,long item,out string reason)
    {
        reason="本版尚未接入这个礼盒的活动来源。";
        int amount = GuidanceItems.Charge(item);
        if (amount<=0) return null;
        // 凝視禮盒常開：不綁活動開關，城鎮內即可使用（上限/冷卻/鎖格仍驗）。
        reason="请检查礼盒所在的格子和道具锁。";
        if (slot < 3 || !AllowedBagPosition(row,item,slot)) return null;
        var inv = GetInventory(row);
        if (inv.Count(x => x.Slot == slot) != 1) return null;
        int at = inv.FindIndex(x => x.Slot == slot && x.ItemId == item && x.Count > 0);
        if (at < 0) return null;
        var state = JsonNode.Parse(row.StateJson)!.AsObject();
        int before = ReadWatcherGauge(state);
        if (LockedForCraft(state,slot)) return null;
        reason="凝视之光余额异常，请检查角色状态。";
        if (before<0) return null;
        reason=$"当前有 {before} 点，增加 {amount} 点会超过 {WatcherCap} 点上限。";
        if (before>WatcherCap-amount) return null;
        int delay=GuidanceItems.BoxCooldown(item);
        if (delay>0)
        {
            long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            reason="礼盒正在冷却，请稍后再试。";
            if (state["watcher_box_ready"] is JsonValue next &&
                (!next.TryGetValue<long>(out long ready) || ready>now)) return null;
            state["watcher_box_ready"]=now+delay;
        }
        reason="余额没有保存，请重新使用。";
        if (inv[at].Count > 1) inv[at] = (slot, item, inv[at].Count - 1);
        else
        {
            inv.RemoveAt(at);
            if (!ClearBagPosition(state, row, slot, false)) return null;
        }
        state["watcher_gauge"] = before + amount;
        return CommitCharacterState(row, WithInventory(state.ToJsonString(), inv));
    }

    // freepassitem.etc 按原次序查找第一张可用单次通行证，保留原每次扣费与凝视之光。
    // 周票由 GetInventory 过滤，按天计的无限票还需核对本格的实际截止时间。
    private static readonly long[] WisdomSinglePasses = [
        490014522,490707457,490708125,10314853,490705589,490705593,490014642,490014431,490015848,
        490705914,490706268,490705715,490016453,490016678,490706443,490016935,490017093,490016603,
        490706737,490706878,490706882,490706569,490706774,490017222,490017349,490707116,490017962,
        490018095,490018558,490017885,490707385,490018698,490018510,490707174,490707238,490706296,
        490016544,490019148,490707077,490019197,490019307,490019368,490019840,490018489,490020083,
        490020096,490020205,490020391,490020414,490019666,490020024,490020261,490019921,490020321,
        490020337,490020350,490019801,490019904,490019857,490020550,490707971,490707896,490708223,
        490708257,490020789,490707731,490020365,490020705,490021262,490021146,490021178,490021340,
        490708755,490708824,490021654,490021679,490021753,490016970,490021215,490021731,490021937,
        490705656,490706622,490707915,490020674,490710595,490708795,490710428,490025470
    ];
    private static readonly long[] WatcherSinglePasses = [
        490709286,490709331,490709243,490709378,490023357,490023471,490709986,490709994,490709597,
        490709467,490023591,490710435,490024867,490024483,490023643,490710377,490710654,PassItems.WatcherPass,
        490025331,490025461,490710940,490023038
    ];

    private static bool UnlimitedWatcher(JsonObject state,int slot,long item,long now)
    {
        if (item==ElfRewards.WeeklyPass) return true;
        return item is 490023670 or 490025380 or 490026291 &&
            state[AdventureExpiry] is JsonObject dates &&
            dates[slot.ToString()] is JsonArray { Count:2 } saved &&
            saved[0] is JsonValue number && number.TryGetValue<long>(out long id) && id==item &&
            saved[1] is JsonValue date && date.TryGetValue<long>(out long end) && end>now;
    }
    private static string? PlanGuideCost(CharRow row, uint dungeon, bool privilege=false, ActivityControl? activities=null, bool ringStone=false)
    {
        if (dungeon is not (WisdomDungeon or WatcherDungeon or EndDungeon)) return null;
        var started = DateTimeOffset.UtcNow;
        var inv = GetInventory(row);
        var state = JsonNode.Parse(row.StateJson)!.AsObject();
        bool Usable(int slot, long count) => slot >= 3 && count > 0 && !LockedForCraft(state, slot);
        bool Ticket(int slot,long item,long count) =>
            Usable(slot,count) && AllowedBagPosition(row,item,slot) && inv.Count(i=>i.Slot==slot)==1;
        bool unlimited = dungeon!=WisdomDungeon && inv.Any(i => i.Count==1 &&
            UnlimitedWatcher(state,i.Slot,i.ItemId,started.ToUnixTimeSeconds()) &&
            Ticket(i.Slot,i.ItemId,i.Count));
        long ticket = unlimited ? 0L : Array.Find(
            dungeon==WisdomDungeon ? WisdomSinglePasses : WatcherSinglePasses,
            id=>inv.Any(i=>i.ItemId==id && Ticket(i.Slot,i.ItemId,i.Count)));
        bool pass=ticket!=0;
        // 缺失票据时间不能按永久票放行，也不能误扣背包里的其他门票。
        if (!unlimited && dungeon!=WisdomDungeon && !GmPanelRates.FreeTickets &&
            inv.Any(i=>i.ItemId is 490023670 or 490025380 or 490026291 &&
                i.Count==1 && Ticket(i.Slot,i.ItemId,i.Count))) return null;
        long left = pass ? 1 : dungeon == WisdomDungeon ? 18 : 27;
        // Season 8 [wisdom stone]. Tickets, gauge and fatigue are independent.
        if (!pass && privilege) left -= dungeon == WisdomDungeon ? 2 : 3;
        if (!pass && ringStone) --left;
        // The flower and attendance scripts explicitly allow mixing
        // with ordinary stones. Respect previously issued deadlines and never
        // remove an entry item or advance the gauge on an unsuccessful plan.
        var calendar=activities?.Read();
        long EndOf(ushort eventId)
        {
            if (calendar==null || !calendar.MasterEnabled ||
                !calendar.Events.Any(e=>e.Id==eventId && e.Enabled)) return 0;
            return long.MaxValue-1;
        }
        long weekly=EndOf(2208), flower=EndOf(2370), neo=EndOf(NeoDimensionCN.Event);
        bool Stone(int slot,long item) => item switch
        {
            490022559 => weekly>0 && AllowedBagPosition(row,item,slot),
            490025793 => flower>0 && AllowedBagPosition(row,item,slot),
            490024541 => neo>0 && AllowedBagPosition(row,item,slot),
            490708185 or 490024545 or 490022159 or 10312874 => true,
            _ => false
        };
        long Order(int slot,long item) => item switch
        {
            SharedGuidanceStone or DestinyStone when StoneEnd(state,slot) is >0 and var end =>
                DateTimeOffset.FromUnixTimeSeconds(end).UtcTicks,
            490708185=>long.MaxValue-4, SharedGuidanceStone=>long.MaxValue-3, 490022159=>long.MaxValue-2,
            490022559=>weekly, 490025793=>flower, 490024541=>neo, _=>long.MaxValue
        };
        var payable = inv.Where(i => Usable(i.Slot, i.Count) &&
            (pass ? i.ItemId == ticket && Ticket(i.Slot,i.ItemId,i.Count)
                      : Stone(i.Slot,i.ItemId)))
            .OrderBy(i => Order(i.Slot,i.ItemId))
            .ThenBy(i => i.Slot).ToArray();
        // 裂縫的積分怪也要讀寫餘額。異常時在入場前拒絕，不能等扣票後才卡在擊殺環節。
        if (dungeon is WatcherDungeon or EndDungeon)
        {
            int gauge = ReadWatcherGauge(state);
            if (gauge < 0) return null;
            if (dungeon == EndDungeon)
            {
                if (gauge < EndCost) return null;
                state["watcher_gauge"] = gauge - EndCost;
            }
        }
        if (unlimited || GmPanelRates.FreeTickets)
            return unlimited && !GmPanelRates.FreeTickets && CrossedBagExpiry(row,started,inv)
                ? null : state.ToJsonString();
        var originalBag=inv.ToList();
        foreach (var item in payable)
        {
            if (inv.Count(i => i.Slot == item.Slot) != 1) return null;
            long take = Math.Min(left, item.Count);
            inv.Remove(item);
            if (item.Count > take) inv.Add((item.Slot, item.ItemId, item.Count - take));
            else if (!ClearBagPosition(state, row, item.Slot, false)) return null;
            left -= take;
            if (left == 0)
            {
                if (CrossedBagExpiry(row,started,originalBag) ||
                    WriteDebitedInventory(row,state,inv,started) is not {} paid ||
                    !GetInventory(row with {StateJson=paid}).OrderBy(i=>i.Slot)
                        .SequenceEqual(inv.OrderBy(i=>i.Slot))) return null;
                return paid;
            }
        }
        return null;
    }

    internal static bool HasWisdomStones(CharRow row) =>
        GetInventory(row).Where(i => i.ItemId is 490708185 or 490024545 or 490022159 or 10312874 &&
            i.Slot >= 3 && i.Count > 0 && !LockedInBag(row, i.Slot))
            .Sum(i => Math.Min(i.Count, 18)) >= 18;

    internal static bool CanEnterWisdom(CharRow row, int difficulty, bool privilege=false, ActivityControl? activities=null, bool ringStone=false) =>
        row != null && row.Level >= 96 && difficulty is 0 or 1 && (GmPanelRates.FreeFatigue || GetFatigue(row) >= 1) &&
        PlanGuideCost(row, WisdomDungeon, privilege,activities,ringStone) != null;

    public CharRow? SpendWisdomStones(CharRow expected)
    {
        string? planned = PlanGuideCost(expected, WisdomDungeon);
        return planned == null ? null : CommitCharacterState(expected, planned);
    }
}
