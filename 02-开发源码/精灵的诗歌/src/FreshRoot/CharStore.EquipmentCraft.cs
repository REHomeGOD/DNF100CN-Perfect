using CraftBag = System.Collections.Generic.List<(int Slot, long ItemId, long Count)>;
using System;using System.Linq;using System.Collections.Generic;using System.Text.Json;using System.Text.Json.Nodes;using System.IO.Compression;
namespace FreshRoot;
public static class EquipmentCraftCatalog {
 public sealed record Config(Dictionary<long,int[]> Books,Dictionary<long,int> Purify,Dictionary<long,int[]> Tickets,float[][] Rows,float[] Type,float[] Rarity,float[] Rarity100,float[] Cost,float[] Cost100,float[] Bonus);
 public static readonly Lazy<Config> Data=new(()=>{using var f=typeof(EquipmentCraftCatalog).Assembly.GetManifestResourceStream("FreshRoot.equipment-craft.json.gz")!;using var z=new GZipStream(f,CompressionMode.Decompress);var data=JsonSerializer.Deserialize<Config>(z)!;RestoredNativeStacks.AddAmplification(data.Tickets);return data;});
}
public sealed partial class CharStore {
 public sealed record CraftState(long Item,int Type=0,int Value=0,int Upgrade=0,uint Quality=0,string Myth="",string Gems="",uint[]? Emblems=null,uint EnchantCard=0,byte EnchantStage=0,
     byte Forge=0,bool NoDisassembly=false,bool NoEpicExchange=false,long GrowthUntil=0,
     [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
     bool NoSynthesis=false,
     [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
     int MythBoxSource=0,
     bool PurifiedSoul=false,
     [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
     int Reinforce11=0,
     [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
     int Reinforce12=0,
     [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
     byte PrivilegeLease=0,
     [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
     bool Inherited=false,
     [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
     bool BoundByWear=false,
     [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
     FusionPart? Fusion=null,
     [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
     uint TitleEnchant=0);

 public sealed record FusionPart(uint Item, CraftState? Source, int? Durability, string? Unsealed, string Options);
 public static Dictionary<int,CraftState> GetCraftState(CharRow row){if(row==null)return new();return JsonNode.Parse(row.StateJson)?["equipment_craft"]?.Deserialize<Dictionary<int,CraftState>>()??new();}
 private static string WithCraftState(string state,Dictionary<int,CraftState> values){var root=JsonNode.Parse(state)!.AsObject();root["equipment_craft"]=JsonSerializer.SerializeToNode(values);return root.ToJsonString();}
 private static string ForgetMissingCraft(string state,List<(int Slot,long ItemId,long Count)> inv){var row=new CharRow(0,"",0,"",1,0,state);var all=GetCraftState(row);foreach(var key in all.Keys.Where(k=>k<65536&&!inv.Any(i=>i.Slot==k&&i.ItemId==all[k].Item)).ToArray())all.Remove(key);return WithCraftState(state,all);}
 private static string MoveCraftRecords(string state,int src,int dst,bool swap){var row=new CharRow(0,"",0,"",1,0,state);var all=GetCraftState(row);all.TryGetValue(src,out var a);all.TryGetValue(dst,out var b);all.Remove(src);all.Remove(dst);if(a!=null)all[dst]=a;if(swap&&b!=null)all[src]=b;state=WithCraftState(state,all);var ca=GetChangeAbility(row);ca.TryGetValue(src,out var caA);ca.TryGetValue(dst,out var caB);if(caA!=null||caB!=null){state=WithoutChangeAbility(WithoutChangeAbility(state,src),dst);if(caA!=null)state=WithChangeAbility(state,dst,caA.Item,caA.Packed);if(swap&&caB!=null)state=WithChangeAbility(state,src,caB.Item,caB.Packed);}return state;}
 private static bool ConsumeCraft(List<(int Slot,long ItemId,long Count)> inv,int slot,long item,int count){int at=inv.FindIndex(i=>i.Slot==slot&&i.ItemId==item&&i.Count>=count);if(at<0)return false;var old=inv[at];inv.RemoveAt(at);if(old.Count>count)inv.Add((old.Slot,item,old.Count-count));return true;}
 public sealed record CraftOutcome(CharRow Row,int BookSlot,long Remaining,int TargetSlot,CraftState State,byte Previous=0,byte Result=0,List<(ushort Slot,uint Item,uint Count)> Returns=null);

 private static bool CraftBagRow(CharRow row, JsonObject root, CraftBag inv, int slot, long item)
 {
  if (slot < 3 || item <= 0 || LockedForCraft(root,slot)) return false;
  int index = FindUniqueBagSlot(inv,slot);
  if (index < 0 || inv[index].ItemId != item || inv[index].Count <= 0) return false;
  if (AllowedBagPosition(row,item,slot)) return true;
  // An older save may still have a crystal in its original consumables tab.
  return item == 3242 && (slot is >= 3 and <= 8 || slot >= 65 && slot <= 96+GetExpansionExtraSlots(row));
 }

 // Keep other items' metadata intact. On destruction remove only the actual
 // bag or worn instance, including pre-migration durability and seal records.
 private CharRow SaveUpgrade(CharRow row, JsonObject root, CraftBag inv, DateTimeOffset started, int key,
     CraftState next, bool destroyed = false, int cost = 0, bool creditTitle = false, int passType = -1, bool pieces = false)
 {
  var equipment = GetEquipment(row).ToList();
  var before = GetInventory(row);
  foreach (var old in before)
   if (!inv.Any(i => i.Slot == old.Slot && i.ItemId == old.ItemId) &&
       !ClearBagPosition(root,row,old.Slot,false)) return null;
  if (destroyed)
  {
   if (key >= 65536)
   {
    int slot = key-65536;
    if (equipment.RemoveAll(e => e.EquipSlot == slot && e.ItemId == next.Item) != 1) return null;
    if (!before.Any(i => i.Slot == slot))
     foreach (string name in new[]{"unsealed","durability"})
      if (root[name] is JsonObject map) map.Remove(slot.ToString());
    if (!ClearBagPosition(root,row,key,false)) return null;
   }
   else if (inv.Any(i => i.Slot == key)) return null;
  }
  else
  {
   if ((root["equipment_craft"] ??= new JsonObject()) is not JsonObject records) return null;
   if (records[key.ToString()] is JsonObject existing)
   {
    existing[nameof(CraftState.Type)] = next.Type;
    existing[nameof(CraftState.Upgrade)] = next.Upgrade;
    if(next.Forge!=0 || existing.ContainsKey(nameof(CraftState.Forge)))
        existing[nameof(CraftState.Forge)]=next.Forge;
    if(next.Value!=0 || existing.ContainsKey(nameof(CraftState.Value)))
        existing[nameof(CraftState.Value)]=next.Value;
    if(next.Reinforce11!=0 || existing.ContainsKey(nameof(CraftState.Reinforce11)))
        existing[nameof(CraftState.Reinforce11)]=next.Reinforce11;
    if(next.Reinforce12!=0 || existing.ContainsKey(nameof(CraftState.Reinforce12)))
        existing[nameof(CraftState.Reinforce12)]=next.Reinforce12;
   }
   else records[key.ToString()] = JsonSerializer.SerializeToNode(next);
   if (creditTitle) TitleBook.Advance(row,root,6590);
  }
  int gold = GetGold(row);
  if (cost < 0 || cost > gold) return null;
  string state = root.ToJsonString();
  if (destroyed && key >= 65536) state = WithEquipment(state,equipment);
  if (cost > 0) state = WithGold(state,gold-cost);
  state = WriteReceivedItems(row,state,inv);
  // A matching reread alone cannot detect an expired voucher given a fresh stamp.
  if (state == null || CrossedBagExpiry(row,started,inv)) return null;
  var planned = row with { StateJson = state };
  var saved = GetCraftState(planned).GetValueOrDefault(key);
  if (GetGold(planned) != gold-cost ||
      !GetEquipment(planned).OrderBy(i=>i.EquipSlot).SequenceEqual(equipment.OrderBy(i=>i.EquipSlot)) ||
      (destroyed ? saved != null : saved == null || saved.Item != next.Item ||
       saved.Type != next.Type || saved.Upgrade != next.Upgrade || saved.Forge!=next.Forge || saved.Value!=next.Value ||
       saved.Reinforce11!=next.Reinforce11 || saved.Reinforce12!=next.Reinforce12)) return null;
  return CommitWithPassFact(row,passType,1,()=>destroyed && pieces ? CommitBrokenEpic(row,state,next.Item) : CommitCharacterState(row,state));
 }

 private static bool LegacyGoldBook(long item) => item is 490020776 or 490022048 or 490025095 or 490026186 or 490710306 or
     490016585 or 490022723 or 490022946 or 490710879;
 internal static bool GoldAmplificationBook(long item) => LegacyGoldBook(item) || item is 10319311 or 490020111 or 490710361;

 public CraftOutcome UseAmplifyBook(CharRow expected,byte action,int targetSlot,uint targetItem,int bookSlot,uint bookItem,byte choice)
 {
  var cfg=EquipmentCraftCatalog.Data.Value;
  if(expected==null || action>2 || !WeaponCraftCN.AllowAmp(expected,targetItem))return null;
  // Only [random invest upgrade option] books may use the extended request.
  // Keep the pre-existing short requests restricted to their original items.
  bool goldBook=GoldAmplificationBook(bookItem);
  if(action==2 ? !goldBook : goldBook && !LegacyGoldBook(bookItem))return null;
  if(bookItem==10319311 && !MonthlyMachineCurrent(expected))return null;
  int[] rule;
  if(goldBook)rule=new int[]{action,5,1,99};
  else if(!cfg.Books.TryGetValue(bookItem,out rule) || action!=rule[0])return null;
  var root=JsonNode.Parse(expected.StateJson)!.AsObject();
  var started=DateTimeOffset.UtcNow;
  var inv=GetInventory(expected);
  if(targetSlot==bookSlot || !CraftBagRow(expected,root,inv,targetSlot,targetItem) ||
     !CraftBagRow(expected,root,inv,bookSlot,bookItem) ||
     !inv.Any(i=>i.Slot==targetSlot && i.Count==1) || EquipmentMetadata.Level(targetItem)<55 ||
     EquipmentMetadata.Rarity(targetItem)<2 || WornSlotForEquipment(targetItem) is <11 or 17 or >23)return null;
  var old=GetCraftState(expected).GetValueOrDefault(targetSlot)??new CraftState(targetItem);
  if(old.Item!=targetItem || old.GrowthUntil!=0 || old.Upgrade<0 ||
     action==0&&(old.Type!=0||(!goldBook&&old.Upgrade!=0)) ||
     action==1&&(old.Type is <1 or >4 || old.Upgrade<0 || old.Upgrade>rule[3]) ||
     action==2&&(old.Type is <0 or >4 || old.Upgrade>rule[3]))return null;
  int type=rule[1]==5?choice:rule[1]==6?System.Security.Cryptography.RandomNumberGenerator.GetInt32(1,5):rule[1];
  if(type is <1 or >4 || type==old.Type || rule[1] is >=1 and <=4 && choice!=0 && choice!=type)return null;
  if(rule[2]<=0 || !ConsumeCraft(inv,bookSlot,bookItem,rule[2]))return null;
  var next=old with{Type=type};
  if(goldBook)
  {
   int draw=System.Security.Cryptography.RandomNumberGenerator.GetInt32(100);
   // [amplification random value] is defined per item, even for identical names.
   int grade=bookItem switch
   {
    490710306 or 490022946 => draw switch{<45=>9,<90=>10,<98=>11,_=>12},
    10319311 or 490020111 or 490016585 => draw switch{<50=>3,<80=>4,<95=>5,_=>6},
    _ => draw switch{<40=>3,<70=>4,<90=>5,_=>6}
   };
   next=next with{Upgrade=grade};
  }
  var row=SaveUpgrade(expected,root,inv,started,targetSlot,next);
  return row==null?null:new(row,bookSlot,inv.Where(i=>i.Slot==bookSlot).Sum(i=>i.Count),targetSlot,next);
 }

 public CraftOutcome PurifyEquipment(CharRow expected,int targetSlot,uint targetItem,int materialSlot)
 {
  if(expected==null || targetSlot==materialSlot)return null;
  var started=DateTimeOffset.UtcNow;
  var inv=GetInventory(expected);
  var root=JsonNode.Parse(expected.StateJson)!.AsObject();
  var material=inv.FirstOrDefault(i=>i.Slot==materialSlot);
  if(!CraftBagRow(expected,root,inv,targetSlot,targetItem) || !CraftBagRow(expected,root,inv,materialSlot,material.ItemId) ||
     !inv.Any(i=>i.Slot==targetSlot && i.Count==1))return null;
  var old=GetCraftState(expected).GetValueOrDefault(targetSlot);
  if(old==null || old.Item!=targetItem || old.Type is <129 or >132 || old.GrowthUntil!=0)return null;
  bool remove=material.ItemId==490710301 || AuraRemovalScroll(material.ItemId);
  if(material.ItemId is 490710300 or 490710301 or 490025100 or 490025101 &&
     (EquipmentMetadata.Level(targetItem)<55 || EquipmentMetadata.Rarity(targetItem)<2))return null;
  int count=1;
  if((!remove && !EquipmentCraftCatalog.Data.Value.Purify.TryGetValue(material.ItemId,out count)) ||
     count<=0 || !ConsumeCraft(inv,materialSlot,material.ItemId,count))return null;
  // The removal scroll destroys the aura. A purifying book exposes its underlying type.
  var next=remove ? old with{Type=0,Value=0} : old with{Type=old.Type&127};
  var row=SaveUpgrade(expected,root,inv,started,targetSlot,next);
  return row==null?null:new(row,materialSlot,inv.Where(i=>i.Slot==materialSlot).Sum(i=>i.Count),targetSlot,next);
 }

 private static float rarityWeight(int rarity)=>rarity switch{2=>1f,3=>1.2f,4 or 7=>1.5f,5=>1f,6=>1.3f,_=>0f};


 // The fixed-target ticket is itself the material. Opening a selector does
 // not consume a copy, and this path never applies a normal upgrade penalty.
 internal CraftOutcome ReinforceWithTicket(CharRow expected, byte list, int targetSlot, uint targetItem, int ticketSlot)
 {
  if (expected == null || list is not (0 or 3) || ticketSlot < 3 ||
      !WeaponCraftCN.AllowUpgrade(expected,targetItem)) return null;
  var root=JsonNode.Parse(expected.StateJson)!.AsObject();
  var started=DateTimeOffset.UtcNow;
  var inv=GetInventory(expected);
  var source=inv.FirstOrDefault(i=>i.Slot==ticketSlot);
  if (source.ItemId==490710148 && !MonthlyMachineCurrent(expected) ||
      !ReinforcementTickets.Active.TryGetValue(source.ItemId,out var ticket) ||
      !CraftBagRow(expected,root,inv,ticketSlot,source.ItemId)) return null;

  int slot=EquipmentMetadata.WornSlot(targetItem);
  if (slot is <11 or 17 or >23 || EquipmentMetadata.Level(targetItem) is <1 or >100 ||
      RestoredNativeStacks.Craft(source.ItemId) is {} restored && EquipmentMetadata.Level(targetItem)<restored.Low ||
      EquipmentMetadata.Rarity(targetItem) is <0 or >7) return null;
  int key=targetSlot;
  if (list==3)
  {
   if (slot!=InternalSlotForActorSlot(targetSlot) || ActorSlotForEquipSlot(slot)!=targetSlot) return null;
   key=65536+slot;
   var worn=GetEquipment(expected).Where(i=>i.EquipSlot==slot).ToList();
   if (worn.Count!=1 || worn[0].ItemId!=targetItem || LockedForCraft(root,key)) return null;
  }
  else if (targetSlot==ticketSlot || !CraftBagRow(expected,root,inv,targetSlot,targetItem) ||
     !inv.Any(i=>i.Slot==targetSlot && i.Count==1)) return null;
  var old=GetCraftState(expected).GetValueOrDefault(key)??new CraftState(targetItem);
  if (old.Item!=targetItem || old.Type!=0 || old.Upgrade<0 || old.Upgrade>=ticket.Target ||
      old.GrowthUntil!=0 || !ConsumeCraft(inv,ticketSlot,source.ItemId,1)) return null;

  bool success=ticket.Chance==100 || System.Security.Cryptography.RandomNumberGenerator.GetInt32(100)<ticket.Chance;
  // Fixed tickets use their own chance. Failed tickets neither use nor
  // add compensation. Success clears only the steps reached by the ticket.
  var next=success ? old with {Upgrade=ticket.Target,
      Reinforce11=ticket.Target>=11?0:old.Reinforce11,
      Reinforce12=ticket.Target>=12?0:old.Reinforce12} : old;
  var saved=SaveUpgrade(expected,root,inv,started,key,next);
  if (saved==null) return null;
  return new(saved,ticketSlot,source.Count-1,targetSlot,next,(byte)old.Upgrade,success?(byte)0:(byte)1,new());
 }

 // These portable items waive crystal and gold costs only. The selected
 // equipment still uses the ordinary amplification failure and return table.
 internal static bool PortableAmplifier(long item) => Amplifier100.Get(item).Available;

 internal static string AmplifierRejection(CharRow row,byte list,int targetSlot,uint item,int materialSlot,long source,int protection)
 {
  const string generic="请重新放入装备和增幅器，并确认背包有空位";
  var limit=Amplifier100.Get(source);
  if(!limit.Available || list is not (0 or 3))return generic;
  var root=JsonNode.Parse(row.StateJson)!.AsObject();
  var inv=GetInventory(row);
  if(!CraftBagRow(row,root,inv,materialSlot,source))return "增幅器已锁定、过期或位置发生变化";
  int part=WornSlotForEquipment(item);
  if(part is <11 or 17 or >24)return "请选择可以增幅的装备";
  int key=list==3?65536+part:targetSlot;
  if(list==3 ? (ActorSlotForEquipSlot(part)!=targetSlot ||
      !GetEquipment(row).Any(e=>e.EquipSlot==part && e.ItemId==item))
      : !inv.Any(e=>e.Slot==targetSlot && e.ItemId==item && e.Count==1))return generic;
  if(LockedForCraft(root,key))return "请先解除装备锁定";
  int level=EquipmentMetadata.Level(item);
  if(level<1 || !WeaponCraftCN.AllowAmp(row,item) || PcRoomRental.IsRental(item))
      return "该装备或当前角色不满足增幅条件";
  if(level<limit.Low || level>limit.High)
      return $"这件装备是 Lv{level}，此增幅器适用装备 Lv{limit.Low} 至 Lv{limit.High}";
  var state=GetCraftState(row).GetValueOrDefault(key);
  if(state==null || state.Item!=item || state.Type==0)return "请先给这件装备赋予异次元属性";
  if(state.Type is >=129 and <=132)return "请先净化装备的异界气息";
  if(state.Type is <1 or >4 || state.GrowthUntil!=0)return "当前装备状态不支持增幅";
  if(!limit.Accepts(level,state.Upgrade))
      return $"装备当前 +{state.Upgrade}，此增幅器适用于 +{limit.From} 至 +{limit.Through}";
  return protection>=0?"请检查保护券及其适用的增幅阶段":generic;
 }

 public CraftOutcome AmplifyEquipment(CharRow expected,byte method,byte list,int targetSlot,uint targetItem,int materialSlot,int protectionSlot=-1)
 {
  if(expected==null || method!=1 || list is not (0 or 3) || materialSlot < -1 ||
     !WeaponCraftCN.AllowAmp(expected,targetItem))return null;
  var root=JsonNode.Parse(expected.StateJson)!.AsObject();
  var started=DateTimeOffset.UtcNow;
  var inv=GetInventory(expected);
  int slot=WornSlotForEquipment(targetItem);
  if(slot is <11 or 17 or >24)return null;
  int key=targetSlot;
  if(list==3)
  {
   if(slot!=InternalSlotForActorSlot(targetSlot) || ActorSlotForEquipSlot(slot)!=targetSlot)return null;
   var worn=GetEquipment(expected).Where(i=>i.EquipSlot==slot).ToList();
   key=65536+slot;
   if(worn.Count!=1 || worn[0].ItemId!=targetItem || LockedForCraft(root,key))return null;
  }
  else if(!CraftBagRow(expected,root,inv,targetSlot,targetItem) ||
          !inv.Any(i=>i.Slot==targetSlot && i.Count==1))return null;
  var old=GetCraftState(expected).GetValueOrDefault(key);
  if(old==null || old.Item!=targetItem || old.Type is <1 or >4 ||
     old.Upgrade is <0 or >=31 || old.GrowthUntil!=0)return null;
  var cfg=EquipmentCraftCatalog.Data.Value;
  var material=inv.FirstOrDefault(i=>i.Slot==materialSlot);
  if(materialSlot>=0 && (materialSlot==key || !CraftBagRow(expected,root,inv,materialSlot,material.ItemId)))return null;
  int nextLevel=old.Upgrade, gold=0, rarity=EquipmentMetadata.Rarity(targetItem), level=EquipmentMetadata.Level(targetItem);
  byte result=0;
  bool destroyed=false;
  var returns=new List<(ushort Slot,uint Item,uint Count)>();
  // The monthly +7 coupon has no separate itemlevel tag in the STK.
  // Its Chinese description explicitly restricts it to level 55-100.
  if(material.ItemId is 490710151 or 490710152 &&
      (level is <55 or >100 || !MonthlyMachineCurrent(expected)))return null;
  bool ticketUse=cfg.Tickets.TryGetValue(material.ItemId,out var ticket);
  // Amplification guards only protect a destructive amplification.
  // An unsuccessful level ticket can never consume a guard.
  long guard=protectionSlot<0 ? 0 : inv.FirstOrDefault(i=>i.Slot==protectionSlot).ItemId;
  if(protectionSlot < -1 || protectionSlot>=0 && (ticketUse || old.Upgrade<10 ||
     protectionSlot==materialSlot || protectionSlot==key ||
     guard is not (490022047 or 490711038 or 490025097 or 490025676 or 490020787 or 490710316) ||
     !CraftBagRow(expected,root,inv,protectionSlot,guard)))return null;
  if(ticketUse)
  {
   if(level<ticket[2] || level>ticket[3] || ticket[0]<=old.Upgrade ||
      !ConsumeCraft(inv,materialSlot,material.ItemId,1))return null;
   if(System.Security.Cryptography.RandomNumberGenerator.GetInt32(100)<ticket[1])nextLevel=ticket[0];
   else result=1;
  }
  else
  {
   var rule=cfg.Rows[old.Upgrade];
   if(PortableAmplifier(material.ItemId))
   {
    var limits=Amplifier100.Get(material.ItemId);
    if((MondayCashItem(material.ItemId) && !WeeklyMachineCurrent(expected)) ||
       (MonthlyCashItem(material.ItemId) && !MonthlyMachineCurrent(expected)))return null;
    if(materialSlot<3 || !limits.Accepts(level,old.Upgrade) || rarity is <0 or >=8 ||
       PcRoomRental.IsRental(targetItem) || !ConsumeCraft(inv,materialSlot,material.ItemId,1))return null;
   }
   else
   {
    int actor=ActorSlotForEquipSlot(slot);
    int typeIndex=slot==24?0:actor-(actor>24?13:12);
    bool high=level>=96;
    // Accessories and special gear can have a PVF grade but no durability.
    int costIndex=high?level-96:(RepairCatalog.Rule((int)targetItem)?.Grade??WeaponCraftCN.UpgradeGrade(targetItem));
    var costs=high?cfg.Cost100:cfg.Cost;
    if(costIndex<0 || costIndex>=costs.Length || typeIndex<0 ||
       typeIndex>=cfg.Type.Length || rarity is <0 or >=8)return null;
    int Round(float f)=>(int)(f+0.5f);
    gold=Round(costs[costIndex]*cfg.Type[typeIndex]);
    gold=Round(gold*(high?cfg.Rarity100:cfg.Rarity)[rarity]);
    if(gold<0 || GetGold(expected)<gold)return null;

    long stone=(long)rule[14];
    int left=(int)rule[15];
    if(left<=0 || stone!=3242 || materialSlot>=0 && material.ItemId!=stone)return null;
    foreach(var m in inv.Where(i=>i.ItemId==stone).OrderBy(i=>i.Slot==materialSlot?0:1).ThenBy(i=>i.Slot).ToArray())
    {
     if(!CraftBagRow(expected,root,inv,m.Slot,stone))continue;
     int n=(int)Math.Min(left,m.Count);
     if(!ConsumeCraft(inv,m.Slot,stone,n))return null;
     left-=n;
     if(left==0)break;
    }
    if(left!=0)return null;
   }

   bool weapon=slot==11;
   int failure=(int)rule[weapon?8:9], penalty=(int)rule[weapon?10:12], loss=(int)rule[weapon?11:13];
   // Reserve the actual failure return before drawing. Only the amplification
   // table's 3244 belongs here. 3243 is the ordinary reinforcement reward.
   var lost=new CraftBag(inv);
   int above=Math.Max(0,old.Upgrade+1-10);
   int quantity=(int)(above*above*rarityWeight(rarity));
   if(protectionSlot>=0 && penalty!=3)return null;
   if(protectionSlot<0 && penalty==3 && quantity>0)
   {
    if(!PlaceInBag(expected,lost,3244,quantity,out var place))return null;
    returns.Add(((ushort)place.Slot,3244,(uint)quantity));
   }
   failure=MonthlyCraftFailure(expected,true,failure);
   if(System.Security.Cryptography.RandomNumberGenerator.GetInt32(100000)>=failure)nextLevel++;
   else
   {
    if(protectionSlot>=0)
    {
     if(!ConsumeCraft(inv,protectionSlot,guard,1))return null;
     penalty=2;
     loss=old.Upgrade;
    }
    destroyed=penalty==3;
    nextLevel=destroyed?0:penalty==2?Math.Max(0,old.Upgrade-loss):old.Upgrade;
    result=destroyed?(byte)3:penalty==2?(byte)2:(byte)1;
   }
   if(destroyed)
   {
    inv=lost;
    if(list==0 && inv.RemoveAll(i=>i.Slot==targetSlot && i.ItemId==targetItem)!=1)return null;
   }
   else returns.Clear();
  }
  var next=old with{Upgrade=nextLevel};
  bool credit=!ticketUse && result==0 && nextLevel>=10 && nextLevel>old.Upgrade && rarity is 2 or 3 or 4 or 6 or 7;
  var saved=SaveUpgrade(expected,root,inv,started,key,next,destroyed,gold,credit,passType:ticketUse ? -1 : 38,pieces:true);
  if(saved==null)return null;
  long remaining=inv.Where(i=>i.Slot==materialSlot && i.ItemId==material.ItemId).Sum(i=>i.Count);
  return new(saved,materialSlot,remaining,targetSlot,next,(byte)old.Upgrade,result,returns);
 }
}
