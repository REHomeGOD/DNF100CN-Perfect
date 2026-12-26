#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // etc/accountcargo.etc [upgrade info], second field in every six-field row.
    private static int AccountGoldCapacity(int slots) => slots switch
    {
        1 => 10_000_000,
        8 => 100_000_000,
        16 => 150_000_000,
        24 => 200_000_000,
        32 => 250_000_000,
        40 => 300_000_000,
        48 => 350_000_000,
        >=56 and <=240 when slots%8==0 => 400_000_000,
        _ => 0
    };

    // etc/goldlimitbylevel.etc [gold limit from level]
    private static readonly int[] LowLevelWalletUnits=
        [0,10,20,30,50,70,100,120,150,180,220,270,310,380,440,510,600,690,780,890];
    internal static int NativeWalletLimit(int level) => level switch
    {
        <0 => 0, <20 => LowLevelWalletUnits[level]*10_000,
        <25 => 30_000_000, <30 => 60_000_000, <35 => 100_000_000,
        <40 => 150_000_000, <45 => 200_000_000, <47 => 250_000_000,
        <55 => 300_000_000, <60 => 350_000_000, _=>400_000_000
    };

    internal (CharRow? Row,uint Balance,byte Error) TransferAccountGold(CharRow row,bool deposit,uint amount)
    {
        if (amount is 0 or > int.MaxValue) return (null,0,10);
        var before=AccountCargoSnapshot(row.AccountId);
        int limit=AccountGoldCapacity(before["Capacity"]?.GetValue<int>()??0);
        if (limit==0 || before["Gold"] is not {} gold) return (null,0,10);
        long bank=gold.Deserialize<long>();
        if (bank is <0 or >int.MaxValue) return (null,0,10);
        long wallet=GetGold(row);
        long delta=deposit?(long)amount:-(long)amount;
        long target=bank+delta;
        long pocket=wallet-delta;
        // Earlier management transfers could exceed a tier. A withdrawal may
        // reduce that balance without requiring a second, larger withdrawal.
        if (target<0 || pocket<0) return (null,0,10);
        if (deposit && target>limit) return (null,0,95);
        if (!deposit && pocket>NativeWalletLimit(row.Level)) return (null,0,94);
        string state=WithGold(row.StateJson,(int)pocket);
        if (GetGold(row with{StateJson=state})!=pocket) return (null,0,10);
        var after=before.DeepClone().AsObject();
        after["Gold"]=target;
        // Both original snapshots must still match. The shared commit saves
        // both changes together and restores the account balance on failure.
        var saved=CommitAccountCargoItems(row,state,before,after);
        return saved==null ? (null,0u,(byte)10) : (saved,(uint)target,(byte)0);
    }
}

public sealed partial class GameServer
{
    private async Task AccountGoldTransferAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if (body.Length!=4 || !CurrentPlayer(s) || s.Phase!="Town" ||
            s.Selected is not {} row || s.Account!=row.AccountId || GoodsReplay(s,row.Id,op,body))
        {
            await SendAsync(stream,s,1,op,Packets.Fail(10),"account-gold-request");
            return;
        }
        var result=_store.TransferAccountGold(row,op==307,BitConverter.ToUInt32(body));
        if (result.Row is not {} saved)
        {
            await SendAsync(stream,s,1,op,Packets.Fail(result.Error),"account-gold-rejected");
            return;
        }
        GoodsReplay(s,row.Id,op,body,true);
        ApplyTicketRow(s,saved);
        // 0300ABC0 / 0302FFF0 read the vault balance, then subtract/add
        // their pending amount locally. Send the absolute wallet only after ACK.
        byte[] ack=new byte[5];
        ack[0]=1;
        BitConverter.GetBytes(result.Balance).CopyTo(ack,1);
        await SendAsync(stream,s,1,op,ack,"account-gold-transfer");
        await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(saved)),"account-gold-wallet");
        foreach(var viewer in _online.Values.Where(v=>CurrentPlayer(v)&&v.Account==s.Account&&v.Phase=="Town").ToArray())await SendToSessionAsync(viewer,0,13,AccountCargo13(viewer),"account-cargo-gold-shared13");
    }
}
