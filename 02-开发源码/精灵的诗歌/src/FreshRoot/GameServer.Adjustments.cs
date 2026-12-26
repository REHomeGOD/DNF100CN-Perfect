using System;using System.Linq;using System.IO;using System.Collections.Generic;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private async Task HandleAdjustmentAsync(Stream stream,GameSession s,ushort op,byte[] body) {
  CharStore.AdjustmentResult? result=null;var before=s.Selected;
  string reason="请在普通城镇检查活动开关和转换器。";
  if(CurrentPlayer(s)&&s.Phase=="Town"&&before!=null&&!GoodsReplay(s,before.Id,op,body)) {
   if(op==81&&body.Length==10)
   {
    // Two U16s. Window 0x75A sends (0,1) without an inventory item.
    // Never borrow an arbitrary box or give a free roll for that branch.
    ushort box=BitConverter.ToUInt16(body,6),mode=BitConverter.ToUInt16(body,8);
    if(mode==0 && box!=ushort.MaxValue && SupplySlotAvailable(s,box))
     result=_store.AdjustEquipment(before,op,BitConverter.ToUInt16(body,0),BitConverter.ToUInt32(body,2),box);
    else if(mode==1 && box==0)
     reason="此窗口未指定品级调整箱，请从背包使用品级调整箱。";
   }
   else if(((op==1733&&body.Length==4)||(op==1826&&body.Length==5)) &&
       SupplySlotAvailable(s,BitConverter.ToUInt16(body,2)))
    result=_store.AdjustEquipment(before,op,BitConverter.ToUInt16(body,0),0,BitConverter.ToUInt16(body,2),body.Length==5?body[4]:(byte)0);
   else if(op==1538 && body.Length==7 && StandardEquipmentTown(s))
   {
    uint ticket=BitConverter.ToUInt32(body,3);
    // Both CN100 ordinary selectors initialize their tool ID to -1.
    if(ticket==uint.MaxValue)ticket=0;
    if(ticket==0 || (EquipmentInheritance.TextureTool(ticket) && SupplyAvailable(s,ticket)))
        result=_store.ChangeTexture(before,BitConverter.ToUInt16(body,0),body[2],ticket,out reason);
   }
  }
  if(result==null)
  {
   await SendAsync(stream,s,1,op,Packets.Fail(19),"adjustment-rejected");
   if(op==1538 && before!=null)await ActivityFeedbackAsync(stream,s,reason+" 未扣除费用。");
   if(op==81 && before!=null && body.Length==10 && BitConverter.ToUInt16(body,6)==0 &&
      BitConverter.ToUInt16(body,8)==1 && CurrentPlayer(s) && s.Phase=="Town")
       await ActivityFeedbackAsync(stream,s,reason+" 未消耗道具。");
   return;
  }
  GoodsReplay(s,result.Row.Id,op,body,true);
  ApplyTicketRow(s,result.Row);var ack=new List<byte>{1};if(op==81){Wire.PutU16(ack,(ushort)result.MaterialSlot);Wire.PutU32(ack,(uint)result.Remaining);Wire.PutU16(ack,2);}
  await SendAsync(stream,s,1,op,ack.ToArray(),"adjustment-success");
  if(op is 1733 or 1826)
   await SendAsync(stream,s,0,14,MythAdjustment14(result),"myth-adjustment14");
  else
   // C81 carries the remaining boxes but no new quality. The roll can equal the old value.
   await SendCraftChangesAsync(stream,s,before,op==81 ? result.Slot : -1);
  if(op==1538)
  {
   if(result.MaterialSlot<0)
       await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(result.Row)),"texture-gold14");
   if(SkillSwitchCN.Has(before))await SendSwitchInventoryAsync(stream,s,"texture-switch1361");
   string[] materials=["布甲","皮甲","轻甲","重甲","板甲"];
   string[] costs=["高级布片","上等皮革","上等碎骨","特级砥石","钢铁片"];
   string spent=result.MaterialSlot>=0 ? "一次性材质转换器 ×1" :
       $"50万金币、传说灵魂 ×1、{costs[body[2]]} ×80";
   await ActivityFeedbackAsync(stream,s,$"已转换为{materials[body[2]]}，装备仍在原格。消耗{spent}。");
  }
  _log.Write($"DIAG adjustment-committed char={s.Selected.Id} op={op} target={result.Slot} source={result.MaterialSlot}");
 }

 // CN100 0307B095 -> 03491760: window 0x143 opens the result once after
 // processing one N14, then clears its pending flag. Always include both
 // committed slots even if the box was on the hotbar or the roll repeated.
 private static byte[] MythAdjustment14(CharStore.AdjustmentResult result)
 {
  var inventory=CharStore.GetInventory(result.Row);
  var seals=CharStore.GetUnsealed(result.Row);
  var durability=CharStore.GetDurability(result.Row);
  var data=new List<byte>(3+2*153){0,2,0};
  foreach(int slot in new[]{result.Slot,result.MaterialSlot})
  {
   var item=inventory.FirstOrDefault(i=>i.Slot==slot);
   var delta=Packets.UpdateItem14(slot,item.ItemId>0?item.ItemId:uint.MaxValue,item.Count,seals,durability);
   data.AddRange(delta.AsSpan(3).ToArray());
  }
  // ProjectCraftPacket applies the saved myth bytes to the equipment row.
  return data.ToArray();
 }
}
