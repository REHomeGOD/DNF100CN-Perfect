#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

// 晶之契约（type 97）：可选 6 种小晶块，选择保存在角色 state_json.crystal_selection（0..5，255=未选）。
// 110 LocalCrystalContractRules.Crystals = [3033,3034,3035,3036,3037,3262]（AF044 premium97 选择表顺序）。
public static class CrystalContract
{
    public const byte None = 255;
    public const int IntervalSeconds = 30;
    public static readonly long[] Crystals = { 3033, 3034, 3035, 3036, 3037, 3262 };
    public static bool ValidSelection(byte selection) => selection <= 5 || selection == None;
}

public sealed partial class CharStore
{
    public static byte GetCrystalSelection(CharRow row)
    {
        try
        {
            using var doc = JsonDocument.Parse(row.StateJson);
            if (doc.RootElement.TryGetProperty("crystal_selection", out var v) && v.ValueKind == JsonValueKind.Number
                && v.TryGetInt32(out int n) && n >= 0 && n <= 255)
                return (byte)n;
        }
        catch { }
        return CrystalContract.None;
    }

    public static string WithCrystalSelection(string stateJson, byte selection)
    {
        var root = JsonNode.Parse(stateJson)?.AsObject() ?? new JsonObject();
        root["crystal_selection"] = (int)selection;
        return root.ToJsonString();
    }

    public CharRow? SetCrystalSelection(CharRow expected, byte selection)
        => CommitCharacterState(expected, WithCrystalSelection(expected.StateJson, selection));

    public static bool HasCrystal(CharRow? row, byte selection)
    {
        if (row == null || selection >= CrystalContract.Crystals.Length) return false;
        long item = CrystalContract.Crystals[selection];
        return GetInventory(row).Any(i => i.ItemId == item && i.Count > 0);
    }

    public CharRow? ConsumeCrystal(CharRow expected, long itemId)
    {
        var inv = GetInventory(expected);
        int idx = inv.FindIndex(i => i.ItemId == itemId && i.Count > 0);
        if (idx < 0) return null;
        var it = inv[idx];
        if (it.Count <= 1) inv.RemoveAt(idx);
        else inv[idx] = (it.Slot, it.ItemId, it.Count - 1);
        return CommitCharacterState(expected, WithInventory(expected.StateJson, inv));
    }
}
