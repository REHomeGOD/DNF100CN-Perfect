#if CN100_SHORTCUTS
#nullable enable
using System;
using System.Text.Json.Nodes;

namespace FreshRoot;

internal static partial class CompanionGear
{
    // 換裝只看等級，一到門檻就穿該等級的最高檔，不需累積戰鬥時間。
    // 最後兩檔同為 100 級，滿級直接用第 9 檔。
    private static ReadOnlySpan<int> Levels => [1,15,30,45,60,75,90,100,100];

    internal static int Tier(CompanionProgress progress)
    {
        int unlocked=1;
        while (unlocked<Levels.Length && progress.Level>=Levels[unlocked]) ++unlocked;
        return unlocked;
    }

    internal static (int Level,int Seconds) NextThreshold(CompanionProgress progress)
    {
        int next=Tier(progress);
        return next>=Levels.Length ? (0,0) : (Levels[next],0);
    }

    // Only CompanionRoster's temporary NewState row. No character lookup,
    // real inventory transfer, account entitlement or persistent grant.
    internal static CharRow Equip(CharRow actor,CompanionProfile profile,CompanionProgress progress)
    {
        int tier=Tier(progress);
        // O's projection has no account and uses only APC slots 0..2.
        if (tier==1 || actor.AccountId!=string.Empty || actor.Slot is <0 or >2 ||
            !ModCatalog.CollectionEnabled || actor.Job!=profile.Job ||
            progress.Id!=profile.Id || actor.Level!=progress.Level || actor.Level is <1 or >100)
            return actor;
        int branch=profile.Grow & 15;
        if ((CharStore.GetGrowType(actor) & 15)!=branch ||
            !Kits.TryGetValue((profile.Job,branch),out var kit)) return actor;

        // Use the actual learned skill on this build. In particular the
        // Enchantress has the class-specific DarkMagicBroom (368), not 91.
        if (kit.Passive!=0 && (!CharStore.GetSkills(actor).TryGetValue(kit.Passive,out var skill) ||
            skill.Level<=0)) return actor;

        int index=tier-2;
        uint[] armor=kit.Armor[index], accessories=Accessories[index];
        if (JsonNode.Parse(actor.StateJson) is not JsonObject state) return actor;

        // A fresh projection must never reuse forge, seal or durability keys
        // from another outfit. All stats and appearance use the same native IDs.
        state.Remove("equipment_craft");
        state.Remove("unsealed");
        state.Remove("durability");
        state.Remove("change_ability");
        state["ex_equip_slot_stat"]=accessories.Length switch { 4=>1, 5=>3, 6=>19, _=>0 };

        var rows=new JsonArray();
        rows.Add(new JsonArray(11,kit.Weapons[index]));
        for (int i=0;i<armor.Length;i++)
            rows.Add(new JsonArray(12+i,armor[i]));
        ReadOnlySpan<int> accessorySlots=[21,22,23,18,19,20];
        for (int i=0;i<accessories.Length;i++)
            rows.Add(new JsonArray(accessorySlots[i],accessories[i]));
        state["equipment"]=rows;
        var equipped=actor with { StateJson=state.ToJsonString() };

        // Validate the exact row used by Packets.EliteCharacters. No partial
        // outfit on a stale catalog and no ten-level premium adjustment.
        var worn=CharStore.EquipmentForClient(equipped);
        if (worn.Count!=rows.Count) return actor;
        foreach (var (slot,item) in worn)
            if (EquipmentMetadata.WornSlot(item)!=slot ||
                !WeaponRules.CanWear(equipped,item,slot,out int minimum) ||
                minimum>equipped.Level) return actor;
        return equipped;
    }
}
#endif
