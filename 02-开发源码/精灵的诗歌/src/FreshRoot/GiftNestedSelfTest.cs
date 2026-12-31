#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace FreshRoot;

// 商城、售货机卖出的礼包往下逐层展开，内层礼盒的每一个奖项都单独开一次，不写存档。
public static partial class GiftCatalog
{
    private static string NestedSelfTest(IEnumerable<long> roots)
    {
        const int slot=82;
        var definitions=Definitions.Value;
        var fails=new SortedDictionary<string,SortedSet<string>>();
        void Fail(string why,string what)
        {
            if(!fails.TryGetValue(why,out var set))fails.Add(why,set=new());
            set.Add(what);
        }
        static int Choice(long id,int job)
        {
            if(!ShopCatalogCN.TryRule(id,out var rule))return AvatarSlot(id) is 9 or 10 ? 255 : 0;
            if(rule.Options.Length==0)return 255;
            foreach(int option in rule.Options.OrderBy(x=>x))
                if(FixedPackageAvatars.SkillFits(job,id,option))return option;
            return rule.Options.Min();
        }
        var top=roots.Distinct().ToArray();
        var seen=new HashSet<long>(top);var queue=new Queue<long>(top);
        int boxes=0,opened=0;
        while(queue.Count>0)
        {
            long box=queue.Dequeue();
            string text=definitions[box],type=Section(text,"stackable type");
            void Next(long id){if(definitions.ContainsKey(id) && seen.Add(id))queue.Enqueue(id);}
            void Open(int job,byte[] body,string what)
            {
                var row=new CharRow(1,"selftest",0,"test",100,job,
                    CharStore.NewState(job,100).Replace("\"inventory\":[]",$"\"inventory\":[[{slot},{box},1]]"));
                try
                {
                    opened++;
                    var plan=BuildOne(row,body,160,0,0);
                    if(plan.Rewards.Count==0)Fail("没有奖励",box+">"+what);
                    foreach(var bead in plan.Rewards)
                        if(CashBeadsCN.Fixed.ContainsKey(bead.Item) && DirectBeads.Find(bead.Item)==null)Fail("宝珠未登记",bead.Item.ToString());
                }
                catch(Exception e) when(e is InvalidDataException or InvalidOperationException or KeyNotFoundException or OverflowException or FormatException or ArgumentException)
                {Fail(e.Message,box+">"+what);}
            }
            if(type.StartsWith("`[usable cera package]`"))
            {
                var data=Numbers(Section(text,"package data"));
                for(int i=0;i+1<data.Length;i+=2)Next(data[i]);
                continue;
            }
            if(type.StartsWith("`[booster]`") || type.StartsWith("`[booster random]`"))
            {
                boxes++;
                var region=Regex.Match(text,@"(?ms)^\[booster info\]\s*(.*?)^\[/booster info\]");
                if(!region.Success){Fail("没有奖池",box.ToString());continue;}
                byte[] body=[slot,0,1,0,0,0];
                foreach(Match pool in Regex.Matches(region.Groups[1].Value,@"(?ms)^\[([^/\]\r\n]+)\]\s*(.*?)^\[/\1\]"))
                {
                    string kind=pool.Groups[1].Value;
                    var v=Numbers(pool.Groups[2].Value);int width=kind=="avatar"?5:3;
                    for(int i=1;i+width<=v.Length;i+=width)
                    {
                        if(v[i+1]<=0)continue;
                        Next(v[i]);
                        definitions[box]=text[..region.Index]+$"[booster info]\n[{kind}]\n1\t{string.Join('\t',v[i..(i+width)])}\n[/{kind}]\n[/booster info]\n"+
                            text[(region.Index+region.Length)..];
                        try{Open(0,body,v[i].ToString());}
                        finally{definitions[box]=text;}
                    }
                }
            }
            else if(type.StartsWith("`[booster selection]`"))
            {
                boxes++;
                int want=int.TryParse(Section(text,"booster selection num"),out var n)?n:0;
                foreach(Match block in Categories(text))
                {
                    var head=Regex.Match(block.Groups[1].Value,@"^\s*(\d+)\s+(\d+)\s+");
                    if(!head.Success)continue;
                    var all=new List<(long Id,bool Avatar)>();
                    foreach(Match part in Regex.Matches(block.Groups[1].Value,@"(?ms)^\[([^/\]\r\n]+)\]\s*(.*?)^\[/\1\]"))
                    {
                        if(part.Groups[1].Value=="random probability")continue;
                        var v=Numbers(part.Groups[2].Value);int width=part.Groups[1].Value=="avatar"?4:2;
                        for(int i=0;i<v.Length;i+=width)all.Add((v[i],width==4));
                    }
                    if(all.Count==0)continue;
                    foreach(var x in all)Next(x.Id);
                    int job=0;
                    foreach(var x in all)
                        if(AvatarSlot(x.Id)>=0 && ShopCatalogCN.TryRule(x.Id,out var r) && r.Jobs.Length!=0)
                        {job=Enumerable.Range(0,16).FirstOrDefault(j=>AvatarOptionRules.MatchesJob(j,r.Jobs));break;}
                    var groups=want==0 ? new List<List<(long Id,bool Avatar)>>{all} :
                        all.Select((_,i)=>Enumerable.Range(0,Math.Min(want,all.Count)).Select(k=>all[(i+k)%all.Count]).ToList()).ToList();
                    foreach(var pick in groups)
                    {
                        using var ms=new MemoryStream();using var w=new BinaryWriter(ms);
                        w.Write((ushort)slot);w.Write(1u);w.Write(byte.Parse(head.Groups[1].Value));w.Write(byte.Parse(head.Groups[2].Value));
                        foreach(var x in pick)w.Write((uint)x.Id);
                        var outfits=pick.Where(x=>x.Avatar || AvatarSlot(x.Id)>=0).ToList();
                        w.Write((byte)outfits.Count);
                        foreach(var x in outfits){w.Write((uint)x.Id);w.Write((byte)Choice(x.Id,job));}
                        w.Write((byte)0);
                        Open(job,ms.ToArray(),pick[0].Id.ToString());
                    }
                }
            }
        }
        var file=Environment.GetEnvironmentVariable("NESTED_SELFTEST_OUT");
        if(!string.IsNullOrEmpty(file))File.WriteAllLines(file,fails.SelectMany(f=>f.Value.Select(v=>f.Key+"\t"+v)));
        int bad=fails.Sum(f=>f.Value.Count);
        return $"nested-selftest {(bad==0?"PASS":"FAIL")} 内层礼盒 {boxes} 开盒 {opened} 问题 {bad}"+
            string.Concat(fails.Select(f=>$"\n  {f.Key}: {f.Value.Count} 例 {string.Join(' ',f.Value.Take(4))}"));
    }
}
