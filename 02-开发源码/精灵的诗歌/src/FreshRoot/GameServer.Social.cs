#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

internal static class BlockListPacket
{
    internal static byte[]? Entry(CharStore.BlockedAccount row,bool date)
    {
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        if(!NativeSocialText.Write(w,row.Name,30)) return null;
        if(date)
        {
            w.Write((byte)(row.Added.Year-1900));
            w.Write((byte)(row.Added.Month-1));
            w.Write((byte)row.Added.Day);
        }
        w.Write(row.Job);
        w.Write(row.Growth);
        w.Write(row.Region);
        if(!NativeSocialText.Write(w,row.Group,16) || !NativeSocialText.Write(w,row.Note,40)) return null;
        return ms.ToArray();
    }

    internal static byte[] List(CharStore.BlockedAccount[] entries)
    {
        if(entries.Length>ushort.MaxValue) return Packets.Fail(20);
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        w.Write((byte)1);
        w.Write((ushort)entries.Length);
        foreach(var row in entries)
        {
            if(Entry(row,true) is not {} data) return Packets.Fail(20);
            w.Write(data);
        }
        return ms.ToArray();
    }

    internal static byte[] Result(ushort op,CharStore.BlockedAccount row)
    {
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        w.Write((byte)1);
        if(op==118)
        {
            if(Entry(row,false) is not {} data) return Packets.Fail(20);
            w.Write(data);
        }
        else
        {
            w.Write(1);
            if(!NativeSocialText.Write(w,row.Group,16)) return Packets.Fail(20);
        }
        return ms.ToArray();
    }
}

public sealed partial class GameServer
{
    private async Task SendSocialBlocksAsync(Stream stream,GameSession s)
    {
        if(!s.Authed || string.IsNullOrEmpty(s.Account)) return;
        var entries=_store.BlockList(s.Account);
        await SendAsync(stream,s,1,120,BlockListPacket.List(entries),"account-blacklist120");
    }

    private async Task EditSocialBlocksAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if(!CurrentPlayer(s) || s.Selected is not {} owner) return;
        int at=0;
        string reason="名单请求不完整，请重新打开";
        CharStore.BlockedAccount? change=null;
        if(op==1530)
        {
            reason="请检查备注长度，不要使用百分号或换行";
            if(NativeSocialText.Read(body,ref at,16,out string group) &&
                NativeSocialText.Read(body,ref at,40,out string note) && at==body.Length && !note.Contains('%'))
                change=_store.UpdateBlockList(owner,op,"",0,group,note,out reason);
        }
        else if(NativeSocialText.Read(body,ref at,30,out string name) && at<body.Length)
        {
            byte region=body[at++];
            if(NativeSocialText.Read(body,ref at,16,out string group) && at==body.Length)
                change=_store.UpdateBlockList(owner,op,name,region,group,"",out reason);
        }
        // The client applies the memo immediately. N1530 belongs to a different feature.
        if(op!=1530) await SendAsync(stream,s,1,op,change==null ? Packets.Fail(20) :
            BlockListPacket.Result(op,change),"account-blacklist-edit");
        if(change!=null) return;
        await SendSocialBlocksAsync(stream,s);
        await ActivityFeedbackAsync(stream,s,"黑名单 · "+reason+"。");
    }
}

public sealed partial class GameServer
{
    // Friend system (dof100service LocalFriendPackets, client-read
    // verified): C290 add (U16 target/FFFF, U8 op, dstr name),
    // C291 delete (U8 op + dstr name), C1676 social window open
    // (empty, no ACK, refresh N273 subtype0), N273 list/added/
    // deleted, N274 presence. Region is the ticket server group 0.
    private byte[] FriendRowPacket(uint subtype,CharRow[] rows)
    {
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        w.Write(subtype);w.Write((uint)rows.Length);
        foreach(var r in rows)
        {
            ushort channel=0;
            if(_online.TryGetValue(r.Id,out var peer)&&CurrentPlayer(peer))
                channel=ChannelGroupId(peer).Id;
            w.Write((byte)0);w.Write(channel);
            NativeSocialText.Write(w,r.Name,30);
            w.Write((byte)Math.Clamp(r.Level,0,255));
            w.Write((uint)r.Job);w.Write(CharStore.GetGrowType(r));
            w.Write((byte)0);w.Write(0);w.Write((byte)0);w.Write((byte)0);w.Write(0);
        }
        return ms.ToArray();
    }
    private async Task SendFriendListAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s)||s.Selected is not {} row)return;
        await SendAsync(stream,s,0,273,
            FriendRowPacket(0,_store.FriendRows(row)),"friend-list273");
    }
    private async Task NotifyFriendPresenceAsync(GameSession s,bool online)
    {
        if(s.Selected is not {} row)return;
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        w.Write(online?ChannelGroupId(s).Id:(ushort)0);
        w.Write((byte)0);
        if(!NativeSocialText.Write(w,row.Name,30))return;
        w.Write((byte)0);w.Write((byte)0);w.Write(0);
        var body=ms.ToArray();
        foreach(int owner in _store.FriendOwnersOf(row.Id))
            if(owner!=row.Id&&_online.TryGetValue(owner,out var peer)&&CurrentPlayer(peer))
                await SendToSessionAsync(peer,0,274,body,"friend-presence274");
        if(!online) await NotifyAccountFriendPresenceAsync(s,false);
    }
    private async Task FriendLoginAsync(Stream stream,GameSession s)
    {
        await SendFriendListAsync(stream,s);
        await NotifyFriendPresenceAsync(s,true);
        await AccountFriendLoginAsync(stream,s);
    }
    private async Task EditFriendsAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if(!CurrentPlayer(s)||s.Selected is not {} owner)return;
        string name="";
        bool valid;
        if(op==290)
        {
            int at=3;
            valid=body.Length>=8&&NativeSocialText.Read(body,ref at,30,out name)&&name.Length>0;
        }
        else
        {
            int at=1;
            valid=NativeSocialText.Read(body,ref at,30,out name)&&name.Length>0;
            if(!valid){at=3;valid=NativeSocialText.Read(body,ref at,30,out name)&&name.Length>0;}
        }
        if(!valid)
        {
            await SendAsync(stream,s,1,op,new byte[]{0,0x15,0},"friend-invalid");
            return;
        }
        if(op==290)
        {
            int result=_store.AddFriend(owner,name,out var target);
            if(result==2){await SendAsync(stream,s,1,op,new byte[]{0,4,0},"friend-full");return;}
            if(result!=0&&result!=1)
            {await SendAsync(stream,s,1,op,new byte[]{0,0x15,0},"friend-notfound");return;}
            await SendAsync(stream,s,1,op,new byte[]{1},"friend-added-ack");
            if(result==0&&target!=null)
                await SendAsync(stream,s,0,273,FriendRowPacket(1,[target]),"friend-added273");
            else await SendFriendListAsync(stream,s);
        }
        else
        {
            if(!_store.RemoveFriend(owner,name,out var target)||target==null)
            {await SendAsync(stream,s,1,op,new byte[]{0,0x15,0},"friend-del-notfound");return;}
            await SendAsync(stream,s,1,op,new byte[]{1},"friend-deleted-ack");
            using var ms=new MemoryStream();
            using var w=new BinaryWriter(ms);
            w.Write(2u);w.Write(1u);w.Write((byte)0);
            NativeSocialText.Write(w,target.Name,30);
            await SendAsync(stream,s,0,273,ms.ToArray(),"friend-deleted273");
        }
    }
    internal static string FriendSelfTest()
    {
        // Row layout: subtype+count, region, channel, dstr name,
        // level, job, grow, hidden, u32, u8, u8, u32.
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        w.Write(0u);w.Write(1u);w.Write((byte)0);w.Write((ushort)10);
        NativeSocialText.Write(w,"test",30);
        w.Write((byte)100);w.Write(0u);w.Write((byte)0);
        w.Write((byte)0);w.Write(0);w.Write((byte)0);w.Write((byte)0);w.Write(0);
        var body=ms.ToArray();
        bool ok=body.Length==8+1+2+8+1+4+1+1+4+1+1+4;
        return $"friend-selftest {(ok?"PASS":"FAIL")} len={body.Length}\n"
            +CharStore.AccountFriendSelfTest()+"\n"+AccountFriendPacketSelfTest();
    }
}
