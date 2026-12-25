using System;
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
    // 0 deny, 1 leader fans out to all, 2 member follows leader into target room.
    internal static int OrdinaryPartyMoveDecision(bool leader, bool allSameRoom, bool leaderAtTarget)
        => leader ? (allSameRoom ? 1 : 0) : (leaderAtTarget ? 2 : 0);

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
        bool move = OrdinaryPartyMoveDecision(true, true, false) == 1
            && OrdinaryPartyMoveDecision(true, false, false) == 0
            && OrdinaryPartyMoveDecision(false, true, true) == 2
            && OrdinaryPartyMoveDecision(false, true, false) == 0;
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
        bool pass = ok && nonLeader && offline && notTown && notHere && tired && freeOk && move
            && borrowedDoor && soloBorrowedDenied && jumpDenied;
        return $"party-dungeon-selftest {(pass ? "PASS" : "FAIL")} ok={ok} nonLeader={nonLeader} offline={offline} notTown={notTown} notHere={notHere} tired={tired} freeOk={freeOk} move={move} borrowedDoor={borrowedDoor} soloBorrowedDenied={soloBorrowedDenied} jumpDenied={jumpDenied}";
    }

    private async Task<bool> RouteOrdinaryPartyAsync(Stream stream, GameSession s, string remote, ushort op, byte[] body)
    {
        if (_specialDispatch.Value == s || op is not (16 or 45 or 39)) return false;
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
            if (op == 45) return await OrdinaryPartyMoveAsync(stream, s, remote, body, roster.Count, party, leader);
            // C39: only fan out while the whole party shares this room; a
            // member who left or desynced keeps the existing solo handling.
            if (party.Length != roster.Count || party.Any(p =>
                p.Phase != "Dungeon" || p.DungeonId != s.DungeonId || p.MapId != s.MapId)) return false;
            foreach (var p in party) await SpecialDispatchAsync(p, remote, op, body);
            return true;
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

    private async Task<bool> OrdinaryPartyMoveAsync(Stream stream, GameSession s, string remote,
        byte[] body, int roster, GameSession[] party, bool leader)
    {
        if (body.Length < 2 || s.Phase != "Dungeon") return false;
        bool allSameRoom = party.Length == roster && party.All(p =>
            p.Phase == "Dungeon" && p.DungeonId == s.DungeonId && p.MapId == s.MapId);
        var target = SpecialRoomAt(s, body[0], body[1]);
        bool leaderAtTarget = !leader && party.Length > 0 && party[0].Phase == "Dungeon" &&
            party[0].DungeonId == s.DungeonId && target.Index >= 0 && target.MapId == party[0].MapId;
        int decision = OrdinaryPartyMoveDecision(leader, allSameRoom, leaderAtTarget);
        if (decision == 1)
        {
            // Leader first under their own gates (quest/cleared). Fanning out
            // unconditionally let a denied leader stay while members moved,
            // or a moved leader strand denied members: either way the party
            // desynced and peer publication black-screened the mover.
            var before = (s.MapId, s.Room, s.Phase);
            await SpecialDispatchAsync(s, remote, 45, body);
            if ((s.MapId, s.Room, s.Phase) == before)
            {
                _log.Write($"DIAG party-move-leader-denied char={s.Selected?.Id} map={s.MapId} target={target.MapId} members=[{string.Join(",", party.Select(p => $"{p.Selected?.Id}:{p.Phase}/{p.DungeonId}/{p.MapId}"))}]");
                return true;
            }
            foreach (var p in party.Where(p => p != s))
            {
                p.PartyMoveFanout = true;
                try { await SpecialDispatchAsync(p, remote, 45, body); }
                finally { p.PartyMoveFanout = false; }
            }
            var stranded = party.Where(p => p.MapId != s.MapId).Select(p => p.Selected?.Id).ToArray();
            if (stranded.Length > 0)
                _log.Write($"DIAG party-move-partial leader={s.Selected?.Id} map={s.MapId} stranded=[{string.Join(",", stranded)}] members=[{string.Join(",", party.Select(p => $"{p.Selected?.Id}:{p.Phase}/{p.DungeonId}/{p.MapId}"))}]");
            return true;
        }
        if (decision == 2)
        {
            _log.Write($"DIAG party-follow45 char={s.Selected?.Id} from={s.MapId} target={target.MapId} leader={party[0].Selected?.Id}");
            s.PartyMoveFanout = true;
            try { await SpecialDispatchAsync(s, remote, 45, body); }
            finally { s.PartyMoveFanout = false; }
            return true;
        }
        // Desynced party (member left/loading/other room): keep solo handling
        // for a leader whose party is no longer together in this dungeon.
        if (leader && party.Any(p => p.DungeonId != s.DungeonId)) return false;
        _log.Write($"DIAG party-move-denied char={s.Selected?.Id} leader={leader} map={s.MapId} target={target.MapId} members=[{string.Join(",", party.Select(p => $"{p.Selected?.Id}:{p.Phase}/{p.DungeonId}/{p.MapId}"))}]");
        await SendAsync(stream, s, 1, 45, Packets.Fail(20), "party-move-denied45");
        if (leader) await ActivityFeedbackAsync(stream, s, "组队副本 · 等全队到齐同一房间后，再由队长带队换房。");
        return true;
    }
}
