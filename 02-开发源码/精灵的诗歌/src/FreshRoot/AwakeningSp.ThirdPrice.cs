using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
namespace FreshRoot;

internal static partial class AwakeningSp
{
    internal const int ThirdPrice=100;

    // 三覺主動（100 級）第一級原為 200，黑暗武士與締造者為 150，現在每級都是 100。
    private static int OldThirdExtra(int job) => job is 9 or 10 ? 50 : 100;

    // 帳面恰為舊價合計時才退差額；已是新價或帳目對不上的不動，重複登入不會多退。
    private static long SettleThirdPrice(CharRow row,bool duel)
    {
        long spent=CharStore.GetSpSpent(row,duel);
        if(spent<=0||row.Level<100)return spent;
        byte grow=CharStore.GetGrowType(row);
        bool discount=Enabled(row);
        var floors=SkillBranches.Initial(grow,row.Level,row.Job).ToDictionary(s=>s[0],s=>s[1]);
        long now=0,full=0,extra=0;
        foreach(var (id,skill) in CharStore.GetSkillsFor(row,duel))
        {
            if(ExpertJobs.IsSkill(id))continue;
            var def=SkillBranches.Get(row.Job,id,grow);
            if(def==null||skill.Level>byte.MaxValue)return spent;
            if(def.UsesTp)continue;
            int floor=floors.GetValueOrDefault(id);
            for(int rank=floor+1;rank<=skill.Level;rank++)
            {
                now+=Cost(discount,row.Job,id,def,rank);
                full+=SkillCatalog.Cost(def,rank);
            }
            if(floor==0&&skill.Level>0&&def.RequiredLevel==100&&SkillCatalog.Cost(def,1)==ThirdPrice)
                extra+=OldThirdExtra(row.Job);
        }
        return extra>0&&(spent==now+extra||spent==full+extra)?spent-extra:spent;
    }

    internal static string SettleThirdPrice(CharRow row)
    {
        if(row.Level<100)return row.StateJson;
        long spent=SettleThirdPrice(row,false);
        bool hasDuel=CharStore.HasDuelSkills(row);
        long duel=hasDuel?SettleThirdPrice(row,true):0;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        bool changed=false;
        void Put(JsonObject to,string key,long before,long after)
        { if(before!=after){to[key]=after;changed=true;} }
        Put(root,"sp_spent",CharStore.GetSpSpent(row),spent);
        if(hasDuel)Put(root,"duel_sp_spent",CharStore.GetSpSpent(row,true),duel);
        // 另一套配點各自記等級與職業階段，沒切換過去也要一起退。
        if(root["skill_style_other"] is JsonObject other&&other["level"] is {} level&&other["grow"] is {} grow)
        {
            var page=other.DeepClone().AsObject();
            page["grow_type"]=grow.DeepClone();
            page["completed_quests"]=root["completed_quests"]?.DeepClone();
            var saved=row with{Level=level.GetValue<int>(),StateJson=page.ToJsonString()};
            Put(other,"sp_spent",CharStore.GetSpSpent(saved),SettleThirdPrice(saved,false));
        }
        return changed?root.ToJsonString():row.StateJson;
    }

    internal static string ThirdPriceSelfTest()
    {
        void Check(bool ok,string name)
        { if(!ok)throw new InvalidOperationException("third-price-selftest FAIL "+name); }
        int skills=0;
        for(int job=0;job<=15;job++)for(int branch=0;branch<=5;branch++)
        {
            byte grow=(byte)(48|branch);
            if(!SkillBranches.HasBranch(job,branch))continue;
            foreach(int id in SkillBranches.Ids(job))
            {
                var def=SkillBranches.Get(job,id,grow);
                if(def==null||def.UsesTp||def.RequiredLevel!=100||SkillCatalog.Cap(def,100)<1||SkillCatalog.Cost(def,1)==0)continue;
                Check(SkillCatalog.Cost(def,1)==ThirdPrice&&SkillCatalog.Cost(def,2)==ThirdPrice&&Reduction(job,id,1)==0,$"job{job}skill{id}");
                skills++;
                long extra=OldThirdExtra(job);
                CharRow Row(long spent)=>new(1,"selftest",0,"third-price",100,job,new JsonObject{["level"]=100,["grow_type"]=(int)grow,
                    ["completed_quests"]=new JsonArray(6413u),["skills"]=new JsonArray(new JsonArray(id,1,7)),["sp_spent"]=spent,
                    ["duel_skills"]=new JsonArray(new JsonArray(id,1,7)),["duel_sp_spent"]=spent,
                    ["skill_style_other"]=new JsonObject{["level"]=100,["grow"]=(int)grow,["job"]=job,
                        ["skills"]=new JsonArray(new JsonArray(id,1,7)),["sp_spent"]=spent}}.ToJsonString());
                var once=Row(100+extra);once=once with{StateJson=SettleThirdPrice(once)};
                var root=JsonNode.Parse(once.StateJson)!;
                Check(root["sp_spent"]!.GetValue<long>()==100&&root["duel_sp_spent"]!.GetValue<long>()==100&&
                    root["skill_style_other"]!["sp_spent"]!.GetValue<long>()==100,$"refund{job}/{id}");
                Check(SettleThirdPrice(once)==once.StateJson,$"twice{job}/{id}");
                var odd=Row(137);Check(SettleThirdPrice(odd)==odd.StateJson,$"unknown{job}/{id}");
            }
        }
        Check(skills>0,"skills");
        Check(FixedSkillLevels.SecondRank(1,85,false)==1&&FixedSkillLevels.SecondRank(1,95,false)==3&&
            FixedSkillLevels.SecondRank(1,100,false)==4&&FixedSkillLevels.SecondRank(1,100,true)==5&&
            FixedSkillLevels.SecondRank(0,100,true)==0,"second-rank");
        ModCareers.WithSupportedCareers(()=>
        {
            foreach(var (job,first,second) in new[]{(5,430,437),(14,307,313)})
            {
                Check(FixedSkillLevels.Awakening(job,21)==first&&FixedSkillLevels.Second(job,37)==second&&
                    FixedSkillLevels.Second(job,21)==0,$"career{job}");
                foreach(var (grow,level,id) in new[]{((byte)21,50,first),((byte)37,85,second),((byte)53,100,second)})
                    Check(SkillBranches.Initial(grow,level,job).Any(s=>s[0]==id&&s[1]==1),$"grant{job}/{grow}/{id}");
                Check(!SkillBranches.Initial(37,84,job).Any(s=>s[0]==second),$"early{job}");
            }
            return 0;
        });
        return $"third-price-selftest PASS skills={skills}";
    }
}
