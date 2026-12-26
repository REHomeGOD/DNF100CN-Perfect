#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class GameServer
{
    // Player mail (dof100service LocalPlayerMailPackets, matched100
    // senders): C324 recipient check (dstr name + U8 mode), C94 send
    // (dstr name, U32 gold, one attachment row, dstr body, U32
    // special, U8 mode), C315 send with U8 attachment count (<=10).
    // Attachment row: U8 space, U16 slot, U32 item, U32 count; an
    // all-zero row in C94 is a plain letter. Text is GBK (936).
    private static readonly Encoding MailTextEncoding=Encoding.GetEncoding(936,
        EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    private static bool ReadMailText(byte[] body,ref int at,int max,out string text)
    {
        text="";
        if(at<0||at>body.Length-4)return false;
        int length=BitConverter.ToInt32(body,at);at+=4;
        if(length<0||length>max||length>body.Length-at)return false;
        try{text=MailTextEncoding.GetString(body,at,length);}
        catch(DecoderFallbackException){return false;}
        at+=length;
        return !text.Contains('\0');
    }
    private async Task PlayerMailAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if(!CurrentPlayer(s)||s.Phase!="Town"||s.Selected is not {} sender)
        {await SendAsync(stream,s,1,op,Packets.Fail(20),"player-mail-denied");return;}
        int at=0;
        if(!ReadMailText(body,ref at,19,out string name)||name.Length==0)
        {await SendAsync(stream,s,1,op,Packets.Fail(20),"player-mail-badname");return;}
        var recipient=_store.CharacterByName(name);
        if(op==324)
        {
            if(recipient==null)
            {await SendAsync(stream,s,1,op,Packets.Fail(20),"player-mail-norecipient");return;}
            using var ms=new MemoryStream();
            using var w=new BinaryWriter(ms);
            w.Write((byte)1);
            NativeSocialText.Write(w,recipient.Name,19);
            w.Write((byte)0);w.Write((ushort)Math.Clamp(recipient.Level,0,65535));
            w.Write((byte)recipient.Job);w.Write(CharStore.GetGrowType(recipient));
            w.Write(new byte[3]);
            await SendAsync(stream,s,1,op,ms.ToArray(),"player-mail-recipient324");
            return;
        }
        // C94 / C315 send (cross-account recipient lookup preserved).
        if(recipient==null||recipient.Id==sender.Id||at+4>body.Length||GoodsReplay(s,sender.Id,op,body))
        {await SendAsync(stream,s,1,op,Packets.Fail(20),"player-mail-send-denied");return;}
        uint gold=BitConverter.ToUInt32(body,at);at+=4;
        if(gold>int.MaxValue)
        {await SendAsync(stream,s,1,op,Packets.Fail(20),"player-mail-gold");return;}
        int count=1;
        if(op==315){if(at>=body.Length){await SendAsync(stream,s,1,op,Packets.Fail(20),"player-mail-count");return;}count=body[at++];}
        if(count is <1 or >10)
        {await SendAsync(stream,s,1,op,Packets.Fail(20),"player-mail-count");return;}
        var attachments=new List<(int Slot,long Item,long Count)>();
        for(int i=0;i<count;i++)
        {
            if(at+11>body.Length)
            {await SendAsync(stream,s,1,op,Packets.Fail(20),"player-mail-attach-short");return;}
            byte space=body[at];ushort slot=BitConverter.ToUInt16(body,at+1);
            uint item=BitConverter.ToUInt32(body,at+3);
            uint amount=BitConverter.ToUInt32(body,at+7);at+=11;
            if(op==94&&space==0&&slot==0&&item==0&&amount==0)continue;
            if(space!=0||item==0||amount==0||amount>int.MaxValue)
            {await SendAsync(stream,s,1,op,Packets.Fail(20),"player-mail-attach");return;}
            attachments.Add((slot,item,amount));
        }
        if(!ReadMailText(body,ref at,510,out string text))
        {await SendAsync(stream,s,1,op,Packets.Fail(20),"player-mail-body");return;}
        // Spend first (gold + postage + validated attachments, one commit).
        var spent=_store.SpendForPlayerMail(sender,gold,attachments,out var rejectReason);
        if(spent==null)
        {
            await SendAsync(stream,s,1,op,Packets.Fail(20),"player-mail-spend-failed");
            await ActivityFeedbackAsync(stream,s,$"邮件 · {rejectReason??"金币或附件不足"}，发送失败，未扣除任何物品。");
            return;
        }
        ApplyTicketRow(s,spent);
        var st=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            var mail=AppendAuctionMail(st,recipient.Id,recipient.AccountId,sender.Name,
                text.Length>0?text[..Math.Min(30,text.Length)]:"玩家邮件",text,
                gold,0,attachments.Select(a=>(a.Item,a.Count)).ToList(),deferSave:true);
            mail.SenderId=(uint)sender.Id;
            if(!SaveAuctionState(st))
            {
                st.Mails.Remove(mail);
                throw new ImmediateMailSaveException();
            }
        }
        finally{_auctionLock.Release();}
        GoodsReplay(s,sender.Id,op,body,true);
        await SendAsync(stream,s,1,op,new byte[]{1},"player-mail-sent");
        if(CharStore.GetGold(spent)!=CharStore.GetGold(sender))
            await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(spent)),"player-mail-gold14");
        await SendCraftChangesAsync(stream,s,sender);
        if(_online.TryGetValue(recipient.Id,out var peer)&&CurrentPlayer(peer)&&peer.Stream!=null)
            await SendMailboxAlarmAsync(peer.Stream,peer,1);
        _log.Write($"DIAG player-mail from={sender.Id} to={recipient.Id} gold={gold} items={attachments.Count}");
    }
}
