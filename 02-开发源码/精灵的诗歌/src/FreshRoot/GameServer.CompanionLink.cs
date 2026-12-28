#if CN100_SHORTCUTS
#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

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
            sender.Party!=0 || s.CompanionGroup is not {} group ||
            !OwnsCompanionRoster(s,group) || !SameRelayVisit(s,sender) ||
            s.SpecialRunMembers!=0 || !ModCatalog.CollectionEnabled) return false;
        // The relay reader has already checked kind, size, identity and target=0.
        // N9 can reach the game before the normal N26 write has completed.
        var notice=_companionDiscovery.GetValue(group,static _=>new CompanionDiscovery());
        if (Interlocked.Exchange(ref notice.Observed,1)==0)
            _log.Write($"DIAG companion-discovery peer={s.Peer} party={group.PartyNumber} slots={group.Numbers.Length}");
        return true;
    }

    // Cloud players are remote: the shortcut pipe that locally registers AI
    // members does not exist on Linux, so the party HUD stays at 连接中.
    // Give each AI member a synthetic relay identity through N11 (sent before
    // N9, which caches actor+44 as the peer destination) and answer the
    // owner's relay traffic as those peers.
    private const uint CompanionPeerBase = 0x7E000000u;
    private static uint CompanionPeerIdentity(int number) => CompanionPeerBase | (uint)(ushort)number;
    private int _companionRelayLogged;

    private async Task PublishCompanionPeersAsync(Stream stream,GameSession s,CompanionFormation group)
    {
        if (s.Peer<=0 || group.Numbers.Length is <1 or >3) return;
        var ep=s.UdpEndpoint;
        if (ep==null || ep.PortWord==0)
            ep=new PartyUdp.UdpEndpoint(5,0,0,280,512);
        var peers=new List<(ushort,PartyUdp.UdpEndpoint,uint,byte)>();
        foreach (int id in group.Numbers)
        {
            if (id is <=0 or >=ushort.MaxValue) return;
            peers.Add(((ushort)id,ep,CompanionPeerIdentity(id),PartyUdp.DefaultStamina));
        }
        NoteRelayWindow(s);
        await SendAsync(stream,s,0,11,PartyUdp.BuildPeers11(peers),
            $"companion-peers11 owner={group.Owner} peers=[{string.Join(",",group.Numbers)}]");
    }

    private async Task<bool> TryAnswerCompanionRelayAsync(GameSession owner,RelayConnection link,byte[] frame,uint target,CancellationToken ct)
    {
        if (owner.PartyId!=0 || owner.Selected==null || owner.CompanionGroup is not {} group ||
            !OwnsCompanionRoster(owner,group) || !ModCatalog.CollectionEnabled) return false;
        var slots=new List<int>();
        if (target==0)
        {
            if (!ObserveCompanionDiscovery(owner,CaptureRelayActor(owner),frame)) return false;
            for (int i=0;i<group.Numbers.Length;i++) slots.Add(i);
        }
        else
        {
            int found=-1;
            for (int i=0;i<group.Numbers.Length;i++)
                if (CompanionPeerIdentity(group.Numbers[i])==target) found=i;
            if (found<0) return false;
            slots.Add(found);
        }
        uint me=(uint)owner.Peer;
        bool bootstrap=frame.Length==34 && frame[12]==0 && frame[13]==2 &&
            BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(18))==12;
        if (Interlocked.Increment(ref _companionRelayLogged)<=60)
            _log.Write($"DIAG companion-relay peer={me} target={target} bytes={frame.Length} bootstrap={(bootstrap?1:0)} payload={Convert.ToHexString(frame.AsSpan(13,Math.Min(48,frame.Length-13)))}");
        var replies=new List<byte[]>();
        foreach (int i in slots)
        {
            uint peer=CompanionPeerIdentity(group.Numbers[i]);
            byte slot=(byte)(i+1);
            if (bootstrap)
            {
                var reply=(byte[])frame.Clone();
                BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(4),peer);
                BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(8),me);
                reply[20]=slot;
                // The echoed discovery body is opcode 0, slot 0, subtype 3.
                // Subtype 3 is ignored, and slot 0 is the owner, so the
                // companion connecting flag stays set. Answer as subtype 1
                // from this companion slot; that path clears 0x20A5E1.
                RewriteCompanionBootstrapBody(reply,slot);
                replies.Add(reply);
            }
        }
        if (replies.Count==0) return true;
        await link.WriteGate.WaitAsync(ct);
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var stream=link.Client.GetStream();
            foreach (var reply in replies)
                await stream.WriteAsync(reply,timeout.Token);
        }
        finally { link.WriteGate.Release(); }
        if (_companionRelayLogged<=60)
            _log.Write($"DIAG companion-relay-reply peer={me} replies={replies.Count} bootstrap={(bootstrap?1:0)}");
        return true;
    }


    // Peer opcode 0 body: slot, subtype, state, u16. Body is rotated/XORed
    // with the client key (rot 5, xor 0xAD). Checksum is the client's CRC.
    private static void RewriteCompanionBootstrapBody(byte[] reply, byte slot)
    {
        if (reply.Length < 34) return;
        Span<byte> body = reply.AsSpan(29, 5);
        Span<byte> plain = stackalloc byte[5];
        for (int i = 0; i < 5; i++)
            plain[i] = (byte)(Rol8(body[i], 5) ^ 0xAD);
        plain[0] = slot;
        plain[1] = 1;
        if (plain[2] == 2) plain[2] = 1;
        for (int i = 0; i < 5; i++)
            body[i] = Ror8((byte)(plain[i] ^ 0xAD), 5);
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(25), CompanionPeerCrc(plain));
    }

    private static byte Rol8(byte value, int count)
    {
        count &= 7;
        return count == 0 ? value : (byte)((value << count) | (value >> (8 - count)));
    }

    private static byte Ror8(byte value, int count)
    {
        count &= 7;
        return count == 0 ? value : (byte)((value >> count) | (value << (8 - count)));
    }

    private static uint CompanionPeerCrc(ReadOnlySpan<byte> data)
    {
        uint[] table = CompanionCrcTable();
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data)
        {
            int sb = b < 128 ? b : b - 256;
            crc = (crc >> 8) ^ table[(sb ^ (int)crc) & 0xFF];
        }
        return ~crc;
    }

    private static uint[]? _companionCrcTable;
    private static uint[] CompanionCrcTable()
    {
        if (_companionCrcTable != null) return _companionCrcTable;
        var table = new uint[256];
        const uint polyA = 0x0D080109u;
        const uint polyB = 0x40B09020u;
        uint esi = 1;
        uint r14 = 0x80;
        while (true)
        {
            uint eax = (esi & 1) != 0 ? polyA + polyB : 0;
            esi >>= 1;
            uint ebp = r14 * 2;
            esi ^= eax;
            uint edi = 0;
            while (true)
            {
                uint edx = table[edi] ^ esi;
                table[(edi + r14) & 0xFF] = edx;
                edi += ebp;
                if (edi >= 0x100) break;
            }
            r14 >>= 1;
            if (r14 == 0) break;
        }
        _companionCrcTable = table;
        return table;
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
