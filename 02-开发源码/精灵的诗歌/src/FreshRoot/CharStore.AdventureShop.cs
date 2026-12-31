#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Slot timestamps also travel with the individually timed voucher family.
    // Never infer a deadline for an existing item with no purchase timestamp.
    private const string AdventureExpiry = "adventure_item_expiry";
    private const string QuestDrugEnd = "adventure_quest_exp_until";

    private static bool AdventurePurchaseAllowed(int level,int required,int bought,int limit,
        int quantity,int cost,int balance,string currency,Action<string>? failure)
    {
        if (level < required) failure?.Invoke($"需要冒险团达到 {required} 级。");
        else if (bought > limit - quantity) failure?.Invoke($"本月这件商品还可购买 {Math.Max(0,limit-bought)} 件。");
        else if (cost > balance) failure?.Invoke($"{currency}不足，需要 {cost}，当前有 {balance}。");
        else return true;
        return false;
    }

    internal CharRow? BuyAdventureItem(CharRow row, ShopItem product, int quantity,Action<string>? failure=null)
    {
        if (quantity < 1 || quantity > product.Limit)
        {
            failure?.Invoke($"购买数量无效，这件商品每月限购 {product.Limit} 件。");
            return null;
        }
        lock (_gate)
        {
            var old = AdventureData(row.AccountId);
            var team = TeamProgress(old, _file.Characters.Where(c => c.AccountId == row.AccountId));
            int purchased = old.Purchases?.GetValueOrDefault(product.Item) ?? 0;
            int cost = product.Price * quantity;
            if (!AdventurePurchaseAllowed(team.Level,product.Level,purchased,product.Limit,
                quantity,cost,team.Points,"骁勇结晶",failure))
                return null;
            var inventory = GetInventory(row);
            var used = inventory.Select(i => i.Slot).ToHashSet();
            if (!PlaceInBag(row, inventory, product.Item, quantity, out _))
            {
                failure?.Invoke($"请为限时道具留出 {quantity} 个可用的消耗品或快捷栏空格。");
                return null;
            }
            var slots = inventory.Where(i => i.ItemId == product.Item && !used.Contains(i.Slot))
                .Select(i => i.Slot).ToArray();
            if (slots.Length != quantity) return null;
            var state = WriteReceivedItems(row, row.StateJson, inventory,newGrant:true);
            if (state == null || state == row.StateJson) return null;
            var root = JsonNode.Parse(state)!.AsObject();
            var expires = (root[AdventureExpiry] ??= new JsonObject()).AsObject();
            long limit = DateTimeOffset.UtcNow.AddDays(product.Days).ToUnixTimeSeconds();
            foreach (int slot in slots)
                expires[slot.ToString()] = new JsonArray(product.Item, limit);
            var ledger = old.Purchases == null ? new Dictionary<int,int>() : new(old.Purchases);
            ledger[product.Item] = purchased + quantity;
            var next = old with { Purchases = ledger, Settled = team.PointUnits, Crystals = team.Points - cost };
            return CommitTeamAndCharacter(row, next, root.ToJsonString(), row.Level);
        }
    }

    // FIX-0004 / 0016. These single-copy boosters and tokens have [usable
    // period] in elapsed days. A daily or weekly deletion stamp is unrelated.
    internal static int VoucherDays(long item) => item switch
    {
        10302653 => 2, // [usable period] on the prototype box from 10026
        >=10092885 and <=10092896 => 7,
        >=2681922 and <=2681925 => 1,
        10311015 or 10311016 or 10311028 or >=10312082 and <=10312084 or
            >=10318058 and <=10318060 or 10318062 or 10319265 or 10319320 => 1,
        >=10314843 and <=10314847 or 10312212 or 10318416 or 10307551 or 490026291 or 490026420 => 7,
        _ when StoryVolume(item) => 14,
        >=490708182 and <=490708184 => 15,
        490710163 => 30,
        _ when AeternaCN.OutfitBox(item) => 30,
        // 048 第4項：PVF [usable period] 漏寫 37 種（總表無限票 2 種＋
        // 名稱關鍵字禮盒/票 35 種），天數照 PVF；490024918/490025194 無
        // 期限欄位，依其禮盒固定刪除日間隔推定 14 天（待拍板確認）。
        490023670 or 490024918 or 490025194 or 490002811 or 490002812 => 14,
        490025380 or 490003591 or 490003593 or 490005700 or 490005701 or
            490006311 or 490006314 or 490008443 or 490013834 or 490013876 or
            490013844 or 490014517 or 490014518 or 490014519 or 490017615 or 490017630 => 7,
        10002839 or 10002840 or 10002841 or 490705652 or 490709069 => 15,
        10101840 or 10101841 or >=490014360 and <=490014364 or
            490707439 or 490708122 or 490708573 or 490709285 => 30,
        490006308 => 5,
        490706811 => 9,
        _ => RestoredNativeStacks.Find(item)?.Days ?? 0
    };

    internal static bool TimedTicketBox(long item) =>
        item is 10311028 or >=10318058 and <=10318060 or 10319265 or 10319320;

    private static bool VoucherExpired(JsonElement root,int slot,long item,long now) =>
        root.TryGetProperty(AdventureExpiry,out var records) && records.ValueKind==JsonValueKind.Object &&
        records.TryGetProperty(slot.ToString(),out var entry) && entry.ValueKind==JsonValueKind.Array &&
        entry.GetArrayLength()==2 && entry[0].ValueKind==JsonValueKind.Number &&
        entry[0].TryGetInt64(out long id) && id==item && entry[1].ValueKind==JsonValueKind.Number &&
        entry[1].TryGetInt64(out long end) && end>0 && end<=now;

    private static bool VoucherExpired(JsonObject root,int slot,long item,long now) =>
        root[AdventureExpiry] is JsonObject records && records[slot.ToString()] is JsonArray {Count:2} entry &&
        entry[0] is JsonValue key && key.TryGetValue<long>(out long id) && id==item &&
        entry[1] is JsonValue value && value.TryGetValue<long>(out long end) && end>0 && end<=now;

    private static void StampNewVouchers(JsonObject root, List<(int Slot,long ItemId,long Count)> items)
    {
        if (!items.Any(p=>VoucherDays(p.ItemId)>0)) return;
        var old=root["inventory"] as JsonArray;
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(var p in items)
        {
            int days=VoucherDays(p.ItemId);
            if(days==0) continue;
            // An expired copy no longer occupies the slot. A new identical
            // item in that slot must get its own timestamp, even after relog.
            if(old!=null && old.Any(n=>n is JsonArray {Count:>=3} v &&
                v[0] is JsonValue key && key.TryGetValue<int>(out int slot) && slot==p.Slot &&
                v[1] is JsonValue code && code.TryGetValue<long>(out long id) && id==p.ItemId) &&
                !VoucherExpired(root,p.Slot,p.ItemId,now)) continue;
            if ((root[AdventureExpiry] ??= new JsonObject()) is JsonObject records)
                records[p.Slot.ToString()]=new JsonArray(p.ItemId,now+86400L*days);
        }
    }

    private static void ForgetSpentAdventureItems(JsonObject root, List<(int Slot,long ItemId,long Count)> items)
    {
        if (root[AdventureExpiry] is not JsonObject records) return;
        foreach (var pair in records.ToArray())
        {
            if (!int.TryParse(pair.Key, out int slot) || slot >= 131072 || pair.Value is not JsonArray record) continue;
            if (!items.Any(i => i.Slot == slot && i.ItemId == record[0]!.GetValue<long>()))
                records.Remove(pair.Key);
        }
        if (records.Count == 0) root.Remove(AdventureExpiry);
    }

    // Read the original keys first, including both sides of a swap. A
    // destination may previously have held an identical item with a different expiry.
    private static string MoveAdventureTimes(CharRow row, string state, IReadOnlyDictionary<int,int> mapping)
    {
        if (!row.StateJson.Contains(AdventureExpiry, StringComparison.Ordinal) &&
            !state.Contains(AdventureExpiry, StringComparison.Ordinal)) return state;
        var before=JsonNode.Parse(row.StateJson)?[AdventureExpiry] as JsonObject;
        var root = JsonNode.Parse(state)!.AsObject();
        var after = (root[AdventureExpiry] ??= new JsonObject()).AsObject();
        foreach (int slot in mapping.Keys) after.Remove(slot.ToString());
        foreach (var pair in mapping)
        {
            var entry = before?[pair.Key.ToString()];
            if (entry != null) after[pair.Value.ToString()] = entry.DeepClone();
            else after.Remove(pair.Value.ToString());
        }
        if (after.Count == 0) root.Remove(AdventureExpiry);
        return root.ToJsonString();
    }

    internal static bool AdventureItemUsable(CharRow row, int slot, ShopItem product)
    {
        if (row.Level < product.Min || row.Level > product.Max || LockedInBag(row, slot)) return false;
        if (JsonNode.Parse(row.StateJson)?[AdventureExpiry]?[slot.ToString()] is not JsonArray record)
            return true;
        return record[0]!.GetValue<int>() == product.Item &&
            record[1]!.GetValue<long>() > DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    }

    internal static uint QuestDrugExp(CharRow row, uint original)
    {
        if (original == 0 || row.Level > 94 || !row.StateJson.Contains(QuestDrugEnd, StringComparison.Ordinal))
            return original;
        long until = JsonNode.Parse(row.StateJson)?[QuestDrugEnd]?.GetValue<long>() ?? 0;
        return until > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            ? (uint)Math.Min(uint.MaxValue, (ulong)original * 110 / 100) : original;
    }

    // 活動升級券（名稱帶範圍者按名稱，舊活動券 1-99）：+1 級到
    // 下一級起點經驗，扣 1 張（可堆疊）。此前無專用路徑，落通用
    // 消耗品兜底會被吞掉無效果（2026-12-25 活動物品審計實證持有
    // 490017318×10、490025879 等）。範圍外/滿級不扣券。
    internal static (int Min,int Max)? LevelUpTicketRange(long item) => item switch
    {
        490017318 => (1,99),   // 升级券 (Lv1~99)
        490025879 => (50,99),  // 升级券 (Lv50~99)
        10002493 or 10002494 or 10002495 or 10002496 or 10002823 or
        10002964 or 10002965 or 10003925 or 10005816 => (1,99),
        _ => QuestTicketsCN.Level(item) is {} rule ? (rule.Min,rule.Max) : null
    };

    internal CharRow? UseLevelUpTicket(CharRow row, int slot, long item)
    {
        if (LevelUpTicketRange(item) is not { } range ||
            row.Level < range.Min || row.Level > range.Max ||
            LockedInBag(row, slot) || !AllowedBagPosition(row, item, slot)) return null;
        var rule = QuestTicketsCN.Level(item);
        if (rule != null && (!CompletionTickets.JobAllowed(rule.Jobs,row.Job) ||
            rule.Branch > 0 && (GetGrowType(row) & 15) != rule.Branch)) return null;
        var root = PrepareBagRemoval(row, [(0u, slot, item, 1L)], out var inv);
        if (root == null) return null;
        int level = Math.Min(100, row.Level + (rule == null ? 1 : QuestTicketsCN.Roll(rule)));
        ulong exp = TotalExpForLevel(level), current = GetExp(row);
        if (exp <= current) return null;
        string state = WithExpAndLevel(WithInventory(root.ToJsonString(), inv), exp, level);
        lock (_gate)
        {
            var old = AdventureData(row.AccountId);
            var next = old with { Redeemed = SumExperience(old.Redeemed, exp - current) };
            return CommitTeamAndCharacter(row, next, state, level);
        }
    }

    internal CharRow? UseAdventureGrowth(CharRow row, int slot, ShopItem product)
    {
        if (!AdventureItemUsable(row, slot, product)) return null;
        var inventory = GetInventory(row);
        int index = inventory.FindIndex(i => i.Slot == slot && i.ItemId == product.Item && i.Count == 1);
        if (index < 0 || inventory.Count(i => i.Slot == slot) != 1) return null;
        inventory.RemoveAt(index);
        var state = WithInventory(row.StateJson, inventory);
        if (state == row.StateJson) return null;
        if (product.Effect == ShopEffect.QuestExp)
        {
            var root = JsonNode.Parse(state)!.AsObject();
            var now = DateTimeOffset.UtcNow;
            if ((root[QuestDrugEnd]?.GetValue<long>() ?? 0) > now.ToUnixTimeSeconds()) return null;
            root[QuestDrugEnd] = now.AddMilliseconds(product.Cooldown).ToUnixTimeSeconds();
            return CommitCharacterState(row, root.ToJsonString());
        }
        if (product.Effect != ShopEffect.Level) return null;
        int level = row.Level + 1;
        ulong exp = TotalExpForLevel(level), current = GetExp(row);
        if (exp <= current) return null;
        lock (_gate)
        {
            var old = AdventureData(row.AccountId);
            var next = old with { Redeemed = SumExperience(old.Redeemed, exp - current) };
            return CommitTeamAndCharacter(row, next, WithExpAndLevel(state, exp, level), level);
        }
    }
}
