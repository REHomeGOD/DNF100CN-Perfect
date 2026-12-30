#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace FreshRoot;

// Read-only room catalogue for the three production Tayberrs entries. This
// file validates the Serve100 metadata (maps, actor codes, types and boss);
// it is not itself an N29 wire projection. TayberrsWireCatalog supplies the
// missing actor/SpecialPassive fields from the current client PVF and Packets
// installs both only after the wire snapshot cross-checks this catalogue.
internal static class RiftRoomCatalog
{
    internal const string EmbeddedResourceName = "FreshRoot.freshroot-rift-compact.json";
    internal static bool IsRuntimeWired => Packets.TayberrsRoomsRuntimeWired;

    private const string ExpectedFileSha256 = "FA4BAD990FCEA9D3B3F7AE9D5FD43D4A6A03B8986A17FF1DF9368DB5752204B3";
    private const string ExpectedSourceSha256 = "0554E0D10C3466AB428893714CF0CD43F490E29458206701DDF239C5509AD5CB";

    internal sealed record Monster(
        uint Code,
        string Name,
        int Level,
        int Type,
        bool BlocksRoom,
        int? AiScriptIndex,
        int? NativeSpawnIndex,
        bool Dummy,
        int HellPhase,
        bool IsBossCell,
        bool IsBossCandidate);

    internal sealed record Room(
        byte X,
        byte Y,
        uint MapId,
        int Gates,
        Monster[] Monsters);

    internal sealed record Dungeon(
        uint Id,
        string Name,
        int Gate,
        int MinimumLevel,
        int BasisLevel,
        int Difficulty,
        int PartyLimit,
        uint EntryMaterialId,
        int EntryMaterialCount,
        int EntryFatigueCost,
        int RoomFatigueCost,
        string ResourceHash,
        int BossX,
        int BossY,
        int StartRoomIndex,
        uint StartMapId,
        Room[] Rooms);

    private sealed record ExpectedDungeon(
        uint Id,
        string Name,
        int PartyLimit,
        uint EntryMaterialId,
        int EntryMaterialCount,
        string ResourceHash,
        uint BossCode,
        uint[] MapIds,
        int[] RoomMonsterCounts,
        uint Room2Code,
        uint Room4Code);

    private static readonly ExpectedDungeon[] Expected =
    {
        new(291100320u, "泰波尔斯-崩坏的乐园", 0, 10158964u, 1,
            "10789C90458FECD347E643B9416F42C7D75F49A1CFE98935432F47379255B352", 59101u,
            new uint[] { 292104941u, 292104942u, 292104943u, 292104944u, 292104945u, 292104948u },
            new[] { 8, 24, 1, 24, 1, 1 }, 59102u, 59104u),
        new(291100322u, "泰波尔斯-崩坏的乐园(单人)", 1, 10158964u, 1,
            "D22CEC671A03E43F73544FDB67B6BC6BB54C747F5E21FC5AE7FE282C525B0BCB", 59110u,
            new uint[] { 292104961u, 292104962u, 292104963u, 292104964u, 292104965u, 292104966u },
            new[] { 8, 24, 1, 24, 1, 1 }, 59111u, 59112u),
        new(5349u, "泰波尔斯-崩坏的乐园(引导)", 1, 10158700u, 6,
            "FC71F5847162B3DAF6CAB72F9968D9F10C3AE91E7A7A4D519850981BA80F7FE5", 59110u,
            new uint[] { 59939u, 59940u, 59941u, 59942u, 59943u, 59944u },
            new[] { 8, 24, 1, 24, 1, 1 }, 59111u, 59112u)
    };

    private sealed record State(
        Dictionary<uint, Dungeon> Dungeons,
        Dictionary<uint, Room> Rooms,
        string? Error);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly Lazy<State> Loaded = new(Load, isThreadSafe: true);

    // Raw embedded-shape DTOs. Keep these private: callers get only the
    // validated read-only catalogue below, never the mutable JSON DTOs.
    private sealed record WireEnvelope(
        string? Schema,
        int Version,
        string? SourceHash,
        string? SourceHashOf,
        string? SourceHashAlgorithm,
        WireCounts? Counts,
        WireDungeon[]? Tayberrs);

    private sealed record WireCounts(int TayberrsDefinitions, int TayberrsRooms, int TayberrsMonsters);

    private sealed record WireDungeon(
        uint Id,
        string? Name,
        int Gate,
        int MinimumLevel,
        int BasisLevel,
        int Difficulty,
        int PartyLimit,
        int EntryFatigueCost,
        int RoomFatigueCost,
        uint EntryMaterialId,
        int EntryMaterialCount,
        string? ResourceHash,
        int BossX,
        int BossY,
        int StartRoomIndex,
        WireStart? Start,
        WireBoss? Boss,
        WireRoom[]? Rooms);

    private sealed record WireStart(int X, int Y, uint MapId);

    private sealed record WireBoss(int X, int Y, WireBossCandidate[]? Candidates);

    private sealed record WireBossCandidate(uint Code, int Level, int Type, bool BlocksRoom, bool Dummy, bool IsBossCandidate);

    private sealed record WireRoom(int X, int Y, uint MapId, int Gates, WireMonster[]? Monsters);

    private sealed record WireMonster(
        uint Code,
        string? Name,
        int Level,
        int Type,
        bool BlocksRoom,
        int? AiScriptIndex,
        int? NativeSpawnIndex,
        bool Dummy,
        int HellPhase,
        bool IsBossCell,
        bool IsBossCandidate);

    internal static string? LoadError => Loaded.Value.Error;
    internal static bool IsLoaded => Loaded.Value.Error is null;
    internal static IReadOnlyDictionary<uint, Dungeon> Dungeons => Loaded.Value.Dungeons;
    internal static IReadOnlyDictionary<uint, Room> Rooms => Loaded.Value.Rooms;

    internal static Dungeon? GetDungeon(uint dungeonId) =>
        Loaded.Value.Dungeons.TryGetValue(dungeonId, out Dungeon? dungeon) ? dungeon : null;

    internal static Room? GetRoom(uint mapId) =>
        Loaded.Value.Rooms.TryGetValue(mapId, out Room? room) ? room : null;

    internal static IReadOnlyList<uint> MapIds(uint dungeonId) =>
        GetDungeon(dungeonId)?.Rooms.Select(r => r.MapId).ToArray() ?? Array.Empty<uint>();

    private static State Load()
    {
        var emptyDungeons = new Dictionary<uint, Dungeon>();
        var emptyRooms = new Dictionary<uint, Room>();
        try
        {
            using var source = typeof(RiftRoomCatalog).Assembly.GetManifestResourceStream(EmbeddedResourceName)
                ?? throw new InvalidDataException("missing embedded resource " + EmbeddedResourceName);
            using var buffer = new MemoryStream();
            source.CopyTo(buffer);
            byte[] bytes = buffer.ToArray();
            string fileHash = Convert.ToHexString(SHA256.HashData(bytes));
            Ensure(fileHash == ExpectedFileSha256, "embedded SHA-256 mismatch: " + fileHash);

            WireEnvelope envelope = JsonSerializer.Deserialize<WireEnvelope>(bytes, JsonOptions)
                ?? throw new InvalidDataException("empty compact envelope");
            Ensure(envelope.Schema == "freshroot-rift-compact", "unexpected schema");
            Ensure(envelope.Version == 1, "unexpected compact version");
            Ensure(envelope.SourceHash == ExpectedSourceSha256 &&
                   envelope.SourceHashOf == "serve100-dungeon-targets.json" &&
                   envelope.SourceHashAlgorithm == "SHA-256", "unexpected provenance");
            Ensure(envelope.Counts is { TayberrsDefinitions: 3, TayberrsRooms: 18, TayberrsMonsters: 177 }, "unexpected top-level counts");

            WireDungeon[] sourceDungeons = envelope.Tayberrs
                ?? throw new InvalidDataException("tayberrs array missing");
            Ensure(sourceDungeons.Length == Expected.Length, "unexpected Tayberrs definition count");
            Ensure(sourceDungeons.Select(d => d.Id).OrderBy(id => id)
                .SequenceEqual(Expected.Select(d => d.Id).OrderBy(id => id)), "unexpected Tayberrs ids");

            var dungeons = new Dictionary<uint, Dungeon>();
            var rooms = new Dictionary<uint, Room>();
            foreach (ExpectedDungeon expected in Expected)
            {
                WireDungeon raw = sourceDungeons.Single(d => d.Id == expected.Id);
                Ensure(raw.Name == expected.Name, $"name {raw.Id}");
                Ensure(raw.Gate == 45 && raw.MinimumLevel == 95 && raw.BasisLevel == 130, $"gate/level {raw.Id}");
                Ensure(raw.Difficulty == 2 && raw.PartyLimit == expected.PartyLimit, $"difficulty/party {raw.Id}");
                Ensure(raw.EntryFatigueCost == 10 && raw.RoomFatigueCost == 0, $"fatigue {raw.Id}");
                Ensure(raw.EntryMaterialId == expected.EntryMaterialId && raw.EntryMaterialCount == expected.EntryMaterialCount, $"material {raw.Id}");
                Ensure(raw.ResourceHash == expected.ResourceHash, $"resource hash {raw.Id}");
                Ensure(raw.BossX == 5 && raw.BossY == 0 && raw.StartRoomIndex == 0, $"boss/start index {raw.Id}");

                WireStart start = raw.Start ?? throw new InvalidDataException($"start missing {raw.Id}");
                Ensure(start.X == 0 && start.Y == 0 && start.MapId == expected.MapIds[0], $"start {raw.Id}");
                WireRoom[] rawRooms = raw.Rooms ?? throw new InvalidDataException($"rooms missing {raw.Id}");
                Ensure(rawRooms.Length == 6, $"room count {raw.Id}");

                WireBoss rawBoss = raw.Boss ?? throw new InvalidDataException($"boss missing {raw.Id}");
                Ensure(rawBoss.X == raw.BossX && rawBoss.Y == raw.BossY, $"boss coords {raw.Id}");
                WireBossCandidate[] candidates = rawBoss.Candidates ?? Array.Empty<WireBossCandidate>();
                Ensure(candidates.Length == 1, $"boss candidate count {raw.Id}");
                WireBossCandidate boss = candidates[0];
                Ensure(boss.Code == expected.BossCode && boss.Level == 130 && boss.Type == 3 &&
                       boss.BlocksRoom && !boss.Dummy && boss.IsBossCandidate, $"boss candidate fields {raw.Id}");

                var builtRooms = new List<Room>(rawRooms.Length);
                for (int roomIndex = 0; roomIndex < rawRooms.Length; roomIndex++)
                {
                    WireRoom rawRoom = rawRooms[roomIndex];
                    Ensure(rawRoom.X == roomIndex && rawRoom.Y == 0, $"room coords {raw.Id}/{roomIndex}");
                    Ensure(rawRoom.MapId == expected.MapIds[roomIndex], $"map id {raw.Id}/{roomIndex}");
                    Ensure(rawRoom.Gates > 0, $"gates {raw.Id}/{roomIndex}");
                    WireMonster[] rawMonsters = rawRoom.Monsters ?? throw new InvalidDataException($"monsters missing {raw.Id}/{roomIndex}");
                    Ensure(rawMonsters.Length == expected.RoomMonsterCounts[roomIndex], $"room monster count {raw.Id}/{roomIndex}");

                    var builtMonsters = new List<Monster>(rawMonsters.Length);
                    bool isBossRoom = roomIndex == 5;
                    foreach (WireMonster rawMonster in rawMonsters)
                    {
                        Ensure(rawMonster.Code > 0 && !string.IsNullOrWhiteSpace(rawMonster.Name), $"monster identity {raw.Id}/{roomIndex}");
                        Ensure(rawMonster.Level == 130 && rawMonster.Type is 0 or 3, $"monster level/type {raw.Id}/{roomIndex}");
                        Ensure(rawMonster.BlocksRoom && !rawMonster.Dummy && rawMonster.HellPhase == 0 &&
                               rawMonster.AiScriptIndex is null && rawMonster.NativeSpawnIndex is null,
                            $"monster flags {raw.Id}/{roomIndex}");
                        Ensure(rawMonster.IsBossCell == isBossRoom && rawMonster.IsBossCandidate == isBossRoom,
                            $"boss markers {raw.Id}/{roomIndex}");
                        if (isBossRoom)
                            Ensure(rawMonster.Code == expected.BossCode && rawMonster.Type == 3, $"boss monster {raw.Id}");
                        else
                            Ensure(rawMonster.Type == 0, $"normal monster type {raw.Id}/{roomIndex}");

                        builtMonsters.Add(new Monster(
                            rawMonster.Code,
                            rawMonster.Name!,
                            rawMonster.Level,
                            rawMonster.Type,
                            rawMonster.BlocksRoom,
                            rawMonster.AiScriptIndex,
                            rawMonster.NativeSpawnIndex,
                            rawMonster.Dummy,
                            rawMonster.HellPhase,
                            rawMonster.IsBossCell,
                            rawMonster.IsBossCandidate));
                    }

                    if (roomIndex is 0 or 1 or 3)
                    {
                        foreach (uint code in new uint[] { 66476u, 66477u, 66478u, 66479u })
                            Ensure(builtMonsters.Count(m => m.Code == code) == (roomIndex == 0 ? 2 : 6), $"regular distribution {raw.Id}/{roomIndex}/{code}");
                    }
                    else if (roomIndex == 2)
                    {
                        Ensure(builtMonsters.Count == 1 && builtMonsters[0].Code == expected.Room2Code, $"room2 monster {raw.Id}");
                    }
                    else if (roomIndex == 4)
                    {
                        Ensure(builtMonsters.Count == 1 && builtMonsters[0].Code == expected.Room4Code, $"room4 monster {raw.Id}");
                    }

                    builtRooms.Add(new Room(
                        checked((byte)rawRoom.X),
                        checked((byte)rawRoom.Y),
                        rawRoom.MapId,
                        rawRoom.Gates,
                        builtMonsters.ToArray()));
                }

                Monster[] all = builtRooms.SelectMany(r => r.Monsters).ToArray();
                Ensure(all.Length == 59, $"total monsters {raw.Id}");
                Ensure(all.Count(m => m.Type == 0) == 58 && all.Count(m => m.Type == 3) == 1, $"type totals {raw.Id}");
                Ensure(all.Count(m => m.IsBossCell) == 1 && all.Count(m => m.IsBossCandidate) == 1, $"boss totals {raw.Id}");
                Ensure(all.All(m => m.Level == 130 && m.BlocksRoom && !m.Dummy && m.HellPhase == 0 &&
                                    m.AiScriptIndex is null && m.NativeSpawnIndex is null), $"all monster flags {raw.Id}");
                foreach (uint code in new uint[] { 66476u, 66477u, 66478u, 66479u })
                    Ensure(all.Count(m => m.Code == code) == 14, $"total distribution {raw.Id}/{code}");

                var builtDungeon = new Dungeon(
                    raw.Id,
                    expected.Name,
                    raw.Gate,
                    raw.MinimumLevel,
                    raw.BasisLevel,
                    raw.Difficulty,
                    raw.PartyLimit,
                    raw.EntryMaterialId,
                    raw.EntryMaterialCount,
                    raw.EntryFatigueCost,
                    raw.RoomFatigueCost,
                    raw.ResourceHash!,
                    raw.BossX,
                    raw.BossY,
                    raw.StartRoomIndex,
                    start.MapId,
                    builtRooms.ToArray());
                if (!dungeons.TryAdd(raw.Id, builtDungeon)) throw new InvalidDataException($"duplicate dungeon {raw.Id}");
                foreach (Room room in builtRooms)
                    if (!rooms.TryAdd(room.MapId, room)) throw new InvalidDataException($"duplicate map id {room.MapId}");
            }

            Ensure(dungeons.Count == 3 && rooms.Count == 18, "loaded catalogue count");
            return new State(dungeons, rooms, null);
        }
        catch (Exception ex)
        {
            return new State(emptyDungeons, emptyRooms, ex.Message);
        }
    }

    private static void Ensure(bool ok, string what)
    {
        if (!ok) throw new InvalidDataException("rift-room-catalog: " + what);
    }

    internal static string SelfTest()
    {
        void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("rift-room-catalog selftest FAIL " + name);
        }

        Check(IsRuntimeWired, "runtime-wiring-marker");
        Check(TayberrsWireCatalog.IsReady, "wire-catalogue");
        Check(LoadError is null, "load-error=" + LoadError);
        Check(Loaded.Value.Dungeons.Count == 3 && Loaded.Value.Rooms.Count == 18, "catalogue-counts");
        Check(GetDungeon(291100321u) is null && GetRoom(292104949u) is null, "quest-mode-not-in-catalogue");

        foreach (ExpectedDungeon expected in Expected)
        {
            Dungeon dungeon = GetDungeon(expected.Id)
                ?? throw new InvalidOperationException("rift-room-catalog selftest FAIL missing-dungeon-" + expected.Id);
            Check(dungeon.Rooms.Length == 6, "rooms-6-" + expected.Id);
            Check(dungeon.Rooms.Sum(r => r.Monsters.Length) == 59, "monsters-59-" + expected.Id);
            Check(dungeon.Rooms.Select(r => r.Monsters.Length).SequenceEqual(new[] { 8, 24, 1, 24, 1, 1 }), "room-histogram-" + expected.Id);
            Check(dungeon.BossX == 5 && dungeon.BossY == 0, "boss-coords-" + expected.Id);
            Room bossRoom = dungeon.Rooms.Single(r => r.X == dungeon.BossX && r.Y == dungeon.BossY);
            Check(bossRoom.MapId == expected.MapIds[5] && bossRoom.Monsters.Length == 1, "boss-room-" + expected.Id);
            Monster boss = bossRoom.Monsters[0];
            Check(boss.Code == expected.BossCode && boss.Type == 3 && boss.BlocksRoom && !boss.Dummy && boss.IsBossCandidate, "boss-monster-" + expected.Id);
            Check(MapIds(expected.Id).SequenceEqual(expected.MapIds), "map-order-" + expected.Id);
            for (int i = 0; i < expected.MapIds.Length; i++)
            {
                Room room = GetRoom(expected.MapIds[i]) ?? throw new InvalidOperationException("rift-room-catalog selftest FAIL missing-room");
                Check(room.X == i && room.Y == 0 && room.MapId == expected.MapIds[i], "room-identity-" + expected.Id + "/" + i);
                Check(room.Monsters.Length == expected.RoomMonsterCounts[i], "room-count-" + expected.Id + "/" + i);
            }
            Check(dungeon.Rooms.SelectMany(r => r.Monsters).All(m => m.Level == 130 && m.BlocksRoom && !m.Dummy && m.HellPhase == 0), "monster-flags-" + expected.Id);
        }

        // The legacy quest version is a separate dungeon. Confirm loading this
        // catalogue did not replace it.
        Check(Packets.DungeonRooms(291100321u).SequenceEqual(new uint[] { 292104949u, 292104950u, 292104951u, 292104952u }), "quest-version-rooms");
        Check(Packets.RoomMonsterCount(292104949u) == 8 && Packets.RoomMonsterCount(292104950u) == 24 &&
              Packets.RoomMonsterCount(292104951u) == 16 && Packets.RoomMonsterCount(292104952u) == 22, "quest-version-monsters");
        foreach (ExpectedDungeon expected in Expected)
        {
            Check(Packets.DungeonRooms(expected.Id).SequenceEqual(expected.MapIds), "wired-dungeon-rooms-" + expected.Id);
            Check(expected.MapIds.Select(Packets.RoomMonsterCount).SequenceEqual(expected.RoomMonsterCounts),
                "wired-room-monsters-" + expected.Id);
            Check(Packets.IsBossRoom(expected.MapIds[5]) && expected.MapIds.Take(5).All(map => !Packets.IsBossRoom(map)),
                "wired-boss-marker-" + expected.Id);
            Check(Packets.TryGetBossRoomCoords(expected.Id, out byte bx, out byte by) && bx == 5 && by == 0,
                "wired-boss-coords-" + expected.Id);
        }

        return "rift-room-catalog PASS tayberrs3 rooms18 monsters177 six-each59 boss-5-0 runtime-wired";
    }
}
