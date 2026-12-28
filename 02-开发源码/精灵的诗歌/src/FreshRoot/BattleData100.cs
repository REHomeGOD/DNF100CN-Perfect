#nullable enable
using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Runtime.CompilerServices;
using System.Threading;

namespace FreshRoot;

// Source data for this edition only. Player equipment codes remain the authority in the game.
// No reflected client value or estimated damage is ever accepted as a hit, a stat grant or a kill.
internal static partial class BattleData100
{
    internal sealed record Rule(int flags,int[] points,int[] skill)
    {
        internal static readonly Rule Missing=new(8,new int[27],[]);
    }
    private sealed record Index(Dictionary<uint,Rule> Gear,Dictionary<long,Rule> Cards);
    private static readonly Lazy<Index> Data=new(Decode,LazyThreadSafetyMode.ExecutionAndPublication);
    private static long Key(uint id,int stage) => ((long)id<<9)|((uint)stage&511);
    internal static Rule? Gear(uint id)=>Data.Value.Gear.GetValueOrDefault(id);
    internal static Rule? Card(uint id,byte stage,bool support=false) =>
        Data.Value.Cards.GetValueOrDefault(Key(id,stage+(support ? 256 : 0)));

    private static Index Decode()
    {
        using var raw=new MemoryStream(Convert.FromBase64String(Payload),writable:false);
        using var zip=new GZipStream(raw,CompressionMode.Decompress);
        using var r=new BinaryReader(zip,Encoding.UTF8);
        if(r.ReadUInt32()!=0x30303143)throw new InvalidDataException("战斗原表标记不符");
        int count=r.ReadInt32(),gearCount=r.ReadInt32(),cardCount=r.ReadInt32();
        if(count is <1 or >100000 || gearCount is <1 or >200000 || cardCount is <1 or >50000)
            throw new InvalidDataException("战斗原表数量不符");
        var rules=new Rule[count];
        for(int i=0;i<count;i++)
        {
            int n=r.ReadByte();
            if(n is <28 or >64)throw new InvalidDataException("属性列数不符");
            int flags=r.ReadInt32();
            var values=new int[27];
            var skill=new int[n-28];
            for(int j=0;j<values.Length;j++)values[j]=r.ReadInt32();
            for(int j=0;j<skill.Length;j++)skill[j]=r.ReadInt32();
            rules[i]=new(flags,values,skill);
        }
        Rule Next()
        {
            int k=r.ReadInt32();
            if((uint)k>=count)throw new InvalidDataException("战斗引用越界");
            return rules[k];
        }
        var gear=new Dictionary<uint,Rule>(gearCount);
        for(int i=0;i<gearCount;i++)gear.Add(r.ReadUInt32(),Next());
        var cards=new Dictionary<long,Rule>(cardCount);
        for(int i=0;i<cardCount;i++)
        {
            uint number=r.ReadUInt32();
            int stage=r.ReadUInt16();
            if(stage>511)throw new InvalidDataException("附魔阶段越界");
            cards.Add(Key(number,stage),Next());
        }
        if(zip.ReadByte()!=-1)throw new InvalidDataException("战斗原表存在额外记录");
        ApplyNativeEnchantments(cards);
        return new(gear,cards);
    }
}

// One capture feeds the native actor, both item updates and the read-only comparison.
// Keep the craft snapshot mutable for legitimate dungeon-specific overlays. Never mutate the row.
internal sealed class BattleLoadout100
{
    internal readonly IReadOnlyList<(int EquipSlot,uint ItemId)> Gear;
    internal readonly Dictionary<int,CharStore.CraftState> Craft;
    internal readonly Dictionary<int,int> Durability;
    internal readonly IReadOnlyList<PetItem> Pets;
    internal readonly CharRow? Owner;
    private readonly Dictionary<int,CharStore.ChangeAbilityState>? changes;
    private readonly Dictionary<int,(byte Count,byte[] Ids,byte[] W1,byte[] W2)>? seals;
    internal BattleLoadout100(CharRow? row)
    {
        Owner=row;
        if(row?.StateJson?.Contains("change_ability",StringComparison.Ordinal)==true)
            changes=CharStore.GetChangeAbility(row);
        if(row?.StateJson?.Contains("unsealed",StringComparison.Ordinal)==true)
            seals=CharStore.GetUnsealed(row);
        Gear=row==null ? CharStore.StarterEquipmentForJob(0) : CharStore.EquipmentForClient(row);
        Craft=row==null ? new() : CharStore.GetCraftState(row);
        Durability=CharStore.GetDurability(row);
        Pets=row==null ? [] : PetInventory.Read(row);
    }

    // Reuse the exact internal slot and item identity used by Packets.Mode1WithEquipment.
    // A stale record for the same position cannot donate a card to a different item.
    internal IEnumerable<BattleLine100> Parts(Dictionary<int,CharStore.CraftState>? original=null)
    {
        foreach(var (slot,item) in Gear.OrderBy(g=>g.EquipSlot))
        {
            if(item==0 || item==uint.MaxValue)continue;
            int actor=CharStore.ActorSlotForEquipSlot(slot);
            if(actor<12)continue;
            int key=65536+slot;
            var craft=(original??Craft).GetValueOrDefault(key);
            if(craft?.Item!=item)craft=null;
            var mark=changes?.GetValueOrDefault(key);
            string? seal=null;
            // Legacy bare keys can only describe a worn copy if the bag slot is vacant.
            if(slot!=32 && seals!=null && (seals.TryGetValue(key,out var u) ||
                (slot is >=11 and <=23 or CharStore.OffHandSlot) && seals.TryGetValue(slot,out u) &&
                Owner!=null && CharStore.GetEquipment(Owner).Any(x=>x.EquipSlot==slot && x.ItemId==item) &&
                !CharStore.GetInventory(Owner).Any(x=>x.Slot==slot)))
                seal=Convert.ToHexString(u.Ids)+Convert.ToHexString(u.W1)+Convert.ToHexString(u.W2);
            bool broken=Durability.TryGetValue(key,out int remaining)&&remaining<=0&&
                item<=int.MaxValue&&RepairCatalog.MaxDurability((int)item)>0;
            bool use=craft!=null && !TitleBeadsCN.Valid(item,craft.TitleEnchant) && ModCatalog.ShowCard(craft.EnchantCard);
            yield return BattleLine100.Create(actor,item,use ? craft!.EnchantCard : 0u,use ? craft!.EnchantStage : (byte)0,
                broken ? "耐久为零，按停用对照" : "",craft,Owner?.Job??-1,mark?.Item==item ? mark.Packed : 0u,seal);
        }
        var pet=Pets.FirstOrDefault(x=>x.Slot==1000);
        // Appearance (1001) occupies slot 33. It is never a second active pet, even when it has a card.
        string reason=pet==null ? "无出战宠物" : pet.Satiety==0 ? "饱食度为零，按停用对照" : "";
        if(pet!=null)yield return BattleLine100.Create(26,pet.Item,pet.EnchantCard,pet.EnchantStage,reason);
        var colors=new HashSet<PetArtifacts.Color>();
        foreach(var a in Pets.Where(p=>PetArtifacts.Worn(p.Slot)).OrderBy(p=>p.Slot))
        {
            string hold=reason.Length!=0 || PetArtifacts.ActiveRule(Owner,pet,a,colors)!=null
                ? reason : "宠物装备条件未满足，按停用对照";
            yield return BattleLine100.Create(a.Slot-1000,a.Item,0,0,hold);
        }
    }
}

internal sealed record BattleLine100(int slot,uint item,uint card,byte stage,string hold,int plus,int forge,int amp,int ampValue,
    uint quality,bool extra,BattleData100.Rule? gear,BattleData100.Rule? enchant,BattleData100.Rule? solo,BattleCraft100? tune)
{
    // Record equality invalidates earlier C1302 readings when only the options change.
    // Keep these values private: they identify the worn row, not extra damage terms.
    private (uint Change,uint Link,string? Fusion,string? Myth,uint Title,string? Gems,string? Emblems,string? Seal)
        WornOptions { get; init; }
    internal static BattleLine100 Create(int slot,uint item,uint card,byte stage,string hold,CharStore.CraftState? craft=null,int job=-1,uint change=0,string? seal=null)
    {
        var gear=BattleData100.Gear(slot==26 ? PetProgress.NativeStatItem(item) : item);
        var enchant=card==0 ? null : BattleData100.Card(card,stage);
        var solo=card==0 ? null : BattleData100.Card(card,stage,true);
        bool other=change!=0 || seal!=null || craft!=null && (craft.TitleEnchant!=0||craft.Fusion!=null||craft.Emblems is {Length:>0}||
            !string.IsNullOrEmpty(craft.Myth)||!string.IsNullOrEmpty(craft.Gems));
        return new(slot,item,card,stage,hold,craft?.Upgrade??0,craft?.Forge??0,craft?.Type??0,craft?.Value??0,craft?.Quality??0,other,gear,enchant,solo,
            BattleCraft100.Create(job,slot,item,craft))
        {
            // Store the ordered socket values, never the deserialized array reference.
            WornOptions=(change,craft?.Fusion?.Item??0u,craft?.Fusion?.Options?.ToUpperInvariant(),
                craft?.Myth is {Length:10} myth ? myth.ToUpperInvariant() : null,craft?.TitleEnchant??0u,
                craft?.Gems is {Length:16} gems ? gems.ToUpperInvariant() : null,
                craft?.Emblems is {Length:>0} emblems ? string.Join(",",emblems) : null,seal)
        };
    }
}

// Inputs are in actual stat units. The native base block stores tenths. Effect percentages are cumulative
// within each kind, except skill attack which compounds. No generic damage multiplier is written to N2.
internal sealed record BattleResult100(decimal strength,decimal intelligence,decimal physical,decimal magical,
    decimal independent,decimal skillFactor,decimal[] rates,int[] elements,decimal?[] scores,int flags)
{
    internal static BattleResult100 Evaluate(int str10,int int10,IEnumerable<BattleLine100> items,int column,
        bool support=false,bool effects=true)
    {
        if(column is not (0 or 1))throw new ArgumentOutOfRangeException(nameof(column));
        var sum=new int[27];
        int flags=0;
        decimal skill=1m;
        void Add(BattleData100.Rule? value)
        {
            if(value==null){flags|=8;return;}
            flags|=value.flags;
            for(int i=0;i<(effects?27:14);i++)sum[i]+=value.points[i];
            if(effects)foreach(int pct in value.skill)skill*=1m+pct/100m;
        }
        bool weapon=false;
        foreach(var x in items)
        {
            if(x.hold.Length!=0){flags|=64;continue;}
            if(x.slot==12 && x.gear!=null)weapon=true;
            if(x.extra||x.quality>1||x.tune is {notice.Length:>0})flags|=128;
            Add(x.gear);
            if(x.tune is {} t)
            {
                sum[column]+=t.auxiliary+(x.amp==3?t.dimension:0);
                sum[2+column]+=t.auxiliary+(x.amp==4?t.dimension:0);
                sum[4+column]+=t.physical;
                sum[6+column]+=t.magical;
                sum[8+column]+=t.independent+t.forged;
            }
            if(x.card!=0)Add(support ? x.solo??x.enchant : x.enchant);
        }
        decimal Mod(int i)=>1m+sum[14+i]/100m;
        decimal s=(str10/10m+sum[column])*Mod(0), i=(int10/10m+sum[2+column])*Mod(1);
        decimal p=sum[4+column]*Mod(2),m=sum[6+column]*Mod(3),xat=sum[8+column]*Mod(4);
        decimal? Score(decimal attr,decimal attack)=>!weapon||attack<=0 ? null : decimal.Truncate((1m+attr/250m)*attack);
        return new(s,i,p,m,xat,skill,[..Enumerable.Range(0,9).Select(k=>(decimal)sum[14+k])],
            [..Enumerable.Range(0,4).Select(k=>sum[10+k]+sum[23+k])],
            [Score(s,p),Score(i,m),Score(s,xat),Score(i,xat)],flags);
    }
}
