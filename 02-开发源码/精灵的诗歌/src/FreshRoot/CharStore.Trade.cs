#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal sealed record TradeLine(int Slot,long Item,long Count);

    // Player trade settlement: both characters' new states are planned
    // first (offer removal + received placement + gold), then written
    // in one staged FileDb save, so a failure on either side changes
    // nothing. Offers are virtual until this point; items never leave
    // the bag during the trade window, so cancel/disconnect needs no
    // refund path. Eligibility mirrors the listing rules: locked,
    // crafted/unsealed/change-ability gear and account/character-bound
    // items cannot trade.
    internal static bool TradeEligible(CharRow row,TradeLine line,out string reason)
    {
        reason="";
        var held=GetInventory(row).FirstOrDefault(i=>i.Slot==line.Slot);
        if(held.ItemId!=line.Item||held.Count<line.Count||line.Count<=0)
        {reason="物品已不在背包。";return false;}
        if(LockedInBag(row,line.Slot)){reason="物品已锁定。";return false;}
        bool unsealed=GetUnsealed(row).ContainsKey(line.Slot);
        if(!AccountCargoPolicy.Tradable(line.Item,unsealed))
        {reason="该物品不可交易。";return false;}
        if(CategoryRange(line.Item).Start==9)
        {
            if(line.Count!=1||unsealed||GetCraftState(row).ContainsKey(line.Slot)||
                GetChangeAbility(row).ContainsKey(line.Slot))
            {reason="已打造/开封的装备不可交易。";return false;}
        }
        if(IsPetTabItem(line.Item)||IsRune(line.Item)||IsTalisman(line.Item))
        {reason="该物品不可交易。";return false;}
        return true;
    }

    private string? PlanTradeSide(CharRow row,IReadOnlyList<TradeLine> give,long giveGold,
        IReadOnlyList<TradeLine> receive,long receiveGold,out string reason)
    {
        reason="";
        if(giveGold<0||receiveGold<0||giveGold>GetGold(row)){reason="金币不足。";return null;}
        foreach(var line in give)
            if(!TradeEligible(row,line,out reason))return null;
        var inv=GetInventory(row);
        foreach(var line in give)
        {
            int at=inv.FindIndex(i=>i.Slot==line.Slot);
            var old=inv[at];
            if(old.Count==line.Count)inv.RemoveAt(at);
            else inv[at]=(old.Slot,old.ItemId,old.Count-line.Count);
        }
        foreach(var line in receive)
            if(!PlaceInBag(row,inv,line.Item,line.Count,out _))
            {reason="对方背包空间不足。";return null;}
        var state=WriteReceivedItems(row,row.StateJson,inv);
        if(state==null){reason="背包状态异常。";return null;}
        long gold=(long)GetGold(row)-giveGold+receiveGold;
        if(gold<0||gold>int.MaxValue){reason="金币超出上限。";return null;}
        return WithGold(state,(int)gold);
    }

    internal (CharRow? A,CharRow? B,string Error) TradeSwap(
        CharRow a,IReadOnlyList<TradeLine> offerA,long goldA,
        CharRow b,IReadOnlyList<TradeLine> offerB,long goldB)
    {
        lock(_gate)
        {
            if(PostgresUp)return (null,null,"单机存储未就绪。");
            int ia=_file.Characters.FindIndex(c=>c.Id==a.Id&&c.AccountId==a.AccountId);
            int ib=_file.Characters.FindIndex(c=>c.Id==b.Id&&c.AccountId==b.AccountId);
            if(ia<0||ib<0||ia==ib||_file.Characters[ia]!=a||_file.Characters[ib]!=b)
                return (null,null,"角色资料已更新，请重新交易。");
            var stateA=PlanTradeSide(a,offerA,goldA,offerB,goldB,out var reasonA);
            if(stateA==null)return (null,null,reasonA);
            var stateB=PlanTradeSide(b,offerB,goldB,offerA,goldA,out var reasonB);
            if(stateB==null)return (null,null,reasonB);
            var next=_file.StageRoster();
            next.Characters[ia]=a with {StateJson=stateA};
            next.Characters[ib]=b with {StateJson=stateB};
            try{SaveFile(next);}
            catch(Exception e) when(e is System.IO.IOException or UnauthorizedAccessException)
            {return (null,null,"存档写入失败，交易未完成。");}
            return (next.Characters[ia],next.Characters[ib],"");
        }
    }
}
