#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public static partial class GiftCatalog
{
    // 同版未登记的 10014910.stk。保留实际分类、全选和到期时间。
    private const string LegacyDrawingBox = """
#PVF_File

[name]
{8=`<13::name_10014910>`}	
[explain]
{8=`<13::explain_10014910>`}	
[flavor text]
{8=`<13::flavor_text_10014910>`}	
[grade]
1	
[rarity]
2	
[usable job]
`[all]`

[/usable job]

[attach type]
`[account]`

[minimum level]
30	
[cool time]
1000	
[icon]
`Item/stackable/consumption.img`
1896	
[stackable type]
`[booster selection]`
0	
[move wav]
`BONE_TOUCH`

[expiration date]
`2013-07-01 00:00:00`

[stack limit]
1	
[action usable place]
`[village]`
`[seria room]`

[/action usable place]

[booster category num]
1	5	
[booster selection num]
0	
[booster select category]
0	0	
[stackable]
10014885	1	10014886	1	10014887	1	10014888	1	10014889	1	
[/stackable]

[/booster select category]

[booster select category]
1	0	
[stackable]
10014890	1	10014891	1	10014892	1	10014893	1	10014894	1	
[/stackable]

[/booster select category]

[booster select category]
2	0	
[stackable]
10014895	1	10014896	1	10014897	1	10014898	1	10014899	1	
[/stackable]

[/booster select category]

[booster select category]
3	0	
[stackable]
10014900	1	10014901	1	10014902	1	10014903	1	10014904	1	
[/stackable]

[/booster select category]

[booster select category]
4	0	
[stackable]
10014905	1	10014906	1	10014907	1	10014908	1	10014909	1	
[/stackable]

[/booster select category]

[booster category name]
{8=`<13::booster_category_defaulttext_3>`}	{8=`<13::booster_category_22>`}	{8=`<13::booster_category_23>`}	{8=`<13::booster_category_24>`}	{8=`<13::booster_category_25>`}	{8=`<13::booster_category_26>`}	
[/booster category name]

[usable expired item]
""";

    private static bool LegacyChildAvailable(long id,long now)
    {
        if(!Definitions.Value.TryGetValue(id,out string? child))return false;
        if(RestoredNativeStacks.Calendar(id))return true;
        string date=Section(child,"expiration date").Trim('`');
        return DateTime.TryParseExact(date,"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,
            DateTimeStyles.None,out var cutoff) && now<new DateTimeOffset(cutoff,TimeSpan.FromHours(8)).ToUnixTimeSeconds();
    }

    // 只检查本轮从缺件名单中恢复的原盒，不改变同系列原先可用的盒子。
    internal static bool LegacyDrawingAvailable(long now) => LegacyChildAvailable(10014910,now);
    internal const string LegacyAvatarExpired="礼包内的光环或武器装扮礼盒已到期，原礼包已保留。";
    internal const string LegacyDrawingExpired="礼包内的设计图已到期，原礼包已保留。";
    private static void CheckLegacyDates(long source,long now)
    {
        if(source is >=10151698 and <=10151737 &&
           (!LegacyChildAvailable(10151651,now) || !LegacyChildAvailable(10151652,now)))
            throw new System.IO.InvalidDataException(LegacyAvatarExpired);
        if(source is 10093788 or 10014910 && !LegacyDrawingAvailable(now))
            throw new System.IO.InvalidDataException(LegacyDrawingExpired);
    }
}

internal static class LegacyArmorCN
{
    // 这 25 张原图纸同为 40 级、对应材质制作 5 级，实扣一件指定防具。
    internal sealed record Recipe(int Paper,string Kind,int Input,int Output,int Part,int InputLevel);
    internal static Recipe? Find(long item) => item switch
    {
        10014885 => new(10014885,"cloth",100050192,100050194,13,45),
        10014886 => new(10014886,"cloth",100100125,100100126,15,45),
        10014887 => new(10014887,"cloth",100150114,100150115,12,40),
        10014888 => new(10014888,"cloth",100200096,100200097,14,40),
        10014889 => new(10014889,"cloth",100250101,100250102,16,40),
        10014890 => new(10014890,"leather",100060122,100060123,13,45),
        10014891 => new(10014891,"leather",100110110,100110111,15,45),
        10014892 => new(10014892,"leather",100160079,100160080,12,40),
        10014893 => new(10014893,"leather",100210099,100210100,14,40),
        10014894 => new(10014894,"leather",100260103,100260104,16,40),
        10014895 => new(10014895,"larmor",100070142,100070149,13,45),
        10014896 => new(10014896,"larmor",100120136,100120143,15,45),
        10014897 => new(10014897,"larmor",100170127,100170134,12,40),
        10014898 => new(10014898,"larmor",100220124,100220131,14,40),
        10014899 => new(10014899,"larmor",100270121,100270128,16,40),
        10014900 => new(10014900,"harmor",100080122,100080130,13,45),
        10014901 => new(10014901,"harmor",100130119,100130126,15,45),
        10014902 => new(10014902,"harmor",100180109,100180116,12,40),
        10014903 => new(10014903,"harmor",100230109,100230116,14,40),
        10014904 => new(10014904,"harmor",100280097,100280104,16,40),
        10014905 => new(10014905,"plate",100090065,100090066,13,45),
        10014906 => new(10014906,"plate",100140060,100140061,15,45),
        10014907 => new(10014907,"plate",100190051,100190052,12,40),
        10014908 => new(10014908,"plate",100240054,100240055,14,40),
        10014909 => new(10014909,"plate",100290055,100290056,16,40),
        _ => null
    };
}
