#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace FreshRoot;

// 逐个商品按标示职业实际购买对应的礼盒并开一次，不写存档。
public static partial class GiftCatalog
{
    internal static string ShopSelfTest()
    {
        const int slot=82;
        var fails=new SortedDictionary<string,List<string>>();
        void Fail(string why,string what)
        {
            if(!fails.TryGetValue(why,out var list))fails.Add(why,list=new());
            list.Add(what);
        }
        static int Choice(long id,int job)
        {
            if(!ShopCatalogCN.TryRule(id,out var rule) || rule.Options.Length==0)return 255;
            // 协战师、蓝拳使者的上衣取新增的最后一项，确认新技能也开得了。
            if(AvatarSlot(id)==3 && (job==5 && rule.Options.Contains(101) || job==14 && rule.Options.Contains(83)))return job==5 ? 124 : 107;
            foreach(int option in rule.Options.OrderBy(x=>x))
                if(FixedPackageAvatars.SkillFits(job,id,option))return option;
            return rule.Options.Min();
        }
        int boxes=0,avatars=0,opened=0;
        // 外层固定礼包里的自选盒也要逐一开过。
        static IEnumerable<(uint Id,long Item,int Job,long Period,bool Inner)> Entries()
        {
            foreach(var sale in ShopCatalogCN.Sales)
            {
                yield return ((uint)sale[0],sale[1],(int)sale[4],sale[2],false);
                if(sale[2]!=0 || sale[1] is <490987000 or >490988419 || !Definitions.Value.TryGetValue(sale[1],out var outer))continue;
                var data=Numbers(Section(outer,"package data"));
                for(int i=0;i+1<data.Length;i+=2)yield return ((uint)sale[0],data[i],(int)sale[4],0,true);
            }
            // 售货机抽出的礼包也要每个可用职业都开得了。
            foreach(var prize in BlackDiamondVending.Machines[6].Prizes)
                for(int job=0;job<16;job++)
                    if((prize.Jobs>>job&1)!=0)yield return (0,prize.Item,job,0,true);
        }
        foreach(var (id,item,job,period,inner) in Entries())
        {
            if(period!=0)
            {
                avatars++;
                if(!CashShopCatalog.TryGetAvatar(id,out var offer) || offer!.Item!=item || offer.Period!=3 || offer.Cera<=0)Fail("单件商品表",item.ToString());
                if(AvatarSlot(item)<0)Fail("单件无部位",item.ToString());
                continue;
            }
            boxes++;
            string tag=item+"@"+job;
            if(!inner && (!CashShopCatalog.TryGet(id,out var gift) || gift!.Item!=item || gift.Cera<=0)){Fail("礼盒商品表",tag);continue;}
            if(!Definitions.Value.TryGetValue(item,out var text)){Fail("无开盒资料",tag);continue;}
            var row=new CharRow(1,"selftest",0,"test",100,job,
                CharStore.NewState(job,100).Replace("\"inventory\":[]",$"\"inventory\":[[{slot},{item},1]]"));
            string type=Section(text,"stackable type");
            try
            {
                using var ms=new MemoryStream();using var w=new BinaryWriter(ms);
                w.Write((ushort)slot);
                List<byte[]> bodies=new();ushort opcode=160;
                if(type.StartsWith("`[usable cera package]`"))
                {
                    opcode=510;
                    var values=Numbers(Section(text,"package data"));
                    var list=values.Where((_,i)=>i%2==0).Where(x=>AvatarSlot(x)>=0 && !ShopCatalogCN.Plain(x)).ToArray();
                    w.Write((byte)list.Length);
                    foreach(long x in list){w.Write((uint)x);int c=Choice(x,job);w.Write((byte)c);}
                    bodies.Add(ms.ToArray());
                }
                else if(type.StartsWith("`[booster selection]`"))
                {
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
                        // 只挑本职业能穿的类别。没有职业资料的旧装扮交给原规则。
                        if(all.Any(x=>x.Avatar && ShopCatalogCN.TryRule(x.Id,out var r) && r.Jobs.Length!=0 && !AvatarOptionRules.MatchesJob(job,r.Jobs)))continue;
                        var pick=want==0?all:all.Take(want).ToList();
                        using var b=new MemoryStream();using var o=new BinaryWriter(b);
                        o.Write((ushort)slot);o.Write(1u);o.Write(byte.Parse(head.Groups[1].Value));o.Write(byte.Parse(head.Groups[2].Value));
                        foreach(var x in pick)o.Write((uint)x.Id);
                        var av=pick.Where(x=>x.Avatar).ToList();o.Write((byte)av.Count);
                        foreach(var x in av){o.Write((uint)x.Id);o.Write((byte)Choice(x.Id,job));}
                        o.Write((byte)0);bodies.Add(b.ToArray());
                    }
                    if(bodies.Count==0){Fail("没有本职业可选的类别",tag);continue;}
                }
                else {w.Write(1u);bodies.Add(ms.ToArray());}
                string? error=null;
                foreach(var body in bodies)
                {
                    try
                    {
                        var plan=Build(row,body,opcode,0,0);opened++;
                        if(plan.Rewards.Count==0)error="没有奖励";
                        else if(plan.Avatars.Any(a=>a.Period!=3))error="含限时装扮";
                        else if(plan.Rewards.Any(r=>r.Kind=="avatar" && !AvatarOptionRules.CanWear(row,r.Item,r.Ability)))error="开出本职业不能穿的装扮";
                    }
                    catch(Exception e) when(e is InvalidDataException or InvalidOperationException or KeyNotFoundException or OverflowException or FormatException){error=e.Message;}
                    if(error!=null)break;
                }
                if(error!=null)Fail(error,tag);
            }
            catch(Exception e) when(e is InvalidDataException or InvalidOperationException or FormatException){Fail("解析 "+e.Message,tag);}
        }
        // 各张表里协战师、蓝拳使者的整表上衣都要有新增技能，原有选项一个不少，基础职业外的表不能多出来。
        var sampleRow=new CharRow(1,"selftest",0,"test",100,5,CharStore.NewState(5,100));
        int coats=0;
        foreach(var (job,sample,count,last) in new[]{(5,1640037L,109,124),(14,415500001L,107,107)})
        {
            var who=sampleRow with {Job=job};
            if(!AvatarOptionRules.TryFind(sample,out var full) || full.Options.Length!=count || full.Options.Max()!=last)Fail("上衣技能表",job.ToString());
            else for(int option=0;option<255;option++)
            {
                bool want=full.Options.Contains(option);
                if(AvatarOptionRules.CanWear(who,sample,option)!=want)Fail("上衣穿戴",job+":"+option);
                if(AvatarChangeCN.Allowed(who,2660834,sample,option,out _)!=want)Fail("上衣调整箱",job+":"+option);
                if(want)coats++;
            }
        }
        if(CareerCoats.Native(13,85)!=85 || AvatarOptionRules.TryFind(414500002,out var lancer) && lancer.Options.Length!=84)Fail("上衣技能表","魔枪士");
        // 蓝拳使者开「兽人守护神礼包 (女圣职者-3)」的实机请求，上衣选第 92 项。
        try
        {
            var who=new CharRow(1,"selftest",0,"test",100,14,
                CharStore.NewState(14,100).Replace("\"inventory\":[]","\"inventory\":[[3,490701978,1]]"));
            var plan=Build(who,Convert.FromHexString("0300085FCAC418036EF1C418037818C518022B55C418021007C4185C182EC41800387CC418044BA3C41800"),510,0,0);
            if(!plan.Rewards.Any(r=>r.Item==415500048 && r.Ability==92))Fail("实机礼包","上衣属性不符");
        }
        catch(InvalidDataException e){Fail("实机礼包",e.Message);}
        if(string.Join(",",OnlineWelfare03.Arrived(5,1,5,3))!="金苹果礼盒,甜瓜礼盒" || OnlineWelfare03.Arrived(5,4,6,1) is not ["突变草莓礼盒"] ||
           OnlineWelfare03.Arrived(5,3,6,0) is not ["水果礼盒"])Fail("水果信提示","档位名称");
        opened+=coats;
        var file=Environment.GetEnvironmentVariable("SHOP_SELFTEST_OUT");
        if(!string.IsNullOrEmpty(file))File.WriteAllLines(file,fails.SelectMany(f=>f.Value.Select(v=>f.Key+"\t"+v)));
        int bad=fails.Sum(f=>f.Value.Count);
        return $"shop-selftest {(bad==0?"PASS":"FAIL")} 单件 {avatars} 礼盒 {boxes} 开盒 {opened} 问题 {bad}"+
            string.Concat(fails.Select(f=>$"\n  {f.Key}: {f.Value.Count} 例 {string.Join(' ',f.Value.Take(4))}"))+
            "\n"+NestedSelfTest(Entries().Where(e=>e.Period==0 && Definitions.Value.ContainsKey(e.Item)).Select(e=>e.Item));
    }
}
