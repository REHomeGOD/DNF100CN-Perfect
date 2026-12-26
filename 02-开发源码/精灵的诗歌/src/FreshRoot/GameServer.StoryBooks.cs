using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // CN100: 53 [story book] volumes, each [stack limit] 1,
    // [usable period] 14. Apply no rule to other quest items.
    internal static bool StoryVolume(long item) => item is
        (>= 10149044 and <= 10149088) or (>= 10160467 and <= 10160469) or
        (>= 10162995 and <= 10162998) or 10317368;

    internal static HashSet<uint> UnlockedStoryBooks(CharRow row)
    {
        var result = new HashSet<uint>();
        if (row == null || !row.StateJson.Contains("\"story_books\"", StringComparison.Ordinal)) return result;
        using var data = JsonDocument.Parse(row.StateJson);
        if (data.RootElement.TryGetProperty("story_books", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var e in list.EnumerateArray())
                if (e.ValueKind == JsonValueKind.Number && e.TryGetUInt32(out uint id) && QuestCatalog.IsStoryQuest(id))
                    result.Add(id);
        return result;
    }

    private static string WithStoryBooks(string state, HashSet<uint> books)
    {
        var root = JsonNode.Parse(state)!.AsObject();
        root["story_books"] = JsonSerializer.SerializeToNode(books.Order().ToArray());
        return root.ToJsonString();
    }

    // 故事簿任務為帳號共用：任一角色已完成/已接取/已解鎖都算已處理，
    // 提示後不消耗。回傳 null 表示可使用。
    internal string StoryBookBlockReason(CharRow expected, uint quest)
    {
        lock (_gate)
        {
            var roster = ListCharacters(expected.AccountId);
            if (roster.Any(c => GetCompletedQuests(c).Contains(quest))) return "completed";
            if (roster.Any(c => GetAcceptedQuests(c).Contains(quest)
                || UnlockedStoryBooks(c).Contains(quest))) return "accepted";
            return null;
        }
    }

    // 故事簿完成狀態為帳號共用（同 StoryBookBlockReason）：任一角色
    // 完成的故事任務，全部角色的故事簿都要顯示已完成。
    internal uint[] AccountCompletedStoryBooks(CharRow row)
    {
        if (row == null) return Array.Empty<uint>();
        lock (_gate)
            return ListCharacters(row.AccountId)
                .SelectMany(GetCompletedQuests)
                .Where(QuestCatalog.IsStoryQuest)
                .Distinct().Order().ToArray();
    }

    // One [story book] item unlocks and accepts just the quest named by
    // its action, consuming one copy in the same commit.
    // Its [sequence] describes the book display, not a grant of every part.
    internal CharRow UnlockStoryBook(CharRow expected, ushort slot, long item)
    {
        uint id = QuestCatalog.StoryQuest(item, expected.Level);
        if (id == 0 || !QuestCatalog.CharacterEligible(expected, id)
            || !BladeSongRestrictions.CanAcceptQuest(expected, id)) return null;
        lock (_gate)
        {
            var roster = ListCharacters(expected.AccountId);
            var owner = roster.FirstOrDefault(c => c.Id == expected.Id);
            if (owner == null || owner.StateJson != expected.StateJson || roster.Any(c =>
                GetCompletedQuests(c).Contains(id) || GetAcceptedQuests(c).Contains(id) ||
                UnlockedStoryBooks(c).Contains(id))) return null;
            var inventory = GetInventory(expected);
            if (inventory.Count(i => i.Slot == slot) != 1) return null;
            int index = inventory.FindIndex(i => i.Slot == slot && i.ItemId == item && i.Count > 0);
            var root = JsonNode.Parse(expected.StateJson)!.AsObject();
            if (index < 0 || LockedForCraft(root,slot)) return null;
            // Legacy copies may already occupy one stack. Never drop the rest.
            long left = inventory[index].Count - 1;
            if (left == 0)
            {
                inventory.RemoveAt(index);
                if (!ClearBagPosition(root,expected,slot,false)) return null;
            }
            else inventory[index] = (slot,item,left);
            var state = WithInventory(root.ToJsonString(),inventory);
            var remaining = GetInventory(expected with { StateJson = state }).Where(i=>i.Slot==slot).ToArray();
            if (left == 0 ? remaining.Length != 0 :
                remaining.Length != 1 || remaining[0].ItemId != item || remaining[0].Count != left) return null;
            var books = UnlockedStoryBooks(expected);
            books.Add(id);
            var accepted = GetAcceptedQuests(expected);
            if (!accepted.Contains(id)) accepted.Add(id);
            return CommitCharacterState(expected,
                WithAcceptedQuests(WithStoryBooks(state, books), accepted));
        }
    }
}

public sealed partial class GameServer
{
    // N703 STORY_BOOK_INFO：故事簿 UI 的完成章節只認這包，不讀
    // N342 完成位圖。此前從未下發，用書接任務、甚至任務已完成，
    // 簿內永遠顯示「沒有進行中或者完成的故事簿」。
    // 格式（95JP 同協議實證）：U32 數量 + 每筆 48B 記錄，
    // 記錄首字節=完成態 1，+4 處 U32 任務號，其餘保留 0。
    // 進行中章節由客戶端依 N561 已接任務自行呈現。
    internal static byte[] StoryBookInfo703(IReadOnlyList<uint> completed)
    {
        var ids = completed.Where(id => id is > 0 and < 30000)
            .Distinct().Order().ToArray();
        var body = new byte[4 + ids.Length * 48];
        BitConverter.GetBytes((uint)ids.Length).CopyTo(body, 0);
        for (int i = 0; i < ids.Length; i++)
        {
            int at = 4 + i * 48;
            body[at] = 1;
            BitConverter.GetBytes(ids[i]).CopyTo(body, at + 4);
        }
        return body;
    }

    internal Task SendStoryBookInfoAsync(Stream stream, GameSession s, CharRow row) =>
        SendAsync(stream, s, 0, 703,
            StoryBookInfo703(_store.AccountCompletedStoryBooks(row)),
            "story-book-info703");

    // 故事簿右鍵走 C507 USE_STACKABLE_ACTION action=139，body 19B：
    // [U16 slot][U8 0][U32 0][U32 139][U32 quest][U32 0]（2026-12-25
    // 實測 slot=65 quest=2905）。此前 507 只認完成券/成長券 action，
    // 139 落入 badbody 無回覆，53 本故事簿全部無法使用；C44 入口保留。
    internal static bool TryParseStoryBookAction(byte[] body, out ushort slot, out uint quest)
    {
        slot = 0; quest = 0;
        if (body == null || body.Length != 19 || body[2] != 0
            || BitConverter.ToUInt32(body, 3) != 0
            || BitConverter.ToUInt32(body, 7) != 139
            || BitConverter.ToUInt32(body, 15) != 0) return false;
        slot = BitConverter.ToUInt16(body, 0);
        quest = BitConverter.ToUInt32(body, 11);
        return true;
    }

    private async Task<bool> HandleStoryBookActionAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!TryParseStoryBookAction(body, out ushort slot, out uint questField)) return false;
        var item = CurrentPlayer(s)
            ? CharStore.GetInventory(s.Selected).FirstOrDefault(i => i.Slot == slot)
            : default;
        var (quest, minLevel) = QuestCatalog.StoryBookQuest(item.ItemId);
        string reason = null;
        CharRow row = null;
        if (item.ItemId == 0 || quest == 0)
            reason = "not-story-book";
        else if (questField != 0 && questField != quest)
            reason = "quest-mismatch";
        else if (s.Phase != "Town")
            reason = "not-town";
        else if (s.Selected.Level < minLevel)
            reason = "level";
        else if (_store.StoryBookBlockReason(s.Selected, quest) is { } blocked)
            reason = blocked;
        else
            row = _store.UnlockStoryBook(s.Selected, slot, item.ItemId);
        if (row == null)
        {
            reason ??= "rejected";
            _log.Write($"DIAG story-book507-rejected char={s.Selected?.Id} slot={slot} item={item.ItemId} quest={quest} field={questField} reason={reason}");
            await SendTicket507FailAsync(stream, s, slot, 139);
            await ActivityFeedbackAsync(stream, s, reason switch
            {
                "completed" => "故事簿 · 该任务已完成，故事簿已保留。",
                "accepted" => "故事簿 · 该任务已接取，故事簿已保留。",
                "level" => $"故事簿 · 需要 {minLevel} 级才能接取该任务，故事簿已保留。",
                "not-town" => "故事簿 · 请回到城镇后使用，故事簿已保留。",
                _ => "故事簿 · 暂时无法使用，故事簿已保留。"
            });
            return true;
        }
        ApplyTicketRow(s, row);
        s.AcceptedQuests = CharStore.GetAcceptedQuests(row);
        _log.Write($"DIAG story-book507-ok char={row.Id} slot={slot} item={item.ItemId} quest={quest}");
        var ack = new byte[8];
        ack[0] = 1;
        BitConverter.GetBytes(slot).CopyTo(ack, 1);
        BitConverter.GetBytes(139u).CopyTo(ack, 4);
        await SendAsync(stream, s, 1, 507, ack, "story-book507");
        long left = CharStore.GetInventory(row).FirstOrDefault(i => i.Slot == slot && i.ItemId == item.ItemId).Count;
        await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, left > 0 ? item.ItemId : uint.MaxValue, left), "story-book507-item14");
        await SendAsync(stream, s, 0, 345, new byte[20], "story-book507-zero345");
        await SendQuestSnapshotAsync(stream, s, row,
            Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(row, s.AcceptedQuests), row),
            "story-book507-active561", "story-book507-snapshot342");
        await SendAsync(stream, s, 0, 21, Packets.QuestList(row.Level, QuestCatalog.Available(row, Activities)), "story-book507-list21");
        await ActivityFeedbackAsync(stream, s, "故事簿 · 已接取对应任务，可在任务手册查看。");
        return true;
    }

    private async Task UseStoryBookAsync(Stream stream, GameSession s, ushort slot,
        uint instance, uint code, long item)
    {
        var (quest, minLevel) = QuestCatalog.StoryBookQuest(item);
        string reason = null;
        CharRow row = null;
        if (!CurrentPlayer(s) || code != 0 && code != item)
            reason = "rejected";
        else if (s.Phase != "Town")
            reason = "not-town";
        else if (quest != 0 && s.Selected.Level < minLevel)
            reason = "level";
        else if (quest != 0 && _store.StoryBookBlockReason(s.Selected, quest) is { } blocked)
            reason = blocked;
        else
            row = _store.UnlockStoryBook(s.Selected, slot, item);
        if (row == null)
        {
            reason ??= "rejected";
            _log.Write($"DIAG story-book44-rejected char={s.Selected?.Id} slot={slot} item={item} quest={quest} reason={reason}");
            await SendAsync(stream, s, 1, 44, Packets.Fail(20), "story-book-rejected44");
            await ActivityFeedbackAsync(stream, s, reason switch
            {
                "completed" => "故事簿 · 该任务已完成，故事簿已保留。",
                "accepted" => "故事簿 · 该任务已接取，故事簿已保留。",
                "level" => $"故事簿 · 需要 {minLevel} 级才能接取该任务，故事簿已保留。",
                "not-town" => "故事簿 · 请回到城镇后使用，故事簿已保留。",
                _ => "故事簿 · 暂时无法使用，故事簿已保留。"
            });
            return;
        }
        ApplyTicketRow(s, row);
        s.AcceptedQuests = CharStore.GetAcceptedQuests(row);
        _log.Write($"DIAG story-book44-ok char={row.Id} slot={slot} item={item} quest={quest}");
        var ack = new List<byte> { 1 };
        Wire.PutU16(ack, slot);
        ack.Add(0);
        Wire.PutU32(ack, instance);
        Wire.PutU32(ack, (uint)item);
        await SendAsync(stream, s, 1, 44, ack.ToArray(), "story-book44");
        long left = CharStore.GetInventory(row).FirstOrDefault(i=>i.Slot==slot && i.ItemId==item).Count;
        await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, left>0 ? item : uint.MaxValue, left), "story-book14");
        await SendAsync(stream, s, 0, 345, new byte[20], "story-book-zero345");
        await SendQuestSnapshotAsync(stream, s, row,
            Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(row, s.AcceptedQuests), row),
            "story-book-active561", "story-book-snapshot342");
        await SendAsync(stream, s, 0, 21, Packets.QuestList(row.Level, QuestCatalog.Available(row, Activities)), "story-book21");
        await ActivityFeedbackAsync(stream, s, "故事簿 · 已接取对应任务，可在任务手册查看。");
    }
}
