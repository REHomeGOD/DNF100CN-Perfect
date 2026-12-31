#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class GameServer
{
    // RollStoryDrops 在本房有效 C39 去重后、写 KilledByMap 前调用。物品沿用
    // 同一份 N38、当房 C43 及拾取收据。既不按 AI 席位倍增，也不在 C46 补发。
    private static void AppendHellVisitLoot(GameSession s,ushort actor,uint monster,
        List<(long Item,long Count)> loot,Random rng)
    {
        if (s.HellPillar==null && s.RiftVisit==null || s.DungeonDifficulty>4 ||
            s.Phase!="Dungeon" || s.PlayerDead || s.PendingRoom!=null ||
            s.SettlementStarted || s.SettlementPublished || s.ActiveDungeonRoute is not {} route) return;

        if (s.HellPillar is {} gate)
        {
            if (!gate.LastEnemy(s,actor)) return;
            uint area=Packets.ManualHellArea(s.DungeonId,s.MapId);
            if (area==0) return;
            var mode=area!=49 ? HellLoot.Mode.Ordinary :
                Packets.HarlemStarRoom(route) ? HellLoot.Mode.Star : HellLoot.Mode.Harlem;
            HellLoot.AppendParty(loot,mode,rng);
            HellLoot.AppendEnding(loot,mode,area,s.DungeonDifficulty,rng);
            return;
        }

        if (s.RiftVisit is not {} visit || !TimeRifts.OnRoute(s)) return;
        if (s.DungeonId==7191 && visit.LastSummon(s,actor))
        {
            // 4 名守卫、两批各 4 个召唤实例全部清完。没有领主材料或第二次史诗判定。
            HellLoot.AppendParty(loot,HellLoot.Mode.Cosmo,rng);
            return;
        }
        if (route.Boss!=s.MapId || !visit.PillarComplete(s) ||
            !Packets.BaseRoomMonsters(s.MapId).Any(m=>m.Item1==actor && m.Item2==monster && m.Item4==3))
            return;
        if (s.DungeonId==7191)
        {
            bool white=s.MapId==92697 && monster==109007097;
            HellLoot.AppendEnding(loot,white ? HellLoot.Mode.White : HellLoot.Mode.Cosmo,49,s.DungeonDifficulty,rng);
        }
        else
        {
            // 其余五个时空裂缝没有哈林柱。沿用各自门区，双人结尾只认 107002064。
            HellLoot.AppendParty(loot,HellLoot.Mode.Rift,rng);
            HellLoot.AppendEnding(loot,HellLoot.Mode.Rift,(s.DungeonId switch { 7527=>49u, 7530=>49u, 7533=>49u, 7539=>49u, 7542=>49u, _=>0u }),
                s.DungeonDifficulty,rng);
        }
    }
}

internal static partial class HellLoot
{
    internal enum Mode { Ordinary, Harlem, Star, Rift, Cosmo, White }

    // 国服 2019-01-21 三类哈林清单。散票、灵魂、异形碎片数量未见百级精确表。
    // 本区适配：每次清柱 / 裂缝领主各判一次，散票、账号灵魂、史诗互不占位。
    internal static void AppendParty(List<(long Item,long Count)> loot,Mode mode,Random rng)
    {
        int fragments=mode switch { Mode.Harlem=>3, Mode.Star=>5, Mode.Cosmo=>15, _=>0 };
        if (fragments>0) loot.Add((10305893,fragments));
        if (rng.Next(100)<50) loot.Add((3330,rng.Next(1,4)));
        if (rng.Next(100)<3) loot.Add((10158124,1));
    }

    // 国服 2019-07-30 / 09-24，只有星空按选图难度。白斯与另两位领主
    // 同概率，另给 2 粒且不出哈林史诗。未公布概率按本区 20% 命中、10% 特殊款。
    internal static void AppendEnding(List<(long Item,long Count)> loot,Mode mode,uint area,int difficulty,Random rng)
    {
        ReadOnlySpan<int> sky=[4,6,8,8,10];
        int count=mode switch { Mode.Star=>sky[difficulty], Mode.Cosmo or Mode.White=>30, _=>0 };
        if (count>0)
        {
            loot.Add((10305617,count));
            if (rng.Next(100)<20) loot.Add((rng.Next(10)==0 ? 10309040 : 10305616,count));
            if (mode==Mode.White) loot.Add((rng.Next(10)==0 ? 10309041 : 10306750,2));
        }

        // 每次最多一件。只乘本机 GM 的史诗倍率，不把普通装备、世界材料、
        // 智慧引导专用的药剂或柱色倍率重复相乘。基础率与各池占比均为本区适配。
        int rate=mode switch { Mode.Rift=>600, Mode.Star=>800, Mode.Cosmo or Mode.White=>1200, _=>400 };
        if (rng.Next(10000)>=GmPanelRates.Scale(rate,GmPanelRates.Epic,10000)) return;
        long gear=DrawEpic(mode,area,rng);
        if (gear!=0) loot.Add((gear,1));
    }
}
