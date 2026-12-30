using System;
using System.Collections.Generic;

namespace FreshRoot;

// Keep the purchased/granted rank in storage. [fixed level skill] produces
// the current effective rank without making temporary contract levels permanent.
internal static partial class FixedSkillLevels
{
    internal const int BasicAttack = 174;

    internal static int Awakening(int job, byte grow)
    {
        int branch = grow & 15;
        return (grow >> 4) is >= 1 and <= 3 && job >= 0 && job < FirstAwakening.Length &&
            branch < FirstAwakening[job].Length ? FirstAwakening[job][branch] : 0;
    }

    internal static int Second(int job, byte grow) =>
        (grow & 15)==5 && (grow >> 4) is 2 or 3 && ModCareers.Available(job,5)
            ? job switch { 5=>437,14=>313,_=>0 } : 0;

    // 兩個新職業的二覺在 85 級固定習得，之後每 5 級加一，契約再算 5 級。
    internal static int SecondRank(int learned, int level, bool contract) =>
        learned <= 0 || level < 85 ? learned : 1 + (Math.Min(level,100) + (contract ? 5 : 0) - 85)/5;

    internal static int Rank(int skill, int learned, int awakening, int level, bool contract)
    {
        if (learned <= 0) return 0;
        level = Math.Clamp(level,1,100);
        if (skill == BasicAttack) return level;
        if (awakening == 0 || skill != awakening || level < 50) return learned;
        return 1 + (level + (contract ? 5 : 0) - 50)/5;
    }
}

public sealed partial class CharStore
{
    internal Dictionary<int,(int Level,int Slot)> DisplaySkills(CharRow row,bool duel=false)
    {
        var skills = GetSkillsFor(row,duel);
        byte grow=GetGrowType(row);
        int awakening = FixedSkillLevels.Awakening(row.Job,grow);
        bool contract = PremiumExpirations(row.AccountId).GetValueOrDefault((byte)27) >
            DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (skills.TryGetValue(FixedSkillLevels.BasicAttack,out var basic))
            skills[FixedSkillLevels.BasicAttack] =
                (FixedSkillLevels.Rank(FixedSkillLevels.BasicAttack,basic.Level,awakening,row.Level,false),basic.Slot);
        if (awakening > 0 && skills.TryGetValue(awakening,out var first))
            skills[awakening] = (FixedSkillLevels.Rank(awakening,first.Level,awakening,row.Level,contract),first.Slot);
        int second = FixedSkillLevels.Second(row.Job,grow);
        if (second > 0 && skills.TryGetValue(second,out var fixedRank))
            skills[second] = (FixedSkillLevels.SecondRank(fixedRank.Level,row.Level,contract),fixedRank.Slot);
        // 二覺主動存檔只存基礎上限，契約 +5 的那一級比照一覺固定等級
        // 只在下發時抬升，契約到期自動回復，不動存檔與 SP。
        if (contract && AwakeningSp.Enabled(row))
            foreach(var (id,rank) in AwakeningSp.AutoRanks(row.Job,grow,row.Level,true))
                if(skills.TryGetValue(id,out var auto)&&auto.Level<rank)
                    skills[id]=(rank,auto.Slot);
        return skills;
    }
}
