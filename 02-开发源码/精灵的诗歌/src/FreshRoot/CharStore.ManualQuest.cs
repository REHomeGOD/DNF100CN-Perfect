using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 预览仅生成当天视图。真正修改时随任务表一次提交，首次手工完成日常也写入所属日期。
    internal static CharRow ManualQuestView(CharRow row, string day) =>
        PrepareDailyQuestHandIn(row, day) ?? throw new InvalidDataException("任务日期晚于当前日期，请核对系统时间。");

    private static string RequireManualBase(string state, CharRow before, CharRow view) =>
        state == before.StateJson ? view.StateJson : throw new InvalidDataException("角色任务已经变化，请刷新后重试。");

    private static bool IsManualTask(string label) => label is "手动完成任务" or "取消完成任务";

    // 只对确实增删过日常任务的历史施加换日限制，保留普通任务原有的撤销条件。
    private static bool ManualDailyChanged(IEnumerable<Change> changes)
    {
        static IEnumerable<uint> DailyIds(JsonNode? node)
        {
            if (node is not JsonArray ids) yield break;
            foreach (var item in ids)
                if (item is JsonValue v && v.TryGetValue<uint>(out uint id) && EpicQuests.IsDaily(id))
                    yield return id;
        }
        return changes.Any(change => change.Key is "completed_quests" or "accepted_quests" &&
            !DailyIds(change.Before).ToHashSet().SetEquals(DailyIds(change.After)));
    }
}
