#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace FreshRoot;

// N29 placement snapshot for 291100320 / 291100322 / 5349. The room/actor
// values were read from the current client's Script.pvf using the existing
// PvfCompare tool. The wire interpretation follows 95JP-Store 0aebe724
// Network/Builders/DungeonPackets.cs StartMap: increasing object keys from
// 402, source ordinal as placement, basis level 130 for PVF relative rows,
// and (0, 0, 255) for ordinary non-special actors. These are the fields the
// old compact catalogue could not supply. This snapshot is data-only; it does
// not grant admission. Packets installs it atomically and TayberrsRifts gates
// a paid C16 on the installed state.
internal static class TayberrsWireCatalog
{
    internal const string EmbeddedResourceName = "FreshRoot.tayberrs-wire.json";
    private const string ExpectedFileSha256 = "DD3B0F2995C106FA6908FF1844B616F41351374F544FFE1D618E4FFA6F9641C0";
    private const string ExpectedClientPvfSha256 = "F72CF714F21066071B8196E69313A5EDDEFC3C61573D08DBFF60506018244BE9";

    internal sealed record Monster(
        ushort Actor, uint Code, byte Level, byte WireType, byte SpecialPassive, byte SpecialPassiveIndex);

    internal sealed record Room(uint MapId, Monster[] Monsters);

    internal sealed record Dungeon(uint Id, int ActorFirst, int ActorLast, string DungeonPath, Room[] Rooms);

    private sealed record WireDocument(
        string? Schema, int Version, string? SourceClientPvfSha256, WireDungeon[]? Dungeons);

    private sealed record WireDungeon(
        uint Id, int ActorFirst, int ActorLast, string? DungeonPath, WireRoom[]? Rooms);

    private sealed record WireRoom(
        uint MapId, string? PvfPath, string? PvfOutputSha256, int[][]? Monsters);

    private sealed record State(Dictionary<uint, Dungeon> Dungeons, string? Error);

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly Lazy<State> Loaded = new(Load, isThreadSafe: true);

    internal static string? LoadError => Loaded.Value.Error;
    internal static bool IsReady => Loaded.Value.Error is null;
    internal static IReadOnlyDictionary<uint, Dungeon> Dungeons => Loaded.Value.Dungeons;

    private static State Load()
    {
        var empty = new Dictionary<uint, Dungeon>();
        try
        {
            using var source = typeof(TayberrsWireCatalog).Assembly.GetManifestResourceStream(EmbeddedResourceName)
                ?? throw new InvalidDataException("missing embedded resource " + EmbeddedResourceName);
            using var buffer = new MemoryStream();
            source.CopyTo(buffer);
            byte[] bytes = buffer.ToArray();
            string hash = Convert.ToHexString(SHA256.HashData(bytes));
            Ensure(hash == ExpectedFileSha256, "embedded SHA-256 mismatch: " + hash);

            WireDocument doc = JsonSerializer.Deserialize<WireDocument>(bytes, JsonOptions)
                ?? throw new InvalidDataException("empty wire envelope");
            Ensure(doc.Schema == "freshroot-tayberrs-wire-v1", "unexpected schema");
            Ensure(doc.Version == 1, "unexpected version");
            Ensure(doc.SourceClientPvfSha256 == ExpectedClientPvfSha256, "unexpected client PVF provenance");
            WireDungeon[] wire = doc.Dungeons ?? throw new InvalidDataException("dungeons missing");
            Ensure(wire.Length == 3 && RiftRoomCatalog.IsLoaded && RiftRoomCatalog.Dungeons.Count == 3,
                "room catalogue unavailable");
            Ensure(wire.Select(x => x.Id).OrderBy(x => x).SequenceEqual(RiftRoomCatalog.Dungeons.Keys.OrderBy(x => x)),
                "dungeon ids differ from compact catalogue");

            var dungeons = new Dictionary<uint, Dungeon>();
            var allMapIds = new HashSet<uint>();
            foreach (WireDungeon rawDungeon in wire)
            {
                RiftRoomCatalog.Dungeon compact = RiftRoomCatalog.GetDungeon(rawDungeon.Id)
                    ?? throw new InvalidDataException("compact dungeon missing " + rawDungeon.Id);
                WireRoom[] rawRooms = rawDungeon.Rooms ?? throw new InvalidDataException("rooms missing " + rawDungeon.Id);
                Ensure(rawRooms.Length == compact.Rooms.Length && rawRooms.Length == 6, "room count " + rawDungeon.Id);
                Ensure(rawDungeon.ActorFirst == 402 && !string.IsNullOrWhiteSpace(rawDungeon.DungeonPath),
                    "actor origin/path " + rawDungeon.Id);
                int nextActor = rawDungeon.ActorFirst;
                var rooms = new List<Room>(rawRooms.Length);
                for (int r = 0; r < rawRooms.Length; r++)
                {
                    WireRoom rawRoom = rawRooms[r];
                    RiftRoomCatalog.Room sourceRoom = compact.Rooms[r];
                    Ensure(rawRoom.MapId == sourceRoom.MapId && allMapIds.Add(rawRoom.MapId), "map id/order " + rawRoom.MapId);
                    Ensure(!string.IsNullOrWhiteSpace(rawRoom.PvfPath) && rawRoom.PvfOutputSha256?.Length == 64,
                        "PVF evidence " + rawRoom.MapId);
                    Ensure(rawRoom.MapId == sourceRoom.MapId, "compact map id " + rawRoom.MapId);
                    int[][] rawMonsters = rawRoom.Monsters ?? throw new InvalidDataException("monsters missing " + rawRoom.MapId);
                    Ensure(rawMonsters.Length == sourceRoom.Monsters.Length, "monster count " + rawRoom.MapId);
                    var monsters = new Monster[rawMonsters.Length];
                    for (int i = 0; i < rawMonsters.Length; i++)
                    {
                        int[] row = rawMonsters[i];
                        RiftRoomCatalog.Monster expected = sourceRoom.Monsters[i];
                        Ensure(row.Length == 6 && row[0] == nextActor && nextActor is >= 402 and <= 460,
                            "actor order " + rawRoom.MapId + "/" + i);
                        Ensure(row[1] > 0 && (uint)row[1] == expected.Code && row[1] == unchecked((int)(uint)row[1]),
                            "monster code " + rawRoom.MapId + "/" + i);
                        Ensure(row[2] == expected.Level && row[2] == compact.BasisLevel && row[2] is >= 1 and <= 255,
                            "monster level " + rawRoom.MapId + "/" + i);
                        Ensure(row[3] == expected.Type && row[3] is 0 or 3, "wire type " + rawRoom.MapId + "/" + i);
                        Ensure(row[4] == 0 && row[5] == 255 && expected.BlocksRoom && !expected.Dummy &&
                               expected.AiScriptIndex is null && expected.NativeSpawnIndex is null &&
                               expected.HellPhase == 0, "non-special flags " + rawRoom.MapId + "/" + i);
                        monsters[i] = new Monster(checked((ushort)row[0]), checked((uint)row[1]),
                            checked((byte)row[2]), checked((byte)row[3]), checked((byte)row[4]), checked((byte)row[5]));
                        nextActor++;
                    }
                    rooms.Add(new Room(rawRoom.MapId, monsters));
                }
                Ensure(nextActor - 1 == rawDungeon.ActorLast && nextActor - 1 == 460, "actor tail " + rawDungeon.Id);
                var built = new Dungeon(rawDungeon.Id, rawDungeon.ActorFirst, rawDungeon.ActorLast,
                    rawDungeon.DungeonPath!, rooms.ToArray());
                Ensure(dungeons.TryAdd(built.Id, built), "duplicate dungeon " + built.Id);
            }
            Ensure(dungeons.Count == 3 && allMapIds.Count == 18, "catalogue count");
            return new State(dungeons, null);
        }
        catch (Exception ex)
        {
            return new State(empty, ex.Message);
        }
    }

    private static void Ensure(bool ok, string what)
    {
        if (!ok) throw new InvalidDataException("tayberrs-wire: " + what);
    }

    internal static string SelfTest()
    {
        void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("tayberrs-wire-selftest FAIL " + name);
        }

        Check(IsReady, "load-error=" + LoadError);
        Check(Dungeons.Count == 3, "dungeons");
        foreach (Dungeon d in Dungeons.Values)
        {
            Check(d.Rooms.Length == 6 && d.Rooms.Sum(r => r.Monsters.Length) == 59, "counts-" + d.Id);
            Check(d.Rooms.SelectMany(r => r.Monsters).Select(m => (int)m.Actor).SequenceEqual(Enumerable.Range(402, 59)),
                "actors-" + d.Id);
            Check(d.Rooms.SelectMany(r => r.Monsters).All(m => m.Level == 130 && m.SpecialPassive == 0 && m.SpecialPassiveIndex == 255),
                "wire-flags-" + d.Id);
            Check(d.Rooms[^1].Monsters.Length == 1 && d.Rooms[^1].Monsters[0].WireType == 3 &&
                  d.Rooms.Take(5).SelectMany(r => r.Monsters).All(m => m.WireType == 0), "types-" + d.Id);
        }
        return "tayberrs-wire PASS tayberrs3 rooms18 actors3x402..460 basis130 sp0/255";
    }
}
