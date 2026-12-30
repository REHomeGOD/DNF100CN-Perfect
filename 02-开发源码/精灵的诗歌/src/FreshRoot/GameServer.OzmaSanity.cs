#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private bool OzmaMember(GameSession s,OzmaRun run) =>
        s.SpecialRunKind==8 && s.Ozma==run && s.SpecialRunPartyId==s.PartyId && s.PartyId!=0 &&
        CurrentPlayer(s) && s.Selected is {} row && row.AccountId==s.Account &&
        run.Admission.Members.Contains((row.Id,row.AccountId));

    private async Task PublishSanityAsync(OzmaRun run,GameSession? only=null)
    {
        // 多队同时上报时按发送顺序取最新整表，避免旧快照盖掉已恢复的数值。
        await run.SanityDelivery.WaitAsync();
        try
        {
            var packet=run.SanityPacket();
            foreach (var member in run.Admission.Members)
                if (_online.TryGetValue(member.Id,out var peer) && (only==null || peer==only) &&
                    peer.Account==member.Owner && OzmaMember(peer,run))
                    await SendToSessionAsync(peer,0,2066,packet,"ozma-sanity2066");
        }
        finally { run.SanityDelivery.Release(); }
    }

    private async Task UpdateOzmaSanityAsync(GameSession s,byte[] body)
    {
        if (body.Length!=1 || s.Ozma is not {Finished:false,Failed:false,InBreak:false} run ||
            !OzmaMember(s,run) || s.Phase!="Dungeon" || s.SettlementStarted || s.PlayerDead ||
            run.Admission.Paid==0 || !run.Admission.Allows(s.DungeonId) || !OzmaRun.IsOzmaDungeon(s.DungeonId) ||
            run.Remaining(DateTimeOffset.UtcNow)==0) return;
        if (run.ReportSanity(s.Selected!.Id,s.DungeonEnteredAt,body[0]))
            await PublishSanityAsync(run);
    }

    private async Task LoadOzmaSanityAsync(GameSession s)
    {
        // 階段獎勵參與記錄：實際載入進該階段地下城才算參與，
        // 營地掛機不算。放在早退檢查前，結算中載入也記錄。
        if (s.Ozma is { } entryRun && s.Selected!=null && OzmaMember(s,entryRun))
            entryRun.NotePhaseEntry(s.Selected.Id,s.DungeonId);
        if (s.Ozma is not {Finished:false,Failed:false} run || !OzmaMember(s,run) ||
            s.Phase!="Dungeon" || s.SettlementStarted || run.Admission.Paid==0 ||
            !run.Admission.Allows(s.DungeonId) || !OzmaRun.IsOzmaDungeon(s.DungeonId)) return;
        // 首帧 proc.act 只执行一次。N30 允许动作开始前先交付本房状态。
        await SendToSessionAsync(s,0,570,RaidSymbols(run.StageSymbols()),"ozma-stage570");
        await LockKhazanAsync(s,run);
        await PublishOzmaAreaAsync(s,DateTimeOffset.UtcNow,refresh:true);
        if (run.SoloThrone && SoloRaidMember(s,run.Admission) && s.MapId!=0)
            await LoadSoloOzmaAsync(s,DateTimeOffset.UtcNow);
        // 多人二阶段載入先核對王座佔用，再把共用狀態發給本人（含608/609房）。
        if (run.MultiNormal && run.Phase==2 && !run.InBreak && s.MapId!=0)
        {
            var throneNow=DateTimeOffset.UtcNow;
            await RefreshMultiThroneAsync(run,throneNow);
            await PublishMultiThroneAsync(run,throneNow,new[]{s});
        }
        run.LoadSanity(s.Selected!.Id,s.DungeonEnteredAt,DateTimeOffset.UtcNow);
        await PublishSanityAsync(run,s);
        // 直接进二阶段图自动开始时，加载完成补发全团名单（只发一次）。
        await MaybePublishOzmaSecondPhaseAsync(s,run);
    }

    // 多队开团时，卡赞在赤红乐园祭坛通关前保持不死。解锁仍走 KhazanLoadedAsync 与祭坛通关的 30 秒。
    // 只有一支小队时无法一边打祭坛一边打卡赞，维持原来的不锁血。单人另有自己的流程。
    private async Task LockKhazanAsync(GameSession s,OzmaRun run)
    {
        if (run.SoloThrone || !KhazanBattle(s,run,DateTimeOffset.UtcNow)) return;
        int squads=run.Admission.Members
            .Select(m=>_online.TryGetValue(m.Id,out var peer) && OzmaMember(peer,run) ? peer.PartyId : 0u)
            .Where(id=>id!=0).Distinct().Count();
        if (squads<2) return;
        await SendToSessionAsync(s,0,570,RaidSymbols((59,0),(KhazanDeathless,1),(210,1)),"ozma-khazan-lock570");
    }

    // 支援图、混沌阶段的变化要让其他小队当场看到。
    private async Task PublishOzmaStageAsync(OzmaRun run)
    {
        var symbols=RaidSymbols(run.StageSymbols());
        foreach (var member in run.Admission.Members)
            if (_online.TryGetValue(member.Id,out var peer) && peer.Account==member.Owner && OzmaMember(peer,run))
                await SendToSessionAsync(peer,0,570,symbols,"ozma-stage570");
    }

    private async Task CampSanityAsync(GameSession s,bool arriving=false)
    {
        if (!arriving && s.Phase=="Dungeon") await PublishOzmaAreaAsync(s,DateTimeOffset.UtcNow);
        if (!arriving && s.Phase=="Dungeon" && s.Ozma is {SoloThrone:true} battle)
            await TickSoloOzmaAsync(s,battle,DateTimeOffset.UtcNow);
        // 多人王座計時/回復/離場結算靠心跳與載入推進，不另開背景計時器。
        if (s.Ozma is {MultiNormal:true,Phase:2} throneRun && OzmaMember(s,throneRun))
            await RefreshMultiThroneAsync(throneRun,DateTimeOffset.UtcNow);
        // 多人阶段切换靠心跳推进：休整/终局送回营地，二阶段开始补发名单。
        // arriving 是回营流程内部调用，不在这里递归触发。
        if (!arriving && s.Ozma is {} phaseRun && phaseRun.Admission.Members.Length>1 &&
            OzmaMember(s,phaseRun))
            await OzmaPhaseTransitionAsync(s,phaseRun);
        if (s.Ozma is not {Finished:false,Failed:false} run || !OzmaMember(s,run) ||
            s.Phase!="Town" || s.DungeonId!=0 || run.Admission.Paid==0) return;
        var now=DateTimeOffset.UtcNow;
        run.Tick(now);
        if (run.Failed) return;
        if (run.SoloNormal && (arriving || run.RetryReady(now) || run.SoloAltarReopened(now)))
            await UpdateSoloOzmaAsync(s,run,arriving);
        var ring=RaidBenefit(s,camp:true);
        bool boost=ring is {Set:44,Buff:1391};
        if (arriving) run.ArriveCamp(s.Selected!.Id,boost,now);
        bool changed=run.RecoverInCamp(s.Selected!.Id,now,boost,out bool used);
        if (used && ring!=null)
            _appliedRaidJewels.GetValue(run.Admission,_=>new(ring.Leader,ring.Account,ring.Set,ring.Revision));
        if (arriving || changed) await PublishSanityAsync(run);
    }


    // 阶段切换总入口。依据 ozma.etc 第18-21行：阶段时限1800/1200秒、
    // 休整300秒；第8-9行等待室98/2。单人不在这里处理。
    private async Task OzmaPhaseTransitionAsync(GameSession s,OzmaRun run)
    {
        if (run.Admission.Members.Length<=1) return;
        run.Tick(DateTimeOffset.UtcNow);
        if (run.InBreak || run.Finished || run.Failed)
            await RecallOzmaSquadsAsync(s,run);
        else if (run.Phase==2)
            await MaybePublishOzmaSecondPhaseAsync(s,run);
    }

    // 通关当时可能正持有 _partyGate（小队 C39 分派），回营要等锁释放，
    // 所以只排背景任务；去重标记保证不会重复送回。
    private void ScheduleOzmaRecall(GameSession s,OzmaRun run)
    {
        if (run.Admission.Members.Length<=1) return;
        _ = Task.Run(async () =>
        {
            try { await RecallOzmaSquadsAsync(s,run); }
            catch (Exception ex)
            { _log.Write($"DIAG ozma-recall-error raid={run.Id} {ex.GetType().Name} {ex.Message}"); }
        });
    }

    // 一阶段完成、二阶段完成或超时失败时，把仍在其他地下城的小队送回营地。
    // 普通撤退流程：不发通关奖励、不扣复活币；一阶段回营理智照营地规则
    // （ozma.etc 第45-46行 RETURN VILLAGE 10），终局理智冻结不再恢复。
    // 刚打完领主正在翻牌的小队不打断，走既有 C72/C42 通关回营。
    private async Task RecallOzmaSquadsAsync(GameSession source,OzmaRun run)
    {
        if (run.Admission.Members.Length<=1) return;
        run.Tick(DateTimeOffset.UtcNow);
        byte key=run.Finished || run.Failed ? (byte)2 : run.InBreak ? (byte)1 : (byte)0;
        if (key==0 || run.IsRecallComplete(key)) return;
        await _partyGate.WaitAsync();
        try
        {
            run.Tick(DateTimeOffset.UtcNow);
            key=run.Finished || run.Failed ? (byte)2 : run.InBreak ? (byte)1 : (byte)0;
            if (key==0 || run.IsRecallComplete(key)) return;
            bool complete=true;
            var squads=run.Admission.Members
                .Select(m=>_online.TryGetValue(m.Id,out var peer) && peer.Account==m.Owner &&
                    OzmaMember(peer,run) ? peer : null)
                .OfType<GameSession>().GroupBy(p=>p.PartyId).ToArray();
            foreach (var squad in squads)
            {
                var party=SpecialMembers(squad.First());
                if (party.Length==0 || party.Length!=squad.First().SpecialRunMembers)
                {
                    complete=false;
                    _log.Write($"DIAG ozma-recall-wait party={squad.Key} members={party.Length}/{squad.First().SpecialRunMembers}");
                    continue;
                }
                if (party.All(p=>p.Phase=="Town") ||
                    party.Any(p=>p.SettlementStarted || p.SettlementPublished))
                {
                    run.MarkRecalled(squad.Key,key);
                    continue;
                }
                var inDungeon=party.Where(p=>p.Phase=="Dungeon").ToArray();
                if (inDungeon.Length==0) { run.MarkRecalled(squad.Key,key); continue; }
                if (!run.TryBeginRecall(squad.Key,key)) { complete=false; continue; }
                bool done=false;
                try
                {
                    string text=key==1 ? "一阶段已完成，返回营地休整。" :
                        run.Finished ? "攻坚已完成，返回营地。" : "攻坚时间已结束，返回营地。";
                    foreach (var member in inDungeon)
                    {
                        try { await ActivityFeedbackAsync(member.Stream!,member,text); }
                        catch (Exception ex)
                        { _log.Write($"DIAG ozma-recall-notice-error char={member.Selected?.Id} {ex.GetType().Name}"); }
                    }
                    if (inDungeon.Length==party.Length &&
                        inDungeon.All(p=>p.DungeonId==inDungeon[0].DungeonId))
                    {
                        await RetreatSpecialPartyLockedAsync(party[0].Stream!,party[0],
                            "ozma-phase-recall",[1,2,1]);
                    }
                    else
                    {
                        // 有人已回营（断线归队）或小队不在同一张图：只送还在
                        // 副本里的人，逐人走 C42 回城，一人断线不影响其他人。
                        foreach (var member in inDungeon)
                        {
                            try
                            {
                                LeaveClassicRaidMap(member);
                                member.KnownTownActors.Clear();
                                await SpecialDispatchAsync(member,"ozma-phase-recall",42,Array.Empty<byte>());
                                member.DungeonId=0; member.MapId=0; member.AutoCardDue=default;
                                member.PlayerDead=false;
                                member.SettlementStarted=member.SettlementPublished=false;
                                await CampSanityAsync(member,arriving:true);
                                await SendSpecialRunningAsync(member.Stream!,member);
                                await SendDungeonCountsAsync(member.Stream!,member);
                            }
                            catch (Exception ex)
                            { _log.Write($"DIAG ozma-recall-member-error char={member.Selected?.Id} {ex.GetType().Name} {ex.Message}"); }
                        }
                        if (party[0].Anton!=null) await BroadcastRaidProgressAsync(party[0]);
                    }
                    done=party.All(p=>p.Phase=="Town");
                    _log.Write($"DIAG ozma-recall party={squad.Key} key={key} members={party.Length} done={done}");
                }
                catch (Exception ex)
                {
                    _log.Write($"DIAG ozma-recall-squad-error party={squad.Key} {ex.GetType().Name} {ex.Message}");
                }
                finally { run.EndRecall(squad.Key,key,done); if (!done) complete=false; }
            }
            if (complete) run.MarkRecallComplete(key);
        }
        finally { _partyGate.Release(); }
    }

    // 二阶段开始后全团补发名单。通关次数由 SeatFor 按阶段归零，
    // 理智先回满再组包。只发一次，重复触发靠标记挡住。
    private async Task MaybePublishOzmaSecondPhaseAsync(GameSession source,OzmaRun run)
    {
        if (run.Admission.Members.Length<=1 || run.Phase!=2 || run.InBreak ||
            run.Finished || run.Failed || run.SecondPhasePublished) return;
        var members=run.Admission.Members
            .Select(m=>_online.TryGetValue(m.Id,out var peer) && peer.Account==m.Owner &&
                OzmaMember(peer,run) ? peer : null)
            .OfType<GameSession>().ToArray();
        var raid=source.Anton ?? members.FirstOrDefault(p=>p.Anton!=null)?.Anton;
        if (raid==null || members.Length==0) return;
        if (!run.TryClaimSecondPhasePublish()) return;
        var now=DateTimeOffset.UtcNow;
        run.SyncSecondPhaseSanity(now);
        raid.State=AntonState.Fighting;
        raid.Phase=1;
        raid.SeatInfo=run.SeatFor;
        var leader=members.FirstOrDefault(p=>p.Selected!.Id==raid.CharacterId) ?? members[0];
        var roster=AntonPackets.Modify(raid,leader.Selected!,3,RaidRoster(leader,raid));
        foreach (var member in members)
        {
            await SendToSessionAsync(member,0,578,roster,"ozma-second-roster578");
            await SendToSessionAsync(member,0,574,AntonPackets.State(raid),"ozma-second-state574");
            await PublishRaidBoardAsync(member,now);
        }
        await PublishSanityAsync(run);
        _log.Write($"DIAG ozma-second-phase raid={run.Id} members={members.Length}");
    }

    // 引导、小队的支援首领位于中途房。原表 ON KILL BOSS 在击杀当时生效，
    // 不等卡赞或奥兹玛结算，也不把支援首领算作整张地下城通关。
    private async Task OzmaGuideRecoveryKillAsync(GameSession s,uint actor)
    {
        if (s.Ozma is not {Finished:false,Failed:false,InBreak:false} run ||
            run.Admission.Paid!=490021190 || !OzmaMember(s,run) || !SoloScriptRoom(s,run.Admission) ||
            actor>ushort.MaxValue || !s.KilledByMap.TryGetValue(s.MapId,out var dead) || !dead.Contains(actor) ||
            !Packets.TryGetRoomMonster(s.MapId,(ushort)actor,out var code,out _,out _)) return;
        bool expand=(run.Phase,s.DungeonId,s.MapId,code) is
            (1,400001551 or 400001556,400004344,109012551) or
            (1,400001553 or 400001558,400004358,109012559) or
            (1,100000593,100002219,109012551) or (1,100000605,100002893,109012559);
        bool heal=(run.Phase,s.DungeonId,s.MapId,code) is
            (2,400001555 or 400001560,400004367,109012570);
        var now=DateTimeOffset.UtcNow;
        if ((expand || heal) && run.Remaining(now)>0 && run.SanitySupport(expand,heal,now))
            await PublishSanityAsync(run);
    }

    private async Task OzmaRecoveryClearAsync(GameSession s,OzmaRun run,DateTimeOffset now)
    {
        // 普通团按实际通关地图计时。引导和小队已在真实击杀时处理，只同步阶段。
        bool expand=run.Admission.Paid==OzmaRun.EntryCostItem && s.DungeonId==100000593;
        bool heal=run.Admission.Paid==OzmaRun.EntryCostItem && s.DungeonId==100000609;
        if (run.SanitySupport(expand,heal,now) || run.Phase==2) await PublishSanityAsync(run);
        if (run.MultiNormal && run.Phase==2 && OzmaRun.IsPhase2(s.DungeonId))
        {
            // 608通关240=1/242=0、王座通关238=1，推給王座內的人。
            // 依据 ozma.etc 第2206-2219、2276-2326行。
            if (OzmaRun.Phase2Throne.Contains(s.DungeonId)) run.MarkMultiThroneDie();
            await RefreshMultiThroneAsync(run,now);
            var targets=OzmaOnlineMembers(run).Where(InMultiThroneRoom).ToArray();
            await PublishMultiThroneAsync(run,now,targets);
            if (s.DungeonId==100000608)
                foreach (var target in targets)
                    await ActivityFeedbackAsync(target.Stream!,target,"艾罗雷诺已通关，奥兹玛不死状态解除。");
        }
    }
}
