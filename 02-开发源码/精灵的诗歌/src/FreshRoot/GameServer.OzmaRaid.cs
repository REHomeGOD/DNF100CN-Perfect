using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 // 本版 C656 建队、C658 开团、C660 刷新、C1353 查成员。四团只负责各自的准入与战局。
 private async Task<bool> StartOzmaRaidAsync(Stream stream, GameSession s, byte[] body, ushort ackOp=667) {
  if (!CurrentPlayer(s) || s.Phase != "Town") { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "ozma-start-phase667"); return true; }
  if (s.Ozma != null) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "ozma-start-active667"); return true; }
  await _partyGate.WaitAsync();
  try {
   // Do not create a solo party until ticket and quota validation succeeds.
   // Existing recruiting rosters remain intact if admission fails.
   var party = s.PartyId==0 && s.Anton==null ? new[]{s} : RaidStartMembers(s);
   bool leader = party.Length > 0 && party[0] == s;
   bool waiting = party.All(p => p.Phase == "Town");
   if (!leader || !waiting || party.Length < 1 || party.Length > OzmaRun.MemberMax) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "ozma-start-members667"); return true; }
   var now = DateTimeOffset.UtcNow;
   var admission=PrepareRaid(party,false,now);
   if(admission==null){await SendAsync(stream,s,1,ackOp,Packets.Fail(20),"ozma-start-ticket-or-quota");return true;}
   var run = new OzmaRun((uint)s.Selected.Id, now) {Admission=admission};
   run.RegisterGauges(party.Select(p=>p.Selected!));
   if(s.PartyId==0) s.PartyId=_parties.Join(0,s.Account,(uint)s.Selected.Id).PartyId;
   RaidTitleProgress.Begin(run, s, party);
   for (int i = 0; i < party.Length; i++) {
    if (party[i].PartyId==0)
     party[i].PartyId=_parties.Join(0,party[i].Account,(uint)party[i].Selected.Id).PartyId;
    party[i].Ozma = run;
    party[i].OzmaRewards = Array.Empty<(uint, uint)>();
    party[i].SpecialRunKind = 8;
    party[i].SpecialRunPartyId = party[i].PartyId;
    party[i].SpecialRunMembers = _parties.Members(party[i].PartyId).Count;
    party[i].SpecialPartyMode = 0;
   }
   _log.Write($"DIAG ozma-start-accepted party={s.PartyId} raid={run.Id} members={party.Length} phase=1 expires={run.ExpiresAt:o}");
   await SendAsync(stream, s, 1, ackOp, Packets.Ack(), "ozma-start-ack667");
   foreach (var p in party) {
    long left = RaidAdmission.CountTickets(p.Selected,false);
    await SendAsync(p.Stream, p, 0, 585, OzmaRun.CostPacket((ushort)p.Selected.Id, true, left), "ozma-start-cost599");
    await SendAsync(p.Stream, p, 0, 581, Array.Empty<byte>(), "ozma-start-prepare595");
    await SendAsync(p.Stream, p, 0, 583, run.TimerPacket(now), "ozma-start-timer597");
    await PublishSanityAsync(run,p);
    await SendDungeonCountsAsync(p.Stream, p);
   }
   return true;
  } finally { _partyGate.Release(); }
 }
 private async Task MarkOzmaClearAsync(GameSession s) {
  if (s.SpecialRunKind != 8 || s.Ozma == null || !OzmaRun.IsOzmaDungeon(s.DungeonId)) return;
  var now = DateTimeOffset.UtcNow;
  var run = s.Ozma;
  bool support=run.IsKhazanSupport(s.DungeonId);
  bool changed=support ? CurrentPlayer(s) && run.MarkKhazanSupport(s,now)
                       : run.MarkCleared(s.DungeonId,now);
  if (changed && run.Finished)
   run.Admission?.RecordResult(s.DungeonId,RaidPhase(s),run.PhaseStartedAt,now);
  ReserveCompletedStage(s);
  if (!changed) return;
  if (run.SoloThrone) await UpdateSoloOzmaAsync(s,run);
  foreach (var member in SpecialMembers(s))
   if (member.Selected!=null && member.Ozma==run && member.DungeonId==s.DungeonId) {
    run.NotePhaseEntry(member.Selected.Id,s.DungeonId);
    run.CountStageClear(member.Selected.Id);
   }
  // 階段完成：補發給其他有參與的小隊（見下）。
  if (run.InBreak || run.Finished) await GrantOzmaPhaseRewardAsync(s,run);
  if (support) await PublishKhazanSupportAsync(run,now);
  else await OzmaRecoveryClearAsync(s,run,now);
  await PublishOzmaStageAsync(run);
  _log.Write($"DIAG ozma-clear id={s.Selected?.Id} raid={run.Id} dungeon={s.DungeonId} phase={run.Phase} break={run.InBreak} chaos={run.ChaosLevel} cleared=[{string.Join(",", run.Cleared)}] unlocked=[{string.Join(",", run.Unlocked)}]");
  if (s.Anton != null) await BroadcastRaidProgressAsync(s, s.DungeonId);
  else foreach (var member in SpecialMembers(s)) await SendAsync(member.Stream, member, 0, 583, run.TimerPacket(now), "ozma-clear-timer597");
  // 一阶段完成进休整、或二阶段完成时，其他小队送回营地。
  // 通关小队正在翻牌，不在回营名单内。
  if (run.InBreak || run.Finished) ScheduleOzmaRecall(s,run);
 }
 // 多人階段獎勵補發給其他小隊。依據 ozma.etc 普通團一階段第137-143行、
 // 二階段第1546-1627行：[CLEAR REWARD ITEM] 屬於階段，任一王座通關即
 // [CLEAR PHASE]（第2276-2364行），不是只給打完的小隊。
 // 門檻見 OzmaRun.TryClaimPhaseReward。這裡只存待領的卡，不送通關包：
 // 副本內的人由 ScheduleOzmaRecall 送回營地，回城時照既有待領卡入包。
 private async Task GrantOzmaPhaseRewardAsync(GameSession source,OzmaRun run) {
  if (!run.MultiNormal) return;
  byte phase=run.Finished ? (byte)2 : (byte)1;
  uint cleared=phase==2 ? run.LastExit : run.FirstExit;
  if (cleared==0) return;
  foreach (var member in OzmaOnlineMembers(run)) {
   if (member.Selected==null) continue;
   // 同隊隊友走自己的結算翻牌。
   if (member.PartyId==source.PartyId && member.Phase=="Dungeon" && member.DungeonId==cleared) continue;
   int id=member.Selected.Id;
   bool inside=member.Phase=="Dungeon" &&
    (phase==1 ? OzmaRun.IsPhase1(member.DungeonId) : OzmaRun.IsPhase2(member.DungeonId));
   if (!run.TryClaimPhaseReward(id,phase,inside)) continue;
   bool saved=false;
   try {
    // 對方可能同時在存檔，角色資料過期就用最新的再試。
    for (int i=0;i<3 && !saved;i++) saved=SaveOzmaPhaseGrant(member,run,phase,cleared,source.DungeonDifficulty);
    _log.Write($"DIAG ozma-phase-reward id={id} raid={run.Id} phase={phase} cleared={cleared} at={member.DungeonId} place={member.Phase} saved={saved}");
    if (saved && member.Phase=="Town" && member.Stream!=null) await RecoverRaidCardsAsync(member.Stream,member);
   }
   catch (Exception ex) { _log.Write($"DIAG ozma-phase-reward-error id={id} {ex.GetType().Name} {ex.Message}"); }
   finally { if (!saved) run.ReleasePhaseReward(id,phase); }
  }
 }
 // 用臨時副本代表「在完成的那張圖結算」，沿用既有的卡片、週次數、任務、
 // 活動計算，不更動對方目前的副本與翻牌狀態。
 private bool SaveOzmaPhaseGrant(GameSession member,OzmaRun run,byte phase,uint cleared,byte difficulty) {
  var row=member.Selected;
  if (row==null) return false;
  var claim=OzmaPhaseClaim(member,row,run,phase,cleared,difficulty);
  bool final=phase==2;
  int gold=checked((int)new SettlementCardRound([claim]).Gold[0]);
  var saved=_store.ReserveRaidCard(claim,DateTimeOffset.UtcNow,final,gold,BladeSongOpen(),
   ActiveMissionWeek(),out _,default,final && FestivalDiscount(claim));
  if (saved==null) return false;
  if (!ReferenceEquals(saved,row)) ApplyTicketRow(member,saved);
  return true;
 }
 internal static GameSession OzmaPhaseClaim(GameSession member,CharRow row,OzmaRun run,byte phase,uint cleared,byte difficulty) => new() {
  Account=member.Account, Selected=row, PartyId=member.PartyId, Anton=member.Anton, Perks=member.Perks,
  SpecialRunKind=8, Ozma=run, Phase="Dungeon", DungeonId=cleared, DungeonDifficulty=difficulty,
  // 同一場同一階段固定，和本人進圖的時刻不會相同。
  DungeonEnteredAt=run.PhaseStartedAt.AddTicks(phase), SettlementStarted=true, OzmaPhaseGrant=true,
  RaidTitles=member.RaidTitles, EntryPetSerial=member.EntryPetSerial, PrivilegeAccount=member.PrivilegeAccount,
  PrivilegeFrom=member.PrivilegeFrom, PrivilegeTo=member.PrivilegeTo
 };
 // CN100 phase rewards. Keep manual card selection and send the actual primary prize.
 private CharRow GrantOzmaLoot(GameSession s) {
  s.OzmaRewards = Array.Empty<(uint, uint)>();
  var run = s.Ozma;
  if (run == null || !OzmaRun.IsOzmaDungeon(s.DungeonId)) return s.Selected;
  bool first=run.FirstExit==s.DungeonId && !run.Failed && !run.PhaseRewardClaimed(s.Selected.Id,1);
  bool final=run.CompletedAt(s.DungeonId) && !run.PhaseRewardClaimed(s.Selected.Id,2);
  if(!first && !final){
   s.FreeCardClaimed=true;
   s.CardEquipment=0;
   return s.Selected;
  }
  return SaveRaidFlip(s,final);
 }
}
