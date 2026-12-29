using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Validate the complete request against one snapshot, then commit slots and gold together.
    public static bool TryPrepareSale(CharRow row, IReadOnlyList<(byte List, ushort Slot, uint Count)> lines,
        out string state, out long total, out string detail)
    {
        state = row.StateJson;
        total = 0;
        detail = "";
        if (lines.Count == 0) return false;
        var bag = GetInventory(row);
        var seen = new HashSet<int>();
        var root = JsonNode.Parse(state)!.AsObject();
        var sold = new List<string>();
        var gold = GetGold(row);
        Dictionary<int, CraftState>? craft = null;
        foreach (var (list, slot, count) in lines)
        {
            if (list != 0 || slot < 3 || count == 0 || !seen.Add(slot) ||
                LockedForCraft(root, slot)) return false;
            int index = FindUniqueBagSlot(bag, slot);
            if (index < 0) return false;
            var item = bag[index];
            // 失效实物只保留格位。不能把其占位视作默认 10 金币杂物。
            if (item.ItemId<=0) return false;
            if (RestoredEquipmentCN.Charm(item.ItemId)) return false; // 无原售价值的符咒不走杂物售价。
            // 圣域之痕和待开盒没有本版可核实的售价，不能落入 10 金币的普通杂物分支。
            if (item.ItemId == Sanctuary.Mark || Sanctuary.DelayedGift(item.ItemId)) return false;
            // Only the trading system may credit time stones. Also blocks shortcut sales.
            if (item.ItemId == TerraniumCN.Stone || ModCatalog.HiddenCollectionCoin(item.ItemId) ||
                ModCatalog.ProtectedCoinGift(item.ItemId)) return false;
            if (ModCatalog.Coin(item.ItemId)!=null && !AllowedBagPosition(row,item.ItemId,slot)) return false;
            // 灵魂只从原固定格按当前合包价出售，停用后恢复固定格保护。
            int fixedSlot=FixedCubeSlot(item.ItemId);
            int soulPrice=fixedSlot is >=369 and <=373 && slot==fixedSlot
                ? ModCatalog.Data.SoulSales?.GetValueOrDefault(item.ItemId) ?? 0 : 0;
            if (item.Count < count || AdventureRules.Product(item.ItemId) != null ||
                slot is >=9 and <=64 && (craft ??= GetCraftState(row)).GetValueOrDefault(slot)?.Fusion!=null ||
                slot is >= 177 and <= 232 ||
                fixedSlot >= 0 && soulPrice<=0 && !LegacyGoldCube(item.ItemId,slot)) return false;
            int category = CategoryRange(item.ItemId).Start;
            if (category == 177) return false;
            bool gear = category == 9;
            // Verified CN100 stackables only. The ore descriptions also give
            // the exact payouts for the 200 per mille rate in pricetable.tbl.
            int unit = soulPrice>0 ? soulPrice : gear ? EquipmentMetadata.SellPrice(item.ItemId) : item.ItemId switch
            {
                // CN100 固定晶块仍在前面的槽位保护中。仅收录本版有明确 [value] 的物品。
                3038 or 3039 or 3040 or 3041 => 500 * 200 / 1000,
                3042 => 400 * 200 / 1000,
                3047 or 3166 or 3167 => 10 * 200 / 1000,
                10316275 => 1_250_000 / 5,
                10316276 => 2_500_000 / 5,
                10316277 => 5_000_000 / 5,
                10317908 => 500_000 / 5,
                3175 or 3161 or 3162 or 3163 or 3164 or 10000224 => 5 * 200 / 1000,
                1004 => 5 / 5,
                1006 or 1007 or (>=1020 and <=1023) => 200 / 5,
                1016 or 1026 or 1029 or 2680806 or 2680807 => 320 / 5,
                1017 or 1018 => 400 / 5,
                1024 or 1027 or 1028 or 1030 => 800 / 5,
                2749124 => 40_000 / 5,
                (>=10149044 and <=10149054) or (>=10149056 and <=10149060) or 10149062 or 10149074 or
                    10149078 or 10149083 or (>=10162995 and <=10162998) or 10317368 => 75_000 / 5,
                10149055 or 10149061 or (>=10149067 and <=10149073) or (>=10149075 and <=10149077) or
                    10149079 or (>=10149084 and <=10149088) or (>=10160467 and <=10160469) => 150_000 / 5,
                (>=10149063 and <=10149066) or (>=10149080 and <=10149082) => 250_000 / 5,
                10160931 or 10163136 or 10312870 => 0,
                10159421 => 20_000 * 200 / 1000,
                10159425 => 5_000_000 * 200 / 1000,
                // 佧修派饰品原件与 10319585..88 的 [value] 相同。先除再乘避免溢出。
                10310933 or 10319585 => 50_000_000 / 5,
                10310934 or 10319586 => 25_000_000 / 5,
                10310935 or 10319587 => 12_500_000 / 5,
                10310936 or 10319588 => 5_000_000 / 5,
                _ when ModCatalog.Coin(item.ItemId) is {} coin => coin.Sell,
                _ => NativeStackSale(item.ItemId)
            };
            if (unit <= 0 || (gear && count != 1)) return false;
            long credit = (long)unit * count;
            if (credit > int.MaxValue - gold - total) return false;
            total += credit;
            sold.Add($"{slot}:{item.ItemId}x{count}@{unit}");
            if (item.Count > count)
                bag[index] = (slot, item.ItemId, item.Count - count);
            else
            {
                bag.RemoveAt(index);
                if (gear)
                    state = WithoutChangeAbility(WithoutDurability(WithoutUnsealed(state, slot), slot), slot);
            }
        }
        string written = WithInventory(state, bag);
        if (ReferenceEquals(written, state)) return false;
        string debited = ForgetMissingCraft(written, bag);
        string credited = WithGold(debited, gold + (int)total);
        if (ReferenceEquals(credited, debited)) return false;
        detail = string.Join(",", sold);
        state = credited;
        return true;
    }

    // CN100 STK [value] with pricetable.tbl [rate] 200 per mille, truncated
    // per unit before the quantity multiplier. A zero unit price uses the
    // existing full-sale refusal above. Never substitute the shop [price].
    private static int NativeStackSale(long item) => item switch
    {
        >=1195 and <=1197 or >=7785 and <=7787 or 8562 or 2680664 or 2680669 or 2680902 or 2682575 or 2683402 or
        2749330 or 10002388 or >=10002501 and <=10002503 or >=10002611 and <=10002616 or
        >=10002625 and <=10002628 or >=10002765 and <=10002768 or 10003038 or 10003656 or
        >=10004744 and <=10004748 or >=10004962 and <=10004967 or 10006055 or 10007182 or
        10007246 or 10007247 or 10007545 or 10007546 or >=10007847 and <=10007850 or
        10008650 or 10008651 or >=10008906 and <=10008909 or 10094738 or 10099861 or 10099862 or
        >=10099865 and <=10099867 or >=10099869 and <=10099871 or 10099875 or >=10099884 and <=10099886 or
        10099896 or 10099897 or >=10146786 and <=10146789 or 10159603 or 10159920 or
        >=10161084 and <=10161086 or >=10163130 and <=10163135 or 10164638 or >=10305037 and <=10305039 or
        10306761 or >=10307150 and <=10307152 or 10308561 or >=10308797 and <=10308799 or 10309055 or
        10309343 or >=10312384 and <=10312390 or 10313644 or 10313645 or 10314806 or 10315106 or
        10315160 or 10315778 or 10316037 or 10316225 or 10316274 or 10316307 or 10316917 or 10317011 or
        10319282 or 10320167 or 490001238 or 490001384 or 490002313 or >=490004378 and <=490004380 or
        490005482 or 490005483 or >=490005582 and <=490005584 or 490006816 or 490006981 or 490007134 or
        490007530 or >=490007844 and <=490007847 or 490007849 or 490007850 or 490007855 or 490007856 or
        490007909 or 490007911 or 490007913 or 490008623 or 490008689 or 490008690 or
        >=490009181 and <=490009183 or 490009235 or 490010211 or 490010896 or 490011252 or 490011253 or
        490011548 or >=490011848 and <=490011850 or 490013068 or 490013090 or 490013271 or 490013279 or
        >=490013825 and <=490013833 or 490013850 or 490014071 or >=490014487 and <=490014490 or
        490015880 or 490015900 or 490015901 or 490015909 or 490015913 or 490015917 or 490015922 or
        490016662 or 490016956 or 490016957 or 490017371 or 490018228 or 490018254 or 490018324 or
        490018472 or 490020106 or >=490020927 and <=490020929 or 490021189 or 490021191 or 490021197 or
        490021208 or 490021209 or 490021214 or 490021920 or 490022836 or 490023020 or 490023021 or
        >=490023035 and <=490023037 or 490023443 or >=490025685 and <=490025687 or 490025695 or
        490705657 or 490706393 or 490706394 or 490710219 => 0,
        7037 or 7039 or 7089 or >=7110 and <=7157 or >=7189 and <=7193 or >=7195 and <=7247 or
        >=7500 and <=7510 or >=7619 and <=7621 or >=7626 and <=7631 or 7710 or >=7748 and <=7772 or
        >=7866 and <=7896 or >=7918 and <=7923 or >=8088 and <=8093 or >=8568 and <=8572 or
        >=8644 and <=8649 or >=2680325 and <=2680327 or 2680504 or >=2680588 and <=2680657 or 2680697 or
        >=2680831 and <=2680900 or 2680950 or 2680999 or 2749000 or >=2749098 and <=2749109 or
        >=2749251 and <=2749320 or 2749376 or 2749391 or >=2749547 and <=2749628 or 2749688 or
        >=10001077 and <=10001101 or >=10001151 and <=10001160 or 10001171 or >=10001173 and <=10001183 or
        10001195 or >=10001197 and <=10001207 or 10001219 or >=10001221 and <=10001231 or 10001243 or
        10001798 or 10004029 or 10004529 or >=10007249 and <=10007251 or 10007530 or
        >=10014959 and <=10014972 or 10014985 or 10014986 or 10093401 or 490001561 or 490001562 => 1,
        3207 or 3651 or 3652 or 3658 or 3660 or >=2600054 and <=2600063 or >=2600065 and <=2600070 or
        >=2600073 and <=2600107 or >=2600137 and <=2600152 or 2600155 or >=2600278 and <=2600293 or
        >=2600401 and <=2600412 or >=2600492 and <=2600496 or >=2600502 and <=2600506 or
        >=2600512 and <=2600516 or >=2600563 and <=2600574 or 2600576 or 2600577 or
        >=2600615 and <=2600620 or 2600653 or 2749470 or 10015514 or >=10015713 and <=10015715 or
        10015722 or 10088439 or >=10088689 and <=10088691 or 10146492 or 10159141 or 10305940 or
        10313633 or 10320419 or 490022671 => 2,
        8650 or 8653 or >=10000014 and <=10000035 or 10001799 or 10094607 => 20,
        2682777 => 80,
        10001102 or >=10001129 and <=10001150 or >=10003724 and <=10003729 or >=10012136 and <=10012150 or
        >=10014973 and <=10014984 or 10015107 or 10015163 or >=10088445 and <=10088448 or
        >=10089577 and <=10089611 or 10089613 or >=10089925 and <=10089928 or 10092962 or
        >=10096015 and <=10096026 or 10100234 or >=10154133 and <=10154137 or 10154139 or
        >=10154558 and <=10154560 => 100,
        1055 or 1057 or 80001 => 160,
        >=3727 and <=3729 or 10088423 => 200,
        1056 or 1058 => 320,
        5831 or 5832 => 2008,
        10155141 => 2500,
        1285 or 1287 or >=5092 and <=5100 or >=5819 and <=5830 => 10000,
        >=10096097 and <=10096108 or 10154138 => 10240,
        >=5810 and <=5818 => 20000,
        >=5804 and <=5809 => 40000,
        >=5800 and <=5803 => 80000,
        10014751 => 95000,
        >=10315113 and <=10315125 or >=10319562 and <=10319567 => 100000,
        _ => 10
    };

    internal CharRow CommitSale(CharRow expected, string state) => CommitCharacterState(expected, state);
}
