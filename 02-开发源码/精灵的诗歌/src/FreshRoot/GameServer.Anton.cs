using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FreshRoot;

// Anton raid handlers (C2S 650-662, S2C noti 569-588) + the raid hooks into
// the generic dungeon flow (op15/op16 entry, op37 load, op46 clear,
// op42/72/132 return to town). Behavior mirrors S100's AntonProtocolHandler
// and AntonSessionHandler (serve100-decompile, protocol-behavior reference
// only), re-implemented in FreshRoot style. Single-player first: the raid
// object lives on the session (like OculusRun/EvildomRun); the shared
// cross-party raid is a later step. All times are Unix seconds.
public sealed partial class GameServer
{
    private static long AntonNow() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    // GBK/U32 string reader for raid packets (the game's raid-packet reader;
    // NOT Wire.ReadStr, which is U16 + UTF-8).
    private static string ReadAntonStr(byte[] b, ref int off)
    {
        uint len = Wire.ReadU32(b, ref off);
        if (len > b.Length - off) throw new InvalidDataException("Anton string overrun");
        string s = Encoding.GetEncoding(54936).GetString(b, off, (int)len);
        off += (int)len;
        return s;
    }

    private bool IsAntonChannel(GameSession s)
        => _table?.Endpoints.Any(e => e.Port == s.GamePort && e.Def.Type == 23 && e.Def.Group == 112) == true;

    private bool IsModernRaidChannel(GameSession s)
        => IsSpecialChannel(s, 115) || IsSpecialChannel(s, 114) || IsSpecialChannel(s, 113) || IsSpecialChannel(s, 109);

    private bool IsAnyRaidChannel(GameSession s)
        => IsAntonChannel(s) || IsModernRaidChannel(s);

    private string DefaultRaidTitle(GameSession s) =>
        IsSpecialChannel(s, 115) ? "超时空漩涡攻坚队" :
        IsSpecialChannel(s, 114) ? "普雷·伊希斯攻坚队" :
        IsSpecialChannel(s, 113) ? "希洛克攻坚队" :
        IsSpecialChannel(s, 109) ? "混沌之奥兹玛攻坚队" : "安徒恩攻坚队";

    private (AntonRaid, CharRow)[] ChannelRaidsFor(GameSession s)
        => _online.Values
            .Where(o => o.GamePort == s.GamePort && o.Anton != null && o.Selected != null && o.Anton.CharacterId==o.Selected.Id)
            .Select(o => (o.Anton!, o.Selected!))
            .ToArray();


    private CharRow[] RaidRoster(GameSession s) => RaidRoster(s, s.Anton);
    private CharRow[] RaidRoster(GameSession s, AntonRaid raid) =>
        raid == null ? Array.Empty<CharRow>() : _online.Values
            .Where(p => p.GamePort == s.GamePort && p.Anton == raid && CurrentPlayer(p))
            .Select(p => p.Selected).Where(row => row != null).DistinctBy(row => row.Id)
            .OrderBy(row => row.Id == raid.CharacterId ? 0 : 1)
            .ThenBy(row => RaidOrderIndex(raid, row.Id)).ThenBy(row => row.Id).ToArray();
    // 客户端在招募界面、开始攻坚后、重新取得队伍资料时都可能发来查询。
    // 只读本频道已公开的攻坚队，查不到时不创建临时队伍，也不退回其他团的资料。
    private async Task SendRaidInfoAsync(Stream stream, GameSession s, byte[] body)
    {
        byte part = body.Length > 0 ? body[0] : (byte)0;
        uint id = body.Length >= 5 ? BitConverter.ToUInt32(body, 1) : 0;
        (AntonRaid Raid, CharRow Row) item = default;
        CharRow[] members = Array.Empty<CharRow>();
        if (body.Length == 5 && part <= 2 && id != 0 && CurrentPlayer(s) && IsAnyRaidChannel(s))
        {
            item = ChannelRaidsFor(s).FirstOrDefault(entry => entry.Item1.Id == id);
            members = RaidRoster(s, item.Raid);
        }
        var reply = AntonPackets.Info(id, part, item.Raid, item.Row, members);
        await SendAsync(stream, s, 1, 1353, reply, reply[0] == 1 ? "raid-info1353" : "raid-info-missing1353");
    }

    private async Task SyncRecruitingRaidPartyAsync(GameSession leader) {
        if(leader.Anton==null||leader.Anton.State!=AntonState.Recruiting||!IsModernRaidChannel(leader))return;
        var members=leader.PartyId==0?new[]{leader}:SpecialMembers(leader);
        foreach(var peer in members){peer.Anton=leader.Anton;EnsureRaidSeat(peer);}
        foreach(var peer in members)await AntonProjectAsync(peer.Stream,peer,create:true);
    }

    private static void AntonRequire(GameSession s)
    {
        if (s.Selected == null || s.Anton == null)
            throw new InvalidOperationException("No Anton raid");
    }

    // Advance the shared raid clock exactly once, then project the result
    // to every member connection (each with its own wire state).
    private async Task AntonTickAsync(Stream stream, GameSession s)
    {
        AntonRaid raid = s.Anton;
        if (raid == null || IsModernRaidChannel(s)) return;
        bool changed;
        lock (raid.Gate) changed = raid.Tick(AntonNow(), Random.Shared);
        if (!changed) return;
        _log.Write($"DIAG anton-tick char={s.Selected?.Id} state={raid.State} phase={raid.Phase}");
        await BroadcastAntonAsync(raid, s.GamePort);
        await NotifyAntonResetAsync(raid, s.GamePort);
    }

    // 超時重開會移除進行中的副本，留在裡面的隊員要收到提示才知道該回去。
    private async Task NotifyAntonResetAsync(AntonRaid raid, int port)
    {
        if (raid.State == AntonState.Fighting)
            foreach (var peer in RaidSessionsFor(raid, port)
                         .Where(p => p.Phase == "Dungeon" && p.AntonVisitToken != Guid.Empty
                                     && raid.FindVisit(p.AntonVisitToken) == null
                                     && !raid.CompletedVisits.Contains(p.AntonVisitToken)))
            {
                peer.AntonVisitToken = Guid.Empty;
                var msg = new List<byte> { 0 };
                AntonPackets.PutStr(msg, "攻坚状态已变化，请返回等待区域。");
                await SendToSessionAsync(peer, 0, 575, msg.ToArray(), "anton-reset575");
            }
    }

    private async Task BroadcastAntonAsync(AntonRaid raid, int port, bool create = false)
    {
        foreach (var peer in RaidSessionsFor(raid, port))
            await AntonProjectAsync(peer.Stream, peer, create);
    }

    // Server clock: one 1s loop per raid (same pattern as RunFiendFieldAsync),
    // so timers/deadlines advance and push to all connections even when no
    // member is interacting. RaidDeadline.cs has no loop to reuse.
    private void EnsureAntonClock(AntonRaid raid, int port)
    {
        lock (raid.Gate)
        {
            if (raid.ClockRunning) return;
            raid.ClockRunning = true;
        }
        _ = Task.Run(async () =>
        {
            long emptySince = 0;
            try
            {
                while (true)
                {
                    await Task.Delay(1000);
                    var members = RaidSessionsFor(raid, port);
                    long now = AntonNow();
                    if (members.Length == 0)
                    {
                        if (emptySince == 0) emptySince = now;
                        else if (now - emptySince > AntonRaidCatalog.ReconnectSeconds + 30) return;
                    }
                    else emptySince = 0;
                    bool changed;
                    lock (raid.Gate) changed = raid.Tick(now, Random.Shared);
                    if (changed)
                    {
                        await BroadcastAntonAsync(raid, port);
                        await NotifyAntonResetAsync(raid, port);
                    }
                    if (raid.State is AntonState.Finished or AntonState.Failed)
                        return;
                    if (raid.State == AntonState.Recruiting && members.Length == 0) return;
                }
            }
            catch (Exception ex)
            {
                _log.Write($"DIAG anton-clock-stopped raid={raid.Id} {ex.GetType().Name}: {ex.Message}");
            }
            finally { lock (raid.Gate) raid.ClockRunning = false; }
        });
    }

    // Per-connection projection. Modern raids keep their original send
    // sequence byte for byte. Anton sends only what changed for THIS
    // connection: 578/574 on state change, 570 changed symbols + pulse
    // entries in order, 572 changed dungeon rows, 585 on ticket change,
    // 583/584 on timer change, 588/587 once per phase/member. A fresh
    // connection (create/reconnect) gets a full snapshot; pulse symbols
    // are never replayed (126/127 state symbols are restored).
    private async Task AntonProjectAsync(Stream stream, GameSession s, bool create = false)
    {
        AntonRaid raid = s.Anton;
        if (raid == null || s.Selected == null) return;
        long now = AntonNow();
        if (IsModernRaidChannel(s))
        {
            await SendAsync(stream, s, 0, 578, AntonPackets.Modify(raid, _online.TryGetValue(raid.CharacterId,out var raidLeader)?raidLeader.Selected:s.Selected, create ? 0 : 2, RaidRoster(s)), "anton-modify578");
            await SendAsync(stream, s, 0, 574, AntonPackets.State(raid), "anton-state574");
            await SendAsync(stream,s,0,585,ModernRaidEntryCosts(s),"raid-entry-costs585");
            if(raid.State==AntonState.Fighting){
                var (timer,remaining)=RaidTimerFor(s);
                if(timer!=null){
                    await SendAsync(stream,s,0,583,timer,"raid-project-timer583");
                    await SendAsync(stream,s,0,584,AntonPackets.Remaining(0,remaining),"raid-project-remain584");
                }
            }
            return; // 現代團符號/地下城狀態由各團看板 N571/N621 同步，不發安徒恩佔位 570/572。
        }
        var wire = s.AntonWire;
        await wire.Turn.WaitAsync();
        try { await ProjectAntonWireAsync(stream, s, raid, wire, create, now); }
        finally { wire.Turn.Release(); }
        EnsureAntonClock(raid, s.GamePort);
    }

    private async Task ProjectAntonWireAsync(Stream stream, GameSession s, AntonRaid raid,
        AntonWireState wire, bool create, long now)
    {
        (long Seq, int Key, int Value)[] pulses;
        KeyValuePair<int, int>[] symbols, dungeons;
        AntonTimer[] raidTimers;
        int infected;
        // 只在鎖內複製，送包在鎖外；時鐘同時推進時不會改到正在列舉的資料。
        lock (raid.Gate)
        {
            if (wire.RaidInstance != raid.Instance)
                wire.Reset(raid.Instance, raid.PulseSeq);
            pulses = raid.PulseLog.Where(p => p.Seq > wire.LastPulseSeq).ToArray();
            symbols = raid.Symbols.OrderBy(kv => kv.Key).ToArray();
            dungeons = raid.DungeonStates.OrderBy(kv => kv.Key).ToArray();
            raidTimers = raid.Timers.Where(t => t.Kind != 4).ToArray();
            infected = raid.GetSymbol(7) > 0 ? raid.GetSymbol(8) : 0;
        }
        bool full = create || !wire.Initialized;
        int charId = s.Selected.Id;
        if (full || wire.LastState != (int)raid.State || wire.LastPhase != raid.Phase)
        {
            await SendAsync(stream, s, 0, 578, AntonPackets.Modify(raid,
                _online.TryGetValue(raid.CharacterId, out var leader) ? leader.Selected : s.Selected,
                full ? 0 : 2, RaidRoster(s)), "anton-modify578");
            await SendAsync(stream, s, 0, 574, AntonPackets.State(raid), "anton-state574");
            wire.LastState = (int)raid.State;
            wire.LastPhase = raid.Phase;
        }
        // 570: pulse entries first (in sequence order), then changed symbols.
        var symbolEntries = new List<KeyValuePair<int, int>>();
        foreach (var pulse in pulses)
        {
            symbolEntries.Add(new(pulse.Key, pulse.Value));
            wire.LastPulseSeq = pulse.Seq;
            wire.SentSymbols[pulse.Key] = pulse.Value;
        }
        foreach (var kv in symbols)
        {
            if (AntonRaid.PulseSymbolKeys.Contains(kv.Key)) continue;
            if (full || !wire.SentSymbols.TryGetValue(kv.Key, out int sent) || sent != kv.Value)
            {
                symbolEntries.Add(kv);
                wire.SentSymbols[kv.Key] = kv.Value;
            }
        }
        if (symbolEntries.Count > 0)
            await SendAsync(stream, s, 0, 570, AntonPackets.Symbols(symbolEntries), "anton-symbols570");
        // 572: only changed dungeon rows (full snapshot on connect).
        var dungeonEntries = dungeons
            .Where(kv => full || !wire.SentDungeons.TryGetValue(kv.Key, out int sent) || sent != kv.Value)
            .ToArray();
        if (full || dungeonEntries.Length > 0 || wire.SentInfected != infected)
        {
            await SendAsync(stream, s, 0, 572, AntonPackets.Dungeons(dungeonEntries, infected), "anton-dungeons572");
            foreach (var kv in dungeonEntries) wire.SentDungeons[kv.Key] = kv.Value;
            wire.SentInfected = infected;
        }
        int ticketCount = CharStore.GetAntonTicketCount(s.Selected);
        bool ticketPaid = raid.TicketPaidMembers.Contains(charId);
        if (full || wire.LastTicketCount != ticketCount || wire.LastTicketPaid != ticketPaid)
        {
            await SendAsync(stream, s, 0, 585, AntonPackets.EntryCost(charId, ticketPaid, ticketCount), "anton-cost585");
            wire.LastTicketCount = ticketCount;
            wire.LastTicketPaid = ticketPaid;
        }
        if (raid.State is AntonState.Preparing or AntonState.Fighting or AntonState.Intermission)
        {
            var timers = new List<AntonTimer> { new(0, 0, raid.Deadline, "") };
            timers.AddRange(raidTimers);
            bool timerChanged = false;
            foreach (AntonTimer t in timers)
            {
                var key = (t.Kind, t.Dungeon);
                if (full || !wire.SentTimers.TryGetValue(key, out long due) || due != t.Due)
                {
                    await SendAsync(stream, s, 0, 583, AntonPackets.Timer(t, now), "anton-timer583");
                    wire.SentTimers[key] = t.Due;
                    timerChanged = true;
                }
            }
            foreach (var key in wire.SentTimers.Keys
                         .Where(k => !timers.Any(t => t.Kind == k.Kind && t.Dungeon == k.Dungeon)).ToArray())
                wire.SentTimers.Remove(key);
            if (full || timerChanged)
                await SendAsync(stream, s, 0, 584,
                    AntonPackets.Remaining(0, (int)Math.Max(0, raid.Deadline - now)), "anton-remain584");
        }
        if (raid.State == AntonState.Reward)
            await ProjectAntonRewardsAsync(stream, s, raid, wire);
        wire.Initialized = true;
    }

    // Reward block for this member only: 588 once per phase, then 587 for
    // types 0/1, and type 3 once the squad item was auto-granted. Sent only
    // after this member acknowledged the movie; a reconnect resends it so
    // an unclaimed reward can still be claimed exactly once.
    private async Task AntonProjectRewardsAsync(Stream stream, GameSession s)
    {
        AntonRaid raid = s.Anton;
        if (raid == null || s.Selected == null || raid.State != AntonState.Reward
            || !raid.MovieAcked.Contains(s.Selected.Id)) return;
        var wire = s.AntonWire;
        await wire.Turn.WaitAsync();
        try { await ProjectAntonRewardsAsync(stream, s, raid, wire); }
        finally { wire.Turn.Release(); }
    }

    private async Task ProjectAntonRewardsAsync(Stream stream, GameSession s, AntonRaid raid, AntonWireState wire)
    {
        if (!raid.MovieAcked.Contains(s.Selected.Id)) return;
        if (wire.ResultPhase != raid.Phase)
        {
            await SendAsync(stream, s, 0, 588, AntonPackets.Result(raid), "anton-result588");
            wire.ResultPhase = raid.Phase;
        }
        foreach (int type in new[] { 0, 1, 3 })
        {
            bool granted = raid.MemberRewards.TryGetValue(s.Selected.Id, out var got)
                           && got.ContainsKey(type);
            if (type == 3 && !granted) continue;
            int key = raid.Phase * 10 + type;
            // Resend when the grant state changed since last send.
            int stateKey = key * 2 + (granted ? 1 : 0);
            if (wire.RewardSent.Contains(stateKey)) continue;
            AntonLoot loot = granted ? got[type] : new AntonLoot(0, 0, 0);
            int card = raid.MemberSelectedCards.TryGetValue(s.Selected.Id, out var cards)
                       && cards.TryGetValue(type, out int c) ? c : 0;
            await SendAsync(stream, s, 0, 587,
                AntonPackets.Reward(type, s.Selected, loot, card), "anton-reward587");
            wire.RewardSent.Add(stateKey);
        }
    }

    private async Task AntonFailAsync(Stream stream, GameSession s, ushort op, int code, string why)
    {
        _log.Write($"DIAG anton-reject char={s.Selected?.Id} op={op} code={code} {why}");
        await SendAsync(stream, s, 1, op, Packets.Fail((byte)code), $"anton-reject{op}");
    }

    private async Task HandleAntonOpAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        if (s.Selected == null || s.Account == null) return;
        if (!IsAnyRaidChannel(s))
        {
            await AntonFailAsync(stream, s, op, 20, "not-raid-channel");
            return;
        }
        if(!IsModernRaidChannel(s))await AntonTickAsync(stream, s);
        long now = AntonNow();
        try
        {
            switch (op)
            {
                case 650: // RAID_ENTRY_COST_INFO: 1B stage<=1
                    if (body.Length < 1 || body[0] > 1) throw new InvalidDataException("Anton entry cost stage");
                    AntonRequire(s);
                    await SendAsync(stream, s, 1, 650, Packets.Ack(), "anton-ack650");
                    if (IsModernRaidChannel(s))
                        await SendAsync(stream,s,0,585,ModernRaidEntryCosts(s),"raid-entry-costs585");
                    else
                        await AntonProjectAsync(stream, s, create: true);
                    break;
                case 651: // RAID_MOVIE_SKIP: 1B stage<=1
                    if (body.Length < 1 || body[0] > 1) throw new InvalidDataException("Anton movie stage");
                    AntonRequire(s);
                    if(IsModernRaidChannel(s))
                    {
                        // 动画结束不重新抽奖励，也不推进安徒恩的状态机。
                        if(body.Length!=1 || !ModernFlipReady(s))throw new InvalidOperationException("Missing raid result");
                        await SendAsync(stream,s,1,651,Packets.Ack(),"raid-movie651");
                        break;
                    }
                    lock (s.Anton.Gate) s.Anton.MovieDone(s.Selected.Id);
                    await SendAsync(stream, s, 1, 651, Packets.Ack(), "anton-ack651");
                    await AntonProjectRewardsAsync(stream, s);
                    break;
                case 652: // SELECT_RAID_REWARD_CARD: 2B type<=1, card<=3
                    if(IsModernRaidChannel(s))
                    {
                        await SelectModernFlipAsync(stream,s,body);
                        break;
                    }
                    if (body.Length < 2 || body[0] > 1 || body[1] > 3) throw new InvalidDataException("Anton card");
                    await AntonSelectCardAsync(stream, s, body[0], body[1], now);
                    await SendAsync(stream, s, 1, 652, Packets.Ack(), "anton-ack652");
                    await AntonProjectRewardsAsync(stream, s);
                    if (s.Anton != null && s.Anton.RewardsCompleteFor(s.Selected.Id))
                        await SendAsync(stream, s, 0, 31, new byte[] { 1 }, "anton-enable-clear31");
                    if (s.Anton != null) await BroadcastAntonAsync(s.Anton, s.GamePort);
                    break;
                case 653: // RAID_DO_BEHAVIOR: U32+U16 (echoed as noti 569)
                    if (body.Length < 6) throw new InvalidDataException("Anton behavior");
                    if (s.Phase != "Dungeon" || s.AntonVisitToken == Guid.Empty || s.Anton == null
                        || s.Anton.FindVisit(s.AntonVisitToken) is not { } behaviorVisit
                        || !behaviorVisit.Members.Contains(s.Selected.Id))
                        throw new InvalidOperationException("Raid behavior outside owned dungeon");
                    await SendAsync(stream, s, 1, 653, Packets.Ack(), "anton-ack653");
                    foreach(var peer in RaidSessionsFor(s.Anton,s.GamePort))
                        await SendToSessionAsync(peer, 0, 569, body, "raid-behavior569");
                    break;
                case 654: // RAID_SET_SYMBOL: U32=110, U32 operand<=10000, U8 operation<=2
                    if (IsModernRaidChannel(s))
                    {
                        await ReceiveSoloRaidSymbolAsync(s,body);
                        break;
                    }
                    if (body.Length < 9) throw new InvalidDataException("Anton symbol");
                    if (BitConverter.ToUInt32(body, 0) != 110) throw new InvalidDataException("Anton symbol key");
                    if (s.Phase != "Dungeon" || s.AntonVisitToken == Guid.Empty || s.Anton == null
                        || s.Anton.FindVisit(s.AntonVisitToken) is not { } shieldVisit
                        || !shieldVisit.Members.Contains(s.Selected.Id))
                        throw new InvalidOperationException("Stale raid script event");
                    bool shieldApplied = false;
                    try
                    {
                        lock (s.Anton.Gate)
                            shieldApplied = s.Anton.ChangeBarrier(
                                (int)BitConverter.ToUInt32(body, 4), body[8], now,
                                s.AntonVisitToken, s.MapId, s.Selected.Id);
                    }
                    catch (InvalidOperationException ex)
                    {
                        _log.Write($"DIAG anton-shield-reject char={s.Selected.Id} {ex.Message}");
                    }
                    await SendAsync(stream, s, 1, 654, Packets.Ack(), "anton-ack654");
                    if (shieldApplied) await BroadcastAntonAsync(s.Anton, s.GamePort);
                    break;
                case 655: // RAID_MESSAGE: U8+text(<=255)+U8 (noti 575 = body minus last byte)
                    if (body.Length < 2) throw new InvalidDataException("Anton message");
                    if (s.Phase != "Dungeon" || s.AntonVisitToken == Guid.Empty)
                        throw new InvalidOperationException("Raid message outside dungeon");
                    await SendAsync(stream, s, 1, 655, Packets.Ack(), "anton-ack655");
                    foreach(var peer in s.Anton!=null?RaidSessionsFor(s.Anton,s.GamePort):new[]{s})
                        await SendToSessionAsync(peer, 0, 575, body.Take(body.Length - 1).ToArray(), "raid-message575");
                    break;
                case 656: // CREATE_RAID: U8(raidType)+U32 len+title+4B
                    if (s.Phase != "Town") throw new InvalidOperationException("Create raid outside town");
                    if (!IsModernRaidChannel(s) && s.Selected.Level < AntonRaidCatalog.MinimumLevel)
                        throw new InvalidOperationException("Anton raid requires level 85");
                    {
                        int off = 0;
                        if (body.Length < 5) throw new InvalidDataException("Anton create");
                        if (IsModernRaidChannel(s) && (s.SpecialRunKind != 0 || ActiveAdmission(s) != null))
                            throw new InvalidOperationException("Cannot recruit while a raid is running");
                        byte raidType = body[off++];
                        if(s.Anton==null&&_retainedRaidSeats.TryGetValue(s.Selected.Id,out var retained)&&retained.ExpiresAt>AntonNow())
                            throw new InvalidOperationException("Rejoin the retained raid first");
                        if(s.Anton!=null&&(s.Anton.CharacterId!=s.Selected.Id||s.Anton.State!=AntonState.Recruiting))throw new InvalidOperationException("Already in an active raid");
                        string title = ReadAntonStr(body, ref off);
                        // 02E2A9B3..02E2AA03 新版另送四个选项，保留旧版无尾段的入口。
                        if (body.Length - off is not (0 or 4)) throw new InvalidDataException("Invalid raid options");
                        if (string.IsNullOrWhiteSpace(title)) title = DefaultRaidTitle(s);
                        var raid = s.Anton ?? new AntonRaid
                        {
                            Id = ((uint)ChannelGroupId(s).Id << 24) | ((uint)ChannelGroupId(s).Group << 16) | ((uint)s.Selected.Id & 0xFFFFu),
                            RaidType = raidType,
                            CharacterId = s.Selected.Id,
                            Title = title,
                            ReturnTown = (int)s.Town,
                            ReturnArea = (int)s.Area,
                            ReturnX = s.X,
                            ReturnY = s.Y,
                        };
                        if (body.Length - off == 4 && body[off + 3] is >= 1 and <= 7)
                            raid.RecruitRoles = body[off + 3];
                        s.Anton = raid;
                        EnsureRaidSeat(s);
                        s.RaidWaiting=false;
                        s.AntonVisitToken = Guid.Empty;
                        _log.Write($"DIAG raid-create char={s.Selected.Id} port={s.GamePort} raidType={raidType} raid={raid.Id} title={title}");
                        var ack = new List<byte>();
                        Wire.PutU32(ack, raid.Id);
                        // ACK656 opens the raid UI immediately. Populate its directory and roster first.
                        var dir = AntonPackets.Directory(ChannelRaidsFor(s));
                        foreach (var peer in _online.Values.Where(o => o.GamePort == s.GamePort && o.Stream != null))
                            await SendToSessionAsync(peer, 0, 577, dir, "raid-list577");
                        await SyncRecruitingRaidPartyAsync(s);
                        await SendAsync(stream, s, 1, 656, Packets.Ack(ack.ToArray()), "anton-ack656");
                    }
                    break;
                case 657: // LEAVE_RAID: U16 charId（自己=退團，他人=團長踢人）
                    if (body.Length < 2)
                        throw new InvalidDataException("Leave raid actor");
                    if (s.Phase != "Town") throw new InvalidOperationException("Leave raid from waiting town");
                    await HandleRaidLeaveAsync(s, BitConverter.ToUInt16(body, 0));
                    break;
                case 658: // START_RAID: empty
                    if (body.Length != 0) throw new InvalidDataException("Start raid request");
                    if (s.Phase != "Town") throw new InvalidOperationException("Start raid from waiting town");
                    if (IsModernRaidChannel(s))
                    {
                        AntonRequire(s);
                        // 奥兹玛休整中团长按开始：立即进二阶段，不等300秒。
                        // 依据 ozma.etc 第20-21行休整时间；非团长、非休整仍拒绝。
                        if (IsSpecialChannel(s,109) && s.Ozma is {} ozmaRun &&
                            ozmaRun.Admission.Members.Length>1 && OzmaMember(s,ozmaRun))
                        {
                            if (s.Anton.CharacterId != s.Selected.Id)
                                throw new InvalidOperationException("Only the raid leader can start phase two");
                            bool wasBreak=ozmaRun.InBreak;
                            ozmaRun.Tick(DateTimeOffset.UtcNow);
                            if (ozmaRun.Finished || ozmaRun.Failed)
                                throw new InvalidOperationException("Ozma raid already finished");
                            if (wasBreak)
                            {
                                await RecallOzmaSquadsAsync(s,ozmaRun);
                                if (ozmaRun.InBreak) ozmaRun.BeginSecondPhase(DateTimeOffset.UtcNow);
                                await SendAsync(stream,s,1,658,Packets.Ack(),"ozma-second-ack658");
                                await MaybePublishOzmaSecondPhaseAsync(s,ozmaRun);
                                await PublishRaidDirectoryAsync(s.GamePort,s);
                                return;
                            }
                            if (ozmaRun.Phase==2)
                                await MaybePublishOzmaSecondPhaseAsync(s,ozmaRun);
                        }
                        if (s.Anton.CharacterId != s.Selected.Id || s.Anton.State != AntonState.Recruiting ||
                            s.SpecialRunKind != 0 || s.Sirocco != null || s.Ozma != null || s.Prey != null || s.CosmoFiend != null)
                            throw new InvalidOperationException("Raid start requires an idle recruiting leader");
                        await NormalizeRaidSquadsAsync(s);
                        bool started = IsSpecialChannel(s,113) ? await StartSiroccoRaidAsync(stream,s,body,658)
                            : IsSpecialChannel(s,109) ? await StartOzmaRaidAsync(stream,s,body,658)
                            : IsSpecialChannel(s,114) ? await StartPreyRaidAsync(stream,s,body,658)
                            : await StartCosmoFiendWarAsync(stream,s,body,658);
                        if(!started)await AntonFailAsync(stream,s,658,20,"missing raid entry ticket");
                        // 各团也会自己拒绝开始，返回 true 只说明它已经回过包。
                        // 失败码 20 没有专用提示，按实际条件另发一条说明。
                        if(s.Sirocco==null && s.Ozma==null && s.Prey==null && s.CosmoFiend==null)
                            await ActivityFeedbackAsync(stream,s,RaidStartExplanation(s));
                        else {
                            s.Anton.State=AntonState.Fighting;
                            s.Anton.Phase=RaidPhase(s);
                            s.Anton.SeatInfo=s.Ozma is {} ozma ? ozma.SeatFor : null;
                            foreach(var peer in RaidSessions(s))EnsureRaidSeat(peer);
                            foreach(var peer in RaidSessions(s))
                                await SendToSessionAsync(peer,0,578,AntonPackets.Modify(s.Anton,s.Selected,2),"raid-start-object578");
                            await BroadcastRaidProgressAsync(s);
                            await PublishRaidDirectoryAsync(s.GamePort,s);
                        }

                        return;
                    }
                    else
                    {
                        AntonRequire(s);
                        if (s.Anton.CharacterId != s.Selected.Id)
                            throw new InvalidOperationException("Only the raid leader can start");
                        await AntonPrepareAsync(stream, s, now);
                    }
                    await SendAsync(stream, s, 1, 658, Packets.Ack(), "anton-ack658");
                    await BroadcastAntonAsync(s.Anton, s.GamePort);
                    foreach (var peer in RaidSessionsFor(s.Anton, s.GamePort))
                        await SendToSessionAsync(peer, 0, 581, Array.Empty<byte>(), "anton-prepare581");
                    break;
                case 659: // SET_RAID_WAITING: 2B (<=1, ==0)
                    if (body.Length < 2 || body[0] > 1 || body[1] != 0) throw new InvalidDataException("Anton waiting");
                    await SendAsync(stream, s, 1, 659, Packets.Ack(), "anton-ack659");
                    await SendAsync(stream, s, 0, 577, AntonPackets.Directory(ChannelRaidsFor(s)), "anton-list577");
                    s.RaidWaiting=body[0]!=0;
                    foreach(var peer in _online.Values.Where(p=>p.GamePort==s.GamePort&&p.Stream!=null))
                        await SendToSessionAsync(peer,0,579,RaidWaitingPacket(s),"raid-waiting579");
                    break;
                case 660: // REJOIN_RAID: U32 raidId
                    if (body.Length < 4)
                        throw new InvalidDataException("Raid rejoin identity");
                    if (s.Anton == null)
                    {
                        // 斷線保留席位歸隊：還原戰局與小隊，不重扣票。
                        if (!await TryRestoreRaidSeatAsync(s, BitConverter.ToUInt32(body, 0)))
                            throw new InvalidOperationException("No retained raid seat");
                        break;
                    }
                    if (BitConverter.ToUInt32(body, 0) != s.Anton.Id)
                        throw new InvalidOperationException("Raid rejoin identity mismatch");
                    s.Anton.DisconnectedAt = 0;
                    if(IsModernRaidChannel(s) && s.Anton.State==AntonState.Fighting)
                        s.Anton.Phase=RaidPhase(s);
                    _log.Write($"DIAG anton-rejoin char={s.Selected.Id} raid={s.Anton.Id}");
                    await SendAsync(stream, s, 1, 660, Packets.Ack(), "anton-ack660");
                    await AntonProjectAsync(stream, s, create: true);
                    if (!IsModernRaidChannel(s)) await AntonGrantUnclaimedAsync(stream, s);
                    if(IsModernRaidChannel(s) && s.Anton.State==AntonState.Fighting && ActiveAdmission(s)!=null)
                    {
                        var clock=DateTimeOffset.UtcNow;
                        var timer=s.SpecialRunKind switch
                        {
                            8=>s.Ozma?.TimerPacket(clock),9=>s.Prey?.TimerPacket(clock),
                            10=>s.Sirocco?.TimerPacket(clock),12=>s.CosmoFiend?.TimerPacket(clock),_=>null
                        };
                        if(timer!=null)await SendAsync(stream,s,0,583,timer,"raid-rejoin-timer583");
                    }
                    break;
                case 661: // RAID_MANAGER_WORK: U32 operation + U32 charId + U32 argument
                    if (body.Length < 12)
                        throw new InvalidDataException("Raid manager work length");
                    AntonRequire(s);
                    await HandleRaidManagerAsync(s, body);
                    break;
                case 662: // MODIFY_RAID_INFO: U8(0)+title+1B
                    AntonRequire(s);
                    if (s.Anton.CharacterId != s.Selected.Id || s.Anton.State != AntonState.Recruiting)
                        throw new InvalidOperationException("Only the recruiting leader can rename a raid");
                    {
                        int off = 0;
                        if (body.Length < 5) throw new InvalidDataException("Anton rename");
                        off++;
                        string title = ReadAntonStr(body, ref off);
                        if (body.Length-off is not (0 or 1)) throw new InvalidDataException("Anton rename options");
                        if (string.IsNullOrWhiteSpace(title)) throw new InvalidDataException("Anton rename empty");
                        if (body.Length-off == 1 && body[off] is >= 1 and <= 7)
                            s.Anton.RecruitRoles = body[off];
                        s.Anton.Title = title;
                        s.Anton.Version++;
                        _log.Write($"DIAG anton-rename char={s.Selected.Id} raid={s.Anton.Id} title={title}");
                        await SendAsync(stream, s, 1, 662, Packets.Ack(), "anton-ack662");
                        await AntonProjectAsync(stream, s);
                        var updated = AntonPackets.Modify(s.Anton,s.Selected,2);
                        var directory = AntonPackets.Directory(ChannelRaidsFor(s));
                        foreach (var peer in _online.Values.Where(p=>p.GamePort==s.GamePort && p.Stream!=null))
                        {
                            if (peer!=s && peer.Anton==s.Anton)
                                await SendToSessionAsync(peer,0,578,updated,"raid-title578");
                            await SendToSessionAsync(peer,0,577,directory,"raid-title-directory577");
                        }
                    }
                    break;
            }
        }
        catch (InvalidDataException ex)
        {
            await AntonFailAsync(stream, s, op, 20, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            await AntonFailAsync(stream, s, op, 20, ex.Message);
        }
        _log.Write($"DIAG anton-command char={s.Selected.Id} op={op} state={s.Anton?.State} phase={s.Anton?.Phase}");
    }

    // START_RAID: every member must be level 85+, under the weekly clear
    // limit, and pays their own entry ticket exactly once (a member who
    // already paid is never charged again on retry/rejoin). One member is
    // enough to start. The ticket is consumed once per raid, not per dungeon.
    private async Task AntonPrepareAsync(Stream stream, GameSession s, long now)
    {
        AntonRaid raid = s.Anton;
        if (raid == null) throw new InvalidOperationException("No Anton raid");
        // 先看狀態再收票，免得開打後重按「開始」白扣新隊員的門票。
        if (raid.State is not (AntonState.Recruiting or AntonState.Reward or AntonState.Intermission))
            throw new InvalidOperationException("Raid is not ready to start");
        await NormalizeRaidSquadsAsync(s);
        var members = RaidSessionsFor(raid, s.GamePort);
        if (members.Length < AntonRaidCatalog.StartMinimumMember)
            throw new InvalidOperationException("Anton raid needs at least one member");
        lock (raid.Gate)
        {
            if (raid.State == AntonState.Reward)
            {
                // Leader may force the next phase only once every online
                // roster member has claimed; offline plans are preserved.
                var onlineIds = members.Select(m => m.Selected.Id).ToHashSet();
                if (raid.RewardRoster.Any(c => onlineIds.Contains(c)
                                                && !raid.RewardsCompleteFor(c)))
                    throw new InvalidOperationException("Raid rewards not collected");
                raid.FinishRewards(now, force: true);
            }
        }
        foreach (var member in members)
        {
            if (member.Selected.Level < AntonRaidCatalog.MinimumLevel)
                throw new InvalidOperationException(
                    $"Anton raid requires level {AntonRaidCatalog.MinimumLevel}");
            if (raid.TicketPaidMembers.Contains(member.Selected.Id)) continue;
            if (CharStore.GetAntonWeekClears(member.Selected, DateTimeOffset.UtcNow)
                >= AntonRaidCatalog.WeeklyClearLimit)
                throw new InvalidOperationException("Anton weekly clear limit reached");
            int tickets = CharStore.GetAntonTicketCount(member.Selected);
            if (!GmPanelRates.FreeTickets && tickets < AntonRaidCatalog.TicketCount)
                throw new InvalidOperationException(
                    $"Missing Anton entry material {AntonRaidCatalog.TicketItemId} x{AntonRaidCatalog.TicketCount}");
        }
        // 收票到開始之間不讓時鐘插進來；通知等開始後再送。
        var charged = new List<GameSession>();
        lock (raid.Gate)
        {
            if (raid.State is not (AntonState.Recruiting or AntonState.Intermission))
                throw new InvalidOperationException("Raid is not ready to start");
            foreach (var member in members)
            {
                if (raid.TicketPaidMembers.Contains(member.Selected.Id)) continue;
                var spent = GmPanelRates.FreeTickets ? member.Selected
                    : _store.SpendItem(member.Selected, AntonRaidCatalog.TicketItemId,
                        AntonRaidCatalog.TicketCount);
                if (spent == null)
                    throw new InvalidOperationException("Anton ticket consume lost the race");
                member.Selected = spent;
                int ri = member.Roster.FindIndex(c => c.Id == spent.Id);
                if (ri >= 0) member.Roster[ri] = spent;
                raid.TicketPaidMembers.Add(member.Selected.Id);
                charged.Add(member);
                _log.Write($"DIAG anton-ticket char={member.Selected.Id} spent={AntonRaidCatalog.TicketItemId}x{(GmPanelRates.FreeTickets ? 0 : AntonRaidCatalog.TicketCount)} left={CharStore.GetAntonTicketCount(member.Selected)}");
            }
            raid.TicketConsumed = members.All(m => raid.TicketPaidMembers.Contains(m.Selected.Id));
            raid.Prepare(now);
        }
        EnsureAntonClock(raid, s.GamePort);
        foreach (var member in charged)
        {
            uint gold = (uint)Math.Max(0, CharStore.GetGold(member.Selected));
            var inv = CharStore.GetInventory(member.Selected);
            await SendToSessionAsync(member, 0, 13, Packets.ItemMain13Town(gold, inv,
                (ushort)CharStore.GetExpansionExtraSlots(member.Selected),
                CharStore.GetUnsealed(member.Selected),
                CharStore.GetDurability(member.Selected)), "anton-ticket13");
        }
    }

    // op652: grant this member picked card loot, auto-grant their squad item
    // once both of their cards are picked, and record their own weekly clear
    // on a full phase-1 completion. Idempotent per member and type.
    private async Task AntonSelectCardAsync(Stream stream, GameSession s, int type, int card, long now)
    {
        AntonRaid raid = s.Anton;
        if (raid == null) throw new InvalidOperationException("No Anton raid");
        int charId = s.Selected.Id;
        if (raid.MemberRewards.TryGetValue(charId, out var got) && got.ContainsKey(type)) return;
        if (raid.State != AntonState.Reward || !raid.MovieAcked.Contains(charId)
            || !raid.RewardRoster.Contains(charId))
            throw new InvalidOperationException("Anton card selection before result acknowledgement");
        await AntonGrantRewardAsync(stream, s, type, card);
        got = raid.MemberRewards[charId];
        if (got.ContainsKey(0) && got.ContainsKey(1) && !got.ContainsKey(3))
            await AntonGrantRewardAsync(stream, s, 3, 1);
        if (raid.Phase == 1 && got.ContainsKey(0) && got.ContainsKey(1))
            RecordAntonWeek(s, raid);
        lock (raid.Gate)
        {
            if (raid.AllRewardsComplete) raid.FinishRewards(now);
        }
        _log.Write($"DIAG anton-reward char={charId} phase={raid.Phase} type={type} card={card} committed={got.Count}");
    }

    // 每人每場只記一次本週通關；當場翻牌和歸隊補領共用。
    private void RecordAntonWeek(GameSession s, AntonRaid raid)
    {
        int charId = s.Selected.Id;
        lock (raid.Gate)
            if (raid.WeekRecordedMembers.Contains(charId)) return;
        {
            var recorded = _store.RecordAntonClear(s.Selected, DateTimeOffset.UtcNow, out bool granted);
            if (recorded != null)
            {
                s.Selected = recorded;
                int ri = s.Roster.FindIndex(c => c.Id == recorded.Id);
                if (ri >= 0) s.Roster[ri] = recorded;
                // 存檔成功才算記過；失敗就留給下一次翻牌或歸隊再記。
                lock (raid.Gate) raid.WeekRecordedMembers.Add(charId);
            }
            _log.Write($"DIAG anton-week-clear char={charId} granted={granted} clears={CharStore.GetAntonWeekClears(s.Selected, DateTimeOffset.UtcNow)}");
        }
    }

    private async Task AntonGrantRewardAsync(Stream stream, GameSession s, int type, int card)
    {
        AntonRaid raid = s.Anton;
        AntonLoot loot = raid.PlanFor(s.Selected.Id, type);
        await AntonGrantLootAsync(stream, s, loot,
            $"anton-songs:{raid.Instance:N}:{raid.Phase}:{s.Selected.Id}:{type}",
            () => { lock (raid.Gate) raid.RewardGranted(s.Selected.Id, type, card, loot); });
    }

    // Preserved unclaimed plans (leader forced next phase / raid finished
    // while this member was offline) are granted once on rejoin.
    private async Task AntonGrantUnclaimedAsync(Stream stream, GameSession s)
    {
        AntonRaid raid = s.Anton;
        if (raid == null || s.Selected == null) return;
        if (!raid.UnclaimedRewards.TryGetValue(s.Selected.Id, out var list)
            || list.Count == 0) return;
        foreach (var (phase, plan) in list.ToArray())
        {
            int types = plan.Count;
            // 發一件銷一件。中途背包滿了，下次歸隊只補剩下的。
            foreach (var kv in plan.OrderBy(kv => kv.Key).ToArray())
            {
                try
                {
                    await AntonGrantLootAsync(stream, s, kv.Value,
                        $"anton-songs:{raid.Instance:N}:{phase}:{s.Selected.Id}:{kv.Key}",
                        () => plan.Remove(kv.Key));
                }
                catch (InvalidOperationException ex)
                {
                    // 歸隊本身已成功，補領不了只留著下次再領。
                    _log.Write($"DIAG anton-unclaimed-kept char={s.Selected.Id} phase={phase} type={kv.Key} {ex.Message}");
                    return;
                }
            }
            if (phase == 1) RecordAntonWeek(s, raid);
            list.Remove((phase, plan));
            _log.Write($"DIAG anton-unclaimed-granted char={s.Selected.Id} phase={phase} types={types}");
        }
        if (list.Count == 0) raid.UnclaimedRewards.Remove(s.Selected.Id);
    }

    // saved 在存檔成功後、通知客戶端之前執行：斷線造成通知失敗時不會再發一次。
    private async Task AntonGrantLootAsync(Stream stream, GameSession s, AntonLoot loot, string receipt, Action saved)
    {
        if (loot.Count <= 0) { saved(); return; }
        if (loot.ItemId == 0)
        {
            long gold = (long)CharStore.GetGold(s.Selected) + loot.Count;
            if (gold > uint.MaxValue) throw new InvalidOperationException("Gold wallet full");
            var row = _store.SetGold(s.Account, s.Selected.Id, (int)gold);
            if (row == null) throw new InvalidOperationException("Anton gold not persisted");
            s.Selected = row;
            int ri = s.Roster.FindIndex(c => c.Id == row.Id);
            if (ri >= 0) s.Roster[ri] = row;
            saved();
            await SendAsync(stream, s, 0, 14, Packets.GoldWallet14((uint)gold), "anton-gold14");
        }
        else if (loot.ItemId == CharStore.SongId && !_store.PostgresUp)
        {
            var row = _store.GrantDungeonLoot(s.Selected, receipt, new() { (loot.ItemId, loot.Count) });
            if (row == null) throw new InvalidOperationException("Anton account reward not persisted");
            ApplyTicketRow(s, row);
            saved();
            await SyncRaidSongsAsync(stream, s);
        }
        else
        {
            var grant = _store.AddInventoryItem(s.Account, s.Selected.Id, loot.ItemId, loot.Count);
            if (grant.Row == null) throw new InvalidOperationException("Anton reward grant failed");
            s.Selected = grant.Row;
            int ri = s.Roster.FindIndex(c => c.Id == grant.Row.Id);
            if (ri >= 0) s.Roster[ri] = grant.Row;
            saved();
            await SendAsync(stream, s, 0, 14,
                Packets.UpdateItem14(grant.Slot, loot.ItemId, grant.NewCount), "anton-reward14");
        }
    }

    // op15 raid path: the client enters the dungeon selector from the raid
    // waiting town. Answers with the open-dungeon permission list (noti 5)
    // + the 47-zero selector (noti 27) + the raid project.
    private async Task<bool> HandleAntonSelectEnterAsync(Stream stream, GameSession s)
    {
        AntonRaid raid = s.Anton;
        if (!IsAntonChannel(s) || raid == null || raid.State != AntonState.Fighting || s.Selected == null) return false;
        await SendAsync(stream, s, 1, 15, new byte[] { 1, 0 }, "anton-ack15");
        var open = raid.DungeonStates.Where(kv => kv.Value == 0).Select(kv => kv.Key).OrderBy(d => d).ToArray();
        var perm = new List<byte>();
        Wire.PutU16(perm, (ushort)open.Length);
        foreach (int d in open)
        {
            Wire.PutU32(perm, (uint)d);
            perm.Add(1);
        }
        await SendAsync(stream, s, 0, 5, perm.ToArray(), "anton-permission5");
        await SendAsync(stream, s, 0, 27, new byte[47], "anton-selector27");
        await AntonProjectAsync(stream, s);
        _log.Write($"DIAG anton-select-enter char={s.Selected.Id} open={string.Join(',', open)}");
        return true;
    }

    // op16 raid path: validates difficulty and creates this squad visit,
    // then lets the generic op16 flow enter the dungeon. Returns false when
    // this is not a raid entry (generic flow continues), true when handled.
    // Difficulty 2 from a 218 corner room teleports the whole squad to the
    // matching hatchery when that hatchery is open.
    private async Task<bool> HandleAntonEnterAsync(Stream stream, GameSession s, byte[] body)
    {
        int dungeon = (int)BitConverter.ToUInt32(body, 0);
        if (!AntonRaidCatalog.IsAntonRaidDungeon(dungeon)) return false;
        AntonRaid raid = s.Anton;
        if (!IsAntonChannel(s) || raid == null || raid.State != AntonState.Fighting
            || s.Selected == null)
        {
            _log.Write($"DIAG anton-enter-reject char={s.Selected?.Id} dungeon={dungeon} no-raid");
            await SendAsync(stream, s, 1, 16, new byte[] { 0, 4, 0, 0 }, "anton-enter-rejected16");
            return true;
        }
        // 同隊每名隊員各自送 C16：第一人開好的這一趟，其餘隊員直接跟進。
        // 斷線重連後連線上的記號是空的，所以用名單找自己那一趟。
        AntonVisit joined;
        lock (raid.Gate)
            joined = raid.Visits.Values.FirstOrDefault(v => v.Dungeon == dungeon &&
                v.Members.Contains(s.Selected.Id));
        if (joined != null && !(s.Phase == "Dungeon" && s.DungeonId == (uint)dungeon))
        {
            byte wanted = body.Length >= 5 ? body[4] : (byte)255;
            var inside = RaidSessionsFor(raid, s.GamePort).FirstOrDefault(p => p != s && InsideAntonVisit(p, joined));
            if (inside != null ? wanted != inside.DungeonDifficulty
                    : wanted != 0 && !(wanted == 2 && dungeon is >= 221 and <= 224))
            {
                _log.Write($"DIAG anton-enter-reject char={s.Selected.Id} dungeon={dungeon} join-difficulty={wanted}");
                await SendAsync(stream, s, 1, 16, new byte[] { 0, 4, 0, 0 }, "anton-enter-rejected16");
                return true;
            }
            s.AntonVisitToken = joined.Token;
            _log.Write($"DIAG anton-enter-join char={s.Selected.Id} dungeon={dungeon} token={joined.Token}");
            return false;
        }
        byte difficulty = body.Length >= 5 ? body[4] : (byte)255;
        bool transfer = difficulty == 2 && dungeon is >= 221 and <= 224
            && s.Phase == "Dungeon" && s.DungeonId == 218
            && s.AntonVisitToken != Guid.Empty
            && raid.FindVisit(s.AntonVisitToken) is { Dungeon: 218 } fromVisit
            && fromVisit.Members.Contains(s.Selected.Id)
            && AntonRaidCatalog.HatcheryTransferRooms.TryGetValue(s.MapId, out int target)
            && target == dungeon
            && raid.GetDungeonState(dungeon) == 0;
        if (!transfer && (difficulty != 0
            || (body.Length >= 20 && BitConverter.ToUInt32(body, 16) != 0)))
        {
            _log.Write($"DIAG anton-enter-reject char={s.Selected?.Id} dungeon={dungeon} difficulty={difficulty}");
            await SendAsync(stream, s, 1, 16, new byte[] { 0, 4, 0, 0 }, "anton-enter-rejected16");
            return true;
        }
        EnsureRaidSeat(s);
        byte squad = raid.Squads.TryGetValue(s.Selected.Id, out byte sq) ? sq : (byte)0;
        var squadMembers = RaidSessionsFor(raid, s.GamePort)
            .Where(p => (raid.Squads.TryGetValue(p.Selected.Id, out byte q) ? q : (byte)0) == squad)
            .ToArray();
        if (squadMembers.Length == 0) squadMembers = new[] { s };
        AntonVisit visit;
        try
        {
            lock (raid.Gate)
            {
                if (transfer) raid.AbortVisit(s.AntonVisitToken);
                // 斷線等情況留下的空副本不可一直佔住這一小隊。
                else if (raid.Visits.TryGetValue(squad, out var stale) &&
                         AntonNow() - stale.StartedAt >= 15 && !AntonVisitOccupied(raid, stale, s.GamePort))
                    raid.AbortVisit(stale.Token);
                visit = raid.Enter(dungeon, squad,
                    squadMembers.Select(p => p.Selected.Id).ToArray(), AntonNow());
            }
        }
        catch (InvalidOperationException ex)
        {
            _log.Write($"DIAG anton-enter-reject char={s.Selected?.Id} dungeon={dungeon} {ex.Message}");
            await SendAsync(stream, s, 1, 16, new byte[] { 0, 4, 0, 0 }, "anton-enter-rejected16");
            return true;
        }
        foreach (var peer in squadMembers) peer.AntonVisitToken = visit.Token;
        _log.Write($"DIAG anton-enter char={s.Selected.Id} dungeon={dungeon} squad={squad} members={squadMembers.Length} transfer={transfer} token={visit.Token}");
        foreach (var peer in RaidSessionsFor(raid, s.GamePort))
        {
            await SendToSessionAsync(peer, 0, 571,
                AntonPackets.Participation(dungeon, (byte)1, visit.Members),
                "anton-participation571");
            await AntonProjectAsync(peer.Stream, peer);
        }
        return false;
    }

    // op37 hook: after the dungeon loads, the raid client is told it entered.
    private async Task AntonLoadedAsync(Stream stream, GameSession s)
    {
        if (s.SpecialRunKind is 10 or 12 && IsModernRaidChannel(s))
            await SoloRaidRoomLoadedAsync(s);
        if (s.SpecialRunKind==12 && IsModernRaidChannel(s)) await LoadSharedFiendAsync(s);
        if (s.Anton != null && IsModernRaidChannel(s) && s.SpecialRunKind is 8 or 9 or 10 or 12)
            await PublishRaidBoardAsync(s.Anton, s.GamePort);
        AntonRaid raid = s.Anton;
        if (raid == null || s.Selected == null || s.AntonVisitToken == Guid.Empty) return;
        AntonVisit visit = raid.FindVisit(s.AntonVisitToken);
        if (visit == null || !visit.Members.Contains(s.Selected.Id)) return;
        await SendAsync(stream, s, 0, 571,
            AntonPackets.Participation(visit.Dungeon, (byte)1, visit.Members),
            "anton-participation571");
        await AntonProjectAsync(stream, s);
        _log.Write($"DIAG anton-loaded char={s.Selected.Id} dungeon={visit.Dungeon}");
    }

    // op46 hook: the raid clear. Runs before the generic settlement; the
    // generic settlement still follows. Only the first squad member to
    // report advances the raid; teammates reporting the same visit are
    // accepted without advancing it again.
    private async Task<bool> HandleAntonClearAsync(Stream stream, GameSession s)
    {
        AntonRaid raid = s.Anton;
        if (raid == null || s.AntonVisitToken == Guid.Empty) return false;
        if (raid.CompletedVisits.Contains(s.AntonVisitToken))
        {
            s.AntonVisitToken = Guid.Empty;
            return true;
        }
        AntonVisit visit = raid.FindVisit(s.AntonVisitToken);
        if (visit == null || s.Selected == null || !visit.Members.Contains(s.Selected.Id))
            return false;
        long now = AntonNow();
        bool changed;
        try
        {
            lock (raid.Gate)
                changed = raid.Clear(s.AntonVisitToken, now, Random.Shared,
                    RaidRoster(s).Select(r => r.Id).ToArray());
        }
        catch (InvalidOperationException ex)
        {
            _log.Write($"DIAG anton-clear-reject char={s.Selected?.Id} dungeon={visit.Dungeon} {ex.Message}");
            return false;
        }
        s.AntonVisitToken = Guid.Empty;
        _log.Write($"DIAG anton-clear char={s.Selected.Id} dungeon={visit.Dungeon} phase={raid.Phase} state={raid.State} clears={raid.PhaseClears}");
        foreach (var peer in RaidSessionsFor(raid, s.GamePort))
        {
            await SendToSessionAsync(peer, 0, 571,
                AntonPackets.Participation(visit.Dungeon, (byte)4, visit.Members),
                "anton-participation571");
            await AntonProjectAsync(peer.Stream, peer);
        }
        return changed;
    }

    private bool AntonVisitOccupied(AntonRaid raid, AntonVisit visit, int port, GameSession leaving = null) =>
        RaidSessionsFor(raid, port).Any(p => p != leaving && InsideAntonVisit(p, visit));

    private static bool InsideAntonVisit(GameSession p, AntonVisit visit) =>
        p.Selected != null && visit.Members.Contains(p.Selected.Id) &&
        p.AntonVisitToken == visit.Token && p.DungeonId == (uint)visit.Dungeon &&
        p.Phase is ("DungeonSelect" or "Dungeon");

    // op42/72/132 hook: leaving a raid dungeon only removes this member
    // from their squad visit; other squads (and remaining teammates) keep
    // fighting. The player returns to the waiting town.
    private async Task AntonAbortVisitAsync(Stream stream, GameSession s)
    {
        AntonRaid raid = s.Anton;
        if (raid == null || s.Selected == null) return;
        AntonVisit visit = s.AntonVisitToken == Guid.Empty
            ? null : raid.FindVisit(s.AntonVisitToken);
        int dungeon = visit?.Dungeon ?? (int)s.DungeonId;
        lock (raid.Gate)
        {
            raid.RemoveFromVisits(s.Selected.Id);
            // 還留在城裡沒跟進的隊員不算在副本內；裡面沒人就收掉，小隊才能再進。
            if (visit != null && raid.FindVisit(visit.Token) is { } rest &&
                !AntonVisitOccupied(raid, rest, s.GamePort, s))
                raid.AbortVisit(rest.Token);
        }
        s.AntonVisitToken = Guid.Empty;
        s.Town = AntonRaidCatalog.WaitingTown;
        s.Area = AntonRaidCatalog.WaitingArea;
        s.X = AntonRaidCatalog.WaitingX;
        s.Y = AntonRaidCatalog.WaitingY;
        _log.Write($"DIAG anton-abort char={s.Selected.Id} dungeon={dungeon} -> town 19/2");
        foreach (var peer in RaidSessionsFor(raid, s.GamePort))
        {
            await SendToSessionAsync(peer, 0, 571,
                AntonPackets.Participation(dungeon, (byte)0, new[] { s.Selected.Id }),
                "anton-participation571");
            await AntonProjectAsync(peer.Stream, peer);
        }
    }
}
