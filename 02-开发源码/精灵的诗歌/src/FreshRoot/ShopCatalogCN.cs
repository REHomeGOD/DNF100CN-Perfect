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

    // 固定礼包和自选礼盒的内容已由原版 .stk 补齐，不再按「资料无法核实」保留。随机奖池不在此列。
    internal static bool Verified(long id)=>Source.Value.Gifts.TryGetValue(id,out var text) &&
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
