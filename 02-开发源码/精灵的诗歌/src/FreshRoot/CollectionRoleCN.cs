#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using CN100.Mods;

namespace FreshRoot;

public static partial class GiftCatalog
{
    // MOD-0002。按原装备 [usable job] 确定每页完整套装的适用职业，再合并同盒所有页面。
    // 原生部件和实发盒的编号不重叠。展示盒、赠品、其他商城不加入此表。
    private static readonly Lazy<Dictionary<long,ushort>> CollectionRoles=new(() =>
    {
        using var input=typeof(GiftCatalog).Assembly.GetManifestResourceStream("FreshRoot.collection-roles-cn.json.gz")
            ?? throw new InvalidDataException("缺少装扮职业资料。");
        using var gzip=new GZipStream(input,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Dictionary<long,ushort>>(gzip)
            ?? throw new InvalidDataException("装扮职业资料有误。");
    });

    private static bool RoleInMask(int job,ushort mask) =>
        job is >=0 and <16 && (mask & (1<<job))!=0;

    internal static bool CanBuyCollection(long item,int job)
    {
        var rules=ModCatalog.Data;
        if(rules.CollectionCera!=ModRules.CollectionPrice || !rules.Gifts.TryGetValue(item,out string? text) ||
           !CollectionRoles.Value.TryGetValue(item,out var mask) || !RoleInMask(job,mask))return false;
        // 老的实发盒有全职业标记，仍按整套实际可用范围限制。新盒还须符合本次合并的声明。
        string roles=Section(text,"usable job");
        if(roles.Length==0)return !text.Contains("[usable job]");
        var declared=Regex.Matches(roles,@"\x60\[([^\]\r\n]+)\]\x60")
            .Select(m=>m.Groups[1].Value).ToArray();
        return AvatarOptionRules.MatchesJob(job,declared);
    }

    internal static bool CollectionAvatarAllowed(long item,int job)
    {
        var rules=ModCatalog.Data;
        // 其他作品新增的装扮交给它自身的职业规则，未启用该货架时不改变通用装扮流程。
        return rules.CollectionCera!=ModRules.CollectionPrice || rules.Avatars.ContainsKey(item) ||
            !CollectionRoles.Value.TryGetValue(item,out var mask) || RoleInMask(job,mask);
    }

    private static void CheckCollectionSelection(long source,int job,List<Reward> rewards)
    {
        var rules=ModCatalog.Data;
        if(rules.CollectionCera!=ModRules.CollectionPrice || !rules.Gifts.ContainsKey(source) ||
           !CollectionRoles.Value.ContainsKey(source))return;
        // 在选择页的实际奖励集合校验以后、扣盒以前核验，不信任请求中的职业或标题。
        if(!CanBuyCollection(source,job) || rewards.Any(r=>r.Kind=="avatar"
            ? !CollectionAvatarAllowed(r.Item,job)
            : rules.Gifts.ContainsKey(r.Item) && CollectionRoles.Value.ContainsKey(r.Item) &&
                !CanBuyCollection(r.Item,job)))
            throw new InvalidDataException("当前职业无法使用所选装扮，请选择适用职业或款式。礼盒已保留。");
    }
}
