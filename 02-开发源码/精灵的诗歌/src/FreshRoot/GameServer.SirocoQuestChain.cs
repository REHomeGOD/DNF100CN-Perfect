using System;using System.IO;using System.Linq;using System.Threading.Tasks;using System.Collections.Generic;
namespace FreshRoot;
public sealed partial class GameServer {

 private byte[] StoryVisitPacket(GameSession s,byte[] packet)
 {
    var next=RoomVisitPacket(s,packet);
    if (next.Length==16 && next[2]==0 && next[13]==0 && next[14]==0 && next[15]==byte.MaxValue &&
        s.IsLoopback && s.Phase=="DungeonSelect" && s.DungeonEnteredAt!=default && s.DungeonId!=0 &&
        s.MapId!=0 && s.PendingRoom==null && s.PendingStoryLayerDeath==null &&
        !s.Closing && !s.ExitHandled && !s.PlayerDead && !s.SettlementStarted && !s.SettlementPublished &&
        !s.Op31Sent && CurrentPlayer(s) && s.LoadedRooms.TryGetValue((next[0],next[1]),out uint loaded) &&
        loaded==s.MapId)
        s.Phase="Dungeon";
    return next;
 }

 // CN100 N29: 030453C9 reads a map and actors only in modes 1/2.
 // Mode 0 reuses the loaded cell. After byte 13 only the two shared fields
 // remain (03045AA2, 03045B6B). No new map script, actor or drop list.
#if CN100_SHORTCUTS
 private byte[] RoomVisitPacket(GameSession s,byte[] packet) =>
    ProjectCompanionRoom(s,NativeRoomVisitPacket(s,packet));
 private static byte[] NativeRoomVisitPacket(GameSession s,byte[] packet)
#else
 private static byte[] RoomVisitPacket(GameSession s, byte[] packet)
#endif
 {
    s.PendingRoom = null;
    if (s.SpecialRunKind != 0 || s.DungeonId == 7115 || s.Expedition != null ||
        s.Land != null || s.Grave != null || s.SoulRush != null || s.ForestRun != null ||
        packet.Length < 23 || packet[13] != 1 ||
        BitConverter.ToUInt32(packet, 14) != s.MapId || s.MapId == 0)
        return packet;
    // 极昼 213 → 214 → 215。53501 退回已加载的 53480 时保留退层标志，
    // 复用原格以保留 scene_53501，避免重新执行开场 213 和清零动作。
    // N29 +2 负责层切换，+13 独立控制是否重建房间。未完成首载仍发全量。
    // 同一格由劇情層退回底層的任務都有這個問題，清單與 1.2 一致。
    bool sceneReturn = packet[2] == 2 && s.ActiveDungeonRoute is {} route &&
        route.Dungeon == s.DungeonId && route.Quest == s.SirocoChainQuest &&
        (route.Quest,s.DungeonId,s.MapId,packet[0],packet[1]) is
            (3204,24,53480,2,2) or                    // 213 -> 214 -> 215
            (3214,26,53530,0,2) or                    // 221 -> 222
            (3444,148,53654,3,2) or                   // 916 -> 917
            (3599,96,76114,1,0) or                    // 2404 -> 2405 -> 2406
            (12147,291100432,292106830,1,2) or        // 14045 -> 14023 -> 14024
            (12165,100000006,292106929,4,2) or        // 14042 -> 14046 -> 14047
            (12368,100000497,100001824,3,0);          // 13986 -> 13987
    if (packet[2] != 0 && !sceneReturn) return packet;
    // 首房一定先載入過底層才會進劇情層。非首房可能先進劇情層，仍須下方 C37 登記。
    if (sceneReturn && s.MapId is 53480 or 53530)
    {
        // 不依賴 LoadedRooms 登記: 首房 C37 時序未登記時完整包會重建房間、
        // 重跑開場電影 213 無限循環。路由吻合即發 mode2/create0 快取包。
        byte[] back = new byte[16];
        Array.Copy(packet, back, 13);
        back[15] = byte.MaxValue;
        return back;
    }
    // 从 70137 走回来时要重播 414，它负责送出第一次换层。沿用旧房间会漏掉这个一次性动作。
    bool restartScene = (s.SirocoChainQuest,s.DungeonId,s.MapId) is (3265,154,70138);
    var cell = (packet[0], packet[1]);
    if (restartScene || !s.LoadedRooms.TryGetValue(cell, out uint loaded) || loaded != s.MapId)
    {
        s.PendingRoom = (packet[0], packet[1], s.MapId);
        return packet;
    }
    // 已清格只複用本局首訪時確認的地圖，不會再有 C37。
    // 同步本局所在格，避免下一扇門仍按剛離開的房間驗人。
    if ((s.Abaddon!=null || s.Neo!=null) && StoryRoomCleared(s,loaded))
    {
        s.Abaddon?.Loaded(s);
        s.Neo?.Loaded(s);
    }
    byte[] revisit = new byte[16];
    Array.Copy(packet, revisit, 13);
    revisit[15] = byte.MaxValue;
    return revisit;
 }

 // 只認已存檔的目標，而且本次入場確實清掉目標房。上次留下的 ready 不能直接開門。
 private static bool ReachedStoryObjective(GameSession s) =>
  s.ActiveDungeonRoute is {} layout && SirocoQuestChain.HasLaterBoss(layout) &&
  layout.Quest==s.SirocoChainQuest && layout.Dungeon==s.DungeonId &&
  s.Selected is {} row && s.KilledByMap.ContainsKey(layout.Target) &&
  StoryRoomCleared(s,layout.Target) &&
  (layout.Quest==3560 ? CharStore.GetCompletedQuests(row).Contains(3560u) :
   CharStore.WisdomReady(row,layout.Quest));

 internal static bool StoryRoomCleared(GameSession s, uint map) {
  // 首領死亡後才切到最後的劇情層（3275、3581）。已成立的勝利要保留到該層。
  if(s.SettlementStarted && s.ActiveDungeonRoute is {} route &&
     route.Quest==s.SirocoChainQuest && route.Dungeon==s.DungeonId &&
     SirocoQuestChain.FinalBossLayer(route,map) && StoryRoomCleared(s,route.Boss))return true;
  if(StoryBoss.Defeated(s,map))return true;
  // The raid and 8666 share two rooms. The loaded map uses room-local
  // actor ids (402..406 and 402), not the episode file's 408..413.
  if (s.SpecialRunKind == 0 && s.DungeonId == 5346 && map is 59928 or 59929 &&
      s.ActiveDungeonRoute?.Quest == 8666) {
   var actors = Packets.BaseRoomMonsters(map);
   return actors.Length == Packets.RoomMonsterCount(map) && actors.Length != 0 &&
          s.KilledByMap.TryGetValue(map, out var dead) && actors.All(a => dead.Contains(a.Item1));
  }
  // 普通深渊打柱是可选战斗。只认封印门原有的敌人，柱内击杀不能代替清房。
  if (s.HellPillar is {} pillar && pillar.Matches(s,map)) return pillar.Cleared(s);
  int count=Packets.RoomMonsterCount(map);
  return count==0 || (s.KilledByMap.TryGetValue(map,out var kills)
      && Packets.ClearedEnemyCount(map,kills)>=count);
 }

 private static bool CanCompleteStoryMap(GameSession s,SirocoQuestChain.Layout layout) {
  // [condition under clear] sub type 11 counts every enemy room in this run.
  if(!StoryFullClear.Finished(s,layout.Quest))return false;
  // 3852: the escort must survive the trip through the furnace.
  if(layout.Quest==3851 && s.KilledByMap.TryGetValue(70451,out var dead))
   return !Packets.BaseRoomMonsters(70451).Any(m=>m.Item2==56501 && m.Item4==5 && dead.Contains(m.Item1));
  return true;
 }

 private async Task RecordStoryRoomAsync(Stream stream,GameSession s,SirocoQuestChain.Layout layout) {
  if (layout==null || s.SettlementStarted || s.Selected==null || s.Selected.AccountId!=s.Account ||
      layout.Dungeon!=s.DungeonId) return;
  if(StoryScene.For(layout.Quest) is {} scene) {
   await FinishStorySceneAsync(stream,s,scene);
   return;
  }
  if(!StoryRoomCleared(s,s.MapId))return;
  if(EpicQuests.IsQuestClear(layout.Quest) || EpicQuests.IsMapStep(layout.Quest)) {
   if(!CanCompleteStoryMap(s,layout))return;
   var before=s.Selected;
   var result=_store.FinishMapStep(before,s.MapId,layout.Quest);
   if(result==null)return;
   ApplyTicketRow(s,result.Row);
   await SendQuestInventoryChangesAsync(stream,s,before,result.Row);
   if(layout.Quest!=3692 || !await FinishStoryEventAsync(stream,s,3693)){
    await SendAsync(stream,s,0,342,QuestCatalog.Completed(result.Row, AccelerationAreaUnlocks(s, result.Row)),"sub-clear-snapshot342",compressed:true);
    await SendAsync(stream,s,0,21,Packets.QuestList(result.Row.Level,QuestCatalog.Available(result.Row, Activities)),"sub-clear-next21");
   }
  } else {
   if(layout.Target==0 || layout.Target!=s.MapId || !s.AcceptedQuests.Contains(layout.Quest)
       || !CanCompleteStoryMap(s,layout) || CharStore.WisdomReady(s.Selected,layout.Quest))return;
   var ready=_store.SetWisdomReady(s.Selected,layout.Quest,true);
   if(ready==null)return;
   ApplyTicketRow(s,ready);
  }
  await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"story-room561");
  if(s.MapId==layout.Target && ReachedStoryObjective(s))
   await ActivityTextAsync(stream,s,"主线 · 已完成任务目标，可以回城交付。继续击败首领可获得副本通关奖励。");
 }

 // CN100 reach-the-range steps on the normal level 1-100 story path.
 // Retry only a real six-byte C33, never a synthetic trigger for a walker.
 private static bool StoryWalkStep(uint id) => id is
  3156 or 3160 or 3162 or 3185 or 3218 or 3223 or 3224 or 3256 or 3278 or 3281 or 3332 or
  3672 or 3673 or 3677 or 3759 or 3832 or 3845 or 3860 or 3977 or 4828 or 4829 or
  6015 or 6022 or 6028 or 6039 or 6043 or 6301 or 6349 or 6359 or 6362 or
  12112 or 12121 or 12142 or 12151 or 12302 or 12312 or 12314 or 12350 or 12354 or
  12363 or 12364 or 12383 or 12385 or 12388 or 12392 or 12395 or 12399;

 private bool CanRetryStoryWalk(GameSession s,uint id) =>
  s.Phase=="Town" && CurrentPlayer(s) && s.Selected is {} row && s.AcceptedQuests.Contains(id) &&
  CharStore.GetAcceptedQuests(row).Contains(id) && !CharStore.GetCompletedQuests(row).Contains(id) &&
  QuestCatalog.CharacterEligible(row,id) && QuestCatalog.RequirementsMet(row,id) &&
  !CharStore.WisdomReady(row,id);

 private async Task RetryStoryWalkAsync(Stream stream,GameSession s){
  if(s.PendingStoryWalk is not {} pending)return;
  if(Environment.TickCount64-pending.Tick>2000 || s.Selected?.Id!=pending.Owner ||
     s.Town!=pending.Town || s.Area!=pending.Area || !CanRetryStoryWalk(s,pending.Quest)){
   s.PendingStoryWalk=null;
   return;
  }
  // A late C35/C623 must actually put this character in the PVF destination.
  if(!SirocoQuestChain.RangeReached(s,pending.Quest))return;
  s.PendingStoryWalk=null;
  // 冪等: 已 ready 不再重下 561/提示, 避免與 C33 競爭時劇情重入閃退。
  if(CharStore.WisdomReady(s.Selected,pending.Quest))return;
  var saved=_store.SetWisdomReady(s.Selected,pending.Quest,true);
  if(saved==null){
   await ActivityFeedbackAsync(stream,s,"主线 · 到达记录未能保存，请重新走入任务地点。");
   return;
  }
  ApplyTicketRow(s,saved);
  await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
   QuestCatalog.EffectiveAccepted(saved,s.AcceptedQuests),saved),"story-walk-saved561");
  await ActivityTextAsync(stream,s,"主线 · 已到达任务地点，请按任务栏指引继续。");
 }

 // 已 ready 的重複 C33 只回 ACK33: 再 SetWisdomReady+下發 561 會讓
 // 客戶端劇情重入閃退 (2026-12-24 12383, RetryStoryWalk 先下 561 後 C33 再下)。
 internal static bool SirocoRangeDupAckOnly(bool valid,bool accepted,bool alreadyReady)=>
  valid && accepted && alreadyReady;

 private async Task HandleSirocoRangeAsync(Stream stream,GameSession s,uint quest,byte[] body){
  bool valid=CurrentPlayer(s) && body.Length==6 && body[0]==33 && body[1]==0 &&
      BitConverter.ToUInt16(body,2)==quest && body[4]==0 && body[5]==0;
  if(SirocoRangeDupAckOnly(valid,s.AcceptedQuests.Contains(quest),
      CharStore.WisdomReady(s.Selected,quest))){
   if(s.PendingStoryWalk?.Quest==quest)s.PendingStoryWalk=null;
   var dupAck=new List<byte>{1};Wire.PutU16(dupAck,(ushort)quest);Wire.PutU32(dupAck,0);
   await SendAsync(stream,s,1,33,dupAck.ToArray(),"siroco-range-dup33");
   return;
  }
  bool reached=valid && SirocoQuestChain.RangeReached(s,quest);
  if(valid && StoryWalkStep(quest)){
   if(reached && s.PendingStoryWalk?.Quest==quest)s.PendingStoryWalk=null;
   else if(!reached && CanRetryStoryWalk(s,quest))
    s.PendingStoryWalk=(s.Selected.Id,quest,s.Town,s.Area,Environment.TickCount64);
  }
  var row=reached ? _store.SetWisdomReady(s.Selected,quest,true) : null;
  if(row==null){await SendAsync(stream,s,1,33,Packets.Fail(7),"siroco-range-rejected33");return;}
  ApplyTicketRow(s,row);var ack=new List<byte>{1};Wire.PutU16(ack,(ushort)quest);Wire.PutU32(ack,0);
  await SendAsync(stream,s,1,33,ack.ToArray(),"siroco-range33");
  // 这两步没有交付人物，到达后直接完成剧情步骤，任务列表用完成后的存档。
  if(quest is 3759 or 3832)await FinishStoryEventAsync(stream,s,quest);
  await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"siroco-range561");
 }
 private async Task<bool> HandleSirocoChainMoveAsync(Stream stream,GameSession s,byte[] body){
  var layout=s.ActiveDungeonRoute;if(layout==null||layout.Dungeon!=s.DungeonId)return false;
  if(!CurrentPlayer(s)||s.Phase!="Dungeon"||body.Length is not (64 or 100)||body[10]>1){
    // 靜默吞包會讓客戶端切換等待不解除; 回失敗清 pending。
    _log.Write($"DIAG chain-move45-rejected quest={layout.Quest} dungeon={s.DungeonId} map={s.MapId} phase={s.Phase} len={body.Length}");
    await SendAsync(stream,s,1,45,Packets.Fail(4),"chain-move-denied45");return true;
  }
  // N31 之後遲到或重複的 C45 不能把玩家帶離結算房，否則 C46 對不上、收不到結算。
  // 保留真正的結尾換層（2843/2863、425/2447）。
  bool storyWon=layout.Quest>0 && layout.Quest==s.SirocoChainQuest &&
      (s.SettlementStarted||s.SettlementPublished) && IsOrdinaryStory(s) &&
      SirocoQuestChain.IsEndRoom(layout,s.MapId);
  if(storyWon && (body[10]==0 || SirocoQuestChain.FinalBossLayer(layout,s.MapId))){
    _log.Write($"DIAG chain-move45-after-win quest={layout.Quest} dungeon={s.DungeonId} map={s.MapId} layer={body[10]}");
    await SendAsync(stream,s,1,45,Packets.Fail(4),"chain-move-denied45");return true;
  }
  // 过场最后一层会重发换层，不能再绕回战斗层。照样回失败，让客户端解除等待。
  if(storyWon && ((layout.Quest,s.MapId) is (3984,76989) or (3991,77038))){
    await SendAsync(stream,s,1,45,Packets.Fail(4),"chain-move-repeat45");return true;
  }
  if(StoryScene.For(layout.Quest) is {} ending) {
   if(ending.Terminal>0 && (s.SettlementStarted||s.SettlementPublished||s.PlayerDead))return true;
   if(ending.Object>0 && body[10]==0 && (s.SettlementStarted||s.SettlementPublished))return true;
  }
  byte x=body[0],y=body[1],transition=0;SirocoQuestChain.Room target;
  if(body[10]==1){
   var here=SirocoQuestChain.CurrentRoom(layout,s);
   if(here==null||here.X!=x||here.Y!=y){
    _log.Write($"DIAG chain-move45-rejected quest={layout.Quest} dungeon={s.DungeonId} map={s.MapId} layer-from={x},{y}");
    await SendAsync(stream,s,1,45,Packets.Fail(4),"chain-move-denied45");return true;
   }
   target=SirocoQuestChain.NextLayer(layout,here);
   if(target==null){
    await SendAsync(stream,s,1,45,Packets.Fail(4),"chain-move-denied45");return true;
   }
   transition=(byte)(target.Layer?1:2);
  }
  else {
   target=layout.Rooms.FirstOrDefault(r=>r.X==x&&r.Y==y&&!r.Layer);
   // 从同一格的叠层回到底层也是换层，不是过门。
   if(target!=null && layout.Quest>0 && layout.Quest==s.SirocoChainQuest &&
      SirocoQuestChain.CurrentRoom(layout,s) is {Layer:true} over && over.X==x && over.Y==y)transition=2;
  }
  if(target==null || (target.Id==s.MapId &&
     !SirocoQuestChain.SameMapWarp(layout,SirocoQuestChain.CurrentRoom(layout,s),target))){
    _log.Write($"DIAG chain-move45-rejected quest={layout.Quest} dungeon={s.DungeonId} map={s.MapId} to={x},{y}");
    await SendAsync(stream,s,1,45,Packets.Fail(4),"chain-move-denied45");return true;
  }
  // 重複的換層要求會從最後一層繞回戰鬥層（3508）。
  if(storyWon && !SirocoQuestChain.IsEndRoom(layout,target.Id)){
    _log.Write($"DIAG chain-move45-after-win quest={layout.Quest} dungeon={s.DungeonId} map={s.MapId} target={target.Id}");
    await SendAsync(stream,s,1,45,Packets.Fail(4),"chain-move-denied45");return true;
  }
  if(EmpireArenaCN.Dungeon(s.DungeonId) && s.EmpireFight?.CanMove(s,target)!=true){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"dtt-room-denied45");return true;
  }
  if(s.DungeonId==GatheringRun.Dungeon && s.Gathering?.CanMove(s,target)!=true){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"gathering-room-denied45");return true;
  }
  if(AeternaStory.Linked(s.DungeonId)!=null && s.Expedition?.CanMove(s,target)!=true){
   await SendAsync(stream,s,1,45,Packets.Fail(20),"ilrustrea-room-denied45");return true;
  }
  if(NeoDimensionCN.Dungeon(s.DungeonId) && (!NeoUnlocked(s) || s.Neo?.CanMove(s,target)!=true)){
   await SendAsync(stream,s,1,45,Packets.Fail(20),"neo-room-denied45");return true;
  }
  if(AbaddonCN.Is(s.DungeonId) && (s.Abaddon?.CanMove(s,target)!=true ||
     (s.Abaddon is {Source.Deep:false} pit && pit.Depth>pit.Persisted && !await FinishAbaddonAsync(stream,s,false)))){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"abaddon-room-denied45");return true;
  }
  if(DarkDimensionCN.Selectable(s.DungeonId) &&
     (s.DarkRun is not {} dark || !DarkActive(s,dark) || !dark.CanMove(s,target))){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"dark-room-denied45");return true;
  }
  if(TimeRifts.Is(s.DungeonId) && (!TimeRifts.OnRoute(s) || s.PlayerDead ||
     !TimeRifts.CanMove(s,layout,target) || !s.RiftVisit.MayLeave(s) ||
     !await EnsureTimeRiftStoneSavedAsync(stream,s))){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"rift-denied45");return true;
  }
  if(s.DungeonId==WeeklyRift.Dungeon && s.BastetToken>0 && (!BastetActive(s) || !WeeklyRift.CanMove(s,target))){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"bastet-room-denied45");return true;
  }
  if(layout.Quest==0 && PalaceAndMines.Is(s.DungeonId) && !PalaceAndMines.CanMove(s,layout,target)){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"palace-or-mine-room-denied45");return true;
  }
  if(Ekern.Is(s.DungeonId) && (s.EkernEntry==Guid.Empty || !Ekern.CanMove(s,layout,target))){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"ekern-room-denied45");return true;
  }
  if(DazzlementCN.Handles(s.DungeonId) && s.Dazzle?.CanMove(s,target)!=true){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"dazzlement-room45");return true;
  }
  if(Circulation.Is(s.DungeonId) && !Circulation.CanMove(s,layout,target)){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"circulation-room-denied45");return true;
  }
  if(Sanctuary.Handles(s.DungeonId) && !await MoveSanctuaryAsync(stream,s,target)){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"sanctuary-room-denied45");return true;
  }
  if(KurunCN.Is(s.DungeonId) && !KurunCN.CanMove(s,layout,target)){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"kurun-room-denied45");return true;
  }
  if(StormLane.Is(s.DungeonId) && !StormLane.CanMove(s,layout,target)){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"storm-room-denied45");return true;
  }
  var ruby03=RubyFloor03.Find(s);
  if(RubyFloor03.Managed(s.DungeonId) && ruby03?.CanMove(s,target)!=true){
   await SendAsync(stream,s,1,45,Packets.Fail(20),"ruby-room-denied45");return true;
  }
  if(!StoryRouteDoors.CanMove(s,layout,target)){
    _log.Write($"DIAG story-door-denied45 char={s.Selected?.Id} dungeon={s.DungeonId} map={s.MapId} target={target.Id} chainQuest={s.SirocoChainQuest} routeQuest={layout.Quest} party={s.PartyId} fanout={s.PartyMoveFanout}");
    await SendAsync(stream,s,1,45,Packets.Fail(20),"story-room-door-denied45");return true;
  }
  // 任務目標在中途房。只鎖往首領的路，回頭與離開不受影響；隊員跟隨隊長時放行。
  if(!s.PartyMoveFanout && SirocoQuestChain.HasLaterBoss(layout) &&
     ((layout.Quest,target.Id) is (3560,92250 or 92249 or 92251) or
       (3649,91938 or 91936 or 91937) or (3753,76649)) &&
     !ReachedStoryObjective(s)){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"story-objective-pending45");
    return true;
  }
  // 76131 is an empty scene room. 13099 is a must-be-destroyed object.
  // A repeat visit uses the persisted step, even when the per-run count is empty.
  if(TobyRoom(s) && !CharStore.GetCompletedQuests(s.Selected).Contains(3157u)){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"toby-scene-pending45");
    await ActivityFeedbackAsync(stream,s,"请等托比的剧情结束，任务目标更新后再过门。");
    return true;
  }
  if(layout is {Quest:3627,Dungeon:516} && s.MapId==91734 && target.Id==91737 &&
     s.AcceptedQuests.Contains(3682u) && !CharStore.GetCompletedQuests(s.Selected).Contains(3682u)){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"fairy-scene-pending45");
    await ActivityFeedbackAsync(stream,s,"请等精灵少女的剧情结束，任务目标更新后再过门。");
    return true;
  }
  if(!StoryFullClear.CanMove(s,target.Id)){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"story-full-clear-denied45");return true;
  }
  if(s.DungeonId==CharStore.HopeDungeon){
    var changed=s.Hope?.Advance(_store,s,target,DateTimeOffset.UtcNow);
    if(changed==null){
      await SendAsync(stream,s,1,45,Packets.Fail(20),"hope-room-denied45");return true;
    }
    if(changed!=s.Selected){
      ApplyTicketRow(s,changed);
      await SendAsync(stream,s,0,36,FatiguePacketFor(s),"hope-fatigue36");
    }
  }
  if(GuildDungeonCN.Is(s.DungeonId) &&
      (s.GuildVisit?.Matches(s)!=true || s.SettlementStarted || !GuildDungeonCN.CanMove(s,target.Id))){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"guild-room-denied45");return true;
  }
  if(s.DungeonId==CharStore.RevelationDungeon && !Revelation.CanMove(s,target)){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"revelation-room-denied45");return true;
  }
  if(WatcherDungeons.Handles(s.DungeonId) && (WatcherGuestPending(s) || !WatcherDungeons.CanMove(s,target))){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"watcher-room-denied45");return true;
  }
  if(layout is {Quest:3265,Dungeon:154} && target.Id==70138){
    // 414/427/428 只会往前换层，同格倒退一律拒绝。从入口走回来则重置中间两层的演员。
    if(s.MapId!=70137){
      await SendAsync(stream,s,1,45,Packets.Fail(20),"story-transfer-rewind45");return true;
    }
    if(s.LoadedRooms.ContainsKey((target.X,target.Y)))
      foreach(uint map in new uint[]{70138,70172,70173})s.KilledByMap.Remove(map);
  }
  s.MapId=target.Id;s.Room=Array.IndexOf(layout.Rooms,target);s.RoomKills.Clear();
  // 結算可能早於最後一次劇情換層，N29 與 C37 之間的 C46 或直接回城仍屬於這場通關。
  if(!storyWon || !SirocoQuestChain.IsEndRoom(layout,target.Id))s.Phase="DungeonSelect";
  s.KilledByMap.TryGetValue(target.Id,out var killed);
  var packet=GuildDungeonCN.Is(s.DungeonId) ? GuildDungeonCN.Map(s,target.Id,killed) :
    s.DungeonId==WeeklyRift.Dungeon && s.BastetToken>0 ? WeeklyRift.Map(s,killed) : s.Expedition is {} expedition ? expedition.Map(s) : ruby03!=null ? ruby03.Map(target.Id,killed) : WatcherDungeons.Handles(s.DungeonId) ? WatcherRoomWithGuest(s,target.Id,killed) :
    layout.Quest==0 && transition==0 && s.DungeonId is (100000180u or 100000181u)
      ? await AssembleKnightVisitorAsync(s,target.Id,killed,()=>Packets.StartMap(target.Id,523124044u,killed))
      : s.HellPillar is {} manualPillar && manualPillar.InRoom(s,target.Id)
      ? Packets.StartMap(target.Id,523124044u,killed,placements:manualPillar.Actors,manualDifficulty:manualPillar.Difficulty)
      : Packets.StartMap(target.Id,523124044u,killed);
  if(EmpireArenaCN.Dungeon(layout.Dungeon) || layout.Dungeon==GatheringRun.Dungeon || layout.Quest!=0 || DarkDimensionCN.Selectable(layout.Dungeon) || StormLane.Is(layout.Dungeon) || PalaceAndMines.Is(layout.Dungeon) ||
     (layout.Dungeon==77 && Packets.ManualHellGrid(layout)!=null)){packet[0]=target.X;packet[1]=target.Y;}
  packet[2]=transition;
  await SendAsync(stream,s,1,45,new byte[]{1},"siroco-chain-move45");await SendAsync(stream,s,0,29,StoryVisitPacket(s,packet),"siroco-chain-map29");return true;
 }
}
