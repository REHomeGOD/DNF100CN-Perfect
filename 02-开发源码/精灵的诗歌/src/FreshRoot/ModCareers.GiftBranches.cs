#nullable enable
using System;
using System.Linq;

namespace FreshRoot;

// 原礼盒按职业和转职分栏，两职业的第五转职一栏没有内容。只补本服确实会发放的礼盒，
// PVF 中同一栏写入相同内容，客户端才能列出可选物品。
internal static partial class ModCareers
{
    // 防具全职业可穿：协战师取板甲，女蓝拳取轻甲，与成长礼盒一致。
    private static bool SharedArmorBox(long box) => box is 10313619 or 10314778 or 490014410 or
        490014475 or 490017199 or 490017761 or 490022568 or 490023082 or 490023257 or 490024759 or 490709714;

    // 深渊各套装只限本职业穿戴，也没有第五转职的版本，整套借用同职业的一栏，避免拆散套装。
    // 协战师取漫游枪手（左轮），女蓝拳取异端审判者。
    private static bool CareerGearBox(long box) => box is 10307547 or 10307548 or 10307549 or 10307684 or 10307685 or
        10307918 or 10308715 or 10315001 or 490011161 or 490025840 or 490025841 or 490025843 or 490025844 or
        490025845 or 490025847;

    internal static (int Job,int Branch)? GiftBranch(CharRow row,long box) =>
        !FifthBranch(row) ? null :
        SharedArmorBox(box) ? row.Job==5 ? (9,0) : (8,1) :
        CareerGearBox(box) ? row.Job==5 ? (5,0) : (9,1) : null;

    // 护石自选礼盒给本职业的 5 枚，档次与原礼盒其他转职相同。
    internal static string? StoneSelection(CharRow row,long box)
    {
        int first=box switch
        {
            490710324 => FirstStone,
            490019755 or 490025860 or 490026169 => FirstStone+30,
            _ => 0
        };
        if (first==0) return null;
        if (ImperialKnight.Role(row))
        {
            if (!ImperialKnight.Enabled) return null;
            int[] knight=first==FirstStone ? [400400848,400400849,400400850,400400851,400400852]
                : [400400865,400400866,400400867,400400868,400400869];
            return "[equipment]\n"+string.Join(" ",knight.Select(id=>id+" 1"))+"\n[/equipment]\n";
        }
        if (!FifthBranch(row) || !TalismanReady(row.Job)) return null;
        if (row.Job==14) first+=5;
        return "[equipment]\n"+string.Join(" ",Enumerable.Range(first,5).Select(id=>id+" 1"))+"\n[/equipment]\n";
    }

    // 未分到奖池的第五转职：沿用本礼盒同职业奖池的种类和稀有度，改抽自己的护石或符文。
    internal static GiftCatalog.Reward? BranchStone(CharRow row,long sample)
    {
        if (!FifthBranch(row) || RuneBook.Find(sample) is not { } entry || entry.Job!=row.Job) return null;
        return DrawCareerItem(row.Job,entry.Family,entry.Rarity,Random.Shared) is { } item
            ? new(item.Item,1,"growth-stone") : null;
    }
}
