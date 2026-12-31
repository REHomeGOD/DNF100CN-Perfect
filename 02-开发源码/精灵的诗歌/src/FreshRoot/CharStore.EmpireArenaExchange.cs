#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

internal static class ArenaShopCN
{
    // Beads and their five-way exchange boxes are different products.
    // The price is paid in full, from unlocked positions on this character.
    internal static (long Material,int Amount)[]? AdditionalOffer(uint item) => item switch
    {
        10304536 => [(10158964,90), (10304533,150)],
        10304537 => [(10158964,90), (10304533,150)],
        10304538 => [(10158964,90), (10304533,150)],
        10304539 => [(10158964,90), (10304533,150)],
        // The five original booster STKs all charge 525 decorations, once at exchange.
        >=10304540 and <=10304544 => [(10304532,525)],
        10304576 => [(10304536,1)],
        10304577 => [(10304537,1)],
        10304578 => [(10304538,1)],
        10304579 => [(10304539,1)],
        10304580 => [(10304540,1)],
        10304581 => [(10304541,1)],
        10304582 => [(10304542,1)],
        10304583 => [(10304543,1)],
        10304584 => [(10304544,1)],
        10304821 => [(10158964,10), (10304533,60)],
        10304822 => [(10158964,10), (10304533,60)],
        10304823 => [(10158964,10), (10304533,60)],
        10304824 => [(10158964,10), (10304533,60)],
        10304825 => [(10158964,90), (10304533,150)],
        10304826 => [(10158964,10), (10304533,60)],
        10304833 => [(10304821,1)],
        10304834 => [(10304822,1)],
        10304835 => [(10304823,1)],
        10304836 => [(10304824,1)],
        10304837 => [(10304826,1)],
        10304838 => [(10304825,1)],
        490009894 => [(490009888,1)],
        490009895 => [(490009889,1)],
        490009896 => [(490009890,1)],
        490009897 => [(490009891,1)],
        490009898 => [(490009892,1)],
        490009969 => [(10304533,450)],
        _ => null
    };

    internal static uint BeadCard(long item) => item switch
    {
        10304536 => 10304146,
        10304537 => 10304147,
        10304538 => 10304148,
        10304539 => 10304149,
        10304821 => 10304828,
        10304822 => 10304829,
        10304823 => 10304830,
        10304824 => 10304827,
        10304825 => 10304832,
        10304826 => 10304831,
        _ => 0
    };
}

public sealed partial class CharStore
{
    private NpcBuyResult? BuyArenaExchange(CharRow row,uint item,int quantity,
        (long Material,int Amount)[] price)
    {
        const uint jarBox=490009969;
        if(quantity<=0 || item==jarBox && quantity!=1 ||
           ArenaShopCN.BeadCard(item)==0 && !GiftCatalog.Contains(item)) return null;
        var costs=new List<(uint Reason,int Slot,long TemplateId,long Count)>();
        var bag=GetInventory(row);
        if(bag.Select(x=>x.Slot).Distinct().Count()!=bag.Count) return null;
        foreach(var (material,amount) in price)
        {
            long left=(long)quantity*amount;
            foreach(var stack in bag.OrderBy(e=>e.Slot))
            {
                if(stack.ItemId!=material || stack.Count<=0 ||
                   !AllowedBagPosition(row,material,stack.Slot) || LockedInBag(row,stack.Slot)) continue;
                long used=Math.Min(stack.Count,left);
                costs.Add((0,stack.Slot,material,used));
                left-=used;
                if(left==0) break;
            }
            if(left!=0) return null;
        }
        if(PrepareBagRemoval(row,costs,out var after) is not {} root ||
           !PlaceInBag(row,after,item,quantity,out var target) ||
           !AllowedBagPosition(row,item,target.Slot) || LockedInBag(row,target.Slot) ||
           target.Count>StackCapacity(item)) return null;
        string? state=WriteReceivedItems(row,root.ToJsonString(),after,newGrant:true);
        if(state==null || !GetInventory(row with {StateJson=state}).OrderBy(e=>e.Slot)
            .SequenceEqual(after.OrderBy(e=>e.Slot))) return null;

        CharRow? saved;
        if(item!=jarBox) saved=CommitCharacterState(row,state);
        else
        {
            // 490009969 is an account-wide monthly [purchase limit].
            // The five exchanges return the box, not a fresh monthly allowance.
            var at=DateTimeOffset.UtcNow;
            var month=CashShopMonth(at);
            saved=CommitService(row,at,current=>
            {
                if(month!=CashShopMonth(DateTimeOffset.UtcNow)) return null;
                var ledger=current.MonthlyCashPurchases is {} old
                    ? new Dictionary<long,string>(old) : new Dictionary<long,string>();
                if(ledger.TryGetValue(jarBox,out var previous) &&
                   string.CompareOrdinal(previous,month)>=0) return null;
                ledger[jarBox]=month;
                return new ServiceEdit(current with { MonthlyCashPurchases=ledger },state);
            });
        }
        return saved==null ? null : new NpcBuyResult(saved,target.Slot,item,target.Count);
    }
}
