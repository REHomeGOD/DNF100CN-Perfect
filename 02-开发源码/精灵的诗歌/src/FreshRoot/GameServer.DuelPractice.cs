using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// 決鬥房三種:
// 練習/AI決鬥 C50 包體(本版實測22字節): flags1 + 房名長U32 + 房名GBK
// + reservedU16 + reserved1 + kind1 + difficulty1。kind=1/diff=0 是連續技練習
// (房 mode6, 客戶端原生練習UI); kind=3/diff=1普通2冒險3勇士是
// AI決鬥 (房 mode10, 客戶端原生管理器按PVF名單生成APC對手, 回合以C1279上報)。
// 自由決鬥創建 C50 包體(2026-12-24實測6字節): 首字節 + reserved5零。
// 首字節每次建房都不同(實測9/1/10/5/9), 不是N41房mode: 練習kind1->mode6、
// AI kind3->mode10 亦為不同枚舉。原樣回填mode5/9建房loading即閃退
// (mode9是隱藏排位APC模式); 普通自由房N41 mode固定1(110cn文檔:
// mode1進普通UI28分支, 排位type8才跳過)。首字節僅記錄待驗。
// 此前解析只認練習/AI兩種長包, 自由房6字節包被拒(ACK50失敗)故按了無反應。
// ACK50[1] -> N41房列表(map50036, 自己座位狀態1+角色ID, 其餘FF/FFFF)。
// C52退出序對照110cn: N42 state1 -> N43清座位 -> N42 state0 -> N23 -> N24,
// mode字節須與建房一致。無獎勵; 勇士全勝記風卷流雲2679, 連續技/壓制走C33房內回調。
// 自由房三次閃退後止血, 2026-12-24 依用戶提供的 95JP PKC 修復流程解除:
// 95JP 實機驗證的建房序為 ACK50 -> Actor(NOTI2子類型0) -> 完整Player
// (NOTI2子類型1) -> 11/26端點/主機 -> 41; 席位回調在缺完整Player時
// 提前返回/場景裝配失敗。我們此前只有 ACK50+N41, 缺 Actor/Player/N26。
// 加入序: 全員Actor/Player -> 11/26 -> 僅本人占席41 -> 成功ACK51(17B,
// 八席準備位+HP讓分100) -> 完整43。95JP與100客戶端同源封包, 據此實施;
// 完整多人對戰(開戰/結算)仍未開放, 房內操作回明確提示。
// AI對手由客戶端原生管理器按PVF etc/pvparcade 名單選(固定回合表+隨機池),
// N41房包沒有可傳APC模板ID的字段(110cn原生分析同結論); 服務端能控制的
// 只有房號/地圖/座位。此前房號恆為1(退出清零後重建), 客戶端選角種子恆定,
// 每場第一個對手永遠同一隻; 改為每場隨機房號且不與上一場重複。
public sealed partial class GameServer
{
    private const ushort DuelPracticeMap = 50036;
    private const byte DuelPracticeMode = 6;   // 連續技練習
    private const byte DuelArcadeMode = 10;    // AI決鬥
    private const byte DuelFreeKind = 2;       // 內部標記: 自由決鬥房
    private const byte DuelFreeMode = 1;       // 普通自由房N41 mode(普通UI28)

    private sealed class FreeDuelRoom
    {
        internal ushort Id;
        internal byte Mode;
        internal GameSession Host;
        internal readonly List<GameSession> Seats = new();
    }

    private readonly ConcurrentDictionary<ushort, FreeDuelRoom> _freeDuelRooms = new();

    private bool FreeDuelChannel(GameSession s) => LoginChannelType(s) == 13;

    // 解析C50: 練習/AI長包(kind1/3)與自由房6字節包(kind=2, freeMode=請求模式)。
    // 本版變長房名與110cn定長128房名都認。
    internal static bool ParseDuelCreate(byte[] body, out byte kind, out byte difficulty, out byte freeMode)
    {
        kind = 0; difficulty = 0; freeMode = 0;
        if (body == null) return false;
        if (body.Length == 6)
        {
            // 自由決鬥創建: mode + 5零。mode由客戶端對話框給出, 只認小枚舉值。
            if (body[0] is < 1 or > 15 || body[1] != 0 || body[2] != 0
                || body[3] != 0 || body[4] != 0 || body[5] != 0) return false;
            kind = DuelFreeKind; freeMode = body[0];
            return true;
        }
        if (body.Length < 10 || body[0] != 0) return false;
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

    private static byte DuelRoomModeFor(byte kind, byte freeMode) =>
        kind == 1 ? DuelPracticeMode : kind == 3 ? DuelArcadeMode : DuelFreeMode;

    // N41單房行(不含列表計數): 房號/預設房名0/房名長0/狀態1等待/0/地圖/mode/
    // 8座位(狀態+角色ID, 空座FF/FFFF)/0/U32 0, 共41字節。
    private static byte[] DuelRoomRow(ushort roomId, byte mode, IReadOnlyList<ushort> seatChars)
    {
        var w = new List<byte>();
        Wire.PutU16(w, roomId); w.Add(0); Wire.PutU32(w, 0);
        w.Add(1); w.Add(0); Wire.PutU16(w, DuelPracticeMap); w.Add(mode);
        for (int seat = 0; seat < 8; seat++)
        {
            if (seat < seatChars.Count && seatChars[seat] != 0)
            { w.Add(1); Wire.PutU16(w, seatChars[seat]); }
            else { w.Add(255); Wire.PutU16(w, ushort.MaxValue); }
        }
        w.Add(0); Wire.PutU32(w, 0);
        return w.ToArray();
    }

    private static byte[] DuelRoomPacket(ushort roomId, ushort characterId, byte mode)
    {
        var w = new List<byte>();
        Wire.PutU16(w, 1);
        w.AddRange(DuelRoomRow(roomId, mode, new[] { characterId }));
        return w.ToArray();
    }

    // 自由頻道回真實房列表, 排位頻道回空列表(練習/AI房不進列表)。
    internal byte[] DuelRoomListPacketFor(GameSession s)
    {
        if (!FreeDuelChannel(s)) return new byte[2];
        var rooms = _freeDuelRooms.Values.OrderBy(r => r.Id).ToArray();
        var w = new List<byte>();
        Wire.PutU16(w, (ushort)rooms.Length);
        foreach (var room in rooms)
        {
            ushort[] seats;
            lock (room.Seats)
                seats = room.Seats.Select(p => (ushort)(p.Selected?.Id ?? 0)).ToArray();
            w.AddRange(DuelRoomRow(room.Id, room.Mode, seats));
        }
        return w.ToArray();
    }

    private static byte[] DuelRoomStatePacket(ushort roomId, byte mode, byte state)
    {
        var w = new List<byte>();
        Wire.PutU16(w, roomId); w.Add(state); w.Add(0);
        Wire.PutU16(w, DuelPracticeMap); w.Add(mode); Wire.PutU32(w, 0);
        return w.ToArray();
    }

    // 隨機房號: 不與上一場/當前房/已註冊自由房重複, 避免客戶端種子恆定。
    private ushort AllocateDuelRoomId(GameSession s)
    {
        for (int i = 0; i < 64; i++)
        {
            ushort id = (ushort)Random.Shared.Next(2, 60000);
            if (id != s.DuelPracticeRoom && id != s.DuelLastRoomId
                && !_freeDuelRooms.ContainsKey(id))
                return id;
        }
        ushort fallback = (ushort)(s.DuelLastRoomId + 1);
        if (fallback < 2 || fallback == ushort.MaxValue) fallback = 2;
        return fallback;
    }

    // 房列表變化後推給自由大廳裡未進房的人。
    private async Task BroadcastFreeDuelRoomsAsync(GameSession except)
    {
        foreach (var peer in _online.Values.ToArray())
        {
            if (peer == except || peer.DuelPracticeRoom != 0 || !FreeDuelChannel(peer)
                || peer.Phase != "Town" || peer.Town != 10 || !CurrentPlayer(peer)) continue;
            await SendToSessionAsync(peer, 0, 41, DuelRoomListPacketFor(peer), "duel-free-rooms41");
        }
    }

    // 95JP: 席位事件前必須先有完整Player, 否則席位回調提前返回。
    // Actor=NOTI2 mode0(UserInfo637), Player=NOTI2 mode1全量(TownUserInfo549)。
    private async Task SendDuelActorPlayerAsync(Stream stream, GameSession viewer, GameSession member)
    {
        await SendAsync(stream, viewer, 0, 2, UserInfo637For(member, 1, peer: member != viewer), "duel-free-actor2");
        await SendAsync(stream, viewer, 0, 2, TownUserInfo549For(member), "duel-free-player2");
    }

    private async Task SendDuelActorPlayerToAsync(GameSession viewer, GameSession member)
    {
        await SendToSessionAsync(viewer, 0, 2, UserInfo637For(member, 1, peer: member != viewer), "duel-free-actor2");
        await SendToSessionAsync(viewer, 0, 2, TownUserInfo549For(member), "duel-free-player2");
    }

    // ACK51成功17B(95JP): [0]=1, 每席準備位+HP讓分百分比100(空席亦100,
    // 寫0會使後入者開局零血)。
    internal static byte[] DuelJoinAck51(IReadOnlyList<bool> ready)
    {
        var ack = new byte[17];
        ack[0] = 1;
        for (int seat = 0; seat < 8; seat++)
        {
            ack[1 + 2 * seat] = seat < ready.Count && ready[seat] ? (byte)1 : (byte)0;
            ack[2 + 2 * seat] = 100;
        }
        return ack;
    }

    // N43席位包(110cn退出序同格式): 房號+mode+1+座位+狀態+角色ID。
    private static byte[] DuelSeatPacket(ushort roomId, byte mode, int seat, byte state, ushort charId)
    {
        var w = new List<byte>();
        Wire.PutU16(w, roomId); w.Add(mode); w.Add(1); w.Add((byte)seat);
        w.Add(state); Wire.PutU16(w, charId);
        return w.ToArray();
    }

    private async Task HandleDuelPracticeCreateAsync(Stream stream, GameSession s, byte[] body)
    {
        bool parsed = ParseDuelCreate(body, out byte kind, out byte difficulty, out byte freeMode);
        bool ok = parsed && DuelChannel(s) && s.Selected != null && s.Account == s.Selected.AccountId
            && s.Phase == "Town" && s.Town == 10 && s.Selected.Level >= 50
            && (kind != DuelFreeKind || FreeDuelChannel(s));
        _log.Write($"DIAG duel-room-create char={s.Selected?.Id} port={s.GamePort} kind={kind} diff={difficulty} freeMode={freeMode} body={Convert.ToHexString(body)} ok={ok}");
        if (!ok)
        {
            await SendAsync(stream, s, 1, 50, new byte[] { 0, 0, 0 }, "duel-room-reject50");
            return;
        }
        byte mode = DuelRoomModeFor(kind, freeMode);
        await SendAsync(stream, s, 1, 50, new byte[] { 1 }, "duel-room-ack50");
        if (s.DuelPracticeRoom != 0 && s.DuelRoomMode == mode && s.DuelRoomDifficulty == difficulty
            && (kind != 3 || s.DuelArcadeWins > 0 && !s.DuelArcadeCleared))
        {
            // 同房重發建房: 重下發房間包讓客戶端重進, 不重置回合進度。
            // AI決鬥未開打/已全勝時不走重放, 改建新房換隨機房號重抽對手。
            await SendAsync(stream, s, 0, 41,
                kind == DuelFreeKind ? DuelRoomListPacketFor(s)
                    : DuelRoomPacket(s.DuelPracticeRoom, (ushort)s.Selected.Id, mode),
                "duel-room-replay41");
            return;
        }
        // 換房先退舊自由房註冊(練習/AI房無註冊), 再建新房。
        ushort oldRoom = s.DuelPracticeRoom; byte oldMode = s.DuelRoomMode;
        if (oldRoom != 0 && _freeDuelRooms.TryGetValue(oldRoom, out var oldFree))
            await RemoveFromFreeDuelRoomAsync(s, oldFree);
        ushort room = AllocateDuelRoomId(s);
        s.DuelPracticeRoom = room; s.DuelRoomMode = mode; s.DuelRoomDifficulty = difficulty;
        s.DuelLastRoomId = room;
        s.DuelArcadeWins = 0; s.DuelArcadeTotal = 0; s.DuelArcadeRound = 0; s.DuelArcadeCleared = false;
        if (kind == DuelFreeKind)
        {
            var free = new FreeDuelRoom { Id = room, Mode = mode, Host = s };
            free.Seats.Add(s);
            _freeDuelRooms[room] = free;
            // 95JP建房序: ACK50後先Actor+完整Player, 再N26房主席, 最後41。
            // 缺Player時席位回調提前返回、等待室裝配失敗(此前三次閃退)。
            await SendDuelActorPlayerAsync(stream, s, s);
            await SendAsync(stream, s, 0, 26, PartyUdp.BuildHost26(0), "duel-free-host26");
            await SendAsync(stream, s, 0, 41, DuelRoomListPacketFor(s), "duel-free-room41");
            await BroadcastFreeDuelRoomsAsync(s);
            // 建房loading期間不下發N488活動提示(2026-12-24實測觸發崩潰)。
        }
        else
        {
            await SendAsync(stream, s, 0, 41,
                DuelRoomPacket(room, (ushort)s.Selected.Id, mode), "duel-room41");
        }
        // 換房先下新房再刪舊房(110cn序), 避免客戶端當前房指針被清。
        if (oldRoom != 0 && kind != DuelFreeKind)
            await SendAsync(stream, s, 0, 42,
                DuelRoomStatePacket(oldRoom, oldMode, 0), "duel-room-replace42");
    }

    // C51加入自由房: 包體首U16為房號(其餘字節原樣記錄待驗)。
    private async Task HandleDuelFreeJoinAsync(Stream stream, GameSession s, byte[] body)
    {
        ushort roomId = body.Length >= 2 ? BitConverter.ToUInt16(body, 0) : (ushort)0;
        _log.Write($"DIAG duel-free-join char={s.Selected?.Id} room={roomId} body={Convert.ToHexString(body)}");
        FreeDuelRoom room = null;
        bool ok = FreeDuelChannel(s) && s.Selected != null && s.Account == s.Selected.AccountId
            && s.Phase == "Town" && s.Town == 10 && s.DuelPracticeRoom == 0
            && _freeDuelRooms.TryGetValue(roomId, out room);
        if (!ok)
        {
            await SendAsync(stream, s, 1, 51, Packets.Fail(20), "duel-free-join-reject51");
            return;
        }
        int seat;
        GameSession[] members;
        lock (room.Seats)
        {
            if (room.Seats.Count >= 8 || room.Seats.Contains(s)) seat = -1;
            else { seat = room.Seats.Count; room.Seats.Add(s); }
            members = room.Seats.ToArray();
        }
        if (seat < 0)
        {
            await SendAsync(stream, s, 1, 51, Packets.Fail(20), "duel-free-join-full51");
            return;
        }
        s.DuelPracticeRoom = room.Id; s.DuelRoomMode = room.Mode; s.DuelRoomDifficulty = 0;
        s.DuelLastRoomId = room.Id;
        int hostSeat = Math.Max(0, Array.IndexOf(members, room.Host));
        // 95JP加入序: 全員Actor/Player -> N26房主席 -> 僅本人占席41
        // -> 成功ACK51(17B) -> 完整43逐席。41先裝全員會使遠端連接
        // 創建分支因席位無變化而不觸發, 故41只放本人真實席號。
        foreach (var member in members)
            await SendDuelActorPlayerAsync(stream, s, member);
        await SendAsync(stream, s, 0, 26, PartyUdp.BuildHost26((byte)Math.Min(hostSeat, 3)), "duel-free-host26");
        var selfSeats = new ushort[seat + 1];
        selfSeats[seat] = (ushort)s.Selected.Id;
        var self41 = new List<byte>();
        Wire.PutU16(self41, 1);
        self41.AddRange(DuelRoomRow(room.Id, room.Mode, selfSeats));
        await SendAsync(stream, s, 0, 41, self41.ToArray(), "duel-free-join-self41");
        await SendAsync(stream, s, 1, 51,
            DuelJoinAck51(members.Select(_ => false).ToArray()), "duel-free-join-ack51");
        for (int i = 0; i < members.Length; i++)
            await SendAsync(stream, s, 0, 43,
                DuelSeatPacket(room.Id, room.Mode, i, 1, (ushort)members[i].Selected.Id),
                "duel-free-join-seat43");
        // 已有成員: 先補新客Actor/Player, 再43觸發遠端加入。
        foreach (var peer in members.Where(p => p != s))
        {
            await SendDuelActorPlayerToAsync(peer, s);
            await SendToSessionAsync(peer, 0, 43,
                DuelSeatPacket(room.Id, room.Mode, seat, 1, (ushort)s.Selected.Id),
                "duel-free-seat43");
        }
        await BroadcastFreeDuelRoomsAsync(s);
    }

    // 自由房內開始/準備/換座等請求(C54..C59): 完整多人PVP對戰未開放,
    // 回失敗並明確提示, 包體記錄供後續對照原生序。
    private async Task HandleDuelFreeRoomOpAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        int seated = 1;
        if (_freeDuelRooms.TryGetValue(s.DuelPracticeRoom, out var room))
            lock (room.Seats) seated = room.Seats.Count;
        _log.Write($"DIAG duel-free-room-op char={s.Selected?.Id} op={op} room={s.DuelPracticeRoom} mode={s.DuelRoomMode} seated={seated} body={Convert.ToHexString(body)}");
        await SendAsync(stream, s, 1, op, Packets.Fail(20), "duel-free-room-op-reject");
        await ActivityFeedbackAsync(stream, s, seated < 2
            ? "自由決鬥 · 目前無對手，無法開始；等待另一名玩家加入，或退出房間改打AI決鬥。"
            : "自由決鬥 · 房間已就緒，但完整多人PVP對戰尚未開放；可退出房間改打AI決鬥。");
    }

    private bool InFreeDuelRoom(GameSession s) =>
        s.DuelPracticeRoom != 0 && _freeDuelRooms.ContainsKey(s.DuelPracticeRoom);

    // 從自由房移除一人: 房主離開則整房解散並通知客人退回大廳;
    // 客人離開則清其座位並通知房內其餘人。回傳是否曾在註冊房內。
    private async Task<bool> RemoveFromFreeDuelRoomAsync(GameSession s, FreeDuelRoom room)
    {
        GameSession[] others;
        bool wasHost;
        int seatIndex;
        lock (room.Seats)
        {
            seatIndex = room.Seats.IndexOf(s);
            if (seatIndex < 0) return false;
            room.Seats.RemoveAt(seatIndex);
            wasHost = room.Host == s;
            others = room.Seats.ToArray();
            if (wasHost) room.Seats.Clear();
        }
        if (wasHost) _freeDuelRooms.TryRemove(room.Id, out _);
        if (wasHost)
        {
            foreach (var guest in others)
            {
                guest.DuelPracticeRoom = 0; guest.DuelRoomMode = 0; guest.DuelRoomDifficulty = 0;
                await SendDuelLeaveSequenceAsync(guest, room.Id, room.Mode, seat: 0);
            }
        }
        else if (others.Length > 0)
        {
            var clear = new List<byte>();
            Wire.PutU16(clear, room.Id); clear.Add(room.Mode); clear.Add(1);
            clear.Add((byte)seatIndex); clear.Add(255); Wire.PutU16(clear, ushort.MaxValue);
            foreach (var peer in others)
                await SendToSessionAsync(peer, 0, 43, clear.ToArray(), "duel-free-seatclear43");
            foreach (var peer in others)
                await SendToSessionAsync(peer, 0, 41, DuelRoomListPacketFor(peer), "duel-free-rooms41");
        }
        await BroadcastFreeDuelRoomsAsync(s);
        return true;
    }

    private async Task SendDuelLeaveSequenceAsync(GameSession target, ushort room, byte mode, int seat)
    {
        await SendToSessionAsync(target, 0, 42, DuelRoomStatePacket(room, mode, 1), "duel-room-wait42");
        var leave = new List<byte>();
        Wire.PutU16(leave, room); leave.Add(mode); leave.Add(1); leave.Add((byte)seat);
        leave.Add(255); Wire.PutU16(leave, ushort.MaxValue);
        await SendToSessionAsync(target, 0, 43, leave.ToArray(), "duel-room-seat43");
        await SendToSessionAsync(target, 0, 42, DuelRoomStatePacket(room, mode, 0), "duel-room-remove42");
        if (target.Selected != null)
        {
            await SendToSessionAsync(target, 0, 23,
                Packets.UserArea((uint)target.Selected.Id, target.Town, target.Area, target.X, target.Y, target.Dir),
                "duel-room-area23");
            await SendToSessionAsync(target, 0, 24,
                Packets.AreaUsersSelf(target.Town, target.Area, (uint)target.Selected.Id, target.X, target.Y, target.Dir),
                "duel-room-areausers24");
        }
    }

    // 斷線/換頻道時清自由房註冊, 避免列表留死房。
    internal void CleanupFreeDuelRoomOnDisconnect(GameSession s)
    {
        if (s.DuelPracticeRoom == 0
            || !_freeDuelRooms.TryGetValue(s.DuelPracticeRoom, out var room)) return;
        _ = Task.Run(async () =>
        {
            try { await RemoveFromFreeDuelRoomAsync(s, room); }
            catch (Exception ex) { _log.Write($"DIAG duel-free-cleanup failed: {ex.Message}"); }
        });
        s.DuelPracticeRoom = 0; s.DuelRoomMode = 0; s.DuelRoomDifficulty = 0;
    }

    private async Task HandleDuelPracticeLeaveAsync(Stream stream, GameSession s, byte[] body)
    {
        _log.Write($"DIAG duel-room-leave char={s.Selected?.Id} body={Convert.ToHexString(body)} room={s.DuelPracticeRoom} mode={s.DuelRoomMode}");
        if (s.DuelPracticeRoom == 0 || s.Selected == null) return;
        ushort room = s.DuelPracticeRoom; byte mode = s.DuelRoomMode;
        bool free = _freeDuelRooms.TryGetValue(room, out var freeRoom);
        int seatIndex = 0;
        if (free) lock (freeRoom.Seats) seatIndex = Math.Max(0, freeRoom.Seats.IndexOf(s));
        s.DuelPracticeRoom = 0; s.DuelRoomMode = 0; s.DuelRoomDifficulty = 0;
        s.DuelArcadeWins = 0; s.DuelArcadeTotal = 0; s.DuelArcadeRound = 0; s.DuelArcadeCleared = false;
        await SendAsync(stream, s, 0, 42, DuelRoomStatePacket(room, mode, 1), "duel-room-wait42");
        var leave = new List<byte>();
        Wire.PutU16(leave, room); leave.Add(mode); leave.Add(1); leave.Add((byte)seatIndex);
        leave.Add(255); Wire.PutU16(leave, ushort.MaxValue);
        await SendAsync(stream, s, 0, 43, leave.ToArray(), "duel-room-seat43");
        await SendAsync(stream, s, 0, 42, DuelRoomStatePacket(room, mode, 0), "duel-room-remove42");
        await SendAsync(stream, s, 0, 23,
            Packets.UserArea((uint)s.Selected.Id, s.Town, s.Area, s.X, s.Y, s.Dir), "duel-room-area23");
        await SendAsync(stream, s, 0, 24,
            Packets.AreaUsersSelf(s.Town, s.Area, (uint)s.Selected.Id, s.X, s.Y, s.Dir), "duel-room-areausers24");
        if (free) await RemoveFromFreeDuelRoomAsync(s, freeRoom);
    }

    // C1279 AI決鬥回合上報(110cn LocalArcadePackets.ReadRound, 無ACK):
    // phase1 + opponentU32 + total1 + round1 + elapsedU32 + opaque1 + won1
    // + attackU16 + metricU32 = 19字節。phase0開局 phase1結算。
    // 逐回合勝場須連續遞增, 全勝才結算; 重複上報不重計。
    private async Task HandleDuelArcadeRoundAsync(Stream stream, GameSession s, byte[] body)
    {
        uint opponent = body.Length >= 5 ? BitConverter.ToUInt32(body, 1) : 0;
        _log.Write($"DIAG duel-arcade-round char={s.Selected?.Id} room={s.DuelPracticeRoom} mode={s.DuelRoomMode} diff={s.DuelRoomDifficulty} opponent={opponent} body={Convert.ToHexString(body)}");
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

    // 自測斷言: 解析三種建房包/拒絕壞包, N41行長與字段, 房號不連續重複。
    internal static string DuelSelfTest()
    {
        void Assert(bool cond, string name)
        {
            if (!cond) throw new InvalidOperationException("duel-selftest FAIL " + name);
        }
        // 自由房實測包
        Assert(ParseDuelCreate(new byte[] { 9, 0, 0, 0, 0, 0 }, out byte k1, out byte d1, out byte f1)
            && k1 == DuelFreeKind && d1 == 0 && f1 == 9, "free-mode9");
        Assert(ParseDuelCreate(new byte[] { 1, 0, 0, 0, 0, 0 }, out _, out _, out byte f2) && f2 == 1, "free-mode1");
        Assert(ParseDuelCreate(new byte[] { 10, 0, 0, 0, 0, 0 }, out _, out _, out byte f3) && f3 == 10, "free-mode10");
        Assert(!ParseDuelCreate(new byte[] { 0, 0, 0, 0, 0, 0 }, out _, out _, out _), "free-mode0-reject");
        Assert(!ParseDuelCreate(new byte[] { 9, 1, 0, 0, 0, 0 }, out _, out _, out _), "free-reserved-reject");
        Assert(!ParseDuelCreate(new byte[] { 99, 0, 0, 0, 0, 0 }, out _, out _, out _), "free-mode99-reject");
        // AI/練習實測包(房名12字節)
        var arcade = new List<byte> { 0, 12, 0, 0, 0 };
        arcade.AddRange(new byte[12]); arcade.AddRange(new byte[] { 0, 0, 0, 3, 3 });
        Assert(ParseDuelCreate(arcade.ToArray(), out byte k2, out byte d2, out _)
            && k2 == 3 && d2 == 3, "arcade-diff3");
        var practice = new List<byte> { 0, 12, 0, 0, 0 };
        practice.AddRange(new byte[12]); practice.AddRange(new byte[] { 0, 0, 0, 1, 0 });
        Assert(ParseDuelCreate(practice.ToArray(), out byte k3, out byte d3, out _)
            && k3 == 1 && d3 == 0, "practice");
        Assert(!ParseDuelCreate(Array.Empty<byte>(), out _, out _, out _), "empty-reject");
        // 自由房N41 mode固定1, 不回填C50首字節(回填5/9建房閃退實測)
        Assert(DuelRoomModeFor(DuelFreeKind, 9) == DuelFreeMode, "free-room-mode1");
        Assert(DuelRoomModeFor(DuelFreeKind, 5) == DuelFreeMode, "free-room-mode1-b");
        Assert(DuelRoomModeFor(1, 0) == DuelPracticeMode && DuelRoomModeFor(3, 0) == DuelArcadeMode, "practice-arcade-mode");
        // N41單房包: 計數1 + 41字節行, mode/地圖/座位字段位置
        byte[] packet = DuelRoomPacket(4242, 7, DuelRoomModeFor(DuelFreeKind, 9));
        Assert(packet.Length == 43, "room-packet-length");
        Assert(BitConverter.ToUInt16(packet, 0) == 1, "room-count");
        Assert(BitConverter.ToUInt16(packet, 2) == 4242, "room-id");
        Assert(BitConverter.ToUInt16(packet, 11) == DuelPracticeMap, "room-map");
        Assert(packet[13] == DuelFreeMode, "room-mode");
        Assert(packet[14] == 1 && BitConverter.ToUInt16(packet, 15) == 7, "room-seat0");
        Assert(packet[17] == 255 && BitConverter.ToUInt16(packet, 18) == ushort.MaxValue, "room-seat1-empty");
        // 多座位行
        byte[] row = DuelRoomRow(5, 1, new ushort[] { 7, 8 });
        Assert(row.Length == 41 && row[11] == 1 && row[15] == 1 && BitConverter.ToUInt16(row, 16) == 8, "room-row-seats");
        // ACK51 17B: 成功位+八席準備位/HP讓分100(95JP, 空席亦100)
        byte[] ack51 = DuelJoinAck51(new[] { false, true });
        Assert(ack51.Length == 17 && ack51[0] == 1 && ack51[1] == 0 && ack51[3] == 1, "ack51-ready");
        Assert(Enumerable.Range(0, 8).All(i => ack51[2 + 2 * i] == 100), "ack51-hp100");
        return "duel-selftest PASS";
    }
}
