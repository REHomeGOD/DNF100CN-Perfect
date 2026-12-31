using System.Collections.Generic;
namespace FreshRoot;

// 商城積分（活動 2602）目錄。數值來源：PVF etc/chn_mileageshopmission.etc、
// etc/mileageshop_chn.etc、etc/(r)cerashop.etc 的 [mileage rate by category] 與
// [specific product mileage]、stackable 的 [add mileage]。
public static class MileageCN
{
    public const ushort Event = 2602;
    // 任務：(編號, 目標, 任務點數)。前 9 項出自 chn_mileageshopmission.etc；
    // 第 10 項該檔沒有，只有字串 chn_mileage_mission_09（消耗2個聖者遺物箱），
    // 目標 2 與點數 150 未在 PVF 核到，列為沒把握（見 040 結果）。
    public static readonly (int Id,int Goal,int Points)[] Missions =
    {
        (1,3,100),(2,2,150),(3,15,120),(4,10800,50),(5,300,150),
        (6,6,120),(7,5000000,100),(8,500,150),(9,3,80),(10,2,150),
    };
    // [mission point reward]：(累計任務點數門檻, 積分)
    public static readonly (int Points,int Mileage)[] Stages =
        { (200,50),(400,100),(600,150),(800,200) };
    // mileageshop_chn.etc [item]/[item second]：(商品編號, 物品, 數量, 積分價)
    public sealed record Offer(uint Sku,int Item,int Count,int Price);
    public static readonly Dictionary<uint,Offer> Offers = new()
    {
        [1000296]=new(1000296,490710938,1,2500),[1000295]=new(1000295,490710937,1,1500),
        [1000294]=new(1000294,490710936,1,2000),[1000293]=new(1000293,490710935,1,3500),
        [1000292]=new(1000292,490710922,1,1500),[1000289]=new(1000289,490710932,1,0),
        [1000288]=new(1000288,490710931,1,0),
        [1000298]=new(1000298,490710939,10,100),[1000297]=new(1000297,490710939,1,10),
        [1000302]=new(1000302,490710945,10,500),[1000301]=new(1000301,490710945,1,50),
        [1000299]=new(1000299,490710940,1,100),[1000300]=new(1000300,490710941,1,200),
    };
    // mileageshop_chn.etc [purchasing limit]：商品編號 -> 上限（週期欄位未核，見結果）
    public static readonly Dictionary<uint,int> PurchaseLimits = new()
    {
        [1000296]=1,[1000295]=2,[1000294]=1,[1000293]=1,[1000292]=1,[1000291]=9,
    };
    // 積分袋：物品 -> [add mileage] 數值（PVF stackable/cash）
    public static readonly Dictionary<int,int> Bags = new()
    {
        [490701141]=300,[490702045]=501,[490703801]=501,[490704643]=888,
        [490705399]=400,[490705496]=400,[490705497]=700,[490705498]=1000,
        [490705499]=2000,[490706046]=501,[490707209]=666,[490707939]=600,
        [490708546]=501,[490709233]=50,[490709239]=20,[490709348]=150,
        [490709349]=10,[490709350]=100,[490709351]=25,[490709588]=50,
        [490709594]=20,[490709750]=101,[490710368]=50,[490710369]=20,
        [490710931]=50,[490710932]=20,
    };
    // (r)cerashop.etc [specific product mileage]：商品編號 -> 固定返還積分
    public static readonly Dictionary<uint,int> SpecificMileage = new()
    {
        [102925]=3,[102926]=12,[102927]=24,[102928]=118,[102929]=140,[102930]=232,
        [100817]=2,[100882]=2,[100542]=2,[100539]=2,[100540]=2,[100541]=2,
        [100537]=2,[100538]=2,[100818]=5,[100883]=3,[100550]=5,[100547]=5,
        [100548]=3,[100549]=5,[100545]=3,[100546]=3,[103938]=0,[103939]=0,
        [103940]=0,[103941]=0,[4361589]=150,[105806]=267,[105807]=33,
        [105808]=133,[105809]=167,[105810]=33,[105811]=33,[105812]=33,
        [105813]=33,[105814]=33,[105815]=33,[105816]=27,[105817]=27,
        [105818]=20,[105819]=20,[105820]=3,[105821]=3,[105906]=200,
        [106198]=3,[106199]=28,[106200]=118,[106201]=230,
    };
    // [mileage rate by category] 多數分類 3（%），item event 類 1（%）；
    // 我方商品目錄未保留分類，無法區分 1% 分類，先用 3%，列為沒把握。
    public const int DefaultRatePercent = 3;
    // mileageshop_chn.etc [limit mileage by cash]
    public const int CashMileageCap = 20000;
    public static long Rebate(uint sku,long spentCera)
    {
        if (spentCera<=0) return 0;
        if (SpecificMileage.TryGetValue(sku,out int fixedAmount)) return fixedAmount;
        return spentCera*DefaultRatePercent/100;
    }
}
