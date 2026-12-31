using System;using System.Collections.Generic;using System.Linq;using System.Text.Json;
using System.Data.Common;using Npgsql;
namespace FreshRoot;

// 商城積分帳號狀態：錢包、任務進度/領取位、里程碑領取位、限購次數。
// 存法比照戰令：file 後端放 FileDb.Mileage 字典，Postgres 放 settings kind=-2602。
// 所有變更都走 SaveMileage：角色背包（發放/消耗）與積分狀態同一次存檔，
// Revision 樂觀鎖保證重送/斷線不會重複領。
public sealed partial class CharStore
{
    public sealed class MileageState
    {
        public string AccountId { get; set; } = "";
        public long Revision { get; set; }
        public int Balance { get; set; }
        public long TotalEarned { get; set; }
        public int DailyEarned { get; set; }
        public int DailyDay { get; set; }
        public long WeekKey { get; set; } = -1;
        public int[] Progress { get; set; } = new int[10];
        public int ClaimedMask { get; set; }
        public int StageMask { get; set; }
        public int LastLoginDay { get; set; }
        public long OnlineAnchorUnix { get; set; }
        public Dictionary<uint,int> Purchases { get; set; } = new();
        public int Points => Enumerable.Range(0,MileageCN.Missions.Length)
            .Where(i=>(ClaimedMask>>i&1)!=0).Sum(i=>MileageCN.Missions[i].Points);
    }
    private static MileageState CopyMileage(MileageState v) =>
        JsonSerializer.Deserialize<MileageState>(JsonSerializer.SerializeToUtf8Bytes(v))!;
    public MileageState GetMileage(string account)
    {
        if (PostgresUp) { using var c=new NpgsqlConnection(_cfg.ConnectionString); ((DbConnection)c).Open();
            using var cmd=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=-2602",c);
            cmd.Parameters.AddWithValue("a",account);
            var bytes=((DbCommand)cmd).ExecuteScalar() as byte[];
            return bytes==null ? new(){AccountId=account} : JsonSerializer.Deserialize<MileageState>(bytes)!; }
        lock (_gate) return _file.Mileage.TryGetValue(account,out var st) ? CopyMileage(st) : new(){AccountId=account};
    }
    // grants/consumeSlot 與積分狀態同一次提交；任一失敗整筆不存。
    public CharRow SaveMileage(CharRow expected,MileageState state,
        IReadOnlyList<(int Item,int Count)> grants=null,int consumeSlot=-1,int consumeItem=0)
    {
        if (expected==null || state.AccountId!=expected.AccountId || state.Balance<0 ||
            state.Progress is not {Length:10} || state.Revision==long.MaxValue) return null;
        var next=expected;
        if (consumeSlot>=0 || grants is {Count:>0})
        {
            var inventory=GetInventory(expected); var json=expected.StateJson;
            if (consumeSlot>=0)
            {
                var item=inventory.FirstOrDefault(i=>i.Slot==consumeSlot).ItemId;
                if (item!=consumeItem || !AllowedBagPosition(expected,item,consumeSlot)) return null;
                var root=PrepareBagRemoval(expected,[(0u,consumeSlot,item,1L)],out inventory);
                if (root==null) return null;
                json=root.ToJsonString();
            }
            foreach (var grant in grants ?? Array.Empty<(int,int)>())
            {
                if (grant.Item<=0 || grant.Count<=0) return null;
                if (!PlaceInBag(expected,inventory,grant.Item,grant.Count,out _,gear:IsKnownEquipment(grant.Item)))
                    return null;
            }
            var written=WriteReceivedItems(expected,json,inventory);
            if (written==null) return null;
            next=expected with {StateJson=written};
        }
        var saved=CopyMileage(state); saved.Revision=checked(saved.Revision+1);
        if (PostgresUp) { try { using var c=new NpgsqlConnection(_cfg.ConnectionString); ((DbConnection)c).Open();
            using var tx=((DbConnection)c).BeginTransaction();
            using (var guard=new NpgsqlCommand("SELECT id FROM accounts WHERE id=@a FOR UPDATE",c))
            { ((DbCommand)guard).Transaction=tx; guard.Parameters.AddWithValue("a",state.AccountId);
              if (((DbCommand)guard).ExecuteScalar()==null) { tx.Rollback(); return null; } }
            byte[] existing=null;
            using (var read=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=-2602",c))
            { ((DbCommand)read).Transaction=tx; read.Parameters.AddWithValue("a",state.AccountId);
              existing=((DbCommand)read).ExecuteScalar() as byte[]; }
            if ((existing==null?0:JsonSerializer.Deserialize<MileageState>(existing)!.Revision)!=state.Revision)
            { tx.Rollback(); return null; }
            using (var update=new NpgsqlCommand("UPDATE characters SET state_json=@n,revision=revision+1 WHERE id=@id AND account_id=@a AND state_json=@old",c))
            { ((DbCommand)update).Transaction=tx; update.Parameters.AddWithValue("n",next.StateJson);
              update.Parameters.AddWithValue("id",expected.Id); update.Parameters.AddWithValue("a",expected.AccountId);
              update.Parameters.AddWithValue("old",expected.StateJson);
              if (((DbCommand)update).ExecuteNonQuery()!=1) { tx.Rollback(); return null; } }
            using (var write=new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES(@a,-2602,@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body",c))
            { ((DbCommand)write).Transaction=tx; write.Parameters.AddWithValue("a",state.AccountId);
              write.Parameters.AddWithValue("b",JsonSerializer.SerializeToUtf8Bytes(saved));
              ((DbCommand)write).ExecuteNonQuery(); }
            tx.Commit(); state.Revision=saved.Revision; return next;
        } catch (Exception e) { _log.Write("DIAG mileage database commit rejected: "+e.Message); return null; } }
        lock (_gate)
        {
            int index=_file.Characters.FindIndex(r=>r.Id==expected.Id&&r.AccountId==expected.AccountId&&r.StateJson==expected.StateJson);
            _file.Mileage.TryGetValue(state.AccountId,out var before);
            if (index<0 || (before?.Revision??0)!=state.Revision) return null;
            var staged=_file.StageRoster();
            staged.Characters[index]=next;
            staged.Mileage=new(_file.Mileage){[state.AccountId]=saved};
            try { SaveFile(staged); state.Revision=saved.Revision; return staged.Characters[index]; }
            catch (Exception e) { _log.Write("DIAG mileage commit rolled back: "+e.Message); return null; }
        }
    }
}
