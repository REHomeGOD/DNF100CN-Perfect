#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // NPC 604, shop 260. Fixed boxes have character limits. The other
    // supported offers use the individual source materials below.
    internal NpcBuyResult? BuyEmpireArenaItem(CharRow row,uint item,uint quantity)
    {
        if(PostgresUp || row.Level<EmpireArenaCN.Level || !EmpireArenaCN.Goods(item) ||
           quantity is 0 or >ushort.MaxValue || quantity>StackCapacity(item)) return null;
        if(ArenaShopCN.AdditionalOffer(item) is {} offer2)
            return BuyArenaExchange(row,item,(int)quantity,offer2);
        if(!GiftCatalog.Contains(item)) return null;

        const int limit=50;
        const string first="dtt_shop_10304535", second="dtt_shop_10307676";
        (long Material,int Cost,string Counter,bool Refund) offer=item switch
        {
            10304535 => (10304533,15,first,false),
            10304575 => (10304535,1,first,true),
            10307676 => (10304532,16,second,false),
            10307678 => (10307676,1,second,true),
            _ => default
        };
        int count=(int)quantity;
        long remaining=(long)count*offer.Cost;
        var costs=new List<(uint Reason,int Slot,long TemplateId,long Count)>();
        foreach(var entry in GetInventory(row).OrderBy(e=>e.Slot))
        {
            if(entry.ItemId!=offer.Material || entry.Count<1 ||
               !AllowedBagPosition(row,offer.Material,entry.Slot) || LockedInBag(row,entry.Slot)) continue;
            long take=Math.Min(remaining,entry.Count);
            costs.Add((0,entry.Slot,offer.Material,take));
            remaining-=take;
            if(remaining==0) break;
        }
        if(remaining!=0 || PrepareBagRemoval(row,costs,out var after) is not {} root) return null;
        int used=0;
        if(root[offer.Counter] is {} value && (value is not JsonValue number ||
           !number.TryGetValue<int>(out used) || used is <0 or >limit)) return null;
        if(!offer.Refund && count>limit-used) return null;
        // These boxes are tradeable. A genuine return restores at most
        // the character's own prior purchases and never creates extra quota.
        root[offer.Counter]=offer.Refund ? Math.Max(0,used-count) : used+count;
        if(!PlaceInBag(row,after,item,count,out var target) || LockedInBag(row,target.Slot)) return null;
        string? state=WriteReceivedItems(row,root.ToJsonString(),after,newGrant:true);
        if(state==null || !GetInventory(row with {StateJson=state}).OrderBy(e=>e.Slot)
            .SequenceEqual(after.OrderBy(e=>e.Slot))) return null;
        return CommitCharacterState(row,state) is {} saved
            ? new NpcBuyResult(saved,target.Slot,item,target.Count) : null;
    }
}
