#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

// Store references only. CN100 equips missing parts from the actual actor
// when the player casts the selected skill. Never copy or create gear here.
internal static partial class SkillSwitchCN
{
    internal const string Key="skill_switch_cn";
    internal sealed record Part(byte Target,byte List,ushort Slot,long Item,long Mark=0,int Period=0,int Ability=0);
    internal sealed record Loadout(ushort Skill,Part[] Parts);
    internal static readonly Loadout Empty=new(0,[]);
    internal static bool Has(CharRow? row)=>row!=null && row.StateJson.Contains("\""+Key+"\"",StringComparison.Ordinal);
    // 11 avatar parts, 13 equipment parts and one pet. A full list
    // written by SetSwitch must also be readable after the next login.
    internal static Loadout? Read(CharRow row)
    {
        if (!Has(row)) return Empty;
        try
        {
            if (!CharStore.StateRoot(row).TryGetProperty(Key,out var v)) return Empty;
            var data=v.Deserialize<Loadout>();
            if (data?.Parts==null || data.Parts.Length>25 ||
                data.Parts.Any(p=>p==null || p.Item<=0 || p.Item>=uint.MaxValue) ||
                data.Parts.Select(p=>p.Target).Distinct().Count()!=data.Parts.Length) return null;
            return data;
        }
        catch(JsonException){return null;}
    }

    internal static string Write(string state,Loadout next)
    {
        var root=JsonNode.Parse(state)!.AsObject();
        if (next is {Skill:0,Parts.Length:0}) root.Remove(Key);
        else root[Key]=JsonSerializer.SerializeToNode(next);
        return root.ToJsonString();
    }

    // Carry both sides of the confirmed swap, including identical templates.
    // Old stacked avatar rows can send the outgoing item to a third slot.
    internal static string Move(string state,byte from,int first,byte to,int second,int returned=-1)
    {
        if (!state.Contains("\""+Key+"\"",StringComparison.Ordinal)) return state;
        var root=JsonNode.Parse(state)!.AsObject();
        Loadout? data;
        try {data=root[Key]?.Deserialize<Loadout>();}
        catch(JsonException){return state;}
        if (data?.Parts==null || data.Parts.Any(v=>v==null)) return state;
        for(int i=0;i<data.Parts.Length;i++)
        {
            var p=data.Parts[i];
            if (p.List==from && p.Slot==first)
                data.Parts[i]=p with {List=to,Slot=checked((ushort)second)};
            else if (p.List==to && p.Slot==second)
                data.Parts[i]=p with {List=from,Slot=checked((ushort)(returned<0 ? first : returned))};
        }
        root[Key]=JsonSerializer.SerializeToNode(data);
        return root.ToJsonString();
    }
}

public sealed partial class CharStore
{
    private static bool SwitchSkillKnown(CharRow row,ushort id)
    {
        if(id==0) return true;
        int branch=GetGrowType(row)&15;
        return SkillSwitchCN.Supports(row.Job,branch,id) &&
            GetSkills(row).TryGetValue(id,out var level) && level.Level>0;
    }

    private SkillSwitchCN.Part? SwitchPart(CharRow row,byte target,byte list,ushort slot)
    {
        if (list==3 && target!=slot) return null;
        if (target is >=12 and <=23 or 25)
        {
            int equip=InternalSlotForActorSlot(target);
            if (equip is <11 or >23) return null;
            long item;
            if (list==0)
            {
                var cell=GetInventory(row).FirstOrDefault(i=>i.Slot==slot);
                if (cell.ItemId<=0 || cell.Count!=1 || !AllowedBagPosition(row,cell.ItemId,slot)) return null;
                item=cell.ItemId;
            }
            else if (list==3)
                item=GetEquipment(row).FirstOrDefault(i=>i.EquipSlot==equip).ItemId;
            else return null;
            if (item<=0 || WornSlotForEquipment(item)!=equip || !CanPutOn(row,item,equip)) return null;
            return new(target,list,slot,item);
        }

        if (target<=10)
        {
            (long Item,int Period,long Start,int Ability) value;
            if (list==1)
            {
                if (slot>LastAvatarSlot(row)) return null;
                var a=GetAvatarInventory(row).FirstOrDefault(i=>i.Slot==slot);
                if (a.Count!=1) return null;
                value=(a.ItemId,a.Period,a.PurchasedAt,a.Ability);
            }
            else if(list==3)
            {
                var a=GetWornAvatars(row).FirstOrDefault(i=>i.Slot==target);
                if (!GetEquipment(row).Any(i=>i.EquipSlot==target && i.ItemId==a.ItemId)) return null;
                value=(a.ItemId,a.Period,a.PurchasedAt,a.Ability);
            }
            else return null;
            if (value.Item<=0 || AvatarWornSlot(value.Item)!=target ||
                !AvatarOptionRules.CanWear(row,value.Item,value.Ability) ||
                Packets.AvatarExpiry(value.Period,value.Start,DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AvatarValue==uint.MaxValue)
                return null;
            return new(target,list,slot,value.Item,value.Start,value.Period,value.Ability);
        }

        if (target==26 && (list==3 || list==7 && slot<160))
        {
            var pet=PetInventory.Read(row).FirstOrDefault(i=>i.Slot==(list==3 ? 1000 : slot));
            if (pet==null || pet.Serial==0 || pet.Item==0 || PetProgress.Definition(pet.Item) is { Egg:true }) return null;
            return new(target,list,slot,pet.Item,pet.Serial);
        }
        return null;
    }

    // Use live item locations when projecting the native UI. A skill reset
    // temporarily disables that skill and never learns one on the user's behalf.
    internal SkillSwitchCN.Loadout ActiveSwitch(CharRow row)
    {
        var data=SkillSwitchCN.Read(row);
        if(data==null) return SkillSwitchCN.Empty;
        ushort skill=SwitchSkillKnown(row,data.Skill) ? data.Skill : (ushort)0;
        return new(skill,data.Parts.Where(p=>SwitchPart(row,p.Target,p.List,p.Slot)==p)
            .OrderBy(p=>p.Target).ToArray());
    }

    // C20 supplies the original equipment-bag permutation, including cycles.
    // Match the source before moving it: another copy may now occupy the old slot.
    private static bool TryRemapSwitchBag(CharRow before,string state,
        IReadOnlyDictionary<int,int> mapping,out string updated)
    {
        updated=state;
        if (!SkillSwitchCN.Has(before)) return true;
        var saved=SkillSwitchCN.Read(before);
        if (saved==null) return false;
        if (!saved.Parts.Any(p=>p.List==0)) return true;

        var next=before with {StateJson=state};
        var current=SkillSwitchCN.Read(next);
        if (current==null || current.Skill!=saved.Skill || !current.Parts.SequenceEqual(saved.Parts))
            return false;
        int last=Math.Min(40+GetExpansionExtraSlots(before),64);
        var destinations=new HashSet<int>();
        foreach (var pair in mapping)
            if (pair.Key is <9 or >64 || pair.Value<9 || pair.Value>last ||
                !destinations.Add(pair.Value)) return false;

        var source=GetInventory(before);
        var target=GetInventory(next);
        var parts=new List<SkillSwitchCN.Part>(saved.Parts.Length);
        foreach (var part in saved.Parts)
        {
            if (part.List!=0) { parts.Add(part); continue; }
            // Never reactivate an orphan just because its template landed here.
            if (!source.Any(i=>i.Slot==part.Slot && i.ItemId==part.Item && i.Count==1)) continue;
            if (!mapping.TryGetValue(part.Slot,out int slot))
            {
                // Locked and quick slots stay put.
                if (destinations.Contains(part.Slot)) return false;
                slot=part.Slot;
            }
            if (!target.Any(i=>i.Slot==slot && i.ItemId==part.Item && i.Count==1)) return false;
            parts.Add(part with {Slot=checked((ushort)slot)});
        }
        if (!parts.SequenceEqual(saved.Parts))
            updated=SkillSwitchCN.Write(state,saved with {Parts=parts.ToArray()});
        return true;
    }

    private static string DropMissingSwitchItems(CharRow before,string state)
    {
        if (!SkillSwitchCN.Has(before) || !state.Contains("\"skill_switch_cn\"",StringComparison.Ordinal)) return state;
        var next=before with {StateJson=state};
        var data=SkillSwitchCN.Read(next);
        if (data==null || data.Parts.Length==0) return state;
        var bag=GetInventory(next);
        var equip=GetEquipment(next);
        var outfits=GetAvatarInventory(next);
        var worn=GetWornAvatars(next);
        var pets=PetInventory.Read(next);
        bool Present(SkillSwitchCN.Part p) => p.List switch
        {
            0=>bag.Any(x=>x.Slot==p.Slot && x.ItemId==p.Item && x.Count==1),
            1=>outfits.Any(x=>x.Slot==p.Slot && x.ItemId==p.Item && x.PurchasedAt==p.Mark &&
                x.Period==p.Period && x.Ability==p.Ability && x.Count==1),
            3 when p.Target<=10=>worn.Any(x=>x.Slot==p.Slot && x.ItemId==p.Item &&
                x.PurchasedAt==p.Mark && x.Period==p.Period && x.Ability==p.Ability),
            3 when p.Target!=26=>equip.Any(x=>x.EquipSlot==InternalSlotForActorSlot(p.Slot) && x.ItemId==p.Item),
            // 已登記的寵物移去幻化時仍是同一隻。SwitchPart 仍只允許出戰位或背包生效。
            3 when p.Slot is 26 or 33=>pets.Any(x=>x.Slot==(p.Slot==33 ? 1001 : 1000) &&
                x.Serial==p.Mark && x.Item==p.Item),
            7=>pets.Any(x=>x.Slot==p.Slot && x.Serial==p.Mark && x.Item==p.Item),
            _=>false
        };
        var kept=data.Parts.Where(Present).ToArray();
        return kept.Length==data.Parts.Length ? state : SkillSwitchCN.Write(state,data with {Parts=kept});
    }

    internal CharRow? SetSwitch(CharRow row,ushort skill,byte target,byte list,ushort slot,out string error)
        => SetSwitchAndGrowth(row,skill,target,list,slot,out error,out _);

    internal CharRow? SetSwitchAndGrowth(CharRow row,ushort skill,byte target,byte list,ushort slot,
        out string error,out BladeSongState? progress)
    {
        progress=null;
        error="请选择已学习的本职业强化技能。";
        if (!SwitchSkillKnown(row,skill)) return null;
        error="强化登记数据不可用，已保留原设置。";
        if (SkillSwitchCN.Read(row) is not {} saved) return null;
        var old=ActiveSwitch(row);
        bool remove=list==49 && slot==ushort.MaxValue;
        // 当前技能页或穿戴条件可能暂时隐藏登记。编辑一格时保留其他仍在的物品。
        var parts=saved.Parts.ToList();
        if (target==38)
        {
            if (!remove) return null;
        }
        else
        {
            if (!(target<=10 || target is >=12 and <=23 or 25 or 26)) return null;
            if (remove)
            {
                // 部位包携带的是当前页技能号。未学页可传零，只有目标 38 能取消技能。
                error="强化技能已经变化，请重新打开强化窗口。";
                if (skill!=0 && skill!=old.Skill) return null;
                parts.RemoveAll(p=>p.Target==target);
            }
            else
            {
                error="请先选择强化技能，再登记对应部位的可用装备、装扮或宠物。";
                if (skill==0 || old.Skill!=skill || SwitchPart(row,target,list,slot) is not {} part) return null;
                parts.RemoveAll(p=>p.Target==target);
                parts.Add(part);
            }
        }
        var next=new SkillSwitchCN.Loadout(target==38 ? skill : saved.Skill,parts.OrderBy(p=>p.Target).ToArray());
        bool unchanged=saved.Skill==next.Skill && saved.Parts.SequenceEqual(next.Parts);
        error="物品或角色状态已变化，请重新打开强化窗口。";
        var after=unchanged ? row : row with {StateJson=SkillSwitchCN.Write(row.StateJson,next)};
        // C1421 登记与提升任务 15 在回复前一起保存。另一路 C38 按已选择的技能和实际施放独立判断。
        if (row.Level>=100 && skill!=0 && (target==38 ? old.Parts.Length>0 : !remove) &&
            BladeSongCatalog.IsOpen(ActivitySwitches.Read()))
        {
            var state=GetBladeSong(row.AccountId,row.Id);
            if (state.CharId==row.Id && GameServer.PlanSwitchGrowth(state,after))
            {
                error="强化登记和成长进度未保存，请重新打开强化窗口。";
                if (!BladeSongCatalog.IsOpen(ActivitySwitches.Read())) return null;
                if (unchanged)
                {
                    // 例如已登记的角色在升到百级后再次确认。角色和登记仍须是本次核过的版本。
                    lock (_gate)
                    {
                        if (!PostgresUp && !_file.Characters.Contains(row) || !SaveBladeSong(state)) return null;
                    }
                }
                else
                {
                    after=after with {StateJson=DropMissingSwitchItems(row,after.StateJson)};
                    if (!CommitBladeSong(state,row,after,row.Id)) return null;
                }
                progress=state;
                return after;
            }
        }
        return unchanged ? row : CommitCharacterState(row,after.StateJson);
    }
}
