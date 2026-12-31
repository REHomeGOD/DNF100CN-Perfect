using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 // 400001082 和 400001083 共用旅馆地图和 [hide at town]。保留原地图的其他入口。
 internal static bool WeekDungeonInnLocation(uint town,uint area) =>
    (town,area) is (38,1) or (14,3) or (18,1) or
        (1 or 2 or 3 or 4 or 5 or 17 or 20 or 21 or 22 or 30 or 31 or 60 or 70 or 98 or 117 or 129,0);
 private bool AtWeekDungeonInn(GameSession s) =>
    CurrentPlayer(s) && s.Phase=="Town" && WeekDungeonInnLocation(s.Town,s.Area) &&
    Activities.VisibleEventIds().Contains((ushort)2514);
 private bool AtWeekDungeonTown(GameSession s) =>
    CurrentPlayer(s) && s.Phase=="Town" && s.Town==107 && s.Area==0 && s.Selected.Level>=50 &&
    CharStore.GetCompletedQuests(s.Selected).Contains(8709u) && Activities.VisibleEventIds().Contains((ushort)2514);
 // Task A moved 400001083 to (360,330) to fix overlap with 400001082 at (115,341), so gate on the room like AtBhan/AtInn.
 private static bool AtDanaMissionSpeaker(GameSession s) =>
    s.Phase=="Town" && WeekDungeonInnLocation(s.Town,s.Area);
 // 米內特在暗黑城主線中途換位置:任務3268在阿法利亞(41,1)見NPC556,
 // 3266/3276在暗黑城廣場(42,0)見NPC560,PVF visibility依任務狀態
 // 隱藏舊錨點顯示新錨點。客戶端引導與顯示若與服務端單一門檻錯位,
 // 玩家點得到人卻被靜默拒絕,表現為「NPC移到別處無法完成」。兩個
 // 錨點都是她本人,已接任務在任一處點擊都放行(同3159/3427雙錨點
 // 先例),劇情順序仍由接取/前置把關。
 internal static bool MinetteMeetPlace(uint quest,uint town,uint area)=>
  quest is 3266 or 3268 or 3276 && (town,area) is (41,1) or (42,0);
 private async Task<bool> TryDanaMissionAsync(Stream stream,GameSession s,string remote,byte[] body){
  int at=7;
  if(body.Length!=19 || body[0] is not (2 or 3) || !NativeSocialText.Read(body,ref at,8,out string text) ||
     at!=body.Length || text is not ("黛娜指引" or "黛娜接取" or "黛娜请教" or "黛娜交付"))return false;
  if(!CurrentPlayer(s) || s.Phase!="Town" || s.Selected is not {} row)return true;
  const ushort id=8734;
  var events=Activities.VisibleEventIds();
  string reason=!events.Contains((ushort)2615) ? "每周任务未开启。"
    : row.Level<96 ? "96级起可接取「事务所所长的委托」。"
    : CharStore.GetCompletedQuests(row).Contains(id) ? "这项委托已完成。"
    : !AtDanaMissionSpeaker(s) ? "请先到赛丽亚旅馆左下角，再输入“黛娜指引”。"
    : events.Contains((ushort)2514) ? "请直接与事务所的黛娜对话，完成「事务所所长的委托」。"
    : null;
  if(reason!=null){await ActivityTextAsync(stream,s,"每周任务 · "+reason);return true;}
  if(!s.AcceptedQuests.Contains(id)){
    if(text=="黛娜接取" && QuestCatalog.CanAccept(row,id,Activities) && QuestCatalog.Available(row,Activities).Contains((uint)id))
      await DispatchCoreAsync(stream,s,remote,31,[31,0,(byte)(id&255),(byte)(id>>8)]);
    else await ActivityTextAsync(stream,s,"每周任务 · 在此输入“黛娜接取”，领取「事务所所长的委托」。");
    return true;
  }
  if(NpcQuests.Remaining(row,id)!=0){
    if(text!="黛娜请教"){
      await ActivityTextAsync(stream,s,"每周任务 · 已接取委托，请在此输入“黛娜请教”。");
      return true;
    }
    await HandleQuestNpcAsync(stream,s,id,[33,0,(byte)(id&255),(byte)(id>>8),0,0]);
    if(!CurrentPlayer(s) || s.Selected?.Id!=row.Id || NpcQuests.Remaining(s.Selected,id)!=0)return true;
    await ActivityTextAsync(stream,s,"黛娜 · 完成本周的委托可以获得奖励。输入“黛娜交付”领取这次对话的任务奖励。");
    return true;
  }
  if(text=="黛娜交付")await FinishRegularQuestAsync(stream,s,id,0);
  else await ActivityTextAsync(stream,s,"每周任务 · 已请教黛娜，请在此输入“黛娜交付”。");
  return true;
 }

 // 異次元遺跡（107）的出口若沿用來源城鎮，按 [exit town] 送回賽麗亞旅館。只補出口，不改進入條件。
 private async Task<bool> LeaveWeekDungeonAsync(Stream stream,GameSession s,byte[] body){
  if(s.Town!=107 || s.Phase!="Town" || !CurrentPlayer(s) || body.Length<20 ||
     BitConverter.ToUInt32(body,0)!=107 || BitConverter.ToUInt32(body,16)!=400001081)return false;
  s.Town=38;s.Area=1;s.X=450;s.Y=234;s.Dir=5;
  await SendTownAreaAsync(stream,s);
  return true;
 }

 // The quest's destination NPC appears in the [NPC] list of this map.
 // Keep the normal town hand-in for a conversation already recorded inside.
 private bool NpcQuestSession(GameSession s,uint quest,bool handIn=false){
  if(!s.Authed||s.Selected==null||s.Account!=s.Selected.AccountId)return false;
  if(WorldTreeStory.Handles(quest))
    return CurrentPlayer(s) && InElfTown(s) && VisibleTogether(WorldTreeStory.PortalEvent);
  if(quest is 13601 or 13609)return LandConversation(s,quest,handIn);
  // 6404 指定魔界大战频道。首谈在莫妮卡所在区，已对话的角色可在本频道城镇补交。
  if(quest==6404)return CurrentPlayer(s) && s.Phase=="Town" && IsSpecialChannel(s,111) &&
    s.Town==67 && (handIn || s.Area==1) && QuestCatalog.RequirementsMet(s.Selected,quest);
  if(quest==12374)
    return CurrentPlayer(s) && s.Phase=="Town" && s.Selected.Level>=100 &&
      QuestCatalog.CharacterEligible(s.Selected,quest) && QuestCatalog.RequirementsMet(s.Selected,quest) &&
      (handIn || (LucilleMoved(s.Selected) ? AtChestTownLucille(s) : s.Town==92 && s.Area==0));
  if(!handIn && SoulTournament.Lesson(quest))
    // 157/159 stand in the plaza (39,0); 158/323 render nowhere in
    // this PVF (duel hall town10 has no NPC anchors), so their meet
    // goes through the 请教 chat command. Keep the C33 gate permissive
    // for plaza/duel-hall clicks if a client ever fires it.
    // 客户端任务引导把人带到广场 (2226,285) 就发 C33（朋友 log
    // 2026-12-29 quest=4743 两次被拒），BesideAisha 的小框太窄；
    // 与聊天请教同一范围：广场全区或决斗大厅。
    return LessonMeetPlace(s) &&
      SoulTournament.EligibleLesson(s.Selected,quest);
  if(!handIn && AeternaStory.Episode(quest)){
    if(!CurrentPlayer(s) || s.Phase!="Town" || s.Selected.Level<100 ||
       !QuestCatalog.RequirementsMet(s.Selected,quest))return false;
    if(quest==8749)return s.Town==40 && s.Area==0; // Joann, 146
    if(quest is 8750 or 8751)return s.Town==76 && s.Area==0; // Mia, 100000198
    if(AeternaStory.HarborTalk(quest))return AeternaStory.AtHarbor(s);
  }
  if(DestinyCN.Quest(quest))return DestinyConversation(s,quest);
  if(Sanctuary.Quest(quest))return SanctuaryConversation(s,quest,handIn);
  if(NeoDimensionCN.QuestBit(quest)!=0)return NeoConversation(s,quest);
  if(GrowthCommand.IsQuest(quest))return GrowthCommandDialogue(s,quest);
  // CN100 destination dialogue only. 3734/3741 use NPC 78 at the
  // communications device, not an ordinary meeting with NPC 2000/2001.
  // A recorded conversation still allows a later town hand-in.
  if(!handIn && s.Phase=="Town"){
    // First contact only. After the meeting the original C34 hand-in
    // may be retried from town, including after a reconnect.
    if(quest is 4873 or 4875 or 3153 or 3155)return s.Town==38 && s.Area==0;
    if(quest is 10100 or 20743)return s.Town==39 && s.Area==0; // 风振、大司祭
    if(quest is 10020 or 11007 or 11013 or 11016)return s.Town==40 && s.Area==0; // 亚贝罗
    // Leave the Elvengard introduction (8928/8929) free to use its
    // scene NPC. The two branches after 8927 have different destinations.
    if(quest is >=8930 and <=8933)return s.Town==117 && s.Area==2;
    if(quest is 8702 or 8703)return s.Town==121 && s.Area==0;
    if(quest is >=8704 and <=8706)return s.Town==122 && s.Area==0;
    if(quest is 3159 or 3181 or 3221 or 3222 or 3330)return (s.Town,s.Area) is (39,4) or (45,2);
    if(quest is 3161 or 3165 or 3167 or 3173 or 3176)return s.Town==40 && s.Area is 0 or 3;
    if(quest is 3166 or 3184 or 3186 or 3289 or 3329)return s.Town==39 && s.Area==0;
    if(quest is 3172 or 3180 or 3195)return s.Town==40 && s.Area==0;
    if(quest is 3174 or 3175 or 3193 or 3219 or 3220 or 3253 or 3288)return s.Town==40 && s.Area==2;
    if(quest is 3192 or 3217 or 3225 or 3252 or 3279 or 3280)return s.Town==39 && s.Area==1;
    if(quest is 3194 or 3196 or 3207 or 3208 or 3216 or 3680)
        return LevelStory.WestCoastContact(s,NpcQuests.Destination(quest));
    if(quest is 3226 or 3234 or 3235 or 3251 or 3254)return s.Town==41 && s.Area==0;
    if(quest is 3227 or 3231 or 3250)return s.Town==41 && s.Area==1;
    if(quest is 3266 or 3268 or 3276)return MinetteMeetPlace(quest,s.Town,s.Area);
    // 支线与事件任务的首次对话跟随本版地图中的 NPC。已对话的交付沿用下方城镇规则。
    if(quest is 63 or 8681)return CurrentPlayer(s) && QuestCatalog.RequirementsMet(s.Selected,quest) &&
        (s.Town,s.Area) is
        (1 or 2 or 3 or 4 or 5 or 17 or 19 or 20 or 21 or 22 or 30 or 31,0) or
        (32 or 47 or 57 or 59 or 60 or 65 or 67 or 68 or 70 or 81 or 83 or 85,0) or
        (93 or 94 or 98 or 117 or 126 or 129 or 138,0) or
        (18 or 38 or 123,1) or (14,3);
    if(quest is 7339 or 7981)return s.Town==40 && s.Area==2;
    if(quest is 7971 or 7973)return s.Town==46 && s.Area==3;
    if(quest==7983)return s.Town==40 && s.Area==0;
    if(quest is 7985 or 7987)return s.Town==39 && s.Area==3;
    if(quest is 5759 or 5760)return s.Town==11 && s.Area==0;
    if(quest is 12746 or 12791 or 7922)return s.Town==22 && s.Area==3;
    if(quest==7913)return s.Town==43 && s.Area==0;
    if(quest==7916)return s.Town==42 && s.Area==2;
    if(quest is 3568 or 3569 or 6370 or 6924 or 7932)return s.Town==6 && s.Area==0;
    if(quest is 6392 or 6393 or 6395 or 6397 or 7920 or 7934)return s.Town==14 && s.Area==1;
    if(quest==6379)return s.Town==20 && s.Area==1;
    if(quest is 7950 or 7957 or 7959 or 7961 or 7963)return s.Town==31 && s.Area==1;
    if(quest is 7988 or 7991 or 7992 or 7994 or 7997 or 7999 or 8000)
        return s.Town==54 && s.Area is 0 or 1;
    if(quest is 6353 or 6354 or 6355)return s.Town==68 && s.Area==1;
    if(quest==6357)return s.Town==54 && s.Area==1;
    if(quest==6358)return s.Town==63 && s.Area==0;
    if(quest==8682)return s.Town==38 && s.Area==0;
    if(quest==7938)return LevelStory.WestCoastContact(s,13);
    if(quest==10022)return s.Town==39 && s.Area==0;
    if(quest==10111)return s.Town==38 && s.Area==0;
    if(quest is 4849 or 2888 or 10109)return s.Town==31 && s.Area==1;
    if(quest is 6880 or 5783 or 4391 or 10104 or 4539 or 10106 or 2002 or 10108 or 2900 or 10110 or 6080)
        return s.Town==89 && s.Area==0;
    if(quest==5782)return s.Town==9 && s.Area==1;
    if(quest==10105)return s.Town==14 && s.Area==1;
    if(quest is 10107 or 2903)return s.Town==22 && s.Area==3;
    if(quest is 6116 or 10112)return s.Town==35 && s.Area==0;
    if(quest is 6398 or 6408)return s.Town==20 && s.Area==1;
    if(quest==12180)return s.Town==6 && s.Area==2;
    if(quest==12185)return s.Town==80 && s.Area==0;
    if(quest is 12375 or 12380)return s.Town==92 && s.Area==0;
    if(quest is 12408 or 12403 or 12407)return s.Town==42 && s.Area==0;
    if(quest==12211)return s.Town==39 && s.Area==1;
    if(quest==8722)return s.Town==76 && s.Area==0;
    if(quest is 6050 or 6081 or 6082 or 6083 or 6119 or 6146)return s.Town==54 && s.Area is 0 or 1;
    if(quest==12169)return CharStore.GetCompletedQuests(s.Selected).Contains(12361u)
        ? s.Town==92 && s.Area==0 : (s.Town,s.Area) is (39,2) or (45,0);
    if(quest==12175)return s.Town==40 && s.Area==2;
    if(quest is 6066 or 6067 or 6068 or 2904)return s.Town==22 && s.Area==4;
    if(quest is 6225 or 6238)return s.Town==40 && s.Area==3;
    if(quest==12373)return s.Town==92 && s.Area==0;
    if(quest==6170)return s.Town==54 && s.Area is 0 or 1;
    if(quest==8717)return (s.Town,s.Area) is (38,1) or (126,0);
    if(quest is 8718 or 8721)return s.Town==125 && s.Area==0;
    if(quest==8719)return s.Town==125 && s.Area==1;
    if(quest==3152)return CurrentPlayer(s) && s.Selected.Level>=15 &&
        QuestCatalog.RequirementsMet(s.Selected,quest) && (s.Town,s.Area) is
        (1 or 2 or 3 or 4 or 5 or 17 or 19 or 20 or 21 or 22 or 30 or 31,0) or
        (32 or 47 or 57 or 59 or 60 or 65 or 67 or 68 or 70 or 81 or 83 or 85,0) or
        (93 or 94 or 98 or 117 or 126 or 129 or 138,0) or
        (18 or 38 or 123,1) or (14,3);
    if(quest is 4873 or 4875 or 3153 or 3155)return s.Town==38 && s.Area==0;
    if(quest is 10100 or 20743)return s.Town==39 && s.Area==0;
    if(quest is 10020 or 11007 or 11013 or 11016)return s.Town==40 && s.Area==0;
    if(quest is >=8930 and <=8933)return s.Town==117 && s.Area==2;
    if(quest is 8702 or 8703)return s.Town==121 && s.Area==0;
    if(quest is >=8704 and <=8706)return s.Town==122 && s.Area==0;
    if(quest is 3161 or 3165 or 3167 or 3173 or 3176)return LevelStory.WestCoastContact(s,29);
    if(quest==3287)return s.Town==89 && s.Area==0;
    if(quest is 3609 or 3610 or 3255 or 3267 or 3277)return s.Town==42 && s.Area==2;
    if(quest is 3269 or 3345 or 3633)return LevelStory.WestCoastContact(s,13);
    if(quest is 3282 or 3290 or 3613 or 3614 or 3294 or 3298 or 3324 or 3328)return s.Town==43 && s.Area==0;
    if(quest==3331)return s.Town==40 && s.Area is 1 or 6;
    if(quest is 3427 or 3428 or 3509)return (s.Town,s.Area) is (39,2) or (45,0);
    if(quest==3429)return s.Town==46 && s.Area==0;
    if(quest is 3430 or 3434 or 3441 or 3445 or 3448 or 3450)return s.Town==46 && s.Area==3;
    if(quest is 3451 or 3464 or 3471 or 3474 or 3477 or 3478)return s.Town==46 && s.Area==2;
    if(quest is 3479 or 3480 or 3484 or 3485 or 3488 or 3491 or 3510 or 3504 or 3507)
        return s.Town==46 && s.Area==1;
    if(quest is 3512 or 3615)return s.Town==39 && s.Area==1;
    if(quest==3513)return s.Town==40 && s.Area==0;
    if(quest==3514)return s.Town==42 && s.Area==2;
    if(quest==3515)return s.Town==40 && s.Area is 1 or 6;
    if(quest is 3516 or 3561 or 3564 or 3554 or 3697)return s.Town==6 && s.Area==3;
    if(quest is 3517 or 3555 or 3556 or 3527 or 3558 or 3559 or 3531 or 3562
        or 3563 or 3535 or 3541 or 3566 or 3605 or 3758)return s.Town==6 && s.Area==0;
    if(quest is 3604 or 3831)return s.Town==6 && s.Area==2;
    if(quest==3570)return s.Town==9 && s.Area==1;
    if(quest==3580)return s.Town==9 && s.Area==0;
    if(quest==3616)return (s.Town,s.Area) is (39,4) or (45,2);
    // Shonan.twn: both phases place Siran (all 63 second awakening
    // introductions included) in the gym and Noyu in the workshop.
    // The town permission belongs to the visit, not to the quest offer.
    int destination=NpcQuests.Destination(quest);
    // The similarly named episode map in town 75 has no NPC 72.
    // Both towns load new_death_valley.map. Gate 100 is in Elvengard area 5.
    if(quest is 62 or 6235 or 6237 or 12475)return (s.Town,s.Area) is (38,5) or (44,0);
    if(destination is 126 or 122)
        return s.Town==11 && s.Area==(destination==126 ? 0u : 1u)
            && s.Selected.Level>=75 && CharStore.GetCompletedQuests(s.Selected).Contains(3616u);
    if(quest==3633)return s.Town==40 && s.Area is 1 or 3;
    if(quest==3684)return s.Town==39 && s.Area==0;
    if(quest is 3689 or 3690 or 3663 or 3679 or 3695 or 3696)return s.Town==40 && s.Area==2;
    if(quest==3652)return s.Town==38 && s.Area==0;
    if(quest is 3730 or 3760 or 3761 or 3734 or 3741 or 3742 or 3743 or 3765 or 3766 or 3750 or 3755 or 3757)
        return s.Town==14 && s.Area==1;
    if(quest is 3762 or 3763 or 3764)return s.Town==14 && s.Area==0;
    if(quest==3768)return s.Town==20 && s.Area==1;
    if(quest is 3769 or 3779)return s.Town==20 && s.Area==2;
    if(quest is 3833 or 3850 or 3866 or 3870)return s.Town==22 && s.Area==1;
    if(quest is 3835 or 3844 or 3853 or 3867 or 3871 or 3872 or 3882 or 3883)
        return s.Town==22 && s.Area==3;
    if(quest is 3840 or 3865 or 3873 or 3874)return s.Town==22 && s.Area==4;
    // Luke's three allied routes, then Metro Center and Central Park.
    if(quest is 3923 or 3941 or 3942 or 4852 or 4864 or 4865 or 4869)return s.Town==22 && s.Area==1;
    if(quest is 3924 or 4850 or 4853)return s.Town==22 && s.Area==3;
    if(quest is 3925 or 4854 or 4868)return s.Town==22 && s.Area==4;
    if(quest is 3945 or 3948 or 3952 or 3953 or 3958 or 3968 or 3972 or 3982 or 3983 or 3986)
        return s.Town==30 && s.Area==1;
    if(quest is 4841 or 4843 or 4844 or 4845 or 4846 or 4848 or 4871 or 5931 or 5932 or 5933 or 5939 or 5940 or 6045 or 8660 or 6333)
        return s.Town==31 && s.Area==1;
    // Both Dvildom_C layouts put Yoshua (486) in 35/0.
    if(quest==2941)return CurrentPlayer(s) && s.Town==35 && s.Area==0 &&
        s.Selected.Level>=90 && QuestCatalog.RequirementsMet(s.Selected,quest);
    if(quest==4870)return s.Town==6 && s.Area==2;
    // Both layouts of the Black Market contain the merchants. The
    // entrance to the later route only appears in the second layout.
    if(quest is 5923 or 5942 or 5943 or 5959 or 5971 or 5972 or 6017 or 6019 or 6033 or 6038 or 6044)
        return s.Town==54 && s.Area is 0 or 1;
    if(quest==6200)return s.Town==54 && s.Area==1;
    if(quest is 6202 or 6203 or 6204 or 6205 or 6207 or 6208 or 6211 or 6220 or 6222 or 6224 or 6300 or 6335)
        return s.Town==60 && s.Area==1;
    if(quest is 6306 or 6307 or 6308 or 6330 or 6331)return s.Town==63 && s.Area==0;
    if(quest is 8661 or 6367 or 12102 or 12104)return s.Town==6 && s.Area==0;
    if(quest is 6360 or 6361 or 12114 or 12116)return s.Town==6 && s.Area==3;
    if(quest==12120)return s.Town==6 && s.Area==2;
    if(quest is 6368 or 12106)return s.Town==9 && s.Area==1;
    if(quest==6369)return s.Town==20 && s.Area==2;
    if(quest is 12123 or 12353)return s.Town==39 && s.Area==1;
    if(quest is 12124 or 12361 or 12382)return s.Town==89 && s.Area==0;
    if(quest==12422)return CurrentPlayer(s) && s.Town==89 && s.Area==0 &&
        s.Selected.Level>=100 && QuestCatalog.RequirementsMet(s.Selected,quest);
    if(quest is 12125 or 12126 or 12130 or 12131 or 12135 or 12143)return s.Town==80 && s.Area==0;
    if(quest is 12144 or 12145 or 12148 or 12149)return s.Town==38 && s.Area==0;
    if(quest is 12152 or 12153 or 12154)return s.Town==40 && s.Area==0;
    if(quest is 12160 or 12161 or 12162 or 12167)return s.Town==40 && s.Area==3;
    if(quest==12351)return (s.Town,s.Area) is (39,2) or (45,0);
    if(quest is 12360 or 12366 or 12371)return s.Town==92 && s.Area==0;
    if(quest is 8665 or 8669)return s.Town==55 && s.Area==0;
    if(quest is 8664 or 8672)return s.Town==38 && s.Area==0;
    if(quest is 8663 or 8670)return s.Town==39 && s.Area==1;
    if(quest==8671)return s.Town==40 && s.Area==2;
    if(quest is 8925 or 8935)return s.Town==60 && s.Area==1;
    if(quest is 6336 or 6337 or 6338 or 6351 or 6352 or 6381)return s.Town==68 && s.Area==1;
    if(quest is 12168 or 12170 or 12172)return s.Town==78 && s.Area==0;
    if(quest is 12212 or 12215)return s.Town==77 && s.Area==0;
    if(quest is 6061)return s.Town==75 && s.Area==0;
    if(quest is 6384)return s.Town==71 && s.Area==1;
    if(quest is 6386 or 6391)return s.Town==72 && s.Area==1;
    if(quest is 6387 or 6390)return s.Town==74 && s.Area==1;
    if(quest is 6388)return s.Town==74 && s.Area==2;
    if(quest is 6389)return s.Town==74 && s.Area==0;
  }
  if(s.Phase=="Town")return handIn || quest is not (3634 or 3688);
  if(s.Phase!="Dungeon" || s.ActiveDungeonRoute?.Quest!=quest)return false;
  return (quest,s.DungeonId,s.MapId) switch {
   (3516,7163,311192) => true, // 60 马琳
   (3634,71,91798) => true,   // 1298 贺加斯
   (3688,517,91865) => true,  // 1013 吉赛尔博士
   _ => false
  };
 }
 private async Task HandleQuestNpcAsync(Stream stream,GameSession s,ushort quest,byte[] body){
  await TopUpStoryTokensAsync(stream,s);
  // 分步在首次对话时已结案，客户端仍会重复回报同一步。按已完成回复，避免循环重送。
  if(LevelStory.ParentStep(quest)&&!LevelStory.EventStep(quest)&&CurrentPlayer(s)&&s.Selected is {} told&&
     s.AcceptedQuests.Contains(EpicQuests.ParentOf(quest))&&CharStore.GetCompletedQuests(told).Contains(quest)){
   var same=new List<byte>{1};Wire.PutU16(same,quest);Wire.PutU32(same,0);
   await SendAsync(stream,s,1,33,same.ToArray(),"npc-step-dup33");return;}
  var row=NpcQuestSession(s,quest)&&WorldTreeStory.CanSpeak(s,quest)&&body[^1]==0&&(quest!=6229||IsOculusChannel(s)&&s.Town==81&&s.Area==3)?_store.MeetQuestNpc(s.Selected,quest):null;
  if(row==null){await SendAsync(stream,s,1,33,Packets.Fail(7),"npc-quest33-rejected");
   if(quest is 3266 or 3268 or 3276 && CurrentPlayer(s))
    await ActivityFeedbackAsync(stream,s,"米內特 · 她在阿法利亞或暗黑城廣場,到她身邊再點一次任務即可完成。");
   if(Sanctuary.Quest(quest)&&Sanctuary.Closed(Activities)&&CurrentPlayer(s))
    await ActivityFeedbackAsync(stream,s,Sanctuary.ClosedNotice);return;}
  ApplyTicketRow(s,row);var ack=new List<byte>{1};Wire.PutU16(ack,quest);Wire.PutU32(ack,NpcQuests.Remaining(row,quest));
  await SendAsync(stream,s,1,33,ack.ToArray(),"npc-quest33");
  if(NpcQuests.Remaining(row,quest)!=0)await ExplainStoryCostAsync(stream,s,quest);
  await FinishStoryEventAsync(stream,s,quest);
  await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"npc-quest561");
 }
}
