using System;using System.Collections.Generic;using System.Linq;using System.Text.Json;
namespace FreshRoot;
public static class TutorialCatalog {
 public sealed record Route(int Job,int Grow,uint Dungeon,int[] Town,int[] Position,bool EventOnly);
 public sealed record Tile(uint Id,byte X,byte Y);
 public sealed record Layout(uint Id,byte Maze,byte BossX,byte BossY,Tile[] Rooms);
 public sealed record Room(uint Id,byte X,byte Y,long[][] Monsters,int[] Enemies,Dictionary<ushort,uint> Indexes,Dictionary<ushort,uint> Teams);
 private sealed record Data(Route[] Routes,Layout[] Layouts,Room[] Rooms);
 private static readonly Lazy<Data> Source=new(()=>{using var input=typeof(TutorialCatalog).Assembly.GetManifestResourceStream("FreshRoot.tutorial-data.json")!;return JsonSerializer.Deserialize<Data>(input)!;});
 public static Route[] Routes=>Source.Value.Routes;
 // Keep the first occurrence order of each ID and the last record for that ID.
 // Only the outer arrays are private. Nested data remains live on the records.
 private sealed class CatalogIndex<T> where T : class
 {
     internal readonly T[] Ordered;
     private readonly Dictionary<uint,T> _byId;

     internal CatalogIndex(T[] rows, Func<T,uint> id)
     {
         Ordered = rows.GroupBy(id).Select(g => g.Last()).ToArray();
         _byId = Ordered.ToDictionary(id);
     }

     internal T Find(uint id) => _byId.TryGetValue(id, out var row) ? row : null;
 }

 private static readonly Lazy<CatalogIndex<Layout>> LayoutIndex =
     new(() => new CatalogIndex<Layout>(Source.Value.Layouts, static x => x.Id));
 private static readonly Lazy<CatalogIndex<Room>> RoomIndex =
     new(() => new CatalogIndex<Room>(Source.Value.Rooms, static x => x.Id));

 public static Layout[] Layouts => LayoutIndex.Value.Ordered.ToArray();
 public static Room[] Rooms => RoomIndex.Value.Ordered.ToArray();
 public static Route For(CharRow row)=>Routes.FirstOrDefault(x=>x.Job==row.Job&&x.Grow==(CharStore.GetGrowType(row)&15)&&x.EventOnly)??Routes.Single(x=>x.Job==row.Job&&!x.EventOnly);
 public static Layout Find(uint dungeon) => LayoutIndex.Value.Find(dungeon);
 public static Room Map(uint map) => RoomIndex.Value.Find(map);
 public static bool IsTutorial(uint dungeon)=>Find(dungeon)!=null;
 public static bool IsBoss(uint map)
 {
     foreach (var layout in LayoutIndex.Value.Ordered)
     {
         ArgumentNullException.ThrowIfNull(layout.Rooms, "source");
         foreach (var tile in layout.Rooms)
             if (tile.Id == map && tile.X == layout.BossX && tile.Y == layout.BossY) return true;
     }
     return false;
 }
 public static void ApplyInfo(byte[] info,uint dungeon){var l=Find(dungeon);if(l==null)return;info[7]=l.Maze;info[8]=l.BossX;info[9]=l.BossY;}
}
public static partial class Packets {
 private static void LoadTutorialRooms(){foreach(var r in TutorialCatalog.Rooms){if(r.Id>=53127&&r.Id<=53130)continue;StartMapRooms[r.Id]=(r.X,r.Y,r.Monsters.Select(m=>((ushort)m[0],(uint)m[1],(byte)m[2],(byte)m[3],m[5]==255?(byte)0:(byte)m[4],(byte)m[5])).ToArray());}}
}
