#nullable enable
using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

// Admission transaction for the three reference Tayberrs entries. The C16
// handler calls this only for the exact production ids after its ordinary
// gate checks; the transaction revalidates the immutable row and commits the
// chosen ticket/material and fatigue in one CAS. N29 is installed separately
// by Packets.LoadTayberrsRooms from current-PVF wire evidence.
public sealed partial class CharStore
{
    internal readonly record struct TayberrsEntryRule(
        int MinimumLevel,
        int Difficulty,
        int Fatigue,
        int PartyLimit,
        uint MaterialItem,
        int MaterialCount);

    internal readonly record struct TayberrsEntryPlan(
        string StateJson,
        uint Item,
        int Count,
        bool MaterialFallback,
        int FatigueBefore,
        int FatigueDeducted,
        int FatigueRemaining);

    internal enum TayberrsC16Decision
    {
        NotTayberrs,
        NotOrdinaryEntry,
        WrongDifficulty,
        LevelTooLow,
        InvalidPartySize,
        PartyLimitExceeded,
        UnavailableMissingRoomData,
        Ready
    }

    // Order is part of the payment contract, not inventory-slot order.
    internal static readonly uint[] TayberrsTicketOrder =
        { 10306643u, 10309332u, 490012364u, 490013702u, 490013879u };

    internal static TayberrsEntryRule? GetTayberrsEntryRule(uint dungeon) => dungeon switch
    {
        291100320u => new(95, 2, 10, 0, 10158964u, 1),
        291100322u => new(95, 2, 10, 1, 10158964u, 1),
        5349u => new(95, 2, 10, 1, 10158700u, 6),
        _ => null
    };

    // Admission requires the exact production id and the complete validated
    // room snapshot installed in Packets. This is only the entry/room slice:
    // dedicated drops, card settlement and clear counters are not implied.
    internal static bool TayberrsSessionResourcesReady(uint dungeon) =>
        GetTayberrsEntryRule(dungeon) is not null &&
        TayberrsWireCatalog.IsReady && RiftRoomCatalog.IsRuntimeWired;

    // Pure gate used by ordinary C16 before any payment or session mutation.
    // GameServer separately requires the real town/gate, current owner and
    // no special-party/channel or classic-hell option.
    internal static TayberrsC16Decision CheckTayberrsC16Entry(
        CharRow row, uint dungeon, int difficulty, int partySize, bool specialRun)
    {
        if (GetTayberrsEntryRule(dungeon) is not { } rule) return TayberrsC16Decision.NotTayberrs;
        if (specialRun) return TayberrsC16Decision.NotOrdinaryEntry;
        if (difficulty != rule.Difficulty) return TayberrsC16Decision.WrongDifficulty;
        if (row is null || row.Level < rule.MinimumLevel) return TayberrsC16Decision.LevelTooLow;
        if (partySize < 1) return TayberrsC16Decision.InvalidPartySize;
        if (rule.PartyLimit > 0 && partySize > rule.PartyLimit) return TayberrsC16Decision.PartyLimitExceeded;
        if (!TayberrsSessionResourcesReady(dungeon)) return TayberrsC16Decision.UnavailableMissingRoomData;
        return TayberrsC16Decision.Ready;
    }

    internal static TayberrsEntryPlan? PlanTayberrsEntry(CharRow row, uint dungeon) =>
        PlanTayberrsEntry(row, dungeon, DateTimeOffset.UtcNow);

    // Pure snapshot planner: inventories, fatigue and all checks are computed
    // from the supplied row. Nothing is written until EnterTayberrsRift calls
    // CommitCharacterState once with the original row as its CAS expectation.
    internal static TayberrsEntryPlan? PlanTayberrsEntry(CharRow row, uint dungeon, DateTimeOffset now)
    {
        if (row is null || string.IsNullOrWhiteSpace(row.StateJson)) return null;
        if (GetTayberrsEntryRule(dungeon) is not { } rule || row.Level < rule.MinimumLevel) return null;

        try
        {
            string state = NormalizeFatigueState(row.StateJson, now);
            CharRow normalized = row with { StateJson = state };
            int fatigueBefore = GetFatigueAt(normalized, now);
            if (fatigueBefore < GmPanelRates.Cost(rule.Fatigue)) return null;

            uint debitItem = 0;
            int debitCount = 0;
            bool materialFallback = false;

            // Match other normal entry paths: GM free-ticket mode waives items,
            // while the fatigue helper still applies the configured fatigue rate.
            if (!GmPanelRates.FreeTickets)
            {
                var inventory = GetInventory(normalized);
                foreach (uint ticket in TayberrsTicketOrder)
                {
                    if (inventory.Any(i => i.Slot >= 3 && i.ItemId == ticket && i.Count > 0 && !LockedInBag(normalized, i.Slot)))
                    {
                        debitItem = ticket;
                        debitCount = 1;
                        break;
                    }
                }

                if (debitItem == 0)
                {
                    debitItem = rule.MaterialItem;
                    debitCount = rule.MaterialCount;
                    materialFallback = true;
                }

                // Work only on the local inventory snapshot. ConsumeQuestItems
                // may have partially changed it when it returns false, but this
                // plan is discarded and the persisted row is never touched.
                int gold = GetGold(normalized);
                if (!ConsumeQuestItems(normalized, inventory, new[] { checked((int)debitItem), debitCount }, ref gold))
                    return null;
                string afterInventory = WithInventory(state, inventory);
                if (ReferenceEquals(afterInventory, state)) return null;
                state = afterInventory;
            }

            var charged = ChargeFatigueInState(state, rule.Fatigue, now);
            int fatigueRemaining = charged.Remaining;
            if (fatigueRemaining < 0 || fatigueRemaining > fatigueBefore) return null;
            return new TayberrsEntryPlan(
                charged.State,
                debitItem,
                debitCount,
                materialFallback,
                fatigueBefore,
                fatigueBefore - fatigueRemaining,
                fatigueRemaining);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException
            or OverflowException or ArgumentException or NullReferenceException)
        {
            return null;
        }
    }

    internal CharRow? EnterTayberrsRift(CharRow expected, uint dungeon) =>
        EnterTayberrsRift(expected, dungeon, DateTimeOffset.UtcNow);

    // Returns the committed row, or null when validation/planning fails or the
    // single compare-and-swap loses to another writer. Callers must only adopt
    // the returned row after null-checking it (same convention as PrepareQuestDungeon).
    internal CharRow? EnterTayberrsRift(CharRow expected, uint dungeon, DateTimeOffset now)
    {
        if (expected is null) return null;
        if (PlanTayberrsEntry(expected, dungeon, now) is not { } plan) return null;
        return CommitCharacterState(expected, plan.StateJson);
    }

    internal static string TayberrsRiftSelfTest()
    {
        static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("tayberrs-rift-selftest FAIL " + name);
        }

        var now = new DateTimeOffset(2026, 12, 26, 8, 0, 0, TimeSpan.Zero);
        string MakeState(int fatigue, (int Slot, uint ItemId, long Count)[] items, Action<JsonObject>? extra = null)
        {
            var inventory = new JsonArray();
            foreach (var item in items)
                inventory.Add(new JsonArray(JsonValue.Create(item.Slot), JsonValue.Create(item.ItemId), JsonValue.Create(item.Count)));
            var root = new JsonObject
            {
                ["level"] = 95,
                ["fatigue"] = fatigue,
                ["fatigue_limit"] = 156,
                ["fatigue_day"] = FatigueDay(now),
                ["inventory"] = inventory
            };
            extra?.Invoke(root);
            return root.ToJsonString();
        }

        CharRow Row(string state, int level = 95) =>
            new(32100, "tayberrs-selftest", 0, "TayberrsSelftest", level, 0, state);
        long Held(CharRow row, uint item) => GetInventory(row).Where(i => i.ItemId == item).Sum(i => i.Count);

        Check(TayberrsTicketOrder.SequenceEqual(new uint[] { 10306643u, 10309332u, 490012364u, 490013702u, 490013879u }), "ticket-order");
        Check(RiftAdmissionPolicy.TayberrsPasses.SequenceEqual(TayberrsTicketOrder), "policy-order-agrees");
        Check(GetTayberrsEntryRule(291100320u) == new TayberrsEntryRule(95, 2, 10, 0, 10158964u, 1), "rule-normal");
        Check(GetTayberrsEntryRule(291100322u) == new TayberrsEntryRule(95, 2, 10, 1, 10158964u, 1), "rule-solo");
        Check(GetTayberrsEntryRule(5349u) == new TayberrsEntryRule(95, 2, 10, 1, 10158700u, 6), "rule-guide");
        Check(GetTayberrsEntryRule(291100321u) is null, "quest-mode-not-production");
        Check(TayberrsSessionResourcesReady(291100320u) && TayberrsSessionResourcesReady(291100322u) && TayberrsSessionResourcesReady(5349u),
            "production-room-data-ready wire=" + TayberrsWireCatalog.LoadError + " compact=" + RiftRoomCatalog.LoadError);
        Check(!TayberrsSessionResourcesReady(291100321u), "story-mode-not-ready");

        // C16-facing gate: the complete production room set is now ready;
        // invalid shapes are still rejected before the Ready branch.
        Check(CheckTayberrsC16Entry(Row("{}"), 291100320u, 2, 4, false) == TayberrsC16Decision.Ready, "gate-normal-party-allowed");
        Check(CheckTayberrsC16Entry(Row("{}"), 291100322u, 2, 1, false) == TayberrsC16Decision.Ready, "gate-solo-valid");
        Check(CheckTayberrsC16Entry(Row("{}"), 5349u, 2, 1, false) == TayberrsC16Decision.Ready, "gate-guide-valid");
        Check(CheckTayberrsC16Entry(Row("{}"), 291100322u, 2, 2, false) == TayberrsC16Decision.PartyLimitExceeded, "gate-solo-party-limit");
        Check(CheckTayberrsC16Entry(Row("{}"), 5349u, 2, 2, false) == TayberrsC16Decision.PartyLimitExceeded, "gate-guide-party-limit");
        Check(CheckTayberrsC16Entry(Row("{}"), 291100320u, 1, 1, false) == TayberrsC16Decision.WrongDifficulty, "gate-fixed-difficulty");
        Check(CheckTayberrsC16Entry(Row("{}", 94), 291100322u, 2, 1, false) == TayberrsC16Decision.LevelTooLow, "gate-level");
        Check(CheckTayberrsC16Entry(Row("{}"), 5349u, 2, 1, true) == TayberrsC16Decision.NotOrdinaryEntry, "gate-special-run");
        Check(CheckTayberrsC16Entry(Row("{}"), 291100322u, 2, 0, false) == TayberrsC16Decision.InvalidPartySize, "gate-invalid-party");
        Check(CheckTayberrsC16Entry(Row("{}"), 291100321u, 2, 1, false) == TayberrsC16Decision.NotTayberrs, "gate-other-dungeon");

        // Slot order is deliberately the reverse of payment priority. The
        // highest-priority ticket is in the highest slot and has two copies.
        string allTickets = MakeState(100, new[]
        {
            (3, 490013879u, 1L), (4, 490013702u, 1L), (5, 490012364u, 1L),
            (6, 10309332u, 1L), (7, 10306643u, 2L), (8, 10158964u, 1L)
        });
        var original = Row(allTickets);
        var firstPlan = PlanTayberrsEntry(original, 291100320u, now);
        Check(firstPlan is { Item: 10306643u, Count: 1, MaterialFallback: false, FatigueBefore: 100, FatigueDeducted: 10, FatigueRemaining: 90 }, "first-ticket-wins");
        Check(original.StateJson == allTickets, "planner-does-not-mutate-input");
        var afterFirst = Row(firstPlan!.Value.StateJson);
        Check(Held(afterFirst, 10306643u) == 1 && Held(afterFirst, 10309332u) == 1 && Held(afterFirst, 10158964u) == 1, "only-selected-ticket-copy-consumed");
        foreach (uint ticket in TayberrsTicketOrder)
            Check(PlanTayberrsEntry(Row(MakeState(100, new[] { (3, ticket, 1L) })), 291100320u, now) is { Item: var picked, Count: 1, MaterialFallback: false } && picked == ticket, "ticket-" + ticket);

        var guidePlan = PlanTayberrsEntry(Row(MakeState(20, new[] { (3, 10158700u, 4L), (4, 10158700u, 2L) })), 5349u, now);
        Check(guidePlan is { Item: 10158700u, Count: 6, MaterialFallback: true, FatigueDeducted: 10, FatigueRemaining: 10 }, "guide-material-split-stacks");
        Check(GetInventory(Row(guidePlan!.Value.StateJson)).Count == 0, "guide-material-fully-consumed");
        foreach (uint solo in new[] { 291100320u, 291100322u })
        {
            var materialPlan = PlanTayberrsEntry(Row(MakeState(100, new[] { (3, 10158964u, 2L) })), solo, now);
            Check(materialPlan is { Item: 10158964u, Count: 1, MaterialFallback: true, FatigueDeducted: 10, FatigueRemaining: 90 }, "normal-material-" + solo);
            Check(Held(Row(materialPlan!.Value.StateJson), 10158964u) == 1, "normal-material-one-left-" + solo);
        }

        Check(PlanTayberrsEntry(Row(MakeState(156, new[] { (3, 10158700u, 6L) })), 291100320u, now) is null, "wrong-material-normal");
        Check(PlanTayberrsEntry(Row(MakeState(156, new[] { (3, 10158964u, 6L) })), 5349u, now) is null, "wrong-material-guide");
        Check(PlanTayberrsEntry(Row(MakeState(156, Array.Empty<(int, uint, long)>())), 5349u, now) is null, "no-ticket-no-material");
        Check(PlanTayberrsEntry(Row(MakeState(9, new[] { (3, 10306643u, 1L) })), 291100320u, now) is null, "fatigue-short");
        Check(PlanTayberrsEntry(Row(MakeState(156, new[] { (3, 10306643u, 1L) }), 94), 291100320u, now) is null, "level-94");
        Check(PlanTayberrsEntry(Row(MakeState(156, new[] { (3, 10306643u, 1L) })), 291100321u, now) is null, "unknown-dungeon");

        var locked = Row(MakeState(50, new[] { (3, 10306643u, 1L), (4, 10158964u, 1L) }, root => root["inventory_locks"] = new JsonObject { ["3"] = 1 }));
        var lockedPlan = PlanTayberrsEntry(locked, 291100320u, now);
        Check(lockedPlan is { Item: 10158964u, Count: 1, MaterialFallback: true }, "locked-ticket-skipped");
        Check(Held(Row(lockedPlan!.Value.StateJson), 10306643u) == 1 && Held(Row(lockedPlan.Value.StateJson), 10158964u) == 0, "locked-ticket-preserved");

        // Exercise the real one-commit path against a throwaway local store.
        // No server/config/database in the repository is touched.
        string rootDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tayberrs-rift-selftest-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(rootDir);
        CharStore? store = null;
        CharStore? reopened = null;
        try
        {
            var log = new FileLog(rootDir);
            var cfg = AppConfig.Load(rootDir, log);
            store = new CharStore(cfg, log, rootDir);
            string initial = MakeState(50, new[] { (3, 10309332u, 1L), (4, 10158964u, 2L) }, root =>
            {
                root["daybreak_day"] = FatigueDay(now);
                root["daybreak_spent"] = 1;
                root["daybreak_extra"] = 2;
                root["assault_spent"] = 2;
                root["assault_extra"] = 1;
                root["assault_hidden_spent"] = 1;
                root["watcher_gauge"] = 12345;
                root["quest_clear_counts"] = new JsonObject { ["12345"] = 7 };
            });
            var seeded = Row(initial);
            lock (store._gate) store._file.Characters.Add(seeded);
            store.SaveFile();
            Check(store.FlushPendingSave(), "temp-store-seed-flush");

            var committed = store.EnterTayberrsRift(seeded, 291100320u, now)
                ?? throw new InvalidOperationException("tayberrs-rift-selftest FAIL cas-first-commit");
            Check(Held(committed, 10309332u) == 0 && Held(committed, 10158964u) == 2 && GetFatigueAt(committed, now) == 40, "cas-first-debit");
            var refused = store.EnterTayberrsRift(seeded, 291100320u, now);
            var stored = store.ListCharacters("tayberrs-selftest").Single();
            Check(refused is null && stored.StateJson == committed.StateJson, "cas-stale-rejected-without-overwrite");

            var second = store.EnterTayberrsRift(stored, 291100320u, now)
                ?? throw new InvalidOperationException("tayberrs-rift-selftest FAIL cas-second-material-fallback");
            Check(Held(second, 10158964u) == 1 && GetFatigueAt(second, now) == 30, "cas-second-debit");
            Check(store.EnterTayberrsRift(committed, 291100320u, now) is null, "cas-second-stale-rejected");
            stored = store.ListCharacters("tayberrs-selftest").Single();
            Check(stored.StateJson == second.StateJson, "cas-stored-final");
            var final = JsonNode.Parse(stored.StateJson)!.AsObject();
            Check(final["daybreak_spent"]!.GetValue<int>() == 1 && final["daybreak_extra"]!.GetValue<int>() == 2, "old-daybreak-untouched");
            Check(final["assault_spent"]!.GetValue<int>() == 2 && final["assault_extra"]!.GetValue<int>() == 1 && final["assault_hidden_spent"]!.GetValue<int>() == 1, "old-assault-untouched");
            Check(final["watcher_gauge"]!.GetValue<int>() == 12345 && final["quest_clear_counts"]!["12345"]!.GetValue<int>() == 7, "other-progress-untouched");
            Check(store.FlushPendingSave(), "temp-store-cas-flush");

            reopened = new CharStore(cfg, log, rootDir);
            var persisted = reopened.ListCharacters("tayberrs-selftest").Single();
            Check(persisted.StateJson == stored.StateJson && Held(persisted, 10158964u) == 1 && GetFatigueAt(persisted, now) == 30, "cas-reopen-persisted");
            Check(reopened.FlushPendingSave(), "temp-store-reopen-flush");
        }
        finally
        {
            if (store is not null) store.FlushPendingSave();
            if (reopened is not null) reopened.FlushPendingSave();
            try { System.IO.Directory.Delete(rootDir, true); } catch { }
        }

        return "tayberrs-rift-selftest PASS plan-order-fallback-cas-reopen c16-gate-ready";
    }
}
