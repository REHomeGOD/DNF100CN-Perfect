using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public static partial class QuestCatalog
{
    // CN100 的城镇、选图、频道与专用入口。这里只收完成条件，不收剧情图的
    // 进行中条件、转职、觉醒、次数、门票或没有现行任务的旧编号。
    // MOD-0015 与 FIX-0001 对照 CN100 城镇权限、选图、专用入口。两对职业路线各用一条。
    private static readonly uint[] DungeonPrerequisites =
    [
        // 城镇、普通地下城、深渊与特殊地区
        2888, 2903, 2941, 3156, 3161, 3167, 3194, 3200, 3202, 3204, 3206, 3208,
        3209, 3223, 3248, 3280, 3332, 3351, 3428, 3440, 3449, 3466, 3478, 3499,
        3515, 3548, 3554, 3587, 3616, 3622, 3669, 3697, 3748, 3757, 3779, 3858,
        3944, 4831, 4840, 4872, 5759, 5760, 5783, 5936, 6030, 6038, 6071, 6082,
        6116, 6146, 6170, 6201, 6211, 6301, 6338, 6352, 6359, 8665, 8672, 8935, 10104,
        10106, 10108, 10110, 10112, 12829,
        // 6352 为装备指南魔界大战及每周任务频道 54 的完成条件，6359 不能代替。
        // TWN [permission] [need quest] 是独立的通行条件。只完成后面的副本任务
        // 不会替玩家打开艾尔文、西海岸、超时空、魔界大战及切斯特的两个区域。
        3155, 3159, 8664, 6335, 12124, 12350,
        // WDM 15/17/19/32/39/49 [hell quest] 与 49 [hell legend quest]。
        // 保留门票、等级和挑战要求。旧编号 2610/2603/2613 在本版无任务，排除。
        6880, 4391, 4539, 2002, 2900, 6080, 6081,
        // 根特、比拉谢尔、德洛斯矿山、冥域时空、洞察两类入口与团队频道
        12102, 12121, 12122, 12126, 12143, 12167, 12172, 12173, 12177, 12185,
        12196, 12211, 12217, 6229, 12312, 8751, 12353, 12363, 12361, 12380,
        12385, 12395, 12392, 12408, 12412, 12422, 12483,
        // 每周地下城、未央五步及活动入口。只标任务，仍由原开关决定是否开放。
        // 巴恩的 17000～17003 是账号共用任务。直接写完成会跳过三次剧情和圣域之痕交付。
        8709, 8717, 8718, 8719, 8720, 8721, 8884, 8891, 8895
    ];

    // 成长加速角色跳过剧情，completed_quests 为空时客户端按完成位图
    // 把下一区域的传送门锁死（Lv17 指引指向天空之城却离不开艾尔文）。
    // 这里只列城镇/区域通行标记（TWN [permission] [need quest]、
    // 码头/登船 [open questindex condition] 与 TownResume Regions、
    // StoryEntry 区域门），不含副本解锁、通行证
    // 与剧情步。门槛取区域开放等级与任务 Min 的较晚者，个别区域
    // （中央公园 4840）区域等级早于任务 Min，按区域等级开放。
    private static readonly (int Level, uint Quest)[] AccelerationTownPass =
    [
        (15, 3155),                       // 艾尔文防线
        (17, 3156), (17, 3159), (17, 3161), // 赫顿玛尔、西海岸、天空之城入口
        (24, 3194),                       // 西海岸
        (30, 3223),                       // 阿法利亚
        (35, 3248),                       // 暗黑城
        (40, 3280),                       // 斯顿雪域
        (46, 3332),                       // 诺斯玛尔入口
        (50, 3427), (50, 3428), (54, 3449), (58, 3478), // 码头系统、银色村庄、下水道、天帷巨兽
        (63, 3515), (71, 3554),           // 根特、鲁夫特
        (75, 3616), (75, 3622),           // 素喃
        (81, 3697), (84, 3757), (85, 3779), // 斯洛、战舰、地轨中心
        (87, 3944), (87, 4840),           // 时空之门、中央公园
        (90, 5936), (90, 4872), (90, 2941), // 哈林
        (94, 8664), (94, 8665), (94, 6038), (94, 6201), // 超时空、哈林、魔界
        (95, 6359), (95, 12102), (95, 6335),
        (95, 6170), (95, 6301), (95, 6338), // 天界船、根特等待室、魔界大战、希望
        (95, 12121), (95, 12122),         // 码头阶段、飞空艇登船
        // 飛空艇控制屏目的地表是另一類門檻（此前審計只查區域門，漏了這類）：
        // 目的地按劇情鏈逐個解鎖，95 級目的地系統尚未開放（登船要 96 級），
        // 指引門（新皇都根特等待室 6/5）靠城鎮指令「前往指引」傳送兜底；
        // 96 級起把風暴航路劇情鏈、97/99 級目的地標記一併疊加。
        (96, 12123), (96, 12168), (96, 12169), (96, 12170), (96, 12171),
        (96, 12172), (96, 12173), (96, 12174), (96, 12175), (96, 12176),
        (96, 12177), (96, 12196), // 风暴航路
        (97, 12124), (97, 12125), (97, 12126), (97, 12143), // 切斯特、德洛斯矿山登船
        (99, 12144)                       // 亡者峡谷方向
    ];

    // 已确认转换的加速角色按等级补齐区域通行标记，只进下发的完成位图，
    // 不写存档、不发奖励、不完成剧情链。满级后保留已开区域，
    // 不虚报 100 级剧情标记。
    internal static uint[] AccelerationAreaUnlocks(CharRow row)
    {
        if (row == null || row.Level < 1) return Array.Empty<uint>();
        return AccelerationTownPass
            .Where(pass => row.Level >= pass.Level)
            .Select(pass => pass.Quest).Distinct().Order().ToArray();
    }

    internal sealed record DungeonPlan(string Token, int Total, uint[] Ids, uint[] SharedIds, uint[] ActiveIds);

    internal static DungeonPlan PreviewDungeons(CharRow row)
    {
        var completed = CharStore.GetCompletedQuests(row).ToHashSet();
        var active = CharStore.GetAcceptedQuests(row).ToHashSet();
        int grow = CharStore.GetGrowType(row);
        var missing = new List<uint>();
        int total = 0;
        foreach (uint id in DungeonPrerequisites)
        {
            if (!ById.Value.TryGetValue(id, out var quest))
                throw new InvalidDataException($"当前版本找不到入口任务 #{id}，请核对服务端版本。");
            // 12353/12363、12385/12395 分别是流放者山脉、黑鸦之境的职业分支。
            if (!CharacterEligible(row, quest, grow)) continue;
            total++;
            if (!completed.Contains(id)) missing.Add(id);
        }
        var ids = missing.ToArray();
        string token = CharStore.GmToken(new
        {
            op = "quest-dungeons", row.Id, row.AccountId, row.Job, row.Level, row.StateJson, ids
        });
        return new(token, total, ids, ids.Where(Shared).ToArray(), ids.Where(active.Contains).ToArray());
    }
}

public sealed partial class CharStore
{
    internal object GmUnlockDungeons(CharRow row, string token)
    {
        // 在 GmWrite 的锁内重新计算，只接收预览凭据，不接受界面指定的任务编号。
        var plan = QuestCatalog.PreviewDungeons(row);
        if (!string.Equals(token, plan.Token, StringComparison.Ordinal))
            throw new InvalidDataException("角色或任务进度已变化，请刷新后再核对副本前置。");
        if (plan.Ids.Length == 0)
            return new { message = "该角色的副本前置已齐全，未重复写入。" };

        // 独立于等级任务与日常刷新。只追加缺少的完成标记，移除对应的在接项。
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        if (root["completed_quests"] is null) root["completed_quests"] = new JsonArray();
        var completed = root["completed_quests"]!.AsArray();
        foreach (uint id in plan.Ids) completed.Add(id);
        if (plan.ActiveIds.Length > 0 && root["accepted_quests"] is JsonArray accepted)
        {
            var remove = plan.ActiveIds.ToHashSet();
            for (int i = accepted.Count - 1; i >= 0; i--)
                if (accepted[i] is JsonValue node && node.TryGetValue<uint>(out var id) && remove.Contains(id))
                    accepted.RemoveAt(i);
        }
        return SaveGm(row, root, $"已补齐 {plan.Ids.Length} 项副本前置，含 {plan.SharedIds.Length} 项账号共用任务。门票、次数和疲劳未变。请重新进入角色。");
    }
}
