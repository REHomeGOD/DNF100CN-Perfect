using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

// 決鬥練習房 (C50 kind1 / C52 退出), 合同對照 110cn LocalArcadePackets:
// ACK50 [1] -> N41 單房 (43B, map50036, mode6, 自己座位狀態1+角色ID, 其餘 FF/FFFF)。
// 本版 C50 包體 22 字節 (110cn 134), 只記錄診斷不解析房名; 決鬥頻道大廳內建房。
// 不寫存檔、無獎勵。AI 決鬥 kind3 同走練習房, 完整 PVP 匹配不在範圍。
public sealed partial class GameServer
{
    private const ushort DuelPracticeMap = 50036;
    private const byte DuelPracticeMode = 6;

    private static byte[] DuelPracticeRoomPacket(ushort roomId, ushort characterId)
    {
        var w = new List<byte>();
        Wire.PutU16(w, 1); Wire.PutU16(w, roomId); w.Add(0); Wire.PutU32(w, 0);
        w.Add(1); w.Add(0); Wire.PutU16(w, DuelPracticeMap); w.Add(DuelPracticeMode);
        w.Add(1); Wire.PutU16(w, characterId);
        for (int seat = 1; seat < 8; seat++) { w.Add(255); Wire.PutU16(w, ushort.MaxValue); }
        w.Add(0); Wire.PutU32(w, 0);
        return w.ToArray();
    }

    private async Task HandleDuelPracticeCreateAsync(Stream stream, GameSession s, byte[] body)
    {
        bool ok = DuelChannel(s) && s.Selected != null && s.Account == s.Selected.AccountId
            && s.Phase == "Town" && s.Town == 10 && s.Selected.Level >= 50;
        _log.Write($"DIAG duel-practice-create char={s.Selected?.Id} port={s.GamePort} body={Convert.ToHexString(body)} ok={ok}");
        if (!ok)
        {
            await SendAsync(stream, s, 1, 50, new byte[] { 0, 0, 0 }, "duel-practice-reject50");
            return;
        }
        await SendAsync(stream, s, 1, 50, new byte[] { 1 }, "duel-practice-ack50");
        if (s.DuelPracticeRoom == 0)
        {
            s.DuelPracticeRoom = 1;
            await SendAsync(stream, s, 0, 41,
                DuelPracticeRoomPacket(s.DuelPracticeRoom, (ushort)s.Selected.Id), "duel-practice-room41");
        }
    }

    private async Task HandleDuelPracticeLeaveAsync(Stream stream, GameSession s, byte[] body)
    {
        _log.Write($"DIAG duel-practice-leave char={s.Selected?.Id} body={Convert.ToHexString(body)} room={s.DuelPracticeRoom}");
        if (s.DuelPracticeRoom == 0 || s.Selected == null) return;
        ushort room = s.DuelPracticeRoom;
        s.DuelPracticeRoom = 0;
        // 110cn 退出序: N42 state1 -> N43 清座位 -> N42 state0 -> N23 -> N24
        var wait = new List<byte>();
        Wire.PutU16(wait, room); wait.Add(1); wait.Add(0);
        Wire.PutU16(wait, DuelPracticeMap); wait.Add(DuelPracticeMode); Wire.PutU32(wait, 0);
        await SendAsync(stream, s, 0, 42, wait.ToArray(), "duel-practice-wait42");
        var leave = new List<byte>();
        Wire.PutU16(leave, room); leave.Add(DuelPracticeMode); leave.Add(1); leave.Add(0);
        leave.Add(255); Wire.PutU16(leave, ushort.MaxValue);
        await SendAsync(stream, s, 0, 43, leave.ToArray(), "duel-practice-seat43");
        var remove = new List<byte>();
        Wire.PutU16(remove, room); remove.Add(0); remove.Add(0);
        Wire.PutU16(remove, DuelPracticeMap); remove.Add(DuelPracticeMode); Wire.PutU32(remove, 0);
        await SendAsync(stream, s, 0, 42, remove.ToArray(), "duel-practice-remove42");
        await SendAsync(stream, s, 0, 23,
            Packets.UserArea((uint)s.Selected.Id, s.Town, s.Area, s.X, s.Y, s.Dir), "duel-practice-area23");
        await SendAsync(stream, s, 0, 24,
            Packets.AreaUsersSelf(s.Town, s.Area, (uint)s.Selected.Id, s.X, s.Y, s.Dir), "duel-practice-areausers24");
    }
}
