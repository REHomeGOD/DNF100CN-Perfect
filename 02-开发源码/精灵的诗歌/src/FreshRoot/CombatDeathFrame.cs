using System;
using System.Collections.Generic;

namespace FreshRoot;

// C39. Both long writers put n records (u16, u16, u64, u16) after byte 30.
// 03768FE5 writes an object report without the loop. Keep its flag at 37.
// Only move the tail for the same complete frames accepted by the trial.
internal static class CombatDeathFrame
{
    private static int DetailBytes(byte[] body) =>
        AwakeningTrial.DeathFrame(body) ? 14 * body[30] : 0;

    // 041: the 47/48/69/74 normalized-length layout was not proven from
    // the client writer, so flag/reason keep the main offsets (37/68,
    // moved only by the trial detail records main already handled).
    internal static bool ActorFlag(byte[] body) =>
        body.Length > 37 + DetailBytes(body) && body[37 + DetailBytes(body)] == 0;

    // 實測有怪物的旗標位為 1（擊殺方式不同），只擋明確的物件或殘缺回報。
    internal static bool LivingActor(byte[] body) =>
        body.Length >= 38 && (ActorFlag(body) || body[37] is 0 or 1);

    internal static bool UnownedExit(byte[] body) =>
        body.Length > 68 + DetailBytes(body) && body[68 + DetailBytes(body)] == 7 &&
        BitConverter.ToUInt16(body,4) == ushort.MaxValue;

    internal static bool IsSceneExit(byte[] body) =>
        body.Length > 68 + DetailBytes(body) && body[68 + DetailBytes(body)] == 7;

    internal static bool TryActorReason(byte[] body, out byte reason)
    {
        reason = 0;
        int at = 68 + DetailBytes(body);
        if (body.Length <= at || !ActorFlag(body) ||
            QuestObjects.IsObjectReport(body)) return false;
        reason = body[at];
        return true;
}

    // An unowned exit must not impersonate a real boss kill; whether a
    // scene/controller exit is allowed is the caller decision.
    internal static bool ActorReport(byte[] body, out bool exit)
    {
        bool complete = TryActorReason(body, out byte reason);
        exit = complete && reason == 7 && BitConverter.ToUInt16(body,4) == ushort.MaxValue;
        return complete;
    }

    internal static bool DefeatReport(byte[] body) => ActorReport(body, out bool exit) && !exit;
}

// Confirmed C39 kills on this connection. The same packet replayed in
// another room/run must not kill a second actor; a same-room retry is
// left to each handler dedup. Sequence wraps every 65536 frames,
// so receipts older than one wrap are dropped (1.5 #87).
internal sealed class DeathReplayGuard
{
    private readonly Dictionary<ushort,(long Frame,(int Character,uint Dungeon,long Entry) Run,
        uint Map,int Room,byte[] Packet)> accepted = new();
    private readonly Queue<(long Frame,ushort Sequence)> order = new();
    private void Expire(GameSession s)
    {
        while (order.TryPeek(out var first) && s.GoodsFrame-first.Frame>ushort.MaxValue)
        {
            order.Dequeue();
            if (accepted.TryGetValue(first.Sequence,out var expired) && expired.Frame==first.Frame)
                accepted.Remove(first.Sequence);
        }
    }
    internal bool IsReplay(GameSession s,byte[] packet)
    {
        if (s.GoodsSequence is not {} sequence || s.Selected==null ||
            !CombatDeathFrame.ActorReport(packet,out bool exit) || exit) return false;
        Expire(s);
        var run=(s.Selected.Id,s.DungeonId,s.DungeonEnteredAt.UtcTicks);
        return accepted.TryGetValue(sequence,out var old) && old.Run.Character==run.Item1 &&
            (old.Run!=run || old.Map!=s.MapId || old.Room!=s.Room) &&
            packet.AsSpan().SequenceEqual(old.Packet);
    }
    internal void Confirm(GameSession s,byte[] packet)
    {
        if (s.GoodsSequence is not {} sequence || s.Selected==null) return;
        Expire(s);
        var run=(s.Selected.Id,s.DungeonId,s.DungeonEnteredAt.UtcTicks);
        accepted[sequence]=(s.GoodsFrame,run,s.MapId,s.Room,(byte[])packet.Clone());
        order.Enqueue((s.GoodsFrame,sequence));
    }
}
