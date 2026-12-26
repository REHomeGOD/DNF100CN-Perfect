#nullable enable
using System;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    // _gate 已锁定。公会贡献、防重凭证和探险记必须共用一次 SaveFile。
    private void StageGuildContribution(FileDb next,CharRow row,DateTimeOffset now,int points,long entry=0)
    {
        if(points<=0 || !ActivitySwitches.Enabled(2520))return;
        string account=row.AccountId;
        _file.BattlePass.TryGetValue(account,out var old);
        if(old!=null && (old.AccountId!=account || old.Revision==long.MaxValue ||
            old.Level is <1 or >100 || old.Experience<0 || old.Claimed is not {Length:28} ||
            old.Daily==null || old.Weekly==null || old.Seasonal==null))return;
        var pass=old==null ? new BattlePassState {AccountId=account} : CopyPass(old);
        if(!GameServer.ApplyGuildContribution(pass,now,row.Id,entry,points))return;
        pass.Revision++;
        next.BattlePass=new(_file.BattlePass){[account]=pass};
    }
}

public sealed partial class GameServer
{
    internal static bool ApplyGuildContribution(CharStore.BattlePassState pass,DateTimeOffset now,
        int character,long entry,int points)
    {
        // 同一局的单人替代进度已随通关保存。只补实际贡献差额，包括低级主线
        // 同时符合活动推荐图的情形。不能按角色等级或地图重新猜测已记的点数。
        long day=BattlePassDay(now.ToUnixTimeSeconds());
        if(day!=BattlePassDayNow() || day<pass.Day || day<pass.LastLoginDay)return false;
        if(entry>0 && pass.LastClearCharacter==character && pass.LastClearEntry==entry)
        {
            if(pass.Day!=day)return false;
            points-=Math.Clamp(pass.LastClearGuildCredit,0,10);
        }
        if(points<=0)return false;
        BattlePassRefresh(pass);
        return pass.Day==day && pass.Daily.Any(r=>r.Id==14 && !r.Claimed && !r.Ready) &&
            BattlePassApplyFact(pass,9,points);
    }
}
