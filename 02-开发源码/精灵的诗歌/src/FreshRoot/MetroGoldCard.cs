#nullable enable
using System;
using System.Linq;

namespace FreshRoot;

// 017 单机适配。产石常规图的付费牌采用本版 itemdropinfo_clearreward.etc 第 100 组。
// default 行未指定 100，启用范围单列。保留普通免费牌、特殊玩法和泰波尔斯第 101 组。
internal readonly record struct MetroGoldCard(uint Dungeon,long Entered,uint Item,uint Count)
{
    private const uint Stone=10158700, Refined=10158964;
    private static readonly (uint Item,uint Count,int Weight)[] Group100 =
    [
        (Stone,1,11670),(Stone,2,500),(Stone,4,75),(Stone,6,25),
        (Stone,8,7),(Stone,10,2),(Refined,1,5)
    ];
    private static readonly int Total=Group100.Sum(x=>x.Weight);

    // 仅 [basis level] 90～94 且有时空石物件的地轨中心、中央公园和哈林图。
    // 9611～9613 未列入经验表。以 DGN 等级确定资格，角色满级仍走本图的卡池。
    internal static bool Eligible(GameSession s) =>
        s.SpecialRunKind==0 && s.MiangRun==null && s.SiroccoChallenge==null &&
        s.DungeonEnteredAt!=default && s.DungeonId is (>=310 and <=314 or 317 or 7155 or
            9611 or 9612 or 9613 or 291100268 or 291100293 or 291100308 or 291100309 or
            291100331 or 291100332) &&
        (s.ActiveDungeonRoute is not {} route || route.Dungeon==s.DungeonId);

    internal static void Prepare(SettlementCardRound round,int slot,GameSession owner,Random rng)
    {
        int draw=rng.Next(Total);
        foreach(var r in Group100)
        {
            if((draw-=r.Weight)>=0)continue;
            round.MetroCards.Add(slot,new(owner.DungeonId,owner.DungeonEnteredAt.UtcTicks,r.Item,r.Count));
            round.PaidRewards[slot]=r.Item;
            round.PaidCounts[slot]=r.Count;
            return;
        }
    }

    internal bool Matches(GameSession s,uint item,uint count) =>
        Eligible(s) && s.DungeonId==Dungeon && s.DungeonEnteredAt.UtcTicks==Entered &&
        Item==item && Count==count;
}
