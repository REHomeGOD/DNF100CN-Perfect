using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// 團本多人缺口移植（對照 dof100service console-v4.2 LocalRaidModule，
// 同版 100 客戶端；未雙機實測的部分在回報標明）：
//  C661 op0 移小隊 / op1 轉團長、踢人走 C657 帶他人 ID、
//  跨小隊進度廣播（N574/N583/N584/N578kind3 + 看板 N571/N621）、
//  斷線保留席位 300 秒（註冊表在 session 外，同一進程內）、
//  C660 歸隊不重扣票、進行中離隊只拆本人、C814 申請 / C825 搜尋。
public sealed partial class GameServer
{
    private sealed class RetainedRaidSeat
    {
        public AntonRaid Raid;
        public int Port;
        public string Account;
        public int CharId;
        public uint PartyId;
        public byte Squad;
        public byte RunKind;
        public ushort SpecialPartyMode;
        public OzmaRun Ozma;
        public PreyRun Prey;
        public SiroccoRun Sirocco;
        public CosmoFiendWarRun CosmoFiend;
        public (uint, uint)[] OzmaRewards = Array.Empty<(uint, uint)>();
        public (uint, uint)[] PreyRewards = Array.Empty<(uint, uint)>();
        public (uint, uint)[] SiroccoRewards = Array.Empty<(uint, uint)>();
        public (uint, uint)[] CosmoFiendRewards = Array.Empty<(uint, uint)>();
        public long ExpiresAt;
    }

    private readonly Dictionary<int, RetainedRaidSeat> _retainedRaidSeats = new();
    private const long RaidSeatRetainSeconds = 300;

    private GameSession[] RaidSessionsFor(AntonRaid raid, int port) =>
        raid == null ? Array.Empty<GameSession>() : _online.Values
            .Where(p => p.GamePort == port && p.Anton == raid && p.Selected != null && p.Stream != null)
            .OrderBy(p => p.Selected.Id == raid.CharacterId ? 0 : 1)
            .ThenBy(p => RaidOrderIndex(raid, p.Selected.Id)).ThenBy(p => p.Selected.Id).ToArray();

    private static int RaidOrderIndex(AntonRaid raid, int charId)
    {
        int i = raid.MemberOrder.IndexOf(charId);
        return i < 0 ? int.MaxValue : i;
    }

    private int RaidSquadCount(AntonRaid raid, int port) =>
        Math.Max(1, RaidCapacityForPort(port) / 4);

    private int RaidCapacityForPort(int port)
    {
        // 與 RaidCapacity(GameSession) 同表：漩渦 8、希洛克 16、普雷/奧茲瑪 12。
        bool Is(uint group) => _table?.Endpoints.Any(e => e.Port == port && e.Def.Group == group) == true;
        return Is(115) ? 8 : Is(113) ? 16 : Is(112) ? AntonRaidCatalog.MemberMax : 12;
    }

    // 登記席位並分配小隊：同 PartyHub 小隊的人同編號，否則進第一個未滿小隊。
    private void EnsureRaidSeat(GameSession s)
    {
        var raid = s.Anton;
        if (raid == null || s.Selected == null) return;
        int id = s.Selected.Id;
        if (!raid.MemberOrder.Contains(id)) raid.MemberOrder.Add(id);
        if (raid.Squads.TryGetValue(id, out byte existing) && existing != 0)
        {
            if (s.PartyId != 0) raid.SquadParties[existing] = s.PartyId;
            return;
        }
        byte squad = 0;
        if (s.PartyId != 0)
        {
            var mate = RaidSessionsFor(raid, s.GamePort)
                .FirstOrDefault(p => p != s && p.PartyId == s.PartyId && raid.Squads.TryGetValue(p.Selected.Id, out byte sq) && sq != 0);
            if (mate != null) squad = raid.Squads[mate.Selected.Id];
        }
        if (squad == 0)
        {
            for (byte q = 1; q <= RaidSquadCount(raid, s.GamePort); q++)
                if (raid.Squads.Values.Count(v => v == q) < 4) { squad = q; break; }
        }
        raid.Squads[id] = squad;
        if (squad != 0 && s.PartyId != 0) raid.SquadParties[squad] = s.PartyId;
    }

    private (byte[] Timer, int Remaining) RaidTimerFor(GameSession s)
    {
        var now = DateTimeOffset.UtcNow;
        byte[] timer = s.SpecialRunKind switch
        {
            8 => s.Ozma?.TimerPacket(now),
            9 => s.Prey?.TimerPacket(now),
            10 => s.Sirocco?.TimerPacket(now),
            12 => s.CosmoFiend?.TimerPacket(now),
            _ => null
        };
        int remaining = timer != null && timer.Length >= 13 ? (int)BitConverter.ToUInt32(timer, 9) : 0;
        return (timer, remaining);
    }

    // 跨小隊即時同步：整團在線成員都收到狀態/計時/名冊/看板，
    // 不再只有清圖的那一小隊。呼叫端可能已持有 _partyGate，本函式不取鎖。
    private async Task BroadcastRaidProgressAsync(GameSession source, uint clearedDungeon = 0)
    {
        var raid = source.Anton;
        if (raid == null) return;
        var members = RaidSessionsFor(raid, source.GamePort);
        if (members.Length == 0) return;
        if (raid.State == AntonState.Fighting) raid.Phase = RaidPhase(source);
        var (timer, remaining) = RaidTimerFor(source);
        var leader = members.FirstOrDefault(m => m.Selected.Id == raid.CharacterId) ?? members[0];
        var roster = AntonPackets.Modify(raid, leader.Selected, 3, RaidRoster(source, raid));
        foreach (var member in members)
        {
            await SendToSessionAsync(member, 0, 574, member.CosmoFiend is {Failed:true} ? [(byte)AntonState.Failed,0] : AntonPackets.State(raid), "raid-progress574");
            if (timer != null)
            {
                await SendToSessionAsync(member, 0, 583, timer, "raid-progress583");
                await SendToSessionAsync(member, 0, 584, AntonPackets.Remaining(0, remaining), "raid-progress584");
            }
            await SendToSessionAsync(member, 0, 578, roster, "raid-progress-roster578");
            // 奥兹玛多人：一队通关后，其他队在营地和副本里都要即时看到
            // 战况板变化。只补 N572，计时已在上面发过。
            if (source.SpecialRunKind==8 && source.Ozma is {} ozma &&
                ozma.Admission.Members.Length>1 && member.Ozma==ozma &&
                member.SpecialRunKind==8 && ActiveAdmission(member) is {} pass &&
                pass.Members.Contains((member.Selected.Id,member.Account)))
            {
                var maps=ModernRaidMaps(member,pass,DateTimeOffset.UtcNow);
                await SendToSessionAsync(member, 0, 572, maps, "raid-progress-maps572");
                member.RaidBoardView=maps;
                if (timer!=null && timer.Length>=13)
                {
                    member.RaidBoardDue=BitConverter.ToUInt32(timer,5);
                    member.RaidBoardStopped=remaining==0;
                }
            }
        }
        await PublishRaidBoardAsync(raid, source.GamePort, clearedDungeon);
    }

    // 看板 N571/N621：各小隊目前所在地下城。只發變化組，通關另發 operation4。
    private async Task PublishRaidBoardAsync(AntonRaid raid, int port, uint clearedDungeon = 0, GameSession restoreFor = null)
    {
        if (raid == null) return;
        var members = RaidSessionsFor(raid, port);
        foreach (var war in members.Where(m => m.SpecialRunKind == 12).Select(m => m.CosmoFiend).Distinct().ToArray())
            await PublishFiendBoardAsync(war);
        var now = members
            .Where(p => p.Phase == "Dungeon" && p.DungeonId != 0 && p.SpecialRunKind is 8 or 9 or 10 or 12)
            .GroupBy(p => (Squad: raid.Squads.TryGetValue(p.Selected.Id, out byte sq) ? sq : (byte)0, p.DungeonId))
            .Select(g => (g.Key.Squad, Dungeon: g.Key.DungeonId, Actors: g.Select(p => p.Selected.Id).OrderBy(i => RaidOrderIndex(raid, i)).ToArray()))
            .OrderBy(r => r.Squad).ThenBy(r => r.Dungeon).ToList();
        static bool Same((byte Squad, uint Dungeon, int[] Actors) a, (byte Squad, uint Dungeon, int[] Actors) b) =>
            a.Dungeon == b.Dungeon && a.Actors.SequenceEqual(b.Actors);
        var changes = raid.BoardRooms.Where(a => !now.Any(b => Same(a, b)))
            .Select(a => (a.Dungeon, (byte)0, a.Actors))
            .Concat(now.Where(a => !raid.BoardRooms.Any(b => Same(a, b)))
                .Select(a => (a.Dungeon, (byte)1, a.Actors))).ToList();
        bool statusChanged = !AntonPackets.SquadStatus(now).SequenceEqual(AntonPackets.SquadStatus(raid.BoardRooms));
        raid.BoardRooms = now;
        var won = clearedDungeon == 0 ? default : now.FirstOrDefault(r => r.Dungeon == clearedDungeon);
        foreach (var member in members)
        {
            if (member == restoreFor)
            {
                if (now.Count > 0)
                    await SendToSessionAsync(member, 0, 571,
                        AntonPackets.BoardParticipation(now.Select(r => (r.Dungeon, (byte)2, r.Actors)).ToArray()), "raid-board-restore571");
                await SendToSessionAsync(member, 0, 621, AntonPackets.SquadStatus(now), "raid-board-restore621");
                continue;
            }
            if (changes.Count > 0)
                await SendToSessionAsync(member, 0, 571, AntonPackets.BoardParticipation(changes), "raid-board571");
            if (statusChanged)
                await SendToSessionAsync(member, 0, 621, AntonPackets.SquadStatus(now), "raid-board621");
            if (won.Actors != null)
                await SendToSessionAsync(member, 0, 571,
                    AntonPackets.BoardParticipation(new[] { (won.Dungeon, (byte)4, won.Actors) }), "raid-board-clear571");
        }
    }

    private async Task PublishRaidDirectoryAsync(int port, GameSession anchor)
    {
        if (anchor == null) return;
        var directory = AntonPackets.Directory(ChannelRaidsFor(anchor));
        foreach (var peer in _online.Values.Where(p => p.GamePort == port && p.Stream != null))
            await SendToSessionAsync(peer, 0, 577, directory, "raid-directory577");
    }

    private async Task PublishRaidRosterAsync(AntonRaid raid, int port)
    {
        foreach (var member in RaidSessionsFor(raid, port))
            await AntonProjectAsync(member.Stream, member, create: true);
    }

    // 把某成員從攻堅隊拆下（自退/被踢/逾時共用）。呼叫端持有 _partyGate。
    // 已扣票不退；未扣票先移出共同扣票名單，剩下的人照常進圖。
    private async Task DetachRaidMemberAsync(GameSession member, AntonRaid raid, bool kicked)
    {
        int charId = member.Selected.Id;
        var admission = ActiveAdmission(member);
        if (admission is { Paid: 0 }) admission.RemoveMember(charId, member.Account);
        _retainedRaidSeats.Remove(charId);
        raid.DetachRewardMember(charId);
        raid.MemberOrder.Remove(charId);
        raid.Squads.Remove(charId);
        foreach (var key in _raidInvites.Where(x => x.Value.Raid == raid &&
                     (x.Value.From == member || x.Value.To == member)).Select(x => x.Key).ToArray())
            _raidInvites.Remove(key);
        uint oldParty = member.PartyId;
        bool wasRun = member.SpecialRunKind is 8 or 9 or 10 or 12;
        LeaveClassicRaidMap(member);
        member.Anton = null;
        member.RaidWaiting = false;
        member.AntonVisitToken = Guid.Empty;
        member.SpecialRunPartyId = 0;
        member.SpecialRunKind = 0;
        member.SpecialRunMembers = 0;
        member.Ozma = null; member.Prey = null; member.Sirocco = null; member.CosmoFiend = null;
        if (oldParty != 0)
        {
            var remaining = _parties.Leave(oldParty, member.Account);
            member.PartyId = 0;
            // 同小隊剩下的人人數同步下修，否則 op16/45/39 會因人數不符被擋。
            if (wasRun)
                foreach (var entry in remaining)
                    if (_online.TryGetValue((int)entry.Item2, out var mate) && mate.Anton == raid &&
                        mate.SpecialRunMembers > 1)
                        mate.SpecialRunMembers--;
            await SendToSessionAsync(member, 0, 9, NativePartyRemoval(member, oldParty), "raid-detached-squad9");
            await RefreshPartyRosterAsync(remaining, "raid-detached-remaining");
        }
        await SendToSessionAsync(member, 0, 578, AntonPackets.ModifyRemove(raid.Id), "raid-detached578");
        await SendToSessionAsync(member, 0, 574, new byte[] { 0, 0xFF }, "raid-detached574");
        _log.Write($"DIAG raid-detach char={charId} raid={raid.Id} kicked={kicked}");
    }

    // 團長離開/斷線：下一位在線成員接任（dof Retain 順位），團不解散。
    private bool SucceedRaidLeader(AntonRaid raid, int port)
    {
        var members = RaidSessionsFor(raid, port);
        if (members.Length == 0) return false;
        if (members.Any(m => m.Selected.Id == raid.CharacterId)) return false;
        raid.CharacterId = members[0].Selected.Id;
        raid.MemberOrder.Remove(raid.CharacterId);
        raid.MemberOrder.Insert(0, raid.CharacterId);
        raid.Version++;
        _log.Write($"DIAG raid-leader-succeed raid={raid.Id} leader={raid.CharacterId}");
        return true;
    }

    // C657：自退（actor=自己）或團長踢人（actor=他人，dof 同定義）。
    private async Task HandleRaidLeaveAsync(GameSession s, int actorId)
    {
        await _partyGate.WaitAsync();
        try
        {
            var raid = s.Anton ?? throw new InvalidOperationException("No group to leave");
            bool self = actorId == s.Selected.Id;
            GameSession target;
            if (self) target = s;
            else
            {
                if (raid.CharacterId != s.Selected.Id)
                    throw new InvalidOperationException("Only the raid leader can remove a member");
                if (!_online.TryGetValue(actorId, out target) || target.Anton != raid || target.GamePort != s.GamePort)
                    throw new InvalidOperationException("Raid member not online");
            }
            if (target.Phase != "Town")
                throw new InvalidOperationException("Leave the dungeon to the waiting area first");
            var online = RaidSessionsFor(raid, s.GamePort);
            bool othersRemain = online.Any(m => m != target) ||
                                 _retainedRaidSeats.Values.Any(seat => seat.Raid == raid && seat.CharId != actorId);
            if (!othersRemain && target.SpecialRunKind is 8 or 9 or 10 or 12)
            {
                // 單人已開始：沿用原放棄攻堅規則（票與次數不退）。
                if (target.SettlementStarted || target.SpecialRunPartyId == 0 ||
                    target.SpecialRunPartyId != target.PartyId || target.SpecialRunMembers != 1 ||
                    ActiveAdmission(target) is not { Members.Length: 1 } pass ||
                    !pass.Members.Contains((target.Selected.Id, target.Account)))
                    throw new InvalidOperationException("Abandon the active group before leaving");
            }
            bool wasLeader = raid.CharacterId == actorId;
            await DetachRaidMemberAsync(target, raid, kicked: !self);
            // dof：自退回 [1,0]、被踢者收 [1,1]，踢人者不收 657（免誤判自己退團）。
            await SendToSessionAsync(target, 1, 657, Packets.Ack(self ? (byte)0 : (byte)1), "raid-leave657");
            if (wasLeader) SucceedRaidLeader(raid, s.GamePort);
            if (RaidSessionsFor(raid, s.GamePort).Length > 0)
            {
                await PublishRaidRosterAsync(raid, s.GamePort);
                await PublishRaidBoardAsync(raid, s.GamePort);
            }
            await PublishRaidDirectoryAsync(s.GamePort, s);
        }
        finally { _partyGate.Release(); }
    }

    // C661 RAID_MANAGER_WORK：U32 operation + U32 actor + U32 argument。
    // dof 定義：op0 移小隊（argument=目標小隊，0 未分配；團長隨時、
    // 本人僅開團後）、op1 argument0 轉團長（僅招募中）。
    private async Task HandleRaidManagerAsync(GameSession s, byte[] body)
    {
        uint operation = BitConverter.ToUInt32(body, 0);
        uint actorId = BitConverter.ToUInt32(body, 4);
        uint argument = BitConverter.ToUInt32(body, 8);
        var raid = s.Anton ?? throw new InvalidOperationException("No raid to manage");
        await _partyGate.WaitAsync();
        try
        {
            bool leader = raid.CharacterId == s.Selected.Id;
            if (!_online.TryGetValue((int)actorId, out var target) || target.Anton != raid ||
                target.GamePort != s.GamePort || !CurrentPlayer(target))
            {
                // 舊行為保留：查不到人時補發對方身分與名冊，不當錯誤。
                if (operation == 0 && target != null && target.Anton == raid && SharesTown(s, target) && target != s)
                    await SendTownPeerInfoAsync(s, target);
                await SendAsync(s.Stream, s, 1, 661, Packets.Ack(), "raid-manager661");
                await AntonProjectAsync(s.Stream, s, create: true);
                return;
            }
            if (operation == 0)
            {
                bool started = raid.State == AntonState.Fighting;
                if (!leader && !(started && target == s))
                    throw new InvalidOperationException("Only the raid leader can move squads");
                if (argument > (uint)RaidSquadCount(raid, s.GamePort))
                    throw new InvalidOperationException("Invalid squad index");
                if (target.Phase != "Town")
                    throw new InvalidOperationException("Cannot move a member inside a dungeon");
                if (argument != 0 && raid.Squads.Count(kv => kv.Key != target.Selected.Id && kv.Value == argument) >= 4)
                    throw new InvalidOperationException("Target squad is full");
                await MoveRaidSquadAsync(target, raid, (byte)argument);
            }
            else if (operation == 1 && argument == 0)
            {
                if (!leader || raid.State != AntonState.Recruiting || target == s)
                    throw new InvalidOperationException("Leader transfer requires the recruiting leader");
                raid.CharacterId = target.Selected.Id;
                raid.MemberOrder.Remove(target.Selected.Id);
                raid.MemberOrder.Insert(0, target.Selected.Id);
                raid.Version++;
                _log.Write($"DIAG raid-leader-transfer raid={raid.Id} from={s.Selected.Id} to={target.Selected.Id}");
            }
            else throw new InvalidOperationException("Unknown raid manager operation");
            await SendAsync(s.Stream, s, 1, 661, Packets.Ack(), "raid-manager661");
            await PublishRaidRosterAsync(raid, s.GamePort);
            await PublishRaidDirectoryAsync(s.GamePort, s);
        }
        finally { _partyGate.Release(); }
    }

    // 移小隊同時搬 PartyHub 實體小隊，顯示編成與戰鬥小隊一致。
    // 呼叫端持有 _partyGate。
    private async Task MoveRaidSquadAsync(GameSession target, AntonRaid raid, byte squad)
    {
        EnsureRaidSeat(target);
        byte oldSquad = raid.Squads.TryGetValue(target.Selected.Id, out byte sq) ? sq : (byte)0;
        if (oldSquad == squad) return;
        bool wasRun = target.SpecialRunKind is 8 or 9 or 10 or 12;
        uint oldParty = target.PartyId;
        List<(string, uint)> oldRemaining = new();
        if (oldParty != 0)
        {
            oldRemaining = _parties.Leave(oldParty, target.Account);
            target.PartyId = 0;
            if (wasRun)
                foreach (var entry in oldRemaining)
                    if (_online.TryGetValue((int)entry.Item2, out var mate) && mate.SpecialRunMembers > 1)
                        mate.SpecialRunMembers--;
        }
        raid.Squads[target.Selected.Id] = squad;
        raid.Version++;
        if (squad != 0)
        {
            var mates = RaidSessionsFor(raid, target.GamePort)
                .Where(p => p != target && raid.Squads.TryGetValue(p.Selected.Id, out byte q) && q == squad && p.PartyId != 0)
                .ToArray();
            uint partyId = mates.Length > 0 ? mates[0].PartyId
                : raid.SquadParties.TryGetValue(squad, out uint known) && _parties.Members(known).Count > 0 ? known : 0;
            target.PartyId = _parties.Join(partyId, target.Account, (uint)target.Selected.Id).PartyId;
            raid.SquadParties[squad] = target.PartyId;
            if (wasRun)
            {
                target.SpecialRunPartyId = target.PartyId;
                int count = _parties.Members(target.PartyId).Count;
                foreach (var mate in mates) mate.SpecialRunMembers = count;
                target.SpecialRunMembers = count;
            }
        }
        else if (wasRun)
        {
            // 開團後移到未分配：自成一隊等待，戰局保留但不跟隊進圖。
            target.PartyId = _parties.Join(0, target.Account, (uint)target.Selected.Id).PartyId;
            target.SpecialRunPartyId = target.PartyId;
            target.SpecialRunMembers = 1;
        }
        _log.Write($"DIAG raid-squad-move char={target.Selected.Id} raid={raid.Id} {oldSquad}->{squad} party={target.PartyId}");
        await SendToSessionAsync(target, 0, 9,
            target.PartyId == 0 ? NativePartyRemoval(target, oldParty) : NativePartyInfo(target), "raid-squad-move9");
        await RefreshPartyRosterAsync(oldRemaining, "raid-squad-old");
        if (target.PartyId != 0)
            await RefreshPartyRosterAsync(_parties.Members(target.PartyId), "raid-squad-new");
    }

    // 開團前把顯示編成落實為實體小隊：未分配者補位、各隊 PartyHub 重組。
    private async Task NormalizeRaidSquadsAsync(GameSession leader)
    {
        var raid = leader.Anton;
        if (raid == null) return;
        await _partyGate.WaitAsync();
        try
        {
            var members = RaidSessionsFor(raid, leader.GamePort);
            foreach (var member in members) EnsureRaidSeat(member);
            foreach (var member in members)
                if (!raid.Squads.TryGetValue(member.Selected.Id, out byte sq) || sq == 0)
                {
                    for (byte q = 1; q <= RaidSquadCount(raid, leader.GamePort); q++)
                        if (raid.Squads.Values.Count(v => v == q) < 4) { raid.Squads[member.Selected.Id] = q; break; }
                }
            var changed = new List<GameSession>();
            foreach (var group in members.GroupBy(m => raid.Squads[m.Selected.Id]))
            {
                var squadMembers = group.OrderBy(m => RaidOrderIndex(raid, m.Selected.Id)).ToArray();
                bool already = squadMembers.All(m => m.PartyId != 0 && m.PartyId == squadMembers[0].PartyId) &&
                               _parties.Members(squadMembers[0].PartyId).Count == squadMembers.Length;
                if (already) { raid.SquadParties[group.Key] = squadMembers[0].PartyId; continue; }
                foreach (var member in squadMembers)
                    if (member.PartyId != 0) { _parties.Leave(member.PartyId, member.Account); member.PartyId = 0; }
                uint partyId = 0;
                foreach (var member in squadMembers)
                {
                    member.PartyId = _parties.Join(partyId, member.Account, (uint)member.Selected.Id).PartyId;
                    partyId = member.PartyId;
                    changed.Add(member);
                }
                raid.SquadParties[group.Key] = partyId;
            }
            foreach (var member in changed)
                await SendToSessionAsync(member, 0, 9, NativePartyInfo(member), "raid-normalize-squad9");
            if (changed.Count > 0)
                _log.Write($"DIAG raid-normalize-squads raid={raid.Id} changed={changed.Count}");
        }
        finally { _partyGate.Release(); }
    }

    // 斷線保留席位：註冊表在 session 外（同進程），300 秒內 C660 歸隊。
    // 在 ClearPartyOnDisconnect 拆小隊之前呼叫。
    private async Task RetainRaidSeatOnDisconnectAsync(GameSession s)
    {
        try
        {
            if (s.Anton == null || s.Selected == null || s.Account == null || !IsAnyRaidChannel(s)) return;
            var raid = s.Anton;
            EnsureRaidSeat(s);
            var seat = new RetainedRaidSeat
            {
                Raid = raid,
                Port = s.GamePort,
                Account = s.Account,
                CharId = s.Selected.Id,
                PartyId = s.PartyId,
                Squad = raid.Squads.TryGetValue(s.Selected.Id, out byte sq) ? sq : (byte)0,
                RunKind = s.SpecialRunKind,
                SpecialPartyMode = s.SpecialPartyMode,
                Ozma = s.Ozma, Prey = s.Prey, Sirocco = s.Sirocco, CosmoFiend = s.CosmoFiend,
                OzmaRewards = s.OzmaRewards, PreyRewards = s.PreyRewards,
                SiroccoRewards = s.SiroccoRewards, CosmoFiendRewards = s.CosmoFiendRewards,
                ExpiresAt = AntonNow() + RaidSeatRetainSeconds
            };
            _retainedRaidSeats[s.Selected.Id] = seat;
            raid.DisconnectedAt = AntonNow();
            // 未扣票先移出共同扣票名單，避免掉線者擋住全團扣票；歸隊時補扣。
            var admission = ActiveAdmission(s);
            if (admission is { Paid: 0 }) admission.RemoveMember(s.Selected.Id, s.Account);
            // 同小隊剩下的人人數下修，戰鬥不被掉線者卡住。
            if (s.SpecialRunKind is 8 or 9 or 10 or 12 && s.PartyId != 0)
                foreach (var mate in _online.Values.Where(p => p != s && p.Anton == raid &&
                             p.PartyId == s.PartyId && p.SpecialRunMembers > 1))
                    mate.SpecialRunMembers--;
            _log.Write($"DIAG raid-seat-retain char={s.Selected.Id} raid={raid.Id} squad={seat.Squad} kind={seat.RunKind} expires={seat.ExpiresAt}");
        }
        catch (Exception ex) { _log.Write($"DIAG raid-seat-retain-error {ex.GetType().Name} {ex.Message}"); }
        await Task.CompletedTask;
    }

    // 斷線清理完成後通知剩下的人：團長順位、名冊、看板、目錄。
    private async Task PublishRaidAfterDisconnectAsync(GameSession s)
    {
        try
        {
            if (s.Selected == null || !_retainedRaidSeats.TryGetValue(s.Selected.Id, out var seat)) return;
            var raid = seat.Raid;
            SucceedRaidLeader(raid, seat.Port);
            var members = RaidSessionsFor(raid, seat.Port);
            if (members.Length > 0)
            {
                await PublishRaidRosterAsync(raid, seat.Port);
                await PublishRaidBoardAsync(raid, seat.Port);
                await PublishRaidDirectoryAsync(seat.Port, members[0]);
            }
        }
        catch (Exception ex) { _log.Write($"DIAG raid-disconnect-publish-error {ex.GetType().Name} {ex.Message}"); }
    }

    // 逾時席位清除（懶清理：進城、團本指令、申請/搜尋時觸發）。
    private async Task PurgeExpiredRaidSeatsAsync()
    {
        long now = AntonNow();
        var expired = _retainedRaidSeats.Values.Where(seat => seat.ExpiresAt <= now).ToArray();
        foreach (var seat in expired)
        {
            _retainedRaidSeats.Remove(seat.CharId);
            var raid = seat.Raid;
            raid.MemberOrder.Remove(seat.CharId);
            raid.Squads.Remove(seat.CharId);
            _log.Write($"DIAG raid-seat-expire char={seat.CharId} raid={raid.Id}");
            var members = RaidSessionsFor(raid, seat.Port);
            if (members.Length > 0)
            {
                SucceedRaidLeader(raid, seat.Port);
                await PublishRaidRosterAsync(raid, seat.Port);
                await PublishRaidBoardAsync(raid, seat.Port);
                await PublishRaidDirectoryAsync(seat.Port, members[0]);
            }
        }
    }

    // 進城後若有保留席，發歸隊提示 N823+N2034（dof RejoinNotices），等 C660。
    private async Task OfferRaidRejoinAsync(GameSession s)
    {
        try
        {
            if (s.Selected == null || s.Anton != null || !IsAnyRaidChannel(s)) return;
            await PurgeExpiredRaidSeatsAsync();
            if (!_retainedRaidSeats.TryGetValue(s.Selected.Id, out var seat) ||
                seat.Account != s.Account || seat.Port != s.GamePort) return;
            var raid = seat.Raid;
            var channel = ChannelGroupId(s);
            var n823 = new List<byte>();
            Wire.PutU32(n823, raid.Id); Wire.PutU16(n823, 0); n823.Add(0);
            await SendToSessionAsync(s, 0, 823, n823.ToArray(), "raid-rejoin-offer823");
            var n2034 = new List<byte>();
            Wire.PutU32(n2034, raid.Id); Wire.PutU32(n2034, raid.RaidType);
            Wire.PutU16(n2034, 0); n2034.Add(channel.Group); Wire.PutU32(n2034, channel.Id);
            await SendToSessionAsync(s, 0, 2034, n2034.ToArray(), "raid-rejoin-offer2034");
            _log.Write($"DIAG raid-rejoin-offer char={s.Selected.Id} raid={raid.Id}");
        }
        catch (Exception ex) { _log.Write($"DIAG raid-rejoin-offer-error {ex.GetType().Name} {ex.Message}"); }
    }

    // C660 歸隊：還原攻堅隊/戰局/小隊，已扣票不重扣，扣票前掉線者補扣。
    private async Task<bool> TryRestoreRaidSeatAsync(GameSession s, uint raidId)
    {
        await PurgeExpiredRaidSeatsAsync();
        if (s.Selected == null || !_retainedRaidSeats.TryGetValue(s.Selected.Id, out var seat) ||
            seat.Raid.Id != raidId || seat.Account != s.Account || seat.Port != s.GamePort)
            return false;
        await _partyGate.WaitAsync();
        try
        {
            var raid = seat.Raid;
            bool firstBack = RaidSessionsFor(raid, seat.Port).Length == 0;
            s.Anton = raid;
            s.RaidWaiting = false;
            s.AntonVisitToken = Guid.Empty;
            s.SpecialPartyMode = seat.SpecialPartyMode;
            s.Ozma = seat.Ozma; s.Prey = seat.Prey; s.Sirocco = seat.Sirocco; s.CosmoFiend = seat.CosmoFiend;
            s.OzmaRewards = seat.OzmaRewards; s.PreyRewards = seat.PreyRewards;
            s.SiroccoRewards = seat.SiroccoRewards; s.CosmoFiendRewards = seat.CosmoFiendRewards;
            s.SpecialRunKind = seat.RunKind;
            if (!raid.MemberOrder.Contains(s.Selected.Id)) raid.MemberOrder.Add(s.Selected.Id);
            if (seat.Squad != 0) raid.Squads[s.Selected.Id] = seat.Squad;
            // 回原小隊實體 PartyHub；小隊已空則新建並更新對照表。
            if (s.PartyId != 0) { _parties.Leave(s.PartyId, s.Account); s.PartyId = 0; }
            uint partyId = 0;
            if (seat.Squad != 0 && raid.SquadParties.TryGetValue(seat.Squad, out uint known) &&
                _parties.Members(known).Count > 0)
                partyId = known;
            else if (seat.PartyId != 0 && _parties.Members(seat.PartyId).Count > 0)
                partyId = seat.PartyId;
            s.PartyId = _parties.Join(partyId, s.Account, (uint)s.Selected.Id).PartyId;
            if (seat.Squad != 0) raid.SquadParties[seat.Squad] = s.PartyId;
            if (seat.RunKind is 8 or 9 or 10 or 12)
            {
                s.SpecialRunPartyId = s.PartyId;
                int count = _parties.Members(s.PartyId).Count;
                s.SpecialRunMembers = count;
                foreach (var entry in _parties.Members(s.PartyId))
                    if (_online.TryGetValue((int)entry.Item2, out var mate) && mate.Anton == raid)
                        mate.SpecialRunMembers = count;
            }
            // 補扣：全團已扣票而本人不在名單時單獨扣同一張；扣不到就拆席。
            var admission = ActiveAdmission(s);
            if (admission is { Paid: > 0 } && !admission.HasMember(s.Selected.Id, s.Account))
            {
                if (!admission.ChargeLate(_store, s.Selected, DateTimeOffset.UtcNow, out var receipt))
                {
                    _retainedRaidSeats.Remove(s.Selected.Id);
                    await DetachRaidMemberAsync(s, raid, kicked: false);
                    await ActivityFeedbackAsync(s.Stream, s, "歸隊失敗：入場材料或次數不足，已離開攻堅隊。");
                    return false;
                }
                if (receipt != null) ApplyTicketRow(s, receipt.Rows[0]);
                _log.Write($"DIAG raid-rejoin-late-charge char={s.Selected.Id} raid={raid.Id}");
            }
            _retainedRaidSeats.Remove(s.Selected.Id);
            raid.DisconnectedAt = 0;
            if (firstBack && raid.CharacterId != s.Selected.Id)
            {
                // 全員掉線後首位歸隊者接任團長（dof 同規則）。
                raid.CharacterId = s.Selected.Id;
                raid.MemberOrder.Remove(s.Selected.Id);
                raid.MemberOrder.Insert(0, s.Selected.Id);
            }
            _log.Write($"DIAG raid-rejoin char={s.Selected.Id} raid={raid.Id} squad={seat.Squad} kind={seat.RunKind} party={s.PartyId}");
            await SendAsync(s.Stream, s, 1, 660, Packets.Ack(), "raid-rejoin660");
            await SendToSessionAsync(s, 0, 9, NativePartyInfo(s), "raid-rejoin-squad9");
            await AntonProjectAsync(s.Stream, s, create: true);
            if (IsModernRaidChannel(s) && raid.State == AntonState.Fighting)
            {
                var (timer, remaining) = RaidTimerFor(s);
                if (timer != null)
                {
                    await SendAsync(s.Stream, s, 0, 583, timer, "raid-rejoin-timer583");
                    await SendAsync(s.Stream, s, 0, 584, AntonPackets.Remaining(0, remaining), "raid-rejoin-remain584");
                }
            }
            await PublishRaidBoardAsync(raid, seat.Port, restoreFor: s);
            foreach (var member in RaidSessionsFor(raid, seat.Port).Where(m => m != s))
                await AntonProjectAsync(member.Stream, member, create: true);
            await PublishRaidDirectoryAsync(seat.Port, s);
            return true;
        }
        finally { _partyGate.Release(); }
    }

    // C825 搜尋招募中的攻堅隊：body[0]=1 關窗不回；body[9]=職業篩選，
    // 標題 U32 長度在偏移 13（dof ReadRecruitmentSearch）。
    private async Task HandleRaidSearchAsync(GameSession s, byte[] body)
    {
        if (body.Length >= 1 && body[0] == 1) return;
        if (!CurrentPlayer(s) || !IsAnyRaidChannel(s) || body.Length < 17 || body[0] != 0 || body[9] > 7)
        {
            await SendAsync(s.Stream, s, 1, 825, Packets.Fail(20), "raid-search-rejected825");
            return;
        }
        uint offset = BitConverter.ToUInt32(body, 1);
        byte roles = body[9];
        int off = 13;
        string title;
        try { title = ReadAntonStr(body, ref off); }
        catch (InvalidDataException)
        {
            await SendAsync(s.Stream, s, 1, 825, Packets.Fail(20), "raid-search-title825");
            return;
        }
        await PurgeExpiredRaidSeatsAsync();
        var matches = ChannelRaidsFor(s)
            .Where(entry => entry.Item1.State == AntonState.Recruiting &&
                            (entry.Item1.RecruitRoles & roles) != 0 &&
                            (title.Length == 0 || entry.Item1.Title.Contains(title, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(entry => entry.Item1.Id).ToArray();
        uint clamped = Math.Min((uint)matches.Length, offset);
        var page = matches.Skip((int)clamped).Take(33)
            .Select(entry => (entry.Item1, entry.Item2, RaidRoster(s, entry.Item1).Length)).ToArray();
        await SendAsync(s.Stream, s, 0, 743,
            AntonPackets.SearchResults((uint)matches.Length, clamped, page), "raid-search743");
        _log.Write($"DIAG raid-search char={s.Selected.Id} roles={roles} matches={matches.Length}");
    }

    // C814 申請加入：每行 5B（channel、團號 U16、group、附加），
    // 尾段 U32+U16+撤回旗標（dof ReadApplication）。團號重組與本版
    // raid Id 佈局一致：channelId<<24 | group<<16 | charId 低 16 位。
    private async Task HandleRaidApplyAsync(GameSession s, byte[] body)
    {
        async Task Deny() => await SendAsync(s.Stream, s, 1, 814, Packets.Fail(20), "raid-apply-rejected814");
        if (!CurrentPlayer(s) || s.Phase != "Town" || !IsAnyRaidChannel(s) || s.Anton != null ||
            _retainedRaidSeats.ContainsKey(s.Selected.Id) ||
            body.Length < 1 || body[0] is < 1 or > 20)
        { await Deny(); return; }
        int count = body[0];
        int length = 8 + 5 * count;
        if (body.Length < length || body.Skip(length).Any(b => b != 0) || body[length - 1] > 1)
        { await Deny(); return; }
        bool withdraw = body[length - 1] == 1;
        var keys = new List<uint>();
        for (int i = 0; i < count; i++)
        {
            var row = body.AsSpan(1 + 5 * i, 5);
            if (row[0] == 0) { await Deny(); return; }
            uint key = ((uint)row[3] << 24) | ((uint)row[0] << 16) | BitConverter.ToUInt16(body, 1 + 5 * i + 1);
            if (keys.Contains(key)) { await Deny(); return; }
            keys.Add(key);
        }
        await _partyGate.WaitAsync();
        try
        {
            if (withdraw)
            {
                foreach (var key in _raidInvites.Where(x => x.Value.From == s && x.Value.Application &&
                             keys.Contains(x.Value.Raid.Id)).Select(x => x.Key).ToArray())
                {
                    var invite = _raidInvites[key];
                    _raidInvites.Remove(key);
                    if (invite.ViaBoard)
                        await SendApplicantNoticeAsync(invite.To, s, removed: true);
                }
                await SendAsync(s.Stream, s, 1, 814, Packets.Ack(), "raid-apply-withdraw814");
                return;
            }
            if (s.PartyId != 0) { await Deny(); return; }
            var targets = new List<(AntonRaid Raid, GameSession Leader)>();
            foreach (uint key in keys)
            {
                var entry = ChannelRaidsFor(s).FirstOrDefault(e => e.Item1.Id == key);
                if (entry.Item1 == null || entry.Item1.State != AntonState.Recruiting ||
                    RaidRoster(s, entry.Item1).Length +
                        _retainedRaidSeats.Values.Count(seat => seat.Raid == entry.Item1) >= RaidCapacity(s) ||
                    !_online.TryGetValue(entry.Item1.CharacterId, out var leader) ||
                    leader.Anton != entry.Item1 || leader == s)
                { await Deny(); return; }
                if (_raidInvites.TryGetValue(leader.Selected.Id, out var pending) && pending.From != s)
                { await Deny(); return; }
                if (pending == null) targets.Add((entry.Item1, leader));
            }
            foreach (var (raid, leader) in targets)
            {
                _raidInvites[leader.Selected.Id] =
                    new RaidInvite(s, leader, raid, Application: true, DateTime.UtcNow.AddSeconds(60), ViaBoard: true);
                if (!leader.KnownTownActors.ContainsKey(s.Selected.Id))
                    await SendTownPeerInfoAsync(leader, s);
                await SendApplicantNoticeAsync(leader, s, removed: false);
            }
            await SendAsync(s.Stream, s, 1, 814, Packets.Ack(), "raid-apply814");
            _log.Write($"DIAG raid-apply char={s.Selected.Id} targets={targets.Count}");
        }
        finally { _partyGate.Release(); }
    }

    private async Task SendApplicantNoticeAsync(GameSession leader, GameSession applicant, bool removed)
    {
        var channel = ChannelGroupId(leader);
        uint coins = (uint)Math.Max(0, CharStore.GetGold(applicant.Selected));
        await SendToSessionAsync(leader, 0, 745,
            AntonPackets.Applicant(applicant.Selected, channel.Group, channel.Id, coins, removed),
            removed ? "raid-applicant-removed745" : "raid-applicant745");
    }
}
