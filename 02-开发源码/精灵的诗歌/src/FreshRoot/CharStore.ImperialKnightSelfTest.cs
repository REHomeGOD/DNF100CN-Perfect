#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 纯规则核对，不连正式服、不写存档。
    internal static string ImperialKnightSelfTest() => ImperialKnight.WithEnabled(ImperialKnightChecks);
    private static string ImperialKnightChecks()
    {
        const int job=ImperialKnight.Job;
        int checks=0; var failed=new List<string>();
        void Check(bool ok,string name){checks++; if(!ok) failed.Add(name);}
        CharRow Row(int branch,int level=100,int stage=0) =>
            new(1,"selftest",0,"selftest",level,job,NewState(job,level,(byte)(stage<<4|branch)));
        var knight=Row(5); var elven=Row(1);

        // 作品清单缺任何一个必要文件都不开放。
        string Manifest(IEnumerable<string> paths,bool on=true) => JsonSerializer.Serialize(new { Packs=new[]{ new { Enabled=on, Files=paths.Select(p=>new { Path=p }).ToArray() } } });
        bool Complete(string text){ using var doc=JsonDocument.Parse(text); return ImperialKnight.Complete(doc.RootElement); }
        var need=ImperialKnight.Required();
        Check(need.Count==126 && Complete(Manifest(need)),"manifest-complete");
        Check(!Complete(Manifest(need,false)) && !Complete("{}"),"manifest-off");
        Check(need.All(p=>!Complete(Manifest(need.Where(n=>n!=p)))),"manifest-missing-one");

        Check(CharacterStats.HasBranch(job,5) && SkillBranches.HasBranch(job,5),"branch");
        var stats=CharacterStats.ComputeBase(job,1,5);
        Check(stats.Strength==1010 && stats.Intelligence==990 && stats.HpMax==14900,$"base-{stats.Strength}-{stats.Intelligence}-{stats.HpMax}");
        Check(CharacterStats.ComputeBase(job,100,5).Strength>stats.Strength,"growth");
        Check(CharacterStats.ComputeBase(job,1,1).Strength==CharacterStats.ComputeBase(job,1,2).Strength,"guardian-base");

        // 技能只归帝国骑士。五个阶段都要能取到定义。
        var skills=GetSkills(knight);
        Check(skills.ContainsKey(305) && skills.ContainsKey(309) && !skills.ContainsKey(1) && !skills.ContainsKey(2),"initial-skills:"+string.Join(",",skills.Keys));
        for(int id=ImperialKnight.FirstSkill;id<=ImperialKnight.LastSkill;id++)
        {
            Check(SkillBranches.Get(job,id,0x35)!=null,$"skill{id}");
            Check(Enumerable.Range(1,4).All(b=>SkillBranches.Get(job,id,(byte)(0x30|b))==null),$"skill{id}-guardian");
        }
        for(int stage=1;stage<=3;stage++)Check(AwakeningProfiles.Get(job,5,stage)!=null,$"awakening{stage}");
        Check(EventSkillUseCN.PaidCost(job,331,10) && !EventSkillUseCN.PaidCost(job,331,9) && EventSkillUseCN.ConsumesCube(job,320),"cube");
        Check(SkillSwitchCN.Supports(job,5,315) && !SkillSwitchCN.Supports(job,1,315),"switch");

        // 武器与装扮。
        var worn=GetEquipment(knight);
        Check(worn.Any(e=>e.EquipSlot==11 && e.ItemId==ImperialKnight.Anchor),"starter-anchor");
        Check(worn.Where(e=>e.EquipSlot is >=11 and <=16).All(e=>WeaponRules.CanWear(knight,e.ItemId,e.EquipSlot,out int min) && min<=100),"starter-wear");
        foreach(var (id,spec) in ImperialKnight.Anchors)
        {
            Check(WeaponRules.CanWear(knight,id,11,out int min) && min==spec.Level,$"wear{id}");
            Check(!WeaponRules.CanWear(elven,id,11,out _) && !WeaponRules.CanWear(knight,id,25,out _),$"guardian{id}");
            Check(EquipmentMetadata.WornSlot(id)==11 && EquipmentMetadata.Price(id)==spec.Price && RepairCatalog.Rule((int)id) is {} r && r.Maximum==spec.Durability,$"meta{id}");
        }
        Check(!WeaponRules.CanWear(knight,StarterWeaponForJob(job),11,out _),"guardian-weapon");
        Check(ImperialKnight.RejectAvatar(elven,418500003) && !ImperialKnight.RejectAvatar(knight,418500003),"summer");
        long guardianCoat=ModCatalog.Data.Avatars.Where(a=>a.Value.Jobs is ["knight"] && !ImperialKnight.IsSummer(a.Key) && !ImperialKnight.DisplayOnly(a.Key) && GiftCatalog.AvatarSlot(a.Key)==3).Select(a=>a.Key).FirstOrDefault();
        if(guardianCoat!=0)Check(ImperialKnight.RejectAvatar(knight,guardianCoat) && !ImperialKnight.RejectAvatar(elven,guardianCoat),"guardian-avatar");
        var looks=ImperialKnight.WithLooks(knight,EquipmentForClient(knight));
        Check(looks.Any(e=>e.EquipSlot==3) && !looks.Any(e=>e.EquipSlot==10) && ReferenceEquals(ImperialKnight.WithLooks(elven,worn),worn),"looks");

        // 任务：觉醒任务可接，剧情与来信发放船锚，守护者照旧。
        foreach(uint quest in new uint[]{2617,2618,2619,2625})Check(ModCareers.QuestBranch(job,quest,5)==4,$"quest{quest}");
        Check(ModCareers.QuestBranch(job,2617,1)==1,"quest-guardian");
        long[] Items(CharRow row,uint quest,ushort pick=0) => QuestRewards.Resolve(row,quest,pick)?.Items.Select(i=>i.Item).ToArray() ?? [];
        bool Weapon(long id) => EquipmentMetadata.WornSlot(id)==11;
        Check(Items(knight,3145).Contains(ImperialKnight.TrainingAnchor) && !Items(knight,3145).Any(i=>Weapon(i) && !ImperialKnight.IsAnchor(i)),"story-3145");
        Check(!Items(elven,3145).Any(ImperialKnight.IsAnchor) && Items(elven,3145).Any(Weapon),"story-guardian");
        Check(Items(knight,2948).Contains(118000045) && Items(knight,2948,90).Contains(118000045),"letter");
        Check(!Items(elven,2948).Any(ImperialKnight.IsAnchor) && Items(elven,2948).Length>0,"letter-guardian");

        // 掉落与百级武器。
        var swap=ImperialKnight.Anchors.Where(a=>a.Key is not (118000000 or 118000142 or 118000143))
            .Count(a=>ImperialKnight.Drop(knight,a.Value.Template,1)==a.Key);
        Check(swap>=75,$"drop{swap}");
        Check(ImperialKnight.Drop(elven,101030479,1)==101030479,"drop-guardian");
        Check(Level100WeaponFor(job,5)==118000103,"level100");
        Check(Level100HighestMailItems(knight)[0].ItemId==490989706 && Level100HighestMailItems(elven)[0].ItemId==HighestWeaponBox,"mail");

        // 转职：两边互不相通。
        Check(PanelCareers(knight).All(c=>(c&15)==5) && PanelCareers(knight).Any(),"panel-knight");
        Check(PanelCareers(elven).All(c=>(c&15)!=5) && PanelCareers(elven).Any(),"panel-guardian");
        Check(CareerBookProblem(knight,65)==ImperialKnight.NoTransfer,"career-book");
        Check(new uint[]{677,676,2711,2702,11018,2617,156}.All(q=>ProtectedQuests.Reason(q)!=null) && new uint[]{3145,62,3413}.All(q=>ProtectedQuests.Reason(q)==null),"protected-quests");
        Check(IsTutorialFinished(knight) && !IsTutorialFinished(elven),"tutorial");

        // 六个船锚盒：帝国骑士能开出船锚或设计图，守护者打不开并保留原盒。
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(var (box,page) in new (long Box,byte Page)[]{(490989700,0),(490989704,6),(490989705,6),(490989706,6),(490989707,6)})
        {
            if(!ModCatalog.Data.Gifts.TryGetValue(box,out var text)){failed.Add($"box{box}-missing");continue;}
            var need1=System.Text.RegularExpressions.Regex.Match(text,@"\[need material\]\s*(\d+)\s+(\d+)");
            var bag=new JsonArray(new JsonArray(65,box,1));
            if(need1.Success)bag.Add(new JsonArray(66,long.Parse(need1.Groups[1].Value),long.Parse(need1.Groups[2].Value)));
            long anchor=System.Text.RegularExpressions.Regex.Matches(text,@"\b118000\d{3}\b").Select(m=>long.Parse(m.Value)).FirstOrDefault();
            string Open(CharRow who)
            {
                var root=JsonNode.Parse(who.StateJson)!.AsObject(); root["inventory"]=bag.DeepClone();
                var body=new byte[14]; body[0]=65; body[2]=1; body[6]=page; BitConverter.GetBytes((uint)anchor).CopyTo(body,8);
                try { return string.Join(",",GiftCatalog.Build(who with { StateJson=root.ToJsonString() },body,160,now,0).Rewards.Select(r=>r.Item)); }
                catch(InvalidDataException e) { return "拒:"+e.Message; }
            }
            Check(Open(knight)==anchor.ToString(),$"box{box}={Open(knight)}");
            Check(Open(elven).StartsWith("拒:"),$"box{box}-guardian={Open(elven)}");
        }
        return failed.Count==0 ? $"imperial-knight-selftest PASS checks={checks}" : $"imperial-knight-selftest FAIL {failed.Count}/{checks}: "+string.Join("; ",failed.Take(25));
    }
}
