#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

// 1.3 典藏作品才有的职业资料。旧作品清单缺少这些脚本时保持 1.2 行为，
// 不能把它们并入 GunnerSkills/PriestSkills，否则现用作品会被判为不完整而停用两职业。
internal static partial class ModCareers
{
    private static int release13;

    internal static bool Release13(int job) =>
        Supported(job,5) && Available(job,5) && (release13&(1<<job))!=0;

    private static readonly string[] Release13Gunner =
    [
        "pvf/skill/atgunner/gatling.skl", "pvf/skill/atgunner/flamethrower.skl",
        "pvf/skill/atgunner/aerialgatling.skl", "pvf/skill/atgunner/robotrx78.skl",
        "pvf/skill/atgunner/silverbullet.skl", "pvf/skill/atgunner/stayonjumpshoot.skl",
        "pvf/skill/atgunner/highanglesliding.skl", "pvf/skill/atgunner/grenadenone.skl",
        "pvf/skill/atgunner/atdustshoot.skl", "pvf/skill/atgunner/armormasteryetc.skl",
        "pvf/skill/atgunner/armormasteryplate.skl",
        "pvf/clientonly/skilltree/atgunner_tp.co", "pvf/etc/randomtitleenchant.etc"
    ];

    private static readonly string[] Release13Priest =
    [
        "pvf/skill/atpriest/violentassault.skl", "pvf/skill/atpriest/weaponguard.skl",
        "pvf/skill/atpriest/heavysin.skl", "pvf/skill/atpriest/neckupscythe.skl",
        "pvf/skill/atpriest/talismanoflightning.skl", "pvf/skill/atpriest/cutindash.skl",
        "pvf/skill/atpriest/holylight.skl", "pvf/skill/atpriest/armormasteryetc.skl",
        "pvf/skill/atpriest/armormasterylight.skl",
        "pvf/clientonly/skilltree/atpriest_tp.co", "pvf/etc/randomtitleenchant.etc"
    ];

    // 两职业共用的文件必须只由同一个启用作品提供，与 ReadCapabilities 的归属规则一致。
    internal static int ReadRelease13(JsonElement root,int ready)
    {
        if (ready==0 || !root.TryGetProperty("Packs",out var packs) || packs.ValueKind!=JsonValueKind.Array) return 0;
        var wanted=Release13Gunner.Concat(Release13Priest).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var owners=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        var supplied=new List<HashSet<string>>();
        foreach (var pack in packs.EnumerateArray())
        {
            if (!pack.TryGetProperty("Enabled",out var on) || on.ValueKind!=JsonValueKind.True ||
                !pack.TryGetProperty("Files",out var files) || files.ValueKind!=JsonValueKind.Array) continue;
            var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files.EnumerateArray())
            {
                if (!file.TryGetProperty("Kind",out var type) || type.GetString()!="pvf" ||
                    !file.TryGetProperty("Path",out var entry) || entry.GetString() is not {Length:>0} text) continue;
                string path=text.Replace('\\','/');
                if (!wanted.Contains(path)) continue;
                if (!paths.Add(path)) return 0;
                owners[path]=owners.GetValueOrDefault(path)+1;
            }
            if (!pack.TryGetProperty("RepairKey",out var key) || key.ValueKind==JsonValueKind.Null) supplied.Add(paths);
        }
        int result=0;
        foreach (var paths in supplied)
        {
            bool Own(string path) => paths.Contains(path) && owners[path]==1;
            if (Release13Gunner.All(Own)) result|=1<<5;
            if (Release13Priest.All(Own)) result|=1<<14;
        }
        return result & ready;
    }

    // 1.3 把这些任务开放给两职业，任务表的对象栏没有列出第五转职。
    internal static bool AddedQuestTarget(int job,int branch,uint id) =>
        (id==20743 || job==14 && (id is 12373 or >=12384 and <=12391)) &&
        branch==5 && Release13(job) && SkillBranches.HasBranch(job,branch);

    // 主线奖励表没有两职业第五转职的装备行，借用同类护甲的现成一行。
    internal static bool StoryGearQuest(int job,int branch,uint id) => branch==5 && Release13(job) && id is
        3145 or 3149 or 3151 or 3170 or 3178 or 3189 or 3198 or 3202 or 3206 or 3230 or
        3239 or 3245 or 3258 or 3261 or 3265 or 3285 or 3293 or 3319 or 3336 or 3344 or
        3351 or 3433 or 3437 or 3440 or 3454 or 3459 or 3463 or 3483 or 3489 or 3497 or
        3518 or 3530 or 3538 or 3572 or 3579 or 3587 or 3631 or 3643 or 3656 or 3699 or
        3733 or 3743 or 3833 or 3845 or 3858 or 5938 or 5962 or 5978;

    // 行格式为 物品、数量、职业、转职。协战师取板甲，女蓝拳取轻甲。
    internal static bool StoryGearRow(int job,long[] row)
    {
        if (row is not {Length:4} || row[0]<=0 || row[1]!=1) return false;
        int slot=EquipmentMetadata.WornSlot(row[0]);
        return job==5
            ? row[2]==5 && row[3]==1 && slot==11 || row[2]==14 && row[3]==1 && slot is >=12 and <=16
            : job==14 && row[2]==4 && row[3]==2 && slot is >=11 and <=16;
    }
}
