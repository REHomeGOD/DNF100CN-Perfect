using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// Anton raid state machine (multiplayer). Rules from client Script.pvf
// etc/raid/anton.etc + anton.etc.symbol. This object is shared by every
// member of the raid (peer.Anton = leader.Anton); per-connection wire state
// lives on GameSession.AntonWire, never here. Progression and rewards are
// advanced exactly once here; each member claims their own reward once.
// Dungeon states: 0 = open, 1 = close (awaiting reopen), 2 = hide, 3 = clear.
// The same AntonRaid type also backs the modern raids (Ozma/Sirocco/Prey/
// FiendWar/CosmoFiend) as a roster shell: they only use Id/RaidType/
// CharacterId/Title/State/Phase/MemberOrder/Squads/SquadParties/SeatInfo/
// RecruitRoles/BoardRooms/Return*/Version. Anton-only members below are
// never touched by those paths.
public enum AntonState
{
    Recruiting = 0,
    Preparing = 1,
    Fighting = 2,
    Reward = 3,
    Finished = 4,
    Intermission = 5,
    Failed = 6,
}

public sealed record AntonLoot(long ItemId, int Count, int Flags);
public sealed record AntonVisit(Guid Token, int Dungeon, int Phase, byte Squad, int[] Members, int Attempt, long StartedAt);
public sealed record AntonTimer(int Kind, int Dungeon, long Due, string Action);

// Per-connection projection state. One per GameSession; a reconnect gets a
// fresh one and receives a full snapshot without replaying pulse symbols.
public sealed class AntonWireState
{
    public Guid RaidInstance;
    public bool Initialized;
    public readonly Dictionary<int, int> SentSymbols = new();
    public readonly Dictionary<int, int> SentDungeons = new();
    public int SentInfected = -1;
    public readonly Dictionary<(int Kind, int Dungeon), long> SentTimers = new();
    public int LastState = -1;
    public int LastPhase = -1;
    public long LastPulseSeq;
    public int MoviePhase = -1;
    public int ResultPhase = -1;
    public readonly HashSet<int> RewardSent = new(); // phase * 10 + type
    public int LastTicketCount = -1;
    public bool? LastTicketPaid;
    public readonly HashSet<Guid> AnnouncedVisits = new();
    // 時鐘與多名隊員會同時推送同一條連線，逐次進行才不會弄亂已送紀錄。
    internal readonly System.Threading.SemaphoreSlim Turn = new(1, 1);

    public void Reset(Guid instance, long pulseSeq)
    {
        RaidInstance = instance;
        Initialized = false;
        SentSymbols.Clear();
        SentDungeons.Clear();
        SentInfected = -1;
        SentTimers.Clear();
        LastState = -1;
        LastPhase = -1;
        LastPulseSeq = pulseSeq; // never replay pulses from before this connection
        MoviePhase = -1;
        ResultPhase = -1;
        RewardSent.Clear();
        LastTicketCount = -1;
        LastTicketPaid = null;
        AnnouncedVisits.Clear();
    }
}

public sealed class AntonRaid
{
    public Guid Instance { get; set; } = Guid.NewGuid();
    public uint Id { get; set; }
    public byte RaidType { get; set; }
    public int CharacterId { get; set; }
    public string Title { get; set; } = "安徒恩攻坚队";
    public AntonState State { get; set; } = AntonState.Recruiting;
    public int Phase { get; set; }
    public long PhaseStarted { get; set; }
    public long Deadline { get; set; }
    public long RewardDeadline { get; set; }
    public long DisconnectedAt { get; set; }
    public int Deaths { get; set; }
    public int PhaseClears { get; set; }
    public int ClearSeconds { get; set; }
    public bool TicketConsumed { get; set; }
    public Dictionary<int, int> DungeonStates { get; set; } = new();
    public Dictionary<int, int> Clears { get; set; } = new();
    public Dictionary<int, int> Symbols { get; set; } = new();
    public List<AntonTimer> Timers { get; set; } = new();
    // One active dungeon visit per squad. Key = squad number (0 = unassigned solo).
    public Dictionary<byte, AntonVisit> Visits { get; set; } = new();
    public HashSet<Guid> CompletedVisits { get; set; } = new();
    public int Attempt { get; set; }
    // Pulse symbols (movie/kill/kick): client dispatches every emission with
    // no old!=new dedup (DNF.exe 570 handler), so they travel through this
    // sequenced log and each connection consumes only newer entries.
    public List<(long Seq, int Key, int Value)> PulseLog { get; } = new();
    public long PulseSeq { get; private set; }
    public static readonly int[] PulseSymbolKeys = { 102, 103, 104, 105, 106, 121, 122, 123, 124, 125, 128 };
    // Rewards: roster frozen at phase completion; plan/receipt/card per member.
    public int[] RewardRoster { get; set; } = Array.Empty<int>();
    public Dictionary<int, Dictionary<int, AntonLoot>> MemberRewardPlan { get; } = new();
    public Dictionary<int, Dictionary<int, AntonLoot>> MemberRewards { get; } = new();
    public Dictionary<int, Dictionary<int, int>> MemberSelectedCards { get; } = new();
    public HashSet<int> MovieAcked { get; } = new();
    public HashSet<int> WeekRecordedMembers { get; } = new();
    public HashSet<int> TicketPaidMembers { get; } = new();
    // Unclaimed plans preserved when the leader forces the next phase or the
    // raid finishes; granted once on rejoin, never twice.
    public Dictionary<int, List<(int Phase, Dictionary<int, AntonLoot> Plan)>> UnclaimedRewards { get; } = new();
    // Shield destruction dedup: (visit, room, operation, operand) -> (char, time).
    private readonly Dictionary<(Guid, uint, int, int), (int CharId, long At)> _shieldEvents = new();
    // 攻堅隊席位順序與小隊編成（1 起，0 未分配）。放在 raid 物件上，
    // 成員斷線後仍保留，歸隊時按原小隊還原；團長為 CharacterId。
    public List<int> MemberOrder { get; set; } = new();
    public Dictionary<int, byte> Squads { get; set; } = new();
    public Dictionary<byte, uint> SquadParties { get; set; } = new();
    // 奥兹玛开团后提供名单上的理智、刻印与通关次数。不存档。
    internal Func<CharRow, AntonPackets.SeatState> SeatInfo;
    public byte RecruitRoles { get; set; } = 7;
    public List<(byte Squad, uint Dungeon, int[] Actors)> BoardRooms { get; set; } = new();
    public int ReturnTown { get; set; }
    public int ReturnArea { get; set; }
    public int ReturnX { get; set; }
    public int ReturnY { get; set; }
    public int Version { get; set; } = 1;
    internal bool ClockRunning;
    // Serializes progression (clock loop vs member interactions) so a clear,
    // timer or reward is applied exactly once for the whole raid.
    internal readonly object Gate = new();

    // Legacy single-visit view for shared callers that only test presence.
    public AntonVisit Visit
    {
        get => Visits.Values.FirstOrDefault();
        set
        {
            if (value == null) Visits.Clear();
            else Visits[value.Squad] = value;
        }
    }

    public bool RewardsCompleteFor(int charId)
        => MemberRewards.TryGetValue(charId, out var got)
           && got.ContainsKey(0) && got.ContainsKey(1) && got.ContainsKey(3);

    public bool AllRewardsComplete
        => RewardRoster.Length > 0 && RewardRoster.All(RewardsCompleteFor);

    public bool RewardsComplete => AllRewardsComplete;

    public static uint RaidIdFor(int characterId)
        => 0xC80000u | ((uint)characterId & 0xFFFFu);

    public static int HpSymbolKey(int dungeon)
        => dungeon < 218 ? dungeon - 160 : dungeon - 161;

    private void Pulse(int key, int value)
    {
        Symbols[key] = value;
        PulseLog.Add((++PulseSeq, key, value));
        if (PulseLog.Count > 512) PulseLog.RemoveRange(0, PulseLog.Count - 512);
    }

    public void Prepare(long now)
    {
        if (State == AntonState.Preparing) return;
        if (State == AntonState.Intermission) Phase = 1;
        else if (State != AntonState.Recruiting)
            throw new InvalidOperationException("Raid is not ready to start");
        State = AntonState.Preparing;
        Deadline = now + AntonRaidCatalog.StartDelaySeconds;
        Timers.Clear();
        Visits.Clear();
        Version++;
    }

    public void Start(long now)
    {
        if (State != AntonState.Preparing || now < Deadline)
            throw new InvalidOperationException("Raid preparation incomplete");
        State = AntonState.Fighting;
        PhaseStarted = now;
        Deadline = now + AntonRaidCatalog.PhaseSeconds[Phase];
        RewardDeadline = 0;
        ClearSeconds = 0;
        PhaseClears = 0;
        Deaths = 0;
        Attempt = 0;
        Clears.Clear();
        RewardRoster = Array.Empty<int>();
        MemberRewardPlan.Clear();
        MemberRewards.Clear();
        MemberSelectedCards.Clear();
        MovieAcked.Clear();
        CompletedVisits.Clear();
        Timers.Clear();
        Visits.Clear();
        _shieldEvents.Clear();
        foreach (int d in AntonRaidCatalog.AllDungeonIds)
            DungeonStates[d] = 2;
        Symbols.Clear();
        foreach (int k in Enumerable.Range(1, 12)) Symbols[k] = 0;
        foreach (int k in Enumerable.Range(50, 14)) Symbols[k] = 0;
        foreach (int k in new[] { 100, 101, 102, 103, 104, 105, 106, 107, 108, 109, 110, 111, 112, 113, 114, 115 })
            Symbols[k] = 0;
        foreach (int k in Enumerable.Range(120, 9)) Symbols[k] = 0;
        if (Phase == 0)
        {
            DungeonStates[210] = 0;
        }
        else
        {
            DungeonStates[218] = 0;
            DungeonStates[219] = 0;
            Symbols[110] = 10000;
            Symbols[127] = 1;
            Pulse(106, 1);
            SetTimer(4, 219, now + 1, "shield");
            SetTimer(3, 219, now + Math.Max(1, AntonRaidCatalog.Timer(1, 219, 3)), "hatcheries");
        }
        Version++;
    }

    public AntonVisit Enter(int dungeon, byte squad, int[] members, long now)
    {
        if (State != AntonState.Fighting || !AntonRaidCatalog.InPhase(Phase, dungeon)
            || GetDungeonState(dungeon) != 0)
            throw new InvalidOperationException("Raid dungeon is not open in this phase");
        if (Visits.ContainsKey(squad))
            throw new InvalidOperationException("Squad already has an active dungeon");
        if (members.Any(m => Visits.Values.Any(v => v.Members.Contains(m))))
            throw new InvalidOperationException("Member already in a raid dungeon");
        int partyMax = AntonRaidCatalog.PartyMax(dungeon);
        if (Visits.Values.Count(v => v.Dungeon == dungeon) >= partyMax)
            throw new InvalidOperationException("Raid dungeon party limit reached");
        var visit = new AntonVisit(Guid.NewGuid(), dungeon, Phase, squad,
            members.Distinct().ToArray(), Attempt, now);
        Visits[squad] = visit;
        Version++;
        return visit;
    }

    public AntonVisit FindVisit(Guid token)
        => Visits.Values.FirstOrDefault(v => v.Token == token);

    // Returns true when this clear changed the raid (false = duplicate token).
    // Roster is the raid membership at completion, frozen for rewards.
    public bool Clear(Guid token, long now, Random rng, int[] roster)
    {
        if (CompletedVisits.Contains(token)) return false;
        if (State != AntonState.Fighting)
            throw new InvalidOperationException("Stale raid completion");
        AntonVisit visit = FindVisit(token);
        if (visit == null || visit.Phase != Phase || visit.Attempt != Attempt || now >= Deadline)
            throw new InvalidOperationException("Stale raid completion");
        if (visit.Dungeon == 219 && GetSymbol(111) == 0)
            throw new InvalidOperationException("Black volcano barrier is still active");
        CompletedVisits.Add(token);
        Visits.Remove(visit.Squad);
        PhaseClears++;
        int dungeon = visit.Dungeon;
        int clears = GetClears(dungeon) + 1;
        Clears[dungeon] = clears;
        // HP symbols count UP (clears done): PVF resets them to 0 on reopen
        // ([SET] [213 DGN HP] 0 after 216 timeout, [218 DGN HP] 0 on clear).
        Symbols[HpSymbolKey(dungeon)] = Math.Min(clears, AntonRaidCatalog.RequiredClears[dungeon]);
        if (Phase == 0)
        {
            if (dungeon == 210 && clears >= AntonRaidCatalog.RequiredClears[dungeon])
            {
                DungeonStates[210] = 2;
                DungeonStates[211] = 1;
                Pulse(122, 1);
                Symbols[120] = 1;
                foreach (int d in new[] { 212, 213, 214, 215 }) DungeonStates[d] = 0;
                Recover(211, now);
                Active(212, now);
                Active(214, now);
                SetTimer(5, 216, now + AntonRaidCatalog.Timer(0, 216, 5), "reserve-open");
            }
            else if (dungeon is 213 or 215)
            {
                if (clears >= AntonRaidCatalog.RequiredClears[dungeon])
                    DungeonStates[dungeon] = 3;
                if (GetClears(213) >= AntonRaidCatalog.RequiredClears[213]
                    && GetClears(215) >= AntonRaidCatalog.RequiredClears[215])
                    Complete(now, rng, roster);
            }
            else if (dungeon != 210)
            {
                DungeonStates[dungeon] = 1; // close, awaiting reopen timer
                Timers.RemoveAll(t => t.Dungeon == dungeon && t.Kind != 2);
                Recover(dungeon, now);
                if (dungeon == 211) Symbols[1] = 0;
                if (dungeon == 216) { Symbols[2] = 0; Pulse(124, 1); }
            }
        }
        else
        {
            switch (dungeon)
            {
                case 218:
                    Clears[dungeon] = 0;
                    Symbols[57] = 0;
                    DungeonStates[218] = 0;
                    SetBarrier(0, now);
                    break;
                case 219:
                    foreach (int d in DungeonStates.Keys.ToArray()) DungeonStates[d] = 2;
                    DungeonStates[220] = 0;
                    Timers.Clear();
                    Symbols[7] = 0;
                    Symbols[8] = 0;
                    break;
                case 220:
                    if (clears >= AntonRaidCatalog.RequiredClears[dungeon])
                        Complete(now, rng, roster);
                    break;
                default: // hatcheries 221-224
                    DungeonStates[dungeon] = 1;
                    Symbols[dungeon - 218] = 0;
                    Symbols[9 + dungeon - 221] = 0;
                    if (GetSymbol(8) == dungeon) { Symbols[7] = 0; Symbols[8] = 0; }
                    Timers.RemoveAll(t => t.Dungeon == dungeon && t.Kind != 2);
                    Recover(dungeon, now);
                    break;
            }
        }
        Version++;
        return true;
    }

    private void Complete(long now, Random rng, int[] roster)
    {
        State = AntonState.Reward;
        ClearSeconds = (int)Math.Max(0, now - PhaseStarted);
        RewardDeadline = now + AntonRaidCatalog.PhaseBreakSeconds;
        Timers.Clear();
        Visits.Clear();
        foreach (int d in DungeonStates.Keys.ToArray()) DungeonStates[d] = 2;
        if (Phase == 0) Pulse(105, 1);
        RewardRoster = (roster is { Length: > 0 } ? roster : MemberOrder.ToArray())
            .Distinct().ToArray();
        MemberRewardPlan.Clear();
        MemberRewards.Clear();
        MemberSelectedCards.Clear();
        MovieAcked.Clear();
        foreach (int charId in RewardRoster)
        {
            MemberRewardPlan[charId] = new Dictionary<int, AntonLoot>
            {
                [0] = AntonRaidCatalog.RollReward(Phase, "gold", rng),
                [1] = AntonRaidCatalog.RollReward(Phase, "party_card", rng),
                [3] = AntonRaidCatalog.RollReward(Phase, "squad_item", rng),
            };
        }
        Version++;
    }

    // Abort only drops that squad visit; other squads keep fighting.
    public bool AbortVisit(Guid token)
    {
        AntonVisit visit = FindVisit(token);
        if (visit == null) return false;
        Visits.Remove(visit.Squad);
        Version++;
        return true;
    }

    public void Abort() => Visits.Clear();

    // A member leaving mid-visit only shrinks their own squad visit.
    public void RemoveFromVisits(int charId)
    {
        foreach (byte squad in Visits.Keys.ToArray())
        {
            AntonVisit visit = Visits[squad];
            if (!visit.Members.Contains(charId)) continue;
            int[] left = visit.Members.Where(m => m != charId).ToArray();
            if (left.Length == 0) Visits.Remove(squad);
            else Visits[squad] = visit with { Members = left };
            Version++;
        }
    }

    public void MovieDone(int charId)
    {
        if (State != AntonState.Reward)
            throw new InvalidOperationException("No raid reward movie");
        if (MovieAcked.Add(charId)) Version++;
    }

    public AntonLoot PlanFor(int charId, int type)
        => MemberRewardPlan.TryGetValue(charId, out var plan)
           && plan.TryGetValue(type, out var loot) ? loot : new AntonLoot(0, 0, 0);

    public void RewardGranted(int charId, int type, int card, AntonLoot loot)
    {
        if (!MemberRewards.TryGetValue(charId, out var got))
            MemberRewards[charId] = got = new Dictionary<int, AntonLoot>();
        if (got.ContainsKey(type)) return;
        if (State != AntonState.Reward || !MovieAcked.Contains(charId)
            || !RewardRoster.Contains(charId)
            || (type != 0 && type != 1 && type != 3) || card < 0 || card > 3)
            throw new InvalidOperationException("Raid card not available");
        got[type] = loot;
        if (!MemberSelectedCards.TryGetValue(charId, out var cards))
            MemberSelectedCards[charId] = cards = new Dictionary<int, int>();
        cards[type] = card;
        Version++;
    }

    // Permanent departure during Reward: preserve the unclaimed plan for a
    // later grant and drop the member from the frozen roster so the rest
    // of the raid is not blocked forever.
    public void DetachRewardMember(int charId)
    {
        RemoveFromVisits(charId);
        if (State != AntonState.Reward || !RewardRoster.Contains(charId)) return;
        if (!RewardsCompleteFor(charId)
            && MemberRewardPlan.TryGetValue(charId, out var plan))
        {
            var left = plan.Where(kv => !(MemberRewards.TryGetValue(charId, out var got)
                                           && got.ContainsKey(kv.Key)))
                           .ToDictionary(kv => kv.Key, kv => kv.Value);
            if (left.Count > 0)
            {
                if (!UnclaimedRewards.TryGetValue(charId, out var list))
                    UnclaimedRewards[charId] = list = new List<(int, Dictionary<int, AntonLoot>)>();
                list.Add((Phase, left));
            }
        }
        RewardRoster = RewardRoster.Where(c => c != charId).ToArray();
        Version++;
    }

    // force=true is the leader starting the next phase while someone has not
    // claimed: their plan is preserved in UnclaimedRewards for rejoin grant.
    public void FinishRewards(long now, bool force = false)
    {
        if (State is AntonState.Finished or AntonState.Failed
            or AntonState.Intermission or AntonState.Preparing)
            return;
        if (State != AntonState.Reward || (!AllRewardsComplete && !force))
            throw new InvalidOperationException("Raid rewards not collected");
        foreach (int charId in RewardRoster.Where(c => !RewardsCompleteFor(c)))
        {
            if (!MemberRewardPlan.TryGetValue(charId, out var plan)) continue;
            var left = plan.Where(kv => !(MemberRewards.TryGetValue(charId, out var got)
                                           && got.ContainsKey(kv.Key)))
                           .ToDictionary(kv => kv.Key, kv => kv.Value);
            if (left.Count == 0) continue;
            if (!UnclaimedRewards.TryGetValue(charId, out var list))
                UnclaimedRewards[charId] = list = new List<(int, Dictionary<int, AntonLoot>)>();
            list.Add((Phase, left));
        }
        State = Phase == 0 ? AntonState.Intermission : AntonState.Finished;
        Deadline = now + AntonRaidCatalog.PhaseBreakSeconds;
        Version++;
    }

    // op654 shield event. The packet carries no object id, so the same
    // destruction reported by two clients of one squad is deduplicated by
    // (visit, room, operation, operand) from a different reporter inside a
    // short window. The deduction itself is server-validated against the
    // known device values (218: small 100 / large 3000; hatchery 1000,
    // infected +500); arbitrary client values are rejected.
    // Returns true when applied, false when it was a duplicate report.
    public bool ChangeBarrier(int operand, int operation, long now,
        Guid visitToken, uint mapId, int charId)
    {
        AntonVisit visit = FindVisit(visitToken);
        bool inDungeon = visit != null && (visit.Dungeon == 218 || visit.Dungeon is >= 221 and <= 224);
        if (State != AntonState.Fighting || Phase != 1 || !inDungeon
            || operand < 0 || operand > 10000 || operation is not (0 or 2))
            throw new InvalidOperationException("Invalid raid shield event");
        int current = Math.Max(0, GetSymbol(110));
        int deduction = operation == 2 ? operand : current - operand;
        bool infected = visit.Dungeon is >= 221 and <= 224 && GetSymbol(8) == visit.Dungeon;
        bool known = visit.Dungeon == 218
            ? deduction is AntonRaidCatalog.ShieldSmallDevice or AntonRaidCatalog.ShieldLargeDevice
            : deduction == AntonRaidCatalog.ShieldHatcheryDevice
              || (infected && deduction == AntonRaidCatalog.ShieldHatcheryDevice + AntonRaidCatalog.ShieldInfectedBonus);
        if (!known || deduction <= 0)
            throw new InvalidOperationException("Unknown raid shield device value");
        var key = (visitToken, mapId, operation, operand);
        if (_shieldEvents.TryGetValue(key, out var seen)
            && seen.CharId != charId && now - seen.At <= 5)
            return false;
        _shieldEvents[key] = (charId, now);
        if (_shieldEvents.Count > 256)
            foreach (var stale in _shieldEvents.Where(kv => now - kv.Value.At > 60)
                         .Select(kv => kv.Key).ToArray())
                _shieldEvents.Remove(stale);
        SetBarrier(Math.Max(0, current - deduction), now);
        Version++;
        return true;
    }

    private void SetBarrier(int value, long now)
    {
        int before = GetSymbol(110);
        Symbols[110] = value;
        if (value == 0 && before != 0)
        {
            Symbols[126] = 1;
            Symbols[111] = 1;
            Symbols[127] = 0;
        }
        else if (value == 10000 && before != 10000)
        {
            Symbols[126] = 0;
            Symbols[111] = 0;
            Symbols[127] = 1;
        }
        if (value >= 10000) Timers.RemoveAll(t => t.Kind == 4);
        else if (!Timers.Any(t => t.Kind == 4))
            SetTimer(4, 219, now + 1, "shield");
    }

    // Server-clock tick (driven by GameServer Anton clock loop, also lazily
    // on interaction). Returns true when anything changed.
    public bool Tick(long now, Random rng)
    {
        int version = Version;
        if (State == AntonState.Preparing && now >= Deadline)
            Start(now);
        else if (State == AntonState.Fighting && now >= Deadline)
            Fail();
        else if (State == AntonState.Intermission && now >= Deadline)
            Prepare(now);
        else if (State == AntonState.Reward && RewardDeadline > 0
                 && now >= RewardDeadline && AllRewardsComplete)
            FinishRewards(now);
        for (int guard = 0; guard < 64; guard++)
        {
            AntonTimer[] due = Timers.Where(t => t.Due <= now)
                .OrderBy(t => t.Due).ToArray();
            if (due.Length == 0) break;
            foreach (AntonTimer timer in due)
            {
                if (!Timers.Remove(timer) || State != AntonState.Fighting) continue;
                switch (timer.Action)
                {
                    case "open":
                    case "reserve-open":
                        DungeonStates[timer.Dungeon] = 0;
                        Active(timer.Dungeon, now);
                        break;
                    case "phase-fail":
                        if (timer.Dungeon == 216) FleetFireTimeout(now);
                        else PhaseOneFail(now);
                        break;
                    case "smoke":
                        Symbols[1] = 1;
                        break;
                    case "meteo":
                        Symbols[2] = 1;
                        break;
                    case "shield":
                        if (GetDungeonState(219) == 0 && GetSymbol(110) < 10000)
                        {
                            long elapsed = Math.Max(1L, now - timer.Due + 1L);
                            int rate = AntonRaidCatalog.ShieldChargeRates[GetSymbol(7) > 0 ? 1 : 0];
                            SetBarrier((int)Math.Min(10000L,
                                (long)GetSymbol(110) + elapsed * rate), now);
                        }
                        break;
                    case "hatcheries":
                        OpenHatcheries(now, rng);
                        break;
                    case "hatchery-fail":
                        if (GetDungeonState(timer.Dungeon) == 0)
                        {
                            Symbols[timer.Dungeon - 218] =
                                GetSymbol(timer.Dungeon - 218) + 1;
                            SetTimer(1, timer.Dungeon,
                                now + AntonRaidCatalog.HatcheryFailRepeatSeconds,
                                "hatchery-fail");
                        }
                        break;
                    case "named":
                        if (GetDungeonState(timer.Dungeon) == 0)
                        {
                            // Re-emit every trigger so the client spawns the
                            // named monster again (first 120s, then 50s).
                            Pulse(9 + timer.Dungeon - 221, 1);
                            SetTimer(3, timer.Dungeon,
                                now + AntonRaidCatalog.HatcheryNamedRepeatSeconds,
                                "named");
                        }
                        break;
                }
                Version++;
            }
        }
        return Version != version;
    }

    private void OpenHatcheries(long now, Random rng)
    {
        int[] pool = AntonRaidCatalog.HatcheryDungeonIds.ToArray();
        rng.Shuffle(pool);
        int[] opened = pool.Take(AntonRaidCatalog.HatcheryOpenCount).OrderBy(d => d).ToArray();
        foreach (int d in AntonRaidCatalog.HatcheryDungeonIds)
            if (!opened.Contains(d)) DungeonStates[d] = 2;
        foreach (int d in opened)
        {
            DungeonStates[d] = 0;
            Active(d, now);
        }
        Symbols[7] = 1;
        Symbols[8] = opened[rng.Next(opened.Length)];
        Pulse(128, 1);
    }

    // 216 timeout is NOT a phase failure (anton.etc): kill-all + navigun-fail
    // movie, 212-215 reopen, 213/215 clears reset, 216 re-arms 360s.
    private void FleetFireTimeout(long now)
    {
        Pulse(102, 1);
        Pulse(125, 1);
        foreach (int d in new[] { 212, 213, 214, 215 })
        {
            DungeonStates[d] = 0;
            Timers.RemoveAll(t => t.Dungeon == d);
            Active(d, now);
        }
        Clears[213] = 0;
        Clears[215] = 0;
        Symbols[53] = 0;
        Symbols[55] = 0;
        foreach (byte squad in Visits.Where(kv => kv.Value.Dungeon is >= 212 and <= 215)
                     .Select(kv => kv.Key).ToArray())
            Visits.Remove(squad);
        SetTimer(1, 216, now + AntonRaidCatalog.Timer(0, 216, 1), "phase-fail");
    }

    // 211/212/214 timeout: first phase fails and restarts from 210.
    // Pulse order follows anton.etc triggers: 104 rises, then kill-all 102,
    // smoke-in movie 121, then 104 falls. The pulse must not collapse to
    // only the final value.
    private void PhaseOneFail(long now)
    {
        Pulse(104, 1);
        Pulse(102, 1);
        Symbols[120] = 0;
        Pulse(121, 1);
        Pulse(104, 0);
        Attempt++;
        PhaseClears = 0;
        Visits.Clear();
        Clears.Clear();
        Timers.Clear();
        foreach (int d in AntonRaidCatalog.AllDungeonIds) DungeonStates[d] = 2;
        DungeonStates[210] = 0;
        foreach (int k in Enumerable.Range(50, 14)) Symbols[k] = 0;
        Symbols[1] = 0;
        Symbols[2] = 0;
        Version++;
    }

    private void Fail()
    {
        if (State is AntonState.Finished or AntonState.Failed) return;
        State = AntonState.Failed;
        Visits.Clear();
        Timers.Clear();
        foreach (int d in DungeonStates.Keys.ToArray()) DungeonStates[d] = 2;
        Pulse(103, 1);
        Version++;
    }

    private void SetTimer(int kind, int dungeon, long due, string action)
    {
        Timers.RemoveAll(t => t.Kind == kind && t.Dungeon == dungeon);
        Timers.Add(new AntonTimer(kind, dungeon, due, action));
    }

    private void Recover(int id, long now)
    {
        Timers.RemoveAll(t => t.Dungeon == id && t.Kind == 2);
        int seconds = AntonRaidCatalog.Timer(Phase, id, 2);
        if (seconds > 0) SetTimer(2, id, now + seconds, "open");
    }

    // Timers armed when a dungeon opens (anton.etc ON CHANGE ... open).
    private void Active(int id, long now)
    {
        if (Phase == 0)
        {
            switch (id)
            {
                case 211:
                    SetTimer(1, id, now + AntonRaidCatalog.Timer(0, 211, 1), "phase-fail");
                    SetTimer(3, id, now + AntonRaidCatalog.Timer(0, 211, 3), "smoke");
                    break;
                case 212:
                case 214:
                    SetTimer(1, id, now + AntonRaidCatalog.Timer(0, id, 1), "phase-fail");
                    break;
                case 216:
                    Pulse(123, 1);
                    SetTimer(1, id, now + AntonRaidCatalog.Timer(0, 216, 1), "phase-fail");
                    SetTimer(3, id, now + AntonRaidCatalog.Timer(0, 216, 3), "meteo");
                    break;
            }
        }
        else if (id is >= 221 and <= 224)
        {
            SetTimer(1, id, now + AntonRaidCatalog.Timer(1, id, 1), "hatchery-fail");
            SetTimer(3, id, now + AntonRaidCatalog.HatcheryNamedFirstSeconds, "named");
        }
    }

    public int GetDungeonState(int dungeon)
        => DungeonStates.TryGetValue(dungeon, out int v) ? v : 2;

    public int GetSymbol(int key)
        => Symbols.TryGetValue(key, out int v) ? v : 0;

    public int GetClears(int dungeon)
        => Clears.TryGetValue(dungeon, out int v) ? v : 0;
}
