#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 黑色大地纹样 490021205..7，每种最多刻 3 阶。
    private static bool ReadOzmaPatterns(JsonObject root,out byte[] stages)
    {
        stages=new byte[3];
        if (!root.TryGetPropertyValue("ozma_pattern_stages",out var node)) return true;
        if (node is not JsonArray { Count:3 } saved) return false;
        for (int i=0;i<3;i++)
        {
            if (saved[i] is not JsonValue v || !v.TryGetValue<int>(out int stage) || stage is <0 or >3) return false;
            stages[i]=(byte)stage;
        }
        return true;
    }

    internal static byte[] OzmaPatternStages(CharRow? row)
    {
        try
        {
            if (row!=null && JsonNode.Parse(row.StateJson) is JsonObject root && ReadOzmaPatterns(root,out var stages))
                return stages;
        }
        catch (JsonException) { }
        return new byte[3];
    }

    internal CharRow? InscribeOzmaPattern(CharRow before,ushort slot,long item)
    {
        var started=DateTimeOffset.UtcNow;
        if (PostgresUp || item is <490021205 or >490021207 || !AllowedBagPosition(before,item,slot)) return null;
        int kind=(int)(item-490021205);
        var root=PrepareBagRemoval(before,[(0u,(int)slot,item,1L)],out var bag);
        if (root==null || !ReadOzmaPatterns(root,out var stages) || stages[kind]>=3) return null;
        stages[kind]++;
        root["ozma_pattern_stages"]=new JsonArray((int)stages[0],(int)stages[1],(int)stages[2]);
        string? state=WriteReceivedItems(before,root.ToJsonString(),bag);
        if (state==null) return null;
        var check=before with {StateJson=state};
        if (!OzmaPatternStages(check).SequenceEqual(stages) ||
            !GetInventory(check).OrderBy(i=>i.Slot).SequenceEqual(bag.OrderBy(i=>i.Slot)) ||
            CrossedBagExpiry(before,started,bag)) return null;
        return CommitCharacterState(before,state);
    }

    // C1847 轮回印笼：三件没有加工过的希洛克装备换成指定套装的一件，放回第一格。
    internal CharRow? RecycleSiroco(CharRow before,ushort[] slots,int payment,ushort choice,out uint result)
    {
        result=0;
        var started=DateTimeOffset.UtcNow;
        const long ticket=EpicChoiceCN.Reincarnation;
        var pool=OzmaChange.SirocoSet(choice);
        if (PostgresUp || before.Level<1 || pool.Length!=3 || slots.Length!=3 || slots.Distinct().Count()!=3 ||
            slots.Any(n=>n==payment) || !AllowedBagPosition(before,ticket,payment)) return null;
        var inv=GetInventory(before);
        var support=SkillSwitchCN.Read(before);
        if (support==null || support.Parts.Any(p=>p.List==0 && slots.Any(n=>n==p.Slot))) return null;
        var marks=GetCraftState(before);
        var abilities=GetChangeAbility(before);
        var unsealed=GetUnsealed(before);
        var take=new List<(uint List,int Slot,long Item,long Count)> {(0,payment,ticket,1)};
        foreach (int slot in slots)
        {
            var piece=inv.FirstOrDefault(i=>i.Slot==slot);
            if (piece.Count!=1 || !EpicChoiceCN.SirocoInput(piece.ItemId) || !AllowedBagPosition(before,piece.ItemId,slot) ||
                abilities.ContainsKey(slot) || unsealed.ContainsKey(slot)) return null;
            var mark=marks.GetValueOrDefault(slot)??new CraftState(piece.ItemId);
            if (mark.Item!=piece.ItemId || mark.PurifiedSoul || mark.NoDisassembly || mark.NoEpicExchange ||
                mark.Fusion!=null || mark.Inherited || mark.GrowthUntil!=0 || mark.PrivilegeLease!=0 ||
                mark.Emblems is { Length:>0 } || !string.IsNullOrEmpty(mark.Gems) || !string.IsNullOrEmpty(mark.Myth) ||
                mark.Forge!=0) return null;
            take.Add((0,slot,piece.ItemId,1));
        }
        var root=PrepareBagRemoval(before,take,out var bag);
        if (root==null) return null;
        int target=slots[0];
        uint output=pool[RandomNumberGenerator.GetInt32(pool.Length)];
        if (!AllowedBagPosition(before,output,target)) return null;
        bag.Add((target,output,1));
        string? state=WriteReceivedItems(before,root.ToJsonString(),bag,newGrant:true);
        if (state==null || CrossedBagExpiry(before,started,inv)) return null;
        if (RepairCatalog.MaxDurability((int)output) is >0 and var full) state=WithDurability(state,target,full);
        int quality=RandomNumberGenerator.GetInt32(101);
        var made=new CraftState(output,Quality:quality==100 ? 999999998u : (uint)(999999893+quality));
        var next=GetCraftState(before with {StateJson=state});
        next[target]=made;
        state=WithCraftState(state,next);
        var row=before with {StateJson=state};
        var after=GetInventory(row);
        var saved=GetCraftState(row);
        if (!after.OrderBy(i=>i.Slot).SequenceEqual(bag.OrderBy(i=>i.Slot)) || saved.GetValueOrDefault(target)!=made ||
            saved.ContainsKey(slots[1]) || saved.ContainsKey(slots[2]) ||
            inv.Where(i=>i.ItemId==ticket).Sum(i=>i.Count)-after.Where(i=>i.ItemId==ticket).Sum(i=>i.Count)!=1 ||
            inv.Count(i=>EpicChoiceCN.SirocoInput(i.ItemId))-after.Count(i=>EpicChoiceCN.SirocoInput(i.ItemId))!=2) return null;
        var done=CommitCharacterState(before,state);
        if (done!=null) result=output;
        return done;
    }
}

public sealed partial class GameServer
{
    // 赛丽亚旅馆的土罐商店只接受下列四种，其余回普通城镇使用。
    private bool RaidConverterReady(GameSession s,long ticket,int slot) =>
        PortableEquipmentReady(s,ticket,slot) &&
        (ticket is 490021213 or EpicChoiceCN.Reincarnation or 490708136 or 490709184 || !DestinyCN.AtInn(s));

    // 右键只打开窗口，真正消耗由 874、1847、1902 和 1937 完成。
    private async Task<bool> TryOpenRaidConverterAsync(Stream stream,GameSession s,long ticket,ushort slot,byte[] body)
    {
        if (ticket is not (490021213 or EpicChoiceCN.Reincarnation) && !OzmaChange.RandomTool(ticket) &&
            !EpicChoiceCN.ChoiceTool(ticket)) return false;
        if (!RaidConverterReady(s,ticket,slot))
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"raid-change-unavailable44");
            await ActivityFeedbackAsync(stream,s,"请在普通频道的城镇使用背包里未锁定的装备变换器。");
            return true;
        }
        await SendGrowthUseAckAsync(stream,s,slot,ticket,body);
        await SendGrowthSupplyAsync(stream,s,slot,ticket);
        return true;
    }

    private async Task HandleSirocoSetConverterAsync(Stream stream,GameSession s,byte[] body)
    {
        const ushort op=1847;
        var frame=body;
        if (body.Length==23) body=body[13..];
        var before=s.Selected;
        bool repeat=before!=null && GoodsReplay(s,before.Id,op,frame);
        if (body.Length==10 && before!=null && !repeat)
        {
            ushort[] slots=[BitConverter.ToUInt16(body,0),BitConverter.ToUInt16(body,2),BitConverter.ToUInt16(body,4)];
            ushort payment=BitConverter.ToUInt16(body,6),choice=BitConverter.ToUInt16(body,8);
            uint item=0;
            var saved=RaidConverterReady(s,EpicChoiceCN.Reincarnation,payment)
                ? _store.RecycleSiroco(before,slots,payment,choice,out item) : null;
            if (saved!=null)
            {
                GoodsReplay(s,saved.Id,op,frame,commit:true);
                ApplyTicketRow(s,saved);
                await SendCraftChangesAsync(stream,s,before,slots[0]);
                await SendAsync(stream,s,1,op,[1,..BitConverter.GetBytes(slots[0]),..BitConverter.GetBytes(item),
                    ..BitConverter.GetBytes(choice)],"siroco-set-converter");
                return;
            }
        }
        await SendAsync(stream,s,1,op,Packets.Fail(20),"siroco-set-denied");
        if (!repeat && before!=null)
            await ActivityFeedbackAsync(stream,s,"请放入 3 件未锁定、未融合且没有徽章的希洛克装备，原装备和印笼已保留。");
    }

    private async Task<bool> TryOzmaPatternAsync(Stream stream,GameSession s,byte[] body)
    {
        const uint action=292;
        if (body.Length!=19 || s.Selected is not {} before || BitConverter.ToUInt32(body,7)!=action) return false;
        ushort slot=BitConverter.ToUInt16(body,0);
        long item=CharStore.GetInventory(before).FirstOrDefault(i=>i.Slot==slot).ItemId;
        var saved=item is >=490021205 and <=490021207 && body[2]==0 && BitConverter.ToUInt32(body,3)==0 &&
            BitConverter.ToUInt32(body,11)==0 && BitConverter.ToUInt32(body,15)==0 && before.AccountId==s.Account &&
            PortableEquipmentReady(s,item,slot) && !GoodsReplay(s,before.Id,507,body)
            ? _store.InscribeOzmaPattern(before,slot,item) : null;
        if (saved==null)
        {
            await SendTicket507FailAsync(stream,s,slot,action);
            return true;
        }
        GoodsReplay(s,saved.Id,507,body,commit:true);
        ApplyTicketRow(s,saved);
        var ack=new byte[8];
        ack[0]=1;
        BitConverter.GetBytes(slot).CopyTo(ack,1);
        BitConverter.GetBytes(action).CopyTo(ack,4);
        await SendAsync(stream,s,1,507,ack,"ozma-inscribe507");
        await SendGrowthSupplyAsync(stream,s,slot,item);
        await SendAsync(stream,s,0,2070,CharStore.OzmaPatternStages(saved),"ozma-inscribe2070");
        return true;
    }

    private static void WriteOzmaPatternSummary(byte[] summary,CharRow? row)
    {
        if (summary.Length>=145) CharStore.OzmaPatternStages(row).CopyTo(summary,142);
    }
}
