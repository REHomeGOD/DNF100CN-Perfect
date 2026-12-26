using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private readonly record struct RelayActor(int Visit,int Id,string Account,uint Party,int Port,uint Dungeon,long Entered,
        string Phase,uint Map,int Room);
    private static bool SameRelayVisit(GameSession session,in RelayActor actor) =>
        !session.Closing && session.Authed && session.Account==actor.Account && session.GamePort==actor.Port &&
        session.Selected?.Id==actor.Id && session.PartyId==actor.Party &&
        session.DungeonId==actor.Dungeon && session.DungeonEnteredAt.UtcTicks==actor.Entered &&
        session.Phase==actor.Phase && session.MapId==actor.Map && session.Room==actor.Room &&
        Volatile.Read(ref session.RelayVisit)==actor.Visit;
    private static RelayActor CaptureRelayActor(GameSession s) =>
        new(Volatile.Read(ref s.RelayVisit),s.Selected!.Id,s.Account,s.PartyId,s.GamePort,s.DungeonId,
            s.DungeonEnteredAt.UtcTicks,s.Phase,s.MapId,s.Room);
    // Native client 4B8B136 registers with {U16 kind=0,U16 size=13,
    // U32 source,U32 destination,U8 compressed=0}; both IDs are its login ID.
    // 4B8B775 sends kind=2 keepalives. 4B8B89D..4B8B8A3 explicitly
    // sets data kind=1 before compression/send. Data is delivered
    // to 4341D30, which checks destination@8 before consuming the peer payload.
    private sealed record RelayConnection(GameSession Owner, TcpClient Client, SemaphoreSlim WriteGate);
    private readonly ConcurrentDictionary<uint, RelayConnection> _relayClients = new();
    // Short window after an endpoint-map (N11) refresh during which a relay
    // registration from a different egress IP is accepted (see FindRelayOwner).
    private readonly ConcurrentDictionary<uint, DateTime> _relayWindow = new();
    internal void NoteRelayWindow(GameSession s)
    { if (s.Peer != 0) _relayWindow[(uint)s.Peer] = DateTime.UtcNow.AddSeconds(60); }
    private readonly SemaphoreSlim _relayCapacity = new(64, 64);
    private int _relayRejectedHeaders;

    public async Task RunRelayAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            if (!_relayCapacity.Wait(0)) { client.Dispose(); continue; }
            _ = HandleRelayAsync(client, ct);
        }
    }

    private static async Task<byte[]> ReadRelayFrameAsync(Stream stream, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        byte[] header = new byte[13];
        await stream.ReadExactlyAsync(header, timeout.Token);
        int length = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2));
        if (length < 13 || length > 8192) throw new InvalidDataException("relay frame bounds");
        byte[] frame = new byte[length];
        header.CopyTo(frame, 0);
        if (length > 13) await stream.ReadExactlyAsync(frame.AsMemory(13), timeout.Token);
        return frame;
    }

    private GameSession? FindRelayOwner(uint peer, string address, out bool ipMismatch)
    {
        ipMismatch = false;
        var exact = _online.Values.FirstOrDefault(s =>
            (uint)s.Peer == peer && s.RemoteAddress == address && CurrentPlayer(s));
        if (exact != null) return exact;
        // Accelerators/VPNs can egress the game TCP and the relay TCP from
        // different public IPs (2026-12-25: game 180.x, relay 118.x, ~50
        // rejected retries, party never connected). The native registration
        // frame carries no credential, so only accept a mismatched IP inside
        // the 60s window after that peer's endpoint map was (re)sent, while
        // it is in a multi-member party and no relay slot is taken yet.
        var candidate = _online.Values.FirstOrDefault(s =>
            (uint)s.Peer == peer && CurrentPlayer(s) &&
            (s.PartyId != 0 && _parties.Members(s.PartyId).Count >= 2
             || FreeDuelMembersOf(s).Length >= 2));
        if (candidate == null || _relayClients.ContainsKey(peer) ||
            !_relayWindow.TryGetValue(peer, out var until) || until <= DateTime.UtcNow)
            return null;
        ipMismatch = true;
        return candidate;
    }

    private bool RelayMembers(GameSession from, GameSession to)
    {
        if (!CurrentPlayer(from) || !CurrentPlayer(to) || from == to
            || from.GamePort != to.GamePort || !SameUdpContext(from, to)) return false;
        // 自由決鬥房成員同房即放行(無普通隊伍PartyId)。
        if (SameFreeDuelRoom(from, to)) return true;
        if (from.PartyId == 0 || from.PartyId != to.PartyId) return false;
        // SameUdpContext only compares DungeonId when both are in a dungeon.
        // In town DungeonId is a stale leftover (2026-12-25 log: 11 vs 7125)
        // and comparing it dropped every town bootstrap frame (78/78).
        var members = _parties.Members(from.PartyId);
        return members.Any(m => m.Item1 == from.Account && m.Item2 == (uint)from.Selected!.Id) &&
               members.Any(m => m.Item1 == to.Account && m.Item2 == (uint)to.Selected!.Id);
    }

    private async Task HandleRelayAsync(TcpClient client, CancellationToken ct)
    {
        uint identity = 0;
        RelayConnection? connection = null;
        string remote = client.Client.RemoteEndPoint?.ToString() ?? "?";
        int received = 0, forwarded = 0, heartbeats = 0, missing = 0, denied = 0;
        try
        {
            using (client)
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                byte[] first = await ReadRelayFrameAsync(stream, ct);
                identity = BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(4));
                var owner = FindRelayOwner(identity, ((IPEndPoint)client.Client.RemoteEndPoint!).Address.ToString(), out bool ipMismatch);
                if (first.Length != 13 || BinaryPrimitives.ReadUInt16LittleEndian(first) != 0 || first[12] != 0 ||
                    identity == 0 || BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(8)) != identity || owner == null)
                    throw new InvalidDataException("relay registration rejected");
                connection = new RelayConnection(owner, client, new SemaphoreSlim(1, 1));
                if (!_relayClients.TryAdd(identity, connection))
                {
                    // 95JP relay rebinds a reconnecting source; a dead connection
                    // otherwise holds the identity for the 30s read timeout and
                    // party P2P stalls after a NAT flap. Replace only when the
                    // old slot is the same session or no longer a live player;
                    // the old finally removes by (identity,connection) pair, so
                    // it cannot evict this new connection.
                    if (!_relayClients.TryGetValue(identity, out var stale) ||
                        (stale.Owner != owner && CurrentPlayer(stale.Owner)) ||
                        !_relayClients.TryUpdate(identity, connection, stale))
                        throw new InvalidDataException("relay identity already connected");
                    stale.Client.Dispose();
                    _log.Write($"DIAG relay-reregistered peer={identity} char={owner.Selected!.Id}");
                }
                _log.Write($"DIAG relay-registered peer={identity} char={owner.Selected!.Id} remote={remote} ipMismatch={ipMismatch} gameRemote={owner.RemoteAddress}");
                uint auditedMap=0;int auditCount=0;
                while (!ct.IsCancellationRequested && CurrentPlayer(owner))
                {
                    byte[] frame = await ReadRelayFrameAsync(stream, ct);
                    ushort kind = BinaryPrimitives.ReadUInt16LittleEndian(frame);
                    uint source = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(4));
                    uint target = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(8));
                    if (kind == 2 && frame.Length == 13 && source == 0 && target == 0 && frame[12] == 0) { heartbeats++; continue; }
                    if (++received <= 4)
                        _log.Write($"DIAG relay-received peer={identity} kind={kind} source={source} target={target} bytes={frame.Length} compressed={frame[12]}");
                    if (kind != 1 || frame.Length == 13 || source != identity || frame[12] > 1)
                    {
                        if (Interlocked.Increment(ref _relayRejectedHeaders) <= 16)
                            _log.Write($"DIAG relay-rejected-header peer={identity} bytes={frame.Length} header13={Convert.ToHexString(frame.AsSpan(0,13))}");
                        throw new InvalidDataException("relay data header rejected");
                    }
                    RelayConnection[] destinations;
                    bool discovery = target == 0;
                    if (discovery)
                    {
#if CN100_SHORTCUTS
                        if (owner.PartyId==0 && owner.Selected!=null && ObserveCompanionDiscovery(owner,CaptureRelayActor(owner),frame)) continue;
#endif
                        var duelMembers = FreeDuelMembersOf(owner);
                        var members = duelMembers.Length >= 2
                            ? duelMembers.Select(m => (m.Account, (uint)m.Selected!.Id)).ToList()
                            : _parties.Members(owner.PartyId);
                        int sourceSlot = duelMembers.Length >= 2
                            ? FreeDuelSeatOf(owner)
                            : members.FindIndex(m => m.Item1 == owner.Account && m.Item2 == (uint)owner.Selected!.Id);
                        // Captured 34-byte bootstrap: native type2, payload size12,
                        // source slot@20 (4B88E65), stream slot0@21. This is the
                        // bounded initial discovery control, not arbitrary data.
                        if (members.Count < 2 || members.Count > 8 || frame.Length != 34 || frame[12] != 0 ||
                            frame[13] != 2 || BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(18)) != 12 ||
                            sourceSlot < 0 || frame[20] != sourceSlot || frame[21] != 0)
                        {
                            if (++missing <= 4) _log.Write($"DIAG relay-drop-bootstrap source={identity} party={owner.PartyId} sourceSlot={sourceSlot}");
                            continue;
                        }
                        destinations = members.Where(m => m.Item1 != owner.Account)
                            .Select(m => _online.TryGetValue((int)m.Item2, out var member) && member.Account == m.Item1 &&
                                _relayClients.TryGetValue((uint)member.Peer, out var link) && link.Owner == member ? link : null)
                            .Where(link => link != null).Cast<RelayConnection>().ToArray();
                        if (received <= 4)
                            _log.Write($"DIAG relay-bootstrap-routing source={identity} slot={sourceSlot} party={owner.PartyId} targets=[{string.Join(",",destinations.Select(d=>d.Owner.Peer))}]");
                    }
                    else if (_relayClients.TryGetValue(target, out var link)) destinations = new[] { link };
                    else
                    {
                        if (++missing <= 4)
                            _log.Write($"DIAG relay-drop-target peer={identity} target={target} connected=[{string.Join(",",_relayClients.Keys.Order())}]");
                        continue;
                    }
                    foreach (var destination in destinations)
                    {
                    target = (uint)destination.Owner.Peer;
                    await destination.WriteGate.WaitAsync(ct);
                    try
                    {
                        // Re-check membership after acquiring the writer so a queued
                        // frame cannot be forwarded after either player leaves.
                        if (!RelayMembers(owner, destination.Owner))
                        {
                            if (++denied <= 4)
                                _log.Write($"DIAG relay-drop-members source={identity} target={target} fromChar={owner.Selected?.Id} toChar={destination.Owner.Selected?.Id} parties={owner.PartyId}/{destination.Owner.PartyId} ports={owner.GamePort}/{destination.Owner.GamePort} phases={owner.Phase}/{destination.Owner.Phase} dungeons={owner.DungeonId}/{destination.Owner.DungeonId}");
                            continue;
                        }
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        timeout.CancelAfter(TimeSpan.FromSeconds(3));
                        byte[] outgoing = frame;
                        if (discovery)
                        {
                            outgoing = (byte[])frame.Clone();
                            BinaryPrimitives.WriteUInt32LittleEndian(outgoing.AsSpan(8), target);
                        }
                        if(owner.Phase=="Dungeon"){
                            if(auditedMap!=owner.MapId){auditedMap=owner.MapId;auditCount=0;}
                            if(auditCount++<16){var slots=_parties.Members(owner.PartyId);int fromSlot=slots.FindIndex(m=>m.Item2==(uint)owner.Selected.Id);int toSlot=slots.FindIndex(m=>m.Item2==(uint)destination.Owner.Selected.Id);
                             _log.Write($"DIAG combat-relay party={owner.PartyId} dungeon={owner.DungeonId} map={owner.MapId} sourceChar={owner.Selected.Id} sourcePeer={identity} sourceSlot={fromSlot} targetChar={destination.Owner.Selected.Id} targetPeer={target} targetSlot={toSlot} compressed={outgoing[12]} bytes={outgoing.Length} payload64={Convert.ToHexString(outgoing.AsSpan(13,Math.Min(64,outgoing.Length-13)))} sha256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(outgoing))}");
                            }
                        }
                        await destination.Client.GetStream().WriteAsync(outgoing, timeout.Token);
                        if (++forwarded <= 4)
                            _log.Write($"DIAG relay-forward source={identity} target={target} bytes={frame.Length}");
                    }
                    finally { destination.WriteGate.Release(); }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or SocketException or OperationCanceledException or ObjectDisposedException)
        { _log.Write($"DIAG relay-closed peer={identity} remote={remote} reason={ex.Message}"); }
        finally
        {
            client.Dispose();
            if (connection != null)
                _log.Write($"DIAG relay-summary peer={identity} received={received} forwarded={forwarded} heartbeats={heartbeats} missingTarget={missing} deniedMembership={denied}");
            if (connection != null)
                ((System.Collections.Generic.ICollection<System.Collections.Generic.KeyValuePair<uint, RelayConnection>>)_relayClients)
                    .Remove(new(identity, connection));
            _relayCapacity.Release();
        }
    }
}
