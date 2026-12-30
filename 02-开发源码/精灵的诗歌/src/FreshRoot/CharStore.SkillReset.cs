using System;
using System.Linq;
using System.Collections.Generic;
namespace FreshRoot;
public sealed partial class CharStore {
 public CharRow ResetLearnedSkills(CharRow expected,bool duel=false) =>
  ResetState(expected,duel) is {} state?CommitCharacterState(expected,state):null;

 private static string ResetState(CharRow expected,bool duel) {
  var skills=GetSkillsFor(expected,duel);var planned=new Dictionary<int,(int Level,int Slot)>(skills);
  byte grow=GetGrowType(expected);
  var floors=SkillBranches.Initial(grow,expected.Level,expected.Job).ToDictionary(x=>x[0],x=>x[1]);
  var shared=StartingSkills(expected.Job,0,expected.Level);
  bool discount=AwakeningSp.Enabled(expected);
  var auto=discount?AwakeningSp.AutoRanks(expected.Job,grow,expected.Level)
   :new Dictionary<int,int>();
  long refund=0;
  foreach(var pair in skills) {
   if(ExpertJobs.IsSkill(pair.Key)||auto.ContainsKey(pair.Key))continue;
   var def=SkillBranches.Get(expected.Job,pair.Key,grow);if(def==null)continue;
   int floor=floors.GetValueOrDefault(pair.Key);
   if(pair.Value.Level<=floor)continue;
   int free=Math.Max(floor,shared.GetValueOrDefault(pair.Key).Level);
   if(!def.UsesTp)for(int rank=free+1;rank<=pair.Value.Level;rank++)refund+=AwakeningSp.Cost(discount,expected.Job,pair.Key,def,rank);
   if(floor==0)planned.Remove(pair.Key);else planned[pair.Key]=(floor,pair.Value.Slot);
  }
  SkillBranches.Grant(planned,grow,expected.Level,expected.Job);
  // 洗點保留系統自動加滿的二覺主動，客戶端不接受手動變更它。
  if(discount)ApplyAutomaticAwakening(planned,expected.Job,grow,expected.Level);
  // A complete known-skill reset leaves only free ranks. Remove legacy SP
  // bookkeeping residue too; retain the residual charge for unknown skills.
  bool unknown=planned.Keys.Any(id=>!ExpertJobs.IsSkill(id)&&SkillBranches.Get(expected.Job,id,grow)==null);
  long remaining=unknown?Math.Max(0,GetSpSpent(expected,duel)-refund):0;
  if(planned.Count>byte.MaxValue || remaining<0)return null;
  var state=WithSkillsAndSpSpent(expected.StateJson,planned,remaining,duel);
  // Repeating an empty request must not count as another reset.
  if(skills.Any(p=>p.Value.Level>Math.Max(planned.GetValueOrDefault(p.Key).Level,shared.GetValueOrDefault(p.Key).Level)))
   state=TitleBook.Advance(expected,state,6577);
  return state;
 }

 // 各職業、兩頁、卷軸任務前後：學滿後初始化，可用 SP 必須回到總量。
 internal static string SkillResetSelfTest() {
  int cases=0;
  for(int job=0;job<=15;job++)for(int branch=1;branch<=5;branch++)foreach(int stage in new[]{0,1,2,3})
  foreach(int level in new[]{50,85,95,100})foreach(bool quest in new[]{false,true})foreach(bool duel in new[]{false,true}) {
   if(!SkillBranches.HasBranch(job,branch)||stage>=2&&level<85||stage==3&&level<100||quest&&(stage<2||level<100))continue;
   byte grow=(byte)(stage<<4|branch);
   var skills=StartingSkills(job,grow,level);var floors=StartingSkills(job,grow,level);long spent=0;
   foreach(int id in SkillBranches.Ids(job)) {
    if(id==FixedSkillLevels.BasicAttack||id==FixedSkillLevels.Awakening(job,grow)||ExpertJobs.IsSkill(id))continue;
    var def=SkillBranches.Get(job,id,grow);if(def==null)continue;
    int floor=floors.GetValueOrDefault(id).Level,cap=SkillCatalog.Cap(def,level);if(cap<=floor)continue;
    skills[id]=(cap,skills.TryGetValue(id,out var old)?old.Slot:255);
    if(!def.UsesTp)for(int rank=floor+1;rank<=cap;rank++)spent+=AwakeningSp.Cost(quest,job,id,def,rank);
   }
   var root=new System.Text.Json.Nodes.JsonObject{["level"]=level,["job"]=job,["grow_type"]=(int)grow,["gm_sp"]=7,
    ["completed_quests"]=quest?new System.Text.Json.Nodes.JsonArray(6413u):new System.Text.Json.Nodes.JsonArray()};
   // 兩頁都學滿，另一頁不可受影響。
   WriteSkills(root,skills,spent,"skills","sp_spent");WriteSkills(root,skills,spent,"duel_skills","duel_sp_spent");
   var row=new CharRow(1,"selftest",0,"skill-reset-selftest",level,job,root.ToJsonString());
   var after=row with {StateJson=ResetState(row,duel)??"{}"};
   long total=PanelSp(after,SkillLevel(after,duel));
   if(GetSpSpent(after,duel)!=0||AvailableSp(after,duel)!=total||GetSpSpent(after,!duel)!=spent)
    throw new InvalidOperationException($"skill-reset-selftest FAIL job={job} grow={grow} level={level} quest={quest} duel={duel} spent={GetSpSpent(after,duel)} sp={AvailableSp(after,duel)}/{total}");
   cases++;
  }
  return $"skill-reset-selftest PASS cases={cases}";
 }
}
