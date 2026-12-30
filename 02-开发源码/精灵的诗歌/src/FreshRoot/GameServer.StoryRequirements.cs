using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // CN100 list/quest.lst and string/quest.chn.str. Unknown entries
    // keep the original quest number instead of a guessed translation.
    private static string StoryLabel(uint id) => id switch
    {
        649 => "「穿戴辅助装备的资格 (2/2)」",
        650 => "「佩戴魔法石的资格 (2/2)」",
        2636 => "「穿戴耳环 (2/2)」",
        3161 => "「如何进入天空之城」",
        3163 => "「进入天空之城」",
        3164 => "「探索天空之城」",
        3167 => "「获得通行证」",
        3182 => "「水晶净化」",
        3188 => "「天空之城的邪恶魔力」",
        3194 => "「告别和另一段冒险」",
        3209 => "「艾丽丝的帮助」",
        3223 => "「商人的情报」",
        3248 => "「前往暗黑城」",
        3270 => "「诺顿的手艺」",
        3273 => "「抵达诺伊佩拉」",
        3280 => "「两国和解」",
        3332 => "「前往诺斯玛尔」",
        3346 => "「惊讶的诺顿」",
        3428 => "「黑色噩梦笼罩下的阿拉德」",
        3449 => "「毁灭纪碎片」",
        3478 => "「准备离开」",
        3515 => "「准备就绪」",
        3524 => "「夺取弹药」",
        3554 => "「马琳的问候」",
        3610 => "「梅娅女王」",
        3617 => "「前往素喃」",
        3622 => "「时空转移之力」",
        3656 => "「比尔马克帝国试验场的警卫员」",
        3680 => "「前往素喃」",
        3681 => "「前往素喃」",
        3688 => "「年轻时的吉赛尔」",
        3693 => "「比尔马克帝国试验场的警卫员」",
        3697 => "「再次前往天界」",
        3757 => "「七神之鞘翅的自尊心」",
        3763 => "「危险的研究」",
        3779 => "「胜利之后」",
        3944 => "「被遗弃的贝奇」",
        4840 => "「追踪阿斯兰」",
        5149 => "「抵达诺伊佩拉」",
        5936 => "「黑暗的森林深处」",
        6038 => "「真相水落石出」",
        6201 => "「空虚之地」",
        6301 => "「黑市的魔法师」",
        6338 => "「隐蔽通道」",
        6404 => "「[护石]未知的石头」",
        6405 => "「[护石]战争痕迹中的发现」",
        8665 => "「最后防线」",
        8895 => "「[活动]教官“百鬼”」",
        8896 => "「[活动]成长支援司令部」",
        12102 => "「序幕」",
        12121 => "「皇帝艾丽婕」",
        12122 => "「重返阿拉德」",
        12126 => "「帝国第一皇子范恩·弗朗茨」",
        12173 => "「[智慧的引导]时间的呼唤」",
        12185 => "「[德洛斯矿山]残存的火种」",
        12196 => "「[风暴航路]比拉谢尔的首个目的地」",
        12211 => "「[冥域时空]从远方吹来的风」",
        12353 => "「绿色之夜」",
        12363 => "「阴影里的消息」",
        12385 => "「黑暗浸染之地」",
        12395 => "「被侵蚀的德洛斯矿山」",
        12412 => "「圣者的十字架」",
        12422 => "「与黑色大地一起消失之物」",
        12428 => "「解脱者」",
        _ => $"任务 {id}"
    };

    // 入场等级和怪物要求按各任务的 int data，材料数量按实际交付。
    // 649 的缺料提示需取 quest.chn.str，slot expansion 0 只开启辅助装备。
    private static string SideQuestDirections(CharRow row, uint id, GameSession session) => id switch
    {
        6540 => "称号簿 · 单人可在冥域时空带本账号 3 名精锐队员挑战「黑色魔物的痕迹」。倒下后用复活币并带队通关，每场计 1 次，累计 50 次。",
        6542 => "称号簿 · 单人进地下城也能完成。拾取地面掉落的白色装备，累计 100 件，购买和翻牌不计。",
        20743 => "爱情的升华 · 到赫顿玛尔主街右侧找大司祭。30 级起可独自完成两项考验。",
        9759 => InElfTown(session)
            ? "寻找伽拉德 · 从村中爱尔温身边往左上走，与长老伽拉德交谈并交付任务。"
            : "寻找伽拉德 · 在赛丽亚房间找爱尔温前往精灵村，进村后往左上走，与长老伽拉德交谈。",
        8886 => "混沌经过之地 · 单人打通命运抉择的全部五个阶段，再回德洛斯矿山外围交付。只领前几阶段的奖励不够。",
        10020 or 11007 or 11013 or 11016 => "副职业 · 从赫顿玛尔主街向右走，前往西海岸找亚贝罗。",
        62 => "亡者峡谷 · 从艾尔文防线右上进入亡者峡谷，找占卜师希莫娜谈谈。",
        63 => "希莫娜的预言 · 返回赛丽亚房间，将预言转告赛丽亚。",
        10022 => "史诗制作器 · 到赫顿玛尔主街找凯丽了解制作方法。",
        674 => "穿戴辅助装备 · 前往天帷巨兽的 GBL女神殿，选勇士级或更高难度，击败任务标记的三种怪物。",
        649 => "穿戴辅助装备 · 这一步开启辅助装备栏。准备15万金币、黑色和蓝色小晶块各1000个。",
        675 => "佩戴魔法石 · 前往根特南门，选勇士级或更高难度，击败任务标记的三种怪物。",
        650 => "佩戴魔法石 · 准备40万金币、白色和红色小晶块各1000个，交付后开启魔法石栏。",
        2635 => "穿戴耳环 · 前往地轨中心，分别在兽人峡谷和红色魔女之森击败任务目标，选择勇士级或更高难度。",
        2636 => "穿戴耳环 · 准备50万金币、黑白红蓝小晶块各1000个、精炼的时空石5个。完成黑市前置后，可在南瓜球身边用普通聊天输入“耳环询价”。",
        10111 => "帝国竞技场的邀请 · 到艾尔文防线找贝雅特丽齐。",
        4849 => "中央公园的阳光 · 从地轨中心前往中央公园，找凯蒂谈谈。",
        6050 when CharStore.GetCompletedQuests(row).Contains(6352u)
            => "残存的意志 · 到哈林的黑市找蒂莫西。",
        6050 => "尼巫的呼叫 · 从中央公园码头前往哈林，到黑市找尼巫。",
        6880 or 4391 or 4539 or 2002 or 2900 or 6080 => "深渊派对 · 返回赫顿玛尔，从主街进入雷米迪亚大圣堂，找歌兰蒂斯。",
        5783 or 10104 or 10106 or 10108 or 10110 => "深渊派对外传 · 回赫顿玛尔的雷米迪亚大圣堂向歌兰蒂斯报告。",
        5782 => "深渊派对外传 · 从根特前往鲁夫特悬空海港，到站台找贝伦。",
        10103 => "深渊派对外传 · 前往素喃，在道场找西岚。",
        10105 => "深渊派对外传 · 前往斯曼工业基地，找佩拉·维恩。",
        10107 => "深渊派对外传 · 在克洛诺斯岛找梅丽。",
        10109 => "深渊派对外传 · 前往中央公园找凯蒂。",
        6081 => "星空裂缝 · 从中央公园码头前往哈林，在黑市找南瓜球。",
        10112 or 6116 => "魔界集结地 · 从中央公园向下走，在魔界集结地找休亚。",
        8722 => "智慧的产物 · 用米娅的通讯器登上比拉谢尔号，找舰长米娅谈谈。",
        12180 => "根特皇宫 · 从码头前往根特，再进皇宫找艾德文·尤尔根。",
        12185 => "德洛斯矿山 · 前往切斯特小镇，在镇内找杜罗西。",
        12211 => "冥域时空 · 和圣托里尼一起到赫顿玛尔市政厅找斯卡迪女王，谈话后再登上比拉谢尔号。",
        12404 or 12405 or 12406 => "红玉的诅咒 · 在暗黑城广场找艾丽西亚，选择当前任务的红玉地下城。",
        12408 => "红玉的诅咒 · 到暗精灵王国的暗黑城广场找艾丽西亚。",
        12196 => "比拉谢尔的首个目的地 · 使用米娅的通讯器登船，在比拉谢尔号查看控制板并找米娅。",
        12168 or 12170 or 12172 => "风暴航路 · 在比拉谢尔号的控制板选择艾尔罗斯，去风暴的航路找乌恩。",
        12169 when CharStore.GetCompletedQuests(row).Contains(12361u)
            => "创造出的裂缝 · 前往德洛斯帝国第2领地，在夏特利找麦瑟。",
        12169 => "创造出的裂缝 · 返回赫顿玛尔，到公国后街找麦瑟。",
        12171 => "风暴航路 · 在艾尔罗斯选择带任务标记的风暴航路，通关后找乌恩。",
        12173 => "时间的呼唤 · 从码头前往素喃，到道场找西岚。",
        12174 => "再次回到时间之中 · 从素喃前往时空之门，进入任务标记的智慧的引导。",
        12175 => "时空裂缝 · 回西海岸，在魔法师公会找艾丽丝。",
        12176 => "越过裂缝的生物们 · 到艾尔罗斯选择任务标记的智慧的引导，进入裂缝后完成战斗。",
        12177 => "智慧的引导 · 在艾尔罗斯前往艾丽丝所在的任务标记处。",
        _ => null
    };

    // 普通史诗首次接取时只补一行系统文字。按任务选择路线，不能按角色等级
    // 推测码头开放状态。首次进切斯特、夏特利的任务本身就是对应航线的前置。
    private static string MainStoryDirections(uint id) => id switch
    {
        3156 => "朝着新的冒险 · 从艾尔文防线中段向下走，穿过连接路前往赫顿玛尔。",
        3162 => "接受考验 · 从西海岸的罗杰处向右，靠近诺顿触发剧情。",
        3163 => "进入天空之城 · 从诺顿所在街道向右进入天空之城，选择当前任务标记的龙人之塔。",
        3281 => "歌兰蒂斯的召唤 · 从艾尔文防线右上方进入亡者峡谷，再往右走，经连接路前往斯顿雪域。",
        3287 => "班图族的立场 · 返回赫顿玛尔，从主街进入雷米迪亚大圣堂，在右侧找歌兰蒂斯。",
        3516 or 3697 => "前往天界 · 到西海岸港口向右走，在码头选择根特，抵达后找马琳。",
        3617 => "前往素喃 · 把50个钢铁片和30个黑曜石交给西海岸的卡坤。钢铁片可找罗杰制作，交齐后从码头去素喃找诺羽。",
        3830 => "为了前往寂静城 · 先到根特皇宫拜访皇女。离开皇宫后可从根特码头去克洛诺斯岛，再到岛上中部会合。",
        3945 => "终于抵达魔界 · 在克洛诺斯岛码头附近走上方通道，进入地轨中心后找伊莎贝拉公主。",
        4841 => "到达中央公园 · 从地轨中心经连接路进入中央公园，也可从已开放的码头前往。",
        5942 => "黑市 · 从中央公园码头选择哈林，抵达黑市后找科布。",
        5943 => "黑市的商人 · 在黑市找德拉，用2万金币购买1串奇怪的蛇肉串，再与她交谈。",
        12125 => "帝国的矿山 · 首次前往切斯特小镇，请从艾尔文防线最右侧进入，交付此任务后可走码头。",
        12354 => "灰色都市夏特利 · 从切斯特小镇左上方进入连接路，向左前往夏特利，交付此任务后可走码头。",
        12422 => "与黑色大地一起消失之物 · 回到赫顿玛尔，在雷米迪亚大圣堂向马杰洛报告。",
        _ => null
    };

    private static string ExplainStoryGate(GameSession s,StoryEntry.Door door,string reason)
    {
        var gate=door.Gate==0 ? null : StoryEntry.At(s.Town,s.Area);
        string Choice(uint[] ids) => ids.Length>3 ? "任务栏里本职业对应的剧情" :
            string.Join("或",ids.Select(StoryLabel));
        return reason switch
        {
            "level" => $"需要 {Math.Max(gate?.Level??0,door.Level)} 级，当前 {s.Selected.Level} 级。",
            "fatigue" => $"需要 {door.Fatigue} 点疲劳，当前 {CharStore.GetFatigue(s.Selected)} 点。",
            "difficulty" => "请按当前剧情可选的难度重新选图。",
            "party" => $"本图最多 {door.Party} 人，可以单人进入。",
            "gate" or "aeterna-area" => "请从任务指引所示的区域入口重新选择地下城。",
            "area-quest" when gate is { Finished:>0 } => gate.Alternative>0
                ? $"请先完成{StoryLabel(gate.Finished)}或{StoryLabel(gate.Alternative)}。"
                : $"请先完成{StoryLabel(gate.Finished)}。",
            "pass" => $"请先交付{Choice(door.Finished)}。",
            "lock-quest" => $"请先交付{StoryLabel(door.LockQuest)}。",
            "active-quest" => $"请先满足前置并接取{Choice(door.Active)}。",
            _ => "请确认角色已回城后重新选图。"
        };
    }

    private static string StoryGoods(int item) => item switch
    {
        0 => "金币", 3020 => "黑曜石", 3150 => "钢铁片", 3166 => "下级元素结晶",
        3033 => "黑色小晶块", 3034 => "白色小晶块", 3035 => "红色小晶块",
        3036 => "蓝色小晶块", 3037 => "无色小晶块", 10158964 => "精炼的时空石",
        10164766 => "机械吉赛尔的零件", 10164767 => "小箱子",
        10164779 => "阿甘左的介绍信", 10164786 => "斯卡迪女王的书信",
        10165043 => "灰色结晶", 10165046 => "诺顿的药剂", 10311102 => "蕴藏力量的石头",
        _ => $"物品 {item}"
    };

    private async Task ExplainStoryCostAsync(Stream stream,GameSession s,uint id)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || !s.AcceptedQuests.Contains(id)) return;
        if (EpicQuests.NeedsAllSteps(id))
        {
            uint step=EpicQuests.NextStep(id,CharStore.GetCompletedQuests(row));
            if (step!=0 && s.AcceptedQuests.Contains(step)) id=step;
        }
        if (id==CharStore.BoardAirshipQuest)
        {
            string msg=row.Level<96 ? "使用米娅的通讯器需要 96 级。" :
                !CharStore.UsedAirshipItem(row) ? "请使用米娅的通讯器登上比拉谢尔号。" :
                !CharStore.WisdomReady(row,id) ? "请在比拉谢尔号上与舰长见面。" :
                "请检查背包空位后再交付。";
            await ActivityFeedbackAsync(stream,s,StoryLabel(id)+" · "+msg);
            return;
        }
        if (id is not (649 or 650 or 2636 or 3182 or 3209 or 3270 or 3346 or 3610 or 3622
            or 3680 or 3681 or 3688 or 3693 or 3763 or 5149 or 6405)) return;
        var needs=NpcQuests.Handles(id) ? NpcQuests.Items(id) : QuestCollectionDrops.Get(id)?.Requirements;
        if (needs==null || needs.Length==0 || needs.Length%2!=0) return;
        var missing=new List<string>();
        var totals=new Dictionary<int,long>();
        for(int i=0;i<needs.Length;i+=2)
            totals[needs[i]]=totals.GetValueOrDefault(needs[i])+needs[i+1];
        foreach(var (item,total) in totals)
        {
            long shortBy=total-QuestCollectionDrops.Held(row,item);
            if(shortBy>0) missing.Add($"{StoryGoods(item)} ×{shortBy}");
        }
        if(missing.Count>0)
        {
            await ActivityFeedbackAsync(stream,s,StoryLabel(id)+" · 还缺"+string.Join("、",missing)+"。锁定物品不计入。");
            if(LevelStory.EventStep(id))
                await ActivityTextAsync(stream,s,"完成对话并备齐材料后，可回城用普通聊天输入“续交主线”提交当前步骤。");
        }
        else if (CharStore.QuestRemaining(row,id)==0)
            await ActivityFeedbackAsync(stream,s,StoryLabel(id)+" · 材料已齐，请检查背包空位后再交付。");
    }

    private static bool RequestStoryResume(byte[] body)
    {
        int at=7;
        return body.Length==19 && body[0] is 2 or 3 && NativeSocialText.Read(body,ref at,8,out string words)
            && at==body.Length && words=="续交主线";
    }

    private async Task RequestStoryStepAsync(Stream stream,GameSession s)
    {
        if (!CurrentPlayer(s) || s.Phase!="Town" || s.Selected is not {} row) return;
        var done=CharStore.GetCompletedQuests(row);
        uint[] parents=s.AcceptedQuests.Where(parent=>EpicQuests.NeedsAllSteps(parent) &&
            LevelStory.ParentStep(EpicQuests.NextStep(parent,done))).Distinct().ToArray();
        var ready=parents.Where(p=>s.AcceptedQuests.Contains(EpicQuests.NextStep(p,done)) &&
            CharStore.QuestRemaining(row,EpicQuests.NextStep(p,done))==0).ToArray();
        if (ready.Length>1)
        {
            await ActivityTextAsync(stream,s,"有多项主线可以提交，请在任务栏选择要交付的任务。");
            return;
        }
        if (ready.Length==1)
        {
            if (await ResumeStoryEventAsync(stream,s,ready[0]))
                await ActivityFeedbackAsync(stream,s,StoryLabel(ready[0])+" · 已保存当前步骤，请按任务栏继续。");
            else
                await ActivityTextAsync(stream,s,"本次未提交，请检查当前任务条件和背包后重试。");
            return;
        }
        foreach(uint parent in parents) await ExplainStoryCostAsync(stream,s,parent);
        await ActivityTextAsync(stream,s,"当前没有能补交的主线步骤。请按任务栏完成实际对话、战斗、过场或收集。");
    }
}
