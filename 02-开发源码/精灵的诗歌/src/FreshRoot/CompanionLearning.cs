#if CN100_SHORTCUTS
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

internal static partial class CompanionLearning
{
    // The caller supplies a fresh creation state with no premium, GM or quest bonuses.
    // Keep the stored ranks even when prerequisites use their fixed effective levels.
    internal static Dictionary<int,(int Level,int Slot)> Learn(CharRow actor)
    {
        int job = actor.Job, level = actor.Level;
        byte grow = CharStore.GetGrowType(actor);
        int branch = grow & 15, stage = grow >> 4;
        if (!Plans.TryGetValue((job,branch),out var plan)) return new();

        // These grants may predate the minimum level for purchasing a rank.
        var learned = CharStore.GetSkills(actor);
        int first = FixedSkillLevels.Awakening(job,grow);
        var retired = stage == 3 ? AwakeningRetiredSkills.For(job) : Array.Empty<int>();
        foreach (int id in retired) learned.Remove(id);
        var used = learned.Values.Select(v => v.Slot).ToHashSet();
        long sp = CharStore.AvailableSp(actor);
        int tp = CharStore.AvailableTp(actor);

        var targets = new List<(int Id,int Limit,SkillCatalog.Def Rule)>(plan.Length);
        var minimum = new Dictionary<int,int>();
        foreach (var (id,target) in plan)
        {
            if (target <= 0 || id is <= 0 or >= 512 || id == FixedSkillLevels.BasicAttack ||
                id == first || ExpertJobs.IsSkill(id) || retired.Contains(id) ||
                SkillBranches.Get(job,id,grow) is not {} def || def.Prereq.Length % 2 != 0)
                continue;
            int limit = Math.Min(target,SkillCatalog.Cap(def,level));
            if (limit <= learned.GetValueOrDefault(id).Level) continue;
            targets.Add((id,limit,def));
            for (int i = 0; i < def.Prereq.Length; i += 2)
            {
                int prior = def.Prereq[i];
                minimum[prior] = Math.Max(minimum.GetValueOrDefault(prior),def.Prereq[i+1]);
            }
        }

        bool Ready(int[] prereq)
        {
            for (int i = 0; i < prereq.Length; i += 2)
            {
                int id = prereq[i];
                if (!learned.TryGetValue(id,out var prior) ||
                    FixedSkillLevels.Rank(id,prior.Level,first,level,false) < prereq[i+1]) return false;
            }
            return true;
        }

        // MOD policy: cover legal first ranks and their prerequisites, then spend
        // the remaining points in table order. A later entry may unlock an earlier
        // one. Revisit only on actual rank growth, never invent an unlisted parent.
        void Train(bool foundations)
        {
            bool changed;
            do
            {
                changed = false;
                foreach (var (id,limit,def) in targets)
                {
                    int goal = foundations ? Math.Min(limit,minimum.GetValueOrDefault(id,1)) : limit;
                    var (rank,slot) = learned.GetValueOrDefault(id);
                    if (rank >= goal || !Ready(def.Prereq)) continue;
                    while (rank < goal)
                    {
                        int price = AwakeningSp.Cost(false,job,id,def,rank+1);
                        if (price < 0 || price > (def.UsesTp ? tp : sp)) break;
                        if (rank == 0)
                        {
                            if (SkillCatalog.FreeListSlot(used) < 0) break;
                            slot = SkillCatalog.AllocateSlot(used,def.Active);
                            used.Add(slot);
                        }
                        if (def.UsesTp) tp -= price;
                        else sp -= price;
                        learned[id] = (++rank,slot);
                        changed = true;
                    }
                }
            } while (changed);
        }
        Train(true);
        Train(false);
        return learned;
    }
}
#endif
