#if CN100_SHORTCUTS
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // The trip belongs to one successful selection. Re-entering the same
    // dungeon gets a new key, even when the town party has not changed.
    private sealed class CompanionLoadedRoom
    {
        internal uint Map;
        internal int Room;
    }
    private readonly ConditionalWeakTable<CompanionDeparture,CompanionLoadedRoom> _companionLoadedRooms = new();

    // Only the owner's actual C37 reaches this point, after the normal N30
    // and owner N3. N3 updates registered users, it does not create actors
    // or acknowledge network peers. Keep the N9 order and exclude slot zero.
    private async Task PublishCompanionLoadedAsync(Stream stream,GameSession s,byte[] report)
    {
        if (s.CompanionTrip is not {} trip || report.Length!=8 || s.Stream!=stream ||
            s.Phase!="Dungeon" || s.PendingRoom!=null || s.MapId==0 || s.DungeonId==0 ||
            s.DungeonEnteredAt==default || s.Closing || s.ExitHandled || s.PlayerDead ||
            s.SettlementStarted || s.SettlementPublished || s.Op31Sent ||
            s.DungeonId==7115 || TutorialCatalog.IsTutorial(s.DungeonId) ||
            !CompanionSolo(s) || ActiveCompanionRoster(s)==null ||
            s.Selected is not {} owner || trip.Numbers.Length is <1 or >3) return;
        if (s.CompanionVisit is {} visit &&
            (!ReferenceEquals(visit.Departure,trip) || visit.Invalid || visit.Settled)) return;

        uint map=s.MapId;
        int room=s.Room;
        var last=_companionLoadedRooms.GetValue(trip,static _=>new CompanionLoadedRoom());
        if (last.Map==map && last.Room==room) return;
        var states=new List<byte>(1+3*trip.Numbers.Length) { (byte)trip.Numbers.Length };
        foreach(int number in trip.Numbers)
        {
            if (number is <=0 or >=ushort.MaxValue || number==owner.Id || _online.ContainsKey(number)) return;
            Wire.PutU16(states,(ushort)number);
            states.Add(S100LogBytes.DungeonOp3[3]);
        }
        // Dispatch holds the same command gate as C16/C45. Do not mark a
        // failed write as published or wait for fictitious client reports.
        await SendAsync(stream,s,0,3,states.ToArray(),"companion-loaded3");
        last.Map=map;
        last.Room=room;
    }
}
#endif
