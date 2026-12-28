using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 強化／增幅的秘密（公會商店版本），與月度商城版本共用冷卻組和效果欄位。
    internal CharRow? UseGuildCraftSecret(CharRow row,ushort slot,long item)
    {
        if(!GuildCN.CraftSecret(item)||row.Level<1||!AllowedBagPosition(row,item,slot))return null;
        var started=DateTimeOffset.UtcNow;
        var root=PrepareBagRemoval(row,[(0u,(int)slot,item,1L)],out var inv);
        if(root==null)return null;
        if((root["potion_cooldowns"] ??= new JsonObject()) is not JsonObject timers)return null;
        bool reinforcement=item==490001533;
        string group=reinforcement?"351":"352";
        long now=started.ToUnixTimeMilliseconds();
        if(timers[group]!=null&&(timers[group] is not JsonValue stamp||
            !stamp.TryGetValue<long>(out long until)||until>now))return null;
        timers[group]=now+1_800_000;
        root[reinforcement?ReinforceSecret:AmpSecret]=now+1_800_000;
        return WriteDebitedInventory(row,root,inv,started) is {} state?CommitCharacterState(row,state):null;
    }
}

public sealed partial class GameServer
{
    // C1762：同版 00E14290，13 位元組前綴後為操作、NPC、48 位元組參數。
    // 只接守護石晉階（操作 1、NPC 400001060）和結晶體生產（操作 4、NPC 0）。
    // 其他設施與合約一律交回原本的 GuildHallActionAsync。
    private async Task<bool> TryGuardianStoneAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length!=69||!CurrentPlayer(s)||!GuildHall(s)||s.Selected is not {} before)return false;
        uint action=BitConverter.ToUInt32(body,13);
        int npc=BitConverter.ToInt32(body,17);
        GuildReply result;
        var now=DateTimeOffset.UtcNow;
        if(action==1&&npc==GuildCN.GuardianStone&&body.AsSpan(21).IndexOfAnyExcept((byte)0)<0)
            result=_store.GuildDo(before,GuildAction.Promote,now);
        else if(action==4&&npc==0&&body.AsSpan(25).IndexOfAnyExcept((byte)0)<0)
            result=_store.GuildDo(before,GuildAction.Produce,now,value:BitConverter.ToInt32(body,21));
        else return false;
        await SendAsync(stream,s,1,1762,Packets.GuildHallAction(action,
            result.Ok?0u:result.Error!=0?(uint)result.Error:14u),"guild-stone1762");
        if(result.Ok)
        {
            ApplyTicketRow(s,result.Row);
            if(_store.GuildFor(s.Selected!,now) is {} view)
            {
                if(action==4&&view.Group.CrystalOrder is {} order)
                {
                    // N1820，同版 00E16371 按福利編號找到 NPC，+4 數量，+8 截止秒。
                    var craft=new byte[12];
                    BitConverter.GetBytes(order.Benefit).CopyTo(craft,0);
                    BitConverter.GetBytes((short)order.Amount).CopyTo(craft,4);
                    BitConverter.GetBytes((int)Math.Clamp(order.Until,0L,int.MaxValue)).CopyTo(craft,8);
                    await SendAsync(stream,s,0,1820,craft,"guild-crystal1820");
                }
                await GuildShowAsync(stream,s,view);
            }
        }
        _log.Write($"DIAG guild-stone char={before.Id} action={action} npc={npc} ok={result.Ok}");
        if(result.Message.Length>0)await ActivityFeedbackAsync(stream,s,result.Message);
        return true;
    }

    // 公會地下城淨化卷軸，C507 動作 167。
    private async Task<bool> TryGuildScrollAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length<11||BitConverter.ToUInt32(body,7)!=GuildCN.PurificationAction||
            !CurrentPlayer(s)||s.Selected is not {} row)return false;
        ushort slot=BitConverter.ToUInt16(body,0);
        if(GuildCN.ScrollDungeon(CharStore.GetInventory(row).FirstOrDefault(x=>x.Slot==slot).ItemId)==0)return false;
        long item=CharStore.GetInventory(row).FirstOrDefault(x=>x.Slot==slot).ItemId;
        bool valid=body.Length==19&&body[2]==0&&BitConverter.ToUInt32(body,3)==0&&
            BitConverter.ToUInt32(body,11)==0&&BitConverter.ToUInt32(body,15)==0&&GuildCN.ScrollDungeon(item)!=0;
        var now=DateTimeOffset.UtcNow;
        // 同一帧重发时不再消耗第二张，也不重复提示。
        bool repeat=valid&&GoodsReplay(s,row.Id,507,body);
        var result=valid&&!repeat?_store.GuildDo(row,GuildAction.Use,now,value:(int)item,position:slot,run:s)
            :new GuildReply(false,repeat?"":"请重新选择公会地下城净化卷轴。",row);
        if(!result.Ok)
        {
            await SendTicket507FailAsync(stream,s,slot,GuildCN.PurificationAction);
            if(result.Message.Length>0)await ActivityFeedbackAsync(stream,s,result.Message);
            return true;
        }
        GoodsReplay(s,row.Id,507,body,commit:true);
        ApplyTicketRow(s,result.Row);
        // CN100 looks up the item and the old gauge while handling action 167.
        // Send the acknowledgement before changing the slot and the six-gate snapshot.
        var ack=new byte[8];
        ack[0]=1;
        BitConverter.GetBytes(slot).CopyTo(ack,1);
        BitConverter.GetBytes(GuildCN.PurificationAction).CopyTo(ack,4);
        await SendAsync(stream,s,1,507,ack,"guild-scroll507");
        await SendCraftChangesAsync(stream,s,row);
        if(_store.GuildFor(result.Row,now) is {} guild)
            await SendAsync(stream,s,0,731,Packets.GuildDungeonProgress(guild.Group),"guild-scroll731");
        return true;
    }

    private async Task UseGuildSecretAsync(Stream stream,GameSession s,ushort slot,uint instance,long item)
    {
        var before=s.Selected!;
        bool place=s.Phase=="Town"&&s.SpecialRunKind==0&&s.SpecialRunPartyId==0&&!IsAnyRaidChannel(s);
        var saved=place&&CurrentPlayer(s)?_store.UseGuildCraftSecret(before,slot,item):null;
        if(saved==null)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"guild-secret-rejected44");
            await ActivityFeedbackAsync(stream,s,"请在普通城镇使用。同类药剂冷却中或道具已锁定时无法使用，药剂已保留。");
            return;
        }
        ApplyTicketRow(s,saved);
        var ack=new List<byte>{1};
        Wire.PutU16(ack,slot);
        ack.Add(0);
        Wire.PutU32(ack,instance);
        Wire.PutU32(ack,(uint)item);
        await SendAsync(stream,s,1,44,ack.ToArray(),"guild-secret44");
        await SendCraftChangesAsync(stream,s,before);
        await ActivityFeedbackAsync(stream,s,item==490001533
            ?"强化的秘密生效，持续 30 分钟。":"增幅的秘密生效，持续 30 分钟。");
    }
}
