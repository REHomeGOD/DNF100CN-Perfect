using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private async Task HandleMedalGemAsync(Stream stream,GameSession s,ushort op,byte[] body){
  byte[] bad=new byte[]{0,0,0};
  if(!CurrentPlayer(s)||s.Phase!="Town"||body.Length is not (11 or 12)||(body.Length==12&&body[11]!=0)){
   await SendAsync(stream,s,1,op,bad,"medal-gem-bad823");return;
  }
  uint medal=BitConverter.ToUInt32(body,0);ushort gemSlot=BitConverter.ToUInt16(body,4);uint gem=BitConverter.ToUInt32(body,6);byte socket=body[10];
  if(medal is 0 or uint.MaxValue||gemSlot is <56 or >111||gem is 0 or uint.MaxValue||socket>=4){
   await SendAsync(stream,s,1,op,bad,"medal-gem-bad823");return;
  }
  var row=_store.AttachGem(s.Selected,medal,gemSlot,gem,socket,out ushort err);
  if(row==null){
   byte[] fail=err==0?bad:new byte[]{0,(byte)(err&0xff),(byte)(err>>8)};
   _log.Write($"DIAG medal-gem-rejected char={s.Selected?.Id} medal={medal} slot={gemSlot} gem={gem} socket={socket} error={err}");
   await SendAsync(stream,s,1,op,fail,"medal-gem-rejected");return;
  }
  ApplyTicketRow(s,row);
  // 110 LocalMedalGemModule: 先刷新 list38 与穿戴 N14，再回 ACK823，最后刷新角色属性。
  await SendAsync(stream,s,0,13,MedalInventory(row),"medal-gem-bag13");
  var worn=CharStore.GetEquipment(row).FirstOrDefault(e=>e.EquipSlot==32);
  await SendAsync(stream,s,0,14,Packets.WornUpdate14(32,32,worn.ItemId,CharStore.GetUnsealed(row),CharStore.GetDurability(row),CharStore.GetCraftState(row)),"medal-gem-worn14");
  await SendAsync(stream,s,1,op,new byte[]{1},"medal-gem-success");
  await SendAsync(stream, s, 0, 2, TownUserInfo549For(s), "medal-gem-actor2");
  _log.Write($"DIAG medal-gem-ok char={row.Id} medal={medal} slot={gemSlot} gem={gem} socket={socket}");
 }
 private async Task HandleEquipmentEmblemAsync(Stream stream,GameSession s,ushort op,byte[] body){
  CharRow row=null;var before=s.Selected;
  if(CurrentPlayer(s)&&s.Phase=="Town"){
   if((op==908||op==890||op==881)&&body.Length==8)row=_store.EquipmentSockets(before,BitConverter.ToUInt16(body,0),BitConverter.ToUInt32(body,2),BitConverter.ToUInt16(body,6),null);
   else if((op==889||op==880)&&body.Length>=7&&body[6]>=1&&body[6]<=2&&body.Length==7+7*body[6]){var entries=new List<(ushort,uint,byte)>();for(int i=0;i<body[6];i++){int at=7+7*i;entries.Add((BitConverter.ToUInt16(body,at),BitConverter.ToUInt32(body,at+2),body[at+6]));}row=_store.EquipmentSockets(before,BitConverter.ToUInt16(body,0),BitConverter.ToUInt32(body,2),0,entries.ToArray());}
  }
  if(row==null){await SendAsync(stream,s,1,op,Packets.Fail(1),"equipment-emblem-rejected");return;}ApplyTicketRow(s,row);await SendCraftChangesAsync(stream,s,before);await SendAsync(stream,s,1,op,new byte[]{1},"equipment-emblem-success");
 }

}
