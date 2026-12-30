using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private static string AdditionalDungeonDirections(CharRow row, uint id) => id switch
    {
        6170 when CharStore.GetCompletedQuests(row).Contains(6356u)
            => "代号：希望 · 去哈林黑市找乔斯拉。交付后再从黑市前往封锁区入口。",
        6170=>"代号：希望 · 去哈林黑市找赛贝琳。交付后再从黑市前往封锁区入口。",
        >=6171 and <=6179=>"代号：希望 · 在封锁区按任务指定区域选择岔路，消灭目标后回城交付。",
        6225=>"眼中蕴藏之物 · 前往西海岸联盟中央驻地，找泰达谈谈。",
        >=6226 and <=6228=>"被深渊蚕食的圣殿 · 在普通频道前往西海岸的天空之城入口，选择当前任务地下城并通关。",
        6229=>"枷锁中的亡灵 · 切换到洞察之眼专属频道，前往西海岸港口找欧贝斯。交付后开放被深渊蚕食的圣殿。",
        6238=>"天空之城下端 · 去西海岸联盟中央驻地找骑士洛巴赫。",
        6239=>"安息 · 可单人挑战洞察之眼的复活圣殿。交付时扣除背包中 1260 个未锁定的「暴戾搜捕团的灵魂」，即任务中的「黑暗灵魂」。",
        12372=>"消失的露西尔 · 从夏特利前往流放者山脉，通关任务地下城。想亲历这段故事，请在推进黑鸦之境前完成。",
        12373=>"露西尔的感谢 · 回夏特利城找露西尔·雷德梅恩谈谈。",
        6404=>"未知的石头 · 切换至魔界大战频道，在城镇找莫妮卡对话并交付。",
        6405=>"战争痕迹中的发现 · 在魔界大战可选单人模式。收集 3 个蕴藏力量的石头后找莫妮卡交付。",
        8709=>"每周地下城 · 在赛丽亚旅馆左下角，与事务所的黛娜对话。",
        8710=>"每周地下城 · 在赛丽亚旅馆左下角选择“区域移动”，前往异次元遗迹找巴斯泰托。",
        8734=>"每周任务 · 在赛丽亚旅馆左下角与事务所的黛娜对话。若看不到她，在附近输入“黛娜请教”，再输入“黛娜交付”。",
        8714=>"战争的残骸 · 在魔界大战收集 1 个未解之力碎片，回城找无间者伊奇。",
        8717=>"云上长安战未央 · 回赛丽亚旅馆找赛丽亚对话。",
        // 任务用的怀隐、云珂只在剧情版城镇 125。云上长安专属频道进的是 126，同名人物不接任务。
        8718 or 8721=>"云上长安战未央 · 在普通频道从五陵的子午街进星罗馆，请李博士带你去暗室，再找「暗室之李博士」传送到未央幻境，找怀隐对话。「云上长安」专属频道里的怀隐不接任务。",
        8719=>"云上长安战未央 · 从怀隐处进入相邻区域，找云珂对话。离开后可再请「暗室之李博士」传送回来，专属频道里的云珂不接任务。",
        8720=>"云上长安战未央 · 从云珂附近的入口进入逢魔之未央幻境，走到尽头后进入下层并通关。",
        12330=>"散落的花瓣 · 收集 220 个紫英花瓣再交付。可在希洛克攻坚频道选择单人模式。",
        12434=>"混沌的哀嚎 · 收集 293 个混沌灵念再交付。可在奥兹玛攻坚频道选择单人模式。",
        _=>null
    };

    private static string RaidMissionGuide(uint id) => id switch
    {
        8736=>"希洛克的试炼 · 单人模式可做六种机制和十二次完整攻坚。还有已完成的子任务未交时，回城输入“交付试炼”。",
        8744=>"复活的希洛克 · 在攻坚频道选单人模式，完成一次完整攻坚。",
        8746=>"歌兰蒂斯的委托 · 任意模式完整通关两次。每天可入场一次，未交的首次进度可跨日保留。",
        16001=>"幻影遗留之物 · 一个人也能在攻坚频道开普通攻坚队。完整通关五次，选单人引导模式不计入此任务。",
        12435=>"暗黑圣战的英雄 · 可独自开普通奥兹玛攻坚队，混沌一阶段或以上完整通关五次。",
        _=>""
    };

    // The client may hide 8743 under 8736. Read only committed counters.
    // Never close the parent from a return, a login or a child receipt.
    private ushort PendingTrialHandIn(GameSession s)
    {
        if (s.Phase!="Town" || !CurrentPlayer(s) || s.Selected is not {Level:>=100} row ||
            !s.AcceptedQuests.Contains(SiroccoTrials.Parent) ||
            !QuestCatalog.RequirementsMet(row,SiroccoTrials.Parent)) return 0;
        var active=CharStore.GetAcceptedQuests(row);
        var done=CharStore.GetCompletedQuests(row);
        if (!active.Contains(SiroccoTrials.Parent) || done.Contains(SiroccoTrials.Parent)) return 0;
        for (ushort child=8737;child<=8743;child++)
        {
            if (EpicQuests.ParentOf(child)!=SiroccoTrials.Parent || done.Contains(child) ||
                !active.Contains(child) || !s.AcceptedQuests.Contains(child) ||
                !EpicQuests.CanUseStep(child,active,done) || !QuestCatalog.CharacterEligible(row,child) ||
                CharStore.QuestRemaining(row,child)!=0) continue;
            return child;
        }
        return 0;
    }

    private static bool TrialTurnInInput(GameSession s,byte[] body)
    {
        int at=7;
        return s.Phase=="Town" && s.AcceptedQuests.Contains(SiroccoTrials.Parent) &&
            body.Length==19 && body[0] is 2 or 3 && NativeSocialText.Read(body,ref at,8,out var text) &&
            at==body.Length && text=="交付试炼";
    }

    private async Task ManualTrialHandInAsync(Stream stream, GameSession s)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || s.Phase!="Town") return;
        ushort child=PendingTrialHandIn(s);
        if (child==0)
        {
            await ActivityFeedbackAsync(stream,s,EpicQuests.QuestClearReady(row,SiroccoTrials.Parent)
                ? "希洛克的试炼 · 子任务已交齐，请在任务面板手动领取主任务奖励。"
                : "希洛克的试炼 · 当前没有已达标的子任务。请完成剩余机制和攻坚次数。");
            return;
        }
        await FinishRegularQuestAsync(stream,s,child,ushort.MaxValue);
    }

    private async Task NotifyTrialReceiptAsync(Stream stream,GameSession s,CharRow before,CharRow row,uint id)
    {
        int coins=CharStore.GetGold(row)-CharStore.GetGold(before);
        string credit=coins>0 ? $"金币 +{coins}。" : "";
        string next=EpicQuests.QuestClearReady(row,SiroccoTrials.Parent)
            ? "七项已齐，请在任务面板手动交付《希洛克的试炼》。"
            : PendingTrialHandIn(s)!=0 ? "还可输入“交付试炼”交下一项。" : "其余进度见任务面板。";
        string step=id==8743 ? "试炼的证明" : $"希洛克试炼第 {id-8736} 项";
        await ActivityFeedbackAsync(stream,s,$"{step}已交付。{credit}{next}");
    }
}
