using System.IO;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private async Task HandlePersonalCargoMoveAsync(Stream stream,GameSession s,byte source,ushort sourceSlot,byte destination,ushort destinationSlot,uint count,uint item,uint destinationCode){
  bool internalMove=source==2&&destination==2;
  var moved=CurrentPlayer(s)&&s.Phase=="Town"&&internalMove?_store.MovePersonalCargoWithin(s.Selected,sourceSlot,destinationSlot,item,destinationCode,count)
   :CurrentPlayer(s)&&s.Phase=="Town"&&(source==0&&destination==2||source==2&&destination==0)?_store.MovePersonalCargo(s.Selected,source==0,sourceSlot,destinationSlot,count,item):(Row:(CharRow)null,Slot:0);
  if(moved.Row==null){await SendAsync(stream,s,1,19,Packets.MoveItemspaceFail(2,source,destination,item),"personal-cargo-rejected19");return;}
  ApplyTicketRow(s,moved.Row);
  if(internalMove)
   await SendAsync(stream,s,1,19,Packets.MoveItemspaceAck(source,sourceSlot,0u,destination,destinationSlot),"personal-cargo-internal19");
  else
   await SendAsync(stream,s,1,19,Packets.MoveItemspaceAck(source,sourceSlot,count,destination,(ushort)moved.Slot),"personal-cargo-moved19");
  await SendItemMain13Async(stream,s);await SendAsync(stream,s,0,13,Packets.PersonalCargo13(s.Selected),"personal-cargo13");
 }
}
