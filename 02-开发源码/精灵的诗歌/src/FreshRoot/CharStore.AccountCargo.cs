using System;using System.Linq;using System.Collections.Generic;using System.Data.Common;using System.Text.Json;using Npgsql;
namespace FreshRoot;
public sealed partial class CharStore {
 public int AccountCargoCapacity(string account){
  if(!PostgresUp){lock(_gate)return _file.AccountCargoCapacity.GetValueOrDefault(account);}
  using var c=new NpgsqlConnection(_cfg.ConnectionString);c.Open();using var q=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10002",c);q.Parameters.AddWithValue("a",account);var bytes=q.ExecuteScalar() as byte[];return bytes==null?0:JsonDocument.Parse(bytes).RootElement.GetProperty("Capacity").GetInt32();
 }
 private static byte[] AccountCargoBody(byte[] existing,int capacity){var root=existing==null?new System.Text.Json.Nodes.JsonObject{["Gold"]=0,["Items"]=new System.Text.Json.Nodes.JsonArray()}:System.Text.Json.Nodes.JsonNode.Parse(existing).AsObject();root["Capacity"]=capacity;return System.Text.Encoding.UTF8.GetBytes(root.ToJsonString());}
 // Current PVF accountcargo.etc creation: level60, one slot, 100000 gold.
 public CharRow CreateAccountCargo(CharRow expected)=>ChangeAccountCargo(expected,0,1,100000,0);
 public CharRow UpgradeAccountCargo(CharRow expected){
 int capacity=expected==null?0:AccountCargoCapacity(expected.AccountId);
 return capacity switch {1=>ChangeAccountCargo(expected,1,8,2000000,0),16=>ChangeAccountCargo(expected,16,24,0,0,4000),24=>ChangeAccountCargo(expected,24,32,0,0,4000),_=>null};
 }
 public static readonly uint[] AccountCargoSales={100534,102045,102108,102316,102659,103665,103666,103667,103668,103669,103670,103671,104893,104894,104895,104896,104897,104898,104899,104900,104901,104902,104903,104904,104905,104906,104907};
 public CharRow BuyAccountCargo(CharRow expected,uint sale,long price){int index=Array.IndexOf(AccountCargoSales,sale);return index<0||price<=0?null:ChangeAccountCargo(expected,index==0?8:24+index*8,index==0?16:32+index*8,0,price);}
 private CharRow ChangeAccountCargo(CharRow expected,int before,int after,long goldCost,long ceraCost,long materialCount=0){
  if(expected==null||expected.Level<60||GetGold(expected)<goldCost||GetCera(expected)<ceraCost)return null;
  var inventory=GetInventory(expected);
  if(materialCount>0)
  {
   int wallet=GetGold(expected);
   if(materialCount>int.MaxValue || !ConsumeQuestItems(expected,inventory,[3037,(int)materialCount],ref wallet))return null;
  }
  var next=expected with{StateJson=WithCera(WithGold(WithInventory(expected.StateJson,inventory),checked((int)(GetGold(expected)-goldCost))),checked((int)(GetCera(expected)-ceraCost)))};
  return CommitAccountCargo(expected,next,before,after,goldCost,ceraCost,inventory);
 }
 private CharRow CommitAccountCargo(CharRow expected,CharRow next,int before,int after,
  long goldCost,long ceraCost,List<(int Slot,long ItemId,long Count)> inventory)
 {
  if(next.AccountId!=expected.AccountId || next.Id!=expected.Id ||
     GetGold(next)!=GetGold(expected)-goldCost || GetCera(next)!=GetCera(expected)-ceraCost ||
     !GetInventory(next).OrderBy(i=>i.Slot).SequenceEqual(inventory.OrderBy(i=>i.Slot)))return null;
  if(!PostgresUp)
  {
   lock(_gate)
   {
    string owner=expected.AccountId;
    bool existed=_file.AccountCargoCapacity.TryGetValue(owner,out var old);
    if(old!=before)return null;
    _file.AccountCargoCapacity[owner]=after;
    CharRow saved=null;
    try { saved=CommitCharacterState(expected,next.StateJson);return saved; }
    finally
    {
     if(saved==null)
     {
      if(existed)_file.AccountCargoCapacity[owner]=before;
      else _file.AccountCargoCapacity.Remove(owner);
     }
    }
   }
  }
  try{byte[] cargoBody=null;using var c=new NpgsqlConnection(_cfg.ConnectionString);c.Open();using var tx=c.BeginTransaction();
   using(var guard=new NpgsqlCommand("SELECT id FROM accounts WHERE id=@a FOR UPDATE",c,tx)){guard.Parameters.AddWithValue("a",expected.AccountId);if(guard.ExecuteScalar()==null){tx.Rollback();return null;}}
   using(var read=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10002",c,tx)){read.Parameters.AddWithValue("a",expected.AccountId);var bytes=read.ExecuteScalar() as byte[];cargoBody=bytes;if((bytes==null?0:JsonDocument.Parse(bytes).RootElement.GetProperty("Capacity").GetInt32())!=before){tx.Rollback();return null;}}
   using(var update=new NpgsqlCommand("UPDATE characters SET state_json=@n,revision=revision+1 WHERE id=@id AND account_id=@a AND state_json=@old",c,tx)){update.Parameters.AddWithValue("n",next.StateJson);update.Parameters.AddWithValue("id",expected.Id);update.Parameters.AddWithValue("a",expected.AccountId);update.Parameters.AddWithValue("old",expected.StateJson);if(update.ExecuteNonQuery()!=1){tx.Rollback();return null;}}
   using(var save=new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES(@a,10002,@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body",c,tx)){save.Parameters.AddWithValue("a",expected.AccountId);save.Parameters.AddWithValue("b",AccountCargoBody(cargoBody,after));save.ExecuteNonQuery();}tx.Commit();return next;
  }catch(Exception e){_log.Write("DIAG account-cargo creation rejected: "+e.Message);return null;}
 }
}
public sealed partial class GameServer {
 private byte[] AccountCargo13(GameSession s)=>Packets.AccountCargoItems13(s.Selected,_store.AccountCargoSnapshot(s.Account));
 private async System.Threading.Tasks.Task ExplainAccountCargoAsync(System.IO.Stream stream,GameSession s)
 {
  if(!CurrentPlayer(s)||s.Phase!="Town")return;
  int capacity=_store.AccountCargoCapacity(s.Selected.AccountId);
  string reason;
  if(s.Selected.Level<60)reason="需要角色达到 60 级。";
  else if(capacity is 16 or 24)
  {
   long available=CharStore.GetInventory(s.Selected)
    .Where(i=>i.ItemId==3037 && i.Slot==CharStore.FixedCubeSlot(3037) &&
              !CharStore.LockedInBag(s.Selected,i.Slot)).Sum(i=>i.Count);
   reason=$"{capacity} 格升至 {capacity+8} 格需无色小晶块 4000 个，当前可用 {available} 个。";
   if(available>=4000)reason+="本次未保存，请重新打开金库。";
  }
  else if(capacity>=240)reason="已达到上限 240 格。";
  else if(capacity is 0 or 1)
   reason=$"需要 {(capacity==0?100000:2000000)} 金币，当前有 {CharStore.GetGold(s.Selected)} 金币。";
  else
  {
   int index=capacity==8?0:(capacity-24)/8;
   reason=index>=0 && index<CharStore.AccountCargoSales.Length &&
    CashShopCatalog.TryGet(CharStore.AccountCargoSales[index],out var sale)
    ? $"{capacity} 格升至 {capacity+8} 格需 {sale.Cera} 点券，当前有 {CharStore.GetCera(s.Selected)} 点券。"
    : "请重新打开金库核对当前容量。";
  }
  await ActivityFeedbackAsync(stream,s,"帐号金库 · "+reason);
 }
 private async System.Threading.Tasks.Task CreateAccountCargoAsync(System.IO.Stream stream,GameSession s,byte[] body){
  var row=CurrentPlayer(s)&&s.Phase=="Town"&&body.Length==0?_store.CreateAccountCargo(s.Selected):null;
  if(row==null){await SendAsync(stream,s,1,305,Packets.Fail(20),"account-cargo-create-rejected305");await ExplainAccountCargoAsync(stream,s);return;}
  ApplyTicketRow(s,row);await SendAsync(stream,s,1,305,new byte[]{1},"account-cargo-created305");await SendItemMain13Async(stream,s);await SendAsync(stream,s,0,13,AccountCargo13(s),"account-cargo12");
 }
 private async System.Threading.Tasks.Task UpgradeAccountCargoAsync(System.IO.Stream stream,GameSession s,byte[] body){
  // 两个连续材料档都发空正文。用本会话的原始序号区分重送和再次点击。
  if(CurrentPlayer(s)&&s.Phase=="Town"&&body.Length==0&&GoodsReplay(s,s.Selected.Id,306,body))
  {
   await SendAsync(stream,s,1,306,Packets.Fail(20),"account-cargo-upgrade-replay306");
   await SendItemMain13Async(stream,s);
   await SendAsync(stream,s,0,13,AccountCargo13(s),"account-cargo-replay12");
   return;
  }
  var row=CurrentPlayer(s)&&s.Phase=="Town"&&body.Length==0?_store.UpgradeAccountCargo(s.Selected):null;
  if(row==null){await SendAsync(stream,s,1,306,Packets.Fail(20),"account-cargo-upgrade-rejected306");await ExplainAccountCargoAsync(stream,s);return;}
  GoodsReplay(s,row.Id,306,body,true);
  ApplyTicketRow(s,row);await SendAsync(stream,s,1,306,new byte[]{1},"account-cargo-upgraded306");await SendItemMain13Async(stream,s);await SendAsync(stream,s,0,13,AccountCargo13(s),"account-cargo12");
 }
 private async System.Threading.Tasks.Task<bool> BuyAccountCargoAsync(System.IO.Stream stream,GameSession s,uint sale,int count,CashShopCatalog.Offer offer){
  if(Array.IndexOf(CharStore.AccountCargoSales,sale)<0)return false;
  var row=CurrentPlayer(s)&&s.Phase=="Town"&&count==1?_store.BuyAccountCargo(s.Selected,sale,offer.Cera):null;
  if(row==null){await SendAsync(stream,s,1,64,Packets.CashShopRejected(20,sale),"account-cargo-cash-rejected");await ExplainAccountCargoAsync(stream,s);return true;}
  ApplyTicketRow(s,row);await SendAsync(stream,s,1,64,Packets.CashShopPurchased(sale,1,1),"account-cargo-cash-accepted");await SendAsync(stream,s,0,53,Packets.CeraWallet53(CharStore.GetCera(row)),"account-cargo-cera");await SendAsync(stream,s,0,13,AccountCargo13(s),"account-cargo12");return true;
 }

}
