using System;using System.Collections.Generic;using System.IO;using System.Linq;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private byte LoginChannelType(GameSession s){var endpoint=_table?.Endpoints.SingleOrDefault(e=>e.Port==s.GamePort);return endpoint!=null?checked((byte)endpoint.Def.Type):(byte)22;}
 // 决斗频道(自由13/排位8)出生在决斗场大厅 town10/area0(110cn LocalDuelEntryRules.Spawn)。
 // 此前落到普通城镇38，客户端在决斗频道解析城镇场景时闪退(op682后断线)。
 private bool DuelChannel(GameSession s)=>LoginChannelType(s) is 8 or 13;
 // 决斗大厅进场走 110cn DuelLoading 最小序列，不再下发整套普通城镇初始化
 // (任务/活动/冒险团/像素城镇等约200包)。此前 town10+NOTI41 后仍在进场约1秒
 // 闪退(C682+RST)，崩溃点与改 town 前完全相同，说明是城镇包在决斗场景解析崩溃。
 // 顺序: 设置173/376/440(防 C197 用默认值覆盖存档) -> 疲劳36 -> 场景索引362
 // -> Mode0 -> Mode1(无装备) -> N124 四字节零 -> N9 演员移除 -> N22 位置
 // -> N23 区域 -> N53 钱包 -> N24 区域玩家 -> N41 空房间 -> 快捷键恢复。
 // 客户端随后发 C120 时补全量 Mode1(DuelReady)。不发背包/活动包; 任务投影在 N41 后补。
 private async Task DuelBurstAsync(Stream stream,GameSession s)
 {
  await SendCharacterOptionsAsync(stream,s);
  await SendAsync(stream,s,0,36,FatiguePacketFor(s),"duel-fatigue36");
  await SendAsync(stream,s,0,362,new byte[3],"duel-scene-index362");
  await SendAsync(stream,s,0,2,UserInfo637For(s,1),"duel-mode0");
  await SendAsync(stream,s,0,2,SelectedUserInfo549For(s),"duel-mode1");
  await SendAsync(stream,s,0,124,new byte[4],"duel-scene-complete124");
  var ch=ChannelGroupId(s);var n9=new List<byte>();
  Wire.PutU16(n9,1);Wire.PutU16(n9,9999);Wire.PutU16(n9,(ushort)s.Selected.Id);
  n9.Add(ch.Group);n9.Add(ch.Id);n9.Add(0);n9.Add(3);
  await SendAsync(stream,s,0,9,n9.ToArray(),"duel-actor-remove9");
  var n22=new List<byte>();
  Wire.PutU16(n22,(ushort)s.Selected.Id);Wire.PutU16(n22,(ushort)s.X);Wire.PutU16(n22,(ushort)s.Y);
  n22.Add(s.Dir);Wire.PutU16(n22,100);
  await SendAsync(stream,s,0,22,n22.ToArray(),"duel-position22");
  await SendAsync(stream,s,0,23,Packets.UserArea((uint)s.Selected.Id,s.Town,s.Area,s.X,s.Y,s.Dir),"duel-area23");
  await SendAsync(stream,s,0,53,Packets.CeraWallet53(CharStore.GetCera(s.Selected)),"duel-wallet53");
  await SendAsync(stream,s,0,24,Packets.AreaUsersSelf(s.Town,s.Area,(uint)s.Selected.Id,s.X,s.Y,s.Dir),"duel-areausers24");
  await SendAsync(stream,s,0,41,DuelRoomListPacketFor(s),"duel-rooms41");
  // 任務投影(110cn DuelLoading 後同樣補 561/21): 不發則愛莎等 NPC
  // 無任務標記、點了無反應。只發任務三包, 城鎮活動/探險記仍擋。
  // 注意: 這次下發在場景/C120 全量 Mode1 重建之前, 客戶端建決鬥場景時
  // 會清掉任務冊(2026-12-24 實測 32 已接下發後手冊仍 0/30), 必須在
  // C63 就緒與 C120 DuelReady 後各補發一次, 見 CompleteEntryQuestSyncAsync
  // 與 case 120。普通城鎮同理靠 EntryQuestSyncPending 在就緒後重發。
  await SendDuelQuestProjectionAsync(stream,s,"duel");
  await RestoreNativeOptionsAsync(stream,s,"duel-restore");
  // 标记已初始化: C36 区域切换只回 23/24，不重放 TownBurst；也不触发背包懒初始化。
  s.BackpackInitSent=true;s.DuelReadySent=false;s.EntryQuestSyncPending=true;
  _log.Write($"DIAG duel-entry char={s.Selected.Id} port={s.GamePort} type={LoginChannelType(s)} town={s.Town}/{s.Area} xy={s.X},{s.Y}");
 }
 // 決鬥場任務投影三包: 已接561+已完成342+可接21, 與普通城鎮同格式。
 // 只發任務包, 不帶城鎮活動/探險記等會讓決鬥場景崩潰的下發。
 private async Task SendDuelQuestProjectionAsync(Stream stream,GameSession s,string tag)
 {
  var active=QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests);
  var available=QuestCatalog.Available(s.Selected,Activities);
  await SendQuestSnapshotAsync(stream,s,s.Selected,Packets.ActiveQuestList(active,s.Selected),tag+"-quest561",tag+"-snapshot342");
  await SendAsync(stream,s,0,21,Packets.QuestList(s.Selected.Level,available),tag+"-questlist21");
  _log.Write($"DIAG duel-quest-projection tag={tag} char={s.Selected.Id} active={active.Count} available={available.Count}");
 }
 private void SetChannelEntryTown(GameSession s){if(EmpireArenaChannel(s)){s.Town=EmpireArenaCN.Town;s.Area=0;s.X=543;s.Y=255;s.Dir=5;}else if(DuelChannel(s)){s.Town=10;s.Area=0;s.X=474;s.Y=234;s.Dir=5;}else if(ExpeditionChannel(s)){s.Town=AeternaStory.Town;s.Area=0;s.X=474;s.Y=234;s.Dir=5;}else if(NeoChannel(s)){s.Town=NeoDimensionCN.Town;s.Area=0;s.X=474;s.Y=234;s.Dir=5;}else if(IsOculusChannel(s)){var spawn=OculusRules.For(s.SpecialPartyMode).Recruiting;s.Town=(uint)spawn[0];s.Area=(uint)spawn[1];s.X=spawn[2];s.Y=spawn[3];s.Dir=5;}else if(IsSpecialChannel(s,111)){s.Town=67;s.Area=1;s.X=891;s.Y=291;s.Dir=5;}else if(DarkShip(s)){s.Town=79;s.Area=0;s.X=1080;s.Y=360;s.Dir=5;}else if(IsSpecialChannel(s,105)){s.Town=93;s.Area=0;s.X=474;s.Y=234;s.Dir=5;}else if(RevelationChannel(s)&&CharStore.RevelationUnlocked(s.Selected)){s.Town=94;s.Area=0;s.X=474;s.Y=234;s.Dir=5;}else if(IsSpecialChannel(s,107)){s.Town=85;s.Area=1;s.X=680;s.Y=130;s.Dir=5;}else if(IsSpecialChannel(s,110)){s.Town=40;s.Area=8;s.X=78;s.Y=225;s.Dir=5;}else if(IsSpecialChannel(s,115)){s.Town=57;s.Area=1;s.X=500;s.Y=230;s.Dir=5;}else if(IsSpecialChannel(s,114)){s.Town=59;s.Area=1;s.X=500;s.Y=230;s.Dir=5;}else if(IsSpecialChannel(s,113)){s.Town=83;s.Area=1;s.X=500;s.Y=230;s.Dir=5;}else if(IsSpecialChannel(s,108)){s.Town=126;s.Area=1;s.X=679;s.Y=224;s.Dir=5;}else if(IsSpecialChannel(s,109)){s.Town=98;s.Area=1;s.X=500;s.Y=230;s.Dir=5;}else if(IsAntonChannel(s)){s.Town=19;s.Area=2;s.X=400;s.Y=300;s.Dir=5;}else{s.Town=38;s.Area=1;s.X=450;s.Y=234;s.Dir=5;}}
 private bool IsSpecialChannel(GameSession s,uint group)=>_table?.Endpoints.Any(e=>e.Port==s.GamePort&&e.Def.Group==group)==true;
 private bool IsOculusChannel(GameSession s)=>_table?.Endpoints.Any(e=>e.Port==s.GamePort&&e.Def.Type==63&&e.Def.Group==103)==true;
 private async Task SendDungeonCountsAsync(Stream stream,GameSession s,bool force=true)
 {
  // Current-client enum: 1769 is OCULUS_ENTRANCE (22 bytes),
  // not the unrelated legacy LICENSE_DUNGEON notifications 760/762/763.
  if(s.Selected==null||s.Account==null)return;
  if(RevelationChannel(s) && CharStore.RevelationUnlocked(s.Selected))
  {
   await SendAsync(stream,s,0,537,_store.RevelationCounts(s.Selected),"revelation-town537");
   await SendAsync(stream,s,0,1734,RewardCountsFor(s.Selected),"revelation-town1734");
   return;
  }
  bool isOculus=IsOculusChannel(s);
  bool isFiend=!isOculus&&IsSpecialChannel(s,111);
  bool isExile=!isOculus&&!isFiend&&IsSpecialChannel(s,105);
  bool isBlackCrow=!isOculus&&!isFiend&&!isExile&&IsSpecialChannel(s,107);
  if(IsSpecialChannel(s,110)||(s.Town==SiroccoChallengeDungeons.WaitingTown && s.Area is not (4 or 7)))await SendSiroccoChallengeSequentialAsync(stream,s);
  if(IsSpecialChannel(s,115)||IsSpecialChannel(s,114)||IsSpecialChannel(s,113)||IsSpecialChannel(s,109))await SendRaidEntranceInfoAsync(stream,s);
  if(!isOculus&&!isFiend&&!isExile&&!isBlackCrow)return;
  var now=DateTimeOffset.UtcNow;
  var latest=s.Phase=="Town"?_store.FindCharacter(s.Selected.Id):s.Selected;
  if(latest!=null&&latest.AccountId==s.Account&&s.Phase=="Town"&&s.SpecialRunPartyId==0)ApplyTicketRow(s,latest);
  var counts=CharStore.GetDungeonCounts(latest??s.Selected,now);
  if(isOculus){var packet=OculusRules.CountsPacket(counts,s.SpecialPartyMode);if(!force&&s.LastOculusCounts!=null&&packet.SequenceEqual(s.LastOculusCounts))return;await SendAsync(stream,s,0,1734,RewardCountsFor(latest??s.Selected),"oculus-reward-counts1734");await SendAsync(stream,s,0,1769,packet,"oculus-entry-counts1769");s.LastOculusCounts=packet;}
  // S100 DUNGEON_ENTER_COUNT_INFO(537): I32 dungeon + U8 daily remaining + U8 weekly remaining (DungeonEnterCountShape).
  // Fiend War count dungeon 5428 = evildomwar.etc [incount dungeon index]; caps daily 1 / weekly 1.
  if(isFiend){var body=new byte[6];BitConverter.GetBytes(5428u).CopyTo(body,0);body[4]=(byte)Math.Clamp(1-counts.FiendDaily,0,127);body[5]=(byte)Math.Clamp(1-counts.FiendWeekly,0,127);await SendAsync(stream,s,0,537,body,"evildom-entry-counts537");}
  if(isExile){await SendExileCounts1947Async(stream,s);if(s.Exile!=null)await SendExileProgressAsync(stream,s);}
  if(isBlackCrow){await SendAsync(stream,s,0,537,BlackCrowRun.EntryCounts537(counts),"blackcrow-entry-counts537");await SendAsync(stream,s,0,1734,RewardCountsFor(latest??s.Selected),"blackcrow-reward-counts1734");}
  _log.Write($"DIAG special-entry-counts char={s.Selected.Id} oculus={counts.OculusDaily}/{counts.OculusWeekly} evildom={counts.FiendDaily}/{counts.FiendWeekly} blackcrow={counts.BlackCrowDaily}/{counts.BlackCrowWeekly}/rew={counts.BlackCrowRewardWeekly}");
 }
 private byte SpecialPartyKind(GameSession s)=>IsOculusChannel(s)?(byte)6:IsSpecialChannel(s,111)?(byte)5:IsSpecialChannel(s,105)?(byte)7:IsSpecialChannel(s,107)?(byte)11:(byte)0;
 private async Task<bool> HandleOculusCreateAsync(Stream stream,GameSession s,byte[] body){byte expected=SpecialPartyKind(s);if(expected==0)return false;
  s.InteractionTraceCounts.TryGetValue(12,out int trace);if(trace<4){s.InteractionTraceCounts[12]=trace+1;_log.Write($"DIAG special-party-create char={s.Selected?.Id} town={s.Town}/{s.Area} bytes={Convert.ToHexString(body)}");}
  bool valid=CurrentPlayer(s)&&s.Phase=="Town"&&s.PartyId==0&&body.Length>=15&&body[0]<=1&&body[1]<=7;int tail=2;
  if(valid&&body[1]==0){if(body.Length<19)valid=false;else{uint title=BitConverter.ToUInt32(body,2);if(title>63)valid=false;else tail=6+(int)title;}}
  valid=valid&&body.Length==tail+13;ushort mode=0;
  if(valid){uint dungeon=BitConverter.ToUInt32(body,tail+1);byte kind=body[tail+9];mode=BitConverter.ToUInt16(body,tail+10);
   valid=body[tail] is >=1 and <=4&&body[tail+5]<=5&&body[tail+8]<=1&&body[tail+12]<=7&&(kind==0||kind==expected||expected is 7 or 11&&kind<=20) // 玩法由頻道決定，流放者與黑鴉不因客戶端的類型值拒絕
    &&(expected==6?dungeon is 0 or 100000007 or 100000213 or 100002669 or 400000389:expected==7?dungeon==0||ExileRun.IsExileDungeon(dungeon):expected==11?dungeon is 0 or 100000521 or 100000522 or 100000523 or 100000524 or 100000525 or 100000526 or 100000527 or 100002663:dungeon is 0 or >=5416 and <=5441 or >=100000225 and <=100000229 or >=100002670 and <=100002675)
    &&(expected==6?mode is 0 or 2 or 3 or 6:expected==7?mode is 0 or 2 or 6:expected==11?mode is 0 or 2 or 5 or 6:mode is 0 or 1 or 2 or 4 or 6);
  }
  if(!valid){await SendAsync(stream,s,1,12,Packets.Fail(20),"special-create-rejected12");return true;}
  await _partyGate.WaitAsync();try{if(s.PartyId!=0)return true;
#if CN100_SHORTCUTS
  await WithdrawCompanionForTransitionAsync(s);
#endif
  s.SpecialPartyMode=mode;byte capacity=body[tail];s.PartyId=_parties.Join(0,s.Account,(uint)s.Selected.Id).PartyId;_parties.SetCapacity(s.PartyId,capacity);_log.Write($"DIAG special-party-capacity char={s.Selected?.Id} party={s.PartyId} capacity={capacity} mode={mode}");await SendAsync(stream,s,1,12,new byte[]{1},"special-created12");await SendAsync(stream,s,0,9,NativePartyInfo(s),"special-created9");await SendDungeonCountsAsync(stream,s);}finally{_partyGate.Release();}return true;
 }
}
