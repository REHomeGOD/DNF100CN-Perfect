#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using static FreshRoot.CharStore;

namespace FreshRoot;

// 只由本次已提交、PVF 与服务规则均一致的快照发布。在目录未就绪时保持关闭。
// 所有调用方都按 (职业,转职) 判断，不把同号技能或别系第五转职当作新增职业。
internal static partial class ModCareers
{
    private static int enabled;
    internal static bool Supported(int job,int branch) => branch==5 && job is 5 or 14;
    internal static bool Available(int job,int branch)
    {
        if (ImperialKnight.Is(job,branch)) return ImperialKnight.Enabled;
        if (!Supported(job,branch)) return true;
        _=ModCatalog.Data;
        return (enabled & (1<<job))!=0;
    }

    // 仅供自测：临时视两职业资料已就绪，结束后还原。
    internal static T WithSupportedCareers<T>(Func<T> run)
    {
        _=ModCatalog.Data;
        int before=enabled;
        try { enabled|=1<<5|1<<14; return run(); }
        finally { enabled=before; }
    }

    internal static bool ExclusiveSkill(int job,int id) => job switch {
        5 => id is >=412 and <=444 or >=460 and <=469 or 486 or 495,
        14 => id is >=284 and <=319 or >=340 and <=357 or 486,
        12 => ImperialKnight.OwnsSkill(job,id),
        _ => false
    };

    internal static bool CanEnter(CharRow row) =>
        row.Job is not (5 or 12 or 14) || Available(row.Job,GetGrowType(row)&15);

    internal static byte RosterGrow(CharRow row)
    {
        byte grow=GetGrowType(row);
        return Available(row.Job,grow&15) ? grow : (byte)0;
    }

    // 同系实际可玩的觉醒任务作兼容路线，保留原剧情图、等级、前置、材料和阶段。
    // 只对下列任务匹配目标转职，决不改写角色本身、其他转职或非觉醒任务。
    internal static int QuestBranch(int job,uint quest,int branch)
    {
        // 帝国骑士的觉醒任务借用守护者第四转职的本版任务图。
        if (ImperialKnight.Is(job,branch))
            return ImperialKnight.Enabled && (AwakeningProfiles.Get(job,branch,1)?.Quests.Contains(quest)==true ||
                AwakeningProfiles.Get(job,branch,2)?.Quests.Contains(quest)==true) ? 4 : branch;
        if (!Supported(job,branch) || !Available(job,branch)) return branch;
        // CN115 两系的三张任务奖励表最后两列相同。本版只为 1～4 提供现成支线。
        // 用同系第四列的本版任务作适配，通用北方避难所已觉醒对话也按这一列判断。
        if ((job,quest) is (5,3382) or (14,3403)) return 4;
        return AwakeningProfiles.Get(job,5,1)?.Quests.Contains(quest)==true ||
               AwakeningProfiles.Get(job,5,2)?.Quests.Contains(quest)==true ? 4 : branch;
    }

    // 职业定义、整棵 SP 树、技能注册和每个专有脚本须由同一启用作品提供。
    // 遇到其他启用包也整份提交同一角色或技能文件时拒绝混用。独立的增量表允许并存。
    internal static int ReadCapabilities(JsonElement root)
    {
        if (!root.TryGetProperty("Packs",out var packs) || packs.ValueKind!=JsonValueKind.Array) return 0;
        var supplied=new List<HashSet<string>>();
        var owners=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        foreach (var pack in packs.EnumerateArray())
        {
            if (!pack.TryGetProperty("Enabled",out var on) || on.ValueKind!=JsonValueKind.True ||
                !pack.TryGetProperty("Files",out var files) || files.ValueKind!=JsonValueKind.Array) continue;
            var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files.EnumerateArray())
            {
                if (!file.TryGetProperty("Kind",out var type) || type.GetString() is not ("pvf" or "merge") ||
                    !file.TryGetProperty("Path",out var entry) || entry.GetString() is not {Length:>0} text) continue;
                var path=text.Replace('\\','/');
                if (!path.StartsWith(type.GetString()+"/",StringComparison.OrdinalIgnoreCase) ||
                    !Relevant(path)) continue;
                if (!paths.Add(path)) return 0;
                if (type.GetString()=="pvf") owners[path]=owners.GetValueOrDefault(path)+1;
            }
            if (paths.Count>0 && (!pack.TryGetProperty("RepairKey",out var key) || key.ValueKind==JsonValueKind.Null))
                supplied.Add(paths);
        }
        int features=0;
        foreach (var paths in supplied)
        {
            bool Own(string path) => paths.Contains(path) && owners.GetValueOrDefault(path)==1;
            bool Complete(string family,string key,string[] skills) =>
                Own($"pvf/character/{family}/{key}.chr") &&
                Own($"pvf/character/{family}/{key}customdata.chr") && paths.Contains("merge/list/passiveobject.lst") &&
                Own($"pvf/clientonly/skilltree/{key}_sp.co") &&
                (paths.Contains($"merge/skill/{key}skill.lst") || Own($"pvf/skill/{key}skill.lst")) &&
                paths.Contains("merge/string/character.chn.str") && paths.Contains("merge/string/skill.chn.str") &&
                skills.Length>0 && skills.All(Own);
            if (Complete("gunner","atgunner",GunnerSkills)) features|=1<<5;
            if (Complete("priest","atpriest",PriestSkills)) features|=1<<14;
        }
        return features;
    }

    private static bool Relevant(string path) =>
        path.StartsWith("pvf/skill/at",StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("merge/skill/at",StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("pvf/clientonly/skilltree/at",StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".chr",StringComparison.OrdinalIgnoreCase) ||
        path.Equals("merge/list/passiveobject.lst",StringComparison.OrdinalIgnoreCase) ||
        path.Equals("merge/string/character.chn.str",StringComparison.OrdinalIgnoreCase) ||
        path.Equals("merge/string/skill.chn.str",StringComparison.OrdinalIgnoreCase);

    internal static void Register(JsonElement root)
    {
        enabled=ReadCapabilities(root);
        release13=ReadRelease13(root,enabled);
        goods=ReadGoods(root,release13);
        talismanFiles=release13!=0 && ReadTalismans(root);
    }
}
