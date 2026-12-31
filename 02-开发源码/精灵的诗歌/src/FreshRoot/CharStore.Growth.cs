using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    private static Dictionary<int,(int Level,int Slot)> StartingSkills(int job, byte grow, int level) =>
        SkillBranches.Initial(grow,level,job).ToDictionary(r => r[0], r => (r[1],r[2]));

    private static Dictionary<int,(int Level,int Slot)> StoredSkills(JsonElement root,string key="skills")
    {
        var result = new Dictionary<int,(int Level,int Slot)>();
        if (!root.TryGetProperty(key,out var entries) || entries.ValueKind != JsonValueKind.Array)
            return result;
        foreach (var e in entries.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Array || e.GetArrayLength() != 3 ||
                e[0].ValueKind != JsonValueKind.Number || !e[0].TryGetInt32(out int id) || id <= 0 ||
                e[1].ValueKind != JsonValueKind.Number || !e[1].TryGetInt32(out int rank) || rank < 0 ||
                e[2].ValueKind != JsonValueKind.Number || !e[2].TryGetInt32(out int slot) || slot < 0) continue;
            result[id] = (rank,slot);
        }
        return result;
    }

    internal static void WriteSkills(JsonObject root, IReadOnlyDictionary<int,(int Level,int Slot)> skills, long spent,
        string key="skills", string spentKey="sp_spent")
    {
        var rows = new JsonArray();
        foreach (var (id,skill) in skills.OrderBy(k => k.Key))
            rows.Add(new JsonArray(id,skill.Level,skill.Slot));
        root[key] = rows;
        root[spentKey] = Math.Max(0L,spent);
    }

    // 卷軸折扣開啟後，二覺主動由系統自動加滿（見 AwakeningSp.AutoRanks），
    // 不花 SP、客戶端也拒絕手動變更。只升不降，保留原快捷欄位置；
    // 契約 +5 的顯示等級由 DisplaySkills 處理，存檔只存基礎上限。
    internal static void ApplyAutomaticAwakening(Dictionary<int,(int Level,int Slot)> skills,int job,byte grow,int level)
    {
        foreach(var (id,rank) in AwakeningSp.AutoRanks(job,grow,level))
        {
            if(skills.TryGetValue(id,out var old)&&old.Level>=rank)continue;
            var def=SkillBranches.Get(job,id,grow);if(def==null)continue;
            int slot;
            try{slot=skills.TryGetValue(id,out old)?old.Slot:
                SkillCatalog.AllocateSlot(skills.Values.Select(s=>s.Slot).ToHashSet(),def.Active);}
            catch(System.IO.InvalidDataException){continue;}
            skills[id]=(rank,slot);
        }
    }

    // 刷圖與 PK 兩套配點同步自動加滿；PK 套未初始化時不憑空建立，
    // 首次進決鬥複製刷圖套即帶入。已花 SP 的退還由呼叫端先 Reprice。
    internal static void ApplyAutomaticAwakening(JsonObject root,int job,byte grow,int level)
    {
        foreach(var (key,spentKey) in new[]{("skills","sp_spent"),("duel_skills","duel_sp_spent")})
        {
            if(root[key] is not JsonArray)continue;
            using var doc=JsonDocument.Parse(root.ToJsonString());
            var skills=StoredSkills(doc.RootElement,key);
            var before=new Dictionary<int,(int Level,int Slot)>(skills);
            ApplyAutomaticAwakening(skills,job,grow,level);
            if(skills.Count==before.Count&&skills.All(p=>before.TryGetValue(p.Key,out var v)&&v==p.Value))continue;
            WriteSkills(root,skills,root[spentKey]?.GetValue<long>()??0,key,spentKey);
        }
    }

    // PK 配點與刷圖配點分離(110cn DuelSkills): duel_skills 缺失是遷移標記,
    // 首次進決鬥頻道以當前刷圖配點複製初始化, 之後兩套獨立保存。
    internal static bool HasDuelSkills(CharRow row)
    {
        var doc=ReadState(row.StateJson);
        return doc.RootElement.TryGetProperty("duel_skills",out var e) && e.ValueKind==JsonValueKind.Array;
    }

    internal static Dictionary<int,(int Level,int Slot)> GetDuelSkills(CharRow row)
    {
        var doc=ReadState(row.StateJson);
        var skills=StoredSkills(doc.RootElement,"duel_skills");
        return skills.Count!=0 ? skills : GetSkills(row);
    }

    internal static Dictionary<int,(int Level,int Slot)> GetSkillsFor(CharRow row,bool duel)=>
        duel ? GetDuelSkills(row) : GetSkills(row);

    internal CharRow InitializeDuelSkills(CharRow row)
    {
        if (HasDuelSkills(row)) return row;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        WriteSkills(root,GetSkills(row),GetSpSpent(row),"duel_skills","duel_sp_spent");
        return CommitCharacterState(row,root.ToJsonString()) ?? row;
    }

    // A branch may give a free rank at level 5, 10 or 15 even if the player
    // chose that branch at creation. A single EXP award may span all three.
    private static void GrantGrowthSkills(JsonObject root, int job, byte before, int oldLevel, byte grow, int level)
    {
        GrantGrowthSkillsFor(root,job,before,oldLevel,grow,level,"skills","sp_spent");
        // PK 套已初始化時贈技同步到兩套, 否則轉職/覺醒後 PK 套缺技能。
        if (root["duel_skills"] is JsonArray)
            GrantGrowthSkillsFor(root,job,before,oldLevel,grow,level,"duel_skills","duel_sp_spent");
    }

    private static void GrantGrowthSkillsFor(JsonObject root, int job, byte before, int oldLevel, byte grow, int level,
        string key, string spentKey)
    {
        if (!SkillBranches.HasBranch(job,grow & 15)) return;
        using var doc = JsonDocument.Parse(root.ToJsonString());
        var skills = StoredSkills(doc.RootElement,key);
        long spent = root[spentKey]?.GetValue<long>() ?? 0;
        bool discount = root["completed_quests"] is JsonArray quests &&
            quests.Any(q => q?.GetValue<uint>() is 6413 or EnlightenmentQuest);
        if (skills.Count == 0)
        {
            var starting=StartingSkills(job,grow,level);
            if(discount)ApplyAutomaticAwakening(starting,job,grow,level);
            WriteSkills(root,starting,spent,key,spentKey);
            return;
        }

        // Already paid for a rank which the new branch now grants for free?
        // Refund just the overlap. Higher ranks and the previous slot survive.
        var previous = StartingSkills(job,before,oldLevel);
        var floors = StartingSkills(job,grow,level);
        if (before == 0 && grow is > 0 and < 16)
            spent = ApplyBranchLimits(job,grow,level,skills,previous,floors,spent,discount,false);
        foreach (var (id,floor) in floors)
        {
            if (!skills.TryGetValue(id,out var known)) continue;
            int start = previous.GetValueOrDefault(id).Level;
            int end = Math.Min(known.Level,floor.Level);
            if (start >= end || SkillBranches.Get(job,id,before) is not { UsesTp:false } def) continue;
            for (int rank=start+1;rank<=end;rank++) spent-=AwakeningSp.Cost(discount,job,id,def,rank);
        }
        SkillBranches.Grant(skills,grow,level,job);
        if(discount)ApplyAutomaticAwakening(skills,job,grow,level);
        WriteSkills(root,skills,spent,key,spentKey);
    }

    // explain_43: over-level ranks are returned on the login after contract
    // expiration. Do not treat an absent contract record as an expired one.
    internal CharRow ReconcileGrowthAtSelection(CharRow row)
    {
        byte grow = GetGrowType(row);
        if (!SkillBranches.HasBranch(row.Job,grow & 15)) return row;
        string settled = AwakeningSp.SettleThirdPrice(row with { StateJson = AwakeningSp.SettleCareerPassives(row) });
        if (settled != row.StateJson) row = CommitCharacterState(row,settled) ?? row;
        using var doc = JsonDocument.Parse(row.StateJson);
        var previous = StoredSkills(doc.RootElement);
        var floors = StartingSkills(row.Job,grow,row.Level);
        var skills = previous.Count == 0
            ? new Dictionary<int,(int Level,int Slot)>(floors)
            : new Dictionary<int,(int Level,int Slot)>(previous);
        SkillBranches.Grant(skills,grow,row.Level,row.Job);
        bool discount = AwakeningSp.Enabled(row);
        long spent = discount ? AwakeningSp.Reprice(row) : GetSpSpent(row);
        if ((grow & 15) != 0)
            spent = ApplyBranchLimits(row.Job,grow,row.Level,skills,StartingSkills(row.Job,0,row.Level),
                floors,spent,discount,true);
        long expires = PremiumExpirations(row.AccountId).GetValueOrDefault((byte)27);
        if (expires > 0 && expires <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
        {
            var contracted = new Dictionary<int,(int Level,int Slot)>(skills);
            var trimmed = new HashSet<int>();
            int awakening = FixedSkillLevels.Awakening(row.Job,grow);
            if (awakening > 0 && contracted.ContainsKey(awakening)) trimmed.Add(awakening);
            void Trim(int id, SkillCatalog.Def def, int target)
            {
                var current = skills[id];
                if (target >= current.Level) return;
                if (!def.UsesTp)
                    for (int r=target+1;r<=current.Level;r++) spent -= AwakeningSp.Cost(discount,row.Job,id,def,r);
                if (target == 0) skills.Remove(id);
                else skills[id] = (target,current.Slot);
                trimmed.Add(id);
            }
            foreach (var (id,value) in contracted)
            {
                if (id == FixedSkillLevels.BasicAttack || id == awakening || ExpertJobs.IsSkill(id)) continue;
                var def = SkillBranches.Get(row.Job,id,grow);
                if (def == null || value.Level > SkillCatalog.Cap(def,row.Level+5)) continue;
                Trim(id,def,Math.Max(floors.GetValueOrDefault(id).Level,SkillCatalog.Cap(def,row.Level)));
            }
            // Limit cascading refunds to prerequisites lost in this operation.
            int count;
            do
            {
                count = trimmed.Count;
                if (count == 0) break;
                foreach (var id in skills.Keys.ToArray())
                {
                    if (id == FixedSkillLevels.BasicAttack || id == awakening || ExpertJobs.IsSkill(id)) continue;
                    var def = SkillBranches.Get(row.Job,id,grow);
                    if (def == null) continue;
                    for (int i=0;i+1<def.Prereq.Length;i+=2)
                    {
                        int pre = def.Prereq[i], rank = def.Prereq[i+1];
                        if (!trimmed.Contains(pre) ||
                            FixedSkillLevels.Rank(pre,skills.GetValueOrDefault(pre).Level,awakening,row.Level,false) >= rank ||
                            FixedSkillLevels.Rank(pre,contracted.GetValueOrDefault(pre).Level,awakening,row.Level,true) < rank) continue;
                        Trim(id,def,floors.GetValueOrDefault(id).Level);
                        break;
                    }
                }
            } while (count != trimmed.Count);
        }

        // Older clients marked removal from a shortcut with 255. It is a
        // command marker, not a common storage position for multiple skills.
        var slots = skills.Values.Select(v=>v.Slot).ToHashSet();
        foreach (var (id,v) in skills.Where(p=>p.Value.Slot==255).OrderBy(p=>p.Key).ToArray())
        {
            int next = SkillCatalog.FreeListSlot(slots);
            if (next < 0) break;
            skills[id] = (v.Level,next);
            slots.Add(next);
        }
        // 已拿卷軸/已三覺的存量角色在此追溯自動加滿；先 Reprice 退還
        // 已花 SP 再補免費等級，順序不可換，否則帳目對不上退不到。
        if(discount)ApplyAutomaticAwakening(skills,row.Job,grow,row.Level);
        bool sameSkills = spent == GetSpSpent(row) && skills.Count == previous.Count &&
            skills.All(p=>previous.TryGetValue(p.Key,out var v) && v==p.Value);
        // PK 套同步：補贈技、退折扣、自動加滿。未初始化不建立，
        // 首次進決鬥複製已修好的刷圖套。
        Dictionary<int,(int Level,int Slot)> duelSkills=null;
        long duelSpent=0;bool duelChanged=false;
        if(HasDuelSkills(row))
        {
            var duelPrevious=StoredSkills(doc.RootElement,"duel_skills");
            duelSkills=new Dictionary<int,(int Level,int Slot)>(duelPrevious);
            SkillBranches.Grant(duelSkills,grow,row.Level,row.Job);
            duelSpent=discount?AwakeningSp.Reprice(row,true):GetSpSpent(row,true);
            if(discount)ApplyAutomaticAwakening(duelSkills,row.Job,grow,row.Level);
            duelChanged=duelSpent!=GetSpSpent(row,true)||duelSkills.Count!=duelPrevious.Count||
                duelSkills.Any(p=>!duelPrevious.TryGetValue(p.Key,out var v)||v!=p.Value);
        }
        if(sameSkills&&!duelChanged&&!doc.RootElement.TryGetProperty("expert_job",out _))return row;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        bool expertChanged=doc.RootElement.TryGetProperty("expert_job",out _)&&
            ExpertJobs.RefreshRank(root,row.Level);
        if(sameSkills&&!duelChanged&&!expertChanged)return row;
        if(!sameSkills&&skills.Count<=byte.MaxValue)WriteSkills(root,skills,Math.Max(0,spent));
        if(duelChanged&&duelSkills.Count<=byte.MaxValue)
            WriteSkills(root,duelSkills,Math.Max(0,duelSpent),"duel_skills","duel_sp_spent");
        return CommitCharacterState(row,root.ToJsonString()) ?? row;
    }
}
