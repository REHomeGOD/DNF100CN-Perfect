#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

// runebook.etc supplies the job, branch and skill. Read rarity, level and
// rune option from each actual script. The order changes between releases.
internal static class RuneBook
{
    internal sealed record Entry(uint Item,int Family,int Rarity,int Job,int Grow,int Skill,int Level,int Camp)
    {
        internal bool Own(CharRow row) => Job==row.Job && Grow==Branch(row);
        internal bool CanWear(CharRow row) => Own(row) && row.Level>=Level;
    }
    internal sealed record Chest(int Family,int Mode,int Mask,int Level,int Delay,bool AnyJob,int FixedJob,bool Enabled);
    private sealed record Choice(int Family,int Mode,int Own,int[] Weights);
    internal sealed record CompoundRule(int Family,int Mode,int Rarity,int Count,int Price,int Upgrade,int Own);
    private sealed record Catalog(int[][] Items,Choice[] Choices,Dictionary<long,Chest> Boxes,CompoundRule[] Compound);
    // 只索引本组原表中已有的职业和转职。每个下标只存一次，不为各职业复制外职业物品。
    private sealed class Pool
    {
        internal readonly Entry[] All;
        private readonly Lazy<Dictionary<(int Job,int Grow),int[]>> byRole;

        internal Pool(Entry[] all)
        {
            All=all;
            byRole=new(()=>Enumerable.Range(0,all.Length)
                .GroupBy(i=>(all[i].Job,all[i].Grow))
                .ToDictionary(g=>g.Key,g=>g.ToArray()));
        }

        internal int[] Positions(int job,int grow) =>
            byRole.Value.GetValueOrDefault((job,grow)) ?? Array.Empty<int>();
    }

    private sealed class Index
    {
        internal readonly Dictionary<long,Entry> Entries;
        internal readonly Dictionary<(int,int),Pool> Pools;
        internal readonly Dictionary<(int,int),Choice> Choices;
        internal readonly Dictionary<(int,int,int),CompoundRule> Compound;
        internal readonly Dictionary<long,Chest> Boxes;
        internal Index()
        {
            using var file=typeof(RuneBook).Assembly.GetManifestResourceStream("FreshRoot.rune-book.json.gz")
                ?? throw new InvalidDataException("缺少本版符文护石表。");
            using var input=new GZipStream(file,CompressionMode.Decompress);
            var data=JsonSerializer.Deserialize<Catalog>(input)??throw new InvalidDataException("符文护石表为空。");
            Entries=data.Items.Select(v=>new Entry((uint)v[0],v[1],v[2],v[3],v[4],v[5],v[6],v[7]))
                .ToDictionary(v=>(long)v.Item);
            Pools=Entries.Values.GroupBy(v=>(v.Family,v.Rarity)).ToDictionary(g=>g.Key,g=>new Pool(g.ToArray()));
            Choices=data.Choices.ToDictionary(v=>(v.Family,v.Mode));
            Compound=data.Compound.ToDictionary(v=>(v.Family,v.Mode,v.Rarity));
            Boxes=data.Boxes;
        }
    }
    private static readonly Lazy<Index> Data=new(()=>new Index());
    internal static int Branch(CharRow row) => row.Job is 9 or 10 ? 0 : CharStore.GetGrowType(row)&15;
    internal static Entry? Find(long item) => Data.Value.Entries.GetValueOrDefault(item) ?? ModCareers.TalismanEntry(item);
    // 10317434 is the actual group-5 award. Both scripts have
    // [rune random box] 2 0, minimum level 1, all jobs, no cooldown.
    internal static Chest? Box(long item) =>
        // 魔界大战挑战的符文原石 [rune random box] 1 6，使用本版已登记的家族和权重。
        item switch
        {
            10315231 => new Chest(1,6,65535,1,0,false,-1,true),
            // 1.3 补登记的原石，家族和权重在本版表中已有。
            10315232 => new Chest(0,7,65535,1,0,false,-1,true),
            10318783 => new Chest(1,7,65535,1,0,false,-1,true),
            10318784 => new Chest(0,9,65535,1,0,false,-1,true),
            10318785 or 490022987 => new Chest(2,1,65535,1,0,false,-1,true),
            490017619 => new Chest(0,3,65535,1,100,true,-1,true),
            _ => null
        } ??
        Data.Value.Boxes.GetValueOrDefault(item switch
        {
            10317434 => 10317420,
            10317433 or 10318061 => 10317422,  // [rune random box] 0 8
            _ => item
        });
    internal static CompoundRule? Rule(int family,int mode,int rarity) =>
        Data.Value.Compound.GetValueOrDefault((family,mode,rarity));

    // runebook.etc maps items per skill. Keep the original organization on rune upgrades.
    internal static Entry? UpgradeOf(Entry source)
    {
        if(ModCareers.NextCareerItem(source) is {} career)return career;
        int family=source.Family==1 ? 2 : 0;
        if (!(source is {Family:1,Rarity:3} or {Family:0,Rarity:2}) ||
            !Data.Value.Pools.TryGetValue((family,3),out var targets))return null;
        Entry? result=null;
        foreach(int position in targets.Positions(source.Job,source.Grow))
        {
            var item=targets.All[position];
            if(item.Skill!=source.Skill || item.Camp!=source.Camp)continue;
            if(result!=null)return null;
            result=item;
        }
        return result;
    }
    internal static Entry? Draw(int family,int rarity,int job,int grow,int own,bool allowAny,Random random,bool career=false)
    {
        if(!Data.Value.Pools.TryGetValue((family,rarity),out var pool))return null;
        var all=pool.All;
        bool assigned=grow>0 || job is 9 or 10;
        if(!assigned)return !allowAny && own==10000 ? null : all[random.Next(all.Length)];
        bool local=random.Next(10000)<own;
        var positions=pool.Positions(job,grow);
        int count=local ? positions.Length : all.Length-positions.Length;
        // 原表没有两职业第五转职的条目，抽到本职业时改用 1.3 的护石和符文。
        if(count==0)return local && career ? ModCareers.DrawCareerItem(job,family,rarity,random) : null;
        int index=random.Next(count);
        if(local)return all[positions[index]];

        // 外职业抽取取得原顺序中的第 index 项。遇到要排除的下标就向后顺移一位。
        foreach(int excluded in positions)
        {
            if(excluded>index)break;
            index++;
        }
        return all[index];
    }

    internal static Entry? DrawBox(CharRow row,Chest box,Random random)
    {
        if(!box.Enabled || row.Job is <0 or >=16 || (box.Mask&(1<<row.Job))==0 || row.Level<box.Level ||
           !Data.Value.Choices.TryGetValue((box.Family,box.Mode),out var choice))return null;
        int roll=random.Next(10000);
        for(int i=0;i<choice.Weights.Length;i+=2)
        {
            roll-=choice.Weights[i+1];
            if(roll>=0)continue;
            bool special=box.FixedJob>=0;
            return Draw(box.Family,choice.Weights[i],special?box.FixedJob:row.Job,special?5:Branch(row),
                choice.Own,box.AnyJob,random,!special && ModCareers.MayOpenTalisman(row,row.Job));
        }
        return null;
    }
}
