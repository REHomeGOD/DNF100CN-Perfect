#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal sealed record PetMigration(CharRow Row, int Moved, int Blocked);

    // Stock migration for pets stranded in the main bag by grant paths that
    // used to skip pet classification (e.g. quest 2675's 63493 in equipment
    // slot 23). Pure plan: returns the new state, how many copies moved and
    // how many stayed because their pet-tab section is full. Bag removal
    // and pet_inventory write land in the same state, committed once by
    // MigrateBagPets, so a copy can neither vanish nor duplicate. Partial
    // stacks keep their remainder in the original bag slot.
    internal static (string? State, int Moved, int Blocked) PlanBagPetMigration(CharRow row)
    {
        var inv = GetInventory(row);
        if (inv.Select(i => i.Slot).Distinct().Count() != inv.Count) return (null, 0, 0);
        var candidates = inv.Where(i => i.Count > 0 && IsPetTabItem(i.ItemId)).ToArray();
        if (candidates.Length == 0) return (null, 0, 0);
        var craft = GetCraftState(row);
        string state = row.StateJson;
        int moved = 0, blocked = 0;
        var cleared = new List<int>();
        foreach (var entry in candidates)
        {
            // A craft/change-ability record pinned to the bag slot is real
            // data we cannot carry into the pet tab; leave that copy put.
            if (craft.TryGetValue(entry.Slot, out var mark) && mark.Item == entry.ItemId)
            {
                blocked += (int)Math.Min(entry.Count, int.MaxValue);
                continue;
            }
            long remaining = entry.Count;
            while (remaining > 0)
            {
                // Food stacks merge in one plan; creatures/artifacts move
                // one copy at a time so a nearly full tab still takes what fits.
                long take = GiftCatalog.IsCreatureConsumable(entry.ItemId) ? remaining : 1;
                var planned = PlanPetTabItem(state, row, entry.ItemId, take, out _);
                if (planned == null)
                {
                    blocked += (int)Math.Min(remaining, int.MaxValue);
                    break;
                }
                state = planned;
                moved += (int)take;
                remaining -= take;
            }
            int at = inv.FindIndex(i => i.Slot == entry.Slot);
            if (remaining == 0)
            {
                inv.RemoveAt(at);
                cleared.Add(entry.Slot);
            }
            else if (remaining != entry.Count)
                inv[at] = (entry.Slot, entry.ItemId, remaining);
        }
        if (moved == 0) return (null, 0, blocked);
        var root = JsonNode.Parse(state)!.AsObject();
        foreach (int slot in cleared)
            if (!ClearBagPosition(root, row, slot, false)) return (null, 0, blocked + moved);
        state = WithInventory(root.ToJsonString(), inv);
        if (!GetInventory(row with { StateJson = state }).OrderBy(i => i.Slot)
                .SequenceEqual(inv.OrderBy(i => i.Slot)))
            return (null, 0, blocked + moved);
        return (state, moved, blocked);
    }

    // Commits the migration in one character-state write. Returns the
    // (possibly unchanged) row plus counts; null only when the commit
    // itself was rejected, in which case nothing moved.
    internal PetMigration? MigrateBagPets(CharRow row)
    {
        var (state, moved, blocked) = PlanBagPetMigration(row);
        if (state == null) return new PetMigration(row, 0, blocked);
        var saved = CommitCharacterState(row, state);
        return saved == null ? null : new PetMigration(saved, moved, blocked);
    }

    internal static string PetSelfTest()
    {
        var checks = new List<(string Name, bool Ok)>();
        void Check(string name, bool ok) => checks.Add((name, ok));
        CharRow Row(string state) => new(1, "selftest", 0, "pet-selftest", 100, 0, state);
        string FullPets(string state)
        {
            var pets = Enumerable.Range(0, 160)
                .Select(slot => PetProgress.New(slot, 63493, (uint)(slot + 1))).ToList();
            return PetInventory.Write(state, pets);
        }

        // Classification: known creature, timed variant, egg, kinds-only
        // creature (400990493 is [creature] in equipment-kinds), food.
        Check("classify-63493", IsPetTabItem(63493) && GiftCatalog.IsCreature(63493));
        Check("classify-63492", IsPetTabItem(63492));
        // 63120 is the quest-reward pet egg; its growth row is Max 0, so
        // assert classification + creature-slot planning, not the Egg flag.
        Check("classify-egg-63120", IsPetTabItem(63120) && PetProgress.Known(63120) &&
            PlanPetTabItem("{}", Row("{}"), 63120, 1, out var eggGrant) != null &&
            eggGrant.Slot is >= 0 and <= 159);
        Check("classify-kinds-creature", IsPetTabItem(400990493) && GiftCatalog.IsCreature(400990493));
        Check("classify-food", IsPetTabItem(24) && !GiftCatalog.IsCreature(24));
        Check("classify-nonpet", !IsPetTabItem(100331543));

        // Kinds-only creature plans into creature slots 0-159.
        var kindsState = PlanPetTabItem("{}", Row("{}"), 400990493, 1, out var kindsGrant);
        Check("plan-kinds-creature", kindsState != null && kindsGrant.Slot == 0 &&
            PetInventory.Read(Row(kindsState!)).Single().Item == 400990493u);

        // Quest reward path: pet + egg enter the pet tab, bag untouched.
        var questRow = Row("{\"inventory\":[[23,100331543,1]]}");
        var questInv = GetInventory(questRow);
        string questState = questRow.StateJson;
        bool questOk = TryAddQuestItems(questRow, questInv,
            new List<(long, long)> { (63493, 1), (63120, 1) }, ref questState, out _);
        var questPets = questOk ? PetInventory.Read(Row(questState)) : new List<PetItem>();
        Check("quest-reward-pet-tab", questOk && questPets.Count == 2 &&
            questPets.All(p => PetInventory.IsCreatureSlot(p.Slot) && p.Slot <= 159) &&
            questPets.Select(p => p.Item).Order().SequenceEqual(new uint[] { 63120, 63493 }) &&
            GetInventory(Row(questState)).SequenceEqual(questInv));
        // Full pet tab: hand-in fails, reward retained with the quest.
        var fullRow = Row(FullPets("{\"inventory\":[]}"));
        string fullState = fullRow.StateJson;
        Check("quest-reward-full-retained", !TryAddQuestItems(fullRow, GetInventory(fullRow),
            new List<(long, long)> { (63493, 1) }, ref fullState, out _));

        // Migration with room: stranded 63493 + food move, bag empties.
        var migRow = Row("{\"inventory\":[[23,63493,1],[65,24,5]]}");
        var (migState, migMoved, migBlocked) = PlanBagPetMigration(migRow);
        var migPets = migState == null ? new List<PetItem>() : PetInventory.Read(Row(migState));
        Check("migrate-with-room", migState != null && migMoved == 6 && migBlocked == 0 &&
            GetInventory(Row(migState!)).Count == 0 &&
            migPets.Any(p => p.Item == 63493u && p.Slot is >= 0 and <= 159) &&
            migPets.Any(p => p.Item == 24u && PetInventory.IsFoodSlot(p.Slot) && p.Serial == 5));
        // Idempotent: planning again on the migrated state moves nothing.
        var (againState, againMoved, againBlocked) =
            PlanBagPetMigration(Row(migState ?? migRow.StateJson));
        Check("migrate-idempotent", againState == null && againMoved == 0 && againBlocked == 0);
        // Full pet tab: copy stays in the bag, reported blocked, no state.
        var stuckRow = Row(FullPets("{\"inventory\":[[23,63493,1]]}"));
        var (stuckState, stuckMoved, stuckBlocked) = PlanBagPetMigration(stuckRow);
        Check("migrate-full-retained", stuckState == null && stuckMoved == 0 && stuckBlocked == 1 &&
            GetInventory(stuckRow).Single().ItemId == 63493);
        // Partial: one free creature slot takes one of two stacked copies.
        var partialPets = Enumerable.Range(0, 159)
            .Select(slot => PetProgress.New(slot, 63492, (uint)(slot + 1))).ToList();
        var partialRow = Row(PetInventory.Write("{\"inventory\":[[23,63493,2]]}", partialPets));
        var (partState, partMoved, partBlocked) = PlanBagPetMigration(partialRow);
        Check("migrate-partial", partState != null && partMoved == 1 && partBlocked == 1 &&
            GetInventory(Row(partState!)).Single() == (23, 63493L, 1L) &&
            PetInventory.Read(Row(partState!)).Count(p => p.Item == 63493u) == 1);

        bool ok = checks.All(c => c.Ok);
        return $"pet-selftest {(ok ? "PASS" : "FAIL")} " +
            string.Join(" ", checks.Select(c => $"{c.Name}={c.Ok}"));
    }
}
