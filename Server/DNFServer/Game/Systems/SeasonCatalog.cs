using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

// CN V34 Script.pvf. Per-maze coordinates are intentional: the same map is
// placed at different positions on different floors of the courtyard.
public static class SeasonCatalog
{
    public const uint Destiny = 400001963;
    public sealed record Offer(int Item, int Currency, int Cost, string Period, int Limit, int Stack, uint Shop, uint Npc)
    {
        public string Key => (Period switch { "weekly" => "w/", "daily" => "d/", _ => "all/" }) + "shop/" + Item;
        public ushort Activity => Shop switch { 400000232 => 4182, 100000330 => 2552, _ => 4171 };
    }
    public sealed record Room(uint Id, byte X, byte Y, uint[][] Enemies);
    public sealed record Dungeon(uint Id, byte Maze, uint First, uint Boss, Room[] Rooms, int Min, byte Level, int Timeout, int Fatigue, string Grid, int Width)
    {
        public Room At(uint id) => Rooms.FirstOrDefault(r => r.Id == id);
        public Room Move(Room from, int x, int y)
        {
            if (from == null) return null;
            int bit = (x - from.X, y - from.Y) switch { (1, 0) => 1, (0, -1) => 2, (-1, 0) => 4, (0, 1) => 8, _ => 0 };
            int ix = from.Y * Width + from.X;
            if (ix >= Grid.Length || ((Grid[ix] - 'A') & bit) == 0) return null;
            return Rooms.FirstOrDefault(r => r.X == x && r.Y == y);
        }
        public ushort Activity => Id switch
        {
            Destiny => 4171,
            400002062 or 400002063 => Festival.Road,
            >=100000734 and <=100000739 => Festival.Other,
            >= 500000002 and <= 500000021 => 4188,
            >= 400002101 and <= 400002104 => 2107,
            100002511 or 100002512 => 0,
            _ => 2552
        };
        public int Floor => Id is >= 400000897 and <= 400000916 ? (int)Id - 400000896 : 0;
        public bool NoCards => Floor != 0 || Activity is 4188 or 4171 or 2107 or Festival.Road or Festival.Other;
    }
    public sealed record Node(int Kind, int Count, int[] Next);
    public sealed record Phase(int[] Normal, int[] Named, int[] Boss, int[] MapPhaseList);
    public sealed record Catalog(Dungeon[] Dungeons, Offer[] Shop, int[][] Forest, int[][] Tree, int[][] Milestones,
        int[] Gems, Dictionary<string, int> Recipes, Dictionary<int, int> Buffs, Dictionary<int, int[]> Research, HashSet<long> Materials,
        Dictionary<int, int[][]> Waves, Phase[] Phases, Dictionary<int, Node>[] Grids,
        int DefenseTries, int DefenseResearch, int[] DefenseStages);
    public static readonly Catalog Data = Load();
    public static readonly HashSet<long> Materials = Data.Materials;
    private static readonly Dictionary<(uint, int), Dungeon> Index = Data.Dungeons.ToDictionary(d => (d.Id, (int)d.Maze));
    private static Catalog Load()
    {
        using var stream = typeof(SeasonCatalog).Assembly.GetManifestResourceStream("FreshRoot.season-events.json");
        return JsonSerializer.Deserialize<Catalog>(stream);
    }
    // V34 maze chance rate, in millionths. Roll once per entry.
    public static int WatcherMaze(int roll) => roll switch
    {
        < 0 or >= 1000000 => throw new ArgumentOutOfRangeException(nameof(roll)),
        < 303704 => 0, < 607408 => 1, < 911111 => 2, _ => 3
    };
    public static Dungeon Find(uint id, int maze = 0) => Index.GetValueOrDefault((id, maze));
    public static bool Purchased(long item) => FestivalShop.Offers.Any(o=>o.Item==item) || Data.Shop.Any(o => o.Item == item) || BladeSongShopCatalog.FindOffer(item) != null;
    // Saturday and Sunday 08:00-23:09 plus each following midnight.
    public static bool DarkHunt(DateTimeOffset now)
    {
        var cn = now.ToOffset(TimeSpan.FromHours(8));
        return cn.Minute < 10 && (cn.Hour >= 8 && cn.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday
            || cn.Hour == 0 && cn.DayOfWeek is DayOfWeek.Sunday or DayOfWeek.Monday);
    }
    public static bool ProofQuest(uint id) => id is 12483 or 8886 or 12213 or 12214 or 12216 or 12217 or >= 12443 and <= 12445 or >= 12450 and <= 12461;
    public static uint ClearQuest(uint dungeon, uint map)
    {
        if (dungeon == 100002576 && map == 100003512) return 12483;
        if (dungeon == 100000286) return map switch { 100000980 => 12213u, 100000987 => 12214u, _ => 0u };
        if (dungeon == 100000287 && map == 100000995) return 12216;
        if (dungeon == Destiny) return 8886;
        if (BladeSongDungeons.Find(dungeon) is not { } blade || blade.Boss != map) return 0;
        if (blade.Kind == "activity") return (uint)(12443 + blade.Area);
        return dungeon switch { 100002458 => 12450, >= 100002459 and <= 100002468 => dungeon - 100002459 + 12452, _ => 0 };
    }
}

public static partial class Packets
{
    public static bool IsStorm(uint id) => id == 100000003 || id is >= 100000008 and <= 100000150;
    public static bool RetainGateRoom(uint dungeon,uint quest) => dungeon==88 && quest is 3528 or 3529 or 3533;
}


