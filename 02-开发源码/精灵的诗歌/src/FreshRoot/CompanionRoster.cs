#if CN100_SHORTCUTS
#nullable enable
using System;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

internal static class CompanionRoster
{
    // Persisted ids stay stable when the menu groups profiles by job and branch.
    // Branch 0 is the actual career for Dark Knight and Creator.
    // Keep these literal defaults in sync with CompanionNames for the AIC table generator.
    // Only the party snapshot supplies a member-specific name. Names are not unique.
    private static readonly CompanionProfile[] Profiles =
    [
        new(1, "极诣·狂战士", "狂战士", 0, 3, 1), // 男鬼剑士
        new(2, "归元·气功师", "气功师", 1, 1, 3), // 女格斗家
        new(3, "重霄·枪炮师", "枪炮师", 2, 2, 2), // 男神枪手
        new(4, "知源·元素师", "元素师", 3, 1, 2), // 女魔法师
        new(5, "极诣·暗殿骑士", "暗殿骑士", 11, 2, 1), // 女鬼剑士
        new(6, "神启·圣骑士", "圣骑士", 14, 1, 3), // 女圣职者
        new(7, "极诣·剑魂", "剑魂", 0, 1, 1), // 男鬼剑士
        new(8, "极诣·鬼泣", "鬼泣", 0, 2, 1), // 男鬼剑士
        new(9, "极诣·阿修罗", "阿修罗", 0, 4, 1), // 男鬼剑士
        new(10, "极诣·剑影", "剑影", 0, 5, 1), // 男鬼剑士
        new(11, "归元·散打", "散打", 1, 2, 1), // 女格斗家
        new(12, "归元·街霸", "街霸", 1, 3, 1), // 女格斗家
        new(13, "归元·柔道家", "柔道家", 1, 4, 1), // 女格斗家
        new(14, "重霄·漫游枪手", "漫游枪手", 2, 1, 2), // 男神枪手
        new(15, "重霄·机械师", "机械师", 2, 3, 2), // 男神枪手
        new(16, "重霄·弹药专家", "弹药专家", 2, 4, 2), // 男神枪手
        new(17, "重霄·合金战士", "合金战士", 2, 5, 1), // 男神枪手
        new(18, "知源·召唤师", "召唤师", 3, 2, 2), // 女魔法师
        new(19, "知源·战斗法师", "战斗法师", 3, 3, 1), // 女魔法师
        new(20, "知源·魔道学者", "魔道学者", 3, 4, 2), // 女魔法师
        new(21, "知源·小魔女", "小魔女", 3, 5, 3), // 女魔法师
        new(22, "神启·圣骑士", "圣骑士", 4, 1, 3), // 男圣职者
        new(23, "神启·蓝拳圣使", "蓝拳圣使", 4, 2, 1), // 男圣职者
        new(24, "神启·驱魔师", "驱魔师", 4, 3, 1), // 男圣职者
        new(25, "神启·复仇者", "复仇者", 4, 4, 1), // 男圣职者
        new(26, "重霄·漫游枪手", "漫游枪手", 5, 1, 2), // 女神枪手
        new(27, "重霄·枪炮师", "枪炮师", 5, 2, 2), // 女神枪手
        new(28, "重霄·机械师", "机械师", 5, 3, 2), // 女神枪手
        new(29, "重霄·弹药专家", "弹药专家", 5, 4, 2), // 女神枪手
        new(30, "隐夜·刺客", "刺客", 6, 1, 1), // 暗夜使者
        new(31, "隐夜·死灵术士", "死灵术士", 6, 2, 2), // 暗夜使者
        new(32, "隐夜·忍者", "忍者", 6, 3, 2), // 暗夜使者
        new(33, "隐夜·影舞者", "影舞者", 6, 4, 1), // 暗夜使者
        new(34, "归元·气功师", "气功师", 7, 1, 1), // 男格斗家
        new(35, "归元·散打", "散打", 7, 2, 1), // 男格斗家
        new(36, "归元·街霸", "街霸", 7, 3, 1), // 男格斗家
        new(37, "归元·柔道家", "柔道家", 7, 4, 1), // 男格斗家
        new(38, "知源·元素爆破师", "元素爆破师", 8, 1, 2), // 男魔法师
        new(39, "知源·冰结师", "冰结师", 8, 2, 1), // 男魔法师
        new(40, "知源·血法师", "血法师", 8, 3, 1), // 男魔法师
        new(41, "知源·逐风者", "逐风者", 8, 4, 1), // 男魔法师
        new(42, "知源·次元行者", "次元行者", 8, 5, 2), // 男魔法师
        new(43, "极诣·黑暗武士", "黑暗武士", 9, 0, 1), // 黑暗武士
        new(44, "知源·缔造者", "缔造者", 10, 0, 2), // 缔造者
        new(45, "极诣·驭剑士", "驭剑士", 11, 1, 1), // 女鬼剑士
        new(46, "极诣·契魔者", "契魔者", 11, 3, 1), // 女鬼剑士
        new(47, "极诣·流浪武士", "流浪武士", 11, 4, 1), // 女鬼剑士
        new(48, "极诣·刃影", "刃影", 11, 5, 1), // 女鬼剑士
        new(49, "皓曦·精灵骑士", "精灵骑士", 12, 1, 1), // 守护者
        new(50, "皓曦·混沌魔灵", "混沌魔灵", 12, 2, 1), // 守护者
        new(51, "皓曦·帕拉丁", "帕拉丁", 12, 3, 3), // 守护者
        new(52, "皓曦·龙骑士", "龙骑士", 12, 4, 1), // 守护者
        new(53, "千魂·征战者", "征战者", 13, 1, 1), // 魔枪士
        new(54, "千魂·决战者", "决战者", 13, 2, 1), // 魔枪士
        new(55, "千魂·狩猎者", "狩猎者", 13, 3, 2), // 魔枪士
        new(56, "千魂·暗枪士", "暗枪士", 13, 4, 2), // 魔枪士
        new(57, "神启·异端审判者", "异端审判者", 14, 2, 1), // 女圣职者
        new(58, "神启·巫女", "巫女", 14, 3, 2), // 女圣职者
        new(59, "神启·诱魔者", "诱魔者", 14, 4, 1), // 女圣职者
        new(60, "苍暮·暗刃", "暗刃", 15, 1, 1), // 枪剑士
        new(61, "苍暮·特工", "特工", 15, 2, 1), // 枪剑士
        new(62, "苍暮·战线佣兵", "战线佣兵", 15, 3, 1), // 枪剑士
        new(63, "苍暮·源能专家", "源能专家", 15, 4, 2), // 枪剑士
    ];

    internal static int Count => Profiles.Length;

    internal static int Capacity(int level) => level switch
    {
        < 1 => 0,
        < 30 => 1,
        < 60 => 2,
        _ => 3
    };

    // 客戶端的 AIC 模板只做到 100 級，滿級主人的隊友也是 100 級。
    internal static int LevelFor(int owner) => Math.Min(100, owner + 5);

    internal static CompanionProfile Profile(int id) =>
        id >= 1 && id <= Count ? Profiles[id - 1] : throw new ArgumentOutOfRangeException(nameof(id));

    private static byte Career(CompanionProfile profile, int level)
    {
        int stage = 0;
        while (stage < 3 &&
               AwakeningProfiles.Get(profile.Job, profile.Grow, stage + 1) is { } step &&
               level >= step.MinLevel)
            stage++;
        return checked((byte)((stage << 4) | profile.Grow));
    }

    // Prefer the departure/town snapshot. Legacy callers read the owner's companion
    // settings only. The temporary actor has no player account or saved inventory.
    internal static EliteActor? Build(CharStore store, CharRow owner, CompanionProgress progress,
        int slot, int actorId, CompanionSituation situation, CompanionTeam? team = null)
    {
        if (store.PostgresUp || !ModCatalog.CollectionEnabled ||
            owner.Id <= 0 || owner.Level is < 1 or > 100 ||
            slot < 0 || slot >= Capacity(owner.Level) ||
            actorId is <= 0 or >= ushort.MaxValue || actorId == owner.Id ||
            progress.Id < 1 || progress.Id > Count || progress.Level < 1 || progress.Level > LevelFor(owner.Level) ||
            progress.Xp is < 0 or >= 100 || progress.Seconds < 0 || progress.Battles < 0)
            return null;

        var profile = Profile(progress.Id);
        if (!SkillBranches.HasBranch(profile.Job, profile.Grow)) return null;
        int level = progress.Level;
        byte grow = Career(profile, level);
        // The account owner can rename an individual career. Never bind names
        // to an APC slot, which can change when a party member is replaced.
        string name = team != null ? team.DisplayName(progress.Id)
            : store.CompanionDisplayName(owner, progress.Id);
        if (string.IsNullOrWhiteSpace(name)) return null;
        var actor = new CharRow(actorId, string.Empty, slot, name, level, profile.Job,
            CharStore.NewState(profile.Job, level, grow));
        var learned = CompanionLearning.Learn(actor);
        if (learned.Count == 0) return null;

        // Copy only the creation equipment and the actual learned ranks. This
        // keeps player-only fields, timestamps and mutable inventories out.
        using var initial = JsonDocument.Parse(actor.StateJson);
        actor = actor with
        {
            StateJson = JsonSerializer.Serialize(new
            {
                job = actor.Job,
                level,
                grow_type = grow,
                equipment = initial.RootElement.GetProperty("equipment"),
                skills = learned.Select(s => new[] { s.Key, s.Value.Level, s.Value.Slot })
            })
        };
        actor = CompanionGear.Equip(actor, profile, progress);

        // Match DisplaySkills for an actor with no contract. The effective ranks
        // go to the combat selector only, never back into the learned list.
        int first = FixedSkillLevels.Awakening(profile.Job, grow);
        void ProjectRank(int skill)
        {
            if (skill > 0 && learned.TryGetValue(skill, out var rank))
                learned[skill] = (FixedSkillLevels.Rank(skill, rank.Level, first, level, false), rank.Slot);
        }
        ProjectRank(FixedSkillLevels.BasicAttack);
        ProjectRank(first);
        int second = FixedSkillLevels.Second(profile.Job, grow);
        if (second > 0 && learned.TryGetValue(second, out var secondRank))
            learned[second] = (FixedSkillLevels.SecondRank(secondRank.Level, level, false), secondRank.Slot);
        var selected = CompanionBrain.Select(profile with { Grow = grow }, progress, learned, situation);
        if (selected.Count is 0 or > byte.MaxValue || selected.Any(s =>
            s.Key is < 0 or >= 512 || s.Value.Level is < 1 or > byte.MaxValue ||
            !learned.TryGetValue(s.Key, out var known) || s.Value.Level > known.Level))
            return null;
        // Equip replaces the entire equipment array. Dress the isolated actor
        // last, including the starter tier, after learning and skill selection.
        actor = CompanionFashion.Apply(actor, profile.Id);
        return new EliteActor(slot, actor, selected);
    }
}
#endif
