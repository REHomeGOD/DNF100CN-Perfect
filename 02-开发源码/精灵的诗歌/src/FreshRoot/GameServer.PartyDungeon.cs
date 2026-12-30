using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
namespace FreshRoot;
// Ordinary (non-special-run) party dungeon: the leader's C16 SELECT_DUNGEON
// fans out to every member through the same case-16 path a solo player uses,
// so each member is checked and charged individually (entry counts, tickets,
// fatigue, story gate, fame). Packet numbers match 95JP/110cn CMD table
// (15 ENTER_SELECT_DUNGEON, 16 SELECT_DUNGEON, 37 FINISH_LOADING,
// 39 DIE_MONSTER, 45 MOVE_MAP, 46 SET_PLAY_RESULT): no conversion needed.
// C45/C39 fan out the same way special parties already do, which puts the
// whole party in one instance: same rooms, shared boss-clear noti31, each
// member's own C46 settlement over the shared card round.
public sealed partial class GameServer
{
    // Pure gate for selftest: returns a denial reason or null when the party
    // may enter. members[i] = (town phase, same town/area as leader, fatigue).
    internal static string OrdinaryPartyEntryDenial(bool leader, int roster, int online,
        (bool Town, bool SameArea, int Fatigue)[] members, bool freeFatigue, bool freeEntry)
    {
        if (!leader) return "leader-only";
        if (online != roster || members.Length != roster) return "member-offline";
        if (members.Any(m => !m.Town)) return "member-not-town";
        if (members.Any(m => !m.SameArea)) return "member-not-here";
        if (!freeFatigue && !freeEntry && members.Any(m => m.Fatigue <= 0)) return "member-fatigue";
        return null;
    }
    // Door readiness: C45 MOVE_MAP carries only the target grid cell, no
    // position. Live evidence 2026-12-25 (dungeon 3, three members at the
    // door in the screenshot): only the leader's client ever sent C45
    // (19:57:00 ready=1/3, members silent for the full 60s wait, then
    // 1/2 after one left; the room was already cleared and a member
    // crossed fine alone once the leader disconnected). The client only
    // lets the party leader/host issue MOVE_MAP, and only once the party
    // is gathered at the door, so the leader's C45 IS the all-at-door
    // evidence: it carries every living and dead member in the room.
    // A non-leader C45 (desync, leader elsewhere) still registers as
    // ready and waits for the carrier; dead members never block.
    internal static bool PartyDoorComplete((bool InRoom, bool Dead, bool Ready)[] members)
    {
        var required = members.Where(m => m.InRoom && !m.Dead).ToArray();
        return required.Length > 0 && required.All(m => m.Ready);
    }
    // Carrier = first roster member alive in the sender's room (the
    // leader normally; the next living member when the leader is dead
    // or in another room). Only the carrier's C45 carries the room.
    internal static int PartyDoorCarrier((bool InRoom, bool Dead)[] roster)
    {
        for (int i = 0; i < roster.Length; i++)
            if (roster[i].InRoom && !roster[i].Dead) return i;
        return -1;
    }
    private const int PartyDoorWaitSeconds = 60;

    // Settlement return: after the clear, the leader's confirmed C72
    // town-bound choice (1 select dungeon / 2 town / 3, the choices the
    // generic case-72 sends to town; 0 is retry/continue and stays on its
    // own branches) or a post-settlement C42 exit pulls every member who
    // cleared the same dungeon back to town with the leader. A member
    // returning first is not the leader, so nobody is pulled. Preview
    // (body[0]==2) never moves anyone.
    internal static bool PartyLeaderReturn(bool leader, ushort op, byte[] body,
        bool published, bool inDungeon)
    {
        if (!leader || !published || !inDungeon) return false;
        if (op == 42) return body.Length == 0;
        return op == 72 && body.Length is 2 or 3 && body[0] == 1 &&
            body[1] is >= 1 and <= 3;
    }
    // A follower must still be in the cleared dungeon with a settlement
    // of their own to finish; members already in town (returned first),
    // in another dungeon, or who never cleared are left alone.
    internal static bool PartyReturnFollower(bool inDungeon, bool sameDungeon,
        bool settled, bool specialRun)
        => inDungeon && sameDungeon && settled && !specialRun;
    // Individual dungeon exit: a member who returns to town while
    // teammates are still in the dungeon auto-leaves the party (the
    // remaining members keep playing; a new leader/host is refreshed
    // to them). When the whole party is back in town together (leader
    // settlement pull, or a town-formed party) nobody leaves, so the
    // party can run again. A lone roster entry dissolves on return.
    internal static bool PartyAutoLeaveGate(int roster, bool othersInDungeon, bool specialRun)
        => !specialRun && roster >= 1 && (roster == 1 || othersInDungeon);

    public static string PartyDungeonSelfTest()
    {
        var okMembers = new[] { (true, true, 100), (true, true, 50) };
        bool ok = OrdinaryPartyEntryDenial(true, 2, 2, okMembers, false, false) == null;
        bool nonLeader = OrdinaryPartyEntryDenial(false, 2, 2, okMembers, false, false) == "leader-only";
        bool offline = OrdinaryPartyEntryDenial(true, 2, 1, okMembers, false, false) == "member-offline";
        bool notTown = OrdinaryPartyEntryDenial(true, 2, 2,
            new[] { (true, true, 100), (false, true, 50) }, false, false) == "member-not-town";
        bool notHere = OrdinaryPartyEntryDenial(true, 2, 2,
            new[] { (true, true, 100), (true, false, 50) }, false, false) == "member-not-here";
        bool tired = OrdinaryPartyEntryDenial(true, 2, 2,
            new[] { (true, true, 100), (true, true, 0) }, false, false) == "member-fatigue";
        bool freeOk = OrdinaryPartyEntryDenial(true, 2, 2,
            new[] { (true, true, 0), (true, true, 0) }, true, false) == null;
        // Carrier: leader alive in room carries; dead leader passes to
        // the next living member; leader elsewhere does not carry this
        // room; nobody alive in room, no carrier.
        bool carrier = PartyDoorCarrier(new[] { (true, false), (true, false), (true, false) }) == 0
            && PartyDoorCarrier(new[] { (true, true), (true, false), (true, false) }) == 1
            && PartyDoorCarrier(new[] { (false, false), (true, false) }) == 1
            && PartyDoorCarrier(new[] { (true, true), (false, false) }) == -1;
        bool move = PartyDoorComplete(new[] { (true, false, true), (true, false, true) })
            && !PartyDoorComplete(new[] { (true, false, true), (true, false, false) })
            && PartyDoorComplete(new[] { (true, false, true), (true, true, false) })
            && PartyDoorComplete(new[] { (true, false, true), (false, false, false) })
            && !PartyDoorComplete(new[] { (true, true, false), (false, false, false) });
        // Borrowed leader route (dungeon 3, quest 3145, 76121 -> 76122):
        // borrower SirocoChainQuest=0 must still pass the door gate in a
        // party, must not pass solo, and a non-door jump stays denied.
        var route = new SirocoQuestChain.Layout(3145, 3, 76121, 76122, 0,
            new[] { new SirocoQuestChain.Room(76121, 2, 0, false),
                    new SirocoQuestChain.Room(76122, 3, 0, false),
                    new SirocoQuestChain.Room(76123, 4, 0, false) });
        var borrower = new GameSession { PartyId = 1, DungeonId = 3, MapId = 76121,
            SirocoChainQuest = 0, ActiveDungeonRoute = route };
        bool borrowedDoor = StoryRouteDoors.CanMove(borrower, route, route.Rooms[1]);
        borrower.PartyId = 0;
        bool soloBorrowedDenied = !StoryRouteDoors.CanMove(borrower, route, route.Rooms[1]);
        borrower.PartyId = 1;
        bool jumpDenied = !StoryRouteDoors.CanMove(borrower, route, route.Rooms[2]);
        // Settlement return follow: leader C72 choice 1/2/3 and C42 pull
        // the party; member-first, preview, retry choice 0 and an
        // unpublished leader never do. Followers must be settled in the
        // same dungeon; already-town / unsettled / elsewhere stay put.
        bool leaderReturn = PartyLeaderReturn(true, 72, new byte[] { 1, 2, 1 }, true, true)
            && PartyLeaderReturn(true, 72, new byte[] { 1, 1 }, true, true)
            && PartyLeaderReturn(true, 42, Array.Empty<byte>(), true, true);
        bool memberReturnSolo = !PartyLeaderReturn(false, 72, new byte[] { 1, 2, 1 }, true, true)
            && !PartyLeaderReturn(false, 42, Array.Empty<byte>(), true, true);
        bool previewRetrySolo = !PartyLeaderReturn(true, 72, new byte[] { 2, 2, 1 }, true, true)
            && !PartyLeaderReturn(true, 72, new byte[] { 1, 0, 1 }, true, true)
            && !PartyLeaderReturn(true, 72, new byte[] { 1, 2, 1 }, false, true)
            && !PartyLeaderReturn(true, 42, new byte[] { 1 }, true, true);
        bool followerGate = PartyReturnFollower(true, true, true, false)
            && !PartyReturnFollower(false, true, true, false)
            && !PartyReturnFollower(true, true, false, false)
            && !PartyReturnFollower(true, false, true, false)
            && !PartyReturnFollower(true, true, true, true);
        // Boss-room adds (dungeon 1000 boss map 58596: boss 453 + 13
        // adds): last boss death clears every remaining add; an add
        // death, a living boss, or an already-cleared room clears none.
        var bossRoom = Packets.BaseRoomMonsters(58596);
        bool bossAdds = BossClearAddTargets(58596, bossRoom,
                new HashSet<uint> { 453 }, 453).Length == 13
            && BossClearAddTargets(58596, bossRoom,
                new HashSet<uint> { 451 }, 451).Length == 0
            && BossClearAddTargets(58596, bossRoom,
                new HashSet<uint> { 453, 451, 452 }, 453).Length == 11
            && BossClearAddTargets(58596, bossRoom,
                new HashSet<uint>(bossRoom.Select(m => (uint)m.Item1)), 453).Length == 0;
        bool autoLeave = PartyAutoLeaveGate(3, true, false)
            && !PartyAutoLeaveGate(3, false, false)
            && PartyAutoLeaveGate(1, false, false)
            && !PartyAutoLeaveGate(2, true, true)
            && !PartyAutoLeaveGate(0, true, false);
        bool pass = ok && nonLeader && offline && notTown && notHere && tired && freeOk && carrier && move
            && borrowedDoor && soloBorrowedDenied && jumpDenied
            && leaderReturn && memberReturnSolo && previewRetrySolo && followerGate && bossAdds && autoLeave;
        return $"party-dungeon-selftest {(pass ? "PASS" : "FAIL")} ok={ok} nonLeader={nonLeader} offline={offline} notTown={notTown} notHere={notHere} tired={tired} freeOk={freeOk} carrier={carrier} move={move} borrowedDoor={borrowedDoor} soloBorrowedDenied={soloBorrowedDenied} jumpDenied={jumpDenied} leaderReturn={leaderReturn} memberReturnSolo={memberReturnSolo} previewRetrySolo={previewRetrySolo} followerGate={followerGate} bossAdds={bossAdds} autoLeave={autoLeave}";
    }

    private async Task<bool> RouteOrdinaryPartyAsync(Stream stream, GameSession s, string remote, ushort op, byte[] body)
    {
        if (_specialDispatch.Value == s || op is not (16 or 45 or 39 or 72 or 42)) return false;
        if (s.PartyId == 0 || s.SpecialRunPartyId != 0 || s.SpecialRunKind != 0 || s.MiangRun != null) return false;
        if (!CurrentPlayer(s) || DuelChannel(s) || IsAnyRaidChannel(s)) return false;
        var roster = _parties.Members(s.PartyId);
        if (roster.Count < 2) return false;
        await _partyGate.WaitAsync();
        try
        {
            var party = SpecialMembers(s);
            bool leader = party.Length > 0 && party[0] == s;
            if (op == 16) return await OrdinaryPartyEnterAsync(stream, s, remote, body, roster.Count, party, leader);
            if (op == 45) return await OrdinaryPartyMoveAsync(stream, s, remote, body);
            if (op is 72 or 42) return await OrdinaryPartyReturnAsync(stream, s, remote, op, body, roster);
            // C39: only fan out while the whole party shares this room; a
            // member who left or desynced keeps the existing solo handling.
            if (party.Length != roster.Count || party.Any(p =>
                p.Phase != "Dungeon" || p.DungeonId != s.DungeonId || p.MapId != s.MapId)) return false;
            foreach (var p in party) await SpecialDispatchAsync(p, remote, op, body);
            return true;
        }
        finally { _partyGate.Release(); }
    }

    // Solo-run states keep their own settlement/exit handling, as in
    // OrdinaryPartyMoveAsync; a party roster alone does not make them
    // ordinary party dungeons.
    private static bool PartySoloRunState(GameSession p)
        => p.Altar != null || p.SoulRush != null || p.Grave != null || p.Land != null ||
           p.Dazzle != null || p.SoulTournament != null || p.ForestRun != null ||
           p.GrowthRun != null || p.AccelerationRun != null;

    // Finish one member's own settlement before they are pulled to town:
    // publish it if their C46 never arrived (lag/AFK on the result
    // board), then claim the free card (with the linked lower card) even
    // if they never opened the card layout. Returns a skip reason, or
    // null when their rewards are secured. A member who cannot finish
    // (settlement save failed, bag full) is left in the dungeon to
    // settle and return themselves instead of losing the reward.
    private async Task<string> EnsurePartyReturnReadyAsync(GameSession p, string remote)
    {
        if (!p.SettlementPublished)
        {
            if (!p.SettlementStarted) return "not-settled";
            await SpecialDispatchAsync(p, remote, 46, Array.Empty<byte>());
            if (!p.SettlementPublished) return "settle-unpublished";
        }
        if (!p.FreeCardClaimed && (p.CardEquipment != 0 || p.TayberrsSettlement))
        {
            p.CardLayoutReady = true;
            if (!await ClaimFreeCardAsync(p.Stream, p, "party-return", linkPaid: true))
                return "card-unclaimed";
            await SendCardOwnersAsync(p.Stream, p);
        }
        return null;
    }

    // Caller holds _partyGate. Leader settlement return pulls the whole
    // cleared party to town; member-first return falls through to the
    // solo case-72/42 handling and pulls nobody.
    private async Task<bool> OrdinaryPartyReturnAsync(Stream stream, GameSession s, string remote,
        ushort op, byte[] body, List<(string, uint)> roster)
    {
        bool leader = roster.Count > 0 && s.Selected != null && roster[0].Item2 == (uint)s.Selected.Id;
        if (!PartyLeaderReturn(leader, op, body, s.SettlementPublished, s.Phase == "Dungeon"))
            return false;
        if (PartySoloRunState(s) || LukeNormal.Continuing(s) || RubyFloor03.Managed(s.DungeonId) ||
            TutorialCatalog.IsTutorial(s.DungeonId) || SpecialDungeons.Find(s.DungeonId) != null)
            return false;
        var followers = PartySessions(s).Where(p => p != s &&
            PartyReturnFollower(p.Phase == "Dungeon", p.DungeonId == s.DungeonId,
                p.SettlementStarted || p.SettlementPublished,
                p.SpecialRunKind != 0 || p.SpecialRunPartyId != 0 || p.MiangRun != null) &&
            !PartySoloRunState(p)).ToArray();
        if (followers.Length == 0) return false; // solo return, unchanged
        byte choice = op == 72 ? body[1] : (byte)2;
        // The leader's own card first: if it cannot be claimed (bag
        // full) nobody moves, matching the solo card-full case-72.
        if (await EnsurePartyReturnReadyAsync(s, remote) is { } leaderSkip)
        {
            _log.Write($"DIAG party-return-abort leader={s.Selected?.Id} party={s.PartyId} dungeon={s.DungeonId} op={op} reason={leaderSkip}");
            if (op == 72)
                await SendAsync(stream, s, 1, 72, new byte[] { 0, 22, 0, choice }, "party-return-card-full72");
            await ActivityFeedbackAsync(stream, s,
                "组队副本 · 你的结算翻牌奖励尚未领取（背包已满），全队未回城；请清理背包后再回城。");
            return true;
        }
        var pulled = new List<GameSession>();
        var skipped = new List<GameSession>();
        foreach (var p in followers)
        {
            if (await EnsurePartyReturnReadyAsync(p, remote) is { } skip)
            {
                skipped.Add(p);
                _log.Write($"DIAG party-return-skip char={p.Selected?.Id} party={s.PartyId} dungeon={s.DungeonId} reason={skip}");
                await ActivityFeedbackAsync(p.Stream, p,
                    "组队副本 · 队长已回城，你的结算奖励尚未完成（背包已满或结算未保存），请处理后自行回城，奖励不会丢。");
                continue;
            }
            // Same packets as the member's own settlement return: the
            // C72 choice ack, then the case-42 town teardown (which
            // retries the linked lower card on exit).
            p.PartyDoorReady = null;
            await SendAsync(p.Stream, p, 1, 72, new byte[] { 1, 1, choice }, "party-return-ack72");
            // Whole-party return: no per-member auto-leave while the
            // leader is still inside (handled once below).
            p.SuppressPartyAutoLeave = true;
            try { await SpecialDispatchAsync(p, remote, 42, Array.Empty<byte>()); }
            finally { p.SuppressPartyAutoLeave = false; }
            if (p.Phase == "Town") pulled.Add(p);
            else
            {
                skipped.Add(p);
                _log.Write($"DIAG party-return-partial char={p.Selected?.Id} party={s.PartyId} dungeon={s.DungeonId} phase={p.Phase}");
            }
        }
        _log.Write($"DIAG party-return leader={s.Selected?.Id} party={s.PartyId} dungeon={s.DungeonId} op={op} choice={choice} pulled=[{string.Join(",", pulled.Select(p => p.Selected?.Id))}] skipped=[{string.Join(",", skipped.Select(p => p.Selected?.Id))}]");
        if (skipped.Count > 0)
            await ActivityFeedbackAsync(stream, s,
                $"组队副本 · 队员 {string.Join("、", skipped.Select(p => p.Selected?.Id))} 结算奖励尚未完成，已留在副本自行回城，其余队员已跟随回城。");
        s.PartyDoorReady = null;
        // Leader last, with the same ack+exit the followers got (the
        // generic case-72 claim/ack is already done above; dispatching
        // the original C72 could still hit its FreeCardClaimed gate on
        // no-card maps and strand the leader after the party left).
        if (op == 72)
            await SendAsync(stream, s, 1, 72, new byte[] { 1, 1, choice }, "party-return-leader-ack72");
        s.SuppressPartyAutoLeave = true;
        try { await SpecialDispatchAsync(s, remote, 42, Array.Empty<byte>()); }
        finally { s.SuppressPartyAutoLeave = false; }
        // Members left behind in the dungeon keep the party (new
        // leader/host refreshed to them); everyone already back in
        // town auto-leaves so the town party cannot drag the dungeon
        // members into its next entry. Nobody skipped: party intact.
        if (s.Phase == "Town" && skipped.Any(p => p.Phase is "Dungeon" or "DungeonSelect"))
        {
            foreach (var p in pulled)
                if (p.PartyId != 0) await RemoveFromPartyLockedAsync(p, "settlement-return-teammates-in-dungeon");
            if (s.PartyId != 0) await RemoveFromPartyLockedAsync(s, "settlement-return-teammates-in-dungeon");
        }
        return true;
    }

    // Caller holds _partyGate. Remove one member from their party,
    // tell them, and refresh the remaining roster (in-dungeon members
    // only get N9 + host N26 from RefreshPartyRosterAsync, so their
    // run is undisturbed; the next roster member becomes leader/host).
    private async Task<List<(string, uint)>> RemoveFromPartyLockedAsync(GameSession s, string reason)
    {
        uint oldParty = s.PartyId;
        var remaining = _parties.Leave(oldParty, s.Account);
        s.PartyId = 0;
        s.PartyDoorReady = null;
        _log.Write($"DIAG party-auto-leave char={s.Selected?.Id} party={oldParty} reason={reason} remaining=[{string.Join(",", remaining.Select(m => m.Item2))}]");
        if (CurrentPlayer(s) && s.Stream != null)
            await SendToSessionAsync(s, 0, 9, NativePartyRemoval(s, oldParty), "party-auto-leave9");
        await RefreshPartyRosterAsync(remaining, "party-auto-leave");
        var anchor = remaining.Select(m => _online.TryGetValue((int)m.Item2, out var a) ? a : null)
            .FirstOrDefault(a => a != null);
        await PartyDoorMemberGoneLockedAsync(s, anchor);
        return remaining;
    }

    // Dungeon exit teardown (case 42) hook: an ordinary-party member
    // back in town auto-leaves while teammates are still in the
    // dungeon. Special runs/raids keep their own membership handling,
    // and the leader settlement pull suppresses this per member.
    private async Task AutoLeavePartyOnTownReturnAsync(GameSession s)
    {
        if (s.PartyId == 0 || s.SuppressPartyAutoLeave || !CurrentPlayer(s) || s.Phase != "Town") return;
        if (s.SpecialRunKind != 0 || s.SpecialRunPartyId != 0 || s.MiangRun != null ||
            DuelChannel(s) || IsAnyRaidChannel(s)) return;
        // 队伍流程代发的包已经持有 _partyGate（不可重入），离队由该流程自己处理。
        if (_specialDispatch.Value == s) return;
        await _partyGate.WaitAsync();
        try
        {
            if (s.PartyId == 0 || s.SuppressPartyAutoLeave) return;
            var roster = _parties.Members(s.PartyId);
            if (!roster.Any(m => m.Item2 == (uint)s.Selected.Id)) return;
            bool othersInDungeon = PartySessions(s).Any(p => p != s &&
                p.Phase is "Dungeon" or "DungeonSelect");
            if (!PartyAutoLeaveGate(roster.Count, othersInDungeon, specialRun: false)) return;
            await RemoveFromPartyLockedAsync(s,
                roster.Count == 1 ? "town-return-alone" : "town-return-teammates-in-dungeon");
        }
        finally { _partyGate.Release(); }
    }

    private async Task<bool> OrdinaryPartyEnterAsync(Stream stream, GameSession s, string remote,
        byte[] body, int roster, GameSession[] party, bool leader)
    {
        if (body.Length < 5 || body[4] > 4) return false; // case 16 rejects it
        uint dungeon = BitConverter.ToUInt32(body, 0);
        // Tutorials stay solo; special-run dungeons keep their own admission.
        if (TutorialCatalog.IsTutorial(dungeon) || SpecialDungeons.Find(dungeon) != null) return false;
        async Task<bool> Deny(string reason, string message)
        {
            _log.Write($"DIAG party-enter-denied leader={s.Selected?.Id} party={s.PartyId} dungeon={dungeon} reason={reason} members=[{string.Join(",", party.Select(p => $"{p.Selected?.Id}:{p.Phase}/{p.Town}/{p.Area}"))}] roster={roster}");
            await SendAsync(stream, s, 1, 16, Packets.Fail(20), "party-enter-denied16");
            await ActivityFeedbackAsync(stream, s, message);
            return true;
        }
        var gate = OrdinaryPartyEntryDenial(leader, roster, party.Length,
            party.Select(p => (p.Phase == "Town", p.Town == s.Town && p.Area == s.Area,
                p.Selected == null ? 0 : CharStore.GetFatigue(p.Selected))).ToArray(),
            GmPanelRates.FreeFatigue, StoryEntry.FreeEntry(dungeon));
        if (gate != null)
            return await Deny(gate, gate switch
            {
                "leader-only" => "组队副本 · 请由队长选择地下城。",
                "member-offline" => "组队副本 · 有队员不在线或不在本频道，无法全队进入。",
                "member-not-town" => "组队副本 · 有队员不在城镇（可能还在副本或结算中），请等全队回城后再进。",
                "member-not-here" => "组队副本 · 请全队到同一区域集合后再由队长选图。",
                _ => "组队副本 · 有队员疲劳不足，无法全队进入。"
            });
        // Per-member admission pre-checks, before anyone is charged: story
        // gate/level/party-size/fatigue, fame (already whole-party), and the
        // counted entries whose own check is side-effect free.
        foreach (var p in party)
        {
            var admission = StoryEntry.ForSelection(p.Selected, dungeon) ?? StoryEntry.Linked(dungeon);
            if (admission != null && StoryEntry.Check(p, admission, party.Length, body[4]) is { } denial)
                return await Deny($"story-{denial}-char{p.Selected.Id}",
                    $"组队副本 · 队员 {p.Selected.Id} 不满足入场条件（{denial}），全队未进入、未扣除。");
            if (CharStore.GetTayberrsEntryRule(dungeon) is not null &&
                (CharStore.CheckTayberrsC16Entry(p.Selected, dungeon, body[4], party.Length,
                    p.SpecialRunKind != 0 || p.SpecialRunPartyId != 0 || p.ClassicHellRequested)
                    != CharStore.TayberrsC16Decision.Ready ||
                 CharStore.PlanTayberrsEntry(p.Selected, dungeon)==null))
                return await Deny($"tayberrs-char{p.Selected.Id}",
                    $"組隊副本 · 隊員 {p.Selected.Id} 不滿足泰波爾斯入場條件（等級、難度、人數、門票或疲勞），全隊未進入、未扣除。");
            if (dungeon == CharStore.WisdomDungeon &&
                !CharStore.CanEnterWisdom(p.Selected, body[4], FestivalDiscount(p), Activities, JewelDungeonBonus(p, dungeon, 18)))
                return await Deny($"wisdom-char{p.Selected.Id}",
                    $"组队副本 · 队员 {p.Selected.Id} 智慧的引导次数或材料不足，全队未进入、未扣除。");
            if (WatcherDungeons.Handles(dungeon) &&
                !CharStore.CanEnterWatcher(p.Selected, dungeon, body[4], FestivalDiscount(p), Activities, JewelDungeonBonus(p, dungeon, 18)))
                return await Deny($"watcher-char{p.Selected.Id}",
                    $"组队副本 · 队员 {p.Selected.Id} 入场次数或材料不足，全队未进入、未扣除。");
            var rule = EpicQuests.DungeonEntry(dungeon);
            if (rule != null && (p.Selected.Level < rule.Min ||
                !GmPanelRates.FreeFatigue && CharStore.GetFatigue(p.Selected) < GmPanelRates.Cost(rule.Fatigue)))
                return await Deny($"entry-rule-char{p.Selected.Id}",
                    $"组队副本 · 队员 {p.Selected.Id} 等级或疲劳不足，全队未进入、未扣除。");
        }
        if (!MeetsStoryFame(s, dungeon))
            return await Deny("fame", "组队副本 · 有队员名望不足，全队未进入、未扣除。");
        _log.Write($"DIAG party-enter party={s.PartyId} dungeon={dungeon} difficulty={body[4]} members=[{string.Join(",", party.Select(p => p.Selected.Id))}]");
        foreach (var p in party)
        {
            // Same selector prime the special-party fan-out uses, then the
            // member's own case-16 entry (own counts/fatigue/tickets).
            await SendAsync(p.Stream, p, 0, 27, new byte[47], "party-enter-selector27");
            await SpecialDispatchAsync(p, remote, 16, body);
        }
        var failed = party.Where(p => p.Phase != "DungeonSelect").Select(p => p.Selected.Id).ToArray();
        if (failed.Length > 0)
        {
            _log.Write($"DIAG party-enter-partial party={s.PartyId} dungeon={dungeon} failed=[{string.Join(",", failed)}] entered=[{string.Join(",", party.Where(p => p.Phase == "DungeonSelect").Select(p => p.Selected.Id))}]");
            await ActivityFeedbackAsync(stream, s,
                $"组队副本 · 队员 {string.Join(",", failed)} 入场校验未通过（次数/材料），留在城镇；其余队员已进入。");
            foreach (var p in party.Where(p => p.Phase != "DungeonSelect" && p != s))
                await ActivityFeedbackAsync(p.Stream, p,
                    "组队副本 · 你的入场校验未通过（次数/材料），留在城镇；其余队员已进入。");
        }
        return true;
    }

    // The leader enters first and resolves the instance layout from their
    // own quest state (story maze vs normal rooms, random maze picks).
    // Every later member must reuse that exact layout: resolving per member
    // put the leader in the story first room and a progressed member in the
    // normal first room (2026-12-25 dungeon 3: 76121 vs 58548), so peer
    // publication desynced, N2/N3/N9 never went out and both clients sat on
    // a black screen. Returns false when no party member is inside yet.
    private bool SharedPartyLayout(GameSession s, out SirocoQuestChain.Layout layout, out uint wisdomBossMap)
    {
        layout = null; wisdomBossMap = 0;
        if (s.PartyId == 0 || s.SpecialRunKind != 0) return false;
        foreach (var (account, id) in _parties.Members(s.PartyId))
        {
            if (s.Selected?.Id == id || !_online.TryGetValue((int)id, out var other) ||
                !CurrentPlayer(other) || other.Account != account || other.Selected?.Id != id ||
                other.PartyId != s.PartyId || other.GamePort != s.GamePort ||
                other.SpecialRunKind != 0 || other.SettlementStarted ||
                other.Phase is not ("DungeonSelect" or "Dungeon") ||
                other.DungeonId != s.DungeonId || other.DungeonDifficulty != s.DungeonDifficulty) continue;
            if (other.ActiveDungeonRoute != null && other.ActiveDungeonRoute.Dungeon != s.DungeonId) continue;
            layout = other.ActiveDungeonRoute;
            wisdomBossMap = other.WisdomBossMap;
            _log.Write($"DIAG party-shared-layout char={s.Selected?.Id} from={other.Selected.Id} dungeon={s.DungeonId} quest={layout?.Quest ?? 0} first={layout?.First ?? Packets.DungeonFirstRoom(s.DungeonId)}");
            return true;
        }
        return false;
    }

    // Online roster sessions, tolerating offline members (SpecialMembers
    // returns empty when anyone is offline, which must not block the door).
    private GameSession[] PartySessions(GameSession s)
    {
        var sessions = new List<GameSession>();
        foreach (var (account, id) in _parties.Members(s.PartyId))
            if (_online.TryGetValue((int)id, out var p) && CurrentPlayer(p) &&
                p.Account == account && p.Selected?.Id == id && p.PartyId == s.PartyId &&
                p.GamePort == s.GamePort && p.Stream != null)
                sessions.Add(p);
        return sessions.ToArray();
    }

    private static bool SameDoor(GameSession p, uint party, uint dungeon, uint from, byte tx, byte ty)
        => p.PartyDoorReady is { } r && r.Party == party && r.Dungeon == dungeon &&
           r.From == from && r.Tx == tx && r.Ty == ty;

    // Caller holds _partyGate. When every living member in the room is
    // ready at the same door, cross together: the leader (or first ready
    // member when the leader is dead/elsewhere) goes first under their own
    // gates; if that move is denied nobody crosses and every held C45 is
    // released with a fail. The rest follow with their own held C45 body,
    // dead members are carried with the validator's body.
    private async Task<bool> TryCompletePartyDoorAsync(GameSession anchor)
    {
        if (anchor.PartyId == 0) return false;
        var party = PartySessions(anchor);
        foreach (var waiter in party.Where(p => p.PartyDoorReady != null).ToArray())
        {
            var key = waiter.PartyDoorReady.Value;
            if (key.Party != anchor.PartyId) continue;
            var inRoom = party.Where(p => p.Phase == "Dungeon" &&
                p.DungeonId == key.Dungeon && p.MapId == key.From).ToArray();
            bool complete = PartyDoorComplete(inRoom.Select(p => (true, p.PlayerDead,
                SameDoor(p, key.Party, key.Dungeon, key.From, key.Tx, key.Ty))).ToArray());
            if (!complete) continue;
            var required = inRoom.Where(p => !p.PlayerDead).ToArray();
            var carried = inRoom.Where(p => p.PlayerDead).ToArray();
            var bodies = required.ToDictionary(p => p, p => p.PartyDoorReady.Value);
            foreach (var p in inRoom) p.PartyDoorReady = null;
            var validator = party.Length > 0 && required.Contains(party[0]) ? party[0] : required[0];
            _log.Write($"DIAG party-door-complete party={key.Party} dungeon={key.Dungeon} from={key.From} grid={key.Tx},{key.Ty} members=[{string.Join(",", required.Select(p => p.Selected?.Id))}] carried=[{string.Join(",", carried.Select(p => p.Selected?.Id))}]");
            var before = (validator.MapId, validator.Room, validator.Phase);
            await SpecialDispatchAsync(validator, bodies[validator].Remote, 45, bodies[validator].Body);
            if ((validator.MapId, validator.Room, validator.Phase) == before)
            {
                _log.Write($"DIAG party-door-abort validator={validator.Selected?.Id} map={validator.MapId} grid={key.Tx},{key.Ty}");
                foreach (var p in required)
                {
                    await SendAsync(p.Stream, p, 1, 45, Packets.Fail(20), "party-door-abort45");
                    await ActivityFeedbackAsync(p.Stream, p,
                        "组队副本 · 换房条件未满足（房间未清或剧情门未开），全队未过图；清完后全队到同一扇门前由队长带队过图。");
                }
                return true;
            }
            foreach (var p in required.Where(p => p != validator))
            {
                p.PartyMoveFanout = true;
                try { await SpecialDispatchAsync(p, bodies[p].Remote, 45, bodies[p].Body); }
                finally { p.PartyMoveFanout = false; }
            }
            foreach (var p in carried)
            {
                p.PartyMoveFanout = true;
                try { await SpecialDispatchAsync(p, bodies[validator].Remote, 45, bodies[validator].Body); }
                finally { p.PartyMoveFanout = false; }
            }
            var stranded = inRoom.Where(p => p.MapId != validator.MapId).Select(p => p.Selected?.Id).ToArray();
            if (stranded.Length > 0)
                _log.Write($"DIAG party-door-partial party={key.Party} map={validator.MapId} stranded=[{string.Join(",", stranded)}]");
            return true;
        }
        return false;
    }

    // A held C45 must not wait forever (teammate AFK, walked away, left the
    // dungeon): release it with a fail so the client clears its pending
    // transition and the player can push the door again.
    private void SchedulePartyDoorExpiry(GameSession s, long at)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(PartyDoorWaitSeconds));
                await _partyGate.WaitAsync();
                try
                {
                    if (s.PartyDoorReady is not { } r || r.At != at) return;
                    s.PartyDoorReady = null;
                    _log.Write($"DIAG party-door-expire char={s.Selected?.Id} dungeon={r.Dungeon} from={r.From} grid={r.Tx},{r.Ty}");
                    if (CurrentPlayer(s) && s.Phase == "Dungeon" && s.DungeonId == r.Dungeon &&
                        s.MapId == r.From && s.Stream != null)
                    {
                        await SendAsync(s.Stream, s, 1, 45, Packets.Fail(20), "party-door-expire45");
                        await ActivityFeedbackAsync(s.Stream, s,
                            "组队副本 · 等待队长到门前超时，已取消过图；全队到同一扇门前后由队长带队过图。");
                    }
                }
                finally { _partyGate.Release(); }
            }
            catch (Exception ex) { _log.Write($"DIAG party-door-expire-error char={s.Selected?.Id} {ex.GetType().Name}"); }
        });
    }

    // A member died: they no longer block the door (carried through), so a
    // waiting party may now be complete. Caller must not hold _partyGate.
    private async Task PartyDoorMemberDiedAsync(GameSession s)
    {
        if (s.PartyId == 0) return;
        await _partyGate.WaitAsync();
        try { s.PartyDoorReady = null; await TryCompletePartyDoorAsync(s); }
        finally { _partyGate.Release(); }
    }

    // Caller holds _partyGate (party leave/disconnect): release the gone
    // member's held C45 and re-check whether the rest are now complete.
    private async Task PartyDoorMemberGoneLockedAsync(GameSession gone, GameSession anchor)
    {
        if (gone.PartyDoorReady != null)
        {
            gone.PartyDoorReady = null;
            if (CurrentPlayer(gone) && gone.Phase == "Dungeon" && gone.Stream != null)
                await SendAsync(gone.Stream, gone, 1, 45, Packets.Fail(20), "party-door-left45");
        }
        if (anchor != null) await TryCompletePartyDoorAsync(anchor);
    }

    private async Task<bool> OrdinaryPartyMoveAsync(Stream stream, GameSession s, string remote, byte[] body)
    {
        if (body.Length < 2 || s.Phase != "Dungeon") return false;
        // Solo-run states keep their own room handling.
        if (s.Altar != null || s.SoulRush != null || s.Grave != null || s.Land != null ||
            s.SoulTournament != null || s.ForestRun != null) return false;
        var sessions = PartySessions(s);
        if (!sessions.Contains(s)) return false;
        if (s.PlayerDead)
        {
            s.PartyDoorReady = null;
            await SendAsync(stream, s, 1, 45, Packets.Fail(20), "party-door-dead45");
            return true;
        }
        var target = SpecialRoomAt(s, body[0], body[1]);
        bool othersAliveHere = sessions.Any(p => p != s && p.Phase == "Dungeon" &&
            p.DungeonId == s.DungeonId && p.MapId == s.MapId && !p.PlayerDead);
        // Follow recovery only: sole living member left in this room and a
        // party member already stands in the target room (desync/partial).
        if (!othersAliveHere && target.Index >= 0 && target.MapId != s.MapId &&
            sessions.Any(p => p != s && p.Phase == "Dungeon" &&
                p.DungeonId == s.DungeonId && p.MapId == target.MapId))
        {
            _log.Write($"DIAG party-follow45 char={s.Selected?.Id} from={s.MapId} target={target.MapId}");
            s.PartyDoorReady = null;
            s.PartyMoveFanout = true;
            try { await SpecialDispatchAsync(s, remote, 45, body); }
            finally { s.PartyMoveFanout = false; }
            return true;
        }
        // Register at this door. The carrier's C45 (leader/host, the only
        // client that sends MOVE_MAP in a party) carries the whole room:
        // mark every living member in the room ready at this door with
        // the carrier's body and cross together, validator first under
        // the room-clear/story gates. A non-carrier C45 is held (no ack)
        // until the carrier arrives at the same door.
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        bool already = SameDoor(s, s.PartyId, s.DungeonId, s.MapId, body[0], body[1]);
        int carrierIdx = PartyDoorCarrier(sessions.Select(p =>
            (p.Phase == "Dungeon" && p.DungeonId == s.DungeonId && p.MapId == s.MapId,
             p.PlayerDead)).ToArray());
        bool carrier = carrierIdx >= 0 && sessions[carrierIdx] == s;
        if (carrier)
        {
            var inRoom = sessions.Where(p => p.Phase == "Dungeon" &&
                p.DungeonId == s.DungeonId && p.MapId == s.MapId && !p.PlayerDead).ToArray();
            foreach (var p in inRoom)
                p.PartyDoorReady = (s.PartyId, s.DungeonId, s.MapId, body[0], body[1], now, remote, (byte[])body.Clone());
            _log.Write($"DIAG party-door-carry char={s.Selected?.Id} party={s.PartyId} dungeon={s.DungeonId} from={s.MapId} grid={body[0]},{body[1]} target={target.MapId} members=[{string.Join(",", inRoom.Select(p => p.Selected?.Id))}]");
            if (await TryCompletePartyDoorAsync(s)) return true;
            foreach (var p in inRoom) if (p != s) p.PartyDoorReady = null;
        }
        s.PartyDoorReady = (s.PartyId, s.DungeonId, s.MapId, body[0], body[1], now, remote, (byte[])body.Clone());
        SchedulePartyDoorExpiry(s, now);
        if (await TryCompletePartyDoorAsync(s)) return true;
        if (already) return true; // refresh only, no prompt spam
        var required = sessions.Where(p => p.Phase == "Dungeon" && p.DungeonId == s.DungeonId &&
            p.MapId == s.MapId && !p.PlayerDead).ToArray();
        var ready = required.Where(p => SameDoor(p, s.PartyId, s.DungeonId, s.MapId, body[0], body[1])).ToArray();
        var missing = required.Except(ready).ToArray();
        _log.Write($"DIAG party-door-wait char={s.Selected?.Id} party={s.PartyId} dungeon={s.DungeonId} from={s.MapId} grid={body[0]},{body[1]} target={target.MapId} ready={ready.Length}/{required.Length} missing=[{string.Join(",", missing.Select(p => p.Selected?.Id))}]");
        await ActivityFeedbackAsync(stream, s,
            $"组队副本 · 已到门前，等待队长到同一扇门前带队过图（{ready.Length}/{required.Length}），未到：{string.Join("、", missing.Select(p => p.Selected?.Id))}。");
        foreach (var p in missing)
            await ActivityFeedbackAsync(p.Stream, p,
                $"组队副本 · 队友 {s.Selected?.Id} 已到门前，请队长到同一扇门前带队过图（{ready.Length}/{required.Length}）。");
        return true;
    }
}
