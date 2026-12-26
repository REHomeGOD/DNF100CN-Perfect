#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace FreshRoot;

// 接在宝戒单颗属性和黑鸦追随者之后。每一原附魔组的四行顺序与内置清单一致。
internal static class JewelSkillCards03
{
    private const int First=490851475;
    internal const int Last=First+675*4-1;
    internal static bool Installed=>ModCatalog.HasRepair("elf-jewel-skill-v1");

    internal static uint Projection(int set,int group,uint ordinary)
    {
        int offset=set switch {19=>0,35=>1,36=>2,42=>3,_=>-1};
        if (offset<0) return ordinary;
        // 资料缺失不能把宝戒技能投影退化成普通三颗宝石，更不能退回到改学习页。
        if (!Installed || group is <0 or >=675) return 0;
        return checked((uint)(First+group*4+offset));
    }
}

public sealed partial class GameServer
{
    // 每个角色状态快照各自取一次。背包、技能、耐久或换装后 CharRow 都会换成新记录。
    // 不持有角色引用，不影响同账号其他角色选择自己的装备。
    private sealed record JewelLayer03(int Key,uint Item,uint Original,byte Stage,int Group);
    private sealed record JewelGear03(JewelLayer03? Layer);
    private static readonly ConditionalWeakTable<CharRow,JewelGear03> JewelGearCache03=new();

    private static JewelGear03 ChooseJewelGear03(CharRow row) => ChooseJewelGear03(row,-1);

    private static JewelGear03 ChooseJewelGear03(CharRow row,int exceptKey)
    {
        var wear=CharStore.GetEquipment(row);
        var craft=CharStore.GetCraftState(row);
        var durability=CharStore.GetDurability(row);
        JewelLayer03? best=null;
        int bestOrder=int.MaxValue;
        foreach (var (slot,item) in wear)
        {
            if (slot is <11 or >23 || item==0 || CharStore.WornSlotForEquipment(item)!=slot ||
                wear.Count(v=>v.EquipSlot==slot)!=1 || !WeaponCraftCN.AllowEnchant(item)) continue;
            int key=65536+slot;
            if (key==exceptKey) continue;
            if (durability.TryGetValue(key,out int life) && life<=0 && RepairCatalog.MaxDurability((int)item)>0)
                continue;
            var previous=craft.GetValueOrDefault(key)??new CharStore.CraftState(item);
            // N2 和 N14 均优先写随机称号词条，该格的普通附魔卡不会下发。
            // 宝戒和黑鸦跟随者共用此选择器，应继续寻找能承载临时卡的部位。
            if (previous.Item!=item || previous.GrowthUntil!=0 || previous.Type is <0 or >4 ||
                !JewelEnchantTable03.Cards.TryGetValue(previous.EnchantCard,out var card) ||
                previous.EnchantStage>=card.Levels) continue;
            // 优先空附魔，再用可完整还原的普通附魔，最后才用另有辅助职业单刷表的附魔。
            int order=(previous.EnchantCard==0 ? 0 : card.Solo ? 2 : 1)*100+slot;
            if (order>=bestOrder) continue;
            bestOrder=order;
            best=new(key,item,previous.EnchantCard,previous.EnchantStage,card.Group);
        }
        return new(best);
    }

    private static JewelLayer03? JewelLayerFor03(CharRow row) =>
        JewelGearCache03.GetValue(row,ChooseJewelGear03).Layer;

    private static bool HasJewelResources03() =>
        ModCatalog.HasRepair("elf-jewel-enchant-v1") && ModCatalog.HasRepair("4181");

    private static bool CanWearJewel03(CharRow row) =>
        HasJewelResources03() && JewelLayerFor03(row)!=null;

    private static bool ReadyJewelRecipe03(CharRow row,Ring ring) =>
        ReadyJewelRecipe03(ring) && CanApplyJewelSet03(row,ring.Set);

    private static uint JewelOverlayId03(JewelLayer03 layer,int code) =>
        checked((uint)(490840000+layer.Group*15+code-1));

    private static int JewelLayerCode03(Ring ring)
    {
        // 1、2、4、8 对应四颗需叠加装备属性的宝石。BEG 的 1373 独占 15。
        if (ring.Set==34) return ring.Effect.Buff==1373 ? 15 : 0;
        int mask=0;
        foreach (var gem in ring.Gems)
            mask|=gem switch {1=>1,3=>2,4=>4,6=>8,_=>0};
        return mask;
    }

    private static JewelLayer03? ApplyJewelEnchant03(CharRow row,Ring ring,
        IReadOnlyList<(int EquipSlot,uint ItemId)> equipment,Dictionary<int,CharStore.CraftState> battle)
    {
        if (JewelLayerFor03(row) is not {} layer ||
            !equipment.Any(p=>65536+p.EquipSlot==layer.Key && p.ItemId==layer.Item)) return null;
        int code=JewelLayerCode03(ring);
        if (code is <1 or >15) return null;
        var old=battle.GetValueOrDefault(layer.Key)??new CharStore.CraftState(layer.Item);
        if (old.Item!=layer.Item || old.EnchantCard!=layer.Original || old.EnchantStage!=layer.Stage)
            return null;
        // 只换本次 Mode1Dynamic 的资料副本。分组内原表每个等级均已叠入相同的增益。
        // 不改 EnchantStage、实际附魔、徽章、强化、锻造、品级、耐久或角色存档。
        uint projection=JewelSkillCards03.Projection(ring.Set,layer.Group,JewelOverlayId03(layer,code));
        if (projection==0) return null;
        battle[layer.Key]=old with {EnchantCard=projection};
        return layer;
    }
}
