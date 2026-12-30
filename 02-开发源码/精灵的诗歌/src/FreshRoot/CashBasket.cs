#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CN100.Mods;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal readonly record struct CashLine(CashShopCatalog.Offer Offer,bool Avatar,byte Period,byte Ability);

    // [buy restrict item] 362 106205 0 1 1. Only the 888 Cera offer is once per account.
    private const long PandaDiscountPack = 490711139;

    // 0293B399..0293B40C checks both permanent owls in this character's bag and personal vault.
    internal static bool IsShopOwl(long item) => item is 51 or 2660234;
    internal static bool OwlOrderConflict(CharRow row,int requested) =>
        requested>1 || GetInventory(row).Any(x=>x.Count>0 && IsShopOwl(x.ItemId)) ||
        GetPersonalCargo(row).Any(x=>x.Count>0 && IsShopOwl(x.ItemId));

    // Stock, balance and account limits form one transaction for both the
    // ordinary single-offer case and a basket with several different offers.
    private CharRow? SaveCashOrder(CharRow original,CharRow paid,
        IReadOnlyList<(CashShopCatalog.Offer Offer,int Quantity)> lines,long now)
    {
        var at=DateTimeOffset.FromUnixTimeSeconds(now);
        int owls=lines.Where(x=>IsShopOwl(x.Offer.Item)).Sum(x=>x.Quantity);
        if (owls>0 && OwlOrderConflict(original,owls)) return null;
        if (lines.Any(x=>FatiguePotions.CashShop(x.Offer.Item)) &&
            FatigueDay(at)!=FatigueDay(DateTimeOffset.UtcNow)) return null;
        if (!lines.Any(x=>x.Offer.Item==PandaDiscountPack ||
                         WeeklyCashBag(x.Offer.Item) || MonthlyCashProduct(x.Offer.Item)!=0))
            return CommitCharacterState(original,paid.StateJson);
        return CommitService(original,at,current=>
        {
            foreach (var (offer,quantity) in lines)
            {
                if (offer.Item==PandaDiscountPack)
                {
                    if (quantity!=1 || current.BoughtPandaDiscount ||
                        !CashShopCatalog.TryGet(106205,out var originalOffer) || offer!=originalOffer ||
                        !GiftCatalog.Contains(PandaDiscountPack)) return null;
                    current=current with { BoughtPandaDiscount=true };
                    continue;
                }
                var next=WeeklyCashBag(offer.Item) ? ReserveWeeklyCashBag(current,offer,quantity,now) :
                    MonthlyCashProduct(offer.Item)!=0 ? ReserveMonthlyCashBag(current,offer,quantity,now) : current;
                if (next==null) return null;
                current=next;
            }
            return new ServiceEdit(current,paid.StateJson);
        });
    }

    internal bool MonthlySoldOut(CharRow row,long item) =>
        MonthlyCashProduct(item) is >0 and var product &&
        ReadDevilService(row.AccountId)?.MonthlyCashPurchases?.GetValueOrDefault(product)==CashShopMonth(DateTimeOffset.UtcNow);

    internal string? CashLimitReason(CharRow row,long item,int requested)
    {
        if (item==CharacterRenameCard)
            return CharacterRenameLimit(row,requested,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        if (item==PandaDiscountPack)
        {
            if (ReadDevilService(row.AccountId)?.BoughtPandaDiscount==true)
                return "本账号已购买过888点券的胖萌熊猫装扮礼包。";
            return requested>1 ? "888点券的胖萌熊猫装扮礼包每个账号限购1份。" : null;
        }
        if (MonthlyCashProduct(item)!=0)
        {
            if (MonthlySoldOut(row,item)) return "本账号本月已购买过该限购商品，下月 1 日早上 6 点重置。";
            if (requested>1) return "此商品每账号每月限购 1 次，请调整数量。";
        }
        if (!WeeklyCashBag(item)) return null;
        int limit=item<=490710157 ? 2 : 1;
        var state=ReadDevilService(row.AccountId);
        int used=state?.WeeklyBagWeek==ShopWeek(DateTimeOffset.UtcNow) ? state.WeeklyBags?.GetValueOrDefault(item)??0 : 0;
        int left=limit-Math.Clamp(used,0,limit);
        if (left==0) return "本账号本周已买满该商品，下周一早上 6 点重置。";
        return requested>left ? $"本账号本周还可购买该商品 {left} 件，请调整数量。" : null;
    }

    internal CharRow? PurchaseBasket(CharRow row,List<CashLine> lines,long now,out string reason)
    {
        reason="请重新选择购物车内的商品和数量。";
        if(lines.Count is <2 or >32) return null;
        var next=row;
        var grants=new List<(CashShopCatalog.Offer,int)>();
        foreach(var line in lines)
        {
            var plan=PlanCashLine(next,line.Offer,1,-1,-1,line.Avatar,line.Period,line.Ability,now,out reason);
            if (plan==null) return null;
            next=plan.Row;
            grants.Add((line.Offer,1));
        }
        reason="订单未保存，请检查限购条件后重试。";
        return SaveCashOrder(row,next,grants,now);
    }
}

public sealed partial class GameServer
{
    private async Task DeclineCashAsync(Stream stream,GameSession s,uint product,string log,string reason)
    {
        await SendAsync(stream,s,1,64,Packets.CashShopRejected(Packets.CashShopExplained,product),log);
        if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,reason.TrimEnd('。')+"。本次未扣点券。");
    }

    private static bool SpecialPurchase(uint id, long item)
    {
        if (id is 100494 or 105773 or ElfResolveOrb.Product or 9002484 or 101098 or 102046 or 102531
              or >=100063 and <=100069 or 101062 or 101063 or >=103662 and <=103664 or >=104889 and <=104892
              or 1999001 or 1999002 || item==821) return true;
        var pass=BattlePassCatalog.Value;
        return item==pass.Certificate || item==pass.Package || CharStore.GoldContract(id).Item!=0 ||
            CharStore.AvatarExpansionTarget(item)>0 || CharStore.NameTagDays(id)!=0 ||
            Array.IndexOf(CharStore.AccountCargoSales,id)>=0 || CharStore.ServiceProduct(id) ||
            CharStore.DanjinSale(id).Item!=0 || ModRules.CollectionItem(id)!=0;
    }

    private async Task BuyMixedBasketAsync(Stream stream,GameSession s,byte[] body)
    {
        var products=Enumerable.Range(0,body[2]).Select(i=>BitConverter.ToUInt32(body,7+15*i)).ToArray();
        var row=s.Selected;
        async Task Fail(uint product,string hint,ushort error=Packets.CashShopExplained)
        {
            await SendAsync(stream,s,1,64,Packets.CashShopRejected(error,product,products.Length,products.Length),"mixed-cash-denied");
            await SendAsync(stream,s,0,53,Packets.CeraWallet53(row==null?0:CharStore.GetCera(row)),"mixed-balance");
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,hint.TrimEnd('。')+"，整单未扣点券。");
        }
        if (row==null || !CurrentPlayer(s) || s.Phase!="Town")
        { await Fail(products[0],"请回到城镇再购买");return; }
        var lines=new List<CharStore.CashLine>();
        long remaining=CharStore.GetCera(row);
        for (int i=0;i<products.Length;i++)
        {
            uint sale=products[i];
            if (CashShopCatalog.TryGet(sale,out var offer) && offer!=null)
            {
                if (SpecialPurchase(sale,offer.Item))
                { await Fail(sale,"扩展、契约和专属活动商品请单独购买");return; }
                if (CharStore.IsShopOwl(offer.Item) &&
                    CharStore.OwlOrderConflict(row,1+lines.Count(x=>CharStore.IsShopOwl(x.Offer.Item))))
                {
                    await Fail(sale,"同一角色只能持有一只无限猫头鹰，请检查背包、个人金库和购物车",
                        sale==101307 ? (ushort)8 : (ushort)Packets.CashShopExplained);
                    return;
                }
                if (_store.CashLimitReason(row,offer.Item,1+lines.Count(x=>x.Offer.Item==offer.Item)) is {} limit)
                { await Fail(sale,limit);return; }
                lines.Add(new(offer,false,0,0));
            }
            else if (CashShopCatalog.TryGetAvatar(sale,out var avatar) && avatar!=null &&
                avatar.Period is >=1 and <=3 && avatar.Period==body[6+i*15] && body[5+i*15]!=255)
                lines.Add(new(new(avatar.Item,1,avatar.Cera),true,avatar.Period,body[5+i*15]));
            else {await Fail(sale,"请重新选择商品、期限和属性");return;}
            if (lines[^1].Offer.Cera<=0){await Fail(sale,"商品价格不可用");return;}
            remaining-=lines[^1].Offer.Cera;
            if (remaining<0){await Fail(sale,"点券余额不足",11);return;}
        }
        var saved=_store.PurchaseBasket(row,lines,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),out string reason);
        if(saved==null){await Fail(products[0],reason);return;}
        ApplyTicketRow(s,saved);
        int elvenPacks=lines.Where(l=>!l.Avatar && l.Offer.Item==ElvenAriaPackItem && l.Offer.Count>0)
            .Sum(l=>(int)Math.Min(int.MaxValue,l.Offer.Count));
        if(elvenPacks>0)await GrantElvenAriaMultiBuyAsync(saved.Id,saved.AccountId,elvenPacks);
        await SendPurchaseRowsAsync(stream,s,products);
        if(lines.Any(l=>l.Avatar))await SendAvatarInventoryAsync(stream,s);
        if(lines.Any(l=>!l.Avatar && CharStore.ShopPetEgg(l.Offer.Item)))await SendPetsAsync(stream,s);
        if(lines.Any(l=>MedalDaphne.Dedicated(l.Offer.Item)))
            await SendAsync(stream,s,0,13,MedalInventory(saved),"mixed-medal13");
        if(lines.Any(l=>!l.Avatar && l.Offer.Item!=CharStore.CharacterRenameCard &&
            !CharStore.ShopPetEgg(l.Offer.Item) && !MedalDaphne.Dedicated(l.Offer.Item)))
            await SendItemMain13Async(stream,s);
        await SendAsync(stream,s,0,53,Packets.CeraWallet53(CharStore.GetCera(saved)),"mixed-balance");
        if(lines.Any(l=>!l.Avatar && l.Offer.Item==CharStore.CharacterRenameCard))
            await ActivityFeedbackAsync(stream,s,CharacterRenameHint);
    }
}
