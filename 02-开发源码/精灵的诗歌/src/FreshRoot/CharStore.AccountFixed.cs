using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 晶體倉庫（六色小晶塊，固定槽 363-368）與靈魂倉庫（六種靈魂，
    // 固定槽 369-374）原版為帳號共用。作法同帳號點券（AccountCera）：
    // 帳號總量存 FileDb.AccountFixedItems（依下表順序的 12 個數量），
    // 每個角色背包固定槽鏡像同一份總量，客戶端顯示與既有消耗/發放
    // 路徑完全不變。任一角色的固定物品增減在 SaveFile 時以差額入帳
    // 並同步同帳號全部角色；新角色繼承鏡像，刪角不扣總量。
    // 舊存檔無此欄位時，首次載入把同帳號各角色的存量加總遷移
    // （含歷史上落在材料格等非固定槽的副本，一併併入固定槽，
    // 總量不增不減）；欄位建立後以帳號總量為準，不再重複加總。
    internal static readonly long[] AccountFixedItemIds =
    [
        3033, 3034, 3035, 3036, 3037, GoldCube,          // 晶體倉庫 363-368
        10100115, 10100116, 10099773, 10099774, 10099775, 10158124, // 靈魂倉庫 369-374
    ];

    private static int AccountFixedIndex(long itemId) =>
        Array.IndexOf(AccountFixedItemIds, itemId);

    // 背包內 12 種固定物品的總數（不分格子，歷史副本也算）。
    private static long[] FixedCounts(string stateJson)
    {
        var totals = new long[AccountFixedItemIds.Length];
        try
        {
            var root = ReadState(stateJson).RootElement;
            if (!root.TryGetProperty("inventory", out var inv) ||
                inv.ValueKind != JsonValueKind.Array)
                return totals;
            foreach (var entry in inv.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Array || entry.GetArrayLength() < 3)
                    continue;
                if (entry[1].ValueKind != JsonValueKind.Number ||
                    entry[2].ValueKind != JsonValueKind.Number)
                    continue;
                int index = AccountFixedIndex(entry[1].GetInt64());
                long count = entry[2].GetInt64();
                if (index >= 0 && count > 0)
                    totals[index] += count;
            }
        }
        catch { }
        return totals;
    }

    // 背包固定槽是否已恰好鏡像帳號總量（每種至多一格、在固定槽、
    // 數量相等；總量 0 則無該格；非固定槽不得有副本）。
    private static bool FixedNormalized(string stateJson, long[] totals)
    {
        var seen = new bool[AccountFixedItemIds.Length];
        try
        {
            var root = ReadState(stateJson).RootElement;
            if (!root.TryGetProperty("inventory", out var inv) ||
                inv.ValueKind != JsonValueKind.Array)
                return totals.All(t => t == 0);
            foreach (var entry in inv.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Array || entry.GetArrayLength() < 3)
                    continue;
                if (entry[0].ValueKind != JsonValueKind.Number ||
                    entry[1].ValueKind != JsonValueKind.Number ||
                    entry[2].ValueKind != JsonValueKind.Number)
                    continue;
                long itemId = entry[1].GetInt64();
                int index = AccountFixedIndex(itemId);
                if (index < 0) continue;
                if (seen[index] || entry[0].GetInt32() != FixedCubeSlot(itemId) ||
                    entry[2].GetInt64() != totals[index])
                    return false;
                seen[index] = true;
            }
        }
        catch { return false; }
        for (int i = 0; i < totals.Length; ++i)
            if (seen[i] != totals[i] > 0) return false;
        return true;
    }

    // 把背包固定物品改寫為帳號總量鏡像；其餘物品原樣保留。
    // 已鏡像時回傳原字串，避免無謂改寫 StateJson 破壞樂觀並發比對。
    private static string WithFixedMirror(string stateJson, long[] totals)
    {
        if (FixedNormalized(stateJson, totals)) return stateJson;
        try
        {
            var obj = JsonNode.Parse(stateJson)?.AsObject() ?? new JsonObject();
            var bag = new JsonArray();
            if (obj["inventory"] is JsonArray previous)
                foreach (var entry in previous)
                {
                    long itemId = entry is JsonArray row && row.Count >= 3
                        ? NodeLong(row[1]) : 0;
                    if (AccountFixedIndex(itemId) < 0)
                        bag.Add(entry?.DeepClone());
                }
            for (int i = 0; i < AccountFixedItemIds.Length; ++i)
                if (totals[i] > 0)
                    bag.Add(new JsonArray(
                        FixedCubeSlot(AccountFixedItemIds[i]),
                        AccountFixedItemIds[i], totals[i]));
            obj["inventory"] = bag;
            return obj.ToJsonString();
        }
        catch { return stateJson; }
    }

    private static long NodeLong(JsonNode? node)
    {
        try { return node?.GetValue<long>() ?? 0; }
        catch { return 0; }
    }

    private static long[] ClampFixed(long[] totals)
    {
        var result = new long[AccountFixedItemIds.Length];
        for (int i = 0; i < result.Length && i < totals.Length; ++i)
            result[i] = Math.Clamp(totals[i], 0, int.MaxValue);
        return result;
    }

    // 載入時遷移/修復：無帳號記錄者加總各角色存量建立記錄，
    // 有記錄者以記錄為準；最後把總量鏡像回每個角色。
    private static void PrepareAccountFixed(FileDb db)
    {
        db.AccountFixedItems ??= new();
        foreach (var group in db.Characters.GroupBy(c => c.AccountId))
        {
            if (!db.AccountFixedItems.TryGetValue(group.Key, out var totals) ||
                totals == null)
            {
                totals = new long[AccountFixedItemIds.Length];
                foreach (var row in group)
                {
                    var counts = FixedCounts(row.StateJson);
                    for (int i = 0; i < totals.Length; ++i)
                        totals[i] += counts[i];
                }
                totals = ClampFixed(totals);
                db.AccountFixedItems[group.Key] = totals;
            }
            else
            {
                totals = ClampFixed(totals);
                db.AccountFixedItems[group.Key] = totals;
            }
            for (int i = 0; i < db.Characters.Count; ++i)
            {
                var row = db.Characters[i];
                if (row.AccountId != group.Key) continue;
                string mirrored = WithFixedMirror(row.StateJson, totals);
                if (mirrored != row.StateJson)
                    db.Characters[i] = row with { StateJson = mirrored };
            }
        }
    }

    // 存檔時把變更角色的固定物品差額入帳並同步同帳號全部角色。
    // 新角色的初始存量視為新增（繼承鏡像由同步完成，不扣總量）；
    // 被刪角色不在 next 內，不產生差額，總量保留。
    private void StageAccountFixed(FileDb next)
    {
        if (ReferenceEquals(next.Characters, _file.Characters)) return;
        Dictionary<string, long[]>? deltas = null;
        HashSet<string>? touched = null;
        for (int i = 0; i < next.Characters.Count; ++i)
        {
            var updated = next.Characters[i];
            var old = i < _file.Characters.Count ? _file.Characters[i] : null;
            if (ReferenceEquals(old, updated)) continue;
            if (old?.Id != updated.Id)
                old = _file.Characters.FirstOrDefault(c => c.Id == updated.Id);
            long[] after = FixedCounts(updated.StateJson);
            // 角色換帳號（目前無此路徑）不帶走也不複製固定物品：
            // 差額視為 0，同步時以新帳號總量覆寫鏡像。
            long[] before = old == null
                ? new long[AccountFixedItemIds.Length]
                : old.AccountId != updated.AccountId ? after
                : FixedCounts(old.StateJson);
            bool changed = false;
            for (int k = 0; k < after.Length; ++k)
                if (after[k] != before[k]) { changed = true; break; }
            if (changed)
            {
                deltas ??= new();
                if (!deltas.TryGetValue(updated.AccountId, out var delta))
                    deltas[updated.AccountId] = delta =
                        new long[AccountFixedItemIds.Length];
                for (int k = 0; k < after.Length; ++k)
                    delta[k] += after[k] - before[k];
            }
            else if (old == null ||
                     !FixedNormalized(updated.StateJson,
                         AccountFixedTotals(updated.AccountId)))
            {
                // 新角色要繼承鏡像；差額 0 但副本落在非固定槽
                // （歷史格/異常寫入）也要併回固定槽。
                (touched ??= new()).Add(updated.AccountId);
            }
        }
        if (deltas == null && touched == null) return;
        next.AccountFixedItems = _file.AccountFixedItems == null
            ? new() : new(_file.AccountFixedItems);
        var accounts = new HashSet<string>(touched ?? Enumerable.Empty<string>());
        if (deltas != null) accounts.UnionWith(deltas.Keys);
        foreach (string account in accounts)
        {
            long[] totals = AccountFixedTotals(account);
            if (deltas != null && deltas.TryGetValue(account, out var delta))
                for (int k = 0; k < totals.Length; ++k)
                    totals[k] += delta[k];
            long[] clamped = ClampFixed(totals);
            if (!clamped.SequenceEqual(totals))
                _log.Write("account-fixed clamp account=" + account);
            next.AccountFixedItems[account] = clamped;
            for (int i = 0; i < next.Characters.Count; ++i)
            {
                var row = next.Characters[i];
                if (row.AccountId != account) continue;
                string mirrored = WithFixedMirror(row.StateJson, clamped);
                if (mirrored != row.StateJson)
                    next.Characters[i] = row with { StateJson = mirrored };
            }
        }
    }

    // 帳號總量副本；無記錄時以現有角色鏡像加總為遷移基準
    // （正常情況下 Prepare/創角已建立記錄，此為防禦路徑）。
    private long[] AccountFixedTotals(string account)
    {
        if (_file.AccountFixedItems != null &&
            _file.AccountFixedItems.TryGetValue(account, out var totals) &&
            totals != null)
            return ClampFixed(totals);
        var sum = new long[AccountFixedItemIds.Length];
        foreach (var row in _file.Characters.Where(c => c.AccountId == account))
        {
            var counts = FixedCounts(row.StateJson);
            for (int i = 0; i < sum.Length; ++i) sum[i] += counts[i];
        }
        return ClampFixed(sum);
    }

    // 晶體/靈魂倉庫帳號共用自測：舊存檔遷移加總、歷史副本併入、
    // 增減同步、新角色繼承、刪角保留、重開不重複加總、新帳號建立。
    internal static string SoulCrystalSelfTest()
    {
        string root = Path.Combine(Path.GetTempPath(),
            "soul-crystal-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "state"));
        try
        {
            string StateWith(params (int Slot, long Item, long Count)[] items)
            {
                var obj = JsonNode.Parse(NewState(0))!.AsObject();
                var bag = new JsonArray();
                foreach (var (slot, item, count) in items)
                    bag.Add(new JsonArray(slot, item, count));
                obj["inventory"] = bag;
                return obj.ToJsonString();
            }
            // 舊存檔：無 AccountFixedItems，兩角色各有存量，
            // 含金色小晶塊歷史材料格與靈魂落在普通格的副本。
            var legacy = new
            {
                Accounts = new[]
                {
                    new { Id = "acc1", Created = 1L, PasswordHash = (string?)null },
                    new { Id = "acc2", Created = 1L, PasswordHash = (string?)null },
                },
                Characters = new[]
                {
                    new CharRow(1, "acc1", 0, "甲", 100, 0, StateWith(
                        (363, 3033, 100), (121, 3262, 7), (65, 10100115, 5),
                        (121, 3166, 3))),
                    new CharRow(2, "acc1", 1, "乙", 1, 0, StateWith(
                        (363, 3033, 50), (368, 3262, 3), (374, 10158124, 2))),
                    new CharRow(3, "acc2", 0, "丙", 1, 0, StateWith(
                        (363, 3033, 9))),
                },
                NextCharId = 4,
            };
            File.WriteAllText(Path.Combine(root, "state", "store.json"),
                JsonSerializer.Serialize(legacy));
            var log = new FileLog(root);
            var cfg = AppConfig.Load(root, log);
            var store = new CharStore(cfg, log, root);
            long Count(int charId, long itemId) => GetInventory(
                store.FindCharacter(charId)!).Where(i => i.ItemId == itemId)
                .Sum(i => i.Count);
            void Check(bool ok, string name)
            {
                if (!ok) throw new InvalidOperationException(
                    "soul-crystal-selftest FAIL " + name);
            }
            // 遷移加總：3033=150、3262=10（7 歷史格+3）、普通靈魂=5、史詩靈魂=2
            Check(Count(1, 3033) == 150 && Count(2, 3033) == 150, "migrate-cube");
            Check(Count(1, 3262) == 10 && Count(2, 3262) == 10, "migrate-goldcube");
            Check(Count(1, 10100115) == 5 && Count(2, 10100115) == 5, "migrate-soul");
            Check(Count(1, 10158124) == 2 && Count(2, 10158124) == 2, "migrate-epic");
            Check(Count(3, 3033) == 9, "other-account");
            Check(GetInventory(store.FindCharacter(1)!)
                .Any(i => i.ItemId == 3166 && i.Count == 3), "keep-other-items");
            Check(GetInventory(store.FindCharacter(1)!)
                .All(i => AccountFixedIndex(i.ItemId) < 0 ||
                          i.Slot == FixedCubeSlot(i.ItemId)), "fixed-slots");
            // 甲獲得白色小晶塊，乙同步；乙消耗黑色小晶塊，甲同步
            Check(store.AddInventoryItem("acc1", 1, 3034, 40).Row != null, "add");
            Check(Count(2, 3034) == 40, "gain-sync");
            Check(store.SpendItem(store.FindCharacter(2)!, 3033, 30) != null, "spend");
            Check(Count(1, 3033) == 120 && Count(2, 3033) == 120, "spend-sync");
            Check(store.AddInventoryItem("acc1", 2, 10099775, 3).Row != null, "add-soul");
            Check(Count(1, 10099775) == 3, "soul-sync");
            // 新角色繼承且不扣總量
            var created = store.CreateCharacter("acc1", "丁", 0, 2);
            Check(created != null && Count(created.Id, 3033) == 120 &&
                  Count(created.Id, 3034) == 40 &&
                  Count(created.Id, 10099775) == 3, "new-char-inherit");
            Check(Count(1, 3033) == 120, "new-char-no-deduct");
            // 刪角保留總量
            Check(store.DeleteCharacter("acc1", 2), "delete");
            Check(Count(1, 3033) == 120 && Count(created!.Id, 3033) == 120,
                "delete-keep");
            // 落盤重開不重複加總
            Check(store.FlushPendingSave(), "flush");
            store = new CharStore(cfg, log, root);
            Check(Count(1, 3033) == 120 && Count(created.Id, 3033) == 120 &&
                  Count(3, 3033) == 9, "reopen-no-double");
            // 新帳號首角獲得後，次角繼承（記錄於創角/入帳時建立）
            store.EnsureAccount("acc3");
            var first = store.CreateCharacter("acc3", "戊", 0, 0);
            Check(first != null, "new-account-char");
            Check(store.AddInventoryItem("acc3", first!.Id, 3035, 11).Row != null,
                "new-account-add");
            var second = store.CreateCharacter("acc3", "己", 0, 1);
            Check(second != null && Count(second.Id, 3035) == 11 &&
                  Count(first.Id, 3035) == 11, "new-account-inherit");
            Check(store.FlushPendingSave(), "flush2");
            store = new CharStore(cfg, log, root);
            Check(Count(first.Id, 3035) == 11 && Count(second!.Id, 3035) == 11,
                "new-account-reopen");
            return "soul-crystal-selftest PASS migrate gain-spend-sync " +
                   "new-char delete reopen new-account";
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
