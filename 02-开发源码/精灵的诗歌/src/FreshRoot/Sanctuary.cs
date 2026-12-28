#nullable enable
using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.IO;

namespace FreshRoot;

internal static partial class Sanctuary
{
    internal const uint First=400002112, Normal=400002115;
    internal const int DailyLimit=20;
    internal static bool Handles(uint dungeon) => dungeon is >=First and <=400002117;
    internal static uint Target(uint dungeon) => dungeon switch
    {
        400002115=>109013881,400002116=>109014572,400002117=>407004417,_=>0
    };

    // 15% of normal runs draw maze 1, where this hidden boss replaces
    // the named 17004 target in the boss room. The player still cleared
    // that dungeon's boss, so the kill credits the dungeon's target
    // instead of silently counting nothing.
    internal const uint HiddenBoss=109013890;

    // 17004 target index credited by a boss kill, or -1. Only the three
    // normal dungeons count (quest int data 400002115/116/117, any
    // difficulty >= 0); the story-dungeon bosses are different monsters
    // and never credit, which is why clearing 113/114 left 0/1.
    internal static int HuntIndex(uint dungeon,uint monster,bool boss) =>
        boss && Target(dungeon)!=0 && (monster==Target(dungeon) || monster==HiddenBoss)
            ? (int)(dungeon-Normal) : -1;

    // Stage whose story boss was just killed, or -1; used to tell the
    // player the 17004 target waits in the normal dungeon unlocked by
    // handing in this stage's story quest.
    internal static int StoryStage(uint dungeon,uint monster,bool boss) =>
        boss && dungeon>=First && dungeon<Normal && monster==BossId(dungeon,0)
            ? (int)(dungeon-First) : -1;

    internal sealed class Run
    {
        internal readonly int Character;
        internal readonly SirocoQuestChain.Layout Layout;
        internal readonly byte Difficulty;
        internal readonly Guid Token=Guid.NewGuid();
        internal readonly DateTimeOffset Start;
        internal int Furthest;
        internal Run(int character,SirocoQuestChain.Layout layout,byte difficulty,DateTimeOffset start) =>
            (Character,Layout,Difficulty,Start)=(character,layout,difficulty,start);
        internal bool Active(GameSession s) =>
            s.Phase=="Dungeon" && s.Selected?.Id==Character && s.Account==s.Selected.AccountId &&
            s.SpecialRunKind==0 && s.DungeonId==Layout.Dungeon && s.DungeonDifficulty==Difficulty &&
            s.ActiveDungeonRoute==Layout && s.Room>=0 && s.Room<Layout.Rooms.Length &&
            Layout.Rooms[s.Room].Id==s.MapId && s.Room<=Furthest;
        internal bool CanMove(GameSession s,SirocoQuestChain.Room target) =>
            Active(s) && !s.PlayerDead && !s.SettlementStarted && !s.SettlementPublished &&
            !target.Layer && target.Y==0 && target.X<Layout.Rooms.Length && Layout.Rooms[target.X]==target &&
            Math.Abs(target.X-s.Room)==1 && (target.X<=Furthest || GameServer.StoryRoomCleared(s,s.MapId));
        internal bool BossActor(GameSession s,uint actor) =>
            Active(s) && s.MapId==Layout.Boss && Furthest==Layout.Rooms.Length-1 && actor<=ushort.MaxValue &&
            Packets.TryGetRoomMonster(s.MapId,(ushort)actor,out var id,out _,out _) &&
            id==BossId(Layout.Dungeon,Layout.Maze);
        // 只认本房怪物的死亡回报。没有击杀者的离场，仅剧情关的过场角色可以放行，且不给奖励。
        // 旗标沿用 LivingActor，实测有怪物的旗标位为 1。
        internal bool AcceptActor(GameSession s,uint actor,byte[] body,out bool sceneExit)
        {
            sceneExit=false;
            if (!CombatDeathFrame.LivingActor(body) || QuestObjects.IsObjectReport(body) || actor>ushort.MaxValue ||
                !Packets.TryGetRoomMonster(s.MapId,(ushort)actor,out var code,out _,out _)) return false;
            if (!CombatDeathFrame.UnownedExit(body)) return true;
            sceneExit=Layout.Dungeon<Normal && (s.MapId==Layout.First || s.MapId==400006477 && code==407004400 ||
                Packets.IsExtendedFriend(s.MapId,actor));
            return sceneExit;
        }
        internal bool Won(GameSession s) =>
            s.KilledByMap.TryGetValue(s.MapId,out var kills) && kills.Any(k=>BossActor(s,k));
    }

    // Not every actor present at the scene of a kill is a boss. The second
    // scenario also has an actor used by the cinematic at the far edge.
    internal static uint BossId(uint dungeon,byte maze) => dungeon switch
    {
        400002112=>109014009,400002113=>407004419,400002114=>109013885,
        >=Normal and <=400002117 when maze==1=>HiddenBoss,
        _=>Target(dungeon)
    };

    // World map 330 shows one of the two dungeons per stage. The native
    // event lock is separate from the normal quest, fame and entry checks.
    internal static byte[] DoorStatus(CharRow row,int week)
    {
        var done=CharStore.GetCompletedQuests(row);
        var body=new byte[36];
        for (int i=0;i<3;i++)
        {
            uint quest=17001u+(uint)i;
            uint dungeon=(done.Contains(quest) ? Normal : First)+(uint)i;
            BitConverter.TryWriteBytes(body.AsSpan(4*i),dungeon);
            BitConverter.TryWriteBytes(body.AsSpan(12+4*i),Unlocked(quest,week) ? 1 : 0);
            // The third array is only read for a closed date gate.
        }
        return body;
    }

    internal static bool CanEnter(CharRow row,uint dungeon,byte difficulty,int week,out string reason)
    {
        reason="请确认角色达到100级且圣域活动已开启";
        if (!Handles(dungeon) || row.Level<100 || week is <0 or >2) return false;
        bool story=dungeon<Normal;
        uint index=dungeon-(story ? First : Normal);
        uint quest=17001+index;
        var done=CharStore.GetCompletedQuests(row);
        reason="请先完成巴恩的圣域引导任务";
        if (index>week || !done.Contains(17000u)) return false;
        reason=story ? "该阶段剧情已完成，请重新选取普通关卡" : $"请先向巴恩交付第{index+1}阶段剧情任务";
        if (done.Contains(quest)==story) return false;
        if (story)
        {
            reason="剧情关卡仅开放普通难度";
            if (difficulty!=0) return false;
            reason=$"请先完成前置任务并在巴恩处接取第{index+1}阶段剧情";
            if (!CharStore.GetAcceptedQuests(row).Contains(quest) ||
                !QuestCatalog.RequirementsMet(row,quest) || !QuestCatalog.CharacterEligible(row,quest)) return false;
        }
        else
        {
            reason="请重新选择圣域开放的三个难度之一";
            if (difficulty>2) return false;
            int required=difficulty switch {0=>5000,1=>10000,_=>13000};
            int fame=AradRoster.GrowthFame(row,out bool missing);
            reason=$"当前难度需要{required}名望，已计入{fame}"+(missing ? "，部分属性尚未计入" : "");
            if (fame<required) return false;
        }
        reason=string.Empty;
        return true;
    }

    internal static Run? Plan(CharRow row,uint dungeon,byte difficulty,int week,DateTimeOffset start,out string reason)
    {
        if (!CanEnter(row,dungeon,difficulty,week,out reason)) return null;
        bool story=dungeon<Normal;
        // DGN [maze chance rate] 85/15. Draw once, never on room changes.
        byte maze=(byte)(!story && RandomNumberGenerator.GetInt32(100)>=85 ? 1 : 0);
        return new(row.Id,Routes[(dungeon,maze)],difficulty,start);
    }
}

public sealed partial class CharStore
{
    internal CharRow? EnterSanctuary(CharRow row,Sanctuary.Run run,DateTimeOffset now,out string reason)
    {
        reason="角色状态已变化，请返回城镇后重试";
        if (PostgresUp || row.Id!=run.Character || !Sanctuary.Handles(run.Layout.Dungeon)) return null;
        lock (_gate)
        {
            if (!_file.Characters.Contains(row)) return null;
            var account=AdventureData(row.AccountId);
            bool story=run.Layout.Dungeon<Sanctuary.Normal;
            if (!story)
            {
                if (SanctuaryCost(row,account,now,out int day,out int used) is {} denied)
                {
                    reason=denied;
                    return null;
                }
                account=account with {SanctuaryDay=day,SanctuaryEntries=used+1};
            }
            // Only the three replayable dungeons specify a minimum of 1.
            // Use the normal room charge and keep the account count in the
            // very same write as this entry and its unique receipt.
            var state=ChargeFatigueInState(row.StateJson,1,now);
            var root=JsonNode.Parse(state.State)!.AsObject();
            root["sanctuary_entry"]=run.Token.ToString("N");
            root.Remove("sanctuary_pickups");
            return CommitTeamAndCharacter(row,account,root.ToJsonString(),row.Level);
        }
    }

    private static string? SanctuaryCost(CharRow row,AdventureAccount account,DateTimeOffset now,out int day,out int used)
    {
        day=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime.AddHours(-6)).DayNumber;
        used=account.SanctuaryDay==day ? account.SanctuaryEntries : 0;
        if (account.SanctuaryDay>day || used<0) return "账号挑战记录异常，请检查时间";
        if (used>=Sanctuary.DailyLimit) return $"账号今日已入场{Sanctuary.DailyLimit}次，次日6点刷新";
        return !GmPanelRates.FreeFatigue && GetFatigueAt(row,now)<1 ? "进入普通关卡至少需要1点疲劳值" : null;
    }

    // 结算页显示和点击「再次挑战」前的核对。本局通关必须已经存档。
    internal string? SanctuaryRetryCost(CharRow row,Sanctuary.Run run,DateTimeOffset now)
    {
        lock (_gate)
        {
            var root=JsonNode.Parse(row.StateJson);
            string token=run.Token.ToString("N");
            if (PostgresUp || !_file.Characters.Contains(row) ||
                root?["sanctuary_entry"]?.GetValue<string>()!=token ||
                root?["sanctuary_clear"]?.GetValue<string>()!=token) return "本次通关未保存，请稍后重试";
            return SanctuaryCost(row,AdventureData(row.AccountId),now,out _,out _);
        }
    }

    private string WithSanctuaryHunts(string state,string account)
    {
        lock (_gate)
        {
            var mask=AdventureData(account).SanctuaryKills;
            if (mask==0) return state;
            var root=JsonNode.Parse(state)!.AsObject();
            if (root["epic_hunt_counts"] is not JsonObject hunts)
                root["epic_hunt_counts"]=hunts=new JsonObject();
            if (hunts["17004"] is not JsonArray counts)
                hunts["17004"]=counts=new JsonArray(0,0,0);
            if (counts.Count!=3) return state;
            bool changed=false;
            for (int n=0;n<3;n++)
                if ((mask&(1<<n))!=0 && (counts[n]?.GetValue<int>()??0)<1)
                {
                    counts[n]=1;
                    changed=true;
                }
            return changed ? root.ToJsonString() : state;
        }
    }

    // Each target is the live boss of one specific normal dungeon. Only
    // persist a bit when the ordinary quest table credited that exact kill.
    private CharRow? CommitSanctuaryHunt(CharRow expected,string state,uint dungeon)
    {
        if (PostgresUp || dungeon is <Sanctuary.Normal or >400002117) return null;
        lock (_gate)
        {
            int index=(int)(dungeon-Sanctuary.Normal);
            var counts=EpicQuests.GetHuntCounts(expected with {StateJson=state},17004u);
            if (counts.Length!=3 || counts[index]!=1) return null;
            var data=AdventureData(expected.AccountId);
            int mask=data.SanctuaryKills|(1<<index);
            state=WithSanctuaryHunts(state,expected.AccountId);
            return CommitTeamAndCharacter(expected,data with {SanctuaryKills=mask},state,expected.Level);
        }
    }

    internal CharRow? MoveSanctuary(CharRow row,Sanctuary.Run run)
    {
        if (PostgresUp || row.Id!=run.Character) return null;
        var state=ChargeFatigueInState(row.StateJson,1,DateTimeOffset.UtcNow);
        if (JsonNode.Parse(state.State)?["sanctuary_entry"]?.GetValue<string>()!=run.Token.ToString("N")) return null;
        return state.State==row.StateJson ? row : CommitCharacterState(row,state.State);
    }
}

public sealed partial class GameServer
{
    private async Task PublishSanctuaryDoorsAsync(Stream stream,GameSession s)
    {
        if (s.Phase!="Town" || s.Selected is not { Level:>=100 } row || !CurrentPlayer(s)) return;
        int week=Activities.MayWeek(Sanctuary.Event,DateTimeOffset.UtcNow);
        if (week>=0) await SendAsync(stream,s,0,2167,Sanctuary.DoorStatus(row,week),"sanctuary-doors2167");
    }

    private Sanctuary.Run? SelectSanctuary(GameSession s,uint dungeon,byte difficulty,out string reason,bool retry=false)
    {
        reason="请从教团前哨基地的圣域入口进入";
        if (s.Selected is not {} row || (retry
            ? s.DungeonId!=dungeon || s.DungeonDifficulty!=difficulty || !s.FreeCardClaimed || SanctuaryRetryDenial(s)!=null
            : s.Phase!="Town" || s.Town!=Sanctuary.Town || s.Area is not (0 or 2))) return null;
        reason="请单人挑战圣域";
        if (s.PartyId!=0 && _parties.Members(s.PartyId).Count>1) return null;
        reason="圣域活动未开启";
        var schedule=Activities.Read();
        if (!schedule.MasterEnabled ||
            schedule.Events.FirstOrDefault(e=>e.Id==Sanctuary.Event) is not {} entry ||
            !ActivityControl.MayPeriod(entry,DateTimeOffset.UtcNow,out int day)) return null;
        reason="请在普通频道使用完成巴恩引导任务的100级角色进入";
        if (!SanctuaryAccess(s)) return null;
        return Sanctuary.Plan(row,dungeon,difficulty,day/7,entry.StartUtc ?? DateTimeOffset.UnixEpoch,out reason);
    }

    private async Task<bool> MoveSanctuaryAsync(Stream stream,GameSession s,SirocoQuestChain.Room target)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} player || s.SanctuaryRun is not {} run ||
            !SanctuaryOpen(run) || !run.CanMove(s,target)) return false;
        if (target.X<=run.Furthest) return true;
        var row=_store.MoveSanctuary(player,run);
        if (row==null) return false;
        run.Furthest=target.X;
        ApplyTicketRow(s,row);
        await SendAsync(stream,s,0,36,FatiguePacketFor(s),"sanctuary-fatigue36");
        return true;
    }
}
