using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

// 決鬥練習/AI決鬥房。C50 包體(本版實測22字節): flags1 + 房名長U32 + 房名GBK
// + reservedU16 + reserved1 + kind1 + difficulty1。kind=1/diff=0 是連續技練習
// (房 mode6, 客戶端原生練習UI); kind=3/diff=1普通2冒險3勇士是
// AI決鬥 (房 mode10, 客戶端原生管理器按PVF名單生成APC對手, 回合以C1279上報)。
// 上一修把兩種都建成mode6, AI決鬥因此進空白VS場景無對手。
// ACK50[1] -> N41單房43B(map50036, 自己座位狀態1+角色ID, 其餘FF/FFFF)。
// C52退出序對照110cn: N42 state1 -> N43清座位 -> N42 state0 -> N23 -> N24,
// mode字節須與建房一致。無獎勵; 勇士全勝記風卷流雲2679, 連續技/壓制走C33房內回調。
public sealed partial class GameServer
{
    private const ushort DuelPracticeMap = 50036;
    private const byte DuelPracticeMode = 6;   // 連續技練習
    private const byte DuelArcadeMode = 10;    // AI決鬥

    // 解析C50的kind/difficulty; 本版變長房名與110cn定長128房名都認。
    internal static bool ParseDuelCreate(byte[] body, out byte kind, out byte difficulty)
    {
        kind = 0; difficulty = 0;
        if (body == null || body.Length < 10 || body[0] != 0) return false;
        if (body.Length == 134) { kind = body[132]; difficulty = body[133]; }
        else
        {
            uint title = BitConverter.ToUInt32(body, 1);
            if (title > 64 || body.Length != 1 + 4 + (int)title + 5) return false;
            int at = 5 + (int)title;
            if (body[at] != 0 || body[at + 1] != 0 || body[at + 2] != 0) return false;
            kind = body[at + 3]; difficulty = body[at + 4];
        }
        return kind == 1 && difficulty == 0
            || kind == 3 && difficulty is >= 1 and <= 3;
    }

    private static byte DuelRoomMode(byte kind) => kind == 1 ? DuelPracticeMode : DuelArcadeMode;

    private static byte[] DuelRoomPacket(ushort roomId, ushort characterId, byte mode)
    {
        var w = new List<byte>();
        Wire.PutU16(w, 1); Wire.PutU16(w, roomId); w.Add(0); Wire.PutU32(w, 0);
        w.Add(1); w.Add(0); Wire.PutU16(w, DuelPracticeMap); w.Add(mode);
        w.Add(1); Wire.PutU16(w, characterId);
        for (int seat = 1; seat < 8; seat++) { w.Add(255); Wire.PutU16(w, ushort.MaxValue); }
        w.Add(0); Wire.PutU32(w, 0);
        return w.ToArray();
    }

    private static byte[] DuelRoomStatePacket(ushort roomId, byte mode, byte state)
    {
        var w = new List<byte>();
        Wire.PutU16(w, roomId); w.Add(state); w.Add(0);
        Wire.PutU16(w, DuelPracticeMap); w.Add(mode); Wire.PutU32(w, 0);
        return w.ToArray();
    }

    private async Task HandleDuelPracticeCreateAsync(Stream stream, GameSession s, byte[] body)
    {
        bool parsed = ParseDuelCreate(body, out byte kind, out byte difficulty);
        bool ok = parsed && DuelChannel(s) && s.Selected != null && s.Account == s.Selected.AccountId
            && s.Phase == "Town" && s.Town == 10 && s.Selected.Level >= 50;
        _log.Write($"DIAG duel-room-create char={s.Selected?.Id} port={s.GamePort} kind={kind} diff={difficulty} body={Convert.ToHexString(body)} ok={ok}");
        if (!ok)
        {
            await SendAsync(stream, s, 1, 50, new byte[] { 0, 0, 0 }, "duel-room-reject50");
            return;
        }
        byte mode = DuelRoomMode(kind);
        await SendAsync(stream, s, 1, 50, new byte[] { 1 }, "duel-room-ack50");
        if (s.DuelPracticeRoom != 0 && s.DuelRoomMode == mode && s.DuelRoomDifficulty == difficulty)
        {
            // 同房重發建房: 重下發房間包讓客戶端重進, 不重置回合進度。
            await SendAsync(stream, s, 0, 41,
                DuelRoomPacket(s.DuelPracticeRoom, (ushort)s.Selected.Id, mode), "duel-room-replay41");
            return;
        }
        ushort oldRoom = s.DuelPracticeRoom; byte oldMode = s.DuelRoomMode;
        ushort room = (ushort)(oldRoom + 1);
        if (room == 0 || room == ushort.MaxValue) room = 1;
        s.DuelPracticeRoom = room; s.DuelRoomMode = mode; s.DuelRoomDifficulty = difficulty;
        s.DuelArcadeWins = 0; s.DuelArcadeTotal = 0; s.DuelArcadeRound = 0; s.DuelArcadeCleared = false;
        await SendAsync(stream, s, 0, 41,
            DuelRoomPacket(room, (ushort)s.Selected.Id, mode), "duel-room41");
        // 換房先下新房再刪舊房(110cn序), 避免客戶端當前房指針被清。
        if (oldRoom != 0)
            await SendAsync(stream, s, 0, 42,
                DuelRoomStatePacket(oldRoom, oldMode, 0), "duel-room-replace42");
    }

    private async Task HandleDuelPracticeLeaveAsync(Stream stream, GameSession s, byte[] body)
    {
        _log.Write($"DIAG duel-room-leave char={s.Selected?.Id} body={Convert.ToHexString(body)} room={s.DuelPracticeRoom} mode={s.DuelRoomMode}");
        if (s.DuelPracticeRoom == 0 || s.Selected == null) return;
        ushort room = s.DuelPracticeRoom; byte mode = s.DuelRoomMode;
        s.DuelPracticeRoom = 0; s.DuelRoomMode = 0; s.DuelRoomDifficulty = 0;
        s.DuelArcadeWins = 0; s.DuelArcadeTotal = 0; s.DuelArcadeRound = 0; s.DuelArcadeCleared = false;
        await SendAsync(stream, s, 0, 42, DuelRoomStatePacket(room, mode, 1), "duel-room-wait42");
        var leave = new List<byte>();
        Wire.PutU16(leave, room); leave.Add(mode); leave.Add(1); leave.Add(0);
        leave.Add(255); Wire.PutU16(leave, ushort.MaxValue);
        await SendAsync(stream, s, 0, 43, leave.ToArray(), "duel-room-seat43");
        await SendAsync(stream, s, 0, 42, DuelRoomStatePacket(room, mode, 0), "duel-room-remove42");
        await SendAsync(stream, s, 0, 23,
            Packets.UserArea((uint)s.Selected.Id, s.Town, s.Area, s.X, s.Y, s.Dir), "duel-room-area23");
        await SendAsync(stream, s, 0, 24,
            Packets.AreaUsersSelf(s.Town, s.Area, (uint)s.Selected.Id, s.X, s.Y, s.Dir), "duel-room-areausers24");
    }

    // C1279 AI決鬥回合上報(110cn LocalArcadePackets.ReadRound, 無ACK):
    // phase1 + opponentU32 + total1 + round1 + elapsedU32 + opaque1 + won1
    // + attackU16 + metricU32 = 19字節。phase0開局 phase1結算。
    // 逐回合勝場須連續遞增, 全勝才結算; 重複上報不重計。
    private async Task HandleDuelArcadeRoundAsync(Stream stream, GameSession s, byte[] body)
    {
        _log.Write($"DIAG duel-arcade-round char={s.Selected?.Id} room={s.DuelPracticeRoom} mode={s.DuelRoomMode} diff={s.DuelRoomDifficulty} body={Convert.ToHexString(body)}");
        if (s.DuelPracticeRoom == 0 || s.DuelRoomMode != DuelArcadeMode || s.Selected == null
            || s.Account != s.Selected.AccountId || body.Length != 19) return;
        byte phase = body[0], total = body[5], round = body[6], won = body[12];
        if (phase > 1 || won > 1 || total == 0 || total > 10 || round == 0 || round > total) return;
        if (phase == 0)
        {
            if (s.DuelArcadeTotal == 0) s.DuelArcadeTotal = total;
            if (total == s.DuelArcadeTotal && round == s.DuelArcadeWins + 1) s.DuelArcadeRound = round;
            return;
        }
        if (s.DuelArcadeCleared || total != s.DuelArcadeTotal && s.DuelArcadeTotal != 0) return;
        s.DuelArcadeTotal = total;
        if (won == 0 || round != s.DuelArcadeWins + 1) return;
        s.DuelArcadeWins = round;
        if (s.DuelArcadeWins < total) return;
        s.DuelArcadeCleared = true;
        await CreditDuelArcadeClearAsync(stream, s);
    }

    // AI決鬥全勝結算: 勇士(diff3)記風卷流雲2679通關; 其餘難度只提示。
    private async Task CreditDuelArcadeClearAsync(Stream stream, GameSession s)
    {
        string name = s.DuelRoomDifficulty switch { 1 => "普通", 2 => "冒險", _ => "勇士" };
        var saved = s.DuelRoomDifficulty == 3 ? _store.StoreArcadeClear(s.Selected, 2679) : null;
        _log.Write($"DIAG duel-arcade-clear char={s.Selected?.Id} diff={s.DuelRoomDifficulty} quest2679saved={saved != null}");
        if (saved != null)
        {
            ApplyTicketRow(s, saved);
            await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(
                QuestCatalog.EffectiveAccepted(saved, s.AcceptedQuests), saved), "duel-arcade-clear561");
            await ActivityFeedbackAsync(stream, s, "決鬥修煉 · 勇士級通關，風卷流雲已達成，可回愛莎處交付。");
        }
        else
            await ActivityFeedbackAsync(stream, s, $"決鬥修煉 · {name}級全勝。");
    }

    // C33房內回調: 連續技trigger0x20/壓制0x40(110cn LocalQuestDuelTraining),
    // 只在決鬥房內認, 客戶端原生UI判定達成後才發。2679在勇士AI房內回調
    // 同視通關證據(與C1279全勝二選一, 先到先記, 不重複)。
    // 回傳true表示已處理計數(呼叫端照常回ACK33剩餘)。
    private async Task<bool> TryDuelRoomQuestTriggerAsync(Stream stream, GameSession s, ushort quest, byte[] body)
    {
        if (s.DuelPracticeRoom == 0 || s.Selected == null || body.Length < 6) return false;
        byte trigger = body[4];
        _log.Write($"DIAG duel-room-trigger char={s.Selected.Id} quest={quest} trigger={trigger:X2} mode={s.DuelRoomMode} diff={s.DuelRoomDifficulty} body={Convert.ToHexString(body)}");
        CharRow saved = null;
        if (SoulTournament.Chain(quest) > 0 && trigger is 0x20 or 0x40 && body[5] == 0)
            saved = _store.StoreDuelTrainingStage(s.Selected, quest, trigger == 0x20 ? 1 : 2);
        else if (quest == 2679 && s.DuelRoomMode == DuelArcadeMode && s.DuelRoomDifficulty == 3)
        {
            saved = _store.StoreArcadeClear(s.Selected, 2679);
            if (saved != null) s.DuelArcadeCleared = true;
        }
        if (saved == null) return false;
        ApplyTicketRow(s, saved);
        await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(
            QuestCatalog.EffectiveAccepted(saved, s.AcceptedQuests), saved), "duel-room-trigger561");
        await ActivityFeedbackAsync(stream, s, quest == 2679
            ? "決鬥修煉 · 勇士級通關，風卷流雲已達成，可回愛莎處交付。"
            : $"決鬥修煉 · {(trigger == 0x20 ? "連續技" : "壓制")}條件已達成。");
        return true;
    }
}
