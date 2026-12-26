#nullable enable
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Only grant the exact CN100 equipment chosen from the verified category.
    // Sort, wear, bank, disassembly and epic conversion share equipment_craft.
    private static string? ApplyNativeChoice(CharRow owner,GiftCatalog.Plan plan,string state,
        GiftCatalog.ChoiceRule rule)
    {
        var old=GetInventory(owner);
        var source=old.SingleOrDefault(p=>p.Slot==plan.Slot);
        var left=plan.Inventory.SingleOrDefault(p=>p.Slot==plan.Slot);
        if (plan.OpenCount is <1 or >100 || source.ItemId!=plan.Source || source.Count<plan.OpenCount ||
            LockedInBag(owner,plan.Slot) || left.Count!=source.Count-plan.OpenCount ||
            left.Count>0 && left.ItemId!=plan.Source || plan.Rewards.Count==0 ||
            old.Any(p=>p.Slot!=plan.Slot && !plan.Inventory.Contains(p))) return null;

        var fresh=plan.Inventory.Where(p=>old.All(o=>o.Slot!=p.Slot)).ToList();
        if (fresh.Count!=plan.Rewards.Count || fresh.Select(p=>p.Slot).Distinct().Count()!=fresh.Count)
            return null;
        var marks=GetCraftState(owner with {StateJson=state});
        var verify=new Dictionary<int,CraftState>();
        foreach (var reward in plan.Rewards)
        {
            if (reward is not {Kind:"equipment",Count:1,Ability:0} ||
                EquipmentMetadata.WornSlot(reward.Item) is <11 or >23 ||
                EquipmentMetadata.Rarity(reward.Item) is not (4 or 6) ||
                !rule.HasFlag(GiftCatalog.ChoiceRule.Attributes) && (reward.Upgrade!=0 || reward.Forge!=0))
                return null;
            int index=fresh.FindIndex(p=>p.ItemId==reward.Item && p.Count==1);
            if (index<0) return null;
            int slot=fresh[index].Slot;
            fresh.RemoveAt(index);
            if (slot is <9 or >64 || !AllowedBagPosition(owner,reward.Item,slot)) return null;
            var mark=new CraftState(reward.Item,Upgrade:reward.Upgrade,Forge:reward.Forge,
                Quality:rule.HasFlag(GiftCatalog.ChoiceRule.PerfectGrade)?999999998u:0u,
                NoDisassembly:rule.HasFlag(GiftCatalog.ChoiceRule.NoDisassembly),
                NoEpicExchange:rule.HasFlag(GiftCatalog.ChoiceRule.NoEpicExchange));
            if (!marks.TryAdd(slot,mark)) return null;
            verify.Add(slot,mark);
        }
        state=WithCraftState(state,marks);
        var reread=GetCraftState(owner with {StateJson=state});
        return verify.All(pair=>reread.GetValueOrDefault(pair.Key)==pair.Value) ? state : null;
    }
}
