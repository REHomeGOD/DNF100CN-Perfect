using System;
using System.Buffers.Binary;
namespace FreshRoot;
public sealed partial class GameServer
{
    // C1302 is conditional. This is a client report, not a source of character stats or damage.
    // 03323F65..03324231 sends four 16-bit fields, two 32-bit results and four 16-bit fields.
    // Preserve wire order, including the last four selectors (0,1,3,2). Do not log a raw payload.
    private void ObserveAttackReport(GameSession session, byte[] body)
    {
        if (body.Length != 24 || !session.Authed || session.Selected is not { } row ||
            session.Account != row.AccountId) return;
        ushort Raw16(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(offset,2));
        int Raw32(int offset) => BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(offset,4));
        // Cap disk samples only. A long session can still change gear or enter a different map.
        session.InteractionTraceCounts.TryGetValue(1302, out int seen);
        if (seen >= 16) return;
        session.InteractionTraceCounts[1302] = seen + 1;
        _log.Write($"DIAG client-attack-report1302 id={row.Id} job={row.Job} level={row.Level} map={session.DungeonId} " +
            $"stats={Raw16(0)},{Raw16(2)},{Raw16(4)},{Raw16(6)} attack0={Raw32(8)} attack1={Raw32(12)} " +
            $"tail0132={Raw16(16)},{Raw16(18)},{Raw16(20)},{Raw16(22)}");
    }

    // Never trace authentication or chat bodies.
    private void TracePlayerInteraction(GameSession session, ushort opcode, byte[] body)
    {
        if (opcode == 1302) { ObserveAttackReport(session, body); return; }
        if (session.Selected == null || opcode is not (2 or 10 or 11 or 12 or 13 or 14 or 15 or 16 or 113 or 116 or 1422 or 80 or 204 or 205 or 208)) return;
        session.InteractionTraceCounts.TryGetValue(opcode, out int count);
        if (count >= 16) return;
        session.InteractionTraceCounts[opcode] = count + 1;
        string payload = body.Length <= 64 ? Convert.ToHexString(body) : "oversize-omitted";
        _log.Write($"DIAG player-interaction op={opcode} char={session.Selected.Id} port={session.GamePort} phase={session.Phase} town={session.Town}/{session.Area} xy={session.X},{session.Y} length={body.Length} payload={payload}");
    }
}
