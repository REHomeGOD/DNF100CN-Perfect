#if CN100_SHORTCUTS
#nullable enable
using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;

namespace FreshRoot;

public sealed partial class GameServer
{
    // The local actor link is the existing shortcut pipe. A relay discovery
    // only records that N9 requested a remote route for the same group. It
    // is neither a login, a source of slot IDs, nor a command to advance play.
    private sealed class CompanionDiscovery { internal int Observed; }
    private readonly ConditionalWeakTable<CompanionFormation,CompanionDiscovery> _companionDiscovery = new();

    private bool ObserveCompanionDiscovery(GameSession s,in RelayActor sender,ReadOnlySpan<byte> frame)
    {
        if (frame.Length!=34 || frame[12]!=0 || frame[13]!=2 ||
            BinaryPrimitives.ReadUInt16LittleEndian(frame[18..])!=12 ||
            frame[20]!=0 || frame[21]!=0 || frame[22]!=0 ||
            BinaryPrimitives.ReadUInt16LittleEndian(frame[23..])!=0 ||
            sender.Party!=0 || !s.IsLoopback || s.CompanionGroup is not {} group ||
            !OwnsCompanionRoster(s,group) || !SameRelayVisit(s,sender) || _online.Count!=1 ||
            s.SpecialRunMembers!=0 || !ModCatalog.CollectionEnabled) return false;
        // The relay reader has already checked kind, size, identity and target=0.
        // N9 can reach the game before the normal N26 write has completed.
        var notice=_companionDiscovery.GetValue(group,static _=>new CompanionDiscovery());
        if (Interlocked.Exchange(ref notice.Observed,1)==0)
            _log.Write($"DIAG companion-discovery peer={s.Peer} party={group.PartyNumber} slots={group.Numbers.Length}");
        return true;
    }

    private static bool LinkField(JsonElement payload,string name,uint expected) =>
        payload.TryGetProperty(name,out var field) && field.ValueKind==JsonValueKind.Number &&
        field.TryGetUInt32(out uint value) && value==expected;

    // Called under the same command gate as C16/C37, edits and departures.
    // The request is the local client's complete observed lineup, never a
    // request to construct a roster or to deregister a particular character.
    private object CompanionLink(GameSession s,JsonElement payload)
    {
        // action, pressed, request, cid, first, second, third, scene and map
        // are all required. An extra or duplicate key is not another action.
        int count=0;
        foreach (var field in payload.EnumerateObject()) ++count;
        if (count!=9 || s.Peer<=0 || !CompanionSolo(s) || ActiveCompanionRoster(s) is not {} group ||
            !_companionViews.TryGetValue(s,out var view) || !view.Owns(s) || !view.Same(group) ||
            view.Port!=s.GamePort || view.Actors.Length!=group.Numbers.Length ||
            !payload.TryGetProperty("request",out var request) || request.ValueKind!=JsonValueKind.Number ||
            !request.TryGetUInt32(out uint ticket) || ticket==0) return new { status="changed" };

        uint scene, map;
        if (s.Phase=="Town" && CanEditCompanions(s) && view.Here(s))
        {
            scene=1;
            map=0;
        }
        else if (s.Phase=="Dungeon" && s.CompanionTrip is {} trip && trip.Current(s) &&
            s.MapId!=0 && s.PendingRoom==null && !s.SettlementStarted && !s.SettlementPublished &&
            !s.Op31Sent && !s.PlayerDead && _companionLoadedRooms.TryGetValue(trip,out var loaded) &&
            loaded.Map==s.MapId && loaded.Room==s.Room &&
            (s.CompanionVisit==null || (!s.CompanionVisit.Invalid && !s.CompanionVisit.Settled &&
                ReferenceEquals(s.CompanionVisit.Departure,trip))))
        {
            // Only this trip's real owner C37 and successful N3 writes set loaded.
            scene=3;
            map=s.MapId;
        }
        else return new { status="changed" };
        if (!LinkField(payload,"scene",scene) || !LinkField(payload,"map",map))
            return new { status="changed" };

        for (int i=0;i<group.Numbers.Length;i++)
        {
            int id=group.Numbers[i];
            if (id is <=0 or >=ushort.MaxValue || id==group.Owner ||
                Array.IndexOf(group.Numbers,id)!=i || !TryGetCompanionTownActor(s,id,out var actor) ||
                actor.Role.AccountId!=string.Empty || actor.Role.Id!=id || actor.Slot!=i)
                return new { status="changed" };
        }
        uint first=(uint)group.Numbers[0];
        uint second=group.Numbers.Length>=2 ? (uint)group.Numbers[1] : 0;
        uint third=group.Numbers.Length>=3 ? (uint)group.Numbers[2] : 0;
        if (!LinkField(payload,"first",first) || !LinkField(payload,"second",second) ||
            !LinkField(payload,"third",third)) return new { status="changed" };

        // An identical N9 refresh may keep an existing actor and send no further
        // discovery. The live round-trip over this pipe is the handoff in both cases.
        bool seen=_companionDiscovery.TryGetValue(group,out var notice) && Volatile.Read(ref notice.Observed)!=0;
        return new { status="local", cid=group.Owner, party=(int)group.PartyNumber,
            request=ticket, scene, map, first, second, third, discovery=seen ? 1 : 0 };
    }
}
#endif
