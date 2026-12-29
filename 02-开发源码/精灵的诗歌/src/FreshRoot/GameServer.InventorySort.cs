using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class CharStore {
 private static bool MoveSortedAttributes(CharRow row,JsonObject root,IReadOnlyDictionary<int,int> mapping)
 {
  foreach(int target in mapping.Values)
   if(!mapping.ContainsKey(target)&&!ClearBagPosition(root,row,target,true))return false;
  foreach(string key in new[]{"unsealed","durability","equipment_craft","change_ability"})
  {
   if(root[key]==null)continue;
   if(root[key] is not JsonObject attrs)return false;
   var original=mapping.Keys.ToDictionary(slot=>slot,slot=>attrs[slot.ToString()]);
   foreach(int slot in mapping.Keys)attrs.Remove(slot.ToString());
   foreach(var pair in mapping)
    if(original[pair.Key]!=null)attrs[pair.Value.ToString()]=original[pair.Key];
  }
  return true;
 }

 public CharRow SortInventory(CharRow expected,uint category,uint order)
 {
  int first=category switch{1=>9,2=>65,3=>121,4=>177,9=>289,10=>233,_=>-1};
  if(expected==null||first<0||order!=0)return null;
  int last=category==9?360:Math.Min(first+31+GetExpansionExtraSlots(expected),first+55);
  var sortStarted=DateTimeOffset.UtcNow;
  var inv=GetInventory(expected);
  if(inv.Select(i=>i.Slot).Distinct().Count()!=inv.Count)return null;
  var root=JsonNode.Parse(expected.StateJson)!.AsObject();
  int[] positions=Enumerable.Range(first,last-first+1).Where(slot=>!LockedForCraft(root,slot)).ToArray();
  var movable=positions.ToHashSet();
  // Recover earlier grants that were put in locked expansion space only
  // when real free space exists. Never evict an accessible row.
  int end=category==9?last:first+55;
  // 装备整理时把旧发放错栏的真徽章移到空徽章格。与装备排序共用一次映射和提交，
  // 不挤占已有物品、不合并期限，不搬锁定物品或带打造数据的异常条目。
  var emblems=new Dictionary<int,int>();
  if(category==1)
  {
   var used=inv.Select(i=>i.Slot).ToHashSet();
   int dest=289;
   foreach(var i in inv.Where(i=>i.Slot is >=9 and <=64 && i.Count>0 &&
       MedalDaphne.Data.Value.Emblems.ContainsKey(i.ItemId)).OrderBy(i=>i.Slot))
   {
    if(LockedForCraft(root,i.Slot)||root["equipment_craft"]?[i.Slot.ToString()]!=null)continue;
    while(dest<=344&&(used.Contains(dest)||LockedForCraft(root,dest)))dest++;
    if(dest>344)break;
    emblems.Add(i.Slot,dest++);
   }
  }
  var selected=inv.Where(i=>!emblems.ContainsKey(i.Slot) && (movable.Contains(i.Slot)||
      (i.Slot>last&&i.Slot<=end&&!LockedForCraft(root,i.Slot))))
   .OrderBy(i=>i.Slot).Take(positions.Length)
   .OrderBy(i=>category==1?WornSlotForEquipment(i.ItemId):0)
   .ThenByDescending(i=>category==1?EquipmentMetadata.Level(i.ItemId):0)
   .ThenByDescending(i=>category==1?EquipmentMetadata.Rarity(i.ItemId):0)
   .ThenBy(i=>i.ItemId).ThenBy(i=>i.Slot).ToArray();
  var mapping=selected.Select((item,index)=>(item.Slot,To:positions[index])).ToDictionary(x=>x.Slot,x=>x.To);
  foreach(var move in emblems)mapping.Add(move.Key,move.Value);
  if(mapping.All(pair=>pair.Key==pair.Value))return expected;
  if(!MoveSortedAttributes(expected,root,mapping))return null;
  var next=inv.Select(i=>mapping.TryGetValue(i.Slot,out int slot)?(Slot:slot,i.ItemId,i.Count):i).ToList();
  var staged=root.ToJsonString();
  var written=WithInventory(staged,next);
  if(ReferenceEquals(written,staged))return null;
  string state=MoveAdventureTimes(expected,written,mapping);
  if(category==1 && !TryRemapSwitchBag(expected,state,mapping,out state))return null;
  if(CrossedBagExpiry(expected,sortStarted,next))return null;
  return CommitCharacterState(expected,state);
 }
 public CharRow SortTalismanInventory(CharRow expected,uint order){
  if(expected==null||order!=0)return null;
  var bag=GetTalismanItems(expected);var result=bag.Where(i=>i.Slot>=320||ParkedStone(i)).ToList();
  var held=result.Select(i=>i.Slot).ToHashSet();
  foreach(var (first,end) in new[]{(0,80),(80,320)}){
   int at=first;
   foreach(var item in bag.Where(i=>i.Slot>=first&&i.Slot<end&&!held.Contains(i.Slot)).OrderBy(i=>i.Item)){
    while(held.Contains(at))at++;
    if(at>=end)return null;
    result.Add(item with{Slot=at++});
   }
  }
  return CommitTalismanMove(expected,result,GetWornTalismans(expected));
 }
 public CharRow SortPersonalCargo(CharRow expected,uint order){
  if(expected==null||order!=0)return null;
  var items=GetPersonalCargo(expected).OrderBy(i=>i.ItemId).ThenBy(i=>i.Slot).ToArray();
  if(items.Length>GetCargoCapacity(expected)||items.Select(i=>i.Slot).Distinct().Count()!=items.Length)return null;
  var root=JsonNode.Parse(expected.StateJson).AsObject();
  root["personal_cargo_items"]=new JsonArray(items.Select((i,n)=>(JsonNode)new JsonArray(n,i.ItemId,i.Count)).ToArray());
  var mapping=items.Select((i,n)=>(From:131072+i.Slot,To:131072+n)).ToDictionary(i=>i.From,i=>i.To);
  if(!MoveSortedAttributes(expected,root,mapping))return null;
  return CommitCharacterState(expected,MoveAdventureTimes(expected,root.ToJsonString(),mapping));
 }

}
public sealed partial class GameServer {
 private static uint SortField(byte[] b,ref int at,byte tag){
  if(at>=b.Length||b[at++]!=tag)throw new InvalidDataException();uint v=0;
  for(int shift=0;shift<=28;shift+=7){if(at>=b.Length)throw new InvalidDataException();byte x=b[at++];if(shift==28&&x>15)throw new InvalidDataException();v|=(uint)(x&127)<<shift;if(x<128)return v;}throw new InvalidDataException();
 }
 private static byte[] SortAck(bool ok,uint list){var p=new List<byte>{8};uint v=list;while(v>=128){p.Add((byte)(v|128));v>>=7;}p.Add((byte)v);p.Add(16);p.Add(0);var b=new List<byte>{ok?(byte)1:(byte)0};if(!ok)Wire.PutU16(b,0);Wire.PutU32(b,(uint)p.Count);b.AddRange(p);return b.ToArray();}
 private async Task HandleSortInventoryAsync(Stream stream,GameSession s,byte[] body){
  uint list=0;CharRow row=null;
  try{
   if(body.Length<10||body.Length>22||BitConverter.ToUInt32(body,0)!=body.Length-4)throw new InvalidDataException();
   int at=4;list=SortField(body,ref at,16);uint category=SortField(body,ref at,24),order=SortField(body,ref at,32);
   if(at!=body.Length)throw new InvalidDataException();
   if (CurrentPlayer(s))
   {
    if (list==2 && PersonalCargoAvailable(s)) row=_store.SortPersonalCargo(s.Selected,order);
    else if (s.Phase=="Town")
     row=list==0?_store.SortInventory(s.Selected,category,order):list==46?_store.SortTalismanInventory(s.Selected,order):null;
   }
  }catch(InvalidDataException){}
  if(row==null){await SendAsync(stream,s,1,20,SortAck(false,list),"sort20-rejected");return;}
  ApplyTicketRow(s,row);
  if(list==46)await SendAsync(stream,s,0,13,TalismanInventory(row),"sort-talisman13");
  else if(list==2)await SendAsync(stream,s,0,13,Packets.PersonalCargo13(row),"sort-cargo13");
  else await SendAsync(stream,s,0,13,Packets.ItemMain13Town((uint)Math.Max(0,CharStore.GetGold(row)),CharStore.GetInventory(row),CharStore.GetExpansionExtraSlots(row),CharStore.GetUnsealed(row),CharStore.GetDurability(row)),"sort-main13");
  await SendAsync(stream,s,1,20,SortAck(true,list),"sort20");
 }
}
