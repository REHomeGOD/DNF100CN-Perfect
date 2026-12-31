#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

// Anton raid dungeon layouts/rooms (data extracted from the raid PVF maze
// definitions). Multiplayer adaptation: quake settlement validates this
// squad visit, not a shared single visit.
public static class AntonRaidDungeons
{
    public sealed record Room(uint Id, byte X, byte Y);
    public sealed record Layout(uint Id, uint First, uint Boss, Room[] Rooms);
    internal sealed record AntonRoom(uint Id, byte X, byte Y, long[][] Monsters);

    // 218 energy-cut minimap device rooms: 5 small transfer devices
    // (icon 6) and the (2,2) Tomeru room (icon 4).
    private static readonly (byte X, byte Y)[] EnergyCutBatteryRooms =
        [(0, 1), (2, 1), (1, 2), (0, 3), (2, 3)];
    private static readonly (byte X, byte Y)[] EnergyCutTomeruRooms = [(2, 2)];

    public static readonly Lazy<Layout[]> Layouts = new(() =>
    {
        using var stream = typeof(AntonRaidDungeons).Assembly
            .GetManifestResourceStream("FreshRoot.anton-raid-layouts.json")
            ?? throw new InvalidDataException("Missing embedded anton-raid-layouts.json");
        return JsonSerializer.Deserialize<Layout[]>(stream)
            ?? throw new InvalidDataException("Invalid anton-raid-layouts.json");
    });

    private static readonly Lazy<Dictionary<uint, Layout>> ByDungeon = new(() =>
        Layouts.Value.ToDictionary(static l => l.Id));

    public static readonly Lazy<HashSet<uint>> AllMapIds = new(() =>
        Layouts.Value.SelectMany(static l => l.Rooms.Select(static r => r.Id)).ToHashSet());

    public static Layout? Find(uint dungeonId) => ByDungeon.Value.GetValueOrDefault(dungeonId);

    public static uint[]? OrderedRooms(uint dungeonId) =>
        Find(dungeonId) is { } layout
            ? layout.Rooms.OrderBy(r => r.Id == layout.First ? 0 : 1).Select(static r => r.Id).ToArray()
            : null;

    // N28 offset +13 carries the randomized-object coordinate groups; for
    // 218 this lights the battery rooms and the Tomeru marker.
    public static byte[] WithRandomizedMinimapIcons(uint dungeonId, byte[] baseInfo)
    {
        if (dungeonId != 218u || baseInfo.Length < 38) return baseInfo;
        var w = new List<byte>(52);
        for (int i = 0; i < 13; i++) w.Add(baseInfo[i]);
        w.Add(2);
        w.Add((byte)EnergyCutBatteryRooms.Length);
        foreach (var (x, y) in EnergyCutBatteryRooms) { w.Add(x); w.Add(y); }
        w.Add((byte)EnergyCutTomeruRooms.Length);
        foreach (var (x, y) in EnergyCutTomeruRooms) { w.Add(x); w.Add(y); }
        for (int i = 14; i < baseInfo.Length; i++) w.Add(baseInfo[i]);
        return w.ToArray();
    }

    // 212/214 quake: both side elites (402/403) must fall before the north
    // hall terminal device (actor 404, code 70226) may settle the dungeon.
    public const uint QuakeTerminalActor = 404u;

    public static bool TryGetStronglegRooms(uint dungeonId,
        out uint leftMap, out uint rightMap, out uint northMap)
    {
        switch (dungeonId)
        {
            case 212u: leftMap = 32221u; rightMap = 32220u; northMap = 32222u; return true;
            case 214u: leftMap = 32241u; rightMap = 32240u; northMap = 32242u; return true;
            default: leftMap = rightMap = northMap = 0u; return false;
        }
    }

    public static bool StronglegSidesCleared(GameSession s, uint leftMap, uint rightMap) =>
        s.KilledByMap.TryGetValue(leftMap, out var left) && left.Contains(402u) &&
        s.KilledByMap.TryGetValue(rightMap, out var right) && right.Contains(403u);
}

public static partial class Packets
{
    internal static void LoadAntonRaidRooms()
    {
        using var stream = typeof(Packets).Assembly
            .GetManifestResourceStream("FreshRoot.anton-raid-rooms.json")
            ?? throw new InvalidDataException("Missing embedded anton-raid-rooms.json");
        var rooms = JsonSerializer.Deserialize<AntonRaidDungeons.AntonRoom[]>(stream)
            ?? throw new InvalidDataException("Invalid anton-raid-rooms.json");
        foreach (var r in rooms)
            StartMapRooms[r.Id] = (r.X, r.Y,
                r.Monsters.Select(static m => ((ushort)m[0], (uint)m[1], (byte)m[2],
                    (byte)m[3], (byte)m[4], (byte)m[5])).ToArray());
        foreach (int dgn in AntonRaidCatalog.AllDungeonIds)
            DungeonBasisLevel[(uint)dgn] = 115;
    }
}

public sealed partial class GameServer
{
    private bool InAntonVisit(GameSession s) =>
        s.Anton != null && s.AntonVisitToken != Guid.Empty
        && s.Anton.FindVisit(s.AntonVisitToken) is { } visit
        && visit.Dungeon == (int)s.DungeonId
        && s.Selected != null && visit.Members.Contains(s.Selected.Id);

    // 212/214 north-hall terminal exit report; early/cross-room reports are
    // swallowed, side elites keep the generic C39 kill/drop flow.
    private async Task<bool> HandleAntonRaidQuakeReportAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!AntonRaidDungeons.TryGetStronglegRooms(s.DungeonId,
                out uint leftMap, out uint rightMap, out uint northMap))
            return false;
        if (!CurrentPlayer(s) || !IsAntonChannel(s) || !InAntonVisit(s) || s.PlayerDead
            || s.Phase is not ("Dungeon" or "DungeonSelect") || s.SettlementPublished)
            return true;
        if (!CombatDeathFrame.ActorReport(body, out bool scriptedExit))
            return true;
        uint actorId = BitConverter.ToUInt32(body, 0);
        if (s.MapId != northMap)
        {
            if (s.Phase != "Dungeon" || s.SettlementStarted || scriptedExit)
                return true;
            return !((s.MapId == leftMap && actorId == 402u)
                     || (s.MapId == rightMap && actorId == 403u));
        }
        if (actorId != AntonRaidDungeons.QuakeTerminalActor
            || !AntonRaidDungeons.StronglegSidesCleared(s, leftMap, rightMap)
            || !scriptedExit)
            return true;
        if (!s.KilledByMap.TryGetValue(northMap, out var removed))
            s.KilledByMap[northMap] = removed = new HashSet<uint>();
        removed.Add(AntonRaidDungeons.QuakeTerminalActor);
        await ConfirmAntonRaidQuakeEndAsync(stream, s, acknowledge: true);
        return true;
    }

    private async Task ConfirmAntonRaidQuakeEndAsync(Stream stream, GameSession s,
        bool acknowledge = false)
    {
        if (!AntonRaidDungeons.TryGetStronglegRooms(s.DungeonId,
                out uint leftMap, out uint rightMap, out uint northMap))
            return;
        bool cleared = CurrentPlayer(s) && IsAntonChannel(s) && InAntonVisit(s)
            && s.Phase == "Dungeon" && !s.SettlementStarted && !s.SettlementPublished
            && !s.PlayerDead && s.MapId == northMap
            && AntonRaidDungeons.StronglegSidesCleared(s, leftMap, rightMap)
            && s.KilledByMap.TryGetValue(northMap, out var end)
            && end.Contains(AntonRaidDungeons.QuakeTerminalActor);
        if (cleared) s.SettlementStarted = s.Op31Sent = true;
        if (acknowledge)
            await SendAsync(stream, s, 0, 38,
                Packets.GroundDeath((ushort)AntonRaidDungeons.QuakeTerminalActor, 0, []),
                "anton-raid-quake-terminal38");
        if (cleared)
            await SendAsync(stream, s, 0, 31, new byte[1], "anton-raid-quake-clear31");
    }
}
