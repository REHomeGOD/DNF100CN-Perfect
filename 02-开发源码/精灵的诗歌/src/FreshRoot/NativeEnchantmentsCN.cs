#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using CN100.Mods;

namespace FreshRoot;

// 本版两份 STK、randomtitleenchant.etc 与 enchanter.exj 对照后补齐。
// 仅含本版卡和原版修复恢复的物品。作品专属卡、临时战斗卡均不在此表。
internal static class NativeEnchantmentsCN
{
    internal sealed record Entry(uint Card,int Parts,int MinLevel,int MaxLevel,int Job,
        int MinGear,int MaxGear,int CoolTime,bool Outside,long[] Targets,int Limit,int Table,int[] Materials,
        uint[]? Cards=null);
    internal sealed record Draw(int Job,int[] Odds,int[] Skills);
    private sealed record Catalog(Dictionary<long,Entry> Items,Dictionary<uint,int> CardParts,
        Dictionary<uint,int> AllowedRarities,Dictionary<int,Draw> Draws,HashSet<long> Reserved,
        Dictionary<int,Dictionary<int,int>> FameIndex,Dictionary<uint,int[]> CardFame,
        Dictionary<long,byte> Held);
    private static readonly Lazy<Catalog> Source=new(()=>
    {
        using var file=typeof(NativeEnchantmentsCN).Assembly.GetManifestResourceStream("FreshRoot.native-enchantments-cn.json.gz")
            ?? throw new InvalidDataException("缺少本版附魔规则");
        using var input=new GZipStream(file,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Catalog>(input) ?? throw new InvalidDataException("本版附魔规则为空");
    });
    private static readonly Lazy<HashSet<(long Title,int Table)>> TitlePairs=new(()=>
        Source.Value.Items.Values.Where(r=>r.Table!=0)
            .SelectMany(r=>r.Targets.Select(t=>(t,r.Table))).ToHashSet());
    internal static Entry? Find(long item)=>Source.Value.Items.GetValueOrDefault(item);
    // 原脚本自选以职业索引和技能等级建列表。不得用相近表号或职业顺序替换。
    // 按当前未接名单返回原因，保留已核实的作品覆盖与可用珠。
    internal static string? Unavailable(long item)
    {
        if (MissingTitle(item))return "当前版本缺少这枚宝珠指定的称号，已保留宝珠。";
        if (!Source.Value.Held.TryGetValue(item,out byte reason) || Find(item)!=null ||
            ModCatalog.Data.Beads.ContainsKey(item))return null;
        return reason switch
        {
            1=>"这枚宝珠仅限指定的决斗场环境，当前无法使用，宝珠已保留。",
            2=>"本版暂不支持这枚限时宝珠，宝珠已保留。",
            3=>"当前版本缺少这枚称号宝珠的自选技能表，宝珠已保留。",
            4=>"本版缺少这枚宝珠的一项附魔效果，未消耗宝珠，原属性已保留。",
            5=>"当前版本缺少这枚称号宝珠的随机技能表，宝珠已保留。",
            6=>"当前无法核实这枚宝珠的分组概率，宝珠已保留。",
            _=>null
        };
    }
    // 两份称号索引均缺目标的四组旧物。若资料补齐任一原目标，仍按逐件名单核对。
    internal static bool MissingTitle(long item)=>(item is 10148826 or >=10148960 and <=10148963 or
        >=10306889 and <=10306893 or >=10321341 and <=10321462 or >=10321472 and <=10321476) &&
        Find(item) is { Targets.Length:>0 } spec && spec.Parts==(1<<17) &&
        !spec.Targets.Any(id=>EquipmentMetadata.WornSlot(id)==17);
    internal static bool Reserved(long item)=>Source.Value.Reserved.Contains(item);
    internal static int Parts(uint card)=>Source.Value.CardParts.GetValueOrDefault(card);
    internal static Draw? TitleDraw(int table)=>Source.Value.Draws.GetValueOrDefault(table);
    internal static bool ValidPair(long title,int table)=>TitlePairs.Value.Contains((title,table));
    internal static int Fame(uint card,byte stage,int slot)
    {
        if(card==0)return 0;
        if(Source.Value.CardFame.TryGetValue(card,out var values))
            return values[0]==slot && stage+1<values.Length ? values[stage+1] : 0;
        // 作品 [fame table] 的数值是本版索引。装备、称号和宠物各自查表，不能累加。
        if(stage!=0 || !ModCatalog.Data.CardFame.TryGetValue(card,out int code) ||
            !Source.Value.FameIndex.TryGetValue(slot,out var table) ||
            !ModCatalog.Data.Beads.Values.Any(b=>b.Card==card && (b.Parts==(1<<17)?17:0)==slot))return 0;
        return table.GetValueOrDefault(code);
    }

    internal enum Restriction { None, RoleLevel, Job, GearLevel, Target, Rarity }
    internal static bool Allows(CharRow row,long id,long equipment,ModRules.Bead bead) =>
        Check(row,id,equipment,bead)==Restriction.None;
    internal static Restriction Check(CharRow row,long id,long equipment,ModRules.Bead bead)
    {
        var native=Find(id);
        int min=native?.MinLevel??1, max=native?.MaxLevel??0;
        if(row.Level<min || max>0 && row.Level>max)return Restriction.RoleLevel;
        if(native is { Job:>=0 } && native.Job!=row.Job)return Restriction.Job;
        int low=native?.MinGear??0, high=native?.MaxGear??0;
        if(low>0 || high>0)
        {
            int level=EquipmentMetadata.Level(equipment);
            if(level<low || high>0 && level>high)return Restriction.GearLevel;
        }
        if(native is { Targets.Length:>0 } && Array.BinarySearch(native.Targets,equipment)<0)return Restriction.Target;
        // 明确可附魔传承的宝珠包含 4 枚旧表 MinRarity=3，其中两枚另有同卡限制。
        // 先按宝珠原文判定这一组。职业、部位、限用目标和不能附魔的装备仍各自核对。
        if(EventBeadGradesCN.Restricted(id))
            return EventBeadGradesCN.Allows(equipment,EquipmentMetadata.Rarity(equipment)) ? Restriction.None : Restriction.Rarity;
        if(!EnchantCards.AllowedRarity(bead.Card,equipment) ||
           bead.MinRarity>0 && EquipmentMetadata.Rarity(equipment)<bead.MinRarity)return Restriction.Rarity;
        int mask=Source.Value.AllowedRarities.GetValueOrDefault(bead.Card,255);
        if(mask==255)return Restriction.None;
        int rarity=EquipmentMetadata.Rarity(equipment);
        return rarity is >=0 and <=7 && (mask&(1<<rarity))!=0 ? Restriction.None : Restriction.Rarity;
    }
    internal static void AddPets(Dictionary<long,PetBeads.Rule> rules)
    {
        foreach(var (id,spec) in Source.Value.Items)
        {
            if(spec.Parts!=0 || spec.Card==0)continue;
            // [need material] 是商店售价，不在使用宝珠时再扣。
            var costs=new PetBeads.Cost[spec.Materials.Length/2];
            for(int i=0;i<costs.Length;i++)costs[i]=new(spec.Materials[2*i],spec.Materials[2*i+1]);
            rules.Add(id,new(spec.Card,spec.MinLevel,spec.Targets,costs));
        }
    }
}
