#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO.Compression;
using System.Text.Json;

namespace FreshRoot;

// P5 兼容：A 的公会模块只需 professions 表的堆叠上限与可交易集合，
// 完整专业制作体系仍由 B 现有 ExpertJobs 承担。
public static class Professions
{
    public record Rules(Dictionary<int, int> Stacks, HashSet<int> Trade);
    public static readonly Lazy<Rules> Catalog = new(() =>
    {
        using var data = PvfAssetCache.Open("FreshRoot.professions.json.gz");
        using var gzip = new GZipStream(data, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Rules>(gzip)!;
    });
}

public sealed partial class CharStore
{
    private static bool PayMaterials(List<(int Slot, long ItemId, long Count)> inv, int[] costs, int quantity = 1)
    {
        if (costs.Length % 2 != 0) return false;
        for (int i = 0; i < costs.Length; i += 2)
        {
            long left = (long)costs[i + 1] * quantity;
            if (left <= 0 || costs[i] <= 0) return false;
            foreach (var src in inv.Where(x => x.ItemId == costs[i] && x.Count > 0).ToArray())
            {
                long take = Math.Min(left, src.Count);
                inv.Remove(src);
                if (src.Count > take) inv.Add((src.Slot, src.ItemId, src.Count - take));
                left -= take;
                if (left == 0) break;
            }
            if (left != 0) return false;
        }
        return true;
    }

    private static bool ReceiveProduct(CharRow row, List<(int Slot, long ItemId, long Count)> inv, int output, int count)
    {
        if (output <= 0 || count <= 0) return false;
        var range = CategoryRange(output);
        if (range.Start == 9) return false;
        int limit = output is >= 3033 and <= 3037 ? int.MaxValue : Professions.Catalog.Value.Stacks.GetValueOrDefault(output, 999);
        if (limit < 1) return false;
        foreach (var old in inv.Where(x => x.ItemId == output && x.Count < limit).ToArray())
        {
            int add = (int)Math.Min(limit - old.Count, count);
            inv.Remove(old); inv.Add((old.Slot, output, old.Count + add));
            count -= add; if (count == 0) return true;
        }
        int end = Math.Min(range.End, range.Start + 23 + GetExpansionExtraSlots(row));
        var used = inv.Select(x => x.Slot).ToHashSet();
        while (count > 0)
        {
            int slot = FirstFreeSlot(used, range.Start, end);
            if (slot < 0 || !used.Add(slot)) return false;
            int take = Math.Min(limit, count); inv.Add((slot, output, take)); count -= take;
        }
        return true;
    }
}
