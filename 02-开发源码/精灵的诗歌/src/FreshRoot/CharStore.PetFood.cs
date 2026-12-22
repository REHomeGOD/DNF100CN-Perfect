#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Pet food slots store the stack count in Serial. Capacity follows the
    // same bag stack table; creature consumables currently have no tighter cap.
    private static long PetConsumableStackCap(long item)
    {
        long cap = StackCapacity(item);
        return cap > int.MaxValue ? int.MaxValue : cap;
    }

    // Places as many units as the pet consumable tab can hold. Remainder stays
    // with the caller so a full tab never drops items.
    internal static long PlacePetConsumable(List<PetItem> pets, long item, long count,
        out (int Slot, long Count, bool IsNew) grant)
    {
        grant = (-1, 0, false);
        if (!GiftCatalog.IsCreatureConsumable(item) || count <= 0 || item is <= 0 or > uint.MaxValue)
            return 0;
        if (pets.Select(p => p.Slot).Distinct().Count() != pets.Count) return 0;
        long cap = PetConsumableStackCap(item);
        if (cap <= 0) return 0;
        uint id = (uint)item;
        long remaining = count;
        foreach (int i in Enumerable.Range(0, pets.Count)
            .Where(n => PetInventory.IsFoodSlot(pets[n].Slot) && pets[n].Item == id)
            .OrderBy(n => pets[n].Slot).ToArray())
        {
            if (remaining <= 0) break;
            var old = pets[i];
            if (old.Serial >= cap) continue;
            long add = Math.Min(remaining, cap - old.Serial);
            if (add <= 0) continue;
            pets[i] = old with { Serial = (uint)(old.Serial + add) };
            remaining -= add;
            if (grant.Slot < 0) grant = (old.Slot, old.Serial + add, false);
        }
        var used = pets.Select(p => p.Slot).ToHashSet();
        while (remaining > 0)
        {
            int slot = FirstFreeSlot(used, 216, 271);
            if (slot < 0) break;
            long put = Math.Min(remaining, cap);
            used.Add(slot);
            pets.Add(new PetItem(slot, id, (uint)put));
            remaining -= put;
            if (grant.Slot < 0) grant = (slot, put, true);
        }
        return count - remaining;
    }

    internal static bool TryPlacePetConsumable(List<PetItem> pets, long item, long count,
        out (int Slot, long Count, bool IsNew) grant)
    {
        grant = (-1, 0, false);
        return count > 0 && PlacePetConsumable(pets, item, count, out grant) == count;
    }

    // Older Cera, mail and GM grants left pet food in the main bag. Move what
    // fits into slots 216..271 and keep any overflow in the original bag row.
    public CharRow RelocateBagPetConsumables(CharRow row)
    {
        var inv = GetInventory(row);
        if (!inv.Any(i => GiftCatalog.IsCreatureConsumable(i.ItemId))) return row;
        var pets = PetInventory.Read(row);
        if (pets.Select(p => p.Slot).Distinct().Count() != pets.Count) return row;
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        var moves = new List<(uint Reason, int Slot, long Item, long Count)>();
        foreach (var item in inv.Where(i => GiftCatalog.IsCreatureConsumable(i.ItemId)).OrderBy(i => i.Slot))
        {
            if (item.Slot is < 3 or > ushort.MaxValue || item.Count is < 1 or > int.MaxValue) continue;
            if (LockedForCraft(root, item.Slot)) continue;
            long placed = PlacePetConsumable(pets, item.ItemId, item.Count, out _);
            if (placed > 0) moves.Add((0u, item.Slot, item.ItemId, placed));
        }
        if (moves.Count == 0) return row;
        var next = PrepareBagRemoval(row, moves, out var remaining);
        if (next == null) return row;
        try
        {
            string updated = PetInventory.Write(WithInventory(next.ToJsonString(), remaining), pets);
            return CommitCharacterState(row, updated) ?? row;
        }
        catch (InvalidDataException) { return row; }
    }
}
