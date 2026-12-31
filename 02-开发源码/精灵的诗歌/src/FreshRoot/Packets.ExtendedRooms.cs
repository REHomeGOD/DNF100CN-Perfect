#nullable enable annotations
using System;using System.Collections.Generic;using System.IO.Compression;using System.Linq;using System.Text.Json;
namespace FreshRoot;
public static partial class Packets {
 private sealed record ExtendedRoom(uint Id,byte X,byte Y,long[][] Monsters,int[] Enemies,Dictionary<int,int>? Phases=null,Dictionary<int,uint>? Teams=null,Dictionary<int,uint>? Indexes=null);
 private static readonly Lazy<Dictionary<uint,ExtendedRoom>> ExtendedQuestRooms=new(()=>{
  var asm=typeof(Packets).Assembly;
  var map=new Dictionary<uint,ExtendedRoom>();
  using(var gzRaw=asm.GetManifestResourceStream("FreshRoot.epic-quest-rooms.json.gz")){
   if(gzRaw!=null){using var gz=new GZipStream(gzRaw,CompressionMode.Decompress);foreach(var r in JsonSerializer.Deserialize<ExtendedRoom[]>(gz)!)map[r.Id]=r;}
  }
  using var input=asm.GetManifestResourceStream("FreshRoot.extended-quest-rooms.json")!;
  foreach(var r in JsonSerializer.Deserialize<ExtendedRoom[]>(input)!)map[r.Id]=r;
  LoadWatcherRooms(map);
  LoadRevelationRooms(map);
  LoadHopeRooms(map);
  LoadStormRooms(map);
  LoadKurunRooms(map);
  LoadOrdinaryHuntRooms(map);
  LoadGriefRooms(map);
  LoadCirculationRooms(map);
  LoadEkernRooms(map);
  LoadDazzlementRooms(map);
  LoadPalaceAndMineRooms(map);
  LoadSanctuaryRooms(map);
  LoadGatheringRooms(map);
  LoadDarkRooms(map);
  LoadAbaddonRooms(map);
  LoadEmpireArenaRooms(map);
  LoadNeoRooms(map);
  LoadWeddingRoom(map);
  LoadTimeRiftRooms(map);
  LoadMetroRiftRooms(map);
  LoadNativeRooms(map);
  LoadWeeklyRiftRooms(map);
  LoadHeavenTrialRooms(map);
  LoadGuildDungeonRooms(map);
  // 疑惑之村(53)任務3352電梯房76384與普通入口16408共用電梯召喚器
  // 1112:PVF召喚行喚出獨眼巨人56716(Lv49,special1/index0),其死亡
  // 才停穩電梯開出口。衍生房間表只剩布景哥布林(actor423,code1)且
  // 被算作必殺敵人,獨眼巨人根本沒下發,玩家卡在電梯出不去(110cn
  // 同款修復)。布景怪保留出生槽但移出Enemies不阻塞清房,獨眼巨人
  // 以actor424追加為唯一敵人,team100與110cn下發一致。
  if(map.TryGetValue(76384,out var elevator))
   map[76384]=elevator with { Monsters=[..elevator.Monsters,new long[]{424,56716,49,0,1,0}],
    Enemies=[424],Teams=new Dictionary<int,uint>{{424,100}} };
  foreach(uint id in AntonRaidDungeons.AllMapIds.Value)map.Remove(id);
  return map;
 });
 private static void LoadExtendedQuestRooms(){foreach(var r in ExtendedQuestRooms.Value.Values)StartMapRooms[r.Id]=(r.X,r.Y,r.Monsters.Select(m=>((ushort)m[0],(uint)m[1],(byte)m[2],(byte)m[3],(byte)m[4],(byte)m[5])).ToArray());}
 public static uint WisdomRewardActor(uint map)=>ExtendedQuestRooms.Value.TryGetValue(map,out var r)&&r.Phases!=null?(uint)r.Phases.FirstOrDefault(p=>p.Value==8).Key:0u;
 public static ushort WisdomPhase(uint map,ushort actor)=>ExtendedQuestRooms.Value.TryGetValue(map,out var r)&&r.Phases!=null&&r.Phases.TryGetValue(actor,out int phase)?(ushort)phase:(ushort)0;
 public static uint NativeMonsterTeam(uint map,ushort actor)=>LostLandCN.Team(map,actor) is {} team?team:TutorialCatalog.Map(map) is {} tr?tr.Teams.GetValueOrDefault(actor):ExtendedQuestRooms.Value.TryGetValue(map,out var r)&&r.Teams!=null?r.Teams.GetValueOrDefault(actor):WisdomPhase(map,actor)!=0?100u:0u;
 public static bool IsWisdomBossMap(uint map)=>map is 100000222u or 100000491u or 100000492u or 100000493u;
 public static bool IsExtendedQuestMap(uint map)=>ExtendedQuestRooms.Value.ContainsKey(map);
 private static uint? PlacementIndex(uint map, ushort actor) {
  if (TutorialCatalog.Map(map) is {} tutorial && tutorial.Indexes.TryGetValue(actor,out uint tutorialIndex)) return tutorialIndex;
  return ExtendedQuestRooms.Value.TryGetValue(map, out var room) && room.Indexes != null
      && room.Indexes.TryGetValue(actor, out uint index) ? index : null;
 }
 public static int ClearedEnemyCount(uint map,HashSet<uint> killed)=>TutorialCatalog.Map(map) is {} tr && !(map>=53127&&map<=53130)?tr.Enemies.Count(a=>killed.Contains((uint)a)):ExtendedQuestRooms.Value.TryGetValue(map,out var room)?room.Enemies.Count(a=>killed.Contains((uint)a)):killed.Count;
 public static bool IsExtendedFriend(uint map,uint actor)=>LostLandCN.Team(map,actor) is {} team?team==0:TutorialCatalog.Map(map) is {} tr && !(map>=53127&&map<=53130)?!tr.Enemies.Contains((int)actor):ExtendedQuestRooms.Value.TryGetValue(map,out var room)&&room.Monsters.Any(m=>m[0]==actor)&&!room.Enemies.Contains((int)actor);
}
