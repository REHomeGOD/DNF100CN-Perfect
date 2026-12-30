#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using static FreshRoot.CharStore;

namespace FreshRoot;

// 1.3 作品为两职业补上的白金徽章和成长礼盒选项。每个礼盒单独核对来源。
internal static partial class ModCareers
{
    private const string ForestBox="pvf/stackable/cash/chn_490710903.stk";
    private const string DestinyBox="pvf/stackable/490023001/chn_490023514.stk";
    private static readonly string[] GrowthPaths =
    [
        "pvf/stackable/10308001/10308573.stk", "pvf/stackable/10308001/10308574.stk",
        "pvf/stackable/10308001/10308575.stk", "pvf/stackable/10308001/10308576.stk",
        "pvf/stackable/10308001/10308577.stk", "pvf/stackable/10308001/10308578.stk",
        "pvf/stackable/490025001/chn_490025809.stk"
    ];
    private static readonly int[] GunnerPlatinum =
        [..Enumerable.Range(10407330,14),..Enumerable.Range(10407347,3)];
    // 后补的二觉徽章不作为整组开放的条件，旧资料缺少这两枚时其余徽章照常可用。
    private static readonly int[] ExtraPlatinum = [10407344,10407345];
    private static readonly int[] PriestPlatinum = [..Enumerable.Range(10421963,17)];

    // 成长礼盒为位图，下标与 GrowthPaths 相同。其余按职业位。
    internal readonly record struct Goods(int Growth,int Emblems,int Forest,int Destiny);
    private static Goods goods;

    internal static Goods ReadGoods(JsonElement root,int ready)
    {
        if (ready==0 || !root.TryGetProperty("Packs",out var packs) || packs.ValueKind!=JsonValueKind.Array) return default;
        var supplied=new List<HashSet<string>>();
        var owners=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        foreach (var pack in packs.EnumerateArray())
        {
            if (!pack.TryGetProperty("Enabled",out var on) || on.ValueKind!=JsonValueKind.True ||
                !pack.TryGetProperty("Files",out var files) || files.ValueKind!=JsonValueKind.Array) continue;
            var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files.EnumerateArray())
            {
                if (!file.TryGetProperty("Path",out var entry) || entry.GetString() is not {Length:>0} text) continue;
                string path=text.Replace('\\','/');
                if (!path.StartsWith("pvf/stackable/",StringComparison.OrdinalIgnoreCase) &&
                    !path.Equals("merge/list/stackable.lst",StringComparison.OrdinalIgnoreCase) &&
                    !path.Equals("merge/string/stackable.chn.str",StringComparison.OrdinalIgnoreCase)) continue;
                if (paths.Add(path)) owners[path]=owners.GetValueOrDefault(path)+1;
            }
            if (!pack.TryGetProperty("RepairKey",out var key) || key.ValueKind==JsonValueKind.Null) supplied.Add(paths);
        }
        foreach (var paths in supplied)
        {
            bool Own(string path) => paths.Contains(path) && owners[path]==1;
            int emblems=0;
            if (paths.Contains("merge/list/stackable.lst") && paths.Contains("merge/string/stackable.chn.str"))
            {
                if (GunnerPlatinum.All(id=>Own($"pvf/stackable/10407001/{id}.stk"))) emblems|=1<<5;
                if (PriestPlatinum.All(id=>Own($"pvf/stackable/10421001/{id}.stk"))) emblems|=1<<14;
            }
            emblems&=ready;
            if (emblems==0) continue;
            int growth=0;
            for (int i=0;i<GrowthPaths.Length;i++) if (Own(GrowthPaths[i])) growth|=1<<i;
            return new(growth,emblems,Own(ForestBox) ? emblems : 0,Own(DestinyBox) ? emblems : 0);
        }
        return default;
    }

    private static int PlatinumJob(long item) =>
        item is >=10407330 and <=10407345 or >=10407347 and <=10407349 ? 5 : item is >=10421963 and <=10421979 ? 14 : -1;

    internal static bool PlatinumItem(long item) =>
        PlatinumJob(item) is >0 and var job && Release13(job) && (goods.Emblems&(1<<job))!=0;

    internal static void AddPlatinumSockets(Dictionary<long,string[]> emblems)
    {
        foreach (int id in GunnerPlatinum.Concat(ExtraPlatinum).Concat(PriestPlatinum))
            if (PlatinumItem(id)) emblems.TryAdd(id,["[S socket]"]);
    }

    // 礼盒里两职业第五转职的一栏没有内容，1.3 借用同类护甲的现成一栏。
    internal static (int Job,int Branch)? GrowthOption(CharRow row,long source)
    {
        int index=source switch {>=10308573 and <=10308578 => (int)(source-10308573),490025809 => 6,_ => -1};
        if (index<0 || !FifthBranch(row) || (goods.Growth&(1<<index))==0) return null;
        return row.Job==5 ? (9,0) : (8,1);
    }

    internal static string? PlatinumSelection(CharRow row,long box)
    {
        if (box is not (490710903 or 490023514) || !FifthBranch(row) ||
            ((box==490710903 ? goods.Forest : goods.Destiny)&(1<<row.Job))==0) return null;
        return "[stackable]\n"+string.Join(" ",(row.Job==5 ? GunnerPlatinum : PriestPlatinum).Select(id=>id+" 1"))+
            "\n[/stackable]\n";
    }

    private static bool FifthBranch(CharRow row) =>
        Supported(row.Job,GetGrowType(row)&15) && Release13(row.Job) && SkillBranches.HasBranch(row.Job,5);
}
