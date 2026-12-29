#nullable enable
using System.Collections.Generic;
using System.Linq;
using Layout = FreshRoot.SirocoQuestChain.Layout;
using Room = FreshRoot.SirocoQuestChain.Room;

namespace FreshRoot;

// PVF 有完整资料、但旧房间表漏收的普通图。逐格取自 .dgn [map specification] 与 .map [monster]。
internal static class NativeRooms
{
    internal sealed record Cell(uint Map, byte X, byte Y, uint[] Codes, int Boss = -1);

    // act1/mirkwooddeep.dgn 幽暗密林深处。.dgn 每格有多张候选图，取门形与 [greed] 相符的一张。
    // 原图没有 [boss] 标记，(0,0) 是 [boss map]，以图中的猫妖 5001 作为领主。
    internal static readonly Cell[] Mirkwood =
    [
        new(401, 0, 3, [3, 2, 2, 2, 2]),
        new(406, 1, 3, [4, 5, 6, 4, 6, 4]),
        new(404, 2, 3, [4, 2, 5, 4, 4]),
        new(405, 0, 2, [3, 4, 3]),
        new(407, 1, 2, [5, 5, 6, 2, 5, 2]),
        new(419, 2, 2, [4, 3, 3, 3, 4, 4, 4]),
        new(409, 0, 1, [5, 3, 4, 3, 4]),
        new(411, 1, 1, [3, 5, 6, 2, 5, 6, 2, 3]),
        new(412, 2, 1, [3, 5, 3, 3, 3, 5, 3, 3]),
        new(415, 1, 0, [5, 1, 1, 1, 6, 6]),
        new(416, 2, 0, [5001, 5001, 4, 4, 5001, 5, 5001]),
        new(413, 0, 0, [5001, 2, 5, 5001, 2, 5001, 5, 2], Boss: 0)
    ];

    // metrocenter/special/special.dgn 血色防线，迷宫 0。44102 原图就没有怪物。
    internal static readonly Cell[] BloodLine =
    [
        new(44100, 0, 2, [63772, 63772, 63773, 63773, 63770]),
        new(44101, 1, 2, [63766, 63766, 63766, 63766, 59530]),
        new(44102, 2, 2, []),
        new(44103, 3, 2, [63771, 63771, 63771, 63766, 63766, 63766]),
        new(44105, 4, 2, [63770, 63773, 63776, 63776, 63770, 63773, 63773, 63773, 63772]),
        new(44106, 4, 1, [63768, 63768, 59533, 63768, 63768, 63768, 63768]),
        new(44107, 4, 0, [63767], Boss: 0)
    ];

    private static Layout Build(uint dungeon, Cell[] cells) =>
        new(0, dungeon, cells[0].Map, cells[^1].Map, 0,
            cells.Select(c => new Room(c.Map, c.X, c.Y, false)).ToArray(), 0);

    private static readonly Dictionary<uint, (Layout Route, string[] Doors)> Routes = new()
    {
        [4] = (Build(4, Mirkwood), ["IJE", "LHM", "DNG", "BHE"]),
        [315] = (Build(315, BloodLine), ["AAAAI", "AAAAK", "BFFFG"])
    };

    internal static Layout? Find(uint dungeon) => Routes.TryGetValue(dungeon, out var item) ? item.Route : null;

    internal static string[]? Doors(Layout route) =>
        Routes.TryGetValue(route.Dungeon, out var item) && ReferenceEquals(item.Route, route) ? item.Doors : null;
}

public static partial class Packets
{
    private static void LoadNativeRooms(Dictionary<uint, ExtendedRoom> map)
    {
        Add(NativeRooms.Mirkwood, 55);
        Add(NativeRooms.BloodLine, 93);

        void Add(NativeRooms.Cell[] cells, int level)
        {
            int next = 402;
            foreach (var cell in cells)
            {
                int first = next;
                next += cell.Codes.Length;
                map.Add(cell.Map, new ExtendedRoom(cell.Map, cell.X, cell.Y,
                    cell.Codes.Select((code, i) => new long[] { first + i, code, level, i == cell.Boss ? 3 : 0, 0, 255 }).ToArray(),
                    Enumerable.Range(first, cell.Codes.Length).ToArray()));
            }
        }
    }
}
