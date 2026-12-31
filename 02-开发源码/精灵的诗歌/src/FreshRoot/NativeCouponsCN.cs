#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace FreshRoot;

// FIX-0007/0008/0014。只扩展物品使用入口。售卖、领取、原活动时间和库存仍由各自流程校验。
// 本版 STK 同动作补表。Page 0 任务，1 背包，2 个人金库，3 账号金库，4 指定等级的金库工具。
internal static class NativeCouponsCN
{
    internal sealed record Coupon(int Page,int Level,int Stage,int Slot,uint[] Quests,bool Single,
        int Days,bool Street,bool NoRaid,int Jobs,bool NoKnight34,int Tool)
    {
        internal bool Allows(CharRow row) => row.Level>=Level &&
            (Jobs==65535 || row.Job is >=0 and <16 && (Jobs & (1<<row.Job))!=0) &&
            (!NoKnight34 || row.Job!=12 || (CharStore.GetGrowType(row)&15) is not (3 or 4));
    }

    private static Dictionary<long,Coupon> Read()
    {
        using var file=typeof(NativeCouponsCN).Assembly.GetManifestResourceStream("FreshRoot.native-coupons-cn.json.gz")
            ?? throw new InvalidDataException("缺少成长与扩容道具表。");
        using var stream=new GZipStream(file,CompressionMode.Decompress);
        var all=JsonSerializer.Deserialize<Dictionary<long,Coupon>>(stream);
        if(all==null || all.Count!=559)throw new InvalidDataException("成长与扩容道具表不完整。");
        foreach(var (id,rule) in all)
        {
            if(id<=0 || rule.Page is <0 or >4 || rule.Level is <1 or >100 || rule.Jobs is <1 or >65535 ||
                rule.Days<0 || rule.Days>0 && !rule.Single ||
                rule.Page==0 && (rule.Stage is <0 or >2 || (rule.Stage==0)!=(rule.Quests.Length>0)) ||
                rule.Page!=0 && (rule.Stage!=0 || rule.Slot!=0 || rule.Quests.Length!=0) ||
                (rule.Page==4)!=(rule.Tool>0))
                throw new InvalidDataException("成长与扩容道具规则不完整 "+id);
        }
        return all;
    }

    internal static readonly Dictionary<long,Coupon> Data=Read();
    internal static Coupon? Find(long id)=>Data.GetValueOrDefault(id);
}

public sealed partial class CharStore
{
    // 新增的限时道具只读原格发放时登记的期限。无时间记录的在库物品不按今天起算。
    private static bool MatchesCoupon(CharRow row,int slot,long item,NativeCouponsCN.Coupon rule)
    {
        if(!rule.Allows(row))return false;
        if(rule.Days==0)return true;
        var root=ReadState(row.StateJson).RootElement;
        return root.TryGetProperty(AdventureExpiry,out var table) && table.ValueKind==JsonValueKind.Object &&
            table.TryGetProperty(slot.ToString(),out var stamp) && stamp.ValueKind==JsonValueKind.Array &&
            stamp.GetArrayLength()==2 && stamp[0].ValueKind==JsonValueKind.Number &&
            stamp[0].TryGetInt64(out var id) && id==item && stamp[1].ValueKind==JsonValueKind.Number &&
            stamp[1].TryGetInt64(out long end) && end>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    }
}

