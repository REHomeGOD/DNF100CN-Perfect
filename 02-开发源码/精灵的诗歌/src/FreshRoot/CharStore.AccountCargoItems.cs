using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Text.Json;using System.Text.Json.Nodes;using System.IO.Compression;using System.Threading.Tasks;using Npgsql;
namespace FreshRoot;
public static class AccountCargoPolicy {
 private static readonly Lazy<Dictionary<long,string>> Attach=new(()=>{using var f=typeof(AccountCargoPolicy).Assembly.GetManifestResourceStream("FreshRoot.account-cargo-policy.json.gz");using var z=new GZipStream(f,CompressionMode.Decompress);return JsonSerializer.Deserialize<Dictionary<long,string>>(z);});
 // [free]=自由交易（經典材料全屬此類：无尽的永恒3332/印章3050-3053/
 // 诞生之芽10161610，2026-12-25 實證漏列此類導致紫材料/印章存不進
 // 帳號倉庫，與自動拾取無關、物品實例無綁定污染，修白名單即既有
 // 物品可直接存入，免遷移）。
 public static bool Allows(long item,bool unsealed){if(item==GiftCatalog.PureBloodAura||PrivilegeRentals.Contains(item))return false;var attach=Attach.Value.GetValueOrDefault(item) ?? ModCatalog.Data.Binding.GetValueOrDefault(item) ?? ModCareers.CareerBoxBinding(item) ?? (RestoredNativeStacks.TryBinding(item,out var restored)?restored:null);return attach is "[free]" or "[trade]" or "[account]" || !unsealed&&attach is "[sealing]" or "[sealing trade]";}
 // Player trade: [free]/[trade] always, sealed gear while still
 // sealed; [account]/[character] bound and rentals never. Items
 // without a binding entry are ordinary tradable equipment/materials.
 public static bool Tradable(long item,bool unsealed){if(item==GiftCatalog.PureBloodAura||PrivilegeRentals.Contains(item))return false;var attach=Attach.Value.GetValueOrDefault(item) ?? ModCatalog.Data.Binding.GetValueOrDefault(item) ?? ModCareers.CareerBoxBinding(item) ?? (RestoredNativeStacks.TryBinding(item,out var restored)?restored:null);return attach is null or "[free]" or "[trade]" || !unsealed&&attach is "[sealing]" or "[sealing trade]";}
 internal static string SelfTest(){
  var checks=new List<(string Name,bool Ok)>();
  void Check(string name,bool ok)=>checks.Add((name,ok));
  Check("free-endless-eternity",Allows(3332,false));
  Check("free-seals",new long[]{3050,3051,3052,3053,3176,3186}.All(i=>Allows(i,false)));
  Check("free-bud-of-birth",Allows(10161610,false));
  Check("free-purple-materials",new long[]{3187,3221,3303,3023,3307,10313659}.All(i=>Allows(i,false)));
  Check("account-still",Allows(490026346,false));
  Check("sealing-sealed",Allows(10020,false));
  Check("sealing-unsealed-rejected",!Allows(10020,true));
  Check("gold-deposit",CharStore.PlanAccountCargoGold(1000,500,248,true,400)==(600,900L));
  Check("gold-withdraw",CharStore.PlanAccountCargoGold(600,900,248,false,900)==(1500,0L));
  Check("gold-deposit-insufficient",CharStore.PlanAccountCargoGold(100,0,248,true,101)==null);
  Check("gold-withdraw-insufficient",CharStore.PlanAccountCargoGold(0,100,248,false,101)==null);
  Check("gold-zero-rejected",CharStore.PlanAccountCargoGold(100,100,248,true,0)==null);
  Check("gold-no-cargo-rejected",CharStore.PlanAccountCargoGold(100,100,0,true,1)==null);
  Check("gold-overflow-rejected",CharStore.PlanAccountCargoGold(int.MaxValue,1,248,false,1)==null);
  int failed=checks.Count(c=>!c.Ok);
  return $"account-cargo-selftest {(failed==0?"PASS":"FAIL")} "+string.Join(" ",checks.Select(c=>$"{c.Name}={(c.Ok?1:0)}"));
 }
}
public sealed partial class CharStore {
 private static readonly string[] CargoAttributes={"unsealed","durability","equipment_craft","change_ability",AdventureExpiry};
 public JsonObject AccountCargoSnapshot(string account){
  if(!PostgresUp){lock(_gate){var root=JsonNode.Parse(_file.AccountCargoItems.GetValueOrDefault(account,"{}"))!.AsObject();root["Capacity"]=_file.AccountCargoCapacity.GetValueOrDefault(account);root["Items"]??=new JsonArray();root["Gold"]??=0;return root;}}
  using var c=new NpgsqlConnection(_cfg.ConnectionString);c.Open();using var q=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10002",c);q.Parameters.AddWithValue("a",account);return q.ExecuteScalar() is byte[] bytes?JsonNode.Parse(bytes)!.AsObject():new JsonObject{["Capacity"]=0,["Gold"]=0,["Items"]=new JsonArray()};
 }
 private static void ReplaceCargoAttributes(JsonObject target,JsonObject source){foreach(string key in CargoAttributes){var attrs=target[key] as JsonObject??new JsonObject();foreach(string old in attrs.Select(x=>x.Key).Where(k=>int.TryParse(k,out int n)&&n>=131072&&n<196608).ToArray())attrs.Remove(old);if(source[key] is JsonObject saved)foreach(var pair in saved)if(int.TryParse(pair.Key,out int n)&&n>=131072&&n<196608)attrs[pair.Key]=pair.Value?.DeepClone();target[key]=attrs;}}
 public static CharRow AccountCargoVirtual(CharRow row,JsonObject snapshot){var state=JsonNode.Parse(row.StateJson)!.AsObject();state["personal_cargo_items"]=snapshot["Items"]?.DeepClone()??new JsonArray();CopySpiritCargoWeek(state,snapshot);CopyRaidCargoWeek(state,snapshot);CopyPcCargoDay(state,snapshot);CopySpecialWeek(state,snapshot);ReplaceCargoAttributes(state,snapshot["Attributes"] as JsonObject??new JsonObject());return row with{StateJson=state.ToJsonString()};}
 public (CharRow Row,int Slot) MoveAccountCargo(CharRow expected,bool deposit,int source,int target,uint count,long item){
  if(expected==null)return(null,0);var snapshot=AccountCargoSnapshot(expected.AccountId);int capacity=snapshot["Capacity"]?.GetValue<int>()??0;if(capacity<=0)return(null,0);
  if(deposit&&(!AccountCargoPolicy.Allows(item,GetUnsealed(expected).ContainsKey(source))||source<=1))return(null,0);
  if(deposit && SharedStone(item) && DatedJarStone(expected,source))return(null,0);
  if(deposit && GetCraftState(expected).GetValueOrDefault(source) is {} craft &&
     craft.Item==item && (craft.PurifiedSoul || craft.Inherited || craft.Fusion!=null || craft.BoundByWear))return(null,0);
  var virtualRow=AccountCargoVirtual(expected,snapshot);var plan=PlanPersonalCargo(virtualRow,deposit,source,target,count,item,capacity);if(plan.State==null)return(null,0);
  return FinishAccountCargoPlan(expected,snapshot,plan);
 }
 // C307 存金幣 / C308 取金幣（110cn 協議索引：4B U32 金額，ACK=[1]+U32
 // 金額由客戶端增減身上金幣）。此前未實作，客戶端送 307 無回覆，
 // 金錢存不進帳號倉庫（2026-12-25 日誌 unknown opcode=307）。
 public static (int Carried,long Cargo)? PlanAccountCargoGold(int carried,long cargo,int capacity,bool deposit,uint amount){
  if(capacity<=0||amount==0||amount>int.MaxValue)return null;
  if(deposit)return amount>carried||cargo+amount>int.MaxValue?null:(carried-(int)amount,cargo+amount);
  return amount>cargo||(long)carried+amount>int.MaxValue?null:(carried+(int)amount,cargo-amount);
 }
 public CharRow MoveAccountCargoGold(CharRow expected,bool deposit,uint amount){
  if(expected==null)return null;var snapshot=AccountCargoSnapshot(expected.AccountId);
  int capacity=snapshot["Capacity"]?.GetValue<int>()??0;
  long cargo=snapshot["Gold"]?.Deserialize<long>()??0;
  var plan=PlanAccountCargoGold(GetGold(expected),cargo,capacity,deposit,amount);
  if(plan==null)return null;
  var next=(JsonObject)snapshot.DeepClone();next["Gold"]=plan.Value.Cargo;
  return CommitAccountCargoItems(expected,WithGold(expected.StateJson,plan.Value.Carried),snapshot,next);
 }
 private (CharRow Row,int Slot) FinishAccountCargoPlan(CharRow expected,JsonObject snapshot,(string State,int Slot) plan){
  var state=JsonNode.Parse(plan.State)!.AsObject();var next=(JsonObject)snapshot.DeepClone();next["Items"]=state["personal_cargo_items"]!.DeepClone();
  CopySpiritCargoWeek(next,state);CopyRaidCargoWeek(next,state);CopyPcCargoDay(next,state);CopySpecialWeek(next,state);
  var attributes=new JsonObject();
  foreach(string key in CargoAttributes){var selected=new JsonObject();if(state[key] is JsonObject all)foreach(var pair in all)if(int.TryParse(pair.Key,out int n)&&n>=131072&&n<196608)selected[pair.Key]=pair.Value?.DeepClone();attributes[key]=selected;}next["Attributes"]=attributes;
  var original=JsonNode.Parse(expected.StateJson)!.AsObject();if(original["personal_cargo_items"]==null)state.Remove("personal_cargo_items");else state["personal_cargo_items"]=original["personal_cargo_items"]!.DeepClone();CopySpiritCargoWeek(state,original);CopyRaidCargoWeek(state,original);CopyPcCargoDay(state,original);CopySpecialWeek(state,original);ReplaceCargoAttributes(state,original);
  return(CommitAccountCargoItems(expected,state.ToJsonString(),snapshot,next),plan.Slot);
 }
 private CharRow CommitAccountCargoItems(CharRow expected,string state,JsonObject before,JsonObject after){
  if(!PostgresUp)
  {
   lock(_gate)
   {
    if(!JsonNode.DeepEquals(AccountCargoSnapshot(expected.AccountId),before))return null;
    bool existed=_file.AccountCargoItems.TryGetValue(expected.AccountId,out string old);
    CharRow saved=null;
    try
    {
     _file.AccountCargoItems[expected.AccountId]=after.ToJsonString();
     saved=CommitCharacterState(expected,state);
     return saved;
    }
    finally
    {
     if(saved==null)
     {
      if(existed)_file.AccountCargoItems[expected.AccountId]=old;
      else _file.AccountCargoItems.Remove(expected.AccountId);
     }
    }
   }
  }
  try{using var c=new NpgsqlConnection(_cfg.ConnectionString);c.Open();using var tx=c.BeginTransaction();
   using(var guard=new NpgsqlCommand("SELECT id FROM accounts WHERE id=@a FOR UPDATE",c,tx)){guard.Parameters.AddWithValue("a",expected.AccountId);if(guard.ExecuteScalar()==null)return null;}
   using(var read=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=10002",c,tx)){read.Parameters.AddWithValue("a",expected.AccountId);if(read.ExecuteScalar() is not byte[] bytes||!JsonNode.DeepEquals(JsonNode.Parse(bytes),before))return null;}
   using(var update=new NpgsqlCommand("UPDATE characters SET state_json=@n,revision=revision+1 WHERE id=@id AND account_id=@a AND state_json=@old",c,tx)){update.Parameters.AddWithValue("n",state);update.Parameters.AddWithValue("id",expected.Id);update.Parameters.AddWithValue("a",expected.AccountId);update.Parameters.AddWithValue("old",expected.StateJson);if(update.ExecuteNonQuery()!=1)return null;}
   using(var save=new NpgsqlCommand("UPDATE settings SET body=@b WHERE account_id=@a AND kind=10002",c,tx)){save.Parameters.AddWithValue("b",System.Text.Encoding.UTF8.GetBytes(after.ToJsonString()));save.Parameters.AddWithValue("a",expected.AccountId);if(save.ExecuteNonQuery()!=1)return null;}tx.Commit();return expected with{StateJson=state};
  }catch(Exception e){_log.Write("DIAG account-cargo transfer rejected "+e.Message);return null;}
 }
}
public static partial class Packets {
 // 租賃裝備（網咖史詩/武器、優享主套/增益套）物品行 +56 客戶端按
 // 「剩餘秒數」讀（對照 95JP 租賃投影：+0x38 為剩余秒，存檔保留 Unix
 // 截止）；此前寫 Unix 時間戳，客戶端以 now+剩餘換算溢出判過期，
 // 整套標紅、屬性與套裝效果不適用（2026-12-25 鮮紅血紋 2/3/5 件綠字
 // 未亮實證）。非租賃限時裝（試用/成長型）維持 Unix 到期。
 internal static uint ExpiryProjection(long item,CharStore.CraftState state,long now)
 {
  bool rental=PcRoomRental.IsRental(item) || PrivilegeRentals.Contains(item) ||
      state.PrivilegeLease!=0;
  return rental
      ? (uint)Math.Clamp(state.GrowthUntil-now,0,int.MaxValue)
      : checked((uint)state.GrowthUntil);
 }
 internal static void ApplyCraftAttributes(byte[] copy,int at,int key,
     Dictionary<int,CharStore.CraftState> states,Dictionary<int,CharStore.ChangeAbilityState> abilities)
 {
  uint item=BitConverter.ToUInt32(copy,at+2);
  if(states.TryGetValue(key,out var state)&&state.Item==item)
  {
   if(ModCatalog.ShowCard(state.EnchantCard)){BitConverter.GetBytes(state.EnchantCard).CopyTo(copy,at+14);copy[at+18]=state.EnchantStage;}
   if(MedalDaphne.HasSockets(state.Gems))Convert.FromHexString(state.Gems).CopyTo(copy,at+101);
   if(state.Emblems!=null)
   {
    copy[at+60]=(byte)state.Emblems.Length;
    for(int e=0;e<state.Emblems.Length;e++)BitConverter.GetBytes(state.Emblems[e]).CopyTo(copy,at+61+4*e);
   }
   if(state.Quality>0)BitConverter.GetBytes(state.Quality).CopyTo(copy,at+6);
   if(state.Myth?.Length==10)Convert.FromHexString(state.Myth).CopyTo(copy,at+114);
   if(state.PurifiedSoul) copy[at+119]|=1;
   if(state.Fusion is {} fusion) AmalgamationCN.Write(copy,at+114,at+119,at+123,at+124,fusion);
   copy[at+10]=(byte)state.Upgrade;
   if(state.Forge>0)copy[at+87]=state.Forge;
   if(state.GrowthUntil>0)BitConverter.GetBytes(ExpiryProjection(item,state,DateTimeOffset.UtcNow.ToUnixTimeSeconds())).CopyTo(copy,at+56);
   copy[at+19]=(byte)(state.Type>=128?128:state.Type);
   BitConverter.GetBytes((ushort)(state.Type>=128?0:state.Value)).CopyTo(copy,at+20);
  }
  if(abilities.TryGetValue(key,out var ab)&&ab.Item==item)BitConverter.GetBytes(ab.Packed).CopyTo(copy,at+144);
 }
 public static byte[] AccountCargoItems13(CharRow owner,JsonObject snapshot){var row=CharStore.AccountCargoVirtual(owner,snapshot);var data=new List<byte>{12};Wire.PutU16(data,(ushort)(snapshot["Capacity"]?.GetValue<int>()??0));Wire.PutU32(data,(uint)(snapshot["Gold"]?.Deserialize<long>()??0));var items=CharStore.GetPersonalCargo(row);Wire.PutU16(data,(ushort)items.Count);
  var seals=CharStore.GetUnsealed(row).Where(p=>p.Key>=131072&&p.Key<196608).ToDictionary(p=>p.Key-131072,p=>p.Value);var dur=CharStore.GetDurability(row).Where(p=>p.Key>=131072&&p.Key<196608).ToDictionary(p=>p.Key-131072,p=>p.Value);var craft=CharStore.GetCraftState(row);
  var abilities=CharStore.GetChangeAbility(row);
  foreach(var item in items.OrderBy(i=>i.Slot)){
   var core=UpdateItem14(item.Slot,item.ItemId,item.Count,seals,dur).AsSpan(3).ToArray();
   ApplyCraftAttributes(core,0,131072+item.Slot,craft,abilities);
   data.AddRange(core);
  }
  return data.ToArray();
 }
}
public sealed partial class GameServer {
 private async Task HandleAccountCargoMoveAsync(Stream stream,GameSession s,byte source,ushort sourceSlot,byte destination,ushort target,uint count,uint item){
  var moved=CurrentPlayer(s)&&s.Phase=="Town"&&(source==0&&destination==12||source==12&&destination==0)?_store.MoveAccountCargo(s.Selected,source==0,sourceSlot,target,count,item):(Row:(CharRow)null,Slot:0);
  if(moved.Row==null){await SendAsync(stream,s,1,19,Packets.MoveItemspaceFail(2,source,destination,item),"account-cargo-move-rejected19");return;}
  ApplyTicketRow(s,moved.Row);await SendAsync(stream,s,1,19,Packets.MoveItemspaceAck(source,sourceSlot,count,destination,(ushort)moved.Slot),"account-cargo-moved19");await SendItemMain13Async(stream,s);
  foreach(var viewer in _online.Values.Where(v=>CurrentPlayer(v)&&v.Account==s.Account&&v.Phase=="Town").ToArray())await SendToSessionAsync(viewer,0,13,AccountCargo13(viewer),"account-cargo-shared13");
 }
 private async Task HandleAccountCargoGoldAsync(Stream stream,GameSession s,bool deposit,byte[] body){
  ushort opcode=(ushort)(deposit?307:308);
  uint amount=body.Length==4?BitConverter.ToUInt32(body,0):0;
  var row=CurrentPlayer(s)&&s.Phase=="Town"&&body.Length==4?_store.MoveAccountCargoGold(s.Selected,deposit,amount):null;
  if(row==null){_log.Write($"DIAG account-cargo-gold-rejected char={s.Selected?.Id} deposit={deposit} amount={amount} body={body.Length}");await SendAsync(stream,s,1,opcode,Packets.Fail(20),"account-cargo-gold-rejected");return;}
  ApplyTicketRow(s,row);
  var ack=new List<byte>{1};Wire.PutU32(ack,amount);
  await SendAsync(stream,s,1,opcode,ack.ToArray(),deposit?"account-cargo-gold-deposit307":"account-cargo-gold-withdraw308");
  await SendItemMain13Async(stream,s);
  foreach(var viewer in _online.Values.Where(v=>CurrentPlayer(v)&&v.Account==s.Account&&v.Phase=="Town").ToArray())await SendToSessionAsync(viewer,0,13,AccountCargo13(viewer),"account-cargo-gold-shared13");
  _log.Write($"DIAG account-cargo-gold char={row.Id} deposit={deposit} amount={amount} carried={CharStore.GetGold(row)}");
 }
}
