using System;using System.Linq;using System.IO;using System.Collections.Generic;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 // The medal lives at 32 in both the actor row and the worn store. It is not a
 // regular forge/repair target, so keep the mapping local to outgoing packets.
 private static int WornPacketSlot(int actorSlot) => actorSlot==32 ? 32 : CharStore.InternalSlotForActorSlot(actorSlot);
 private byte[] ProjectCraftPacket(GameSession s,byte cls,ushort op,byte[] body){
  if(cls!=0||s.Selected==null||op is not (13 or 14 or 916)||body.Length<3)return body;
  int start,count;byte list=body[0];if(op==13&&list==0&&body.Length>=5){start=5;count=BitConverter.ToUInt16(body,3);}else if(op==13&&list==2&&body.Length>=6){start=5;count=BitConverter.ToUInt16(body,3);}else if(list is 0 or 3){start=3;count=BitConverter.ToUInt16(body,1);}else return body;
  if(op==14&&list==0&&count==1&&body.Length==156&&MedalDaphne.Dedicated(BitConverter.ToUInt32(body,5))){var snapshot=MedalInventory(s.Selected);int sl=BitConverter.ToUInt16(body,3);int n=BitConverter.ToUInt16(snapshot,1);for(int i=0;i<n;i++)if(BitConverter.ToUInt16(snapshot,3+153*i)==sl){var update=new List<byte>{38,1,0};update.AddRange(snapshot.AsSpan(3+153*i,153).ToArray());return update.ToArray();}}
  if(body.Length!=start+153*count+(op==13&&list==2?1:0))return body;
  var states=CharStore.GetCraftState(s.Selected);
  if(list==3 && op is (13 or 14)) ProjectJewelForge03(s,states);
  var abilities=CharStore.GetChangeAbility(s.Selected);
  if(states.Count==0&&abilities.Count==0)return body;
  var copy=(byte[])body.Clone();
  for(int i=0;i<count;i++)
  {
   int at=start+i*153;
   int slot=BitConverter.ToUInt16(copy,at);
   if(list==3 && WornPacketSlot(slot)<0)continue; // Pet data and talismans have their own row encoders.
   int key=list==3?65536+WornPacketSlot(slot):list==2?131072+slot:slot;
   Packets.ApplyCraftAttributes(copy,at,key,states,abilities);
  }
  return copy;
 }
 private async Task SendCraftChangesAsync(Stream stream,GameSession s,CharRow before,int refreshSlot=-1){
  // Use a single pair of character snapshots for this update, even across sends.
  var after=s.Selected;
  var old=CharStore.GetInventory(before).ToDictionary(i=>i.Slot);
  var next=CharStore.GetInventory(after).ToDictionary(i=>i.Slot);
  var priorCraft=CharStore.GetCraftState(before);
  var currentCraft=CharStore.GetCraftState(after);
  var seals=CharStore.GetUnsealed(after);
  var wear=CharStore.GetDurability(after);
  foreach(int slot in old.Keys.Union(next.Keys).OrderBy(i=>i)){
   var a=old.GetValueOrDefault(slot);
   var b=next.GetValueOrDefault(slot);
   if(a==b && slot!=refreshSlot && priorCraft.GetValueOrDefault(slot)==currentCraft.GetValueOrDefault(slot))continue;
   await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,b.ItemId>0?b.ItemId:uint.MaxValue,b.Count,seals,wear),"craft-item14-delta");
  }
 }
 // C205 mode 2 appends a DWORD byte count and the displayed equipment name.
 // Identity and eligibility come from the character's slots, never from that label.
 private static bool ValidAmplifyBookBody(byte[] body)
 {
  if(body.Length<14)return false;
  if(body[0]<=1)return body.Length==14;
  return body[0]==2 && body.Length>=18 &&
         BitConverter.ToUInt32(body,14)==(uint)(body.Length-18) &&
         Array.IndexOf(body,(byte)0,18)<0;
 }

 private async Task HandleAmplifyBookAsync(Stream stream,GameSession s,byte[] body)
 {
  if(!CurrentPlayer(s)||s.Phase!="Town"||!ValidAmplifyBookBody(body)||
     !SupplySlotAvailable(s,BitConverter.ToUInt16(body,7)))
  {
   await SendAsync(stream,s,1,205,Packets.Fail(20),"amplify-book-invalid205");
   return;
  }
  var before=s.Selected;
  byte action=body[0];
  ushort target=BitConverter.ToUInt16(body,1),book=BitConverter.ToUInt16(body,7);
  var result=_store.UseAmplifyBook(before,action,target,BitConverter.ToUInt32(body,3),
      book,BitConverter.ToUInt32(body,9),body[13]);
  if(result==null)
  {
   await SendAsync(stream,s,1,205,Packets.Fail(20),"amplify-book-denied205");
   return;
  }
  ApplyTicketRow(s,result.Row);
  var ack=new List<byte>{1,action};
  Wire.PutU16(ack,book);
  Wire.PutU32(ack,(uint)result.Remaining);
  Wire.PutU16(ack,target);
  ack.Add((byte)result.State.Type);
  Wire.PutU16(ack,(ushort)result.State.Value);
  if(action==2)ack.Add((byte)result.State.Upgrade);
  await SendAsync(stream,s,1,205,ack.ToArray(),"amplify-book-done205");
  await SendCraftChangesAsync(stream,s,before);
 }
 private async Task HandlePurifyAsync(Stream stream,GameSession s,byte[] body){
  if(!CurrentPlayer(s)||s.Phase!="Town"||body.Length!=12){await SendAsync(stream,s,1,204,Packets.Fail(20),"purify-invalid204");return;}
  var before=s.Selected;ushort target=BitConverter.ToUInt16(body,0),material=BitConverter.ToUInt16(body,6);uint id=BitConverter.ToUInt32(body,2),materialId=BitConverter.ToUInt32(body,8);
  if(!SupplySlotAvailable(s,material) ||
     (materialId is 490710300 or 490710301 && !PortableCooldownReady(s,materialId)) ||
     !CharStore.GetInventory(s.Selected).Any(i=>i.Slot==material&&i.ItemId==materialId)){await SendAsync(stream,s,1,204,Packets.Fail(20),"purify-material204");return;}
  var result=_store.PurifyEquipment(s.Selected,target,id,material);if(result==null){await SendAsync(stream,s,1,204,Packets.Fail(20),"purify-denied204");return;}
  ApplyTicketRow(s,result.Row);
  if(materialId is 490710300 or 490710301)
      s.PotionReadyAt[checked(-(int)materialId)]=Environment.TickCount64+1000;
  var ack=new List<byte>{1};Wire.PutU16(ack,material);Wire.PutU32(ack,(uint)result.Remaining);Wire.PutU16(ack,target);ack.Add((byte)result.State.Type);Wire.PutU16(ack,(ushort)result.State.Value);await SendAsync(stream,s,1,204,ack.ToArray(),"purify-done204");await SendCraftChangesAsync(stream,s,before);
 }
    // 恢复的旧强化、锻造、增幅券沿用原件的角色、地点和冷却条件。
 private bool CanConfirmCraftSupply(GameSession s,long item) =>
     RestoredNativeStacks.Craft(item) is not {} extra || extra.Actor.Allows(s.Selected) &&
     (!extra.Actor.NoAssault || s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && !IsAnyRaidChannel(s)) &&
     (extra.Delay<=0 || PortableCooldownReady(s,item));

 private bool CanUsePortableAmplifier(GameSession s,long source)
 {
    var limit=Amplifier100.Get(source);
    if(!limit.Available || !CurrentPlayer(s) || s.Selected is not {Level:>=1} row ||
       s.Phase!="Town" || s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0 || IsAnyRaidChannel(s) ||
       !SupplyAvailable(s,source)) return false;
    if(CharStore.MonthlyCashItem(source) && !CharStore.MonthlyMachineCurrent(row) ||
       CharStore.MondayCashItem(source) && !CharStore.WeeklyMachineCurrent(row))return false;
    if(source==490711027 && (!CanUseDanjin(s) || Environment.TickCount64<s.PortableAmplifyReadyAt))return false;
    return limit.Delay==0 || PortableCooldownReady(s,source);
 }

 private async Task HandleEquipmentUpgradeAsync(Stream stream,GameSession s,byte[] body)
 {
  try
  {
   if(!CurrentPlayer(s) || s.Phase!="Town" || body.Length<20)throw new InvalidDataException();
   byte method=body[0],list=body[1];
   ushort slot=BitConverter.ToUInt16(body,2);
   uint item=BitConverter.ToUInt32(body,4);
   short material=BitConverter.ToInt16(body,8),protection=BitConverter.ToInt16(body,10);
   uint textLength=BitConverter.ToUInt32(body,12);
   if(textLength>128 || body.Length!=20+textLength || protection < -1 ||
      protection>=0 && (method>1 || !SupplySlotAvailable(s,protection)))
       throw new InvalidDataException();
   var before=s.Selected;
   if(GoodsReplay(s,before.Id,80,body))throw new InvalidDataException();
   long source=CharStore.GetInventory(before).FirstOrDefault(i=>i.Slot==material).ItemId;
   if(CharStore.PortableAmplifier(source) && (method!=1 || !CanUsePortableAmplifier(s,source)))
   {
      await SendAsync(stream,s,1,80,Packets.Fail(19),"amplifier-unavailable80");
      await ActivityFeedbackAsync(stream,s,"增幅器 · 请在普通城镇使用，检查活动、期限与冷却。未扣道具。");
      return;
   }
   if(!SupplyAvailable(s,source)) throw new InvalidDataException();
   // C80 的公会勋章分支使用栏号 38，目标格与材料格不在同一个背包。
   bool medal=list==38;
   bool paidMedal=medal && source==GuildCN.Coin;
   if(medal && (method!=0 || protection!=-1 ||
      (paidMedal ? !GuildHall(s) || s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0 || IsAnyRaidChannel(s)
                 : source is not (490026233 or 490026250) ||
                   source==490026250 && s.PotionReadyAt.TryGetValue(-490026250,out long medalReady) &&
                   medalReady>Environment.TickCount64)))
      throw new InvalidDataException();
   if(source is 490710148 or 490710151 &&
      (before.Level<1 || s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0 || IsAnyRaidChannel(s)))
       throw new InvalidDataException();
   bool ticketUse=EquipmentCraftCatalog.Data.Value.Tickets.ContainsKey(source) ||
       ReinforcementTickets.Active.ContainsKey(source);
   // A paid amplification uses the Klonter panel. Vouchers and portable
   // amplifiers have their own STK restrictions and need no nearby NPC.
   if(method==1 && (material==-1 || source==3242) && !AtKlonter(s,before))
       throw new InvalidDataException();
   bool payKiri=method==0 && (material==-1 || source==KiriUpgrade.ClearCube);
   if(payKiri)
   {
      if(!AtKiri(s,before))throw new InvalidDataException();
      await LoadElfRingAsync(s);
      if(!CurrentPlayer(s) || s.Selected!=before || !AtKiri(s,before))throw new InvalidDataException();
   }
   // Portable reinforcement, fixed tickets and amplification never
   // substitute for each other or silently charge the normal gold price.
   var result=method switch
   {
    0 when medal => _store.UpgradeGuildMedal(before,slot,item,material,source),
    0 when payKiri =>
       _store.KiriReinforce(before,list,slot,item,material,protection,JewelKiriDiscount(s)),
    0 when PortableUpgradeReady(s,source) =>
       _store.PortableUpgrade(before,list,slot,item,material,protection),
    0 when protection<0 && ReinforcementTickets.Active.ContainsKey(source) =>
       _store.ReinforceWithTicket(before,list,slot,item,material),
    1 => _store.AmplifyEquipment(before,method,list,slot,item,material,protection),
    _ => null
   };
   if(result==null)
   {
      if(CharStore.PortableAmplifier(source))
      {
         await SendAsync(stream,s,1,80,Packets.Fail(19),"amplifier-target80");
         string issue=CharStore.AmplifierRejection(before,list,slot,item,material,source,protection);
         await ActivityFeedbackAsync(stream,s,$"增幅器 · {issue}，未扣道具。");
         return;
      }
      if(LostLandCN.Machine(source))
      {
         await SendAsync(stream,s,1,80,Packets.Fail(19),"land-upgrade-rejected80");
         await ActivityFeedbackAsync(stream,s,LostLandCN.UpgradeHint(source));
         return;
      }
      if(medal || source is 490026301 or 490025677)
      {
         await SendAsync(stream,s,1,80,Packets.Fail(19),"festival-upgrade-rejected80");
         await ActivityFeedbackAsync(stream,s,paidMedal ?
             "勋章强化 · 请在公会大厅检查勋章和未锁定的公会硬币，未扣物品" :
             medal ?
             "勋章强化 · 请检查勋章和强化道具，未扣物品" :
             source==490025677 ? "+10 增幅券 · 请选择低于 +10 且已赋予异次元属性的装备，未扣物品" :
             "+7 增幅券 · 请选择低于 +7 且已赋予异次元属性的装备，未扣物品");
         return;
      }
      throw new InvalidDataException();
   }
   GoodsReplay(s,before.Id,80,body,true);
   ApplyTicketRow(s,result.Row);
   if(medal && source==490026250)s.PotionReadyAt[-490026250]=Environment.TickCount64+1000;
   if(source is 490710149 or 490710161 or 490710298 or 490710876 or 490711026 || Amplifier100.Get(source).Delay==1000)
       s.PotionReadyAt[checked(-(int)source)]=Environment.TickCount64+1000;
   if(source==490711027)s.PortableAmplifyReadyAt=Environment.TickCount64+1000;
   var ack=new List<byte>{1,method};
   Wire.PutU16(ack,(ushort)material);
   Wire.PutU32(ack,(uint)result.Remaining);
   Wire.PutU16(ack,protection<0?ushort.MaxValue:(ushort)protection);
   ack.Add((byte)(protection>=0 && result.Result==2?1:0));
   ack.Add(result.Previous);ack.Add(result.Result);ack.Add((byte)result.State.Upgrade);
   ack.Add(list);Wire.PutU16(ack,slot);Wire.PutU16(ack,ushort.MaxValue);
   if(result.Result==3)
   {
    ack.Add((byte)result.Returns.Count);
    foreach(var r in result.Returns){Wire.PutU16(ack,r.Slot);Wire.PutU32(ack,r.Item);Wire.PutU32(ack,r.Count);}
   }
   Wire.PutU16(ack,ushort.MaxValue);Wire.PutU32(ack,0);ack.AddRange(new byte[2]);
   await SendAsync(stream,s,1,80,ack.ToArray(),"equipment-upgrade80");
   bool portable=method==1 && CharStore.PortableAmplifier(source);
   await SendCraftChangesAsync(stream,s,before,portable && list==0 ? slot : -1);
   if(result.Result==3 && EpicPieceCN.Material(item)!=0)await SendEpicPieceListAsync(stream,s);
   if(portable && source!=490026301)
   {
      string after=result.Result==3 ? "装备已损坏" : $"当前 +{result.State.Upgrade}";
      await ActivityFeedbackAsync(stream,s,$"增幅器 · 原 +{result.Previous}，{after}。");
   }
   if (medal)
   {
      await SendAsync(stream,s,0,13,MedalInventory(result.Row),"medal-upgrade13");
      string outcome=result.Result switch
      {
         0=>$"已强化至 +{result.State.Upgrade}",
         1=>$"强化失败，仍为 +{result.Previous}",
         2=>$"强化失败，已降至 +{result.State.Upgrade}",
         _=>"强化失败，勋章已损坏"
      };
      string cost=paidMedal ? $"公会硬币 ×{GuildCN.Coins(before)-GuildCN.Coins(result.Row)}" :
          $"{FestivalName(source)} ×1";
      await ActivityFeedbackAsync(stream,s,$"勋章强化 · {outcome}，已消耗{cost}");
      return;
   }
   if(source==490026301)
      await ActivityFeedbackAsync(stream,s,"美罐增幅券 · 所选装备已增幅至 +7，已消耗增幅券 ×1");
   await RefreshPassViewAsync(stream,s);
   if(list==3)
   {
    // 主武器強化等級變了（或銷毀）要重送 mode0 外觀，城鎮光效才會即時更新；
    // 銷毀時 N14 帶 0 清掉穿戴槽。
    if (slot==12 && (result.Result==3 || result.Previous!=result.State.Upgrade))
        await SendAsync(stream,s,0,2,UserInfo637For(s,2),"upgrade-weapon-appearance2");
    if (result.Result!=3 || slot==12)
        await SendAsync(stream,s,0,14,Packets.WornUpdate14(slot,CharStore.InternalSlotForActorSlot(slot),
            result.Result==3 ? 0 : item,
            CharStore.GetUnsealed(result.Row),CharStore.GetDurability(result.Row)),"upgrade-worn14");
    await SendAsync(stream,s,0,2,TownUserInfo549For(s),"upgrade-worn2");
   }
   await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(s.Selected)),"upgrade-gold14");
   if(!ticketUse && !medal && result.Result==0 && result.State.Upgrade>=10 &&
      (s.AcceptedQuests.Contains(6590u) ||
       (method==0 && result.State.Upgrade>=15 && s.AcceptedQuests.Contains(6591u))))
    await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,s.Selected),"amplify-title561");
  }
  catch(InvalidDataException){await SendAsync(stream,s,1,80,Packets.Fail(19),"equipment-upgrade-denied80");}
 }
}
