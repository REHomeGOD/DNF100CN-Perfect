using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    private static void MarkGuideReward(JsonObject state, uint quest)
    {
        if (quest != 6404) return;
        var receipts = state["quest_reward_receipts"] as JsonObject ?? new JsonObject();
        receipts["6404"] = true;
        state["quest_reward_receipts"] = receipts;
    }

    // 旧版 NPC 交付可能只记了任务完成。两盒都能放入可用格时，才随背包一起写领取记录。
    // 正常交付在 CharStore.QuestCompletion 已发奖并 MarkGuideReward，这里只补
    // 「已完成但没有领取记录」的角色，不会重复领；记录损坏时宁可不发也不抛错。
    public CharRow RepairMissingGuideReward(CharRow expected)
    {
        if (expected == null || !GetCompletedQuests(expected).Contains(6404u)) return expected;
        var receipts = JsonNode.Parse(expected.StateJson)?["quest_reward_receipts"];
        if (receipts != null && (receipts is not JsonObject flags ||
            flags["6404"] is {} flag && (flag is not JsonValue value ||
                !value.TryGetValue<bool>(out var taken) || taken))) return expected;

        var inventory = GetInventory(expected);
        if (!PlaceInBag(expected, inventory, 490014161, 2, out _, quickFirst:true) ||
            WriteReceivedItems(expected, expected.StateJson, inventory, newGrant:true) is not {} received)
        {
            _log.Write($"DIAG guide-reward-repair-pending char={expected.Id} quest=6404 full");
            return expected;
        }
        var state = JsonNode.Parse(received)!.AsObject();
        MarkGuideReward(state, 6404);
        var saved = CommitCharacterState(expected, state.ToJsonString());
        if (saved != null)
            _log.Write($"DIAG guide-reward-repaired char={expected.Id} quest=6404 item=490014161 count=2");
        return saved ?? expected;
    }

    // 043-8：補發一次、不重複領、損壞記錄不發不拋錯、未完成不發。
    internal static string GuideQuestSelfTest()
    {
        var failed = new List<string>();
        void Check(bool ok, string name) { if (!ok) failed.Add(name); }
        string dir = Path.Combine(Path.GetTempPath(), "guide-6404-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new CharStore(new AppConfig(), new FileLog(dir), dir);
            store.CreateAccount("guide", "p");
            long Boxes(CharRow row) => GetInventory(row)
                .Where(i => i.ItemId == 490014161).Sum(i => i.Count);
            bool Receipt(CharRow row) =>
                JsonNode.Parse(row.StateJson)?["quest_reward_receipts"]?["6404"]?.GetValue<bool>() == true;

            var a = store.CreateCharacter("guide", "ga", 0, 0)!;
            long before = Boxes(a);
            a = store.SetCompletedQuests("guide", a.Id, [6404u])!;
            a = store.RepairMissingGuideReward(a);
            Check(Boxes(a) == before + 2 && Receipt(a), "repair-grants-two-and-marks");
            a = store.RepairMissingGuideReward(a);
            Check(Boxes(a) == before + 2, "repair-no-duplicate");

            var b = store.CreateCharacter("guide", "gb", 0, 1)!;
            long bBefore = Boxes(b);
            b = store.SetCompletedQuests("guide", b.Id, [6404u])!;
            b = store.MutateState("guide", b.Id, st =>
            {
                var root = JsonNode.Parse(st)!.AsObject();
                root["quest_reward_receipts"] = new JsonObject { ["6404"] = "yes" };
                return root.ToJsonString();
            })!;
            b = store.RepairMissingGuideReward(b);
            Check(Boxes(b) == bBefore, "malformed-receipt-no-grant");

            var c = store.CreateCharacter("guide", "gc", 0, 2)!;
            long cBefore = Boxes(c);
            c = store.RepairMissingGuideReward(c);
            Check(Boxes(c) == cBefore && !Receipt(c), "not-completed-no-grant");
            c = store.SetCompletedQuests("guide", c.Id, [6404u])!;
            c = store.MutateState("guide", c.Id, st =>
            {
                var root = JsonNode.Parse(st)!.AsObject();
                root["quest_reward_receipts"] = new JsonObject { ["6404"] = false };
                return root.ToJsonString();
            })!;
            c = store.RepairMissingGuideReward(c);
            Check(Boxes(c) == cBefore + 2 && Receipt(c), "false-receipt-grants");
            store.FlushPendingSave();
        }
        finally { Directory.Delete(dir, true); }
        return failed.Count == 0
            ? "guide-6404-selftest PASS repair/no-duplicate/malformed/not-completed"
            : "guide-6404-selftest FAIL " + string.Join(",", failed);
    }
}
