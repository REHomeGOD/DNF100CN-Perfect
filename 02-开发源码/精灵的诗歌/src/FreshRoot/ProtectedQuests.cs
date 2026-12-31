#nullable enable
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// 只标记完成而不给效果，会让玩家再也开不了栏位、学不了副职业或觉醒。
// 工作台的手动完成与任务完成券一律跳过这些任务，须走任务本身或专用功能。
internal static class ProtectedQuests
{
    private static readonly HashSet<uint> Slots=[649,650,674,675,676,677,2635,2636,2711];
    private static readonly System.Lazy<HashSet<uint>> Awakening=new(()=>
        Enumerable.Range(0,16).SelectMany(job=>Enumerable.Range(0,6).SelectMany(branch=>Enumerable.Range(1,3)
            .SelectMany(stage=>AwakeningProfiles.Get(job,branch,stage)?.Quests ?? []))).Select(q=>(uint)q).ToHashSet());

    internal static string? Reason(uint id) =>
        Slots.Contains(id) ? "辅助装备、魔法石、耳环栏任务" :
        ExpertJobs.Route(id)!=null || ExpertJobs.IsStart(id) ? "副职业任务" :
        Awakening.Value.Contains(id) ? "觉醒任务" : null;
}
