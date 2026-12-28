#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Called only while a C1302 reading exists. Do not rebuild a loadout for every pickup,
    // quest counter or fatigue tick. These are the same immutable views used by GetSkills.
    private static readonly string[] BattleFields100 = [
        "grow_type","skills",StyleKey,OtherStyleKey,"expert_job",SkillSwitchCN.Key,"equipment","worn_avatars",CharStore.AvatarSocketKey,
        "equipment_craft","unsealed","change_ability","pet_inventory","jade_inventory","durability"
    ];

    internal static bool BattleFieldsChanged100(CharRow before,CharRow after,bool registered)
    {
        if(before.Id!=after.Id || before.Job!=after.Job || before.Level!=after.Level)return true;
        if(ReferenceEquals(before.StateJson,after.StateJson))return false;
        var a=ReadState(before.StateJson).RootElement;
        var b=ReadState(after.StateJson).RootElement;
        bool Changed(string key)
        {
            bool found=a.TryGetProperty(key,out var oldValue);
            return found!=b.TryGetProperty(key,out var newValue) ||
                   found && !JsonElement.DeepEquals(oldValue,newValue);
        }
        foreach(var key in BattleFields100)if(Changed(key))return true;
        return registered && (Changed("inventory") || Changed("avatar_inventory"));
    }
}

public static partial class Packets
{
    // Use the very same decision as the actor writer for legacy and bag-slot collisions.
    internal static (byte Count,byte[] Ids,byte[] W1,byte[] W2) BattleWornSeal100(
        Dictionary<int,(byte Count,byte[] Ids,byte[] W1,byte[] W2)> seals,int slot) =>
        TryGetWornUnsealed(seals,slot,out var value) ? value : default;
}

public sealed partial class GameServer
{
    // The comparison has no effect on ranks, switching, item packets or the combat formula.
    // Learned levels and the current native display projection intentionally stay distinct.
    private sealed record BattleSkill100(int id,int level,int displayLevel,bool? active,bool? tp);
    private sealed record BattlePart100(byte target,byte list,ushort slot,long item);
    private sealed record BattleSwitch100(ushort skill,BattlePart100[] parts);
    private sealed record BattleRoll100(byte id,byte type,int value);
    private sealed record BattleJade100(long item,BattleRoll100[] lines);
    private sealed record BattleInputs100(byte style,BattleSkill100[] skills,BattleSwitch100 buff,
        BattleJade100? jade,bool jadeIssue,string detailKey,string switchKey)
    {
        internal bool Same(BattleInputs100 other) =>
            !jadeIssue && !other.jadeIssue && style==other.style && skills.SequenceEqual(other.skills) &&
            buff.skill==other.buff.skill && buff.parts.SequenceEqual(other.buff.parts) &&
            switchKey==other.switchKey && detailKey==other.detailKey && jade?.item==other.jade?.item &&
            (jade==null || jade.lines.SequenceEqual(other.jade!.lines));
    }

    private static BattleJade100? ReadJade100(CharRow row,out bool issue)
    {
        issue=false;
        if(!row.StateJson.Contains("\"jade_inventory\"",StringComparison.Ordinal))return null;
        var worn=JadeInventory.Read(row).Where(x=>x.Slot==200).Take(2).ToArray();
        if(worn.Length==0)return null;
        issue=true;
        var x=worn[0];
        var catalog=MiangCatalog.Current;
        if(worn.Length!=1 || x.Raw is not {Length:153} raw || raw[13]!=0 ||
           BitConverter.ToUInt32(raw,2)!=x.ItemId || catalog.FindOdd(x.ItemId) is not {Real:true} odd ||
           !catalog.CompleteOdd(raw))return null;
        // Preserve duplicates and signed rolls. ClientRow maps a copy from real-odd ordinals
        // to the shared wire enum. The stored ordinal is not a client effect type.
        var wire=JadeInventory.ClientRow(x.ItemId,raw);
        int rank=MiangCatalog.RarityRank(odd.Rarity);
        if(rank is <1 or >4)return null;
        var lines=new BattleRoll100[rank];
        for(int i=0;i<rank;i++)
            lines[i]=new(raw[128+i],wire[128+i],unchecked((sbyte)raw[132+i]));
        issue=lines.Any(l=>l.type==0);
        return new(x.ItemId,lines);
    }

    // "extra" alone cannot distinguish two copies of one mythic with different options.
    // Store only an equality key. Never retain a row, a whole inventory or a raw client packet.
    private static string BattleKey100<T>(T value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    private BattleInputs100 BattleInputsFor100(CharRow row,BattleLoadout100 load)
    {
        byte grow=CharStore.GetGrowType(row);
        var displayed=_store.DisplaySkills(row);
        var skills=CharStore.GetSkills(row).Where(p=>p.Value.Level>0).OrderBy(p=>p.Key).Select(p=>{
            var def=SkillBranches.Get(row.Job,p.Key,grow);
            return new BattleSkill100(p.Key,p.Value.Level,displayed.GetValueOrDefault(p.Key).Level,
                def?.Active,def?.UsesTp);
        }).ToArray();
        var current=_store.ActiveSwitch(row);
        var buff=new BattleSwitch100(current.Skill,current.Parts.Select(p=>
            new BattlePart100(p.Target,p.List,p.Slot,p.Item)).ToArray());
        var jade=ReadJade100(row,out bool issue);
        var seals=CharStore.GetUnsealed(row);
        var changes=CharStore.GetChangeAbility(row);
        object Detail(int key,long item,int wornSlot=-1)
        {
            var craft=load.Craft.GetValueOrDefault(key);
            var change=changes.GetValueOrDefault(key);
            if(craft?.Item!=item)craft=null;
            if(change?.Item!=item)change=null;
            var seal=wornSlot>=0 ? Packets.BattleWornSeal100(seals,wornSlot) : seals.GetValueOrDefault(key);
            return new {key,item,craft,change,seal.Count,seal.Ids,seal.W1,seal.W2};
        }
        var detailKey=BattleKey100(new {
            gear=load.Gear.OrderBy(x=>x.EquipSlot).Select(x=>Detail(65536+x.EquipSlot,x.ItemId,x.EquipSlot)),
            avatars=CharStore.GetWornAvatars(row).OrderBy(x=>x.Slot).Select(x=>new{x.Slot,x.ItemId,x.Ability}),
            emblems=CharStore.AvatarSocketRows(row).Where(x=>x.Key>=CharStore.WornTint).OrderBy(x=>x.Key)
                .Select(x=>new{x.Key,x.Value?.Item,x.Value?.Emblems}),
            pets=load.Pets.Where(x=>x.Slot==1000 || PetArtifacts.Worn(x.Slot)).OrderBy(x=>x.Slot)
                .Select(x=>new{x.Slot,x.Item,x.Serial,x.Level})
        });
        var switchKey=BattleKey100(current.Parts.Select(p=>new {
            part=p,
            gear=p.List==0 ? Detail(p.Slot,p.Item) : null,
            pet=p.List==7 ? load.Pets.Where(x=>x.Slot==p.Slot && x.Item==p.Item)
                .Select(x=>new{x.Level,x.EnchantCard,x.EnchantStage}) : null
        }));
        return new(CharStore.StyleIndex(row),skills,buff,jade,issue,detailKey,switchKey);
    }
}
