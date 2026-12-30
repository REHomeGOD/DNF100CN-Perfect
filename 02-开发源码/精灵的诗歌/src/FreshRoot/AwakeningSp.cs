using System;
using System.Linq;
using System.Collections.Generic;
namespace FreshRoot;

internal static partial class AwakeningSp
{
    // The new scroll quest explicitly cascades 6413. Neither level nor
    // awakening stage alone is proof of the skill discount.
    internal static bool Enabled(CharRow row) =>
        CharStore.GetCompletedQuests(row).Any(id => id is 6413 or CharStore.EnlightenmentQuest);

    internal static int Cost(bool enabled, int job, int id, SkillCatalog.Def def, int rank)
    {
        int price = SkillCatalog.Cost(def,rank);
        return enabled && !def.UsesTp ? Math.Max(0,price - Reduction(job,id,rank)) : price;
    }

    // 二覺主動的 [sp discount quest] 全額抵銷每一級 SP 後，客戶端把技能
    // 鎖成「该技能无法变更」，不再接受手動加點；原版由服務端直接供給
    // 當前等級上限的免費等級（110cn LocalAutomaticAwakening 同規則）。
    // 只認原本要花 SP 且折扣後每級皆為 0 的技能：一覺固定等級（原價 0）
    // 與部分折扣的被動不在此列。分支上限由 SkillBranches.Get 的覺醒
    // 上限表把關，外分支上限為 0。每個真分支恰有一個此類技能。
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int,byte,int,bool),Dictionary<int,int>> AutoCache=new();
    internal static Dictionary<int,int> AutoRanks(int job, byte grow, int level, bool contract=false) =>
        AutoCache.GetOrAdd((job,grow,level,contract),key =>
        {
            var result=new Dictionary<int,int>();
            if((key.Item2>>4)<2)return result;
            int effective=key.Item3+(key.Item4?5:0);
            foreach(int id in SkillBranches.Ids(key.Item1))
            {
                var def=SkillBranches.Get(key.Item1,id,key.Item2);
                if(def==null||def.UsesTp)continue;
                int cap=SkillCatalog.Cap(def,effective);
                if(cap<=0)continue;
                bool full=true;
                for(int rank=1;rank<=cap;rank++)
                    if(SkillCatalog.Cost(def,rank)<=0||Cost(true,key.Item1,id,def,rank)!=0){full=false;break;}
                if(full)result[id]=cap;
            }
            return result;
        });

    // Reprice only when the recorded balance matches all paid ranks at full
    // price. A discounted, partial or unrecognized ledger cannot be credited twice.
    internal static long Reprice(CharRow row,bool duel=false)
    {
        long spent = CharStore.GetSpSpent(row,duel);
        if (spent == 0) return 0;
        byte grow = CharStore.GetGrowType(row);
        var floors = SkillBranches.Initial(grow,row.Level,row.Job).ToDictionary(s=>s[0],s=>s[1]);
        long full = 0, reduced = 0;
        foreach (var (id,skill) in CharStore.GetSkillsFor(row,duel))
        {
            if (ExpertJobs.IsSkill(id)) continue;
            var def = SkillBranches.Get(row.Job,id,grow);
            if (def == null || skill.Level > byte.MaxValue) return spent;
            if (def.UsesTp) continue;
            for (int rank = floors.GetValueOrDefault(id)+1; rank<=skill.Level; rank++)
            {
                full += SkillCatalog.Cost(def,rank);
                reduced += Cost(true,row.Job,id,def,rank);
            }
        }
        return full == spent ? reduced : spent;
    }

    // 完成卷軸任務前客戶端照原價扣二覺主動。伺服器把同額點數補進上限，
    // 帳目仍記原價：降級時花費與補點一起減少，完成任務後由 Reprice 退還並停止補點。
    internal static long Credit(CharRow row,IReadOnlyDictionary<int,(int Level,int Slot)> skills)
    {
        byte grow=CharStore.GetGrowType(row);
        if((grow>>4)<2||Enabled(row))return 0;
        long credit=0;
        foreach(var (id,cap) in AutoRanks(row.Job,grow,100,true))
            if(skills.TryGetValue(id,out var known)&&SkillBranches.Get(row.Job,id,grow) is {} def)
                for(int rank=1;rank<=Math.Min(cap,known.Level);rank++)credit+=SkillCatalog.Cost(def,rank);
        return credit;
    }

    // 刷圖與 PK 兩頁各自記帳。折扣開啟時要在自動加滿前一起退，
    // 加滿後帳目對不上原價，之後登入也無法再補退。
    internal static void RepricePages(System.Text.Json.Nodes.JsonObject root,CharRow row)
    {
        root["sp_spent"]=Reprice(row);
        if(CharStore.HasDuelSkills(row))root["duel_sp_spent"]=Reprice(row,true);
    }

    // 全職業審計斷言：63 個真分支各恰有一個全額折扣二覺主動，
    // Lv100 自動 Lv4、契約顯示 Lv5；一覺階段與 Lv85 前不自動給。
    internal static string SelfTest()
    {
        void Check(bool ok,string name)
        { if(!ok)throw new InvalidOperationException("awakening-selftest FAIL "+name); }
        int branches=0;
        for(int job=0;job<=15;job++)for(int branch=0;branch<=5;branch++)
        {
            foreach(int stage in new[]{2,3})
            {
                var auto=AutoRanks(job,(byte)((stage<<4)|branch),100);
                Check(auto.Count<=1,$"job{job}br{branch}stage{stage}count");
                if(auto.Count==1)
                {
                    Check(auto.Values.Single()==4,$"job{job}br{branch}rank");
                    Check(AutoRanks(job,(byte)((stage<<4)|branch),100,true)
                        .Values.Single()==5,$"job{job}br{branch}contract");
                    if(stage==2)branches++;
                }
            }
            Check(AutoRanks(job,(byte)(16|branch),100).Count==0,$"job{job}br{branch}stage1");
            Check(AutoRanks(job,(byte)(32|branch),84).Count==0,$"job{job}br{branch}lv84");
        }
        Check(branches==63,"branches="+branches);
        Check(AutoRanks(0,33,100).TryGetValue(245,out int sword)&&sword==4,"swordman245");
        Check(AutoRanks(0,34,100).ContainsKey(242)&&!AutoRanks(0,34,100).ContainsKey(245),"foreign");
        Check(AutoRanks(0,33,85)[245]==1,"lv85rank1");
        var skills=new Dictionary<int,(int Level,int Slot)>{{245,(2,7)}};
        CharStore.ApplyAutomaticAwakening(skills,0,33,100);
        Check(skills[245]==(4,7),"raise-preserve-slot");
        skills[245]=(5,7);
        CharStore.ApplyAutomaticAwakening(skills,0,33,100);
        Check(skills[245]==(5,7),"never-lower");
        var empty=new Dictionary<int,(int Level,int Slot)>();
        CharStore.ApplyAutomaticAwakening(empty,0,33,100);
        Check(empty[245].Level==4&&empty[245].Slot<14,"grant-missing");
        string state="{\"grow_type\":33,\"completed_quests\":[6413],"
            +"\"skills\":[[245,2,7]],\"sp_spent\":300,"
            +"\"duel_skills\":[[245,2,7]],\"duel_sp_spent\":300}";
        var row=new CharRow(1,"selftest",0,"awakening-selftest",100,0,state);
        Check(Enabled(row)&&Reprice(row)==0&&Reprice(row,true)==0,"reprice-both-pages");
        CharRow Paid(int rank,long used,string quests="") => new(1,"selftest",0,"awakening-selftest",95,0,
            $"{{\"grow_type\":33,\"level\":95,\"completed_quests\":[{quests}],\"skills\":[[245,{rank},7]],\"sp_spent\":{used},"
            +$"\"duel_skills\":[[245,1,7]],\"duel_sp_spent\":200}}");
        long total=CharStore.PanelSp(null,95);
        Check(CharStore.AvailableSp(Paid(3,400))==total&&CharStore.AvailableSp(Paid(0,0))==total,"credit-refunds-awakening");
        Check(CharStore.AvailableSp(Paid(3,400),true)==total,"credit-duel-page");
        Check(CharStore.AvailableSp(Paid(3,total+400))==0&&CharStore.AvailableSp(Paid(1,total+200))==0,"credit-lowering-neutral");
        Check(CharStore.SpLimit(Paid(3,0,"6413"))==total,"credit-stops-after-scroll");
        Check(Credit(Paid(3,400) with {StateJson="{\"grow_type\":17,\"skills\":[[245,3,7]]}"},skills)==0,"credit-needs-stage2");
        Check(Credit(Paid(3,400),new Dictionary<int,(int Level,int Slot)>{{242,(4,1)}})==0,"credit-own-branch-only");
        var ticket=new CharRow(1,"selftest",0,"awakening-selftest",100,0,"{\"grow_type\":33,\"completed_quests\":[],"
            +"\"skills\":[[245,3,7]],\"sp_spent\":400,\"duel_skills\":[[245,3,7]],\"duel_sp_spent\":400}");
        var pages=System.Text.Json.Nodes.JsonNode.Parse(ticket.StateJson)!.AsObject();
        RepricePages(pages,ticket);
        Check(!Enabled(ticket)&&pages["sp_spent"]!.GetValue<long>()==0&&pages["duel_sp_spent"]!.GetValue<long>()==0,"ticket-reprice-both-pages");
        return $"awakening-selftest PASS branches={branches} swordman245=4 contract=5";
    }
}
