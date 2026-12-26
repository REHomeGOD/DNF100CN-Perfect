#nullable enable
using System;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class OzmaRun
{
    // 同版 ozma.etc 的三个区域共用时长。120 秒可重进，300 秒效果结束。
    // 593 和 605 可同时开启，分别计时。二阶段才有 609。
    private DateTimeOffset _elinosCleared;
    internal DateTimeOffset ElinosOpens => (_elinosCleared==default?PhaseStartedAt:_elinosCleared)
        .AddSeconds(ElinosDelaySeconds);
    internal bool IsElinosOpen(DateTimeOffset now) =>
        Admission is {Paid:EntryCostItem} && now>=ElinosOpens;

    private uint _areaDungeon;
    private DateTimeOffset _areaCleared;
    internal const int AreaReopenSeconds=120, AreaBuffSeconds=300;

    private DateTimeOffset _sanityAreaCleared;
    internal bool IsArea(uint id) => Admission is {Paid:EntryCostItem} && id is 100000593 or 100000605 or 100000609;

    private DateTimeOffset AreaStart(uint id) => id==100000593 ? _sanityAreaCleared :
        id==_areaDungeon ? _areaCleared : default;

    internal bool CanRevisitArea(uint id,DateTimeOffset now)
    {
        var start=AreaStart(id);
        return IsArea(id) && start!=default && now>=start.AddSeconds(AreaReopenSeconds);
    }

    internal bool ClearedThisVisit(uint id,DateTimeOffset entry) =>
        Cleared.Contains(id) && (!IsArea(id) || entry!=default && AreaStart(id)>=entry);

    private void StartArea(uint id,DateTimeOffset now)
    {
        if (id==100000593) { _sanityAreaCleared=now; return; }
        _areaDungeon=id;
        _areaCleared=now;
    }

    internal (uint Id,DateTimeOffset Start,bool Active,bool Locked) SanityAreaView(DateTimeOffset now)
    {
        if (_sanityAreaCleared==default || Phase!=1 || Finished || Failed || InBreak || Remaining(now)==0)
            return default;
        return (100000593u,_sanityAreaCleared,now<_sanityAreaCleared.AddSeconds(AreaBuffSeconds),
            now<_sanityAreaCleared.AddSeconds(AreaReopenSeconds));
    }

    internal (uint Id,DateTimeOffset Start,bool Active,bool Locked) AreaView(DateTimeOffset now)
    {
        if (_areaDungeon==0 || Finished || Failed || InBreak || Remaining(now)==0 ||
            (Phase==1 ? _areaDungeon!=100000605 : _areaDungeon!=100000609)) return default;
        return (_areaDungeon,_areaCleared,now<_areaCleared.AddSeconds(AreaBuffSeconds),
            now<_areaCleared.AddSeconds(AreaReopenSeconds));
    }
}

public sealed partial class GameServer
{
    private async Task PublishOzmaAreaAsync(GameSession s,DateTimeOffset now,bool refresh=false)
    {
        if (s.SpecialRunKind!=8 || s.Ozma is not {} run || !OzmaMember(s,run)) return;
        var current=run.AreaView(now);
        var prior=s.OzmaZoneView;
        var sanity=run.SanityAreaView(now);
        var priorSanity=s.OzmaSanityZoneView;
        if (current==prior && sanity==priorSanity && (!refresh || current.Id==0 && sanity.Id==0)) return;
        await SendToSessionAsync(s,0,570,RaidSymbols((205,sanity.Active?1u:0u),
            (206,current is {Id:100000605,Active:true}?1u:0u),
            (228,current is {Id:100000609,Active:true}?1u:0u)),"ozma-area570");

        async Task Countdown(uint dungeon,byte type,DateTimeOffset due) =>
            await SendToSessionAsync(s,0,583,RaidCountdown(type,dungeon,due,now),"ozma-area583");
        async Task Publish((uint Id,DateTimeOffset Start,bool Active,bool Locked) before,
            (uint Id,DateTimeOffset Start,bool Active,bool Locked) after)
        {
            if (after==before && !refresh) return;
            if (before.Id!=0 && before.Id!=after.Id) {
                if (before.Locked) await Countdown(before.Id,1,default);
                if (before.Active) await Countdown(before.Id,3,default);
            }
            if (after.Id==0) return;
            if (after.Locked || before.Locked) await Countdown(after.Id,1,
                after.Locked ? after.Start.AddSeconds(OzmaRun.AreaReopenSeconds) : default);
            if (after.Active || before.Active) await Countdown(after.Id,3,
                after.Active ? after.Start.AddSeconds(OzmaRun.AreaBuffSeconds) : default);
        }
        await Publish(prior,current);
        await Publish(priorSanity,sanity);
        s.OzmaZoneView=current;
        s.OzmaSanityZoneView=sanity;
    }
}
