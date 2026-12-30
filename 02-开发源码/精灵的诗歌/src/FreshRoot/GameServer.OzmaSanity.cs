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
        if (s.Ozma is not {Finished:false,Failed:false} run || !OzmaMember(s,run) ||
            s.Phase!="Dungeon" || s.SettlementStarted || run.Admission.Paid==0 ||
            !run.Admission.Allows(s.DungeonId) || !OzmaRun.IsOzmaDungeon(s.DungeonId)) return;
        // 首帧 proc.act 只执行一次。N30 允许动作开始前先交付本房状态。
        await SendToSessionAsync(s,0,570,RaidSymbols(run.StageSymbols()),"ozma-stage570");
        await LockKhazanAsync(s,run);
        await PublishOzmaAreaAsync(s,DateTimeOffset.UtcNow,refresh:true);
        if (run.SoloThrone && SoloRaidMember(s,run.Admission) && s.MapId!=0)
            await LoadSoloOzmaAsync(s,DateTimeOffset.UtcNow);
        run.LoadSanity(s.Selected!.Id,s.DungeonEnteredAt,DateTimeOffset.UtcNow);
        await PublishSanityAsync(run,s);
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
    }
}
