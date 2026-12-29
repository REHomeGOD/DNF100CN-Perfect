using System;using System.IO;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 // 本版 51、2660234 和 490710182 可在地下城召唤城镇金库。保留原个人金库事务，
 // 不借此开放其他角色、账号金库或其他依赖城镇的操作。组 70 冷却并非召唤寿命。
 private static bool OwlDungeonRoom(GameSession s) =>
  s.Phase=="Dungeon" && s.DungeonId!=0 && s.DungeonEnteredAt!=default && s.MapId!=0 &&
  s.PendingRoom==null && !s.PlayerDead && !s.SettlementStarted && !s.SettlementPublished;

 private static bool PersonalCargoAvailable(GameSession s)
 {
  if (s.Phase=="Town") return true;
  if (!OwlDungeonRoom(s) || s.Selected is not {} row || s.OwlCargo is not {} owl ||
      owl.Owner!=row.Id || owl.Dungeon!=s.DungeonId || owl.Entered!=s.DungeonEnteredAt ||
      owl.Map!=s.MapId || owl.Room!=s.Room) return false;
  // 重新核实持有，含限期猫头鹰的到期过滤，不要求仍在召唤时的快捷格。
  foreach (var p in CharStore.GetInventory(row))
   if (p.ItemId==owl.Item && p.Count>0 && CharStore.AllowedBagPosition(row,p.ItemId,p.Slot) &&
       !CharStore.LockedInBag(row,p.Slot)) return true;
  return false;
 }
 // C19 的 36、37 是晶块与灵魂的界面栏。存取计划只使用对应的实际背包固定槽。
 private static bool CargoWireSlots(byte[] body,uint item,int sourceSlot,int targetSlot)
 {
  static bool Alias(byte list,int slot,int fixedSlot,bool intoBag) => list switch
  {
   36 => fixedSlot is >=363 and <=368 && (slot==fixedSlot || intoBag && slot==ushort.MaxValue),
   37 => fixedSlot is >=369 and <=374 && (slot==fixedSlot || intoBag && slot==ushort.MaxValue),
   _ => true
  };
  int fixedSlot=CharStore.FixedCubeSlot(item);
  return Alias(body[0],sourceSlot,fixedSlot,false) && Alias(body[11],targetSlot,fixedSlot,true);
 }

 // 36 号栏允许客户端用 354～359 的内部地址。回执按原标号回，自动选格则按实落位置回。
 private static byte[] CargoMoveReceipt(byte[] body,uint count,int placed)
 {
  ushort requested=System.BitConverter.ToUInt16(body,12);
  ushort reply=body[11] is 36 or 37 && requested!=ushort.MaxValue ? requested : (ushort)placed;
  return Packets.MoveItemspaceAck(body[0],System.BitConverter.ToUInt16(body,1),count,body[11],reply);
 }
 private async Task HandlePersonalCargoMoveAsync(Stream stream,GameSession s,byte source,ushort sourceSlot,byte destination,ushort destinationSlot,uint count,uint item,byte[] body){
  var moved=CurrentPlayer(s)&&PersonalCargoAvailable(s)&&!GoodsReplay(s,s.Selected.Id,19,body)&&(source==0&&destination==2||source==2&&destination==0)?_store.MovePersonalCargo(s.Selected,source==0,sourceSlot,destinationSlot,count,item):(Row:(CharRow)null,Slot:0);
  if(moved.Row==null){await SendAsync(stream,s,1,19,Packets.MoveItemspaceFail(2,source,destination,item),"personal-cargo-rejected19");return;}
  GoodsReplay(s,moved.Row.Id,19,body,true);
  ApplyTicketRow(s,moved.Row);await SendAsync(stream,s,1,19,Packets.MoveItemspaceAck(source,sourceSlot,count,destination,(ushort)moved.Slot),"personal-cargo-moved19");
  await SendItemMain13Async(stream,s);await SendAsync(stream,s,0,13,Packets.PersonalCargo13(s.Selected),"personal-cargo13");
 }
}
