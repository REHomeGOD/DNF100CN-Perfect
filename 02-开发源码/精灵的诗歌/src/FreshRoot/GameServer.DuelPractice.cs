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
// 自由決鬥創建 C50(dof100service console-v4.2 同100版實證,
// LocalFreeDuelPackets): preset1(0=自訂房名Block, 1..16=預設房名)
// + [title Block] + mapU16(0隨機/1..7/FFFF隨機) + passwordFlag
// + [password Block] + kind1(=0自由房) + difficulty1(=0)。
// 2026-12-24實測6字節包即 preset + map0 + 無密碼 + kind0 + diff0,
// 首字節9/1/10/5是preset不是mode; 當時誤讀為mode並回N41
// preset0空房名+map50036(練習地圖)+mode1+座位全255, 建房閃退。
// 正確序: ACK50[1] -> N41單房(preset原樣, state1, owner座位,
// map原樣, mode2組隊戰, 座位0-3隊伍1/2或255空, 4-7為254)
// -> N23 area254。加入: 互發actor投影+N11端點 -> ACK51 17字節
// (1+8座位ready/體力100) -> N43座位 -> N23 area254, 不發N26
// (普通隊伍隊長槽, 會提示被任命為隊長)。準備/開始C53, 換座C52,
// 模式C54, 地圖C59, 死亡C55->N46, 結算N49->C58->N47->C57回等待。
// 無獎勵; 勇士全勝記風卷流雲2679, 連續技/壓制走C33房內回調。
// AI對手由客戶端原生管理器按PVF etc/pvparcade 名單選(固定回合表+隨機池),
// N41房包沒有可傳APC模板ID的字段(110cn原生分析同結論); 服務端能控制的
// 只有房號/地圖/座位。此前房號恆為1(退出清零後重建), 客戶端選角種子恆定,
// 每場第一個對手永遠同一隻; 改為每場隨機房號且不與上一場重複。
public sealed partial class GameServer
{
    private const ushort DuelPracticeMap = 50036;
    private const byte DuelPracticeMode = 6;   // 連續技練習
    private const byte DuelArcadeMode = 10;    // AI決鬥
    private const byte DuelFreeKind = 2;       // 內部標記: 自由決鬥房(kind0)

    private enum FreeDuelPhase { Waiting, Fighting, Reports, Results }

    private sealed class FreeDuelSeat
    {
        internal byte Slot;
        internal GameSession Player;
        internal byte Team;          // 0混戰/1/2隊伍, 255空座, 254觀戰空座
        internal bool Ready, Alive, Reported;
        internal uint Kills;
    }

    private sealed class FreeDuelRoom
    {
        internal ushort Id;
        internal byte Preset;
        internal byte[] Title = Array.Empty<byte>();
        internal ushort Map;
        internal byte[] Password = Array.Empty<byte>();
        internal byte Owner;         // 房主座位號
        internal byte Mode = 2;      // 1個人混戰 2組隊戰(建房預設)
        internal byte Winner = 255;
        internal FreeDuelPhase Phase = FreeDuelPhase.Waiting;
        internal long Deadline;
        internal readonly FreeDuelSeat[] Seats = Enumerable.Range(0, 8)
            .Select(i => new FreeDuelSeat { Slot = (byte)i, Team = i < 4 ? (byte)255 : (byte)254 })
            .ToArray();
        internal IEnumerable<FreeDuelSeat> Members => Seats.Where(x => x.Player != null);
        internal GameSession[] Players => Members.Select(x => x.Player).ToArray();
    }

    private readonly ConcurrentDictionary<ushort, FreeDuelRoom> _freeDuelRooms = new();
    private int _nextFreeDuelRoom = 1000;

    private bool FreeDuelChannel(GameSession s) => LoginChannelType(s) == 13;

    // CMD375 FAIR_PVP_SCORE: target u16 + self u8 + view u8 + team i32.
    // Answers the stored wins (and losses for self) so the duel record
    // panel shows the same numbers GM edits and new characters start with.
    private async Task HandleDuelScoreAsync(System.IO.Stream stream,GameSession s,byte[] body)
    {
        int target=body.Length>=2 ? BitConverter.ToUInt16(body,0) : 0;
        bool self=body.Length<3 || body[2]!=0 || target==0 || target==s.Selected.Id;
        byte view=body.Length>=4 ? body[3] : (byte)0;
        CharRow row=self ? (_store.FindCharacter(s.Selected.Id) ?? s.Selected)
            : _store.FindCharacter(target);
        if(row==null)
        {
            await SendAsync(stream,s,1,375,new byte[]{0},"duel-score375-fail");
            return;
        }
        await SendAsync(stream,s,1,375,
            Packets.DuelScore(row.Id,view,self,CharStore.GetDuel(row)),"duel-score375");
    }

    internal sealed class DuelCreateRequest
    {
        internal byte Kind;          // 0自由房 1練習 3AI決鬥
        internal byte Difficulty;
        internal byte Preset;
        internal byte[] Title = Array.Empty<byte>();
        internal ushort Map;
        internal byte[] Password = Array.Empty<byte>();
    }

    private static bool ReadBlock(byte[] body, ref int at, int max, out byte[] value)
    {
        value = Array.Empty<byte>();
        if (at + 4 > body.Length) return false;
        uint len = BitConverter.ToUInt32(body, at);
        if (len > max || at + 4 + len > body.Length) return false;
        value = body.AsSpan(at + 4, (int)len).ToArray();
        at += 4 + (int)len;
        return true;
    }

    // 解析C50: kind0自由房(preset/title/map/password)與kind1/3練習/AI
    // (preset0+title+reserved3+kind+difficulty)。preset0兩者同形,
    // 以尾部判定: 練習/AI尾5字節[0,0,0,kind1/3,diff], 自由房尾
    // mapU16+pwFlag+[pwBlock]+0+0。
    internal static bool ParseDuelCreateFull(byte[] body, out DuelCreateRequest req)
    {
        req = null;
        if (body == null || body.Length < 6) return false;
        byte preset = body[0];
        if (preset > 16) return false;
        int at = 1;
        byte[] title = Array.Empty<byte>();
        if (preset == 0 && !ReadBlock(body, ref at, 128, out title)) return false;
        // 練習/AI: title後reserved3零 + kind1/3 + difficulty
        if (preset == 0 && body.Length - at == 5
            && body[at] == 0 && body[at + 1] == 0 && body[at + 2] == 0
            && (body[at + 3] == 1 && body[at + 4] == 0
                || body[at + 3] == 3 && body[at + 4] is >= 1 and <= 3))
        {
            req = new DuelCreateRequest { Kind = body[at + 3], Difficulty = body[at + 4], Title = title };
            return true;
        }
        // 自由房: map + passwordFlag + [password] + kind0 + difficulty0
        if (body.Length - at < 5) return false;
        ushort map = BitConverter.ToUInt16(body, at); at += 2;
        if (map > 7 && map != ushort.MaxValue) return false;
        byte[] password = Array.Empty<byte>();
        byte pwFlag = body[at++];
        if (pwFlag == 1)
        {
            if (!ReadBlock(body, ref at, 8, out password) || password.Length == 0) return false;
        }
        else if (pwFlag != 0) return false;
        if (body.Length - at != 2 || body[at] != 0 || body[at + 1] != 0) return false;
        if (title.Length > 29 || title.Contains((byte)0)) return false;
        req = new DuelCreateRequest
        {
            Kind = 0, Preset = preset, Title = title,
            Map = map == ushort.MaxValue ? (ushort)0 : map, Password = password,
        };
        return true;
    }

    // 自測/舊呼叫相容: kind自由房回內部標記2, freeMode=preset。
    internal static bool ParseDuelCreate(byte[] body, out byte kind, out byte difficulty, out byte freeMode)
    {
        kind = 0; difficulty = 0; freeMode = 0;
        if (!ParseDuelCreateFull(body, out var req)) return false;
        kind = req.Kind == 0 ? DuelFreeKind : req.Kind;
        difficulty = req.Difficulty;
        freeMode = req.Preset;
        return true;
    }

    private static byte DuelRoomModeFor(byte kind, byte freeMode) =>
        kind == 1 ? DuelPracticeMode : kind == 3 ? DuelArcadeMode : (byte)2;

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

    // 自由房N41行: 房號/preset/[title Block]/state/owner/map/mode/
    // 8座位(team+actor, 空座actor FFFF)/locked/U32 0。
    private static byte[] FreeDuelRoomRow(FreeDuelRoom room)
    {
        var w = new List<byte>();
        Wire.PutU16(w, room.Id); w.Add(room.Preset);
        if (room.Preset == 0) { Wire.PutU32(w, (uint)room.Title.Length); w.AddRange(room.Title); }
        w.Add(room.Phase == FreeDuelPhase.Waiting ? (byte)1 : (byte)2);
        w.Add(room.Owner); Wire.PutU16(w, room.Map); w.Add(room.Mode);
        foreach (var seat in room.Seats)
        {
            w.Add(seat.Team);
            Wire.PutU16(w, seat.Player != null ? (ushort)seat.Player.Selected.Id : ushort.MaxValue);
        }
        w.Add(room.Password.Length > 0 ? (byte)1 : (byte)0); Wire.PutU32(w, 0);
        return w.ToArray();
    }

    private static byte[] FreeDuelRoomsPacket(IEnumerable<FreeDuelRoom> rooms)
    {
        var list = rooms.ToArray();
        var w = new List<byte>();
        Wire.PutU16(w, (ushort)list.Length);
        foreach (var room in list) w.AddRange(FreeDuelRoomRow(room));
        return w.ToArray();
    }

    // N42房狀態變更: 房號/state/owner/map/mode/U32 0, 共11字節。
    private static byte[] FreeDuelChangedPacket(FreeDuelRoom room, byte? state = null)
    {
        var w = new List<byte>();
        Wire.PutU16(w, room.Id);
        w.Add(state ?? (room.Phase == FreeDuelPhase.Waiting ? (byte)1 : (byte)2));
        w.Add(room.Owner); Wire.PutU16(w, room.Map); w.Add(room.Mode); Wire.PutU32(w, 0);
        return w.ToArray();
    }

    // N43座位變更: 房號/mode/座位數 + 每座(slot/team/actor)。
    private static byte[] FreeDuelSeatsPacket(FreeDuelRoom room, params byte[] slots)
    {
        var w = new List<byte>();
        Wire.PutU16(w, room.Id); w.Add(room.Mode); w.Add((byte)slots.Length);
        foreach (byte i in slots)
        {
            var seat = room.Seats[i];
            w.Add(i); w.Add(seat.Team);
            Wire.PutU16(w, seat.Player != null ? (ushort)seat.Player.Selected.Id : ushort.MaxValue);
        }
        return w.ToArray();
    }

    // ACK51加入: [1] + 8座位(ready + 初始體力100), 共17字節。
    private static byte[] FreeDuelJoinedPacket(FreeDuelRoom room)
    {
        var w = new List<byte> { 1 };
        foreach (var seat in room.Seats) { w.Add(seat.Ready ? (byte)1 : (byte)0); w.Add(100); }
        return w.ToArray();
    }

    // N47戰果: winner/U32 0/U8 0/U32 0/人數 + 每人(actor/U32 0/U8 0/
    // U32 0/U32 0/U32 0/kills) + U16 0/U16 FFFF/U32 0/draw/U8 0/U32 0/U8 0。
    private static byte[] FreeDuelResultsPacket(FreeDuelRoom room)
    {
        byte winner = room.Winner;
        var fighters = room.Members.Where(x => x.Team <= 2)
            .OrderByDescending(x => x.Slot == winner)
            .ThenByDescending(x => room.Mode == 2 && winner != 255 && x.Team == room.Seats[winner].Team)
            .ThenByDescending(x => x.Kills).ToArray();
        var w = new List<byte> { winner };
        Wire.PutU32(w, 0); w.Add(0); Wire.PutU32(w, 0); w.Add((byte)fighters.Length);
        foreach (var seat in fighters)
        {
            Wire.PutU16(w, (ushort)seat.Player.Selected.Id);
            Wire.PutU32(w, 0); w.Add(0); Wire.PutU32(w, 0); Wire.PutU32(w, 0);
            Wire.PutU32(w, 0); Wire.PutU32(w, seat.Kills);
        }
        Wire.PutU16(w, 0); Wire.PutU16(w, ushort.MaxValue); Wire.PutU32(w, 0);
        w.Add(winner == 255 ? (byte)1 : (byte)0); w.Add(0); Wire.PutU32(w, 0); w.Add(0);
        return w.ToArray();
    }

    // 自由頻道回真實房列表, 排位頻道回空列表(練習/AI房不進列表)。
    internal byte[] DuelRoomListPacketFor(GameSession s)
    {
        if (!FreeDuelChannel(s)) return new byte[2];
        return FreeDuelRoomsPacket(_freeDuelRooms.Values.OrderBy(r => r.Id));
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

    // 自由大廳觀眾: 自由頻道town10在線, 不含練習/AI房內的人。
    private GameSession[] FreeDuelViewers() => _online.Values
        .Where(p => FreeDuelChannel(p) && p.Phase == "Town" && p.Town == 10
            && CurrentPlayer(p) && p.Selected != null
            && (p.DuelPracticeRoom == 0 || _freeDuelRooms.ContainsKey(p.DuelPracticeRoom)))
        .ToArray();

    private async Task PublishFreeDuelAsync(ushort op, byte[] body, string what)
    {
        foreach (var peer in FreeDuelViewers())
            await SendToSessionAsync(peer, 0, op, body, what);
    }

    private async Task NoticeFreeDuelAsync(FreeDuelRoom room, ushort op, byte[] body, string what)
    {
        foreach (var peer in room.Players)
            await SendToSessionAsync(peer, 0, op, body, what);
    }

    // 進出房間場景標記: 進房area254, 退房回原area並給本人N24。
    private async Task ShowFreeDuelAreaAsync(GameSession s, bool inside)
    {
        byte area = inside ? (byte)254 : (byte)s.Area;
        byte[] packet = Packets.UserArea((uint)s.Selected.Id, s.Town, area, s.X, s.Y, s.Dir);
        foreach (var peer in FreeDuelViewers())
            await SendToSessionAsync(peer, 0, 23, packet, inside ? "duel-free-area254-23" : "duel-free-area23");
        if (!inside)
            await SendToSessionAsync(s, 0, 24,
                Packets.AreaUsersSelf(s.Town, s.Area, (uint)s.Selected.Id, s.X, s.Y, s.Dir),
                "duel-free-areausers24");
    }

    // 房內互發N11端點(不發N26隊長槽): 對方endpoint+Peer identity+體力100。
    private async Task SendFreeDuelRoutesAsync(FreeDuelRoom room)
    {
        var players = room.Players;
        if (players.Length < 2) return;
        foreach (var target in players)
        {
            var rows = players.Where(p => p != target && p.UdpEndpoint != null
                    && p.UdpEndpoint.PortWord != 0 && p.Peer != 0)
                .Select(p => ((ushort)p.Selected.Id, p.UdpEndpoint, (uint)p.Peer, (byte)100))
                .ToList();
            if (rows.Count == 0) continue;
            NoteRelayWindow(target);
            await SendToSessionAsync(target, 0, 11, PartyUdp.BuildPeers11(rows), "duel-free-peers11");
        }
    }

    internal GameSession[] FreeDuelMembersOf(GameSession s) =>
        _freeDuelRooms.TryGetValue(s.DuelPracticeRoom, out var room)
        && room.Members.Any(x => x.Player == s) ? room.Players : Array.Empty<GameSession>();

    internal bool SameFreeDuelRoom(GameSession a, GameSession b) =>
        a.DuelPracticeRoom != 0 && a.DuelPracticeRoom == b.DuelPracticeRoom
        && _freeDuelRooms.TryGetValue(a.DuelPracticeRoom, out var room)
        && room.Members.Any(x => x.Player == a) && room.Members.Any(x => x.Player == b);

    internal int FreeDuelSeatOf(GameSession s) =>
        _freeDuelRooms.TryGetValue(s.DuelPracticeRoom, out var room)
            ? room.Members.FirstOrDefault(x => x.Player == s)?.Slot ?? -1 : -1;

    private async Task HandleDuelPracticeCreateAsync(Stream stream, GameSession s, byte[] body)
    {
        bool parsed = ParseDuelCreateFull(body, out var req);
        byte kind = parsed ? (req.Kind == 0 ? DuelFreeKind : req.Kind) : (byte)0;
        byte difficulty = parsed ? req.Difficulty : (byte)0;
        bool ok = parsed && DuelChannel(s) && s.Selected != null && s.Account == s.Selected.AccountId
            && s.Phase == "Town" && s.Town == 10 && s.Selected.Level >= 50
            && (kind != DuelFreeKind || FreeDuelChannel(s));
        _log.Write($"DIAG duel-room-create char={s.Selected?.Id} port={s.GamePort} kind={kind} diff={difficulty} preset={req?.Preset} map={req?.Map} body={Convert.ToHexString(body)} ok={ok}");
        if (!ok)
        {
            await SendAsync(stream, s, 1, 50, new byte[] { 0, 19, 0 }, "duel-room-reject50");
            return;
        }
        // 客戶端拖動快捷欄只改目前頁的暫存, 進房重建角色時改用 N19 那一份;
        // 大廳只在進場時送過一次, 不補就會退回拖動之前的按鍵。
        await SendSkillSnapshotAsync(stream, s, "duel-room-skills19");
        s.DuelRoomSkillsPending = kind != DuelFreeKind;
        if (kind == DuelFreeKind)
        {
            await CreateFreeDuelRoomAsync(stream, s, req);
            return;
        }
        byte mode = DuelRoomModeFor(kind, 0);
        await SendAsync(stream, s, 1, 50, new byte[] { 1 }, "duel-room-ack50");
        if (s.DuelPracticeRoom != 0 && s.DuelRoomMode == mode && s.DuelRoomDifficulty == difficulty
            && !_freeDuelRooms.ContainsKey(s.DuelPracticeRoom)
            && (kind != 3 || s.DuelArcadeWins > 0 && !s.DuelArcadeCleared))
        {
            // 同房重發建房: 重下發房間包讓客戶端重進, 不重置回合進度。
            await SendAsync(stream, s, 0, 41,
                DuelRoomPacket(s.DuelPracticeRoom, (ushort)s.Selected.Id, mode),
                "duel-room-replay41");
            return;
        }
        ushort oldRoom = s.DuelPracticeRoom; byte oldMode = s.DuelRoomMode;
        if (oldRoom != 0 && _freeDuelRooms.TryGetValue(oldRoom, out var oldFree))
            await LeaveFreeDuelRoomAsync(s, oldFree, returning: true);
        ushort room = AllocateDuelRoomId(s);
        s.DuelPracticeRoom = room; s.DuelRoomMode = mode; s.DuelRoomDifficulty = difficulty;
        s.DuelLastRoomId = room;
        s.DuelArcadeWins = 0; s.DuelArcadeTotal = 0; s.DuelArcadeRound = 0; s.DuelArcadeCleared = false;
        await SendAsync(stream, s, 0, 41,
            DuelRoomPacket(room, (ushort)s.Selected.Id, mode), "duel-room41");
        // 換房先下新房再刪舊房(110cn序), 避免客戶端當前房指針被清。
        if (oldRoom != 0 && !_freeDuelRooms.ContainsKey(oldRoom))
            await SendAsync(stream, s, 0, 42,
                DuelRoomStatePacket(oldRoom, oldMode, 0), "duel-room-replace42");
    }

    // 自由房建房(dof序): ACK50[1] -> N41單房推給全部觀眾 -> N23 area254。
    private async Task CreateFreeDuelRoomAsync(Stream stream, GameSession s, DuelCreateRequest req)
    {
        if (InFreeDuelRoom(s) || _freeDuelRooms.Count >= 128)
        {
            await SendAsync(stream, s, 1, 50, new byte[] { 0, 19, 0 }, "duel-free-create-reject50");
            return;
        }
        if (s.DuelPracticeRoom != 0 && _freeDuelRooms.TryGetValue(s.DuelPracticeRoom, out var stale))
            await LeaveFreeDuelRoomAsync(s, stale, returning: true);
        ushort id;
        lock (_freeDuelRooms)
        {
            do
            {
                _nextFreeDuelRoom = _nextFreeDuelRoom >= 1128 ? 1001 : _nextFreeDuelRoom + 1;
                id = (ushort)_nextFreeDuelRoom;
            } while (_freeDuelRooms.ContainsKey(id));
        }
        var room = new FreeDuelRoom
        {
            Id = id, Preset = req.Preset, Title = req.Title,
            Map = req.Map, Password = req.Password, Owner = 0, Mode = 2,
        };
        room.Seats[0].Player = s;
        room.Seats[0].Team = 1;
        _freeDuelRooms[id] = room;
        s.DuelPracticeRoom = id; s.DuelRoomMode = room.Mode; s.DuelRoomDifficulty = 0;
        s.DuelLastRoomId = id;
        await SendAsync(stream, s, 1, 50, new byte[] { 1 }, "duel-free-ack50");
        await PublishFreeDuelAsync(41, FreeDuelRoomsPacket(new[] { room }), "duel-free-room41");
        await ShowFreeDuelAreaAsync(s, inside: true);
        _log.Write($"DIAG duel-free-created char={s.Selected.Id} room={id} preset={req.Preset} map={req.Map} locked={req.Password.Length > 0}");
    }

    // C51加入自由房: 房號U16 + passwordFlag + [password Block]。
    // dof序: 互發actor投影 -> N11端點 -> ACK51 17字節 -> N43座位
    // -> N23 area254。不發N41(列表已有此房)、不發N26。
    private async Task HandleDuelFreeJoinAsync(Stream stream, GameSession s, byte[] body)
    {
        ushort roomId = body.Length >= 2 ? BitConverter.ToUInt16(body, 0) : (ushort)0;
        byte[] password = Array.Empty<byte>();
        bool shape = body.Length >= 3;
        if (shape && body[2] == 1)
        {
            int at = 3;
            shape = ReadBlock(body, ref at, 8, out password) && at == body.Length && password.Length > 0;
        }
        else if (shape && body[2] == 0) shape = body.Length == 3;
        else shape = false;
        _log.Write($"DIAG duel-free-join char={s.Selected?.Id} room={roomId} body={Convert.ToHexString(body)}");
        FreeDuelRoom room = null;
        FreeDuelSeat empty = null;
        bool ok = shape && FreeDuelChannel(s) && s.Selected != null
            && s.Account == s.Selected.AccountId && s.Phase == "Town" && s.Town == 10
            && s.Selected.Level >= 50 && !InFreeDuelRoom(s)
            && _freeDuelRooms.TryGetValue(roomId, out room)
            && room.Phase == FreeDuelPhase.Waiting
            && (empty = room.Seats.FirstOrDefault(x => x.Team == 255)) != null;
        if (!ok)
        {
            await SendAsync(stream, s, 1, 51, new byte[] { 0, 19, 0 }, "duel-free-join-reject51");
            return;
        }
        if (!password.AsSpan().SequenceEqual(room.Password))
        {
            await SendAsync(stream, s, 1, 51, new byte[] { 0, 20, 0 }, "duel-free-join-password51");
            return;
        }
        await SendSkillSnapshotAsync(stream, s, "duel-join-skills19");
        var members = room.Players.Append(s).ToArray();
        empty.Team = room.Mode == 1 ? (byte)0
            : room.Members.Count(x => x.Team == 1) > room.Members.Count(x => x.Team == 2)
                ? (byte)2 : (byte)1;
        empty.Player = s;
        s.DuelPracticeRoom = room.Id; s.DuelRoomMode = room.Mode; s.DuelRoomDifficulty = 0;
        s.DuelLastRoomId = room.Id;
        foreach (var other in members.Where(p => p != s))
        {
            await SendTownPeerInfoAsync(s, other);
            await SendToSessionAsync(s, 0, 3, FreeDuelUserState(other), "duel-free-state3");
            await SendTownPeerInfoAsync(other, s);
            await SendToSessionAsync(other, 0, 3, FreeDuelUserState(s), "duel-free-state3");
        }
        await SendFreeDuelRoutesAsync(room);
        await SendAsync(stream, s, 1, 51, FreeDuelJoinedPacket(room), "duel-free-join-ack51");
        await PublishFreeDuelAsync(43, FreeDuelSeatsPacket(room, empty.Slot), "duel-free-seat43");
        await ShowFreeDuelAreaAsync(s, inside: true);
        _log.Write($"DIAG duel-free-joined char={s.Selected.Id} room={room.Id} seat={empty.Slot} team={empty.Team}");
    }

    private static byte[] FreeDuelUserState(GameSession s)
    {
        var w = new List<byte> { 1 };
        Wire.PutU16(w, (ushort)s.Selected.Id); w.Add(0);
        return w.ToArray();
    }

    private bool InFreeDuelRoom(GameSession s) =>
        s.DuelPracticeRoom != 0 && _freeDuelRooms.TryGetValue(s.DuelPracticeRoom, out var room)
        && room.Members.Any(x => x.Player == s);

    private async Task ResetFreeDuelReadyAsync(FreeDuelRoom room)
    {
        foreach (var seat in room.Members.Where(x => x.Ready).ToArray())
        {
            seat.Ready = false;
            await NoticeFreeDuelAsync(room, 44, new[] { seat.Slot, (byte)0 }, "duel-free-ready44");
        }
    }

    private async Task CheckFreeDuelWinnerAsync(FreeDuelRoom room)
    {
        var alive = room.Members.Where(x => x.Alive).ToArray();
        if (alive.Length > 1 && (room.Mode == 1 || alive.Any(x => x.Team != alive[0].Team))) return;
        room.Winner = alive.FirstOrDefault()?.Slot ?? (byte)255;
        await NextFreeDuelPhaseAsync(room);
    }

    // 階段推進: Fighting->N49上報(5秒)->N47戰果(10秒)->回等待N42。
    // 超時由心跳驅動(FreeDuelHeartbeatAsync), 全員上報也可提前。
    private async Task NextFreeDuelPhaseAsync(FreeDuelRoom room)
    {
        foreach (var seat in room.Members) seat.Reported = false;
        switch (room.Phase)
        {
            case FreeDuelPhase.Fighting:
                room.Phase = FreeDuelPhase.Reports;
                room.Deadline = Environment.TickCount64 + 5000;
                await NoticeFreeDuelAsync(room, 49, Array.Empty<byte>(), "duel-free-reports49");
                break;
            case FreeDuelPhase.Reports:
                room.Phase = FreeDuelPhase.Results;
                room.Deadline = Environment.TickCount64 + 10000;
                await NoticeFreeDuelAsync(room, 47, FreeDuelResultsPacket(room), "duel-free-results47");
                break;
            case FreeDuelPhase.Results:
                room.Phase = FreeDuelPhase.Waiting;
                await ResetFreeDuelReadyAsync(room);
                await PublishFreeDuelAsync(42, FreeDuelChangedPacket(room), "duel-free-changed42");
                break;
        }
    }

    internal async Task FreeDuelHeartbeatAsync(GameSession s)
    {
        if (!_freeDuelRooms.TryGetValue(s.DuelPracticeRoom, out var room)) return;
        if (room.Phase != FreeDuelPhase.Waiting && Environment.TickCount64 >= room.Deadline)
            await NextFreeDuelPhaseAsync(room);
    }

    // 自由房內操作: C52換座/離房, C53準備/開始, C54模式, C59地圖,
    // C55死亡上報, C56結束, C58戰報上報, C57戰果確認。
    private async Task HandleDuelFreeRoomOpAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        if (!_freeDuelRooms.TryGetValue(s.DuelPracticeRoom, out var room)
            || room.Members.FirstOrDefault(x => x.Player == s) is not { } seat)
            return;
        bool owner = room.Owner == seat.Slot;
        _log.Write($"DIAG duel-free-room-op char={s.Selected?.Id} op={op} room={room.Id} seat={seat.Slot} owner={owner} phase={room.Phase} body={Convert.ToHexString(body)}");
        async Task Reject(ushort reason = 19)
        {
            if (op is 50 or 51 or 53)
                await SendAsync(stream, s, 1, op,
                    new[] { (byte)0, (byte)reason, (byte)(reason >> 8) }, "duel-free-op-reject");
        }
        switch (op)
        {
            case 52 when body.Length == 2 && body[0] == seat.Slot && body[1] == 254:
                await LeaveFreeDuelRoomAsync(s, room, returning: true);
                break;
            case 52 when body.Length == 2 && room.Phase == FreeDuelPhase.Waiting && body[0] < 4:
            {
                var target = room.Seats[body[0]];
                if (target == seat && room.Mode == 2 && body[1] is 1 or 2)
                {
                    target.Team = body[1];
                    await ResetFreeDuelReadyAsync(room);
                }
                else if (owner && target != seat && body[1] is 254 or 255)
                {
                    if (target.Player != null)
                    {
                        if (body[1] == 254) await LeaveFreeDuelRoomAsync(target.Player, room, returning: true);
                        break;
                    }
                    target.Team = body[1];
                }
                else break;
                await PublishFreeDuelAsync(43, FreeDuelSeatsPacket(room, target.Slot), "duel-free-seat43");
                break;
            }
            case 54 when body.Length == 1 && owner && room.Phase == FreeDuelPhase.Waiting
                && body[0] is 1 or 2 && room.Mode != body[0]:
            {
                room.Mode = body[0];
                byte team = 1;
                foreach (var member in room.Members)
                {
                    member.Team = room.Mode == 1 ? (byte)0 : team;
                    team = (byte)(3 - team);
                }
                s.DuelRoomMode = room.Mode;
                await ResetFreeDuelReadyAsync(room);
                await PublishFreeDuelAsync(43,
                    FreeDuelSeatsPacket(room, 0, 1, 2, 3, 4, 5, 6, 7), "duel-free-seats43");
                await PublishFreeDuelAsync(42, FreeDuelChangedPacket(room), "duel-free-changed42");
                break;
            }
            case 59 when body.Length == 2 && owner && room.Phase == FreeDuelPhase.Waiting:
            {
                ushort map = BitConverter.ToUInt16(body, 0);
                if (map > 7 && map != ushort.MaxValue) break;
                room.Map = map == ushort.MaxValue ? (ushort)0 : map;
                await ResetFreeDuelReadyAsync(room);
                await PublishFreeDuelAsync(42, FreeDuelChangedPacket(room), "duel-free-changed42");
                break;
            }
            case 53 when body.Length == 1 && room.Phase == FreeDuelPhase.Waiting && body[0] <= 1:
            {
                if (!owner)
                {
                    seat.Ready = body[0] == 1;
                    await NoticeFreeDuelAsync(room, 44, new[] { seat.Slot, body[0] }, "duel-free-ready44");
                    break;
                }
                if (body[0] == 0) break;
                if (room.Members.Count() < 2
                    || room.Members.Any(x => x != seat && (!x.Ready || !CurrentPlayer(x.Player)))
                    || room.Mode == 2 && room.Members.Count(x => x.Team == 1)
                        != room.Members.Count(x => x.Team == 2))
                {
                    await Reject(14);
                    break;
                }
                room.Phase = FreeDuelPhase.Fighting;
                room.Deadline = Environment.TickCount64 + 300000;
                room.Winner = 255;
                seat.Ready = true;
                foreach (var member in room.Members)
                {
                    member.Alive = true; member.Reported = false; member.Kills = 0;
                }
                await SendFreeDuelRoutesAsync(room);
                await NoticeFreeDuelAsync(room, 44, new[] { seat.Slot, (byte)1 }, "duel-free-ready44");
                byte map = room.Map == 0 ? (byte)Random.Shared.Next(1, 8) : (byte)room.Map;
                await NoticeFreeDuelAsync(room, 45, new[] { map, room.Mode }, "duel-free-start45");
                await PublishFreeDuelAsync(42, FreeDuelChangedPacket(room), "duel-free-changed42");
                _log.Write($"DIAG duel-free-started room={room.Id} map={map} mode={room.Mode} players={room.Members.Count()}");
                break;
            }
            case 55 when body.Length is 12 or 26 && room.Phase == FreeDuelPhase.Fighting
                && seat.Alive && BitConverter.ToUInt16(body, 0) == (ushort)s.Selected.Id:
            {
                ushort killerId = BitConverter.ToUInt16(body, 2);
                var killer = room.Members.FirstOrDefault(x => x != seat
                    && (ushort)x.Player.Selected.Id == killerId
                    && (room.Mode == 1 || x.Team != seat.Team));
                if (killer == null && killerId != ushort.MaxValue) break;
                if (killer != null) killer.Kills++;
                seat.Alive = false;
                await NoticeFreeDuelAsync(room, 46,
                    new[] { seat.Slot, killer?.Slot ?? (byte)255 }, "duel-free-death46");
                await CheckFreeDuelWinnerAsync(room);
                break;
            }
            case 56 when body.Length == 32 && room.Phase == FreeDuelPhase.Fighting:
                await NextFreeDuelPhaseAsync(room);
                break;
            case 58 when body.Length == 78 && room.Phase == FreeDuelPhase.Reports:
            case 57 when body.Length == 0 && room.Phase == FreeDuelPhase.Results:
                seat.Reported = true;
                if (room.Members.All(x => x.Reported)) await NextFreeDuelPhaseAsync(room);
                break;
            default:
                await Reject();
                break;
        }
    }

    // 離開自由房(dof序): 非等待階段先N42 state1給本人, N23回原area
    // +N24, 戰鬥中N46死亡通知, N43清座位, 房空N42 state0刪房,
    // 否則重置準備+N42變更+N11端點, 戰鬥中重判勝負。
    // 房主離開不解散, 下一位接房主。
    private async Task LeaveFreeDuelRoomAsync(GameSession s, FreeDuelRoom room, bool returning)
    {
        var seat = room.Members.FirstOrDefault(x => x.Player == s);
        if (seat == null) return;
        s.DuelPracticeRoom = 0; s.DuelRoomMode = 0; s.DuelRoomDifficulty = 0;
        var remaining = room.Players.Where(p => p != s).ToArray();
        bool fighting = room.Phase == FreeDuelPhase.Fighting;
        if (returning && CurrentPlayer(s))
        {
            if (room.Phase != FreeDuelPhase.Waiting)
                await SendToSessionAsync(s, 0, 42,
                    FreeDuelChangedPacket(room, state: 1), "duel-free-wait42");
            await ShowFreeDuelAreaAsync(s, inside: false);
        }
        if (fighting && seat.Alive && remaining.Length > 0)
        {
            foreach (var peer in remaining)
                await SendToSessionAsync(peer, 0, 46,
                    new[] { seat.Slot, (byte)255 }, "duel-free-death46");
        }
        byte slot = seat.Slot;
        room.Seats[slot] = new FreeDuelSeat
        {
            Slot = slot, Team = slot < 4 ? (byte)255 : (byte)254,
        };
        if (room.Winner == slot) room.Winner = 255;
        if (room.Owner == slot && remaining.Length > 0)
            room.Owner = room.Members.First().Slot;
        await PublishFreeDuelAsync(43, FreeDuelSeatsPacket(room, slot), "duel-free-seatclear43");
        if (remaining.Length == 0)
        {
            _freeDuelRooms.TryRemove(room.Id, out _);
            await PublishFreeDuelAsync(42, FreeDuelChangedPacket(room, state: 0), "duel-free-remove42");
            return;
        }
        if (room.Phase == FreeDuelPhase.Waiting) await ResetFreeDuelReadyAsync(room);
        await PublishFreeDuelAsync(42, FreeDuelChangedPacket(room), "duel-free-changed42");
        await SendFreeDuelRoutesAsync(room);
        if (fighting) await CheckFreeDuelWinnerAsync(room);
        else if (room.Phase != FreeDuelPhase.Waiting && room.Members.All(x => x.Reported))
            await NextFreeDuelPhaseAsync(room);
    }

    // 斷線/換頻道時清自由房座位, 避免列表留死房。
    internal void CleanupFreeDuelRoomOnDisconnect(GameSession s)
    {
        if (s.DuelPracticeRoom == 0
            || !_freeDuelRooms.TryGetValue(s.DuelPracticeRoom, out var room)
            || room.Members.All(x => x.Player != s)) return;
        _ = Task.Run(async () =>
        {
            try { await LeaveFreeDuelRoomAsync(s, room, returning: false); }
            catch (Exception ex) { _log.Write($"DIAG duel-free-cleanup failed: {ex.Message}"); }
        });
        s.DuelPracticeRoom = 0; s.DuelRoomMode = 0; s.DuelRoomDifficulty = 0;
    }

    private async Task HandleDuelPracticeLeaveAsync(Stream stream, GameSession s, byte[] body)
    {
        _log.Write($"DIAG duel-room-leave char={s.Selected?.Id} body={Convert.ToHexString(body)} room={s.DuelPracticeRoom} mode={s.DuelRoomMode}");
        if (s.DuelPracticeRoom == 0 || s.Selected == null) return;
        ushort room = s.DuelPracticeRoom; byte mode = s.DuelRoomMode;
        if (_freeDuelRooms.TryGetValue(room, out var freeRoom)
            && freeRoom.Members.Any(x => x.Player == s))
        {
            await LeaveFreeDuelRoomAsync(s, freeRoom, returning: true);
            return;
        }
        int seatIndex = 0;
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
        s.DuelRoomSkillsPending = false;
        await SendSkillSnapshotAsync(stream, s, "duel-room-leave-skills19");
    }

    // 練習/AI 房場景載入後客戶端送 C943(無ACK), 此時角色已重建完, 再補一次 PK 頁。
    private async Task RestoreDuelRoomSkillsAsync(Stream stream, GameSession s)
    {
        if (!s.DuelRoomSkillsPending) return;
        s.DuelRoomSkillsPending = false;
        if (s.DuelPracticeRoom == 0 || !DuelChannel(s) || !CurrentPlayer(s)) return;
        await SendSkillSnapshotAsync(stream, s, "duel-room-ready-skills19");
        _log.Write($"DIAG duel-room-skills char={s.Selected?.Id} room={s.DuelPracticeRoom} mode={s.DuelRoomMode}");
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
        Assert(ParseDuelCreateFull(new byte[] { 9, 1, 0, 0, 0, 0 }, out var mapReq)
            && mapReq.Preset == 9 && mapReq.Map == 1, "free-preset9-map1");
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
        // dof向量: 自訂房名+密碼建房
        var vector = new byte[] { 0, 5,0,0,0, (byte)'A',(byte)'r',(byte)'e',(byte)'n',(byte)'a',
            1,0, 1, 4,0,0,0, (byte)'1',(byte)'2',(byte)'3',(byte)'4', 0,0 };
        Assert(ParseDuelCreateFull(vector, out var vreq) && vreq.Kind == 0 && vreq.Map == 1
            && vreq.Title.Length == 5 && vreq.Password.Length == 4, "free-vector-create");
        Assert(!ParseDuelCreateFull(vector[..^1], out _), "free-vector-truncated");
        // 自由房預設mode2組隊戰, 首字節preset原樣回填N41
        Assert(DuelRoomModeFor(DuelFreeKind, 9) == 2, "free-room-mode2");
        Assert(DuelRoomModeFor(1, 0) == DuelPracticeMode && DuelRoomModeFor(3, 0) == DuelArcadeMode, "practice-arcade-mode");
        // N41單房包: 計數1 + 41字節行, mode/地圖/座位字段位置
        byte[] packet = DuelRoomPacket(4242, 7, DuelPracticeMode);
        Assert(packet.Length == 43, "room-packet-length");
        Assert(BitConverter.ToUInt16(packet, 0) == 1, "room-count");
        Assert(BitConverter.ToUInt16(packet, 2) == 4242, "room-id");
        Assert(BitConverter.ToUInt16(packet, 11) == DuelPracticeMap, "room-map");
        Assert(packet[13] == DuelPracticeMode, "room-mode");
        Assert(packet[14] == 1 && BitConverter.ToUInt16(packet, 15) == 7, "room-seat0");
        Assert(packet[17] == 255 && BitConverter.ToUInt16(packet, 18) == ushort.MaxValue, "room-seat1-empty");
        // 多座位行
        byte[] row = DuelRoomRow(5, 1, new ushort[] { 7, 8 });
        Assert(row.Length == 41 && row[11] == 1 && row[15] == 1 && BitConverter.ToUInt16(row, 16) == 8, "room-row-seats");
        // 自由房N41行: preset9無title, state1/owner0/map0/mode2,
        // 座位0隊伍1, 1-3空255, 4-7觀戰254, 無鎖
        var freeRoom = new FreeDuelRoom { Id = 1001, Preset = 9, Map = 0, Owner = 0, Mode = 2 };
        byte[] freeRow = FreeDuelRoomRow(freeRoom);
        Assert(freeRow.Length == 37 && BitConverter.ToUInt16(freeRow, 0) == 1001
            && freeRow[2] == 9 && freeRow[3] == 1 && freeRow[4] == 0
            && BitConverter.ToUInt16(freeRow, 5) == 0 && freeRow[7] == 2, "free-row-head");
        Assert(freeRow[8] == 255 && freeRow[11] == 255 && freeRow[20] == 254
            && freeRow[32] == 0, "free-row-seats");
        // ACK51 17字節, N42 11字節, N43座位行
        Assert(FreeDuelJoinedPacket(freeRoom).Length == 17
            && FreeDuelJoinedPacket(freeRoom)[0] == 1
            && FreeDuelJoinedPacket(freeRoom)[2] == 100, "free-joined51");
        Assert(FreeDuelChangedPacket(freeRoom).Length == 11
            && FreeDuelChangedPacket(freeRoom)[2] == 1, "free-changed42");
        Assert(FreeDuelSeatsPacket(freeRoom, 1).Length == 8, "free-seats43");
        // 練習場(修煉場5000)撤退不虛弱, 普通副本仍虛弱
        Assert(IsPracticeDungeon(5000) && !RetreatDungeonWeakens(5000), "practice-no-weaken");
        Assert(RetreatDungeonWeakens(5), "normal-dungeon-weakens");
        Assert(!RetreatDungeonWeakens(0), "no-dungeon-no-weaken");
        // 4743 已接未會面觸發引導; 已會面/未接不觸發
        var meetRow=new CharRow(1,"selftest",0,"selftest",35,0,
            "{\"accepted_quests\":[4743],\"completed_quests\":[]}");
        Assert(PendingLessonMeet(meetRow)==4743, "meet-4743-pending");
        Assert(LessonMeetHint(4743).Contains("鹰吉请教") && LessonMeetHint(4743).Contains("决斗请教")
            && LessonMeetHint(4743).Contains("不会显示"), "meet-4743-hint");
        // 繁簡等價; 會面地點=廣場全區/決鬥大廳, 其他城鎮/副本不認
        Assert(NormalizeLessonPhrase("決鬥請教")=="决斗请教", "meet-trad-duel");
        Assert(NormalizeLessonPhrase("鷹吉請教")=="鹰吉请教", "meet-trad-yingji");
        Assert(NormalizeLessonPhrase("修煉請教")=="修炼请教" && NormalizeLessonPhrase("進階請教")=="进阶请教", "meet-trad-chain");
        Assert(LessonMeetPlace(false,39,0,"Town"), "meet-place-plaza");
        Assert(LessonMeetPlace(true,10,0,"Town"), "meet-place-duel-hall");
        Assert(!LessonMeetPlace(false,10,0,"Town"), "meet-place-town10-nonduel");
        Assert(!LessonMeetPlace(true,39,1,"Town") && !LessonMeetPlace(true,10,0,"Dungeon"), "meet-place-reject");
        // 請教優先已接會面任務(已接4743、前置未全完成也不誤選4740)
        var skipRow=new CharRow(1,"selftest",0,"selftest",100,0,
            "{\"accepted_quests\":[4743],\"completed_quests\":[]}");
        Assert(PickLessonQuest(skipRow,4740,4745,"请教",new HashSet<uint>())==4743, "meet-pick-accepted");
        Assert(PickLessonQuest(skipRow,4740,4745,"接取",new HashSet<uint>())==4740, "meet-pick-accept-first");
        var chainRow=new CharRow(1,"selftest",0,"selftest",100,0,
            "{\"accepted_quests\":[2671,2675],\"completed_quests\":[2670]}");
        Assert(PickLessonQuest(chainRow,2670,2674,"请教",new HashSet<uint>{2670})==2671, "meet-pick-2671");
        Assert(PickLessonQuest(chainRow,2675,2678,"请教",new HashSet<uint>())==2675, "meet-pick-2675");
        // 同類會面任務目的地核對: 4740/4741/4743/2670/2671/2675 皆有會面定義
        Assert(LessonMeetQuests.All(q=>NpcQuests.Handles(q)), "meet-chain-handles");
        var metRow=new CharRow(1,"selftest",0,"selftest",35,0,
            "{\"accepted_quests\":[4743],\"completed_quests\":[],\"npc_quest_ready\":{\"4743\":true}}");
        Assert(PendingLessonMeet(metRow)==0, "meet-4743-done-no-hint");
        var noneRow=new CharRow(1,"selftest",0,"selftest",35,0,
            "{\"accepted_quests\":[],\"completed_quests\":[]}");
        Assert(PendingLessonMeet(noneRow)==0, "meet-none-no-hint");
        return "duel-selftest PASS";
    }
}
