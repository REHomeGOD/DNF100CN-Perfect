#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal sealed record CardOutcome(CharRow Row, int Slot, int Item, int Count,
        byte Stage, byte Previous, bool Success);

    // 升过级的怪物卡仍是原卡号，单独占一格。沿用每格的打造数据，以便背包、整理、
    // 两个金库和装备附魔传递同一份等级。基础卡继续按原背包规则叠放。
    internal static bool RankedCard(CharRow row, int slot, long item) =>
        EnchantCards.Items.ContainsKey(item) &&
        GetCraftState(row).GetValueOrDefault(slot) is {EnchantStage: >0} mark && mark.Item==item;

    private static bool CardSlotOccupied(JsonObject state, int slot, long item) =>
        EnchantCards.Items.ContainsKey(item) && state["equipment_craft"]?[slot.ToString()]!=null;

    private static bool CardStateValid(Dictionary<int,CraftState> marks, int slot, long item,
        long count, MonsterCardsCN.Rule rule, out byte stage)
    {
        stage=0;
        if (!marks.TryGetValue(slot,out var mark)) return true;
        if (mark==null || mark.Item!=item || count!=1 || mark.EnchantStage==0 ||
            mark.EnchantStage>rule.MaxStage || mark!=new CraftState(item,EnchantStage:mark.EnchantStage)) return false;
        stage=mark.EnchantStage;
        return true;
    }

    internal CardOutcome? UseMonsterCards(CharRow row, bool bind, int source, int[] picks)
    {
        var started=DateTimeOffset.UtcNow;
        if (bind ? picks.Length is <2 or >5 : picks.Length is <1 or >3) return null;
        var bag=GetInventory(row);
        if (bag.Select(i=>i.Slot).Distinct().Count()!=bag.Count) return null;
        var bySlot=bag.ToDictionary(i=>i.Slot);
        var initial=JsonNode.Parse(row.StateJson)!.AsObject();
        var marks=GetCraftState(row);
        if (!bySlot.TryGetValue(source,out var first) || first.Count is <=0 or >int.MaxValue ||
            !AllowedBagPosition(row,first.ItemId,source) || LockedForCraft(initial,source)) return null;

        int tool=MonsterCardsCN.Tool(first.ItemId), grade=-1;
        bool tower=tool>=3, guaranteed=false;
        byte previous=0;
        if (bind)
        {
            if (tool<0 || marks.ContainsKey(source)) return null;
            if (tower) grade=tool-3;
        }
        else
        {
            if (!MonsterCardsCN.Cards.TryGetValue(first.ItemId,out var target) ||
                target.MaxStage==0 || !CardStateValid(marks,source,first.ItemId,first.Count,target,out previous) ||
                previous>=target.MaxStage) return null;
            grade=target.Rarity;
        }

        // 01F8E930 会把同一格的多张卡连续填入界面。每个位置累加用量，
        // 升级目标另留 1 张，不能同时作为材料扣掉。
        var debit=new List<(uint Reason,int Slot,long TemplateId,long Count)>();
        if (bind) debit.Add((0u,source,first.ItemId,1));
        foreach (var group in picks.GroupBy(slot=>slot))
        {
            int slot=group.Key, amount=group.Count();
            if (!bySlot.TryGetValue(slot,out var card) || card.Count>int.MaxValue ||
                card.Count < amount+(source==slot ? 1 : 0) || !AllowedBagPosition(row,card.ItemId,slot) ||
                !MonsterCardsCN.Cards.TryGetValue(card.ItemId,out var rule) ||
                !CardStateValid(marks,slot,card.ItemId,card.Count,rule,out _) ||
                bind && !rule.Bind) return null;
            if (grade<0) grade=rule.Rarity;
            if (grade!=rule.Rarity) return null;
            if (rule.Guaranteed)
            {
                // 013E09D0、013E2473、013E5236，升级专用卡独占一个材料位。
                if (picks.Length!=1) return null;
                guaranteed=true;
            }
            debit.Add((0u,slot,card.ItemId,amount));
        }
        if (bind && (grade is <0 or >3 || tower && grade==3 ||
            picks.Length>MonsterCardsCN.Pools[(tower ? 4 : 0)+grade].Limit)) return null;
        int chance=guaranteed ? 100 : MonsterCardsCN.UpgradeChance(grade,picks.Length);
        if (!bind && chance<=0) return null;
        var root=PrepareBagRemoval(row,debit,out var next);
        if (root==null) return null;

        // 在抽取之前确保有足够位置，避免背包只容得下某一结果时无损筛选产物。
        int slotOut=source, itemOut=(int)first.ItemId, amountOut=1;
        int index=next.FindIndex(i=>i.Slot==source);
        if (!bind && index<0) return null;
        if (bind || next[index].Count>1)
        {
            var range=BagRange(row,3619);
            if (range.Start!=233) return null;
            slotOut=Enumerable.Range(range.Start,range.End-range.Start+1).FirstOrDefault(
                slot=>!next.Any(i=>i.Slot==slot) && !LockedForCraft(root,slot),-1);
            if (slotOut<0) return null;
        }

        byte stage=previous;
        bool success;
        if (bind)
        {
            itemOut=MonsterCardsCN.Draw(tower,grade,picks.Length,out success);
            if (CategoryRange(itemOut).Start!=233 ||
                !PlaceInBag(row,next,itemOut,1,out var placed)) return null;
            slotOut=placed.Slot;
            amountOut=checked((int)placed.Count);
        }
        else
        {
            success=chance>=100 || Random.Shared.Next(100)<chance;
            if (success)
            {
                stage++;
                if (slotOut!=source)
                {
                    if (!ConsumeCraft(next,source,itemOut,1)) return null;
                    next.Add((slotOut,itemOut,1));
                }
            }
            else slotOut=source;
        }

        var state=WriteReceivedItems(row,root.ToJsonString(),next);
        if (state==null) return null;
        if (!bind && success)
        {
            var updated=JsonNode.Parse(state)!.AsObject();
            if ((updated["equipment_craft"]??=new JsonObject()) is not JsonObject records) return null;
            records[slotOut.ToString()]=JsonSerializer.SerializeToNode(new CraftState(itemOut,EnchantStage:stage));
            state=updated.ToJsonString();
        }
        var plan=row with {StateJson=state};
        var result=GetInventory(plan).FirstOrDefault(i=>i.Slot==slotOut);
        if (result.ItemId!=itemOut || result.Count<1 || (bind && result.Count!=amountOut) ||
            !MonsterCardsCN.Cards.TryGetValue(itemOut,out var outcome) ||
            !CardStateValid(GetCraftState(plan),slotOut,itemOut,result.Count,outcome,out byte actual) ||
            actual!=stage || CrossedBagExpiry(row,started,next)) return null;
        var saved=CommitCharacterState(row,state);
        return saved==null ? null : new(saved,slotOut,itemOut,amountOut,stage,previous,success);
    }
}

public sealed partial class GameServer
{
    private async Task HandleMonsterCardsAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        // C406 写合成器格、张数、各卡片格。C595 每格前另写容器 0。
        bool bind=op==406;
        int header=bind ? 3 : 4, stride=bind ? 2 : 3;
        var before=s.Selected;
        CharStore.CardOutcome? result=null;
        int source=0;
        int[] picks=[];
        if (before!=null && CurrentPlayer(s) && s.Phase=="Town" &&
            body.Length>=header && (bind || body[0]==0) &&
            body.Length==header+stride*body[header-1] &&
            body[header-1] is >=1 and <=5 && !GoodsReplay(s,before.Id,op,body))
        {
            source=BitConverter.ToUInt16(body,header-3);
            picks=new int[body[header-1]];
            bool valid=SupplySlotAvailable(s,source);
            for (int i=0;i<picks.Length && valid;i++)
            {
                int p=header+i*stride;
                picks[i]=BitConverter.ToUInt16(body,p+stride-2);
                valid=(bind || body[p]==0) && SupplySlotAvailable(s,picks[i]);
            }
            if (valid && CurrentPlayer(s) && s.Selected==before)
                result=_store.UseMonsterCards(before,bind,source,picks);
        }
        if (result==null || before==null)
        {
            await SendAsync(stream,s,1,op,Packets.Fail(20),"monster-card-rejected");
            return;
        }
        GoodsReplay(s,before.Id,op,body,true);
        ApplyTicketRow(s,result.Row);
        var answer=new List<byte>{1};
        if (bind)
        {
            // 01F8ADA0 先从本地背包取原卡图像，按张移除，再读结果。必须先于 N14。
            Wire.PutU16(answer,(ushort)source);
            answer.Add((byte)picks.Length);
            foreach (int slot in picks) Wire.PutU16(answer,(ushort)slot);
            answer.Add(1);
            Wire.PutU16(answer,(ushort)result.Slot);
            Wire.PutU32(answer,(uint)result.Item);
            Wire.PutU32(answer,(uint)result.Count);
            answer.Add(result.Stage);
            answer.Add(result.Success ? (byte)1 : (byte)0);
        }
        else
        {
            // 013DB0E0 依次读成败、卡号、当前级和原级，01F95460 读前三项。
            answer.Add(result.Success ? (byte)1 : (byte)0);
            Wire.PutU32(answer,(uint)result.Item);
            answer.Add(result.Stage);
            answer.Add(result.Previous);
        }
        await SendAsync(stream,s,1,op,answer.ToArray(),"monster-card-result");
        await SendCraftChangesAsync(stream,s,before,result.Slot);
        _log.Write($"DIAG card op={op} char={before.Id} source={source} input={picks.Length} result={result.Item} slot={result.Slot} stage={result.Stage} success={result.Success}");
    }
}
