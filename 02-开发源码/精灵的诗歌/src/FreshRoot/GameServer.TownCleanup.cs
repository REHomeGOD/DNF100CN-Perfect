using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 回城自動處理裝備：登入進城（op4 選角進城）與地下城返回城鎮
    // （op42 / 結算 op72->42 / 森林撤退等 Dungeon->Town 邊）後各執行一次。
    // 背包白裝（rarity 0 普通）自動賣店，藍裝（rarity 1 高級）自動分解，
    // 紫裝（rarity 2 稀有）保留不碰；此前誤把 rarity 2 當藍裝，真正的藍裝
    // （rarity 1）從未被選中而在背包累積，每趟只處理偶然掉的白裝一件。
    // 分解優先用角色自己的副職業分解機（分解師，ExpertJobs.Current==3，
    // 含耐久消耗與經驗），耐久不足或非分解師才用系統分解機。
    // 城鎮間移動、地下城內都不觸發；同一角色短時間內不重複觸發
    // （巢狀 dispatch 的內外層都會看到同一條 Dungeon->Town 邊）。
    // 只處理裝備欄（9..擴展上限）未穿戴、未鎖定、無打造/封裝/異界氣息
    // 記錄的單件裝備；穿戴（不在背包欄）、鎖定、任務物品、郵件一律不動。
    // 賣店與分解都走手動操作的同一原子提交（TryPrepareSale/CommitSale、
    // CommitDisassemblyWithPieces）：金幣入帳、分解產物入包在同一存檔內
    // 完成；產物放不下時該批提交被拒，逐件重試後仍放不下的留在背包，
    // 與手動分解一致（不走郵件、不丟棄）。
    private async Task AutoCleanupOnTownEntryAsync(Stream stream, GameSession s, string source)
    {
        if (!CurrentPlayer(s) || s.Selected == null || s.Phase != "Town" || s.Stream != stream)
            return;
        if (!s.BackpackInitSent || s.PendingChangeAbility != null) return;

        long now = Environment.TickCount64;
        if (s.LastTownCleanupChar == s.Selected.Id && now - s.LastTownCleanupTick < 1500)
            return;
        s.LastTownCleanupChar = s.Selected.Id;
        s.LastTownCleanupTick = now;

        var row = _store.FindCharacter(s.Selected.Id);
        if (row == null || row.AccountId != s.Account) return;
        ApplyTicketRow(s, row);

        // Rescue pets stranded in the main bag before any sell/disassemble
        // cleanup can see them. One atomic state write; a full pet tab
        // leaves the copy in place and says so instead of dropping it.
        var migration = _store.MigrateBagPets(row);
        if (migration != null && (migration.Moved > 0 || migration.Blocked > 0))
        {
            row = migration.Row;
            ApplyTicketRow(s, row);
            if (migration.Moved > 0)
            {
                await SendPetsAsync(stream, s);
                await SendItemMain13Async(stream, s);
            }
            await ActivityFeedbackAsync(stream, s, migration.Moved > 0
                ? $"宠物归位 · {migration.Moved} 件宠物物品已从背包移入宠物栏。" +
                  (migration.Blocked > 0 ? $"另有 {migration.Blocked} 件因宠物栏已满保留在背包。" : "")
                : $"宠物归位 · 宠物栏已满，{migration.Blocked} 件宠物物品保留在背包，腾出空位后回城会自动移入。");
            _log.Write($"DIAG pet-migration source={source} char={row.Id} moved={migration.Moved} blocked={migration.Blocked}");
        }

        int goldBefore = CharStore.GetGold(row);

        int sold = AutoSellWhiteGear(stream, s);
        row = _store.FindCharacter(s.Selected.Id) ?? s.Selected;
        ApplyTicketRow(s, row);
        var disjoint = AutoDisassembleBlueGear(s);
        row = _store.FindCharacter(s.Selected.Id) ?? s.Selected;
        ApplyTicketRow(s, row);
        // 賣/分解之後再修：留下的穿戴+背包全部裝備免費修滿耐久。
        var repaired = AutoRepairAllGear(s);
        if (sold <= 0 && disjoint.Count <= 0 && repaired.Count <= 0) return;

        await SendItemMain13Async(stream, s);
        if (repaired.Worn.Length > 0)
        {
            var seals = CharStore.GetUnsealed(s.Selected);
            var durability = CharStore.GetDurability(s.Selected);
            foreach (var worn in repaired.Worn)
                await SendAsync(stream, s, 0, 14,
                    Packets.WornUpdate14(CharStore.ActorSlotForEquipSlot(worn.EquipSlot),
                        worn.EquipSlot, worn.Item, seals, durability), "town-repair-worn14");
        }
        long goldGain = Math.Max(0L, (long)CharStore.GetGold(s.Selected) - goldBefore);
        if (sold > 0)
            await SendAsync(stream, s, 0, 14, Packets.GoldWallet14((uint)Math.Max(0, CharStore.GetGold(s.Selected))),
                "town-cleanup-wallet14");
        if (disjoint.Count > 0)
        {
            if (disjoint.EpicPieces) await SendEpicPieceListAsync(stream, s);
            if (disjoint.OwnMachine) await SendExpertProgressAsync(stream, s, row);
            if (_store.PostgresUp) await BattlePassFactAsync(stream, s, 17, disjoint.Count);
            else await RefreshPassViewAsync(stream, s);
            await PublishJourneyAsync(stream, s, rollover: true);
        }
        var parts = new List<string>();
        if (sold > 0) parts.Add($"白裝賣店 {sold} 件，金幣 +{goldGain}");
        if (disjoint.Count > 0)
            parts.Add($"藍裝分解 {disjoint.Count} 件" +
                (disjoint.OwnMachine && disjoint.SystemMachine ? "（副職業分解機優先，餘用系統分解機）"
                 : disjoint.OwnMachine ? "（副職業分解機）" : "（系統分解機）"));
        if (repaired.Count > 0)
            parts.Add($"裝備免費修滿 {repaired.Count} 件（穿戴 {repaired.Worn.Length}、背包 {repaired.Count - repaired.Worn.Length}）");
        await ActivityFeedbackAsync(stream, s, "回城自動處理 · " + string.Join("；", parts));
        _log.Write($"DIAG town-cleanup source={source} char={s.Selected.Id} sold={sold} gold+{goldGain} disjoint={disjoint.Count} own={disjoint.OwnMachine} system={disjoint.SystemMachine} repaired={repaired.Count}");
    }

    // 回城自動修裝備：穿戴與背包（快捷欄+裝備欄等全部格位）中所有可修理、
    // 耐久未滿的單件裝備一次免費修滿，不扣金幣、不耗修理券、不計戰令修理
    // 次數。走手動修理同一 CommitRepair 原子提交（cost=0）；無耐久記錄
    // 視作滿耐久不動，不可修理（稱號/首飾等無修理表）自動跳過。
    private (int Count, (int EquipSlot, long Item)[] Worn) AutoRepairAllGear(GameSession s)
    {
        var row = s.Selected;
        if (row == null) return (0, []);
        var plan = PlanTownRepair(row);
        if (plan.Length == 0) return (0, []);
        var after = _store.CommitRepair(row, plan.Select(p => (p.Key, p.Max)), cost: 0, countPass: false);
        if (after == null) return (0, []);
        ApplyTicketRow(s, after);
        return (plan.Length,
            plan.Where(p => p.EquipSlot >= 0).Select(p => (p.EquipSlot, p.Item)).ToArray());
    }

    internal static (int Key, int Max, int EquipSlot, long Item)[] PlanTownRepair(CharRow row)
    {
        var plan = new List<(int Key, int Max, int EquipSlot, long Item)>();
        var seen = new HashSet<int>();
        foreach (var worn in CharStore.GetEquipment(row))
        {
            int max = RepairCatalog.MaxDurability((int)worn.ItemId);
            int key = 65536 + worn.EquipSlot;
            if (max <= 0 || !seen.Add(key) ||
                CharStore.GetDurabilityFor(row, (int)worn.ItemId, key) >= max) continue;
            plan.Add((key, max, worn.EquipSlot, worn.ItemId));
        }
        foreach (var bag in CharStore.GetInventory(row))
        {
            if (bag.Slot < 3 || bag.Count != 1 || bag.ItemId <= 0 || bag.ItemId > int.MaxValue) continue;
            int max = RepairCatalog.MaxDurability((int)bag.ItemId);
            if (max <= 0 || !seen.Add(bag.Slot) ||
                CharStore.GetDurabilityFor(row, (int)bag.ItemId, bag.Slot) >= max) continue;
            plan.Add((bag.Slot, max, -1, bag.ItemId));
        }
        return plan.ToArray();
    }

    internal static string TownRepairSelfTest()
    {
        var row = new CharRow(1, "selftest", 0, "selftest", 100, 0,
            "{\"equipment\":[[11,101011020],[12,100160672]]," +
            "\"inventory\":[[9,100060745,1],[10,101011020,1],[65,3033,10]]," +
            "\"durability\":{\"65547\":10,\"9\":0,\"10\":45}}");
        var plan = PlanTownRepair(row);
        bool ok = plan.Length == 2 &&
            plan.Any(p => p.Key == 65547 && p.EquipSlot == 11 && p.Max == 45) &&
            plan.Any(p => p.Key == 9 && p.EquipSlot == -1 && p.Max == 33);
        return $"town-repair-selftest {(ok ? "PASS" : "FAIL")} worn+bag={plan.Length} full-and-unrecorded-skipped";
    }

    private int AutoSellWhiteGear(Stream stream, GameSession s)
    {
        var row = s.Selected;
        if (row == null || !TryCollectCleanupTargets(row, rarity: 0, disjoint: false, out var targets) || targets.Length == 0)
            return 0;
        var items = targets.Select(i => (List: (byte)0, Slot: (ushort)i.Slot, Count: 1u)).ToArray();
        if (TryCommitWhiteSale(stream, s, items)) return items.Length;
        // 整批被一件異常裝備擋下時逐件重試，能賣的先賣，賣不掉的留背包。
        int sold = 0;
        foreach (var item in items)
            if (TryCommitWhiteSale(stream, s, [item])) sold++;
        return sold;
    }

    private bool TryCommitWhiteSale(Stream stream, GameSession s,
        IReadOnlyList<(byte List, ushort Slot, uint Count)> items)
    {
        var row = s.Selected;
        if (row == null || items.Count == 0 ||
            !CharStore.TryPrepareSale(row, items, out var next, out long total, out var detail) || total <= 0)
            return false;
        if (!CurrentPlayer(s) || s.Stream != stream || s.Selected.Id != row.Id || s.Phase != "Town")
            return false;
        var after = _store.CommitSale(row, next);
        if (after == null) return false;
        ApplyTicketRow(s, after);
        _log.Write($"DIAG town-cleanup-sale char={after.Id} items={detail} gold+{total} balance={CharStore.GetGold(after)}");
        return true;
    }

    private (int Count, bool OwnMachine, bool SystemMachine, bool EpicPieces) AutoDisassembleBlueGear(GameSession s)
    {
        var row = s.Selected;
        // 1.1 equipment-meta 稀有度：0普通(白) 1高級(藍) 2稀有(紫) 3神器 4史詩 5傳說。
        // 分解整批只選藍裝（rarity 1），紫裝保留，一次回城處理整個裝備欄。
        if (row == null || !TryCollectCleanupTargets(row, rarity: 2, disjoint: true, out var targets) || targets.Length == 0)
            return (0, false, false, false);

        int done = 0;
        bool own = false, system = false, pieces = false;
        var remaining = targets.ToList();

        // 優先副職業分解機，直到耐久耗盡；剩餘的才落到系統分解機。
        while (remaining.Count > 0 && CanUseOwnDisassembler(s.Selected, out int machine, out int durability))
        {
            int take = Math.Min(Math.Min(remaining.Count, durability), 56);
            var batch = remaining.Take(take).ToArray();
            var committed = TryCommitBlueDisassembly(s.Selected, batch, ownMachine: true, machine, out bool epic);
            if (committed.Row == null)
            {
                // 產物放不下或單件受保護會拒整批；逐件重試，留不下的給系統機再試。
                bool progressed = false;
                foreach (var item in batch)
                {
                    var one = TryCommitBlueDisassembly(s.Selected, [item], ownMachine: true, machine, out epic);
                    if (one.Row == null) continue;
                    ApplyTicketRow(s, one.Row);
                    remaining.RemoveAll(t => t.Slot == item.Slot);
                    done++;
                    own = true;
                    pieces |= epic;
                    progressed = true;
                    if (!CanUseOwnDisassembler(s.Selected, out machine, out durability)) break;
                }
                if (!progressed) break;
                continue;
            }
            ApplyTicketRow(s, committed.Row);
            remaining.RemoveRange(0, take);
            done += take;
            own = true;
            pieces |= epic;
        }

        while (remaining.Count > 0)
        {
            int take = Math.Min(remaining.Count, 56);
            var batch = remaining.Take(take).ToArray();
            var committed = TryCommitBlueDisassembly(s.Selected, batch, ownMachine: false, machine: 0, out bool epic);
            if (committed.Row == null)
            {
                bool progressed = false;
                foreach (var item in batch)
                {
                    var one = TryCommitBlueDisassembly(s.Selected, [item], ownMachine: false, machine: 0, out epic);
                    if (one.Row == null)
                    {
                        remaining.RemoveAll(t => t.Slot == item.Slot);
                        continue;
                    }
                    ApplyTicketRow(s, one.Row);
                    remaining.RemoveAll(t => t.Slot == item.Slot);
                    done++;
                    system = true;
                    pieces |= epic;
                    progressed = true;
                }
                if (!progressed) break;
                continue;
            }
            ApplyTicketRow(s, committed.Row);
            remaining.RemoveRange(0, take);
            done += take;
            system = true;
            pieces |= epic;
        }

        return (done, own, system, pieces);
    }

    private static bool CanUseOwnDisassembler(CharRow? row, out int machine, out int durability)
    {
        machine = 0;
        durability = 0;
        if (row == null || ExpertJobs.Current(row) != 3) return false;
        var job = ExpertJobs.State(row);
        machine = job?["machine_level"]?.GetValue<int>() ?? 0;
        durability = job?["durability"]?.GetValue<int>() ?? 0;
        return machine is >= 1 and <= 11 && durability > 0;
    }

    private (CharRow? Row, List<(ushort Slot, uint ItemId, uint Granted)>? Rewards) TryCommitBlueDisassembly(
        CharRow? row, IReadOnlyList<(int Slot, long ItemId, long Count)> batch, bool ownMachine, int machine, out bool epicPieces)
    {
        epicPieces = false;
        if (row == null || batch.Count == 0) return (null, null);
        var planned = new List<(uint ItemId, uint Qty)>();
        int gain = 0;
        foreach (var item in batch)
        {
            if (ownMachine)
            {
                // 與手動 op235 自己的分解機完全相同的產物/經驗計算。
                var result = ExpertJobs.Recover(item.ItemId, 0, machine);
                if (result.Count == 0) return (null, null);
                planned.Add((result.Product, result.Count));
                gain += result.Exp;
                AppendDisassemblyMaterials(planned, (uint)item.ItemId,
                    EquipmentMetadata.Rarity(item.ItemId), true, Random.Shared);
                continue;
            }
            // 與手動 op26 城鎮系統分解機完全相同的產物計算。
            var ordinary = DisassemblyRewards((uint)item.ItemId, Random.Shared, out bool known);
            if (!known || ordinary.Count == 0) return (null, null);
            planned.AddRange(ordinary);
        }
        var slots = batch.Select(t => (ushort)t.Slot).ToArray();
        var committed = _store.CommitDisassemblyWithPieces(row, slots, planned, out var epic, out _, ownMachine, -1, gain);
        epicPieces = epic.Count > 0;
        return committed;
    }

    private static bool TryCollectCleanupTargets(CharRow row, int rarity, bool disjoint,
        out (int Slot, long ItemId, long Count)[] targets)
    {
        targets = [];
        var inventory = CharStore.GetInventory(row);
        using var doc = JsonDocument.Parse(row.StateJson);
        var state = doc.RootElement;
        // 現行存檔 inventory 恰為 [slot,item,count]；不熟悉的逐件格式不做批量處理。
        if (!state.TryGetProperty("inventory", out var raw) || raw.ValueKind != JsonValueKind.Array ||
            raw.GetArrayLength() != inventory.Count ||
            raw.EnumerateArray().Any(i => i.ValueKind != JsonValueKind.Array || i.GetArrayLength() != 3) ||
            inventory.Select(i => i.Slot).Distinct().Count() != inventory.Count)
            return false;

        // 打造/強化/附魔、異界氣息、未封裝與各類鎖定記錄所在的格子一律保留。
        var keep = new HashSet<int>();
        foreach (string key in new[] { "equipment_craft", "change_ability", "unsealed",
            "equipment_lock", "inventory_locks", "sort_lock" })
        {
            if (!state.TryGetProperty(key, out var map) || map.ValueKind == JsonValueKind.Null) continue;
            if (map.ValueKind != JsonValueKind.Object) return false;
            foreach (var field in map.EnumerateObject())
            {
                if (!int.TryParse(field.Name, out int slot)) return false;
                keep.Add(slot);
            }
        }

        int last = Math.Min(64, 40 + CharStore.GetExpansionExtraSlots(row));
        var craft = CharStore.GetCraftState(row);
        targets = inventory.Where(i => i.Slot >= 9 && i.Slot <= last && i.Count == 1 &&
                !keep.Contains(i.Slot) && CleanupGear(i.ItemId, rarity, disjoint) &&
                !(disjoint && craft.TryGetValue(i.Slot, out var mark) &&
                    (mark.NoDisassembly || mark.Fusion != null) && mark.Item == i.ItemId))
            .OrderBy(i => i.Slot).ToArray();
        return true;
    }

    // 只認可穿戴裝備（武器/防具/首飾/特殊裝備位），稱號、寵物、時裝、
    // 任務物品、租借裝備都不處理；白裝還必須有商店賣價。
    private static bool CleanupGear(long id, int rarity, bool disjoint)
    {
        int itemRarity = EquipmentMetadata.Rarity(id);
        if ((disjoint ? itemRarity != 1 : itemRarity != rarity) ||
            EquipmentMetadata.WornSlot(id) is < 11 or 17 or > 23 ||
            GiftCatalog.IsTitle(id) || GiftCatalog.IsCreature(id) || CharStore.AvatarWornSlot(id) >= 0 ||
            QuestCollectionDrops.IsQuestItem(id) ||
            PcRoomRental.IsRental(id) || PrivilegeRentals.Contains(id))
            return false;
        return disjoint || EquipmentMetadata.SellPrice(id) > 0;
    }
}
