#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// Golden Road west shore, Dungeon/LargusLake/LargusLake1.dgn.
// Map/LargusLake2/*.map supplies [dungeon] 3054, including 12129.
// The three 61666 moving carts belong to [map move monster]. They are
// not extra [monster] placements and must not be respawned on each N29.
internal static class GoldenDreamCN
{
    internal const uint Dungeon = 3054, Visit = 11001, Rescue = 11002;
    internal const uint Ticket = 10002390, First = 12121, Village = 12124, Destination = 12129;
    private const uint Villager = 56484;
    private const byte Difficulty = 1;
    private const string Progress = "11002";

    private sealed record Cell(uint Map, byte X, byte Y, uint[] Codes);

    // Each pair of letters in the original [greed] describes the same
    // cell. Bits 1/2/4/8 open east/north/west/south respectively.
    private static readonly string[] Doors = ["AAAJFMAAAA", "BFFOADNFFE", "AAADFFGAAA"];
    private static readonly Cell[] Cells =
    [
        new(12121,0,1,[]),
        new(12122,1,1,[61679,61679,61679,61679,61679,61679]),
        new(12123,2,1,[61663,61663,61663,61663]),
        new(12124,3,1,[61679,61679,61679,Villager,61679,61679,61679,61679,61679]),
        new(12125,5,1,[61665,61665,61665,61665,61665,61665,
                       61665,61665,61665,61665,61665,61665]),
        new(12126,6,1,[56482]),
        new(12127,7,1,[61668,61668]),
        new(12128,8,1,[]),
        new(12130,3,0,[61665,61665,61665,61665,61665,61665,61665]),
        new(12131,4,0,[61672,61672,61672,61672,61672,61672,61672]),
        new(12132,5,0,[61680,61672,61681,61672,61672,61672,61682,61672,61672,61683]),
        new(12135,3,2,[61663,61663,61663,61663]),
        new(12136,4,2,[61663,61663,61679,61663,61679,61663,61679,61663,61663]),
        new(12137,5,2,[61663,61663,61663,61663,61663]),
        new(12138,6,2,[56480]),
        new(12129,9,1,[])
    ];

    private static ushort Actor(int cell, int ordinal) => checked((ushort)(402 + 16 * cell + ordinal));

    // The fourth entry of MAP 12124 is on team zero. The other eight
    // are hostile. In particular, killing the villager is not a rescue.
    internal static bool Friend(uint map, uint actor) => map == Village && actor == Actor(3,3);
    internal static uint? Team(uint map, uint actor) =>
        map == Village && actor >= Actor(3,0) && actor <= Actor(3,8)
            ? (Friend(map,actor) ? 0u : 100u) : null;

    internal static bool Pending(CharRow row)
    {
        if (row.Level < 40 || !CharStore.GetAcceptedQuests(row).Contains(Rescue)) return false;
        var done = CharStore.GetCompletedQuests(row);
        return done.Contains(Visit) && !done.Contains(Rescue) &&
            QuestCatalog.RequirementsMet(row, Rescue) && QuestCatalog.CharacterEligible(row, Rescue);
    }

    // GoldenCommerce.info limits admission to levels 40-85. The quest
    // itself may still be delivered after leveling up or reconnecting.
    private static int RescueCount(CharRow row)
    {
        if (JsonNode.Parse(row.StateJson) is not JsonObject root) return -1;
        if (!root.TryGetPropertyValue("quest_clear_counts",out var node)) return 0;
        if (node is not JsonObject counts) return -1;
        if (!counts.TryGetPropertyValue(Progress,out var value)) return 0;
        return value is JsonValue v && v.TryGetValue<int>(out int n) && n is 0 or 1 ? n : -1;
    }

    internal static bool CanEnter(CharRow row) =>
        row.Level is >=40 and <=85 && Pending(row) && RescueCount(row)==0;

    internal static uint Remaining(CharRow? row) =>
        row!=null && Pending(row) && RescueCount(row)==1 ? 0u : 1u;

    internal sealed class Run
    {
        private readonly int character;
        private readonly string account;
        private int here;
        private bool loaded;
        private bool rescued;
        private bool villageExplained;
        private bool destinationExplained;
        private bool paid;
        private Cell Current => Cells[here];
        internal SirocoQuestChain.Layout Route { get; }
        internal (ushort,uint,byte,byte,byte,byte)[] Actors { get; private set; } = [];

        // Quest=0 keeps the generic story clear, empty-room auto clear
        // and story catch-up from granting a rescue or a delivery.
        internal Run(CharRow row)
        {
            character = row.Id;
            account = row.AccountId;
            Route = new(0,Dungeon,First,Destination,0,
                Cells.Select(c => new SirocoQuestChain.Room(c.Map,c.X,c.Y,false)).ToArray(),0);
        }

        internal bool Unpaid(CharRow row) => !paid && row.Id == character && row.AccountId == account;
        internal void ConfirmPayment() => paid = true;

        internal bool Matches(GameSession s) => paid && ReferenceEquals(s.GoldenDream,this) &&
            ReferenceEquals(s.ActiveDungeonRoute,Route) && s.Selected is {} row &&
            row.Id == character && row.AccountId == account && s.Account == account &&
            s.SpecialRunKind == 0 && s.SpecialRunPartyId == 0 && s.PartyId == 0 &&
            s.DungeonId == Dungeon && s.DungeonDifficulty == Difficulty &&
            s.Room == here && s.MapId == Current.Map && s.Phase is "DungeonSelect" or "Dungeon";

        internal void Loaded(GameSession s)
        {
            if (Matches(s) && s.Phase == "Dungeon" && s.PendingRoom == null &&
                s.LoadedRooms.TryGetValue((Current.X,Current.Y),out uint seen) && seen == Current.Map)
                loaded = true;
        }

        internal bool Playing(GameSession s) => loaded && Matches(s) && s.Phase == "Dungeon" &&
            !s.PlayerDead && !s.SettlementStarted && !s.SettlementPublished;

        internal bool CanReport(GameSession s,byte[] body)
        {
            // The shortest CN100 actor writer path has 47 bytes. Keep both
            // ordinary and detailed reports, with the shared flag offsets.
            if (!Playing(s) || body.Length < 47 || !CombatDeathFrame.ActorFlag(body) ||
                QuestObjects.IsObjectReport(body))
                return false;
            uint actor = BitConverter.ToUInt32(body,0);
            if (actor > ushort.MaxValue || !Actors.Any(a => a.Item1==actor)) return false;
            // An ordinary guard must die in battle. The villager's own
            // departure is scenery and is never credited as a kill.
            return Friend(Current.Map,actor) || !CombatDeathFrame.UnownedExit(body);
        }

        internal string? FirstHint(GameSession s)
        {
            if (!Playing(s)) return null;
            if (Current.Map==Village && !villageExplained)
            {
                villageExplained=true;
                return "黄金梦 · 击退围攻干脆面的面霸，再靠近干脆面，等他平安离开。";
            }
            if (Current.Map!=Destination || destinationExplained) return null;
            destinationExplained=true;
            return rescued && Remaining(s.Selected)==0
                ? "黄金梦 · 干脆面已脱险。请护送货车到交接处，回城后找乔安交付任务。"
                : "黄金梦 · 本次尚未救出干脆面。押运抵达后可回城，再从乔安处进入营救。";
        }

        internal byte[] Map(GameSession s)
        {
            s.KilledByMap.TryGetValue(Current.Map,out var dead);
            var packet = Packets.StartMap(Current.Map,523124044u,dead,0,Actors);
            packet[0]=Current.X;
            packet[1]=Current.Y;
            return packet;
        }

        // The original DGN allows moving with survivors. Check both
        // openings. Cells 4,1 and 4,2 are not interchangeable.
        private static bool Linked(Cell from, Cell to)
        {
            int direction = (to.X-from.X,to.Y-from.Y) switch
            {
                (1,0) => 1, (0,-1) => 2, (-1,0) => 4, (0,1) => 8, _ => 0
            };
            // [pathgate pos] is west/east/north/south. Basic*.act checks
            // outgoing cart gates, never gate zero. Both village exits stay open.
            int outgoing = from.Map switch
            {
                12125 or 12126 or 12127 or 12130 => 1, // Basic3: gate 1
                12135 => 1 | 8,                         // Basic1: gates 1,3
                Destination => 0,                      // BossRoom: no gate
                _ => 1 | 2 | 8                         // Basic: gates 1,2,3
            };
            int reverse = ((direction & 3)<<2) | (direction>>2);
            return (outgoing & direction) != 0 &&
                ((Doors[from.Y][from.X]-'A') & direction) != 0 &&
                ((Doors[to.Y][to.X]-'A') & reverse) != 0;
        }

        internal bool Move(GameSession s, byte[] body)
        {
            if (!Playing(s) || body.Length is not (64 or 100) || body[10]>1 ||
                s.Selected is not {} row || !Pending(row) || Current.Map == Destination) return false;
            int next = Array.FindIndex(Cells,c => c.X == body[0] && c.Y == body[1]);
            if (next < 0 || !Linked(Current,Cells[next])) return false;
            // Neither exit from the village counts as a rescue. The cart
            // may leave even if the ally died or the guards survived.
            here=next;
            loaded=false;
            Actors=Current.Codes.Select((code,i) =>
                (Actor(here,i),code,(byte)40,(byte)0,(byte)0,byte.MaxValue)).ToArray();
            s.Room=here;
            s.MapId=Current.Map;
            s.RoomKills.Clear();
            s.Phase="DungeonSelect";
            return true;
        }

        // Lesser_normal_L.mob uses Lesser_normal_S.ai and Action/Action.act.
        // The eight guards must be gone. Only the actual C33 from its
        // escape action counts, never C37, a guard death or traversing C45.
        internal bool RescueScene(GameSession s)
        {
            if (!Playing(s) || Current.Map != Village || s.Selected is not {} row ||
                !Pending(row) || !s.AcceptedQuests.Contains(Rescue) ||
                !s.KilledByMap.TryGetValue(Village,out var dead)) return false;
            if (rescued) return Remaining(row)==0;
            if (RescueCount(row)!=0 || dead.Contains(Actor(3,3))) return false;
            return Actors.Length==9 && Actors[3].Item2==Villager &&
                Actors.Count(a => a.Item2==61679 && dead.Contains(a.Item1))==8;
        }

        internal bool Rescued => rescued;
        internal void RecordRescue() => rescued=true;

        // Only a precondition for the cart arrival report. The original
        // BossRoom.act, not the player position, controls the finish.
        internal bool AtDestination(GameSession s) => Playing(s) && Current.Map==Destination;
    }
}

public sealed partial class CharStore
{
    // Keep the payment proof in the owning session. A reconnect cannot
    // inherit a paid run, but a saved rescue survives normal disconnection.
    internal CharRow? EnterGoldenDream(CharRow row,GoldenDreamCN.Run run)
    {
        lock (run)
        {
            if (!run.Unpaid(row) || !GoldenDreamCN.CanEnter(row))
                return null;
            var started=DateTimeOffset.UtcNow;
            var ticket = GetInventory(row).FirstOrDefault(i => i.ItemId==GoldenDreamCN.Ticket &&
                i.Count is >=1 and <=5 && i.Slot is >=177 and <=232 &&
                AllowedBagPosition(row,i.ItemId,i.Slot) && !LockedInBag(row,i.Slot));
            if (ticket.ItemId!=GoldenDreamCN.Ticket) return null;
            var root = PrepareBagRemoval(row,[(0u,ticket.Slot,ticket.ItemId,1L)],out var bag);
            if (root==null || WriteDebitedInventory(row,root,bag,started) is not {} state) return null;
            var saved = CommitCharacterState(row,state);
            if (saved!=null) run.ConfirmPayment();
            return saved;
        }
    }

    internal CharRow? RecordGoldenRescue(GameSession s)
    {
        if (s.GoldenDream is not {} run || s.Selected is not {} row || !run.RescueScene(s))
            return null;
        if (run.Rescued) return row;
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        if ((root["quest_clear_counts"] ??= new JsonObject()) is not JsonObject counts)
            return null;
        counts["11002"]=1;
        var saved = CommitCharacterState(row,root.ToJsonString());
        if (saved!=null) run.RecordRescue();
        return saved;
    }
}

public sealed partial class GameServer
{
    private GoldenDreamCN.Run? PlanGoldenDream(GameSession s,byte selectedDifficulty)
    {
        if (!AtJoann(s) || s.Selected is not {} row || s.GoldenDream!=null || s.PartyId!=0 ||
            selectedDifficulty>1 || !s.AcceptedQuests.Contains(GoldenDreamCN.Rescue) ||
            !GoldenDreamCN.CanEnter(row)) return null;
        return new GoldenDreamCN.Run(row);
    }

    private async Task ExplainGoldenDreamAsync(Stream stream,GameSession s)
    {
        if (s.GoldenDream is {} run && CurrentPlayer(s) && run.FirstHint(s) is {} hint)
            await ActivityFeedbackAsync(stream,s,hint);
    }

    private async Task MoveGoldenDreamAsync(Stream stream,GameSession s,byte[] body)
    {
        if (!CurrentPlayer(s) || s.GoldenDream is not {} run || !run.Move(s,body))
        {
            await SendAsync(stream,s,1,45,Packets.Fail(20),"golden-dream-door45");
            return;
        }
        await SendAsync(stream,s,1,45,Packets.Ack(),"golden-dream-move45");
        await SendAsync(stream,s,0,29,RoomVisitPacket(s,run.Map(s)),"golden-dream-room29");
    }

    private async Task HandleGoldenRescueAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length is not (6 or 7) || BitConverter.ToUInt16(body,0)!=33 ||
            BitConverter.ToUInt16(body,2)!=GoldenDreamCN.Rescue ||
            body[4]!=0 || body[5]!=0 || (body.Length==7 && body[6]!=0) ||
            !CurrentPlayer(s) || _store.RecordGoldenRescue(s) is not {} row)
        {
            await SendAsync(stream,s,1,33,Packets.Fail(7),"golden-dream-unproven33");
            return;
        }
        ApplyTicketRow(s,row);
        var ack = new List<byte>{1};
        Wire.PutU16(ack,(ushort)GoldenDreamCN.Rescue);
        Wire.PutU32(ack,GoldenDreamCN.Remaining(row));
        await SendAsync(stream,s,1,33,ack.ToArray(),"golden-dream-rescue33");
        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
            QuestCatalog.EffectiveAccepted(row,s.AcceptedQuests),row),"golden-dream-active561");
    }
}
