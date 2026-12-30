#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public static partial class Packets
{
    // True only after every validated production map was installed in the
    // live StartMapRooms dictionary. C16 admission reads this flag too, so a
    // failed or partial load cannot charge a character for an empty room.
    internal static bool TayberrsRoomsRuntimeWired { get; private set; }

    private static void LoadTayberrsRooms()
    {
        TayberrsRoomsRuntimeWired = false;
        if (!TayberrsWireCatalog.IsReady || !RiftRoomCatalog.IsLoaded) return;
        var wire = TayberrsWireCatalog.Dungeons.Values.OrderBy(d => d.Id).ToArray();
        var seen = new HashSet<uint>();

        // Validate the complete set before touching StartMapRooms. No existing
        // map may be replaced, and no invalid subset may become reachable.
        if (wire.Length != 3 || wire.Sum(d => d.Rooms.Length) != 18 ||
            wire.SelectMany(d => d.Rooms).Any(r => r.MapId == 0 || !seen.Add(r.MapId) || StartMapRooms.ContainsKey(r.MapId)))
            return;
        foreach (var dungeon in wire)
        {
            if (dungeon.Rooms.Length != 6) return;
            for (int r = 0; r < dungeon.Rooms.Length; r++)
            {
                var monsters = dungeon.Rooms[r].Monsters;
                if (monsters.Length == 0) return;
                for (int i = 0; i < monsters.Length; i++)
                    if (monsters[i].WireType != (r == 5 && i == monsters.Length - 1 ? (byte)3 : (byte)0)) return;
            }
        }
        foreach (var dungeon in wire)
            for (int r = 0; r < dungeon.Rooms.Length; r++)
            {
                var room = dungeon.Rooms[r];
                StartMapRooms.Add(room.MapId, (checked((byte)r), (byte)0,
                    room.Monsters.Select(m => (m.Actor, m.Code, m.Level, m.WireType, m.SpecialPassive, m.SpecialPassiveIndex)).ToArray()));
            }
        TayberrsRoomsRuntimeWired = true;
    }

    internal static string TayberrsRoomsSelfTest()
    {
        void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("tayberrs-room-wire-selftest FAIL " + name);
        }

        Check(TayberrsRoomsRuntimeWired, "runtime-installed");
        Check(TayberrsWireCatalog.IsReady, "wire-catalogue=" + TayberrsWireCatalog.LoadError);
        uint[][] expectedMaps =
        {
            new uint[] { 292104941u, 292104942u, 292104943u, 292104944u, 292104945u, 292104948u },
            new uint[] { 292104961u, 292104962u, 292104963u, 292104964u, 292104965u, 292104966u },
            new uint[] { 59939u, 59940u, 59941u, 59942u, 59943u, 59944u }
        };
        uint[] dungeons = { 291100320u, 291100322u, 5349u };
        const uint Seed = 0x12345678u;
        int maps = 0, rows = 0;
        for (int d = 0; d < dungeons.Length; d++)
        {
            uint dungeonId = dungeons[d];
            Check(DungeonRooms(dungeonId).SequenceEqual(expectedMaps[d]), "dungeon-map-order-" + dungeonId);
            Check(DungeonFirstRoom(dungeonId) == expectedMaps[d][0], "start-map-" + dungeonId);
            for (int r = 0; r < expectedMaps[d].Length; r++)
            {
                uint mapId = expectedMaps[d][r];
                var expected = StartMapRooms[mapId];
                Check(expected.X == r && expected.Y == 0, "grid-" + mapId);
                Check(RoomMonsterCount(mapId) == expected.Monsters.Length, "count-" + mapId);
                Check(IsBossRoom(mapId) == (r == 5), "boss-room-" + mapId);
                byte[] packet = StartMap(mapId, Seed);
                Check(packet.Length == 23 + expected.Monsters.Length * 22 && packet[0] == r && packet[1] == 0 &&
                      packet[7] == 2 && BitConverter.ToUInt32(packet, 3) == Seed &&
                      BitConverter.ToUInt32(packet, 14) == mapId && packet[18] == expected.Monsters.Length,
                    "n29-header-" + mapId);
                int at = 19;
                for (int i = 0; i < expected.Monsters.Length; i++, at += 22)
                {
                    var m = expected.Monsters[i];
                    Check(BitConverter.ToUInt16(packet, at) == 0 &&
                          BitConverter.ToUInt32(packet, at + 2) == (uint)i &&
                          BitConverter.ToUInt16(packet, at + 6) == m.Actor &&
                          BitConverter.ToUInt32(packet, at + 8) == m.Code &&
                          packet[at + 12] == m.Level && packet[at + 13] == m.WireType &&
                          packet[at + 14] == 0 && packet[at + 15] == m.SpecialPassive &&
                          packet[at + 16] == m.SpecialPassiveIndex &&
                          BitConverter.ToUInt32(packet, at + 17) == 0 && packet[at + 21] == 0,
                        "n29-row-" + mapId + "/" + i);
                    rows++;
                }
                Check(packet[at] == 0 && packet[at + 1] == 0 && packet[at + 2] == 0 && packet[at + 3] == 255,
                    "n29-tail-" + mapId);
                maps++;
            }
        }
        Check(maps == 18 && rows == 177, "coverage");
        return "tayberrs-room-wire-selftest PASS n29-headers-tails placements actors codes levels flags maps=18 rows=177";
    }
}
