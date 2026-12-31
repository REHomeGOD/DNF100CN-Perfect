#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;


public sealed partial class CharStore
{
    private static bool NativeGiftProperties(GiftCatalog.Reward r,long source) =>
        r.Kind=="equipment" && (NativeWearDays.Days(r.Item,source)>0 || NativeInitialCards.Original(r.Item)!=0 ||
            GiftCatalog.RestrictedGearPool(source));

    // 只处理本次实收的格。旧背包同名装备不补卡、不续期。
    private static string? ApplyGiftWearProperties(CharRow owner,GiftCatalog.Plan plan,
        List<(int Slot,long ItemId,long Count)> previous,string state,DateTimeOffset openedAt)
    {
        var requested=plan.Rewards.Where(r=>NativeGiftProperties(r,plan.Source))
            .GroupBy(r=>r.Item).ToDictionary(g=>g.Key,g=>g.Sum(r=>r.Count));
        var marks=GetCraftState(owner with {StateJson=state});
        var oldSlots=previous.Select(p=>p.Slot).ToHashSet();
        var written=new Dictionary<int,CraftState>();
        bool restricted=GiftCatalog.RestrictedGearPool(plan.Source);
        foreach (var p in plan.Inventory)
        {
            if (oldSlots.Contains(p.Slot) || !requested.TryGetValue(p.ItemId,out long left)) continue;
            if (p.Slot is <9 or >64 || p.Count!=1 || left<=0) return null;
            requested[p.ItemId]=left-1;
            var mark=marks.GetValueOrDefault(p.Slot) ?? new CraftState(p.ItemId);
            if (mark.Item!=p.ItemId) return null;
            // 试用、网吧、成长和套装租期按已核实的来源结算，不以装备天数重置。
            long until=mark.GrowthUntil;
            if ((until!=0 || mark.PrivilegeLease!=0) && until<=openedAt.ToUnixTimeSeconds()) return null;
            int days=NativeWearDays.Days(p.ItemId,plan.Source);
            if (until==0 && days>0) until=openedAt.AddDays(days).ToUnixTimeSeconds();
            uint card=mark.EnchantCard;
            if (card==0 && mark.EnchantStage==0 && mark.TitleEnchant==0)
                card=NativeInitialCards.Original(p.ItemId);
            marks[p.Slot]=written[p.Slot]=mark with {
                GrowthUntil=until, EnchantCard=card,
                NoDisassembly=mark.NoDisassembly || restricted,
                NoEpicExchange=mark.NoEpicExchange || restricted && GiftCatalog.StageExchangeLimit(plan.Source),
                NoSynthesis=mark.NoSynthesis || restricted && GiftCatalog.SupportSynthesisLimit(plan.Source)
            };
        }
        if (requested.Values.Any(n=>n!=0)) return null;
        if (written.Count==0) return state;
        string updated=WithCraftState(state,marks);
        var reread=GetCraftState(owner with {StateJson=updated});
        foreach (var (slot,want) in written)
            if (!reread.TryGetValue(slot,out var got) || got.Item!=want.Item ||
                got.GrowthUntil!=want.GrowthUntil || got.NoDisassembly!=want.NoDisassembly ||
                got.NoEpicExchange!=want.NoEpicExchange || got.NoSynthesis!=want.NoSynthesis ||
                got.EnchantCard!=want.EnchantCard || got.EnchantStage!=want.EnchantStage ||
                got.Upgrade!=want.Upgrade || got.Forge!=want.Forge)
                return null;
        return updated;
    }
}
