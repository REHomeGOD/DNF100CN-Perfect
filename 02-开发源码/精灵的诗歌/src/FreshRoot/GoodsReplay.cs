#nullable enable
using System;
using System.Linq;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Anti-replay helper for item/currency mutation frames (ported from 1.2 without replacing cross-account mail).
    private static bool GoodsReplay(GameSession s, int owner, ushort op, byte[] body, bool commit = false)
    {
        if (s.GoodsSequence is not {} sequence) return false;
        var receipts = s.GoodsReceipts;
        while (receipts.TryPeek(out var first) && s.GoodsFrame - first.Frame > ushort.MaxValue)
            receipts.Dequeue();
        if (commit)
        {
            receipts.Enqueue((owner, op, sequence, s.GoodsFrame, body.ToArray()));
            return false;
        }
        return receipts.Any(r => r.Owner == owner && r.Op == op && r.Seq == sequence && body.AsSpan().SequenceEqual(r.Data));
    }
}
