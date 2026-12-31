using System;using System.Linq;using System.Collections.Generic;using System.Text.Json.Nodes;
namespace FreshRoot;
// 同類物品分開不堆疊（2026-12-26 實證：背包典藏幣 490985050 分 68+10
// 兩疊、帳號倉庫一次性增幅器/+10 券多個變體 ID 圖示相同分開顯示）。
// 存入拖到空位時客戶端送顯式目標格，舊邏輯只在 target=65535 自動時
// 才找既有疊，顯式空位一律另開一疊；發放路徑偶爾也直接另開。
// 修法：存入/取出顯式空位改併入既有同 ID 疊（PlanPersonalCargo），
// 進城時把背包/個人倉庫/帳號倉庫既有同 ID 無屬性疊合併，總量不變。
// 裝備（category 9）、SeparateCopies 單件、帶逐格屬性（開封/耐久/
// 打造/異變/到期）的疊不合；共享石只合相同到期。
public sealed partial class CharStore {
 internal static List<(int Slot,long ItemId,long Count)> MergeStackRows(
     List<(int Slot,long ItemId,long Count)> items,
     Func<int,bool> attributed, Func<int,long,long> stoneEnd)
 {
  var result=new List<(int Slot,long ItemId,long Count)>();
  foreach(var group in items.GroupBy(i=>i.ItemId))
  {
   var rows=group.OrderBy(i=>i.Slot).ToList();
   bool stackable=rows.Count>1 && !SeparateCopies(group.Key) &&
       CategoryRange(group.Key).Start!=9;
   if(!stackable){result.AddRange(rows);continue;}
   // 帶屬性的疊原樣保留，只合無屬性的。
   result.AddRange(rows.Where(i=>attributed(i.Slot)));
   foreach(var part in rows.Where(i=>!attributed(i.Slot))
       .GroupBy(i=>SharedStone(group.Key)?stoneEnd(i.Slot,group.Key):0L))
   {
    long capacity=StackCapacity(group.Key);
    long remaining=part.Sum(i=>i.Count);
    foreach(var row in part.OrderBy(i=>i.Slot))
    {
     if(remaining<=0)break;
     long take=Math.Min(capacity,remaining);
     result.Add((row.Slot,group.Key,take));
     remaining-=take;
    }
   }
  }
  return result.OrderBy(i=>i.Slot).ToList();
 }
 private static bool SameRows(List<(int Slot,long ItemId,long Count)> a,
     List<(int Slot,long ItemId,long Count)> b)=>
  a.Count==b.Count && a.OrderBy(i=>i.Slot).SequenceEqual(b.OrderBy(i=>i.Slot));
 // 進城合併既有分開疊。無重複時不寫存檔、回原列。
 public CharRow NormalizeStacks(CharRow expected)
 {
  if(expected==null)return null;
  var row=expected;
  var root=JsonNode.Parse(row.StateJson)!.AsObject();
  bool Attributed(int key)=>new[]{"unsealed","durability","equipment_craft",
      "change_ability",AdventureExpiry}.Any(name=>
      root[name] is JsonObject attrs && attrs.ContainsKey(key.ToString()));
  var bag=GetInventory(row);
  var mergedBag=MergeStackRows(bag,slot=>Attributed(slot),
      (slot,item)=>StoneEnd(root,slot));
  var cargo=GetPersonalCargo(row);
  var mergedCargo=MergeStackRows(cargo,slot=>Attributed(131072+slot),
      (slot,item)=>StoneEnd(root,131072+slot));
  if(!SameRows(bag,mergedBag)||!SameRows(cargo,mergedCargo))
  {
   var next=JsonNode.Parse(WithInventory(row.StateJson,mergedBag))!.AsObject();
   next["personal_cargo_items"]=new JsonArray(mergedCargo
       .Select(i=>(JsonNode)new JsonArray(i.Slot,i.ItemId,i.Count)).ToArray());
   var saved=CommitCharacterState(row,next.ToJsonString());
   if(saved!=null)row=saved;
  }
  // 帳號倉庫同樣合併（屬性鍵帶 131072 偏移）。
  var snapshot=AccountCargoSnapshot(row.AccountId);
  if(snapshot["Items"] is JsonArray items && items.Count>1)
  {
   var rows=items.Select(n=>(n![0]!.GetValue<int>(),n[1]!.GetValue<long>(),
       n[2]!.GetValue<long>())).ToList();
   var attrs=snapshot["Attributes"] as JsonObject;
   bool CargoAttributed(int slot)=>attrs!=null && CargoAttributes.Any(name=>
       attrs[name] is JsonObject o && o.ContainsKey((131072+slot).ToString()));
   var merged=MergeStackRows(rows,CargoAttributed,(slot,item)=>0L);
   if(!SameRows(rows,merged))
   {
    var next=(JsonObject)snapshot.DeepClone();
    next["Items"]=new JsonArray(merged
        .Select(i=>(JsonNode)new JsonArray(i.Slot,i.ItemId,i.Count)).ToArray());
    var saved=CommitAccountCargoItems(row,row.StateJson,snapshot,next);
    if(saved!=null)row=saved;
   }
  }
  return row;
 }
 internal static string StackMergeSelfTest()
 {
  var checks=new List<(string Name,bool Ok)>();
  void Check(string name,bool ok)=>checks.Add((name,ok));
  // 典藏幣 68+10 合一疊，總量不變、保留首格。
  var coin=MergeStackRows(new(){(132,490985050,68),(133,490985050,10)},
      _=>false,(s,i)=>0);
  Check("coin-merge",coin.Count==1&&coin[0]==(132,490985050L,78L));
  // 帶屬性疊不合。
  var attr=MergeStackRows(new(){(10,3332,5),(11,3332,7)},
      slot=>slot==11,(s,i)=>0);
  Check("attributed-kept",attr.Count==2&&attr.Sum(i=>i.Count)==12);
  // 裝備不合。
  var gear=MergeStackRows(new(){(9,100270604,1),(10,100270604,1)},
      _=>false,(s,i)=>0);
  Check("gear-kept",gear.Count==2);
  // 超堆疊上限分疊保留總量。
  long cap=StackCapacity(2749134);
  var over=MergeStackRows(new(){(20,2749134,cap),(21,2749134,cap)},
      _=>false,(s,i)=>0);
  Check("capacity-split",over.Count==2&&over.Sum(i=>i.Count)==cap*2&&
      over.All(i=>i.Count<=cap));
  // 郵件/退拍整行分堆：2749134 上限 1000，兩疊 900 且其餘格全滿時
  // 退回 200 應分 100+100；空包退回 2500 應分三疊，總量不變。
  var mailRow=new CharRow(1,"selftest",0,"selftest",100,0,"{}");
  var full=new List<(int,long,long)>();
  for(int slot=3;slot<=8;++slot)full.Add((slot,2749134,1000));
  for(int slot=65;slot<=96;++slot)full.Add((slot,2749134,slot<=66?900:1000));
  long beforeTotal=full.Sum(i=>i.Item3);
  bool splitOk=PlaceReturnedItems(mailRow,full,2749134,200,out _)
      && full.Sum(i=>i.Item3)==beforeTotal+200 && full.All(i=>i.Item3<=1000)
      && full.Count(i=>i.Item2==2749134&&i.Item3==1000)>=2;
  Check("returned-split",splitOk);
  var empty=new List<(int,long,long)>();
  bool overOk=PlaceReturnedItems(mailRow,empty,2749134,2500,out _)
      && empty.Sum(i=>i.Item3)==2500 && empty.All(i=>i.Item3<=1000) && empty.Count==3;
  Check("returned-overcap",overOk);
  int failed=checks.Count(c=>!c.Ok);
  return $"stack-merge-selftest {(failed==0?"PASS":"FAIL")} "+
      string.Join(" ",checks.Select(c=>$"{c.Name}={(c.Ok?1:0)}"));
 }
}
