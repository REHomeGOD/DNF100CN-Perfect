using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public static partial class QuestCatalog
{
    // 编号由相邻任务的前置和 WDM / ACT 引用交叉确定，不用主线进度合成完成位。
    private static IEnumerable<Quest> RestoredQuests()
    {
        const string all = "`[all]`", trial = "`[achievement]`", lake = "`[epic]`";
        yield return new(2603,47,10000,all,trial,[],[],Targets:[],NonTargets:[]);
        yield return new(2610,50,10000,all,trial,[2603],[],Targets:[],NonTargets:[]);
        yield return new(2613,57,10000,all,trial,[2610],[],Targets:[],NonTargets:[]);
        yield return new(11001,40,10000,all,lake,[],[],Targets:[],NonTargets:[]);
        yield return new(11002,40,10000,all,lake,[11001],[],Targets:[],NonTargets:[]);
    }

    internal static bool JoannQuest(uint id) => id is 11001 or 11002 or 20715 or 20716 or 20717;

    internal static bool RestoredEligible(CharRow row,uint id)
    {
        if (id is not (2603 or 2610 or 2613) && !JoannQuest(id)) return true;
        if (row==null || !ById.Value.TryGetValue(id,out var q) || row.Level<q.Min || row.Level>q.Max)
            return false;
        var done=EffectiveCompleted(row).ToHashSet();
        return RequirementsMet(q,done) && (id switch
        {
            2613 => done.Contains(2603),
            20715 or 20716 or 20717 => done.Contains(11001),
            _ => true
        });
    }
}

public sealed partial class GameServer
{
    private static string RestoredQuestHint(uint id) => id switch
    {
        2603 => "深渊派对 Ep1 · 冰雪宫殿需达到55级，从万年雪山选图进入。狩猎图使用王者级难度。",
        2610 => "深渊派对 Ep2 · 请从诺斯玛尔选图页进入月光酒馆。如有酒馆主线，请先完成该段剧情。",
        2613 => "深渊派对 Ep3 · 请从根特选择王者级或以上难度，分别前往根特外围、东门和南门完成狩猎。",
        11001 => "黄金梦 · 本版的乔安·费雷诺在西海岸，请到乔安身边对话。",
        11002 => "黄金梦 · 40至85级时，带一张乔安的押运许可证，从西海岸乔安处选择拉古斯湖西岸。救出干脆面后回城交付。",
        _ => string.Empty
    };

    // 仅任务迷宫使用这两组门。3330 已接时酒馆保持其剧情和原有难度。
    private bool TrialSelectionAllowed(GameSession s,uint dungeon,byte[] selection)
    {
        if (dungeon is not (44 or 140)) return true;
        if (!CurrentPlayer(s)) return false;
        var route=SirocoQuestChain.ForDungeon(dungeon,s.AcceptedQuests,s.Selected);
        if (route==null || HeavenTrialRoutes.Doors(route)==null) return dungeon!=44;
        if (s.Phase!="Town" || s.SpecialRunKind!=0 || IsAnyRaidChannel(s) ||
            selection.Length<5 || selection[4]>4 ||
            (selection.Length>=8 && selection[7]!=0) || (selection.Length>20 && selection[20]!=0))
            return false;
        if (dungeon==44)
            return s.Town==43 && s.Area==1 && selection[4]<=2;
        if ((s.Town,s.Area) is (39,4) or (45,2)) return true;
        return s.Town==39 && s.Area==5 && QuestCatalog.EffectiveCompleted(s.Selected).Contains(3332u);
    }
}
