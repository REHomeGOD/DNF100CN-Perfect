#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // C874. A native transformation is a single exchange. The ticket decides
    // its output group. The client must also identify the original item.
    internal CharRow? ConvertOzmaPiece(CharRow before,int slot,uint item,int payment,out string reason)
    {
        reason="请核对装备和变换器的格子。";
        var started=DateTimeOffset.UtcNow;
        var inv=GetInventory(before);
        long ticket=inv.FirstOrDefault(i=>i.Slot==payment).ItemId;
        var pool=OzmaChange.Pool(ticket,item);
        if(PostgresUp || before.Level<1 || slot==payment || pool.Length==0 || !AllowedBagPosition(before,ticket,payment) ||
            !AllowedBagPosition(before,item,slot) ||
            !inv.Contains((slot,item,1L)))return null;
        reason="请选择未登记、未融合的可变换装备，百变怪和限时装备不可转换。";
        var support=SkillSwitchCN.Read(before);
        bool ozma=OzmaChange.OzmaTool(ticket);
        var old=GetCraftState(before).GetValueOrDefault(slot)??new CraftState(item);
        if(support==null || support.Parts.Any(p=>p.List==0 && p.Slot==slot) ||
           (ozma ? !CompoundSource(before,slot,item,imported:true) : !PlainConverterSource(before,slot,ticket,old)))return null;
        reason="装备或变换器已锁定，或物品已经发生变化。";
        var root=PrepareBagRemoval(before,[(0u,slot,item,1L),(0u,payment,ticket,1L)],out var bag);
        if(root==null)return null;
        uint output=OzmaChange.Draw(ticket,pool);
        string? opt=ozma ? EpicChoiceCN.OzmaOption(OzmaChange.Basic(output),true) : "";
        reason="无法保存变换结果，原装备和变换器已保留。";
        if(output==0 || opt==null || !AllowedBagPosition(before,output,slot))return null;
        bag.Add((slot,output,1L));
        string? state=WriteReceivedItems(before,root.ToJsonString(),bag,newGrant:true);
        if(state==null || CrossedBagExpiry(before,started,bag) ||
            CrossedBagExpiry(before,started,[(payment,ticket,1L)]))return null;
        if(output==item && RepairCatalog.MaxDurability((int)output) is >0 and var full)
            state=WithDurability(state,slot,full);
        var marks=GetCraftState(before with {StateJson=state});
        var next=OzmaChange.ResetWork(ticket)
            ? new CraftState(output,NoDisassembly:old.NoDisassembly,NoEpicExchange:old.NoEpicExchange)
            : old with {Item=output,Emblems=null,Myth=opt};
        marks[slot]=next;
        state=WithCraftState(state,marks);
        var check=before with {StateJson=state};
        var after=GetInventory(check);
        if(!after.Contains((slot,output,1L)) || GetCraftState(check).GetValueOrDefault(slot)!=next ||
            inv.Where(i=>i.ItemId==ticket).Sum(i=>i.Count)-after.Where(i=>i.ItemId==ticket).Sum(i=>i.Count)!=1)
            return null;
        return CommitCharacterState(before,state);
    }

    // 希洛克与史诗变换器不要求随机能力，但不能抹掉融合、限时或徽章等无法退还的内容。
    private static bool PlainConverterSource(CharRow row,int slot,long ticket,CraftState old)
    {
        var inv=GetInventory(row).FirstOrDefault(i=>i.Slot==slot);
        if(old.Item!=inv.ItemId || old.PurifiedSoul || old.PrivilegeLease!=0 || old.Inherited || old.GrowthUntil!=0 ||
            old.Fusion!=null || !string.IsNullOrEmpty(old.Myth) || !string.IsNullOrEmpty(old.Gems) ||
            GetChangeAbility(row).ContainsKey(slot) || GetUnsealed(row).ContainsKey(slot) ||
            PcRoomRental.IsRental(old.Item) || PrivilegeRentals.Contains(old.Item) ||
            ticket==490708136 && old.NoEpicExchange)return false;
        return OzmaChange.ResetWork(ticket) || old.Type==0 && old.Value==0 && old.Upgrade==0 && old.Forge==0 &&
            old.EnchantCard==0 && old.EnchantStage==0 && old.Emblems is not { Length:>0 } &&
            old.Reinforce11==0 && old.Reinforce12==0;
    }

    // C1902. Three units can be taken from one or more real stacks. Repeated
    // slots are aggregated before applying the common lock and count checks.
    internal CharRow? ConvertOzmaPatterns(CharRow before,byte[] body,out ushort slot,out uint item)
    {
        slot=0;item=0;
        var started=DateTimeOffset.UtcNow;
        if(PostgresUp || body.Length!=12 || BitConverter.ToUInt32(body,6)!=0)return null;
        int payment=BitConverter.ToUInt16(body,10);
        const long ticket=490021213;
        if(!AllowedBagPosition(before,ticket,payment))return null;
        var inv=GetInventory(before);
        var take=new List<(uint,int,long,long)>{(0,payment,ticket,1)};
        var sources=new[]{BitConverter.ToUInt16(body,0),BitConverter.ToUInt16(body,2),BitConverter.ToUInt16(body,4)};
        foreach(var group in sources.GroupBy(n=>n))
        {
            long id=inv.FirstOrDefault(i=>i.Slot==group.Key).ItemId;
            if(id is not (490021205 or 490021206 or 490021207) ||
                !AllowedBagPosition(before,id,group.Key))return null;
            take.Add((0,group.Key,id,group.Count()));
        }
        var root=PrepareBagRemoval(before,take,out var bag);
        if(root==null)return null;
        uint target=(uint)RandomNumberGenerator.GetInt32(490021205,490021208);
        if(!PlaceInBag(before,bag,target,1,out var gain))return null;
        string? state=WriteReceivedItems(before,root.ToJsonString(),bag,newGrant:true);
        if(state==null || CrossedBagExpiry(before,started,bag))return null;
        var check=GetInventory(before with {StateJson=state});
        foreach(long id in new long[]{ticket,490021205,490021206,490021207})
            if(inv.Where(i=>i.ItemId==id).Sum(i=>i.Count)-take.Where(i=>i.Item3==id).Sum(i=>i.Item4)+
                (target==id?1:0)!=check.Where(i=>i.ItemId==id).Sum(i=>i.Count))return null;
        slot=checked((ushort)gain.Slot);
        item=target;
        return CommitCharacterState(before,state);
    }
}

public sealed partial class GameServer
{
    private async Task HandleOzmaChangeAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        CharRow? saved=null;
        string reason="请在普通城镇选择原装备和对应的变换器。";
        // 同一帧重发时不再变换第二次。
        bool repeat=before!=null && GoodsReplay(s,before.Id,874,body);
        ushort slot=0;
        // 0x390E96, 0x395EC6. The fields are list, slot, original item, ticket slot.
        if(!repeat && body.Length==9 && body[0]==0 && before!=null && CurrentPlayer(s) &&
           s.Phase=="Town" && s.SpecialRunKind==0 && s.SpecialRunPartyId==0)
        {
            slot=BitConverter.ToUInt16(body,1);
            saved=_store.ConvertOzmaPiece(before,slot,BitConverter.ToUInt32(body,3),BitConverter.ToUInt16(body,7),out reason);
        }
        if(saved==null || before==null)
        {
            await SendAsync(stream,s,1,874,Packets.Fail(22),"ozma-change-denied");
            if(!repeat && before!=null)await ActivityFeedbackAsync(stream,s,reason);
            return;
        }
        GoodsReplay(s,saved.Id,874,body,commit:true);
        ApplyTicketRow(s,saved);
        await SendCraftChangesAsync(stream,s,before);
        // No secondary choice window. The receiver obtains the new row by slot.
        await SendAsync(stream,s,1,874,[1,0,0,..BitConverter.GetBytes(slot)],"ozma-change");
    }

    private async Task HandleOzmaPatternsAsync(Stream stream,GameSession s,byte[] body)
    {
        // 009BDD0B sends a 25-byte block inside the outer frame. The three
        // u16 slots start at +13. The store still accepts exactly 12 bytes.
        var frame=body;
        if(body.Length==25)body=body[13..];
        var before=s.Selected;
        bool repeat=before!=null && GoodsReplay(s,before.Id,1902,frame);
        ushort slot=0;uint item=0;
        var saved=!repeat && before!=null && StandardEquipmentTown(s)
            ? _store.ConvertOzmaPatterns(before,body,out slot,out item) : null;
        if(saved==null || before==null)
        {
            await SendAsync(stream,s,1,1902,Packets.Fail(20),"ozma-pattern-denied");
            if(!repeat && before!=null)await ActivityFeedbackAsync(stream,s,"请在普通频道城镇使用黑色大地纹样变换器，放入3个未锁定的纹样。");
            return;
        }
        GoodsReplay(s,saved.Id,1902,frame,commit:true);
        ApplyTicketRow(s,saved);
        await SendCraftChangesAsync(stream,s,before);
        await SendAsync(stream,s,1,1902,[1,..BitConverter.GetBytes(slot),..BitConverter.GetBytes(item),3],"ozma-pattern");
    }
}
