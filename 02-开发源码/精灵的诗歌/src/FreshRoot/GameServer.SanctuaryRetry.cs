#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private string? SanctuaryRetryDenial(GameSession s)
    {
        if (!CurrentPlayer(s) || !s.SettlementPublished || !s.SettlementStarted || s.PlayerDead ||
            s.SanctuaryRun is not {} run || !run.Won(s) || s.Selected is not {} row ||
            s.PreDungeonTown!=Sanctuary.Town || s.PreDungeonArea is not (0 or 2)) return "当前场次不可继续";
        if (s.DungeonId<Sanctuary.Normal) return "请回城向巴恩交付剧情任务";
        if (!SanctuaryOpen(run) || !SanctuaryAccess(s)) return "圣域活动或入场条件已变化";
        if (s.PartyId!=0 && _parties.Members(s.PartyId).Count>1) return "请单人挑战圣域";
        var now=DateTimeOffset.UtcNow;
        return Sanctuary.CanEnter(row,s.DungeonId,s.DungeonDifficulty,Activities.MayWeek(Sanctuary.Event,now),out string reason)
            ? _store.SanctuaryRetryCost(row,run,now) : reason;
    }

    private async Task RetrySanctuaryAsync(Stream stream,GameSession s,string remote,byte[] body)
    {
        if (body[0]==2 && (body.Length!=3 || body[2]!=1)) return;
        if ((s.CardLayoutReady ? SanctuaryRetryDenial(s) : "请先完成本局翻牌") is {} denied)
        {
            await SendAsync(stream,s,1,72,[0,22,0,0],"sanctuary-retry-denied72");
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"圣域降临 · "+denied);
            return;
        }
        if (body[0]==2)
        {
            await SendAsync(stream,s,1,72,[1,2,0],"sanctuary-retry-preview72");
            return;
        }
        if (!s.FreeCardClaimed)
        {
            await ClaimFreeCardOnExitAsync(stream,s,"sanctuary-retry");
            if (!s.FreeCardClaimed)
            {
                await SendAsync(stream,s,1,72,[0,22,0,0],"sanctuary-card-pending72");
                await ActivityFeedbackAsync(stream,s,"圣域降临 · 请检查背包并领取本次通关奖励后再挑战");
                return;
            }
        }
        await RetryGuideAsync(stream,s,remote);
    }

    private string? SanctuaryAreaDenial(GameSession s,uint town,uint area)
    {
        if (town!=Sanctuary.Town) return null;
        if (area>2) return "圣域边界 · 请从切斯特小镇右下方的入口进入。";
        if (s.Phase=="Town" && SanctuaryAccess(s)) return null;
        if (!Activities.Enabled(Sanctuary.Event)) return "圣域降临 · 活动未开启。";
        if (s.Selected is not { Level: >=100 } row) return "圣域降临 · 角色达到 100 级后可参与。";
        if (CharStore.GetCompletedQuests(row).Contains(17000u)) return "圣域边界 · 请在普通频道从切斯特小镇进入。";
        return QuestCatalog.RequirementsMet(row,17000)
            ? "圣域降临 · 请先在赛丽亚旅馆找巴恩完成「圣域降临」。"
            : "圣域降临 · 请先完成主线「与黑色大地一起消失之物」，再到赛丽亚旅馆找巴恩。";
    }

    private string SanctuaryContactHint(GameSession s,uint id)
    {
        if (!Activities.Enabled(Sanctuary.Event)) return "圣域降临 · 活动未开启，已接任务和进度保留。";
        if (s.Selected is not { Level: >=100 } row) return "圣域降临 · 需要 100 级角色。";
        if (!QuestCatalog.RequirementsMet(row,id)) return id switch
        {
            17000 => "圣域降临 · 请先完成主线「与黑色大地一起消失之物」。",
            17002 => "圣域降临 · 请先向巴恩交付「圣域监视者」。",
            17003 => "圣域降临 · 请先向巴恩交付「圣域守卫」。",
            _ => "圣域降临 · 请先向巴恩交付「圣域降临」。"
        };
        return Sanctuary.AtBhan(s) ? "圣域降临 · 当前无法办理，请重新确认活动和任务状态。"
            : "圣域降临 · 请回到赛丽亚旅馆左侧的巴恩身边。";
    }

    private static string SanctuaryObjectiveHint(CharRow row,uint id)
    {
        if (id==17000) return "圣域降临 · 和赛丽亚旅馆左侧的巴恩交谈后交付引导任务。";
        string[] stages=["圣眼的监视","圣眼和混沌的造物","圣域根源"];
        if (Sanctuary.ScenarioQuest(id))
            return "圣域降临 · 从切斯特小镇废墟右下方进入圣域边界，往左或往右选择「"+stages[id-17001]+"」。通关剧情后找巴恩交付。";
        var counts=EpicQuests.GetHuntCounts(row,17004);
        var left=stages.Where((_,i)=>i>=counts.Length || counts[i]<1).ToArray();
        return left.Length==0 ? "降临终结 · 三名指定领主均已击败，请找巴恩交付。"
            : "降临终结 · 交付各段剧情后，在对应普通关卡击败领主。还差「"+string.Join("」「",left)+"」。";
    }
}
