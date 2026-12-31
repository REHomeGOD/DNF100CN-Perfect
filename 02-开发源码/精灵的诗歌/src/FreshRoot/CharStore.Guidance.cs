#nullable enable annotations
using System;
using System.Collections.Generic;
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

    // detectionstone.etc [guidance stone list] 依說明用途分組（048 盤點）：
    // 三副本通用 78 種、僅智慧的引导 10 種；無名稱/無說明 16 種不在名單內。
    private static readonly HashSet<long> ThreeUseStones = [
        490018705,490710167,490024519,490709797,490023775,490024535,490023640,490024536,
        490024537,490024538,490024539,490024540,490024541,490024542,490025793,490024543,
        490024544,490024545,490025126,490710429,10319281,10312874,490014613,490014608,
        490014609,490014610,490014611,490014612,490016304,490016305,490016306,490014778,
        490016281,490016307,490016308,490016309,490016800,490016310,490016311,490016312,
        490016313,490018540,490016315,490016542,490018946,490019981,490018947,490018532,
        490018948,490018949,490018950,490020680,490018951,490018952,490020754,490021232,
        490018953,490018954,490018955,490018956,490022032,490021740,490021774,490022559,
        490022513,490021741,490022995,490709463,490023487,490709114,490023488,490023489,
        490023434,490022159,490023490,490023491,490023492,490014577
    ];
    private static readonly HashSet<long> WisdomOnlyStones = [
        490705561,490706640,490707008,490708185,490709084,490706031,490016314,490706292,
        490021143,490705624
    ];
    // freepassitem.etc watcher 第三欄=1（不消耗）6 種；490025679 靠週刪，
    // 其餘靠 VoucherDays 天數與本格到期記錄。
    private static readonly long[] UnlimitedWatcherPasses = [
        490023670,490024918,490025194,490025380,ElfRewards.WeeklyPass,490026291
    ];
    // 名稱無 [期限]、說明只限智慧的引导且不消失（總表外，048 第3項）。
    private const long WisdomUnlimitedPass = 490022683;

    private static bool ExpiryRecord(JsonObject state,int slot,long item,out long end)
    {
        end=0;
        return state[AdventureExpiry] is JsonObject dates &&
            dates[slot.ToString()] is JsonArray { Count:2 } saved &&
            saved[0] is JsonValue number && number.TryGetValue<long>(out long id) && id==item &&
            saved[1] is JsonValue date && date.TryGetValue<long>(out end);
    }
    private static bool UnlimitedWatcher(JsonObject state,int slot,long item,long now)
    {
        if (item==ElfRewards.WeeklyPass) return true;
        return Array.IndexOf(UnlimitedWatcherPasses,item)>=0 &&
            ExpiryRecord(state,slot,item,out long end) && end>now;
    }
    private static string? PlanGuideCost(CharRow row, uint dungeon, bool privilege=false, ActivityControl? activities=null, bool ringStone=false)
    {
        if (dungeon is not (WisdomDungeon or WatcherDungeon or EndDungeon)) return null;
        var started = DateTimeOffset.UtcNow;
        long now = started.ToUnixTimeSeconds();
        var inv = GetInventory(row);
        var originalBag = inv.ToList();
        var state = JsonNode.Parse(row.StateJson)!.AsObject();
        bool Usable(int slot, long count) => slot >= 3 && count > 0 && !LockedForCraft(state, slot);
        bool Ticket(int slot,long item,long count) =>
            Usable(slot,count) && AllowedBagPosition(row,item,slot) && inv.Count(i=>i.Slot==slot)==1;

        // 無限票優先且不消耗其他材料。帶無效/過期/上鎖的票只跳過該票，
        // 改用單次票或引導石，不再整體擋住入場（048 原因2）。
        bool unlimited = false, splitBag = false;
        if (!GmPanelRates.FreeTickets)
        {
            if (dungeon == WisdomDungeon)
                unlimited = inv.Any(i => i.ItemId == WisdomUnlimitedPass && Ticket(i.Slot,i.ItemId,i.Count));
            else
            {
                unlimited = inv.Any(i => i.Count==1 &&
                    UnlimitedWatcher(state,i.Slot,i.ItemId,now) && Ticket(i.Slot,i.ItemId,i.Count));
                if (!unlimited)
                {
                    // 舊票補救：無到期記錄（或記錄不符）的無限票第一次進場時
                    // 補寫當下+天數，與本次入場同筆提交；併堆 count>1 先拆格，
                    // 每格同一起算日。拆不開（無空位）就跳過，改用其他材料。
                    foreach (var cand in inv
                        .Where(i => Array.IndexOf(UnlimitedWatcherPasses,i.ItemId)>=0 &&
                            Ticket(i.Slot,i.ItemId,i.Count) &&
                            !(ExpiryRecord(state,i.Slot,i.ItemId,out long savedEnd) && savedEnd>now))
                        .OrderBy(i => i.Count==1 ? 0 : 1).ThenBy(i => i.Slot).ToArray())
                    {
                        int days = VoucherDays(cand.ItemId);
                        if (cand.Count==1)
                        {
                            if (days<=0) continue;
                            (state[AdventureExpiry] ??= new JsonObject()).AsObject()[cand.Slot.ToString()] =
                                new JsonArray(cand.ItemId, now + 86400L*days);
                            unlimited = true;
                            break;
                        }
                        var range = BagRange(row,cand.ItemId);
                        var used = inv.Select(i=>i.Slot).ToHashSet();
                        var free = Enumerable.Range(range.Start,range.End-range.Start+1)
                            .Concat(range.Start==65 ? Enumerable.Range(3,6) : Enumerable.Empty<int>())
                            .Where(slot => !used.Contains(slot) && !LockedForCraft(state,slot) &&
                                AllowedBagPosition(row,cand.ItemId,slot))
                            .Take((int)Math.Min(cand.Count-1,int.MaxValue)).ToArray();
                        if (free.Length < cand.Count-1) continue;
                        inv.Remove(cand);
                        inv.Add((cand.Slot,cand.ItemId,1));
                        foreach (int slot in free) inv.Add((slot,cand.ItemId,1));
                        if (days>0)
                        {
                            var records = (state[AdventureExpiry] ??= new JsonObject()).AsObject();
                            foreach (int slot in free.Prepend(cand.Slot))
                                records[slot.ToString()] = new JsonArray(cand.ItemId, now + 86400L*days);
                        }
                        splitBag = true;
                        unlimited = true;
                        break;
                    }
                }
            }
        }
        long ticket = unlimited ? 0L : Array.Find(
            dungeon==WisdomDungeon ? WisdomSinglePasses : WatcherSinglePasses,
            id=>inv.Any(i=>i.ItemId==id && Ticket(i.Slot,i.ItemId,i.Count)));
        bool pass=ticket!=0;
        long left = pass ? 1 : dungeon == WisdomDungeon ? 18 : 27;
        // Season 8 [wisdom stone]. Tickets, gauge and fatigue are independent.
        if (!pass && privilege) left -= dungeon == WisdomDungeon ? 2 : 3;
        if (!pass && ringStone) --left;
        // 說明限定用途的石只進對應副本；可混用，先扣快到期的 [期限] 石：
        // 有到期記錄者最早先扣，其次日刪、週刪、月刪、一般 [期限]/[活动] 石，
        // 共用/命運石無檔期堆次之，普通時間引导石最後。
        bool Stone(long item) => ThreeUseStones.Contains(item) ||
            dungeon==WisdomDungeon && WisdomOnlyStones.Contains(item);
        (int,long) Order(int slot,long item)
        {
            if (ExpiryRecord(state,slot,item,out long end) && end>now) return (0,end);
            return item switch
            {
                490705561 => (1,0L),
                490710167 or 490706640 or 490707008 or 490708185 or 490709084 => (2,0L),
                490024519 => (3,0L),
                SharedGuidanceStone => (5,0L),
                DestinyStone => (6,0L),
                10312874 => (7,0L),
                _ => (4,0L)
            };
        }
        var payable = unlimited || GmPanelRates.FreeTickets
            ? Array.Empty<(int Slot,long ItemId,long Count)>()
            : inv.Where(i => Usable(i.Slot, i.Count) &&
                (pass ? i.ItemId == ticket && Ticket(i.Slot,i.ItemId,i.Count)
                      : Stone(i.ItemId)))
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
        {
            if (unlimited && CrossedBagExpiry(row,started,originalBag)) return null;
            if (!splitBag) return state.ToJsonString();
            // 拆格與啟用記錄同筆寫入；WithInventory 蓋章後再校正每格同一起算日。
            string written = WithInventory(state.ToJsonString(), inv);
            var root = JsonNode.Parse(written)!.AsObject();
            var staged = JsonNode.Parse(state.ToJsonString())!.AsObject();
            if (staged[AdventureExpiry] is JsonObject records)
            {
                var target = (root[AdventureExpiry] ??= new JsonObject()).AsObject();
                foreach (var pair in records) target[pair.Key] = pair.Value?.DeepClone();
            }
            written = root.ToJsonString();
            return GetInventory(row with {StateJson=written}).OrderBy(i=>i.Slot)
                .SequenceEqual(inv.OrderBy(i=>i.Slot)) ? written : null;
        }
        // 數量不夠一個都不扣（plan 直接作廢，不落盤）。
        if (payable.Sum(i => Math.Min(i.Count,left)) < left) return null;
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
        GetInventory(row).Where(i => (ThreeUseStones.Contains(i.ItemId) || WisdomOnlyStones.Contains(i.ItemId)) &&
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
