using System;
using System.Linq;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 // Ozma entry cost: item 490021188 x1 (ozma.etc [ENTRY COST] / [RETRY ITEM]).
 // Generic item consume, modeled on SpendWisdomStones (CharStore.Revival.cs).
 // Returns the saved row, or null when the character lacks the item or the
 // save lost the optimistic-concurrency race.
 private static (int Slot,long ItemId,long Count)[] SpendableItemStacks(CharRow row,long itemId) {
  var inv=GetInventory(row);
  var root=JsonNode.Parse(row.StateJson)!.AsObject();
  return inv.Where(i=>i.ItemId==itemId && i.Count>0 && i.Slot is >=3 and <=ushort.MaxValue &&
      FindUniqueBagSlot(inv,i.Slot)>=0 && !LockedForCraft(root,i.Slot)).OrderBy(i=>i.Slot).ToArray();
 }

 public CharRow SpendItem(CharRow expected, long itemId, long count) {
  if(expected==null || itemId<=0 || count<=0) return null;
  var started=DateTimeOffset.UtcNow;
  var lines=new System.Collections.Generic.List<(uint Reason,int Slot,long TemplateId,long Count)>();
  foreach(var item in SpendableItemStacks(expected,itemId)) {
   long take=Math.Min(count,item.Count);
   lines.Add((0,item.Slot,itemId,take));
   count-=take;
   if(count==0) break;
  }
  if(count!=0) return null;
  var root=PrepareBagRemoval(expected,lines,out var remaining);
  if(root==null || WriteDebitedInventory(expected,root,remaining,started) is not {} state) return null;
  var after=expected with { StateJson=state };
  if(!GetInventory(after).OrderBy(i=>i.Slot).SequenceEqual(remaining.OrderBy(i=>i.Slot))) return null;
  return CommitCharacterState(expected,state);
 }
 // Ozma raid entry: daily entry +1 (cap 1/day, wiki). Returns the saved row,
 // or null when the save lost the race; granted=false means the daily entry
 // for this period is already used up.
 public CharRow RecordOzmaEntry(CharRow expected, DateTimeOffset now, out bool granted) {
  granted = false;
  if (expected == null) return null;
  string state = NormalizeDungeonCountsState(expected.StateJson, now, out var counts);
  if (counts.OzmaDaily >= OzmaRun.DailyEntryCap) return expected;
  var root = JsonNode.Parse(state)!.AsObject();
  root["ozma_daily"] = counts.OzmaDaily + 1;
  granted = true;
  return CommitCharacterState(expected, root.ToJsonString());
 }
 // Ozma full-raid clear: weekly clear +1 (cap 2/week, ozma.etc WEEKLY CLEAR
 // COUNT). Returns the saved row, or null when the save lost the race;
 // granted=false means the weekly clears for this period are used up.
 public CharRow RecordOzmaClear(CharRow expected, DateTimeOffset now, out bool granted) {
  granted = false;
  if (expected == null) return null;
  string state = NormalizeDungeonCountsState(expected.StateJson, now, out var counts);
  var root = JsonNode.Parse(state)!.AsObject();
  if (!PlanOzmaClear(root,counts)) return expected;
  var saved=CommitCharacterState(expected,root.ToJsonString());
  granted=saved!=null;
  return saved;
 }

 private static bool PlanOzmaClear(JsonObject root,DungeonCounts counts) {
  if (counts.OzmaWeekly >= OzmaRun.WeeklyClearCap) return false;
  root["ozma_weekly"] = counts.OzmaWeekly + 1;
  return true;
 }
}
