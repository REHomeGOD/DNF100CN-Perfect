#nullable enable annotations
using System.Collections.Generic;
using System.Linq;
using Layout = FreshRoot.SirocoQuestChain.Layout;
using Room = FreshRoot.SirocoQuestChain.Room;

namespace FreshRoot;

// CN100 act5/icepalace.dgn 迷宫 0，village/moonlightpub/aganzo.dgn 迷宫 6。
// 保留主线 3330 和通常酒馆各自的原图，狩猎路线上不产生故事通关标志。
internal static class HeavenTrialRoutes
{
    internal sealed record Cell(uint Map, byte X, byte Y, int[] Monsters, int Apc = 0);

    // 入口和 9104 的文件名沿用旧坐标。位置使用 DGN 的 start map 和 map specification。
    internal static readonly Cell[] Ice =
    [
        new(9100, 0, 1, [1013,1013,1013,1013,1013,1013]),
        new(9101, 2, 0, [61327,1013,1013,61451,61327,56701,1013,61327,1013]),
        new(9102, 1, 0, [604,604]),
        new(9103, 0, 0, [607,607,607,607], 609),
        new(9104, 2, 1, [61451,56704,61451,1013,1013]),
        new(9105, 0, 2, [61451,1013,1013,56708,1013,1013,61451]),
        new(9106, 1, 2, [61451,61451,56702,61451,61451,61451,61451]),
        new(9107, 2, 2, [600,600,600,61327,600,600,600,56703,61327,600,600,600]),
        new(9108, 1, 1, [61704])
    ];

    // 16004 和 16005 是支路。16030/31/32 属于其它迷宫，不混入本路线。
    internal static readonly Cell[] Pub =
    [
        new(16000, 4, 1, [61509,61508,61509,61508,61508,61509,61509,61508]),
        new(16001, 3, 1, [61509,61509,61711,61711,61711,61711,61509,61509], 20301),
        new(16002, 2, 1, [61331,61509,61331,61509,61509,61331,61331,61509]),
        new(16003, 1, 1, [61508,61331,61508,61332,61508,61331,61508]),
        new(16004, 0, 1, [61508,61509,61508,61508,61509,61509,61508,61509,61508,61509,61508,61509,61508], 408),
        new(16005, 2, 0, [], 410),
        new(16006, 1, 2, [61711,61711,61711,61711,61331,61331,61508,61331,61331,61711]),
        new(16007, 1, 3, [61331,61509,61509,61331,61509,61331,61509]),
        new(16008, 2, 3, [61331,61331,61332,61331,61331,61711,61711,61711]),
        new(16009, 3, 3, [61509,61331,61509,61509,61331,61509], 5310)
    ];

    private static Layout Build(uint dungeon, byte maze, Cell[] cells) =>
        new(0, dungeon, cells[0].Map, cells[^1].Map, 0,
            cells.Select(c => new Room(c.Map, c.X, c.Y, false)).ToArray(), maze);

    private static readonly Layout IceTrial = Build(44, 0, Ice);
    private static readonly Layout PubTrial = Build(140, 6, Pub);

    internal static Layout? For(uint dungeon, IEnumerable<uint> accepted, CharRow row)
    {
        if (row == null || dungeon is not (44 or 140)) return null;
        uint quest = dungeon == 44 ? 2603u : 2610u;
        if (row.Level < (dungeon == 44 ? 55 : 50) || !accepted.Contains(quest)) return null;
        var stored = CharStore.GetAcceptedQuests(row);
        if (!stored.Contains(quest)) return null;
        var done = QuestCatalog.EffectiveCompleted(row);
        if (done.Contains(quest) || !QuestCatalog.CharacterEligible(row, quest) ||
            !QuestCatalog.RequirementsMet(row, quest)) return null;
        if (dungeon == 44) return IceTrial;
        if (!done.Contains(2603u) || stored.Contains(3330u) || accepted.Contains(3330u)) return null;
        return PubTrial;
    }

    internal static string[]? Doors(Layout route) => route switch
    {
        { Quest: 0, Dungeon: 44, First: 9100, Boss: 9108, Maze: 0 } => ["JFM","KBO","DFG"],
        { Quest: 0, Dungeon: 140, First: 16000, Boss: 16009, Maze: 6 } => ["AAIAA","BNHFE","AKAAA","ADFEA"],
        _ => null
    };

    internal static bool PubBoss(uint map, ushort actor, uint code, byte type) =>
        map == 16009 && actor == 480 && code == 5310 && type == 5;
}

public static partial class Packets
{
    private static void LoadHeavenTrialRooms(Dictionary<uint, ExtendedRoom> map)
    {
        Add(HeavenTrialRoutes.Ice, 55);
        Add(HeavenTrialRoutes.Pub, 46);

        void Add(HeavenTrialRoutes.Cell[] cells, int basis)
        {
            int next = 402;
            foreach (var c in cells)
            {
                int count = c.Monsters.Length + (c.Apc == 0 ? 0 : 1);
                var actors = new long[count][];
                var enemies = new int[count];
                for (int i = 0; i < c.Monsters.Length; ++i)
                {
                    int id = enemies[i] = next++;
                    bool boss = c.Map == 9108 && c.Monsters[i] == 61704;
                    actors[i] = [id, c.Monsters[i], boss ? basis + 2 : basis, boss ? 3 : 0, 0, 255];
                }
                // 五张图各有一条敌对 [ai character]。APC 和普通怪物使用不同的落点表。
                Dictionary<int, uint>? indexes = null;
                if (c.Apc != 0)
                {
                    int id = enemies[^1] = next++;
                    actors[^1] = [id, c.Apc, basis, 5, 0, 255];
                    indexes = new() { [id] = 0 };
                }
                map.Add(c.Map, new(c.Map, c.X, c.Y, actors, enemies, Indexes: indexes));
            }
        }
    }
}
