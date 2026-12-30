#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

internal sealed record TayberrsFrozenReward(
    string Key, uint Dungeon, uint PrimaryItem, int PrimaryCount, int WishCount, long CreatedAt);

internal sealed record TayberrsRewardFreezeResult(
    CharRow Row, TayberrsFrozenReward? Reward, bool Existing, bool AlreadyClaimed);

internal sealed record TayberrsClaimResult(CharRow Row, bool Duplicate, (uint Item, int Count)[] Items);

internal sealed record TayberrsFrozenPaid(string Key, uint Item, int Count, long CreatedAt);

internal sealed record TayberrsPaidFreezeResult(CharRow Row, TayberrsFrozenPaid? Reward, bool Existing, bool AlreadyClaimed);

internal sealed record TayberrsPaidClaimResult(CharRow Row, bool Duplicate, int Charged, uint Item, int Count);

internal sealed record TayberrsFrozenLord(string Key, int StoneCount, int OreCount, long CreatedAt);

internal sealed record TayberrsLordFreezeResult(CharRow Row, TayberrsFrozenLord Reward, bool Existing, bool AlreadyClaimed);

internal sealed record TayberrsLordClaimResult(CharRow Row, bool Duplicate, int StoneCount, int OreCount);

public sealed partial class CharStore
{
    internal const string TayberrsReceipts = "tayberrs_reward_receipts";
    internal const string TayberrsMailQueue = "tayberrs_reward_mail_pending";
    internal const string TayberrsPaidReceipts = "tayberrs_paid_receipts";
    internal const string TayberrsPaidMailQueue = "tayberrs_paid_mail_pending";
    internal const string TayberrsLordReceipts = "tayberrs_lord71_receipts";
    internal const string TayberrsLordMailQueue = "tayberrs_lord71_mail_pending";

    private static bool ReadTayberrsLord(JsonNode? node, string key, out TayberrsFrozenLord lord)
    {
        lord = null!;
        if (node is not JsonObject o || o["stone"] is not JsonValue sv || !sv.TryGetValue<int>(out int stone) ||
            o["ore"] is not JsonValue ov || !ov.TryGetValue<int>(out int ore) ||
            o["created"] is not JsonValue cv || !cv.TryGetValue<long>(out long created) ||
            stone != TayberrsLordRewardPolicy.StoneCount || ore is not (0 or TayberrsLordRewardPolicy.OreCount)) return false;
        lord = new(key, stone, ore, created);
        return true;
    }

    // Type71 is rolled once on a validated real terminal-boss death. This
    // receipt belongs to one run key and is independent from ground-drop,
    // free-card and paid-card receipts (which all use different keys).
    internal TayberrsLordFreezeResult? FreezeTayberrsLord(CharRow expected, string key, DateTimeOffset now,
        Func<int, int>? next = null)
    {
        if (expected is null || string.IsNullOrWhiteSpace(expected.StateJson) || string.IsNullOrEmpty(key)) return null;
        try
        {
            var root = JsonNode.Parse(expected.StateJson)!.AsObject();
            var receipts = root[TayberrsLordReceipts] as JsonObject;
            if (root.ContainsKey(TayberrsLordReceipts) && receipts is null) return null;
            receipts ??= new JsonObject();
            if (receipts.TryGetPropertyValue(key, out var oldNode))
            {
                if (!ReadTayberrsLord(oldNode, key, out var oldLord)) return null;
                bool done = root["dungeon_reward_receipts"] is JsonObject map &&
                    map[key] is JsonValue v && v.TryGetValue<bool>(out bool claimed) && claimed;
                return new(expected, oldLord, Existing: true, AlreadyClaimed: done);
            }
            var grants = TayberrsLordRewardPolicy.Roll(next ?? Random.Shared.Next);
            int stone = grants.Where(g => g.Item == TayberrsLordRewardPolicy.Stone).Sum(g => g.Count);
            int ore = grants.Where(g => g.Item == TayberrsLordRewardPolicy.Ore).Sum(g => g.Count);
            if (stone != TayberrsLordRewardPolicy.StoneCount || ore is not (0 or TayberrsLordRewardPolicy.OreCount)) return null;
            var frozen = new TayberrsFrozenLord(key, stone, ore, now.ToUnixTimeSeconds());
            receipts[key] = new JsonObject { ["stone"] = stone, ["ore"] = ore, ["created"] = frozen.CreatedAt };
            root[TayberrsLordReceipts] = receipts;
            var saved = CommitCharacterState(expected, root.ToJsonString());
            return saved is null ? null : new(saved, frozen, Existing: false, AlreadyClaimed: false);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException
            or OverflowException or ArgumentException or NullReferenceException)
        {
            return null;
        }
    }

    private static bool ReadTayberrsLordPending(JsonNode? node, out int stone, out int ore)
    {
        stone = ore = 0;
        return node is JsonObject o && o["stone"] is JsonValue sv && sv.TryGetValue<int>(out stone) &&
            o["ore"] is JsonValue ov && ov.TryGetValue<int>(out ore) &&
            stone == TayberrsLordRewardPolicy.StoneCount && ore is not (0 or TayberrsLordRewardPolicy.OreCount);
    }

    // Direct inventory grant, one character CAS, same durable receipt as
    // retries. Full bag returns null and changes neither inventory nor receipt.
    internal TayberrsLordClaimResult? ClaimTayberrsLordReward(CharRow expected, string key)
    {
        if (expected is null || string.IsNullOrEmpty(expected.AccountId) || string.IsNullOrEmpty(key)) return null;
        try
        {
            var root = JsonNode.Parse(expected.StateJson)!.AsObject();
            if (root[TayberrsLordReceipts] is not JsonObject receipts || !receipts.TryGetPropertyValue(key, out var node) ||
                !ReadTayberrsLord(node, key, out var lord)) return null;
            if (root["dungeon_reward_receipts"] is JsonObject map && map[key] is JsonValue dv &&
                dv.TryGetValue<bool>(out bool done) && done) return new(expected, true, lord.StoneCount, lord.OreCount);
            var grants = new List<(long, long)> { (TayberrsLordRewardPolicy.Stone, lord.StoneCount) };
            if (lord.OreCount > 0) grants.Add((TayberrsLordRewardPolicy.Ore, lord.OreCount));
            var saved = GrantDungeonLoot(expected, key, grants);
            return saved is null || ReferenceEquals(saved, expected) ? null : new(saved, false, lord.StoneCount, lord.OreCount);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException
            or OverflowException or ArgumentException or NullReferenceException)
        {
            return null;
        }
    }

    // Full bag: atomically consume the lord receipt and freeze the same
    // already-rolled items into a durable pending-mail queue. No reroll.
    internal CharRow? ReserveTayberrsLordMail(CharRow expected, string key)
    {
        if (expected is null || string.IsNullOrEmpty(expected.AccountId) || string.IsNullOrEmpty(key)) return null;
        try
        {
            var root = JsonNode.Parse(expected.StateJson)!.AsObject();
            if (root[TayberrsLordReceipts] is not JsonObject receipts || !receipts.TryGetPropertyValue(key, out var node) ||
                !ReadTayberrsLord(node, key, out var lord)) return null;
            var done = root["dungeon_reward_receipts"] as JsonObject;
            if (done is not null && done[key] is JsonValue dv && dv.TryGetValue<bool>(out bool already) && already) return null;
            var pending = root[TayberrsLordMailQueue] as JsonObject;
            if (root.ContainsKey(TayberrsLordMailQueue) && pending is null) return null;
            pending ??= new JsonObject();
            if (pending.ContainsKey(key)) return null;
            pending[key] = new JsonObject { ["stone"] = lord.StoneCount, ["ore"] = lord.OreCount };
            root[TayberrsLordMailQueue] = pending;
            done ??= new JsonObject();
            done[key] = true;
            root["dungeon_reward_receipts"] = done;
            return CommitCharacterState(expected, root.ToJsonString());
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException
            or OverflowException or ArgumentException or NullReferenceException)
        {
            return null;
        }
    }

    internal CharRow? ConfirmTayberrsLordMail(CharRow expected, IEnumerable<string> keys)
    {
        try
        {
            var root = JsonNode.Parse(expected.StateJson)!.AsObject();
            if (root[TayberrsLordMailQueue] is not JsonObject pending) return null;
            foreach (string key in keys)
            {
                if (!pending.ContainsKey(key)) return null;
                pending.Remove(key);
            }
            if (pending.Count == 0) root.Remove(TayberrsLordMailQueue);
            return CommitCharacterState(expected, root.ToJsonString());
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException
            or OverflowException or ArgumentException or NullReferenceException)
        {
            return null;
        }
    }

    private static bool ReadTayberrsPaid(JsonNode? node, string key, out TayberrsFrozenPaid paid)
    {
        paid = null!;
        if (node is not JsonObject o || o["item"] is not JsonValue iv || !iv.TryGetValue<uint>(out uint item) ||
            o["count"] is not JsonValue cv || !cv.TryGetValue<int>(out int count) ||
            o["created"] is not JsonValue tv || !tv.TryGetValue<long>(out long created)) return false;
        paid = new(key, item, count, created);
        return true;
    }

    // Paid options are frozen independently from the free material limit.
    // Exhausted free material does not suppress the paid card. No charge is
    // made here; the single charge occurs with reward receipt on C71 row 1.
    internal TayberrsPaidFreezeResult? FreezeTayberrsPaid(CharRow expected, string key, DateTimeOffset now,
        Func<int, int>? next = null)
    {
        if (expected is null || string.IsNullOrWhiteSpace(expected.StateJson) || string.IsNullOrEmpty(key)) return null;
        try
        {
            var root = JsonNode.Parse(expected.StateJson)!.AsObject();
            var receipts = root[TayberrsPaidReceipts] as JsonObject;
            if (root.ContainsKey(TayberrsPaidReceipts) && receipts is null) return null;
            receipts ??= new JsonObject();
            if (receipts.TryGetPropertyValue(key, out var oldNode))
            {
                if (!ReadTayberrsPaid(oldNode, key, out var oldPaid)) return null;
                bool claimed = root["dungeon_reward_receipts"] is JsonObject done &&
                    done[key] is JsonValue v && v.TryGetValue<bool>(out bool already) && already;
                return new(expected, oldPaid, Existing: true, AlreadyClaimed: claimed);
            }
            var drop = TayberrsMaterialCardPolicy.RollPaid(next ?? Random.Shared.Next);
            var paid = new TayberrsFrozenPaid(key, drop.Item, drop.Count, now.ToUnixTimeSeconds());
            receipts[key] = new JsonObject { ["item"] = paid.Item, ["count"] = paid.Count, ["created"] = paid.CreatedAt };
            root[TayberrsPaidReceipts] = receipts;
            var saved = CommitCharacterState(expected, root.ToJsonString());
            return saved is null ? null : new(saved, paid, Existing: false, AlreadyClaimed: false);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException
            or OverflowException or ArgumentException or NullReferenceException)
        {
            return null;
        }
    }

    // Normal (non-golden, non-event) paid card: one CAS adds the frozen item
    // and deducts the exact 15580 gold. The existing dungeon receipt is shared
    // with the free card, so a replay cannot charge or grant again.
    internal TayberrsPaidClaimResult? ClaimTayberrsPaidReward(CharRow expected, string key, int price)
    {
        if (expected is null || string.IsNullOrEmpty(expected.AccountId) || string.IsNullOrEmpty(key) || price <= 0) return null;
        try
        {
            var root = JsonNode.Parse(expected.StateJson)!.AsObject();
            if (root[TayberrsPaidReceipts] is not JsonObject receipts || !receipts.TryGetPropertyValue(key, out var node) ||
                !ReadTayberrsPaid(node, key, out var paid)) return null;
            bool done = root["dungeon_reward_receipts"] is JsonObject prior &&
                prior[key] is JsonValue v && v.TryGetValue<bool>(out bool already) && already;
            if (done) return new(expected, true, 0, paid.Item, paid.Count);
            var saved = GrantDungeonLoot(expected, key, new List<(long, long)> { (paid.Item, paid.Count) }, goldCost: price);
            return saved is null || ReferenceEquals(saved, expected) ? null : new(saved, false, price, paid.Item, paid.Count);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException
            or OverflowException or ArgumentException or NullReferenceException)
        {
            return null;
        }
    }

    // Full bag for a paid card: deduct price and consume the receipt together
    // in character state, with a pending single-item mail row. Delivery is
    // completed idempotently by GameServer.DeliverTayberrsRewardMailAsync.
    internal CharRow? ReserveTayberrsPaidMail(CharRow expected, string key, int price)
    {
        if (price <= 0 || expected is null || string.IsNullOrEmpty(expected.AccountId) || string.IsNullOrEmpty(key)) return null;
        try
        {
            var root = JsonNode.Parse(expected.StateJson)!.AsObject();
            if (root[TayberrsPaidReceipts] is not JsonObject receipts || !receipts.TryGetPropertyValue(key, out var node) ||
                !ReadTayberrsPaid(node, key, out var paid)) return null;
            var done = root["dungeon_reward_receipts"] as JsonObject;
            if (done is not null && done[key] is JsonValue dv && dv.TryGetValue<bool>(out bool already) && already) return null;
            if (GetGold(expected) < price) return null;
            var pending = root[TayberrsPaidMailQueue] as JsonObject;
            if (root.ContainsKey(TayberrsPaidMailQueue) && pending is null) return null;
            pending ??= new JsonObject();
            if (pending.ContainsKey(key)) return null;
            pending[key] = new JsonObject { ["item"] = paid.Item, ["count"] = paid.Count, ["price"] = price };
            root[TayberrsPaidMailQueue] = pending;
            done ??= new JsonObject();
            done[key] = true;
            root["dungeon_reward_receipts"] = done;
            root["gold"] = GetGold(expected) - price;
            return CommitCharacterState(expected, root.ToJsonString());
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException
            or OverflowException or ArgumentException or NullReferenceException)
        {
            return null;
        }
    }

    internal CharRow? ConfirmTayberrsPaidMail(CharRow expected, IEnumerable<string> keys)
    {
        try
        {
            var root = JsonNode.Parse(expected.StateJson)!.AsObject();
            if (root[TayberrsPaidMailQueue] is not JsonObject pending) return null;
            foreach (string key in keys)
            {
                if (!pending.ContainsKey(key)) return null;
                pending.Remove(key);
            }
            if (pending.Count == 0) root.Remove(TayberrsPaidMailQueue);
            return CommitCharacterState(expected, root.ToJsonString());
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException
            or OverflowException or ArgumentException or NullReferenceException)
        {
            return null;
        }
    }

    // Reliable overflow hand-off inside the same character CAS. The reward
    // receipt is consumed here; its content stays in the pending-mail queue
    // until the mail file has fsynced and been linked back to this character.
    internal CharRow? ReserveTayberrsRewardMail(CharRow expected, string key)
    {
        if (expected is null || string.IsNullOrEmpty(expected.AccountId) || string.IsNullOrEmpty(key)) return null;
        try
        {
            var root = JsonNode.Parse(expected.StateJson)!.AsObject();
            if (root[TayberrsReceipts] is not JsonObject receipts || !receipts.TryGetPropertyValue(key, out var node) ||
                !ReadTayberrsReward(node, key, out var reward)) return null;
            var done = root["dungeon_reward_receipts"] as JsonObject;
            if (done is not null && done[key] is JsonValue v && v.TryGetValue<bool>(out bool already) && already) return null;
            var pending = root[TayberrsMailQueue] as JsonObject;
            if (root.ContainsKey(TayberrsMailQueue) && pending is null) return null;
            pending ??= new JsonObject();
            if (pending.ContainsKey(key)) return null;
            pending[key] = new JsonObject
            {
                ["primary"] = reward.PrimaryItem, ["primaryCount"] = reward.PrimaryCount, ["wishCount"] = reward.WishCount
            };
            root[TayberrsMailQueue] = pending;
            done ??= new JsonObject();
            done[key] = true;
            root["dungeon_reward_receipts"] = done;
            return CommitCharacterState(expected, root.ToJsonString());
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException
            or OverflowException or ArgumentException or NullReferenceException)
        {
            return null;
        }
    }

    internal CharRow? ConfirmTayberrsRewardMail(CharRow expected, IEnumerable<string> keys)
    {
        try
        {
            var root = JsonNode.Parse(expected.StateJson)!.AsObject();
            if (root[TayberrsMailQueue] is not JsonObject pending) return null;
            foreach (string key in keys)
            {
                if (!pending.ContainsKey(key)) return null;
                pending.Remove(key);
            }
            if (pending.Count == 0) root.Remove(TayberrsMailQueue);
            return CommitCharacterState(expected, root.ToJsonString());
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException
            or OverflowException or ArgumentException or NullReferenceException)
        {
            return null;
        }
    }

    private static bool ReadTayberrsReward(JsonNode? node, string key, out TayberrsFrozenReward reward)
    {
        reward = null!;
        if (node is not JsonObject o || o["dungeon"] is not JsonValue dv || !dv.TryGetValue<uint>(out uint dungeon) ||
            o["primary"] is not JsonValue pv || !pv.TryGetValue<uint>(out uint primary) ||
            o["primaryCount"] is not JsonValue pcv || !pcv.TryGetValue<int>(out int primaryCount) ||
            o["wishCount"] is not JsonValue wv || !wv.TryGetValue<int>(out int wishCount) ||
            o["created"] is not JsonValue cv || !cv.TryGetValue<long>(out long created) ||
            o["day"] is not JsonValue dayv || !dayv.TryGetValue<string>(out string? day) ||
            o["week"] is not JsonValue weekv || !weekv.TryGetValue<string>(out string? week) ||
            string.IsNullOrEmpty(day) || string.IsNullOrEmpty(week)) return false;
        reward = new TayberrsFrozenReward(key, dungeon, primary, primaryCount, wishCount, created);
        return true;
    }

    // Freeze exactly one material card per real run key. The receipt itself is
    // the durable daily/weekly usage ledger; old periods stop counting by
    // their day/week stamp without a second counter that could desynchronise.
    // Exhausted outcomes create no receipt and therefore do not consume usage.
    internal TayberrsRewardFreezeResult? FreezeTayberrsReward(CharRow expected, string key, uint dungeon,
        DateTimeOffset now, Func<int, int>? next = null)
    {
        if (expected is null || string.IsNullOrWhiteSpace(expected.StateJson) ||
            string.IsNullOrEmpty(key) || !RiftAdmissionPolicy.IsTayberrsFormal(dungeon) ||
            string.IsNullOrEmpty(expected.AccountId)) return null;
        try
        {
            var root = JsonNode.Parse(expected.StateJson)!.AsObject();
            var receipts = root[TayberrsReceipts] as JsonObject;
            if (root.ContainsKey(TayberrsReceipts) && receipts is null) return null;
            receipts ??= new JsonObject();
            string day = DungeonCountsDay(now), week = DungeonCountsWeek(now);
            if (receipts.TryGetPropertyValue(key, out var oldNode))
            {
                if (!ReadTayberrsReward(oldNode, key, out var oldReward) || oldReward.Dungeon != dungeon) return null;
                bool claimed = FreezeReceiptClaimed(root, key);
                return new(expected, oldReward, Existing: true, AlreadyClaimed: claimed);
            }
            int daily = 0, weekly = 0;
            foreach (var pair in receipts)
            {
                if (!ReadTayberrsReward(pair.Value, pair.Key, out var prior)) return null;
                var raw = pair.Value!.AsObject();
                if (raw["day"]!.GetValue<string>() == day) daily++;
                if (raw["week"]!.GetValue<string>() == week) weekly++;
            }
            var reward = TayberrsMaterialCardPolicy.Roll(dungeon, new( daily, weekly), next ?? Random.Shared.Next);
            if (reward is null) return new(expected, null, Existing: false, AlreadyClaimed: false);
            var row = new JsonObject
            {
                ["dungeon"] = dungeon, ["primary"] = reward.Value.Item, ["primaryCount"] = reward.Value.Count,
                ["wishCount"] = reward.Value.WishCount, ["created"] = now.ToUnixTimeSeconds(),
                ["day"] = day, ["week"] = week
            };
            receipts[key] = row;
            root[TayberrsReceipts] = receipts;
            var saved = CommitCharacterState(expected, root.ToJsonString());
            if (saved is null) return null;
            var frozen = new TayberrsFrozenReward(key, dungeon, reward.Value.Item, reward.Value.Count, reward.Value.WishCount,
                now.ToUnixTimeSeconds());
            return new(saved, frozen, Existing: false, AlreadyClaimed: false);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException
            or OverflowException or ArgumentException or NullReferenceException)
        {
            return null;
        }
    }

    private static bool FreezeReceiptClaimed(JsonObject root, string key) =>
        root["dungeon_reward_receipts"] is JsonObject done &&
        done[key] is JsonValue v && v.TryGetValue<bool>(out bool claimed) && claimed;

    // Reuses the existing durable item receipt inside GrantDungeonLoot. A
    // successful inventory write and the claim marker are one CAS. A full bag
    // returns null without changing either state, so the same card can be
    // retried after making room; no reward is silently dropped or duplicated.
    internal TayberrsClaimResult? ClaimTayberrsReward(CharRow expected, string key)
    {
        if (expected is null || string.IsNullOrEmpty(expected.AccountId) || string.IsNullOrEmpty(key)) return null;
        try
        {
            var root = JsonNode.Parse(expected.StateJson)!.AsObject();
            if (root[TayberrsReceipts] is not JsonObject receipts || !receipts.TryGetPropertyValue(key, out var node) ||
                !ReadTayberrsReward(node, key, out var reward)) return null;
            var items = new (uint Item, int Count)[] { (reward.PrimaryItem, reward.PrimaryCount),
                (TayberrsMaterialCardPolicy.Wish, reward.WishCount) };
            if (FreezeReceiptClaimed(root, key)) return new(expected, true, items);
            var saved = GrantDungeonLoot(expected, key,
                items.Select(x => ((long)x.Item, (long)x.Count)).ToList());
            if (saved is null) return null;
            return new(saved, saved.StateJson == expected.StateJson, items);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException
            or OverflowException or ArgumentException or NullReferenceException)
        {
            return null;
        }
    }

    internal static string TayberrsRewardStoreSelfTest()
    {
        static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("tayberrs-reward-store-selftest FAIL " + name);
        }
        long Held(CharRow character, uint item) =>
            GetInventory(character).Where(i => i.ItemId == item).Sum(i => i.Count);
        string rootDir = Path.Combine(Path.GetTempPath(), "tayberrs-reward-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootDir);
        CharStore? store = null, reopened = null;
        try
        {
            var log = new FileLog(rootDir);
            var cfg = AppConfig.Load(rootDir, log);
            store = new CharStore(cfg, log, rootDir);
            var now = new DateTimeOffset(2026, 12, 26, 8, 0, 0, TimeSpan.FromHours(8));
            var seeded = new CharRow(32103, "tayberrs-reward-selftest", 0, "RewardSelfTest", 95, 0,
                "{\"level\":95,\"fatigue\":100,\"fatigue_limit\":156,\"gold\":50000,\"inventory\":[]}");
            lock (store._gate) store._file.Characters.Add(seeded);
            store.SaveFile();
            Check(store.FlushPendingSave(), "seed-flush");
            var r1 = store.FreezeTayberrsReward(seeded, "tayberrs:1", 291100320u, now, _ => 0);
            Check(r1 is { Reward: { PrimaryItem:10305616u, PrimaryCount:36, WishCount:12 }, Existing:false, AlreadyClaimed:false }, "freeze-min");
            var row = r1!.Row;
            Check(row.StateJson.Contains(TayberrsReceipts), "receipt-persisted-in-character-state");
            var replay = store.FreezeTayberrsReward(row, "tayberrs:1", 291100320u, now, _ => 99);
            Check(replay is { Existing:true } && replay.Reward == r1.Reward && replay.Row.StateJson == row.StateJson, "replay-no-redraw-no-new-count");
            var r2 = store.FreezeTayberrsReward(row, "tayberrs:2", 291100322u, now, _ => 0);
            Check(r2 is { Reward:{ PrimaryCount:29, WishCount:8 } }, "second-solo");
            var r3 = store.FreezeTayberrsReward(r2!.Row, "tayberrs:3", 5349u, now, _ => 0);
            Check(r3 is { Reward:{ PrimaryCount:22, WishCount:6 } }, "third-guide");
            var exhausted = store.FreezeTayberrsReward(r3!.Row, "tayberrs:4", 291100320u, now, _ => 0);
            Check(exhausted is { Reward:null, Existing:false } && exhausted.Row.StateJson == r3.Row.StateJson, "daily-exhausted-no-state-change");
            var nextDay = store.FreezeTayberrsReward(r3.Row, "tayberrs:5", 291100320u, now.AddDays(1), _ => 0);
            Check(nextDay?.Reward is not null, "next-day-material-again");
            var row5 = nextDay!.Row;
            for (int i = 6; i <= 7; i++)
            {
                var extra = store.FreezeTayberrsReward(row5, "tayberrs:" + i, 291100320u, now.AddDays(1), _ => 0);
                Check(extra?.Reward is not null, "next-day-more-" + i);
                row5 = extra!.Row;
            }
            var weekExhausted = store.FreezeTayberrsReward(row5, "tayberrs:8", 291100320u, now.AddDays(1), _ => 0);
            Check(weekExhausted is { Reward:null } && weekExhausted.Row.StateJson == row5.StateJson, "weekly-6-blocks-next-daily");
            var nextWeek = store.FreezeTayberrsReward(row5, "tayberrs:9", 291100320u, now.AddDays(5), _ => 0);
            Check(nextWeek?.Reward is not null, "next-thursday-reopens");
            row = nextWeek!.Row;
            var claim = store.ClaimTayberrsReward(row, "tayberrs:1");
            Check(claim is { Duplicate:false } && Held(claim.Row, 10305616u) == 36 && Held(claim.Row, 10305617u) == 12 &&
                  Held(claim.Row, 10305620u) == 0, "claim-grants-two-materials-not-container");
            var duplicate = store.ClaimTayberrsReward(claim!.Row, "tayberrs:1");
            Check(duplicate is { Duplicate:true } && duplicate.Row.StateJson == claim.Row.StateJson &&
                  Held(duplicate.Row, 10305616u) == 36 && Held(duplicate.Row, 10305617u) == 12, "claim-idempotent");
            var rowAfterClaim = duplicate!.Row;
            Check(store.FreezeTayberrsReward(rowAfterClaim, "tayberrs:1", 291100320u, now, _ => 0) is { Existing:true, AlreadyClaimed:true }, "claimed-receipt-remains-counted");
            Check(store.FlushPendingSave(), "persist-flush");
            reopened = new CharStore(cfg, log, rootDir);
            var again = reopened.ClaimTayberrsReward(reopened.ListCharacters("tayberrs-reward-selftest").Single(), "tayberrs:1");
            Check(again is { Duplicate:true } && Held(again.Row, 10305616u) == 36 && Held(again.Row, 10305617u) == 12, "reopen-claim-idempotent");
            var afterReopen = reopened.FreezeTayberrsReward(again!.Row, "tayberrs:10", 291100322u, now, _ => 0);
            Check(afterReopen is { Reward:null }, "reopen-counts-still-full-for-period");
            var forMail = reopened.FreezeTayberrsReward(again.Row, "tayberrs:11", 291100320u, now.AddDays(5), _ => 0);
            Check(forMail?.Reward is not null, "mail-source-frozen");
            var reserved = reopened.ReserveTayberrsRewardMail(forMail!.Row, "tayberrs:11");
            Check(reserved is not null && reserved.StateJson.Contains(TayberrsMailQueue) &&
                  reopened.ClaimTayberrsReward(reserved, "tayberrs:11") is { Duplicate:true }, "mail-reservation-consumes-receipt-once");
            Check(reopened.ReserveTayberrsRewardMail(reserved!, "tayberrs:11") is null, "mail-reservation-not-duplicated");
            var confirmed = reopened.ConfirmTayberrsRewardMail(reserved!, new[] { "tayberrs:11" });
            Check(confirmed is not null && !confirmed.StateJson.Contains(TayberrsMailQueue) &&
                  reopened.ClaimTayberrsReward(confirmed, "tayberrs:11") is { Duplicate:true }, "mail-confirm-removes-queue-keeps-claim");
            var paid = reopened.FreezeTayberrsPaid(confirmed!, "tayberrs-paid:test1", now, _ => 0);
            Check(paid is { Reward:{ Item:10158700u, Count:1 } }, "paid-freeze-low");
            var paidReplay = reopened.FreezeTayberrsPaid(paid!.Row, "tayberrs-paid:test1", now, _ => 9999);
            Check(paidReplay is { Existing:true } && paidReplay.Reward == paid.Reward && paidReplay.Row.StateJson == paid.Row.StateJson, "paid-replay-no-reroll");
            int beforePaidGold = GetGold(paid.Row);
            long beforePaidItem = Held(paid.Row, 10158700u);
            var paidClaim = reopened.ClaimTayberrsPaidReward(paid.Row, "tayberrs-paid:test1", 15580);
            Check(paidClaim is { Duplicate:false, Charged:15580, Item:10158700u, Count:1 } &&
                  GetGold(paidClaim.Row) == beforePaidGold - 15580 && Held(paidClaim.Row, 10158700u) == beforePaidItem + 1, "paid-charge-once-item-count1");
            var paidAgain = reopened.ClaimTayberrsPaidReward(paidClaim!.Row, "tayberrs-paid:test1", 15580);
            Check(paidAgain is { Duplicate:true, Charged:0 } && paidAgain.Row.StateJson == paidClaim.Row.StateJson, "paid-duplicate-no-charge-no-item");
            var paid2 = reopened.FreezeTayberrsPaid(paidClaim.Row, "tayberrs-paid:test2", now, _ => 7000);
            Check(paid2 is { Reward:{ Item:10158700u, Count:2 } }, "paid-freeze-second-row");
            int beforeMailGold = GetGold(paid2!.Row);
            long beforeMailItem = Held(paid2.Row, 10158700u);
            var paidReserve = reopened.ReserveTayberrsPaidMail(paid2.Row, "tayberrs-paid:test2", 15580);
            Check(paidReserve is not null && paidReserve.StateJson.Contains(TayberrsPaidMailQueue) &&
                  GetGold(paidReserve) == beforeMailGold - 15580 && Held(paidReserve, 10158700u) == beforeMailItem, "paid-mail-reserve-deducts-once-no-bag-item");
            var paidReservedReplay = reopened.ClaimTayberrsPaidReward(paidReserve!, "tayberrs-paid:test2", 15580);
            Check(paidReservedReplay is { Duplicate:true, Charged:0 } && paidReservedReplay.Row.StateJson == paidReserve!.StateJson, "paid-mail-reserved-cannot-direct-grant");
            Check(reopened.ReserveTayberrsPaidMail(paidReserve!, "tayberrs-paid:test2", 15580) is null, "paid-mail-not-reserved-twice");
            var paidConfirmed = reopened.ConfirmTayberrsPaidMail(paidReserve!, new[] { "tayberrs-paid:test2" });
            Check(paidConfirmed is not null && !paidConfirmed.StateJson.Contains(TayberrsPaidMailQueue) &&
                  GetGold(paidConfirmed) == beforeMailGold - 15580 && Held(paidConfirmed, 10158700u) == beforeMailItem, "paid-mail-confirm-keeps-charge-and-claim");
            int lordStoneBefore = (int)Held(paidConfirmed!, 10305821u), lordOreBefore = (int)Held(paidConfirmed!, 10305820u);
            var lordBoth = reopened.FreezeTayberrsLord(paidConfirmed!, "tayberrs-lord:test1", now, _ => 99_999);
            Check(lordBoth is { Reward:{ StoneCount:2, OreCount:1 } } && Held(lordBoth.Row, 10305821u) == lordStoneBefore &&
                  Held(lordBoth.Row, 10305820u) == lordOreBefore, "lord71-freeze-no-item-before-claim");
            var lordReplay = reopened.FreezeTayberrsLord(lordBoth!.Row, "tayberrs-lord:test1", now, _ => 500_000);
            Check(lordReplay is { Existing:true, Reward:{ StoneCount:2, OreCount:1 } } && lordReplay.Row.StateJson == lordBoth.Row.StateJson,
                "lord71-replay-no-reroll");
            var lordClaim = reopened.ClaimTayberrsLordReward(lordReplay!.Row, "tayberrs-lord:test1");
            Check(lordClaim is { Duplicate:false, StoneCount:2, OreCount:1 } &&
                  Held(lordClaim.Row, 10305821u) == lordStoneBefore + 2 && Held(lordClaim.Row, 10305820u) == lordOreBefore + 1,
                "lord71-direct-grants-both");
            var lordAgain = reopened.ClaimTayberrsLordReward(lordClaim!.Row, "tayberrs-lord:test1");
            Check(lordAgain is { Duplicate:true } && lordAgain.Row.StateJson == lordClaim.Row.StateJson &&
                  Held(lordAgain.Row, 10305821u) == lordStoneBefore + 2, "lord71-receipt-prevents-duplicate");
            var lordStoneOnly = reopened.FreezeTayberrsLord(lordClaim.Row, "tayberrs-lord:test2", now, _ => 100_000);
            Check(lordStoneOnly is { Reward:{ StoneCount:2, OreCount:0 } }, "lord71-ore-threshold-exclusive");
            long beforeReservedStone = Held(lordStoneOnly!.Row, 10305821u);
            var lordReserve = reopened.ReserveTayberrsLordMail(lordStoneOnly.Row, "tayberrs-lord:test2");
            Check(lordReserve is not null && lordReserve.StateJson.Contains(TayberrsLordMailQueue) &&
                  Held(lordReserve, 10305821u) == beforeReservedStone, "lord71-mail-reserve-consumes-without-bag-item");
            Check(reopened.ClaimTayberrsLordReward(lordReserve!, "tayberrs-lord:test2") is { Duplicate:true } &&
                  reopened.ReserveTayberrsLordMail(lordReserve!, "tayberrs-lord:test2") is null, "lord71-mail-reserved-cannot-grant-twice");
            var lordConfirmed = reopened.ConfirmTayberrsLordMail(lordReserve!, new[] { "tayberrs-lord:test2" });
            Check(lordConfirmed is not null && !lordConfirmed.StateJson.Contains(TayberrsLordMailQueue) &&
                  Held(lordConfirmed, 10305821u) == beforeReservedStone &&
                  reopened.ClaimTayberrsLordReward(lordConfirmed, "tayberrs-lord:test2") is { Duplicate:true }, "lord71-mail-confirm-keeps-receipt");
            Check(reopened.ClaimTayberrsReward(lordConfirmed!, "tayberrs:1") is { Duplicate:true }, "lord71-independent-free-receipt");
            Check(reopened.ClaimTayberrsPaidReward(lordConfirmed!, "tayberrs-paid:test1", 15580) is { Duplicate:true }, "lord71-independent-paid-receipt");
            Check(reopened.FlushPendingSave(), "reopen-flush");
        }
        finally
        {
            if (store is not null) store.FlushPendingSave();
            if (reopened is not null) reopened.FlushPendingSave();
            try { Directory.Delete(rootDir, true); } catch { }
        }
        return "tayberrs-reward-store-selftest PASS freeze-shared3/6 per-character-rollback-safe-exhausted claim-two-items-once reopen-idempotent";
    }
}
