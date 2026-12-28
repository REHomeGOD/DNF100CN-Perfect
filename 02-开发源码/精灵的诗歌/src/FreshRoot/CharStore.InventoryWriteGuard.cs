#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // These plans rewrite the whole inventory in its existing slots. A retained
    // voucher must not turn into a fresh copy when it expires during that write.
    private static bool CrossedBagExpiry(CharRow original, DateTimeOffset started,
        List<(int Slot,long ItemId,long Count)> bag)
    {
        var ended = DateTimeOffset.UtcNow;
        long first = started.ToUnixTimeSeconds(), last = ended.ToUnixTimeSeconds();
        // Both the 06:00 reset and voucher deadlines lie on whole seconds.
        if (first == last) return false;
        if (CrossedInventoryReset(started, ended, bag)) return true;
        // 原来的限时装备恰在提交时过期，不能被当作新领的一件再起算。
        if (first<last && original.StateJson.Contains("\"GrowthUntil\"",StringComparison.Ordinal))
        {
            var marks=GetCraftState(original);
            foreach (var (slot,item,_) in bag)
                if (marks.TryGetValue(slot,out var mark) && mark.Item==item &&
                    mark.GrowthUntil>first && mark.GrowthUntil<=last) return true;
        }
        if (first > last || !original.StateJson.Contains(AdventureExpiry, StringComparison.Ordinal))
            return false;

        var root = ReadState(original.StateJson).RootElement;
        foreach (var (slot, item, _) in bag)
        {
            if (!SharedStone(item) && VoucherDays(item) <= 0) continue;
            // A stamp already expired before reading does not prevent a legitimate
            // purchase in the same free slot, even for the very same template.
            if (VoucherExpired(root, slot, item, last) && !VoucherExpired(root, slot, item, first))
                return true;
        }
        return false;
    }

    // PrepareBagRemoval changes the list separately from the staged JSON.
    // WithInventory returns its input on failure, possibly with a staged effect
    // but still with the old inventory. Never commit just that half of a debit.
    private static string? WriteDebitedInventory(CharRow original, JsonObject staged,
        List<(int Slot,long ItemId,long Count)> bag, DateTimeOffset started)
    {
        string input = staged.ToJsonString();
        string written = WithInventory(input, bag);
        return ReferenceEquals(input, written) || CrossedBagExpiry(original, started, bag) ? null : written;
    }
}
