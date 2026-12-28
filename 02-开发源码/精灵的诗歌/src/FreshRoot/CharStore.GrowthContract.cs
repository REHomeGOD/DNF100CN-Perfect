#nullable enable
using System;
using System.Collections.Generic;

namespace FreshRoot;

public sealed partial class CharStore
{
    // premiumlist_new.etc 84 and chn_490706835.stk. The bonus applies to
    // actual monster and quest EXP. It does not multiply level catch-up,
    // clear rewards, mastery transfers or fixed event-level assignments.
    private bool GrowthContractActive(CharRow row)
    {
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (PostgresUp) return PremiumExpirations(row.AccountId).GetValueOrDefault((byte)84)>now;
        lock (_gate)
            return _file.PremiumExpirations.TryGetValue(row.AccountId,out var entries) &&
                entries.GetValueOrDefault((byte)84)>now;
    }

    internal uint GrowthContractExp(CharRow row,uint basis,bool quest)
    {
        uint prior=quest ? QuestDrugExp(row,basis) : basis;
        if (basis==0 || row.Level>=100 || !GrowthContractActive(row)) return prior;
        // Both the adventure shop drug and the contract use the same base.
        return (uint)Math.Min(uint.MaxValue,(ulong)prior+(ulong)basis*20/100);
    }

    // Rates are integral percent in quest data. Keep fractional percent
    // when applying the relative 20% bonus. Upper limit stays 100%.
    private static bool WinQuestItem(int percent,bool contract,Func<int>? oldDraw,bool helper=false,int hunter=0)
    {
        if (percent<=0) return false;
        // 财宝猎人的药水只加任务栏的命中率。和成长契约都相对原概率计算，
        // 仍只抽一次，不加件数，不绕过已持有上限。
        int rate=Math.Min(10000,Math.Min(percent,100)*((contract?120:100)+hunter));
        // CN100 [quest_helper] 100 / 70 / 30. The original formula isn't
        // published. Treat 70% as the guarantee threshold and add 30 points
        // after the growth bonus. Never convert a disabled drop to a hit.
        if (helper) rate=rate>=7000 ? 10000 : rate+3000;
        if (rate==10000) return true;
        int roll=oldDraw==null ? Random.Shared.Next(10000) : oldDraw()*100;
        return roll>=0 && roll<rate;
    }
}
