#nullable enable
using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Only the two paid routes. Quest 5346, Arthur's WDM 203 and normal
    // space 400000016 have no such raid admission and keep their own rules.
    internal static bool LegacyRaid(GameSession s) =>
        s.SpecialRunKind==9 && PreyRun.PathFor(s.DungeonId)==PreyRun.Route.Normal ||
        s.SpecialRunKind==12 && CosmoFiendWarRun.IsSoloMap(s.DungeonId);

    internal static bool LegacyPreyFirst(GameSession s) =>
        s.SpecialRunKind==9 && LegacyRaid(s) && PreyRun.IsPhase1(s.DungeonId);

    private static bool LegacyRewardMap(uint dungeon) =>
        CosmoFiendWarRun.IsSoloMap(dungeon) ||
        PreyRun.PathFor(dungeon)==PreyRun.Route.Normal &&
        (PreyRun.IsPhase1(dungeon) || PreyRun.IsSkyNest(dungeon));

    // Keep the existing tier, weights and quantities. This draw is held
    // with its original gold, never recomputed by C46, C71 or relogin.
    private static (uint Item,uint Count)[] DrawLegacyCard(bool prey,bool first)
    {
        if (!prey)
        {
            uint particles=Random.Shared.Next(100)<10 ? 12u : (uint)Random.Shared.Next(6,10);
            return [(SongId,75u),(10306750u,particles)];
        }
        uint stones=first
            ? (Random.Shared.Next(100) switch { <15 => 9u, <55 => 6u, _ => 5u })
            : (Random.Shared.Next(100) switch { <10 => 24u, <40 => 13u, <70 => 12u, _ => 11u });
        return [(SongId,first ? 50u : 150u),(10308559u,stones)];
    }

    // 任务、经验和战斗结算沿用原入口。三项活动的终局回执与翻牌一并保存，
    // 避免确认战果前断线漏记。剧情地图和亚瑟普通地下城没有本次攻坚入场凭证。
    private CharRow? ReserveLegacyCard(GameSession s,CharRow row,DateTimeOffset now,bool final,
        int gold,int missionWeek,out (uint Item,uint Count)[] prizes)
    {
        prizes=[];
        uint dungeon=s.DungeonId, character=(uint)row.Id;
        bool prey=s.SpecialRunKind==9, first=LegacyPreyFirst(s);
        if (!LegacyRaid(s) || !LegacyRewardMap(dungeon) || final==first) return null;
        if (prey)
        {
            if (s.Prey is not {Path:PreyRun.Route.Normal} run ||
                run.Admission is not {Paid:PreyRun.EntryCostItem,Paths:RaidPath.PreyNormal} ticket ||
                !ticket.Members.Contains((row.Id,row.AccountId)) || !ticket.Allows(dungeon) ||
                !run.Credited(dungeon,character) || (!first && !run.RewardEligible(character))) return null;
        }
        else if (s.CosmoFiend is not {} war ||
                 war.Admission is not {Paid:CosmoFiendWarRun.EntryCostItem,Paths:RaidPath.FiendWarSolo} pass ||
                 !pass.Members.Contains((row.Id,row.AccountId)) || !pass.Allows(dungeon) ||
                 !war.Credited(dungeon,character) || !war.CompletedAt(dungeon)) return null;

        string key=RaidCardKey(s.DungeonEnteredAt);
        lock (_gate)
        {
            var root=JsonNode.Parse(row.StateJson)!.AsObject();
            if (root["dungeon_reward_receipts"] is JsonObject done && done.ContainsKey(key)) return row;
            if (root[RaidQueue] is JsonObject pending && pending.ContainsKey(key))
            {
                var prior=ReadRaidCard(root,key);
                if (prior==null || prior.Dungeon!=dungeon || prior.Gold!=gold) return null;
                prizes=prior.Items.Select(p=>(p[0],p[1])).ToArray();
                return row;
            }
            if (root[RaidQueue] is not null and not JsonObject) return null;
            if (!prey)
            {
                root=JsonNode.Parse(NormalizeDungeonCountsState(row.StateJson,now,out var counts))!.AsObject();
                if (counts.CosmoFiendWeekly>=CosmoFiendWarRun.WeeklyClearCap)
                    return RecordRaidWeekWithoutCard(s,now,missionWeek);
                root["cosmofiend_weekly"]=counts.CosmoFiendWeekly+1;
            }

            var draw=DrawLegacyCard(prey,first);
            int songs=0;
            AdventureAccount? booked=null;
            if (!PostgresUp)
            {
                var account=AdventureData(row.AccountId);
                string week=DungeonCountsWeek(now);
                int wanted=draw.Where(p=>p.Item==SongId).Sum(p=>checked((int)p.Count));
                songs=SongAmount(row,root,account,week,wanted);
                draw=LimitSongs(draw,songs);
                booked=BookSongs(account,root,week,songs);
            }
            // 普雷第一阶段也会留牌。活动只认本人的攻坚入场凭证和实际终局。
            if (final) PlanFestivalRaid(s,row,root,now,missionWeek,ref booked);
            var cards=(root[RaidQueue]??=new JsonObject()).AsObject();
            cards[key]=JsonSerializer.SerializeToNode(new SavedRaidCard(dungeon,gold,
                draw.Select(p=>new[]{p.Item,p.Count}).ToArray(),songs));
            string state=root.ToJsonString();
            var saved=booked==null ? CommitCharacterState(row,state)
                : CommitTeamAndCharacter(row,booked,state,row.Level);
            if (saved!=null) prizes=draw;
            return saved;
        }
    }
}
