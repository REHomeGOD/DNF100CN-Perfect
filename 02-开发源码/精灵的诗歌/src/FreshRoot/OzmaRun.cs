using System;
using System.Linq;
using System.Collections.Generic;
namespace FreshRoot;
// Ozma raid run state: one object shared by every member (cf. EvildomRun).
// All numbers from the client Script.pvf Contents/2021/Ozma_Raid/etc/ozma.etc
// (8586 lines, extracted 2026-12-07):
//   PHASE MAX 2, PHASE TIME OVER 1800 1200, PHASE BREAK TIME 300,
//   RAID MEMBER MAX 12, RAID START MINIMUM MEMBER 1, RAID PARTY MAX 3,
//   DISCONN MEMBER WAIT TIME 300, ENTRY COST 490021188 x1, RETRY 1,
//   WEEKLY CLEAR COUNT 2, REVIVAL TIME 20 20,
//   SANITY START 100 / MAX 100 / LIMIT EXPAND MAX 130 /
//   THRONE OF THE CHAOS ENTER LIMIT 80 / RETURN VILLAGE 10 / REVIVAL COIN 50.
// Unlock rules: INIT STATE open/hide per dungeon (see Phase1Open); the
// cross-dungeon unlock chain (liberation -> main, area_1 -> area_2) is the
// simplified rule from the wiki flow — ozma.etc does not spell out the exact
// unlock edges, so this is 待真机验证 (see ozma-flow report §8).
public sealed partial class OzmaRun {
 public const long EntryCostItem = 490021188L;
 public const int EntryCostCount = 1;
 public const int WeeklyClearCap = 2;
 public const int DailyEntryCap = 1;
 public const int Phase1Seconds = 1800;
 public const int Phase2Seconds = 1200;
 public const int BreakSeconds = 300;
 public const int MemberMax = 12;
 public const int MinLevel = 100;
 public const int ElinosDelaySeconds = 300;
 public const int SanityStart = 100;
 public const int SanityMax = 100;
 public const int SanityExpandMax = 130;
 public const int ThroneEnterSanity = 80;
 public static readonly uint[] Phase1Dungeons = { 100000607u, 100000592u, 100000594u, 100000595u, 100000593u, 100000596u, 100000597u, 100000599u, 100000600u, 100000598u, 100000601u, 100000602u, 100000604u, 100000606u, 100000605u, 100000603u };
 public static readonly uint[] Phase1Open = { 100000592u, 100000593u, 100000594u, 100000595u, 100000602u, 100000604u, 100000605u, 100000606u };
 public static readonly uint[] Phase1Main = { 100000596u, 100000601u, 100000603u };
 public static readonly uint[] Phase1Chaos = { 100000595u, 100000600u, 100000606u };
 public static readonly uint[] Phase2Dungeons = { 100000610u, 100000611u, 100000612u, 100000608u, 100000609u };
 public static readonly uint[] Phase2Throne = { 100000610u, 100000611u, 100000612u };
 public static readonly uint[] GuidePhase1 = { 400001551u, 400001552u, 400001553u, 400001554u };
 public static readonly uint[] SquadPhase1 = { 400001556u, 400001557u, 400001558u, 400001559u };
 // Ozma_Guide Area_3: B M J F F E / A D G A A A / B E A A A A.
 // MOVE MAP EVEN ENEMY is enabled. The four warp sources may enter an Ego
 // instance with enemies still alive. Its exit goes back to the same encounter.
 internal static bool IsGuideArea3(uint id) => id is 400001553 or 400001558;
 private (DateTimeOffset Entry,uint Origin) _area3Ego;
 internal bool AcceptArea3Move(GameSession s,uint target)
 {
  if (!IsGuideArea3(s.DungeonId) || target==0 || s.Phase!="Dungeon" ||
      s.DungeonEnteredAt==default || s.SettlementStarted || s.SettlementPublished ||
      Finished || Failed || InBreak || Phase!=1 || Remaining(DateTimeOffset.UtcNow)==0 ||
      Admission?.Paid!=490021190 || !Admission.Allows(s.DungeonId)) return false;
  uint from=s.MapId;
  if (from==target) return true;
  static bool Ego(uint map) => map is 100002915 or 100002916;
  if (Ego(from))
   return _area3Ego.Entry==s.DungeonEnteredAt && (Ego(target) || target==_area3Ego.Origin);
  if (Ego(target)) {
   if (from is not (400004358 or 400004360 or 400004361 or 400004363)) return false;
   _area3Ego=(s.DungeonEnteredAt,from);
   return true;
  }
  return from switch {
   400004355 => target==400004356,
   400004356 => target is 400004355 or 400004358,
   400004358 => target is 400004356 or 400004359,
   400004359 => target is 400004358 or 400004360,
   400004360 => target is 400004359 or 400004361,
   400004361 => target is 400004360 or 400004362,
   // 400004362 disables ordinary pathgates. Chariot_Stay kicks to (1,0).
   // Last.act uses (5,0) for these two dungeons, including dead characters.
   400004362 => target is 400004356 or 400004363,
   400004363 => target==400004362,
   _ => false
  };
 }
 // 553/558 的同格双房和战车在 AcceptArea3Move 单独处理。
 private static bool IsEgoRoom(uint room) => room is >=100002200 and <=100002203 or
     >=100003235 and <=100003238 or >=100003250 and <=100003253 or 100002915 or 100002916 or 100002918;
 // 仅供公共死亡守卫识别可能的脚本转场。实际入口、原房和返回格仍需下方逐图校验。
 internal static bool ScriptedTransfer(uint dungeon,uint from,uint to)
 {
  if (!IsOzmaDungeon(dungeon) || from==0 || to==0) return false;
  if (from==to || IsEgoRoom(from) || IsEgoRoom(to)) return true;
  return (dungeon,from,to) is
      (400001553 or 400001558,400004362,400004356 or 400004363) or
      (100000603,100002874,100002875) or
      (400001555 or 400001560,400004367,400004368) or
      (400001555 or 400001560,400004368,400004369) or
      (400001555 or 400001560,400004369,400004370);
 }
 private (uint Dungeon,DateTimeOffset Entry,uint Origin) _fixedEgo;
 internal bool AcceptFixedMove(GameSession s,uint target,bool cleared)
 {
  uint id=s.DungeonId;
  if (target==0 || s.Phase!="Dungeon" || s.DungeonEnteredAt==default || s.SettlementStarted ||
      s.SettlementPublished || Finished || Failed || InBreak || Remaining(DateTimeOffset.UtcNow)==0 ||
      Admission is not {Paid:>0,Members.Length:1} || !Admission.Allows(id) ||
      !IsOzmaDungeon(id) || IsGuideArea3(id) || SpecialDungeons.Find(id) is not {} layout) return false;
  var a=Array.Find(layout.Rooms,r=>r.Id==s.MapId);
  var b=Array.Find(layout.Rooms,r=>r.Id==target);
  if (a==null || b==null) return false;
  if (a.Id==b.Id) return true;
  if (s.PlayerDead && !ScriptedTransfer(id,a.Id,b.Id)) return false;
  if (IsEgoRoom(a.Id))
      return _fixedEgo.Dungeon==id && _fixedEgo.Entry==s.DungeonEnteredAt &&
          (IsEgoRoom(b.Id) || b.Id==_fixedEgo.Origin);
  if (IsEgoRoom(b.Id)) {
      // 引导及小队按原 DGN 的 warp map condition。普通反向图的源格与实际
      // 领主格可能不同，王座还有越界源格，保留原表源格和真实领主入口。
      bool source=id switch {
          400001551 or 400001556 => a.Id is 400004344 or 400004346 or 400004347 or 400004348,
          400001552 or 400001557 => a.Id is >=400004350 and <=400004353,
          400001555 or 400001560 => a.Id is >=400004367 and <=400004370,
          100000594 => a.X==4,
          100000598 or 100000601 or 100000606 => a.X==1,
          100000605 => a.X==2,
          _ => false
      };
      if (!source && a.Id!=layout.Boss) return false;
      _fixedEgo=(id,s.DungeonEnteredAt,a.Id);
      return true;
  }
  if (Math.Abs(a.X-b.X)+Math.Abs(a.Y-b.Y)!=1) return false;
  // 相邻但两格间没有门。MM 和 JJ 只经下排相通，分岔路和恐怖大地
  // 的端点也只能沿自身支路返回，不能横穿到另一扇门。
  if (id is 400001551 or 400001556 && a.Y==0 && b.Y==0 && Math.Min(a.X,b.X)==1) return false;
  if (id==100000592 && (a.Y==2 && b.Y==2 || a.X==1 && b.X==1 && Math.Min(a.Y,b.Y)==0)) return false;
  if (id==100000597 && a.X==b.X && a.X!=2) return false;
  if (id==100000602 && a.X==b.X && a.X is 0 or 4) return false;
  // 安息之墓允许带怪移动。单人王座专用图 367→368→369→370 另有原生
  // 传送，不要求真假球、首阶段奥兹玛或友军死亡。普通王座门口也有占位物。
  if (id==100000603 || id is 400001555 or 400001560 && a.X>=1 && b.X==a.X+1) return true;
  if (Phase2Throne.Contains(id) || a.Id==layout.Boss && id is 100000592 or 100000597 or 100000602)
      return true;
  return cleared;
 }
 public static bool IsGuideDungeon(uint id) => id is >= 400001551u and <= 400001555u;
 public static bool IsSquadDungeon(uint id) => id is >= 400001556u and <= 400001560u;
 public static bool IsOzmaDungeon(uint id) => id is (>= 100000592u and <= 100000612u) or (>= 400001551u and <= 400001560u);
 public static bool IsPhase1(uint id) => Phase1Dungeons.Contains(id) || GuidePhase1.Contains(id) || SquadPhase1.Contains(id);
 public static bool IsPhase2(uint id) => Phase2Dungeons.Contains(id) || id is 400001555u or 400001560u;
 public static bool IsPhase2Final(uint id) => id is 100000612u or 400001555u or 400001560u;
 internal RaidAdmission Admission;
    public uint Id;
 public byte Phase;
 public bool InBreak;
 public bool Finished;
 public bool Failed;
 public DateTimeOffset PhaseStartedAt;
 public DateTimeOffset ExpiresAt;
 public DateTimeOffset BreakEndsAt;
 // 多人阶段切换的去重标记。只在锁内改标记，持锁时不等待、不发包。
 // 依据 ozma.etc 第8-9行等待室、第18-21行阶段时限与休整300秒。
 private readonly object _phaseGate=new();
 private readonly HashSet<(uint Party,byte Key)> _recalledSquads=new();
 private readonly HashSet<(uint Party,byte Key)> _recallingSquads=new();
 private readonly HashSet<uint> _linkingSquads=new();
 private bool _secondPhasePublished;
 private readonly HashSet<byte> _recallComplete=new();
 internal bool IsRecallComplete(byte key){lock(_phaseGate)return _recallComplete.Contains(key);}
 internal void MarkRecallComplete(byte key){lock(_phaseGate)_recallComplete.Add(key);}
 internal bool SecondPhasePublished{get{lock(_phaseGate)return _secondPhasePublished;}}
 internal bool TryBeginRecall(uint party,byte key){lock(_phaseGate)return !_recalledSquads.Contains((party,key))&&_recallingSquads.Add((party,key));}
 internal void EndRecall(uint party,byte key,bool done){lock(_phaseGate){_recallingSquads.Remove((party,key));if(done)_recalledSquads.Add((party,key));}}
 internal void MarkRecalled(uint party,byte key){lock(_phaseGate)_recalledSquads.Add((party,key));}
 internal bool TryBeginPartyLink(uint party){lock(_phaseGate)return _linkingSquads.Add(party);}
 internal void EndPartyLink(uint party){lock(_phaseGate)_linkingSquads.Remove(party);}
 internal bool TryClaimSecondPhasePublish(){lock(_phaseGate){if(_secondPhasePublished)return false;_secondPhasePublished=true;return true;}}
 public readonly HashSet<uint> Cleared = new();
 public HashSet<uint> Unlocked { get; private set; } = new();
 public int ChaosLevel;
 public readonly Dictionary<uint, byte> Symbols = new();
 public OzmaRun(uint leaderCharId, DateTimeOffset now) {
  Id = 0xC80000u | (leaderCharId & 0xFFFFu);
  Phase = 1; PhaseStartedAt = now; ExpiresAt = now.AddSeconds(Phase1Seconds);
  foreach (var d in Phase1Open) Unlocked.Add(d);
  foreach (var d in GuidePhase1) Unlocked.Add(d);
  foreach (var d in SquadPhase1) Unlocked.Add(d);
 }
 public void Tick(DateTimeOffset now) {
  if (Finished || Failed) return;
  if (InBreak && now >= BreakEndsAt) BeginSecondPhase(BreakEndsAt);
  if (!InBreak && now >= ExpiresAt) Failed = true;
 }
 private static readonly uint[] Phase2Open = {100000610u,100000609u,400001555u,400001560u};
 // 休整结束、团长提前开始、直接进二阶段图共用同一状态。
 // 依据 ozma.etc 第20-21行休整300秒。
 internal void BeginSecondPhase(DateTimeOffset start) {
  InBreak=false;
  Phase=2;
  PhaseStartedAt=start;
  ExpiresAt=start.AddSeconds(Phase2Seconds);
  Unlocked.Clear();
  // 普通多人二阶段三王座初始全开，608/609 隐藏。依据 ozma.etc 第1636-1717行
  // [INIT STATE]：610/611/612 open、608/609 hide。单人维持原开放表。
  foreach (var d in MultiNormal ? Phase2Throne : Phase2Open) Unlocked.Add(d);
 }
 public uint Remaining(DateTimeOffset now) {
  if (Finished || Failed) return 0;
  var end = InBreak ? BreakEndsAt : ExpiresAt;
  return (uint)Math.Clamp(Math.Ceiling((end - now).TotalSeconds), 0, 3000);
 }
 public bool PhaseComplete => Phase==1 && (Admission?.Paid switch
 {
     490021188 => Phase1Main.All(Cleared.Contains),
     490021190 => (Cleared.Contains(400001552u) && (Cleared.Contains(400001551u) || Cleared.Contains(400001553u))) ||
                  (Cleared.Contains(400001557u) && (Cleared.Contains(400001556u) || Cleared.Contains(400001558u))),
     _ => false
 });
 public bool RaidComplete => Phase == 2 && (Cleared.Contains(100000612u) || Cleared.Contains(400001555u) || Cleared.Contains(400001560u) ||
     MultiNormal && Phase2Throne.Any(Cleared.Contains));
 public byte Status(uint id) => id is 100000605 or 100000607 or 100000609 || id==100000593 && IsArea(id)
  ? PreviewEntry(id,DateTimeOffset.UtcNow)?(byte)0:(byte)1
  : CanRevisitKhazanSupport(id,DateTimeOffset.UtcNow) ? (byte)0 :
     Cleared.Contains(id) ? (byte)2 : Unlocked.Contains(id) ? (byte)0 : (byte)1;
 public bool CanEnter(uint id, DateTimeOffset now)
    {
        if (Admission!=null && !Admission.Allows(id)) return false;
  Tick(now);
  if (Finished || Failed || !StageOpen(id,now) ||
      SoloNormal && Phase1Main.Contains(id) && now<SoloMainRetry ||
      SoloNormal && id is >=100000608 and <=100000612 && now<SoloRetry) return false;
  if (InBreak && IsPhase2(id)) {
   // StageOpen 已核对路线。拒绝未开放的后续节点不能提前结束休整。
   // 多人休整中只能直接进三王座开始二阶段，依据 ozma.etc 第1636-1683行。
   if (!(MultiNormal ? Phase2Throne.Contains(id) : Phase2Open.Contains(id))) return false;
   BeginSecondPhase(now);
  }
  if (InBreak) return false;
  if (id==100000607u) return Phase==1 && IsElinosOpen(now) && Remaining(now)>0;
  if (!IsOzmaDungeon(id) || !Unlocked.Contains(id) ||
      (Cleared.Contains(id) && !CanRevisitKhazanSupport(id,now) && !CanRevisitArea(id,now))) return false;
  if (Phase == 1 && !IsPhase1(id)) return false;
  if (Phase == 2 && !IsPhase2(id)) return false;
  // 个人理智只在选图核对。通关时不能再次要求 80 点。
  return Remaining(now) > 0;
 }
 // Returns true when this clear newly unlocks something or ends a phase.
 public bool MarkCleared(uint id, DateTimeOffset now) {
  if (Admission!=null && (Admission.Paid==0 || !Admission.Allows(id))) return false;
  if (!CanEnter(id,now)) return false;
  if (!Cleared.Add(id) && !IsArea(id) && id!=100000607u) return false;
  if (IsArea(id)) StartArea(id,now);
  if (id==100000607u) _elinosCleared=now;
  // A successful main room ends its own hard route. Do not allow adding a
  // harder level by returning later, or count the guide's shared maps as hard.
  if (id==100000596) Unlocked.Remove(100000595);
  if (id==100000601) Unlocked.Remove(100000600);
  if (id==100000603) Unlocked.Remove(100000606);
  if (Admission?.Paid==490021188 && Phase1Chaos.Contains(id))
      ChaosLevel=Phase1Chaos.Count(Cleared.Contains);
  if (id == 100000594u) Unlocked.Add(100000596u);
  if (id == 100000599u) Unlocked.Add(100000601u);
  if (id == 100000604u) Unlocked.Add(100000603u);
  if (Cleared.Contains(100000596u) && Cleared.Contains(100000603u))
   foreach (var d in new uint[] {100000597,100000598,100000599,100000600}) Unlocked.Add(d);
  if (id is 400001551 or 400001553 or 400001556 or 400001558)
   foreach (var d in new uint[] {100000598,100000599,100000600}) Unlocked.Add(d);
  if (Phase == 1 && PhaseComplete) { FirstExit=id; InBreak = true; BreakEndsAt = now.AddSeconds(BreakSeconds); return true; }
  if (Phase == 2 && MultiNormal) {
   // 任一王座通关即奥兹玛死亡、阶段结束。依据 ozma.etc 第2276-2364行：
   // 610/611/612 clear 设 [OZMA DIE]，随后踢出全部二阶段图并 [CLEAR PHASE]。
   if (Phase2Throne.Contains(id)) { LastExit=id; Finished=true; return true; }
   return true;
  }
  if (Phase == 2) {
   if (id == 100000610u) Unlocked.Add(100000611u);
   if (id == 100000611u) Unlocked.Add(100000608u);
   // 单人达到王座伤害阈值后可先转战 608，但不提前跳过两侧王座。
   if (id is 100000608u or 100000611u && Cleared.Contains(100000608u) &&
       (!SoloThrone || Cleared.Contains(100000610u) && Cleared.Contains(100000611u)))
       Unlocked.Add(100000612u);
   if (IsPhase2Final(id)) { LastExit=id; Finished = true; return true; }
  }
  return true;
 }
 // RAID_SET_TIMER (S4 noti 597) body, S100 AntonPackets.Timer format:
 // U8 kind / U32 dungeon / U32 due(unix) / U32 remaining.
 public byte[] TimerPacket(DateTimeOffset now) {
  Tick(now);
  var p = new List<byte> { 0 };
  Wire.PutU32(p, 0);
  long due = (InBreak ? BreakEndsAt : ExpiresAt).ToUnixTimeSeconds();
  Wire.PutU32(p, (uint)Math.Max(0, due));
  Wire.PutU32(p, Remaining(now));
  return p.ToArray();
 }
 // RAID_ENTRY_COST_INFO (S4 noti 599) body, S100 AntonPackets.Cost format:
 // U32 1 / U16 charId / U8 ready / U16 itemCount.
 public static byte[] CostPacket(ushort charId, bool ready, long itemCount) {
  var p = new List<byte>();
  Wire.PutU32(p, 1); Wire.PutU16(p, charId); p.Add(ready ? (byte)1 : (byte)0);
  Wire.PutU16(p, (ushort)Math.Clamp(itemCount, 0, 65535));
  return p.ToArray();
 }
}
