#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Route = FreshRoot.SirocoQuestChain.Layout;
using Room = FreshRoot.SirocoQuestChain.Room;

namespace FreshRoot;

// 191128_weekdungeon. Dungeon index 400000096 also exists independently
// as a Prey map index. Register only the 33 rooms from list/map.lst.
internal static class WeeklyRift
{
    internal const uint Dungeon = 400000096;
    internal sealed record Cell(uint Id, byte X, byte Y, bool Boss, uint[] Codes);

    // Keep MAP placement order. Each boss room has [boss] at index 0.
    // Empty starts have only scenery, including collision objects in Yggdrasil.
    internal static readonly Cell[] Cells =
    [
        new(400000466, 0, 0, false, []),
        new(400000467, 1, 0, false, [407000471, 407000471, 407000472, 407000472]),
        new(400000468, 2, 0, false, [407000474, 407000474, 407000474, 407000474, 407000473, 407000473]),
        new(400000469, 3, 0, false, [407000473, 407000473, 407000473, 407000473, 407000475, 407000473, 407000473]),
        new(400000470, 4, 0, true, [407000476]),
        new(400000471, 0, 0, false, []),
        new(400000472, 1, 0, false, [407000491, 407000491, 407000490, 407000490]),
        new(400000473, 2, 0, false, [407000489, 407000489, 407000489, 407000489, 407000490, 407000490, 407000490, 407000490]),
        new(400000474, 3, 0, false, [407000492, 407000490, 407000490, 407000490, 407000490]),
        new(400000475, 4, 0, true, [407000493]),
        new(400000476, 0, 0, false, []),
        new(400000477, 1, 0, false, [407000478, 407000478, 407000478, 407000479, 407000479, 407000479]),
        new(400000478, 2, 0, false, [407000479, 407000479, 407000478, 407000478, 407000480, 407000484]),
        new(400000479, 3, 0, false, [407000479, 407000479, 407000482, 407000481, 407000478, 407000478]),
        new(400000480, 4, 0, true, [407000483]),
        new(400000481, 0, 1, false, []),
        new(400000482, 1, 1, false, [407000471, 407000471, 407000472, 407000472]),
        new(400000483, 2, 1, false, [407000474, 407000474, 407000474, 407000474, 407000473, 407000473]),
        new(400000484, 3, 1, false, [407000473, 407000473, 407000473, 407000473, 407000475, 407000473, 407000473]),
        new(400000485, 4, 1, false, [407000477]),
        new(400000486, 4, 0, true, [407000500, 407000499]),
        new(400000487, 0, 1, false, []),
        new(400000488, 1, 1, false, [407000491, 407000491, 407000490, 407000490]),
        new(400000489, 2, 1, false, [110963, 110963, 110963, 110960, 110960, 110960, 110960]),
        new(400000490, 3, 1, false, [407000492, 407000498]),
        new(400000491, 4, 1, false, [407000496, 407000495, 407000494]),
        new(400000492, 4, 0, true, [407000500, 407000499]),
        new(400000493, 0, 1, false, []),
        new(400000494, 1, 1, false, [407000478, 407000478, 407000478, 407000479, 407000479, 407000479]),
        new(400000495, 2, 1, false, [407000479, 407000479, 407000479, 407000480, 407000484]),
        new(400000496, 3, 1, false, [407000481, 407000482, 407000486]),
        new(400000497, 4, 1, false, [407000485]),
        new(400000498, 4, 0, true, [407000500, 407000499]),
    ];

    // All nine [maze info] rows are distinct on N28, even when the maps repeat.
    private static readonly Route[] Routes =
    [
        Build(0, 400000466, 5),
        Build(1, 400000471, 5),
        Build(2, 400000476, 5),
        Build(3, 400000466, 5),
        Build(4, 400000471, 5),
        Build(5, 400000476, 5),
        Build(6, 400000481, 6),
        Build(7, 400000487, 6),
        Build(8, 400000493, 6),
    ];

    private static Route Build(byte maze, uint first, int count)
    {
        var rooms = new Room[count];
        for (int j = 0; j < count; j++)
        {
            var c = Cells[checked((int)(first - 400000466)) + j];
            rooms[j] = new Room(c.Id, c.X, c.Y, false);
        }
        return new Route(0, Dungeon, first, rooms[^1].Id, 0, rooms, maze);
    }

    internal static Route Layout(byte maze) => maze < Routes.Length
        ? Routes[maze] : throw new ArgumentOutOfRangeException(nameof(maze));

    // Entry and the daily attempt token belong to the caller.
    private static bool Selected(GameSession s, Route route) =>
        s.DungeonId == Dungeon && route.Maze < Routes.Length &&
        ReferenceEquals(route, Routes[route.Maze]) && s.Selected != null &&
        (uint)s.Room < (uint)route.Rooms.Length && route.Rooms[s.Room].Id == s.MapId;

    private static bool Cleared(GameSession s, uint map)
    {
        if (map is 400000466 or 400000471 or 400000476 or 400000481 or 400000487 or 400000493)
            return true;
        if (!s.KilledByMap.TryGetValue(map, out var dead)) return false;
        // Forest fusion. Witch 496 controls the encounter. Its Die.act kills
        // back 494, which attaches front 495 and witch 496 in Etc_Fusion.act.
        if (map == 400000491) return dead.Contains(402);
        int count = Packets.RoomMonsterCount(map);
        return count > 0 && Packets.ClearedEnemyCount(map, dead) == count;
    }

    internal static bool CanMove(GameSession s, Room target)
    {
        if (s.ActiveDungeonRoute is not { } route || !Selected(s, route) ||
            s.SettlementStarted || s.PlayerDead || target.Layer || s.MapId == route.Boss)
            return false;
        int to = Array.IndexOf(route.Rooms, target);
        if (to < 0 || Math.Abs(to - s.Room) != 1 || !Cleared(s, s.MapId)) return false;
        // The hidden penultimate room opens only north. It is a different
        // coordinate in this maze, never a second layer at the same position.
        if (s.MapId is 400000485 or 400000491 or 400000497)
            return target.Id == route.Boss && target.X == 4 && target.Y == 0;
        return true;
    }

    internal static bool Won(GameSession s)
    {
        if (s.ActiveDungeonRoute is not { } route || !Selected(s, route) ||
            s.PlayerDead || s.MapId != route.Boss || !s.KilledByMap.TryGetValue(s.MapId, out var dead))
            return false;
        // The hidden room's 407000499 destroys itself when 407000500 is gone
        // (hiddenbox_01.mob -> Proc_Hide.act). A late 499 is not required.
        // Only the actual [boss] at index 0 can authorize the final clear.
        if (!dead.Contains(402)) return false;
        for (int j = 0; j + 1 < route.Rooms.Length; j++)
            if (!Cleared(s, route.Rooms[j].Id)) return false;
        return true;
    }

    // [mob level charac level replace flag] 1. Never mutate shared placements.
    internal static (ushort, uint, byte, byte, byte, byte)[] Placements(GameSession s)
    {
        if (s.ActiveDungeonRoute is not { } route || !Selected(s, route)) return [];
        byte level = checked((byte)Math.Clamp((int)s.Selected!.Level, 50, 100));
        return Packets.BaseRoomMonsters(s.MapId)
            .Select(m => (m.Item1, m.Item2, level, m.Item4, m.Item5, m.Item6)).ToArray();
    }

    internal static byte[] Map(GameSession s, HashSet<uint>? killed)
    {
        if (killed == null) s.KilledByMap.TryGetValue(s.MapId, out killed);
        return Packets.StartMap(s.MapId, 523124044u, killed, placements: Placements(s));
    }
}

public static partial class Packets
{
    private static void LoadWeeklyRiftRooms(Dictionary<uint, ExtendedRoom> rooms)
    {
        foreach (var cell in WeeklyRift.Cells)
        {
            var actors = cell.Codes.Select((id, j) =>
                new long[] { 402 + j, id, 50, cell.Boss && j == 0 ? 3 : 0, 0, 255 }).ToArray();
            rooms.Add(cell.Id, new ExtendedRoom(cell.Id, cell.X, cell.Y, actors,
                Enumerable.Range(402, actors.Length).ToArray(),
                Indexes: Enumerable.Range(0, actors.Length).ToDictionary(j => 402 + j, j => (uint)j)));
        }
    }
}
