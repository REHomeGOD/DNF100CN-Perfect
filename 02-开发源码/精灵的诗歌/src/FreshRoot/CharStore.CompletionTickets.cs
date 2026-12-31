using System;
using System.Linq;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 public (CharRow Row,long Remaining) CommitCompletionTicket(CharRow expected,int slot,long ticket,uint[] quests,int slotBit,byte? grow) {
  if(expected==null || slot<3 || quests==null || quests.Length==0 || LockedInBag(expected,slot) ||
     !CompletionTickets.Active.TryGetValue(ticket,out var rule) || expected.Level<rule.Level ||
     !CompletionTickets.JobAllowed(rule.Jobs,expected.Job) ||
     slotBit!=rule.SlotBit || !CompletionTickets.JobAllowed(ticket,expected.Job) ||
     NativeCouponsCN.Find(ticket) is {Page:0} coupon && !MatchesCoupon(expected,slot,ticket,coupon) ||
     !AllowedBagPosition(expected,ticket,slot)) return(null,0);
  // The store also serves the adventure shop. Recheck the exact native route
  // here so a different handler cannot spend a ticket on the wrong objective.
  if(rule.Stage==0) {
   if(grow.HasValue || !quests.SequenceEqual(rule.Quests))return(null,0);
  } else {
   byte current=GetGrowType(expected);
   var profile=AwakeningProfiles.Get(expected.Job,current&15,rule.Stage);
   if(profile==null || expected.Level<profile.MinLevel || (current>>4)+1!=rule.Stage ||
      grow!=((current&15)|(rule.Stage<<4)) ||
      !quests.SequenceEqual(AwakeningProfiles.TicketRoute(expected,profile)))return(null,0);
  }
  var inv=GetInventory(expected);
  int index=inv.FindIndex(i=>i.Slot==slot && i.ItemId==ticket && i.Count>0);
  if(index<0 || inv.Count(i=>i.Slot==slot)!=1 || rule.Single && inv[index].Count!=1) return(null,0);
  if(AdventureRules.Product(ticket) is {} product &&
     (inv[index].Count!=1 || !AdventureItemUsable(expected,slot,product)))return(null,0);
  var completed=GetCompletedQuests(expected);
  if(completed.Contains(quests[^1]) || (GetEquipSlotStat(expected)&slotBit)!=0)return(null,0);
  var root=JsonNode.Parse(expected.StateJson)!.AsObject();
  long remaining=inv[index].Count-1;
  if(remaining>0) inv[index]=(slot,ticket,remaining);
  else {
   inv.RemoveAt(index);
   if(!ClearBagPosition(root,expected,slot,false))return(null,0);
  }
  if(rule.Stage==3) {
   // A partially completed route may have already delivered the 12313 scroll.
   // Consume only that outstanding quest scroll and respect item protection.
   if(completed.Contains(EnlightenmentQuest) && !completed.Contains(6420u) &&
      inv.Any(i=>i.ItemId==EnlightenmentItem && i.Count>0)) {
    int scroll=AwakeningDialogue.ScrollSlot(expected);
    int pos=inv.FindIndex(i=>i.Slot==scroll && i.ItemId==EnlightenmentItem && i.Count==1);
    if(scroll<0 || pos<0 || !ClearBagPosition(root,expected,scroll,false))return(null,0);
    inv.RemoveAt(pos);
   }
   foreach(uint id in quests)(root["npc_quest_ready"] as JsonObject)?.Remove(id.ToString());
   if(!AwakeningSp.Enabled(expected))AwakeningSp.RepricePages(root,expected);
   root=JsonNode.Parse(WithCompletedQuests(root.ToJsonString(),completed.Concat(quests).Distinct().ToList())).AsObject();
   ApplyThirdAwakening(expected with {StateJson=root.ToJsonString()},root);
  } else if(grow.HasValue){
   byte old=GetGrowType(expected);
   if((old&15)!=(grow.Value&15) || (old>>4)+1!=(grow.Value>>4))return(null,0);
   GrantGrowthSkills(root,expected.Job,old,expected.Level,grow.Value,expected.Level);
   root["grow_type"]=grow.Value;
  }
  var complete=completed.Concat(quests).Distinct().ToList();
  var accepted=GetAcceptedQuests(expected).Except(complete).ToList();
  string state=WithCompletedQuests(WithAcceptedQuests(WithInventory(root.ToJsonString(),inv),accepted),complete);
  if(slotBit!=0)state=WithEquipSlotStat(state,GetEquipSlotStat(expected)|slotBit);
  if(MonthlyCashItem(ticket) && !MonthlyMachineCurrent(expected))return(null,0);
  // 最后一张在新背包中已经移除，提交前再按原槽期限确认，防止跨秒过期。
  if(VoucherDays(ticket)>0 &&
      VoucherExpired(ReadState(expected.StateJson).RootElement,slot,ticket,DateTimeOffset.UtcNow.ToUnixTimeSeconds()))return(null,0);
  // Different native item actions share this one consumption. Login
  // reconciliation has a separate path and must not count a second use.
  int newlyCompleted=complete.Except(completed).Count(id=>rule.Stage!=3 || id!=6413);
  return(CommitWithPassFact(expected,13,newlyCompleted,()=>CommitCharacterState(expected,state)),remaining);
 }
 public CharRow ReconcileCompletionTickets(CharRow expected) {
  // The grow stage alone does not prove that alternate story paths were played.
  // Both ticket use and a normal hand-in already store the actual quest IDs.
  var complete=GetCompletedQuests(expected);
  var slots=GetEquipSlotStat(expected);
  foreach(var chain in AwakeningProfiles.SlotChains)if(complete.Contains(chain[1])){
   slots |= QuestCatalog.EquipSlotBit(chain[1]);
  }
  var accepted=GetAcceptedQuests(expected).Except(complete).ToList();
  var skills=GetSkills(expected);SkillBranches.Grant(skills,GetGrowType(expected),expected.Level,expected.Job);
  if(AwakeningSp.Enabled(expected))
   ApplyAutomaticAwakening(skills,expected.Job,GetGrowType(expected),expected.Level);
  string state=WithSkillsAndSpSpent(WithCompletedQuests(WithAcceptedQuests(expected.StateJson,accepted),complete),skills,GetSpSpent(expected));
  if(slots!=GetEquipSlotStat(expected))state=WithEquipSlotStat(state,slots);
  return state==expected.StateJson?expected:CommitCharacterState(expected,state);
 }
}
