using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // [custom multi condition] 的前三个 int 是各项数量，第四个 int 是模式。
    // 021871E0 确认模式。0523A8C0、05242740 每 9 位读取一项剩余量。
    internal static int DuelTrainingTargets(uint id) => id switch
    {
        2672 or 2674 or 2676 or 2678=>7,
        2673 or 2677 or 2679=>1,
        _=>0
    };

    internal static uint DuelTrainingRemaining(CharRow row,uint id)
    {
        if (DrillWon(row,id)) return 0; // 已提交过实战结果的角色保留原有交付资格
        if (DuelTrainingTargets(id)==1) return 1;
        bool allocated=JsonNode.Parse(row.StateJson)?["dojo_allocated"]?[id.ToString()]?.GetValue<bool>()==true;
        return (allocated ? 0u : 1u) | (1u<<9) | (1u<<18);
    }


    private static bool DojoManualClaimed(CharRow row) =>
        JsonNode.Parse(row.StateJson)?["quest_reward_receipts"]?["2674"]?.GetValue<bool>()==true;

}
