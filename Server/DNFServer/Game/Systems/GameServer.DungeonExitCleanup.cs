using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // After a real dungeon-to-town return, sell leftover white gear and
    // disassemble leftover blue gear. Equipped, locked, avatar and otherwise
    // protected slots stay untouched. Town travel and login never enter here.
    private async Task AutoCleanupAfterDungeonAsync(Stream stream, GameSession s)
    {
        if (!CurrentPlayer(s) || s.Selected == null || s.Phase != "Town" || s.Stream != stream)
            return;
        if (s.PendingChangeAbility != null) return;

        var row = _store.FindCharacter(s.Selected.Id);
        if (row == null || row.AccountId != s.Account) return;
        ApplyTicketRow(s, row);

        int sold = AutoSellWhiteGear(stream, s);
        row = _store.FindCharacter(s.Selected.Id) ?? s.Selected;
        ApplyTicketRow(s, row);
        var disjoint = AutoDisassembleBlueGear(s);
        if (sold <= 0 && disjoint.Count <= 0) return;

        await SendItemMain13Async(stream, s);
        if (sold > 0)
            await SendAsync(stream, s, 0, 14, Packets.GoldWallet14((uint)Math.Max(0, CharStore.GetGold(s.Selected))),
                "dungeon-exit-wallet14");
        if (disjoint.Count > 0)
        {
            if (disjoint.EpicPieces) await SendEpicPieceListAsync(stream, s);
            if (disjoint.OwnMachine) await SendExpertProgressAsync(stream, s, row);
            if (_store.PostgresUp) await BattlePassFactAsync(stream, s, 17, disjoint.Count);
            else await RefreshPassViewAsync(stream, s);
            await PublishJourneyAsync(stream, s, rollover: true);
        }
        _log.Write($"DIAG dungeon-exit-cleanup char={s.Selected.Id} sold={sold} disjoint={disjoint.Count} own={disjoint.OwnMachine} system={disjoint.SystemMachine}");
    }

    private int AutoSellWhiteGear(Stream stream, GameSession s)
    {
        var row = s.Selected;
        if (row == null || !TryCollectCleanupTargets(row, rarity: 0, disjoint: false, out var targets) || targets.Length == 0)
            return 0;
        var items = targets.Select(i => (List: (byte)0, Slot: (ushort)i.Slot, Count: 1u)).ToArray();
        if (!CharStore.TryPrepareSale(row, items, out var next, out long total, out var detail) || total <= 0)
            return 0;
        if (!CurrentPlayer(s) || s.Stream != stream || s.Selected.Id != row.Id || s.Phase != "Town")
            return 0;
        var after = _store.CommitSale(row, next);
        if (after == null) return 0;
        ApplyTicketRow(s, after);
        _log.Write($"DIAG dungeon-exit-sale char={after.Id} items={detail} gold+{total} balance={CharStore.GetGold(after)}");
        return items.Length;
    }

    private (int Count, bool OwnMachine, bool SystemMachine, bool EpicPieces) AutoDisassembleBlueGear(GameSession s)
    {
        var row = s.Selected;
        if (row == null || !TryCollectCleanupTargets(row, rarity: 1, disjoint: true, out var targets) || targets.Length == 0)
            return (0, false, false, false);

        int done = 0;
        bool own = false, system = false, pieces = false;
        var remaining = targets.ToList();

        // Prefer the character's Disassembler machine while it still has uses.
        while (remaining.Count > 0 && CanUseOwnDisassembler(s.Selected, out int machine, out int durability))
        {
            int take = Math.Min(Math.Min(remaining.Count, durability), 56);
            var batch = remaining.Take(take).ToArray();
            var committed = TryCommitBlueDisassembly(s.Selected, batch, ownMachine: true, machine, out bool epic);
            if (committed.Row == null)
            {
                // Bag space or a single protected piece can reject the batch.
                // Retry one slot at a time, then leave leftovers for the town machine.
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

    private static bool CanUseOwnDisassembler(CharRow row, out int machine, out int durability)
    {
        machine = 0;
        durability = 0;
        if (row == null || ExpertJobs.Current(row) != 3) return false;
        var job = ExpertJobs.State(row);
        machine = job?["machine_level"]?.GetValue<int>() ?? 0;
        durability = job?["durability"]?.GetValue<int>() ?? 0;
        return machine is >= 1 and <= 11 && durability > 0;
    }

    private (CharRow Row, List<(ushort Slot, uint ItemId, uint Granted)> Rewards) TryCommitBlueDisassembly(
        CharRow row, IReadOnlyList<(int Slot, long ItemId, long Count)> batch, bool ownMachine, int machine, out bool epicPieces)
    {
        epicPieces = false;
        if (row == null || batch.Count == 0) return (null, null);
        var planned = new List<(uint ItemId, uint Qty)>();
        int gain = 0;
        foreach (var item in batch)
        {
            if (ownMachine)
            {
                var result = ExpertJobs.Recover(item.ItemId, 0, machine);
                if (result.Count == 0) return (null, null);
                planned.Add((result.Product, result.Count));
                gain += result.Exp;
                AppendDisassemblyMaterials(planned, (uint)item.ItemId,
                    EquipmentMetadata.Rarity(item.ItemId), true, Random.Shared);
                continue;
            }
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
        if (!state.TryGetProperty("inventory", out var raw) || raw.ValueKind != JsonValueKind.Array ||
            raw.GetArrayLength() != inventory.Count ||
            raw.EnumerateArray().Any(i => i.ValueKind != JsonValueKind.Array || i.GetArrayLength() != 3) ||
            inventory.Select(i => i.Slot).Distinct().Count() != inventory.Count)
            return false;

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

    // Same wearable-equipment filter as the town shortcut helper: bag gear only,
    // never titles, creatures or avatars. White sells; blue disassembles.
    private static bool CleanupGear(long id, int rarity, bool disjoint)
    {
        if (EquipmentMetadata.Rarity(id) != rarity ||
            EquipmentMetadata.WornSlot(id) is < 11 or 17 or > 23 ||
            GiftCatalog.IsTitle(id) || GiftCatalog.IsCreature(id) || CharStore.AvatarWornSlot(id) >= 0 ||
            PcRoomRental.IsRental(id) || PrivilegeRentals.Contains(id))
            return false;
        return disjoint || EquipmentMetadata.SellPrice(id) > 0;
    }
}
