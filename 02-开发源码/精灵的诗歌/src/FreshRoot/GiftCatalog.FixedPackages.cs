using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FreshRoot;

// The data is read from the native equipment files, independent of any enabled MOD.
internal static partial class FixedPackageAvatars
{
    private sealed record Group(string[] Jobs,int[] Options,int Period,string Restore,int[] Items);
    private sealed record Entry(AvatarOptionRules.Rule Rule,int Period,string Restore);

    private static readonly Lazy<Dictionary<long,Entry>> Index=new(() =>
    {
        using var compressed=new MemoryStream(Convert.FromBase64String(Encoded));
        using var gzip=new GZipStream(compressed,CompressionMode.Decompress);
        var index=new Dictionary<long,Entry>();
        foreach(var group in JsonSerializer.Deserialize<Group[]>(gzip)!)
        {
            if(group.Period is not (1 or 3) || group.Options.Length==0 || group.Jobs.Length==0 ||
               group.Options.Any(n=>n is <0 or >=255)) throw new InvalidDataException("装扮选项表有误。");
            var entry=new Entry(CareerCoats.Extend(new AvatarOptionRules.Rule(group.Jobs,group.Options)),group.Period,group.Restore);
            foreach(int item in group.Items)index.Add(item,entry);
        }
        return index;
    });

    internal static void RestoreKinds(Dictionary<long,string> kinds)
    {
        foreach(var (item,entry) in Index.Value)
            if(entry.Restore.Length!=0)kinds.TryAdd(item,entry.Restore);
    }

    internal static bool TryRule(long item,out AvatarOptionRules.Rule rule)
    {
        bool found=Index.Value.TryGetValue(item,out var entry);
        rule=entry?.Rule;
        return found;
    }

    internal static bool CanDye(int job,long item,bool rare) =>
        item is >0 and <=int.MaxValue && Array.BinarySearch(rare ? RareDye : OrdinaryDye,(int)item)>=0 &&
        TryRule(item,out var rule) && AvatarOptionRules.MatchesJob(job,rule.Jobs);

    internal static int Period(long item)=>Index.Value.TryGetValue(item,out var entry) ? entry.Period : 3;
    internal static bool SevenDays(long item)=>Index.Value.TryGetValue(item,out var entry) && entry.Period==1;
    internal static bool Missing(long source)=>source is >0 and <=int.MaxValue &&
        Array.BinarySearch(Incomplete,(int)source)>=0;
}

public static partial class GiftCatalog
{
    internal static bool FixedPackageTown(long source) =>
        Definitions.Value.TryGetValue(source,out var script) &&
        Section(script,"action usable place").Contains("[dont use assult]",StringComparison.Ordinal);

    private static void ReadFixedPackage(long source,string text,byte[] body,CharRow row,List<Reward> rewards)
    {
        // 031D2103..031D21DE. The count covers the avatar choices, not every package reward.
        if(body.Length<3 || body.Length!=3+5*body[2])throw new InvalidDataException("请为礼包中的每件装扮选择有效属性。");
        if(FixedPackageAvatars.Missing(source))
            throw new InvalidDataException("这份旧礼包缺少本版完整奖励资料，已保留原盒。");
        string[] jobs=Regex.Matches(Section(text,"usable job"),@"\x60\[([^\]]+)\]\x60").Select(x=>x.Groups[1].Value).ToArray();
        if(jobs.Length!=0 && !jobs.Contains("account") && !AvatarOptionRules.MatchesJob(row.Job,jobs))
            throw new InvalidDataException("本职业不能开启这个礼包，原盒已保留。");

        long[] values=Numbers(Section(text,"package data"));
        if(values.Length==0 && source is 2683478 or 2683782)
        {
            // 两种异界入场券礼包的第三列为 0，无期限。不能丢弃非零期限。
            var timed=Numbers(Section(text,"package data include usable period"));
            if(timed is not [10000681,1,0,10000682,1,0])throw new InvalidDataException("入场券礼包内容不符。");
            values=[timed[0],timed[1],timed[3],timed[4]];
        }
        if(values.Length==0 && source==10303369 && body[2]==0)
        {
            // Four separate one-entry pools, each drawn once.
            ReadRandom(text,rewards);
            if(!rewards.Select(r=>r.Item).SequenceEqual(new long[]{10303310,10303311,10303312,10303365}) ||
               rewards.Any(r=>r.Count!=1 || r.Kind!="stackable"))throw new InvalidDataException("组合包子盒内容不符。");
            return;
        }
        if(values.Length==0 || values.Length%2!=0)throw new InvalidDataException("Invalid package data");

        // The installed client and the frozen server definition share the same single correction.
        if(source==10309178)
        {
            if(values is not [108501689,1,108511655,1,108521617,1,108531598,1,108541635,1,
                108551693,1,108561654,1,108571725,1,107580825 or 108580967,1,10309183,1])
                throw new InvalidDataException("男圣职者透明装扮礼包内容不符。");
            values[16]=108580967;
        }

        var choices=new Dictionary<long,int>();
        for(int offset=3;offset<body.Length;offset+=5)
        {
            long id=BitConverter.ToUInt32(body,offset);
            if(!choices.TryAdd(id,body[offset+4]))
                throw new InvalidDataException("请为礼包中的每件装扮选择有效属性。");
        }
        // Only the server table supplies item IDs, counts and order. Consume every option exactly once.
        for(int i=0;i<values.Length;i+=2)
        {
            long item=values[i], count=values[i+1];
            string kind=Kind(item,"stackable");
            int ability=0;
            if(kind=="avatar" && count==1 && ShopCatalogCN.Plain(item))
            {
                // 没有属性可选的装扮，客户端可能不列出，或列为 0、FF。
                if(choices.Remove(item,out ability) && ability is not (0 or byte.MaxValue))
                    throw new InvalidDataException("请为礼包中的每件装扮选择有效属性。");
                ability=0;
            }
            else if(kind=="avatar" && (count!=1 || !choices.Remove(item,out ability) ||
               !ShopCatalogCN.TryRule(item,out var rule) || !rule.Options.Contains(ability)))
                throw new InvalidDataException("请为礼包中的每件装扮选择有效属性。");
            // 共用下装的技能行可限定其中一个职业，不能只查整件的选项并集。
            if(kind=="avatar" && !FixedPackageAvatars.SkillFits(row.Job,item,ability))
                throw new InvalidDataException("当前职业无法使用所选装扮，请选择适用职业或款式。礼盒已保留。");
            rewards.Add(new(item,count,kind,Ability:ability));
        }
        if(choices.Count!=0)throw new InvalidDataException("请为礼包中的每件装扮选择有效属性。");
    }
}
