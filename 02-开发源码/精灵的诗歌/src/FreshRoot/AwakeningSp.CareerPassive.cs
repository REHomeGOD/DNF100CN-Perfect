using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
namespace FreshRoot;

internal static partial class AwakeningSp
{
    // 协战师、女蓝拳的 48／75 级被动原先直接写卷轴折扣后的 30／45，
    // 现在与其他职业一样卷轴前 45／80，完成卷轴任务后减 15／35。
    private static (int First,int Second) CareerPassives(int job,byte grow) => (job,grow&15) switch
    {
        (5,5) => (429,434),
        (14,5) => (306,310),
        _ => default
    };

    // 帐面恰为旧价合计时补记差额；已是新价、已完成卷轴或对不上的不动。
    // 补记后超过可用点数的，从 75 级被动起降级，直到不再超支。
    private static bool SettleCareerPassives(CharRow row,JsonObject to,string skillKey,string spentKey,bool duel)
    {
        byte grow=CharStore.GetGrowType(row);
        var (first,second)=CareerPassives(row.Job,grow);
        if(first==0||Enabled(row))return false;
        var known=new Dictionary<int,(int Level,int Slot)>(CharStore.GetSkillsFor(row,duel));
        var floors=SkillBranches.Initial(grow,row.Level,row.Job).ToDictionary(s=>s[0],s=>s[1]);
        long spent=CharStore.GetSpSpent(row,duel),full=0,gap=0,third=0;
        foreach(var (id,skill) in known)
        {
            if(ExpertJobs.IsSkill(id))continue;
            var def=SkillBranches.Get(row.Job,id,grow);
            if(def==null||skill.Level>byte.MaxValue)return false;
            if(def.UsesTp)continue;
            int floor=floors.GetValueOrDefault(id);
            for(int rank=floor+1;rank<=skill.Level;rank++)
            {
                full+=SkillCatalog.Cost(def,rank);
                if(id==first||id==second)gap+=Reduction(row.Job,id,rank);
            }
            if(floor==0&&skill.Level>0&&def.RequiredLevel==100&&SkillCatalog.Cost(def,1)==ThirdPrice)
                third+=OldThirdExtra(row.Job);
        }
        if(gap==0||spent!=full-gap&&(third==0||spent!=full-gap+third))return false;
        spent+=gap;
        // 三觉差额随后由 SettleThirdPrice 退还，判断超支时先扣除。
        long due=spent-(spent==full?0:third),limit=CharStore.PanelSp(row,CharStore.SkillLevel(row,duel))+Credit(row,known);
        foreach(int id in new[]{second,first})
        {
            if(!known.TryGetValue(id,out var skill)||SkillBranches.Get(row.Job,id,grow) is not {} def)continue;
            int level=skill.Level;
            for(int floor=floors.GetValueOrDefault(id);level>floor&&due>limit;level--)
            { int price=SkillCatalog.Cost(def,level);due-=price;spent-=price; }
            if(level==skill.Level)continue;
            if(level==0)known.Remove(id);else known[id]=(level,skill.Slot);
        }
        CharStore.WriteSkills(to,known,spent,skillKey,spentKey);
        return true;
    }

    internal static string SettleCareerPassives(CharRow row)
    {
        if(CareerPassives(row.Job,CharStore.GetGrowType(row)).First==0||Enabled(row))return row.StateJson;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        bool changed=SettleCareerPassives(row,root,"skills","sp_spent",false);
        if(CharStore.HasDuelSkills(row))changed|=SettleCareerPassives(row,root,"duel_skills","duel_sp_spent",true);
        if(root["skill_style_other"] is JsonObject other&&other["level"] is {} level&&other["grow"] is {} grow)
        {
            var page=other.DeepClone().AsObject();
            page["grow_type"]=grow.DeepClone();
            page["completed_quests"]=root["completed_quests"]?.DeepClone();
            var saved=row with{Level=level.GetValue<int>(),StateJson=page.ToJsonString()};
            changed|=SettleCareerPassives(saved,other,"skills","sp_spent",false);
        }
        return changed?root.ToJsonString():row.StateJson;
    }

    internal static string CareerPassiveSelfTest()=>ModCareers.WithSupportedCareers(()=>
    {
        void Check(bool ok,string name)
        { if(!ok)throw new InvalidOperationException("career-passive-selftest FAIL "+name); }
        int cases=0;
        foreach(var (job,first,second) in new[]{(5,429,434),(14,306,310)})
        {
            byte grow=37;
            var a=SkillBranches.Get(job,first,grow)!;var b=SkillBranches.Get(job,second,grow)!;
            Check(SkillCatalog.Cost(a,1)==45&&SkillCatalog.Cost(b,1)==80&&Cost(true,job,first,a,1)==30&&Cost(true,job,second,b,1)==45,$"price{job}");
            CharRow Row(long spent,string quests="",int ra=16,int rb=7,int level=95,int gm=0)=>new(1,"selftest",0,"career-passive",level,job,
                $"{{\"level\":{level},\"grow_type\":{grow},\"completed_quests\":[{quests}],\"skills\":[[{first},{ra},110],[{second},{rb},111]],\"sp_spent\":{spent},"
                +$"\"duel_skills\":[[{first},{ra},110],[{second},{rb},111]],\"duel_sp_spent\":{spent},"
                +$"\"skill_style_other\":{{\"level\":{level},\"grow\":{grow},\"skills\":[[{first},{ra},110],[{second},{rb},111]],\"sp_spent\":{spent}}}}}");
            // 第一级随觉醒赠送，不计点数。
            int fa=SkillBranches.Initial(grow,95,job).First(s=>s[0]==first)[1],fb=SkillBranches.Initial(grow,95,job).First(s=>s[0]==second)[1];
            long old=(16-fa)*30+(7-fb)*45,now=(16-fa)*45+(7-fb)*80;
            var row=Row(old);row=row with{StateJson=SettleCareerPassives(row)};
            Check(CharStore.GetSpSpent(row)==now&&CharStore.GetSpSpent(row,true)==now&&
                JsonNode.Parse(row.StateJson)!["skill_style_other"]!["sp_spent"]!.GetValue<long>()==now,$"settle{job}");
            Check(CharStore.GetSkills(row)[first]==(16,110)&&CharStore.GetSkills(row)[second]==(7,111),$"ranks{job}");
            Check(SettleCareerPassives(row)==row.StateJson,$"twice{job}");
            foreach(var same in new[]{Row(old,"6413"),Row(old,"12313"),Row(old+1),Row(now)})
                Check(SettleCareerPassives(same)==same.StateJson,$"keep{job}");
            var done=row with{StateJson=row.StateJson.Replace("\"completed_quests\":[]","\"completed_quests\":[6413]")};
            Check(Enabled(done)&&Reprice(done)==old&&Reprice(done,true)==old,$"scroll{job}");
            // 等级很低而投入很高：补记后必须落在可用点数内，且帐目仍与等级相符。
            var tight=Row((200-fa)*30L+(200-fb)*45L,"",200,200,75);
            tight=tight with{StateJson=SettleCareerPassives(tight)};
            var left=CharStore.GetSkills(tight);
            Check(CharStore.GetSpSpent(tight)<=CharStore.SpLimit(tight)&&CharStore.GetSpSpent(tight)==
                (left[first].Level-fa)*45L+(left[second].Level-fb)*80L,$"fit{job}");
            cases+=9;
        }
        return $"career-passive-selftest PASS cases={cases}";
    });
}
