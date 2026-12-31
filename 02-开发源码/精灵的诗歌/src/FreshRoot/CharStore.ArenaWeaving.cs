#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using WeavingCosts = System.Collections.Generic.List<(uint Reason,int Slot,long TemplateId,long Count)>;

namespace FreshRoot;

public sealed partial class CharStore
{
    // CN100 etc/itemmakingskill.etc. The second column of each row is
    // a character-level limit. A high-level character still starts at 0 XP.
    private const string WeavingKey="armor_weaving_xp_cn";
    private static readonly (int Xp,int Level)[] WeavingLimits =
        [(0,1),(20,20),(40,30),(60,40),(80,50),(100,60),(120,70),(140,80)];

    private static string WeavingName(string kind) => kind switch
    {
        "cloth"=>"布甲","leather"=>"皮甲","larmor"=>"轻甲",
        "harmor"=>"重甲","plate"=>"板甲",_=>""
    };

    private static int WeavingRank(int level,int xp)
    {
        for(int at=WeavingLimits.Length-1;at>=0;at--)
            if(level>=WeavingLimits[at].Level && xp>=WeavingLimits[at].Xp) return at+1;
        return 0;
    }

    internal const string ArenaBoxSkillPrefix="帝国竞技场设计图礼盒需要";

    // 只预检手中的原盒和所选图纸。与实际制作共用材质、角色等级和熟练度判定，不查原料或扣物。
    internal static void CheckArenaDrawingBox(CharRow row,int slot,long box,long paper)
    {
        if(EmpireArenaRecipes.Find(paper) is not {} plan || plan.Box!=box ||
           plan.MakingLevel!=8 || WeavingName(plan.Profession)=="")
            throw new System.IO.InvalidDataException("请从原装设计图礼盒中选择一个部位。");
        if(!WeavingReady(row,slot,box,plan.Profession,plan.RequiredLevel,plan.MakingLevel,out _,out _))
            throw new System.IO.InvalidDataException(
                $"{ArenaBoxSkillPrefix}{WeavingName(plan.Profession)}制作熟练度达到 {plan.MakingLevel} 级。原盒已保留，仍可在帝国竞技场商店退换。");
    }

    private static bool WeavingReady(CharRow row,int slot,long paper,string kind,int level,int required,
        out int xp,out string reason)
    {
        xp=0;
        reason="请检查图纸所在位置和道具锁。";
        if(WeavingName(kind)=="" || required is <1 or >8 || !AllowedBagPosition(row,paper,slot) ||
           LockedInBag(row,slot)) return false;
        reason=$"这张设计图需要角色达到 {level} 级。";
        if(row.Level<level) return false;
        reason="制作熟练度记录异常，无法制作。";
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(root.TryGetPropertyValue(WeavingKey,out var node))
        {
            if(node is not JsonObject byType) return false;
            if(byType.TryGetPropertyValue(kind,out var entry) &&
               (entry is not JsonValue value || !value.TryGetValue<int>(out xp) || xp is <0 or >140))
                return false;
        }
        int rank=WeavingRank(row.Level,xp);
        reason=$"{WeavingName(kind)}制作熟练度需要 {required} 级，当前 {rank} 级。可用同材质稀有设计图练习。";
        return rank>=required;
    }

    private static bool WeavingMaterials(CharRow row,(int Item,int Count)[] materials,
        WeavingCosts costs,out string reason)
    {
        reason="请检查材料栏和道具锁。";
        foreach(var (item,count) in materials)
        {
            if(PlanLandMaterial(row,item,count,costs)) continue;
            string name=item switch
            {
                10000224=>"小铁柱的火炉使用券",10309021=>"灵魂之源",3262=>"金色小晶块",
                3137=>"高级布片",3141=>"上等皮革",3146=>"上等碎骨",3160=>"特级砥石",
                3150=>"钢铁片",3155=>"特级硬化剂",_=>$"材料（{item}）"
            };
            reason=$"需要未锁定的{name} ×{count}。";
            return false;
        }
        return costs.Count<=byte.MaxValue;
    }

    // Rare [weaving] and [craftmanship] STKs have the same material requirement.
    // Credit the base point only for a completed, eligible same-material craft.
    private AssemblyReceipt? AssembleWeaving(CharRow row,int slot,ArenaWeavingCN.Entry plan,out string reason)
    {
        if(!WeavingReady(row,slot,plan.Recipe,plan.Profession,plan.RequiredLevel,plan.MakingLevel,
            out int xp,out reason)) return null;
        reason="配方与成品资料不一致。";
        if(plan.Rarity!=2 || EquipmentMetadata.Rarity(plan.Output)!=plan.Rarity ||
           EquipmentMetadata.WornSlot(plan.Output) is <12 or >16) return null;
        var costs=new WeavingCosts{(0u,slot,plan.Recipe,1)};
        if(!WeavingMaterials(row,plan.Materials,costs,out reason) ||
           PrepareBagRemoval(row,costs,out var bag) is not {} paid) return null;
        reason="请为制作结果留出一个未锁定的装备栏空位。";
        // A magic-sealed item is delivered sealed. Only a later unseal request
        // may charge gold and roll its random options from SealCatalog.
        if(!PlaceInBag(row,bag,plan.Output,1,out var gear,gear:true) || !gear.IsNew) return null;
        int rank=WeavingRank(row.Level,xp), next=xp;
        if(rank-plan.MakingLevel<2 && xp<WeavingLimits[^1].Xp)
        {
            next=xp+1;
            (paid[WeavingKey]??=new JsonObject())[plan.Profession]=next;
        }
        reason="背包已变化，请重新选择图纸。";
        if(WriteReceivedItems(row,paid.ToJsonString(),bag,newGrant:true) is not {} state) return null;
        var after=row with {StateJson=state};
        if(GetUnsealed(after).ContainsKey(gear.Slot) || GetCraftState(after).ContainsKey(gear.Slot))
            return null;
        var label=WeavingName(plan.Profession);
        int afterRank=WeavingRank(row.Level,next);
        string notice=$"{label}制作完成，熟练度 {afterRank} 级（{next}/140）。";
        return SaveWeaving(row,after,costs,gear.Slot,plan.Output,notice);
    }

    private AssemblyReceipt? AssembleArenaArmor(CharRow row,int slot,EmpireArenaRecipes.Entry plan,out string reason)
    {
        if(!WeavingReady(row,slot,plan.Recipe,plan.Profession,plan.RequiredLevel,plan.MakingLevel,
            out _,out reason)) return null;
        reason="源装备和套装部位不符，请重新选择设计图。";
        int part=EquipmentMetadata.WornSlot(plan.Input);
        if(part is <12 or >16 || part!=EquipmentMetadata.WornSlot(plan.Output) ||
           EquipmentMetadata.Level(plan.Input)!=90 || EquipmentMetadata.Level(plan.Output)!=90 ||
           EquipmentMetadata.Rarity(plan.Input)!=4 || EquipmentMetadata.Rarity(plan.Output)!=4) return null;

        // C25 identifies the drawing, not an individual donor. Only an
        // unambiguous bag copy may pay. Never search worn or warehouse slots.
        var inv=GetInventory(row);
        var matches=inv.Where(i=>i.ItemId==plan.Input).ToArray();
        reason=matches.Length>1 ? "有多件相同散件，请只保留要使用的那件在背包中。" :
            "请将图纸要求的90级史诗散件放入装备栏并解除道具锁。";
        if(matches.Length!=1 || matches[0].Count!=1 || inv.Select(i=>i.Slot).Distinct().Count()!=inv.Count)
            return null;
        int from=matches[0].Slot;
        if(from is <9 or >64 || !AllowedBagPosition(row,plan.Input,from) || LockedInBag(row,from))
            return null;
        reason="材料装备状态异常或含特殊属性，无法安全升级。";
        var donor=GetCraftState(row).GetValueOrDefault(from)??new CraftState(plan.Input);
        if(!CanInherit(donor,plan.Input) || donor.Fusion!=null || donor.Forge!=0 ||
           donor.TitleEnchant!=0 || !string.IsNullOrEmpty(donor.Myth) || !string.IsNullOrEmpty(donor.Gems) ||
           donor.Value is <0 or >ushort.MaxValue || donor.Type==0 && donor.Value!=0 ||
           donor.Emblems is {Length:0} || GetUnsealed(row).ContainsKey(from) ||
           GetChangeAbility(row).ContainsKey(from)) return null;
        var loadout=SkillSwitchCN.Read(row);
        if(loadout==null || loadout.Parts.Any(p=>p.List==0 && p.Slot==from && p.Item!=plan.Input)) return null;

        var costs=new WeavingCosts{(0u,slot,plan.Recipe,1),(0u,from,plan.Input,1)};
        if(!WeavingMaterials(row,plan.Materials,costs,out reason) ||
           PrepareBagRemoval(row,costs,out var bag) is not {} paid) return null;
        reason="制作材料或装备栏已变化，请重新打开图纸。";
        // The cleared equipment position is the destination, even in a full bag.
        // Keep only the stated attributes and existing restrictions. No new
        // quality roll, random enhancement, enchantment or socket is synthesized.
        bag.Add((from,plan.Output,1));
        if(WriteReceivedItems(row,paid.ToJsonString(),bag,newGrant:true) is not {} state) return null;
        var target=new CraftState(plan.Output,Type:donor.Type,Value:donor.Value,Upgrade:donor.Upgrade,
            Emblems:donor.Emblems?.ToArray(),EnchantCard:donor.EnchantCard,EnchantStage:donor.EnchantStage,
            Reinforce11:donor.Reinforce11,Reinforce12:donor.Reinforce12,Inherited:donor.Inherited,
            BoundByWear:donor.BoundByWear);
        var root=JsonNode.Parse(state)!.AsObject();
        if((root["equipment_craft"]??=new JsonObject()) is not JsonObject craft ||
           craft.ContainsKey(from.ToString())) return null;
        craft[from.ToString()]=JsonSerializer.SerializeToNode(target);
        state=root.ToJsonString();
        if(loadout.Parts.Any(p=>p.List==0 && p.Slot==from))
        {
            var parts=loadout.Parts.Select(p=>p.List==0 && p.Slot==from ?
                p with {Item=plan.Output} : p).ToArray();
            state=SkillSwitchCN.Write(state,loadout with {Parts=parts});
        }
        var after=row with {StateJson=state};
        if(!GetCraftState(after).TryGetValue(from,out var saved) ||
           (saved with {Emblems=null})!=(target with {Emblems=null}) ||
           !(saved.Emblems??[]).SequenceEqual(target.Emblems??[])) return null;
        return SaveWeaving(row,after,costs,from,plan.Output,
            $"帝国竞技场 · {WeavingName(plan.Profession)}套装制作完成，原散件的强化、增幅、附魔和徽章已保留。");
    }

    private AssemblyReceipt? SaveWeaving(CharRow before,CharRow after,WeavingCosts costs,
        int slot,int item,string notice)
    {
        if(!GetInventory(after).Any(i=>i.Slot==slot && i.ItemId==item && i.Count==1)) return null;
        var core=Packets.UpdateItem14(slot,item,1,GetUnsealed(after),GetDurability(after)).AsSpan(3).ToArray();
        if(core.Length!=153) return null;
        Packets.ApplyCraftAttributes(core,0,slot,GetCraftState(after),GetChangeAbility(after));
        var ack=new List<byte>(158+7*costs.Count){1,(byte)costs.Count};
        foreach(var part in costs)
        {
            ack.Add(0);
            Wire.PutU16(ack,(ushort)part.Slot);
            Wire.PutU32(ack,(uint)part.Count);
        }
        ack.AddRange([0,1,0]);
        ack.AddRange(core);
        if(CommitCharacterState(before,after.StateJson) is not {} saved) return null;
        return new(saved,"防具",ack.ToArray(),notice,"dtt-weaving25");
    }
}
