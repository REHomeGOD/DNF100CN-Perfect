#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// CN100 0914_decisionsuntodestiny2. The two Oberith instances have
// distinct shops, but their stock limits are attached to the same STKs.
internal static class DestinyCN
{
    internal const ushort Event=4171;
    internal const uint Town=135, Gate=261, Dungeon=400001963;
    internal const uint Inn=400001285, Chapel=400001286, Lucille=400001287;
    internal const uint InnShop=400000197, ChapelShop=400000199;
    internal const int Seal=490023498;
    internal const uint DestinyImageVoucher=490023515;
    internal static bool Quest(uint id) => id is 8884 or 8885 or 8886;
    internal static bool AtInn(GameSession s) => s.Town==38 && s.Area==1;
    internal static bool AtChapel(GameSession s) => s.Town==Town && s.Area==0;

    internal static bool IsShop(uint shop,uint npc) =>
        shop is InnShop or ChapelShop || npc is Inn or Chapel;

    // Some products have an additional action, beyond opening
    // a gift. Do not charge seals while that action is unavailable.
    internal static bool SaleReady(uint item) => item switch
    {
        490023504 or 490023506 or MythConversion.Box or 490023510 or 490023514 => GiftCatalog.Contains(item),
        490023509 => EquipmentCraftCatalog.Data.Value.Tickets.ContainsKey(item),
        DestinyImageVoucher => true,
        _ => false
    };
}

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public Dictionary<uint,int> DestinyPurchases { get; init; }=new();
    }

    // Common/(r)Gate_Seria.map 与各人物的 [hide at town]。35 个道具房间中，
    // 47、68、123、126、138 不引入公用人物，129 使用自己的 [NPC] 段。
    // 仅验证当前人物的地图位置。账号、频道、活动、等级、任务、商店和距离另由原入口检查。
    internal static bool InnEventNpc(uint town,uint area,uint npc)
    {
        if (!SeriaItemRoom(town,area) || town is 47 or 68 or 123 or 126 or 138) return false;
        // 森中仙灵在 29 处公用地图没有隐藏条件，129/0 在独立地图另有同一 NPC。
        if (npc==400001121) return true;
        if (town==129) return false;
        return npc switch
        {
            20472 or 20325 or 400001218 => true,
            400001346 or >=400001398 and <=400001401 =>
                town is not (57 or 59 or 67 or 81 or 83 or 85 or 93 or 94 or 98),
            100001455 or 400001417 or 400001390 or 400001412 or 400001285 or
            400001249 or 400001262 or 400001263 =>
                town is not (19 or 32 or 57 or 59 or 65 or 67 or 81 or 83 or 85 or 93 or 94 or 98),
            _ => false
        };
    }

    private bool DestinyInTown(GameSession s) =>
        !_store.PostgresUp && CurrentPlayer(s) && s.Phase=="Town" &&
        s.Selected is {Level:>=1} && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 &&
        !IsAnyRaidChannel(s) && VisibleTogether(DestinyCN.Event);

    private bool DestinyAccess(GameSession s) =>
        DestinyInTown(s) && s.Selected is {Level:>=100} row &&
        QuestCatalog.EffectiveCompleted(row).Contains(8884u);

    private bool DestinyConversation(GameSession s,uint id)
    {
        if (!DestinyInTown(s) || s.Selected is not {Level:>=100} row ||
            !QuestCatalog.RequirementsMet(row,id)) return false;
        return id switch
        {
            8884 => InnEventNpc(s.Town,s.Area,DestinyCN.Inn),
            8885 or 8886 => DestinyCN.AtChapel(s) && QuestCatalog.EffectiveCompleted(row).Contains(8884u),
            _ => false
        };
    }

    private void CheckDestinyArea(GameSession s,uint previousTown,uint previousArea,
        int previousX,int previousY,byte previousDir,byte[] body)
    {
        if (s.Town!=DestinyCN.Town) return;
        bool inside=previousTown==DestinyCN.Town && previousArea==0;
        uint npc=body.Length>=20 ? BitConverter.ToUInt32(body,16) : 0u;
        bool open=DestinyAccess(s);
        // [exit town] 0 can report the source area on the way out.
        if (inside && (!open || npc==DestinyCN.Chapel))
        {
            s.Town=38; s.Area=1; s.X=450; s.Y=234; s.Dir=5;
            return;
        }
        if (open && s.Area==0 && (inside || InnEventNpc(previousTown,previousArea,DestinyCN.Inn))) return;
        s.Town=previousTown; s.Area=previousArea; s.X=previousX; s.Y=previousY; s.Dir=previousDir;
    }

    private bool DestinyMerchant(GameSession s,uint shop,uint npc) =>
        DestinyInTown(s) && ((shop,npc) switch
        {
            (DestinyCN.InnShop,DestinyCN.Inn) => InnEventNpc(s.Town,s.Area,npc) &&
                Math.Abs((long)s.X-834)<=180 && Math.Abs((long)s.Y-321)<=100,
            (DestinyCN.ChapelShop,DestinyCN.Chapel) => DestinyCN.AtChapel(s) && DestinyAccess(s) &&
                Math.Abs((long)s.X-264)<=180 && Math.Abs((long)s.Y-215)<=100,
            _ => false
        });

    private async Task BuyDestinyAsync(Stream stream,GameSession s,byte[] body)
    {
        uint item=BitConverter.ToUInt32(body,0), quantity=BitConverter.ToUInt32(body,4);
        uint shop=BitConverter.ToUInt32(body,8), npc=BitConverter.ToUInt32(body,12);
        int slot=-1;
        long count=0;
        var before=s.Selected;
        bool ok=quantity==1 && DestinyMerchant(s,shop,npc) &&
            FestivalTradeGoods.Prices.TryGetValue(item,out var price) && price.Currency==DestinyCN.Seal &&
            DestinyCN.SaleReady(item) &&
            await FestivalOperationAsync(stream,s,DestinyCN.Event,(row,old,day)=>
            {
                if (row!=before || !DestinyMerchant(s,shop,npc)) return null;
                // Daily 06:00, Thursday 06:00, or one purchase throughout.
                int period=item switch {490023506=>day,490023507 or 490023510=>(day-3)/7,_=>1};
                if (old.DestinyPurchases.GetValueOrDefault(item)>=period) return null;
                var edit=_store.FestivalExchange(row,[(DestinyCN.Seal,price.Amount,null)],item);
                if (edit==null) return null;
                var prior=CharStore.GetInventory(row);
                var gain=CharStore.GetInventory(edit.After).Where(i=>i.ItemId==item && !prior.Contains(i)).ToArray();
                if (gain.Length!=1) return null;
                slot=gain[0].Slot;
                count=gain[0].Count;
                return new(old with {DestinyPurchases=new(old.DestinyPurchases){[item]=period}},edit,[]);
            });
        await SendActivitySale03Async(stream,s,ok,item,slot,count,"destiny");
        if (CurrentPlayer(s) && before?.Id==s.Selected?.Id)
        {
            if (ok)
                await ActivityFeedbackAsync(stream,s,$"命运抉择Ⅱ · 已消耗混沌吞噬印章 ×{FestivalTradeGoods.Prices[item].Amount}，{FestivalName(item)} ×1 已放入{RewardTab(slot)}。");
            else
                await ActivityFeedbackAsync(stream,s,"命运抉择Ⅱ · 兑换未完成，未扣印章。请检查印章数量、限购和背包空位后向欧贝斯重试。");
        }
    }
}
