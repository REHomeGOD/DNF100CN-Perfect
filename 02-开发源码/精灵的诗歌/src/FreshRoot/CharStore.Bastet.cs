#nullable enable
using System;
using System.Linq;
using System.Security.Cryptography;

namespace FreshRoot;

public sealed partial class CharStore
{
    // dungeonincountinfo.etc [account dungeon incount info] 400000096 3 0 0.
    // This map is absent from [sub incount on clear dungeon]. An abandoned
    // run therefore consumes an entry. Its token cannot pay a later run.
    private sealed record BastetLedger(string Week,int Used,long Run,int Owner,bool Issued);

    private static int UsedBastetEntries(BastetLedger? ledger, DateTimeOffset now) =>
        ledger!=null && ledger.Week==DungeonCountsWeek(now) ? Math.Clamp(ledger.Used,0,3) : 0;

    internal int BastetUsed(CharRow row, DateTimeOffset now)
    {
        if(PostgresUp) return 3;
        lock(_gate) return UsedBastetEntries(AdventureData(row.AccountId).Bastet,now);
    }

    internal byte[] BastetCountPacket(CharRow row, DateTimeOffset now) =>
        [..BitConverter.GetBytes(400000096u),byte.MaxValue,(byte)(3-BastetUsed(row,now))];

    internal long EnterBastet(CharRow row, DateTimeOffset now)
    {
        if(PostgresUp || row.Level<50) return 0;
        lock(_gate)
        {
            if(!ActivitySwitches.Enabled(2514) || !_file.Characters.Contains(row) ||
               !AccountCompletedQuests(row).Contains(8709u)) return 0;
            var data=AdventureData(row.AccountId);
            int used=UsedBastetEntries(data.Bastet,now);
            if(used>=3) return 0;
            long run=checked((data.Bastet?.Run??0)+1);
            var next=new BastetLedger(DungeonCountsWeek(now),used+1,run,row.Id,false);
            SaveAdventureData(row.AccountId,data with { Bastet=next });
            return run;
        }
    }

    // independent_drop.etc:2182-2185. Final bosses or the hidden chest.
    // The caller checks the live room and kill first, then publishes the
    // drops once. Inventory credit remains solely with the C43 pickup.
    internal (uint Item,int Count)[] ClaimBastet(CharRow row,long run,uint mob)
    {
        if(PostgresUp || run<=0 || row.Level<50 ||
           mob is not (407000476 or 407000493 or 407000483 or 407000499)) return [];
        lock(_gate)
        {
            var data=AdventureData(row.AccountId);
            if(data.Bastet is not {Issued:false} ledger || ledger.Owner!=row.Id ||
               ledger.Run!=run || !_file.Characters.Any(c=>c.Id==row.Id && c.AccountId==row.AccountId)) return [];
            SaveAdventureData(row.AccountId,data with { Bastet=ledger with { Issued=true } });
            if(mob!=407000499) return [(490013621u,20)];
            uint box=RandomNumberGenerator.GetInt32(100000) switch
            {
                <15000 => 490013631u,
                <45000 => 490014383u,
                <75000 => 490013633u,
                _ => 490013634u
            };
            return [(490013621u,20),(box,1)];
        }
    }
}
