using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // CN100 chn_couple_benefit_03 and chn_explain_10002901.
    // 10002606 is a display currency retrieved from the relationship, never a bag cost.
    internal const int WeddingPointCap=999;
    internal static int WeddingPoints(CharRow row)
    {
        var node=JsonNode.Parse(row.StateJson)?["wedding_points"];
        return node is JsonValue v && v.TryGetValue<int>(out var points)
            ? Math.Clamp(points,0,WeddingPointCap) : 0;
    }

    private static bool ReadWeddingBalance(JsonObject root,out int balance)
    {
        balance=0;
        return !root.ContainsKey("wedding_points") ||
            root["wedding_points"] is JsonValue v && v.TryGetValue<int>(out balance)
                && balance is >=0 and <=WeddingPointCap;
    }

    internal CharRow LoginWeddingPoint(CharRow row,DateTimeOffset now)
    {
        if (!WeddingMarried(row) || WeddingPartner(row)==null) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (!ReadWeddingBalance(root,out int old)) return null;
        string today=FatigueDay(now);
        if (root["wedding_points_day"] is {} stamp)
        {
            if (stamp is not JsonValue v || !v.TryGetValue<string>(out string day)) return null;
            if (string.CompareOrdinal(day,today)>=0) return row;
        }
        // Even at cap, consume this day's login opportunity before any spending.
        root["wedding_points_day"]=today;
        root["wedding_points"]=Math.Min(WeddingPointCap,old+1);
        return CommitCharacterState(row,root.ToJsonString());
    }

    internal CharRow ConvertWeddingPoint(CharRow row,int slot,out string message)
    {
        message="请核对心意通所在格和锁定状态，未扣道具。";
        if (!WeddingMarried(row) || WeddingPartner(row)==null)
        {
            message="只有已婚角色才能增加心意点，心意通已保留。";
            return null;
        }
        var inv=GetInventory(row);
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        // The other [love point item] 490706238 was valid until 2020-05-21 06:00.
        // Its 520-point face value is not a substitute for an active item.
        if (inv.Any(i=>i.Slot==slot && i.ItemId==490706238))
        {
            message="绽放的心意点礼盒已于 2020 年 5 月 21 日到期，未扣礼盒。";
            return null;
        }
        if (!ReadWeddingBalance(root,out int old) ||
            !AllowedBagPosition(row,10002901,slot) || LockedForCraft(root,slot) ||
            inv.Count(i=>i.Slot==slot)!=1 || !ConsumeCraft(inv,slot,10002901,1)) return null;
        if (old>=WeddingPointCap)
        {
            message="心意点已达 999 点上限，心意通已保留。";
            return null;
        }
        if (!inv.Any(i=>i.Slot==slot) && !ClearBagPosition(root,row,slot,false)) return null;
        root["wedding_points"]=old+1;
        var state=WriteReceivedItems(row,root.ToJsonString(),inv,newGrant:true);
        message="心意点保存失败，未扣心意通。";
        return state==null ? null : CommitCharacterState(row,state);
    }

    // chn_mago_normal.shp, STK [price] and [need material] 10002606.
    // Match by item code. Two of the translated upgrade descriptions are reversed.
    internal NpcBuyResult BuyWeddingGoods(CharRow row,uint item,uint qty,out string reason)
    {
        reason="请核对云清商店中的商品和数量，未扣金币或心意点。";
        if (!WeddingMarried(row) || WeddingPartner(row)==null || qty is 0 or >1000) return null;
        (int price,int points)=item switch
        {
            10002609 => (100000,0),
            10002611 => (500000,50),
            10002612 => (1000000,300),
            10002613 => (3500000,500),
            10002614 => (8000000,800),
            10002615 => (12000000,999),
            >=10002765 and <=10002768 => (10000,0),
            _ => (0,0)
        };
        if (price==0 || qty>StackCapacity(item)) return null;
        long total=(long)price*qty;
        long debit=(long)points*qty;
        int gold=GetGold(row);
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (!ReadWeddingBalance(root,out int old) || total>gold || debit>old)
        {
            reason=$"云清 · 本次需要 {total} 金币和 {debit} 心意点，余额不足或不可用，未扣款。";
            return null;
        }
        var inv=GetInventory(row);
        reason="请检查背包空间和道具锁，未扣金币或心意点。";
        if (!PlaceInBag(row,inv,item,qty,out var grant) || LockedForCraft(root,grant.Slot) ||
            !AllowedBagPosition(row,item,grant.Slot) || grant.Count>StackCapacity(item)) return null;
        root["gold"]=gold-(int)total;
        root["wedding_points"]=old-(int)debit;
        var state=WriteReceivedItems(row,root.ToJsonString(),inv,newGrant:true);
        reason="购买未能保存，未扣金币或心意点。";
        var updated=state==null ? null : CommitCharacterState(row,state);
        return updated==null ? null : new(updated,grant.Slot,item,grant.Count);
    }
}

public sealed partial class GameServer
{
    private async Task SendWeddingPointsAsync(Stream stream,GameSession s,CharRow row)
    {
        var data=new List<byte>(8);
        // N994 uses the 16-bit character value published by C4, widened to a dword.
        Wire.PutU32(data,(uint)(ushort)row.Id);
        Wire.PutU32(data,(uint)CharStore.WeddingPoints(row));
        await SendAsync(stream,s,0,994,data.ToArray(),"wedding-points994");
    }

    private async Task RefreshWeddingPointsAsync(Stream stream,GameSession s)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} before) return;
        // 02AC9B61 clears all 40 slots before reading count and the reserved
        // tail. A new character must not inherit the previous cabinet view.
        await SendAsync(stream,s,0,1000,new byte[8],"wedding-clear-cabinet1000");
        if (CharStore.WeddingMarried(before) && _store.WeddingPartner(before)!=null)
        {
            var row=_store.LoginWeddingPoint(before,DateTimeOffset.UtcNow);
            if (row!=null && row!=before) ApplyTicketRow(s,row);
            await SendWeddingPointsAsync(stream,s,row??before);
            if (row==null) await ActivityFeedbackAsync(stream,s,"心意点未能更新，请重新登录。");
        }
        await SendWeddingRelationAsync(stream,s);
        await SendWeddingLayoutAsync(stream,s,true);
        await SendWeddingCapsuleStateAsync(stream,s);
    }

    private async Task UseWeddingPointAsync(Stream stream,GameSession s,byte[] body)
    {
        const ushort op=1031;
        string message="请在城镇重新选择心意通，未扣道具。";
        if (CurrentPlayer(s) && s.Phase=="Town" && body.Length==17 && s.Selected is {} before)
        {
            // 035BDB26 stores a single slot dword at +13 in a 17-byte block.
            // The other bytes carry no trusted item, count, identity or credit value.
            byte[] key=body.AsSpan(13,4).ToArray();
            int slot=BitConverter.ToInt32(key,0);
            if (GoodsReplay(s,before.Id,op,key))
                message="这次心意通使用已经处理，请检查余额。";
            else if (_store.ConvertWeddingPoint(before,slot,out message) is {} after)
            {
                GoodsReplay(s,before.Id,op,key,true);
                ApplyTicketRow(s,after);
                await SendAsync(stream,s,1,op,new byte[]{1,0,0,0,0},"wedding-point1031");
                await SendCraftChangesAsync(stream,s,before);
                await SendWeddingPointsAsync(stream,s,after);
                await ActivityFeedbackAsync(stream,s,$"心意点 +1，当前 {CharStore.WeddingPoints(after)}/999。");
                return;
            }
        }
        await SendAsync(stream,s,1,op,Packets.Fail(20),"wedding-point-denied1031");
        if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,message);
    }

    private CharStore.NpcBuyResult BuyAtYunqing(GameSession s,CharRow before,uint npc,uint shop,
        uint item,uint qty,byte[] body,out string reason)
    {
        reason="请在自己的婚房靠近云清后购买，未扣金币或心意点。";
        if (npc!=20011 || shop is not (1206 or 1207) || !WeddingAccess(s) || s.PartyId!=0 ||
            s.Town!=101 || s.Area!=0 || Math.Abs((long)s.X-954)>150 || Math.Abs((long)s.Y-303)>100 ||
            s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0 || IsAnyRaidChannel(s)) return null;
        if (GoodsReplay(s,before.Id,21,body))
        {
            reason="该笔购买已处理，请检查背包和心意点。";
            return null;
        }
        var result=shop==1206 ? _store.BuyWeddingDecor(before,item,qty,out reason) :
            _store.BuyWeddingGoods(before,item,qty,out reason);
        if (result!=null) GoodsReplay(s,before.Id,21,body,true);
        return result;
    }
}
