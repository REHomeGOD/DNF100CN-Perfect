using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // These activities use a single settlement edge, after its reward and
    // character progress have been accepted. No credit for a map change or exit.
    private async Task RecordEventClearAsync(Stream stream,GameSession s,byte[] result,bool recommendedBooked=false)
    {
        if (!CurrentPlayer(s) || !s.SettlementPublished || s.ForestRun!=null ||
            s.DungeonEnteredAt==default) return;
        if(s.Selected is {} finisher && FestivalRaidCleared(s,finisher))
            await SyncFestivalRaidReceiptsAsync(s);
        await RecordWeddingCapsuleEnergyAsync(stream,s);
        var recommended=await SaveRecommendedClear03Async(s,recommendedBooked);
        if(!recommendedBooked)await RecordPassClearAsync(stream,s,result.Length>10 ? result[10] : (byte)0);
        await RecordTreeFactAsync(s,login:false,properBooked:recommendedBooked);
        if(!recommendedBooked)await UpdateJourneyAsync(s,JourneyFact.Clear);
        await RecordWeeklyActionAsync(s,WeekEvent.Clear,recommendedBooked);
        Task activity=Task.CompletedTask;
        RecordActivity03Clear(stream,s,recommended,ref activity);
        await activity;
        if (!recommendedBooked && ActivityRecommended(s,s.Selected,clear:true))
            await RecordMockBattleProperClearAsync(stream,s);
    }

    private async Task<int> EventFatigueAsync(Stream? stream,GameSession s,CharRow before,DateTimeOffset began,
        bool credit=true)
    {
        if (before==null || s.Selected is not {} after || after.Id!=before.Id ||
            before.AccountId!=s.Account || after.AccountId!=s.Account) return 0;
        // 回包跨早 6 点时不能把两份余额一起补满。以实扣后写入角色的日期判定是哪天扣的。
        var at=began;
        var now=DateTimeOffset.UtcNow;
        if (FestivalDay(began)!=FestivalDay(now))
        {
            using var state=System.Text.Json.JsonDocument.Parse(after.StateJson);
            if (state.RootElement.TryGetProperty("fatigue_day",out var day) &&
                day.GetString()==CharStore.FatigueDay(now)) at=now;
        }
        int used=Math.Max(0,CharStore.GetFatigueAt(before,at)-CharStore.GetFatigueAt(after,at));
        if (used<=0) return 0;
        if (!credit) return used;
        await BattlePassFactAsync(stream,s,3,used);
        await UpdateJourneyAsync(s,JourneyFact.Fatigue,used);
        Task activity=Task.CompletedTask;
        RecordActivity03Fatigue(stream,s,used,at,ref activity);
        await activity;
        return used;
    }

    // 本版 battlepass-catalog.json 的 Type 是计数类型，Param 还要分别匹配。仅在已保存的结算处调用。
    private async Task RecordPassClearAsync(Stream stream,GameSession s,byte rankPoint)
    {
        if (!CurrentPlayer(s) || !s.SettlementPublished || s.ForestRun!=null || !BattlePassOpen()) return;
        var pass=_store.GetBattlePass(s.Account);
        if (ApplyPassClear(pass,s,rankPoint,ActivityRecommended(s,s.Selected,clear:true)) &&
            SaveBattlePass(s,pass) && s.Phase=="Town")
            await SendBattlePassProjectionAsync(stream,s,pass);
    }

    internal static bool ApplyPassClear(CharStore.BattlePassState pass,GameSession s,byte rankPoint,bool proper)
    {
        if (s.Selected is not {} row || row.AccountId!=pass.AccountId || s.DungeonEnteredAt==default ||
            pass.LastClearCharacter==row.Id && pass.LastClearEntry==s.DungeonEnteredAt.UtcTicks)return false;
        bool changed=BattlePassRefresh(pass);
        var reserved=pass.ReservedRaid?.GetValueOrDefault(s.Selected.Id);
        void Count(int kind,int param=-1)
        {
            if (reserved!=null && reserved.Entered==s.DungeonEnteredAt.UtcTicks &&
                reserved.Type==kind && reserved.Param==param) return;
            changed|=BattlePassApplyFact(pass,kind,1,param);
        }
        if (proper)
        {
            Count(0);
            // MOD-0004. Only the active personal pass objective changes. No guild currency.
            if (pass.Daily.Any(r=>r.Id==14 && !r.Claimed && !r.Ready))
                changed|=BattlePassApplyFact(pass,9,10);
        }
        if (s.PaidRevivalEntry!=s.DungeonEnteredAt) Count(5);
        // C46 与 N34 共用评分点数。ranksysteminfo.etc [rank grade] 前三档 99/90/80。
        // 只在服务端已确认通关时接受百分制范围内的 S、SS、SSS。
        if (rankPoint is >=80 and <=100) Count(6);
        // chn_battle_pass_misson_8_93: 通关『风暴航路』. WDM 182 lists
        // 144 routes, each with the same quest unlock and one terminal clear.
        // 风暴航路剧情版 100000196（任务 12171）不在 144 条普通路线内，
        // 战令每周（任务 78）一并认剧情版（2026-12-25 审计漏计）。
        if (s.SpecialRunKind==0 && StormPassClear(s.DungeonId)) Count(8,93);
        if (s.DungeonId is >=100000176 and <=100000181) Count(52);
        if (s.DungeonId==400000096) Count(51,400000096);
        if (s.SpecialRunKind==5 && EvildomRun.Final(s.DungeonId) && s.Evildom?.Completed==true)
            Count(56);
        if (s.SpecialRunKind==7 && ExileRun.Final(s.DungeonId) && s.Exile is {Phase:ExileRun.PhaseCompleted} run &&
            run.IsCleared(s.DungeonId)) Count(63);
        if (s.SpecialRewardEntry==s.DungeonEnteredAt)
        {
            if (s.SpecialRunKind==6) Count(57,96);
            if (s.SpecialRunKind==11 && BlackCrowRun.IsChargedDungeon(s.DungeonId)) Count(57,109);
        }
        // chn_battle_pass_misson_8_95: 通关智慧的引导/裂缝注视者/终末的引导。
        // 智慧的引导剧情版 100000197（任务 12176）与普通版 100000151 同图，
        // 每日/每周/赛季累计一并认剧情版（2026-12-24 审计漏计）。
        if (WisdomPassClear(s.DungeonId)) Count(8,95);
        // Type 59 is saved by CommitMiangFinish. C46 can arrive after a
        // GM toggle or weekly rollover and must not create a second credit.
        // neodimensionofcrack.etc [mission info][dungeon type] 列出六个地下城。
        // 数字也出现在希洛克的 MAP 表，必须比较 DungeonId，不能按房间号计数。
        if (s.SpecialRunKind==0 && s.Neo is {Settled:true} runNeo &&
            NeoDimensionCN.Dungeon(s.DungeonId) && runNeo.Won(s)) Count(69);
        var raid=EpicQuests.RaidResult.From(s);
        if (raid.Raid==6) Count(66,0);
        // 第 79、80 项原文为通关任意模式，不能只按剧情的普通模式计入。
        if (FestivalOzmaCleared(s)) Count(67,0);
        pass.LastClearCharacter=s.Selected.Id;
        pass.LastClearEntry=s.DungeonEnteredAt.UtcTicks;
        return changed;
    }

    // 死亡去重完成后才计数。第 4 列为 WireType（3 是领主），第 5 列是特殊被动标志。
    private async Task RecordEventDefeatAsync(Stream stream,GameSession s,uint actor)
    {
        if (!CurrentPlayer(s) || s.ForestRun!=null || s.DungeonEnteredAt==default ||
            Packets.IsExtendedFriend(s.MapId,actor)) return;
        var monster=RoomMonstersFor(s).FirstOrDefault(m=>m.Item1==actor);
        if (monster.Item1==0 || monster.Item2 is 0 or 56718 || monster.Item4==5 || monster.Item5==1) return;
        await UpdateJourneyAsync(s,JourneyFact.Kill);
        if (!BattlePassOpen()) return;
        var pass=_store.GetBattlePass(s.Account);
        BattlePassRefresh(pass);
        bool changed=BattlePassApplyFact(pass,1,1);
        if (monster.Item4==3) changed|=BattlePassApplyFact(pass,2,1);
        if (changed && SaveBattlePass(s,pass) && s.Phase=="Town")
            await SendBattlePassProjectionAsync(stream,s,pass);
    }

    internal static bool WisdomPassClear(uint dungeonId) =>
        dungeonId is 100000151 or 100000197 or 100002511 or 100002512;

    // 战令 8_93『风暴航路』：144 条普通路线＋剧情版 100000196。
    internal static bool StormPassClear(uint dungeonId) =>
        dungeonId == 100000196 || StormLane.Is(dungeonId);

    internal static string WisdomStoryPassJourneySelfTest()
    {
        // 战令 8_95（每日 13/每周 33/赛季累计 57、58）与土罐流浪之旅
        // 累计任务 4「通关100级地下城」须认智慧的引导剧情版 100000197，
        // 普通版三图照旧；风暴航路剧情版 100000196 不混入战令智慧判定。
        foreach (uint id in new uint[]{100000151,100000197,100002511,100002512})
        {
            if (!WisdomPassClear(id))
                throw new InvalidOperationException("growth-selftest FAIL wisdom-pass " + id);
            if (!DanjinJourneyTable.AirRoute.Contains(id))
                throw new InvalidOperationException("growth-selftest FAIL wisdom-journey " + id);
        }
        if (WisdomPassClear(100000196) || WisdomPassClear(100000195))
            throw new InvalidOperationException("growth-selftest FAIL wisdom-pass-story-mix");
        foreach (int id in new[]{13,33,57,58})
        {
            var mission = BattlePassCatalog.MissionById(id);
            if (mission == null || mission.Type != 8 || mission.Param != 95)
                throw new InvalidOperationException("growth-selftest FAIL wisdom-pass-mission " + id);
        }
        if (DanjinJourneyTable.Tasks[4].Key != "100 lv dungeon clear")
            throw new InvalidOperationException("growth-selftest FAIL wisdom-journey-task4");
        // 风暴航路剧情版 100000196：战令每周 8_93（任务 78）與土罐
        // 累计任务 4 一并认；普通路线照旧，智慧图不混入风暴判定。
        if (!StormPassClear(100000196) || !StormPassClear(100000003) ||
            StormPassClear(100000197) || StormPassClear(100000151))
            throw new InvalidOperationException("growth-selftest FAIL storm-story-pass");
        if (!DanjinJourneyTable.AirRoute.Contains(100000196u))
            throw new InvalidOperationException("growth-selftest FAIL storm-story-journey");
        var stormMission = BattlePassCatalog.MissionById(78);
        if (stormMission == null || stormMission.Type != 8 || stormMission.Param != 93)
            throw new InvalidOperationException("growth-selftest FAIL storm-pass-mission 78");
        return "growth-selftest PASS wisdom-story-pass-journey storm-story-pass-journey";
    }
}
