#nullable enable
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // FIX-0020. CN100 etc/emotionexpressiondata.etc and guide_text_71.
    // 0 clears the effect. Only 1..9 are unconditional. Neither title,
    // event nor spouse rewards may be granted by a selection request.
    internal static bool IsBasicMood(ushort id) => id <= 9;

    internal static bool CanSelectMood(CharRow row, ushort id)
    {
        if (IsBasicMood(id)) return true;
        var page=TitleBook.MoodPage(id);
        if (page.Length==0) return false;
        var completed=GetCompletedQuests(row).ToHashSet();
        return page.All(completed.Contains);
    }

    internal static ushort BasicMood(CharRow? row)
    {
        if (row == null) return 0;
        var json=ReadState(row.StateJson);
        return json.RootElement.ValueKind==System.Text.Json.JsonValueKind.Object &&
               json.RootElement.TryGetProperty("mood_id",out var value) &&
               value.ValueKind==System.Text.Json.JsonValueKind.Number &&
               value.TryGetUInt16(out var id) && CanSelectMood(row,id) ? id : (ushort)0;
    }

    internal CharRow? SaveBasicMood(CharRow expected, ushort id)
    {
        if (!CanSelectMood(expected,id) || JsonNode.Parse(expected.StateJson) is not JsonObject state)
            return null;
        if (state["mood_id"] is { } previous)
        {
            if (previous is not JsonValue value || !value.TryGetValue<int>(out int saved)
                || saved is < 0 or > ushort.MaxValue) return null;
            if (saved == id) return expected;
        }

        state["mood_id"] = (int)id;
        return CommitCharacterState(expected, state.ToJsonString());
    }
}
