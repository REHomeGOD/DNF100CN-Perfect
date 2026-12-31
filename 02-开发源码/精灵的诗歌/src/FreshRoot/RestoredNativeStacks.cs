#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace FreshRoot;

// FIX-0009。只接入本版 STK 过期清单和原有物品上的固定截止。
// 领取周期、消耗、角色限制、活动开关、物品锁、仓库与入账仍由原事务处理。
internal static class RestoredNativeStacks
{
    internal sealed record Item(int Tab,int Limit,int Days,bool Daily,string Binding);
    internal sealed record Actor(int Minimum,int Maximum,string[] Jobs,bool Outside,bool NoAssault)
    {
        internal bool Allows(CharRow? row) => row!=null && row.Level>=Minimum && row.Level<=Maximum &&
            AvatarOptionRules.MatchesJob(row.Job,Jobs);
    }
    internal sealed record Ticket(int Kind,int Target,int Chance,int Low,int High,
        uint[] Targets,int Delay,Actor Actor);
    internal sealed record Potion(int Amount,int Daily,int Cooldown,int Below,bool Keep,Actor Actor);
    private sealed record Rules(Dictionary<long,Item> Items, HashSet<long> Calendar,
        Dictionary<long,Ticket> Craft, Dictionary<long,Potion> Fatigue, Dictionary<long,int> Tools,
        Dictionary<long,int[]> Selection, HashSet<long> Parents, HashSet<long> AsStack,
        HashSet<long> Held, HashSet<long> Protected, HashSet<long> Recovered);

    private static T Load<T>(string name)
    {
        using var file=typeof(RestoredNativeStacks).Assembly.GetManifestResourceStream("FreshRoot."+name+".json.gz")
            ?? throw new InvalidDataException("缺少本版物品规则 "+name);
        using var input=new GZipStream(file,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<T>(input) ?? throw new InvalidDataException("物品规则为空 "+name);
    }
    // 只恢复实际已取消绝对截止日、整盒所有奖励与子盒都能核实的条目。
    // 原池和每行权重原样读取，保留空白页的编号，不替换缺失奖励。
    private sealed record VerifiedBox(string Text,int Town,int Delay,long[] Stacks,long[] Fixed);
    private static readonly Lazy<Dictionary<long,VerifiedBox>> Additional=new(()=>
    {
        var boxes=Load<Dictionary<long,VerifiedBox>>("native-gift-complements-cn");
        foreach(long id in CharStore.GeneralRosterBoxes)
            boxes.Add(id,new(CharStore.GeneralRosterDefinition,0,0,[],[]));
        return boxes;
    });
    private static readonly Lazy<Rules> Source=new(()=>
    {
        var data=Load<Rules>("restored-native-stacks");
        foreach(var (id,box) in Additional.Value)
        {
            if(!data.Held.Remove(id) || data.Items.GetValueOrDefault(id) is not {Tab:65,Days:0,Daily:false} ||
               box.Town is <0 or >1 || box.Delay<0 || string.IsNullOrWhiteSpace(box.Text) ||
               box.Text.Contains("[expiration date]",StringComparison.Ordinal) || !data.Recovered.Add(id))
                throw new InvalidDataException("旧礼盒规则与本版原始清单不一致。");
            data.Calendar.Add(id);
            if(box.Text.Contains("[booster select category]",StringComparison.Ordinal))
                data.Selection[id]=[box.Delay,box.Town];
        }
        return data;
    });
    internal static Item? Find(long id)=>Source.Value.Items.GetValueOrDefault(id);
    internal static bool Calendar(long id)=>Source.Value.Calendar.Contains(id);
    internal static bool Parent(long id)=>Source.Value.Parents.Contains(id);
    internal static bool Holds(long id)=>Source.Value.Held.Contains(id);
    internal static bool CheckedGift(long id)=>Source.Value.Recovered.Contains(id);
    internal static bool StackProduct(long id)=>Source.Value.AsStack.Contains(id);
    internal static bool Preserve(long id)=>Find(id)!=null || Source.Value.Protected.Contains(id);
    // 本服只对有专用处理的券与受保护物品拦截通用扣除，其余药剂维持原 C44 消耗。
    internal static bool Dedicated(long id)=>Source.Value.Protected.Contains(id) || Holds(id) ||
        Craft(id)!=null || AvatarTool(id)!=0;
    internal static int SelectionPlace(long id)=>Source.Value.Selection.TryGetValue(id,out var n) ? n[1] : 0;
    internal static int SelectionDelay(long id)=>Source.Value.Selection.TryGetValue(id,out var n) ? n[0] : 0;
    internal static int AvatarTool(long id)=>Source.Value.Tools.GetValueOrDefault(id);
    internal static Ticket? Craft(long id)=>Source.Value.Craft.GetValueOrDefault(id);
    internal static Potion? Fatigue(long id)=>Source.Value.Fatigue.GetValueOrDefault(id);
    internal static bool TryBinding(long id,out string kind)
    {
        kind=Find(id)?.Binding ?? "";
        if(kind.Length==0)kind=RestoredEquipmentCN.Find(id)?.Attach ?? "";
        return kind.Length!=0;
    }

    internal static void AddGifts(Dictionary<long,string> gifts)
    {
        foreach(var (id,text) in Load<Dictionary<long,string>>("restored-native-pools"))
            gifts.TryAdd(id,text);
        foreach(var (id,box) in Additional.Value)
            if(!gifts.TryAdd(id,box.Text))throw new InvalidDataException("新核的旧礼盒与原奖励表重复。");
    }
    internal static void AddReinforcement(Dictionary<long,ReinforcementTickets.Ticket> entries)
    {
        foreach(var (id,rule) in Source.Value.Craft)
            if(rule.Kind==1)entries.TryAdd(id,new(rule.Target,rule.Chance,rule.High,
                rule.Targets.Length==0 ? null : new HashSet<uint>(rule.Targets)));
    }
    internal static void AddAmplification(Dictionary<long,int[]> entries)
    {
        foreach(var (id,rule) in Source.Value.Craft)
            if(rule.Kind==2)entries.TryAdd(id,[rule.Target,rule.Chance,rule.Low,rule.High]);
    }
    internal static void AddForging(Dictionary<long,WeaponCraftCN.ForgeRule> entries)
    {
        foreach(var (id,rule) in Source.Value.Craft)
            if(rule.Kind==3)entries.TryAdd(id,new(checked((byte)rule.Target),rule.Chance,
                rule.Targets.Length==0 ? null : new HashSet<uint>(rule.Targets)));
    }
    internal static void AddFatigue(Dictionary<long,FatiguePotions.Rule> entries,HashSet<long> sources)
    {
        foreach(var (id,rule) in Source.Value.Fatigue)
        {
            if(entries.TryAdd(id,new(rule.Amount,rule.Daily,rule.Cooldown,
                rule.Actor.Minimum,rule.Actor.Maximum,rule.Below)))sources.Add(id);
        }
    }
}

