#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FreshRoot;

// 商城重排后的商品表，以及在售旧礼盒缺少的开盒资料。
// 内容取自与本服务端配套的 (r)cerashop.etc、.stk 与 .equ，须与客户端 PVF 一起更换。
internal static class ShopCatalogCN
{
    private sealed record Group(string[] Jobs,int[] Options,int Case,long[] Items);
    private sealed record Data(uint[] Removed,long[][] Sales,Dictionary<long,string> Gifts,Group[] Rules);
    private static readonly Lazy<Data> Source=new(() =>
    {
        using var raw=typeof(ShopCatalogCN).Assembly.GetManifestResourceStream("FreshRoot.shop-cn.json.gz")
            ?? throw new InvalidDataException("缺少商城资料 shop-cn");
        using var input=new GZipStream(raw,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Data>(input) ?? throw new InvalidDataException("商城资料为空 shop-cn");
    });
    private static readonly Lazy<Dictionary<long,Group>> Rules=new(() =>
        Source.Value.Rules.SelectMany(g=>g.Items.Select(i=>(i,g))).ToDictionary(x=>x.i,x=>x.g));

    // [商品号, 物品号, 期限(0 为礼盒), 点券, 职业]
    internal static IReadOnlyList<long[]> Sales=>Source.Value.Sales;

    internal static void Apply(Dictionary<uint,CashShopCatalog.Offer> offers,
        Dictionary<uint,CashShopCatalog.AvatarOffer> avatars)
    {
        foreach(uint id in Source.Value.Removed){offers.Remove(id);avatars.Remove(id);}
        foreach(var sale in Source.Value.Sales)
        {
            uint id=checked((uint)sale[0]);
            if(offers.ContainsKey(id) || avatars.ContainsKey(id))throw new InvalidDataException("商品号重复 "+id);
            if(sale[2]==0)offers.Add(id,new(sale[1],1,sale[3]));
            else avatars.Add(id,new(sale[1],checked((byte)sale[2]),sale[3]));
        }
    }

    internal static void AddGifts(Dictionary<long,string> gifts)
    {
        foreach(var (id,text) in Source.Value.Gifts)gifts.TryAdd(id,text);
    }

    // 商城、售货机礼包开出的随机盒。每一项奖品都已逐件对过本版索引，且没有赠品期限。
    private static readonly HashSet<long> RandomBoxes=new()
    {
        10007316, 10007317, 10007318, 490700187, 490700188, 490700189, 490700782, 490700977,
        490700978, 490701130, 490701132, 490701740, 490701764, 490701797, 490702010, 490702044,
        490702175, 490702211, 490702317, 490702321, 490702326, 490702340, 490702361, 490702362,
        490702363, 490702965, 490703362, 490703386, 490703539, 490703793, 490703797, 490703819,
        490703957, 490703982, 490703983, 490704027, 490704044, 490704051, 490704064, 490704065,
        490704066, 490704067, 490704069, 490704406,
    };
    // 固定礼包和自选礼盒的内容已由原版 .stk 补齐，不再按「资料无法核实」保留。随机奖池只认上表。
    internal static bool Verified(long id)=>RandomBoxes.Contains(id) || Source.Value.Gifts.TryGetValue(id,out var text) &&
        !text.Contains("usable period",StringComparison.Ordinal) &&
        (text.Contains("`[usable cera package]`",StringComparison.Ordinal) ||
         text.Contains("`[booster selection]`",StringComparison.Ordinal));

    // 固定礼包每件装扮的可选属性。原索引和作品规则优先，两者都没有时才用商城资料。
    // Options 为空代表武器装扮、光环等没有属性可选。
    internal static bool TryRule(long item,out AvatarOptionRules.Rule rule)
    {
        if(FixedPackageAvatars.TryRule(item,out rule))return true;
        if(AvatarOptionRules.TryFind(item,out rule))return true;
        if(!Rules.Value.TryGetValue(item,out var group))return false;
        int sample=CN100.Mods.ModRules.CoatSample(group.Case);
        rule=new(group.Jobs,sample!=0 && AvatarOptionRules.TryFind(sample,out var table)
            ? group.Options.Union(table.Options).ToArray() : group.Options);
        return true;
    }

    // 客户端对没有属性可选的装扮送 FF。只认资料里明确没有选项的编号。
    internal static bool Plain(long item)=>TryRule(item,out var rule) && rule.Options.Length==0;
}
