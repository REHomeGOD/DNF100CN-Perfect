using System;
using System.Linq;
using System.Collections.Generic;
namespace FreshRoot;
public sealed partial class CharStore {
 public CharRow ResetLearnedSkills(CharRow expected,bool duel=false) {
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
  return CommitCharacterState(expected,state);
 }
}
