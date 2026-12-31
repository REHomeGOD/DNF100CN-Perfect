using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal CharRow? EnterLevelAcceleration(CharRow expected, LevelAcceleration.Route route)
    {
        if (!route.Levels.Contains(expected.Level) || expected.Level is < 1 or >= 100 ||
            !GetBladeSong(expected.AccountId, expected.Id).HasAcceleration(expected.Id)) return null;
        var normalized = NormalizeFatigueState(expected.StateJson, DateTimeOffset.UtcNow);
        var root = JsonNode.Parse(normalized)!.AsObject();
        int fatigue = root["fatigue"]?.GetValue<int>() ?? GetFatigue(expected);
        int cost = GmPanelRates.Cost(route.Fatigue);
        if (fatigue < cost) return null;
        root["fatigue"] = fatigue - cost;
        return CommitCharacterState(expected, root.ToJsonString());
    }

    // [dungeon clear exp] 是每张图的固定值。首图 5260 正好是 1→5 级所需的累计经验。
    // 既不乘普通副本倍率，也不附带刃影或普通击杀经验。沿用角色升级、技能授予和并发提交。
    internal CharRow? FinishLevelAcceleration(CharRow expected, LevelAcceleration.Route route,
        bool assaultPotion, bool joann, uint entryPet, int paidFatigue, out uint credited)
    {
        credited = 0;
        if (!route.Levels.Contains(expected.Level) || expected.Level >= 100 ||
            !GetBladeSong(expected.AccountId, expected.Id).HasAcceleration(expected.Id)) return null;
        ulong before = Math.Max(GetExp(expected), TotalExpForLevel(expected.Level));
        ulong cap = TotalExpForLevel(100);
        if (before >= cap) return null;
        ulong experience = route.ClearExp;
        // 消暑果汁的 490008902 适用于任意地下城通关，沿用角色已保存的 10 分钟药效。
        if (SummerFruit.HasClearElixir(expected, DateTimeOffset.UtcNow)) experience *= 3;
        if (assaultPotion) experience = experience * 3 / 2;
        if (joann) experience *= 2;
        credited = (uint)Math.Min(cap - before, experience);
        ulong total = before + credited;
        int level = LevelForTotalExp(total);
        // Unlike a normal C46, this branch never runs RecordQuestClear. Apply the same
        // paid-fatigue rule only to the pet present on entry, in the same character save.
        string state = WithExpAndLevel(expected.StateJson, total, level);
        state = PetProgress.Grow(expected, state, entryPet, Math.Min(paidFatigue, route.Fatigue));
        return CommitCharacterState(expected, state, level);
    }

    // N1606 的六格依次是轉職、一覺、二覺、輔助裝備、魔法石、耳環。
    // 每次按該角色的實際進度算，不持久化第二份狀態。未轉職角色仍使用原轉職入口。
    // 黑暗武士（9）與締造者（10）無轉職，一覺格即「自覺」；走本職業獨立路線
    // （Lv50 開放，QuestCatalog.FirstAwakeningEntry/SelfAwakeningEntry 同規則）。
    internal static byte AccelerationStep(CharRow row, int step)
    {
        byte grow=GetGrowType(row);
        int branch=grow & 15, stage=grow >> 4;
        bool chosen=branch!=0 || row.Job is 9 or 10;
        if (step==0) return chosen ? (byte)2 : (byte)0;
        if (step is 1 or 2)
        {
            if (stage>=step) return 2;
            if (!chosen || stage+1!=step || !SkillBranches.HasBranch(row.Job,branch) ||
                AwakeningProfiles.Get(row.Job,branch,step) is not {} profile ||
                row.Level<profile.MinLevel || profile.Routes is not {Length:>0})
                return 0;
            return 1;
        }
        if (step is <3 or >5) return 0;
        uint terminal=AwakeningProfiles.SlotChains[step-3][^1];
        int bit=QuestCatalog.EquipSlotBit(terminal);
        if (bit==0) return 0;
        if ((GetEquipSlotStat(row)&bit)!=0) return 2;
        return row.Level>=QuestCatalog.AccelerationSlotLevel(terminal) ? (byte)1 : (byte)0;
    }

    // 只有本人在嚮導裡點的這一項可提交。沿用本職業獨立覺醒路線，保留劇情選擇和禮盒券。
    // 技能授予走 GrantGrowthSkills，與完成券/正常交付同一套：一覺後 SP 結算
    // （免費等級重疊退還）、二覺主動在卷軸折扣開啟時自動加滿不吃 SP，
    // 未開啟時由 AwakeningSp.Credit 補點、淨 SP 不變。
    internal CharRow? ConfirmAccelerationStep(CharRow expected, int step, out uint[] quests)
    {
        quests=[];
        if (step is <1 or >5 || expected.Level is <50 or >=100 ||
            AccelerationStep(expected,step)!=1 ||
            !GetBladeSong(expected.AccountId,expected.Id).HasAcceleration(expected.Id)) return null;
        var root=JsonNode.Parse(expected.StateJson)!.AsObject();
        var completed=GetCompletedQuests(expected);
        if (step<=2)
        {
            byte grow=GetGrowType(expected);
            var profile=AwakeningProfiles.Get(expected.Job,grow&15,step);
            if (profile==null) return null;
            quests=AwakeningProfiles.TicketRoute(expected,profile);
            // 只確認獨立覺醒路線，已接的列瑟芬劇情任務原樣保留。
            if (quests.Length==0) return null;
            byte next=(byte)((grow&15)|(step<<4));
            GrantGrowthSkills(root,expected.Job,grow,expected.Level,next,expected.Level);
            root["grow_type"]=next;
        }
        else
        {
            quests=AwakeningProfiles.SlotChains[step-3];
            root["ex_equip_slot_stat"]=GetEquipSlotStat(expected)|QuestCatalog.EquipSlotBit(quests[^1]);
        }
        string state=root.ToJsonString();
        int count=quests.Except(completed).Count();
        if (quests.Length!=0)
        {
            state=WithAcceptedQuests(state,GetAcceptedQuests(expected).Except(quests).ToList());
            state=WithCompletedQuests(state,completed.Union(quests).ToList());
        }
        return CommitWithPassFact(expected,13,count,()=>CommitCharacterState(expected,state));
    }

    internal static string AccelerationGuideSelfTest()
    {
        int checks=0; var failed=new List<string>();
        void Check(bool ok,string name){checks++; if(!ok) failed.Add(name);}
        CharRow Row(int job,int level,byte grow,string extra="") =>
            new(1,"selftest",0,"acc-guide-selftest",level,job,
                "{\"grow_type\":"+grow+extra+"}");
        // 一覺：Lv50 獨立路線開放、49 不開放、已一覺顯示完成、二覺未到階不開放。
        Check(AccelerationStep(Row(0,50,1),1)==1,"first-50");
        Check(AccelerationStep(Row(0,49,1),1)==0,"first-49");
        Check(AccelerationStep(Row(0,50,17),1)==2,"first-done");
        Check(AccelerationStep(Row(0,75,1),2)==0,"second-needs-first");
        Check(AccelerationStep(Row(0,75,17),2)==1,"second-75");
        Check(AccelerationStep(Row(0,74,17),2)==0,"second-74");
        Check(AccelerationStep(Row(0,85,33),2)==2,"second-done");
        Check(AccelerationStep(Row(0,50,0),0)==0 && AccelerationStep(Row(0,50,1),0)==2,"branch-step");
        // 黑暗武士/締造者自覺：無轉職也算已選，Lv50 開放一覺格。
        foreach (int job in new[]{9,10})
        {
            Check(AccelerationStep(Row(job,50,0),0)==2,$"self-branch-{job}");
            Check(AccelerationStep(Row(job,50,0),1)==1,$"self-awaken-{job}");
            Check(AccelerationStep(Row(job,49,0),1)==0,$"self-awaken-49-{job}");
        }
        // 槽位三格：等級門檻與完成位。
        for (int step=3;step<=5;step++)
        {
            uint terminal=AwakeningProfiles.SlotChains[step-3][^1];
            int need=QuestCatalog.AccelerationSlotLevel(terminal);
            int bit=QuestCatalog.EquipSlotBit(terminal);
            Check(need is >0 and <100 && bit!=0,$"slot-meta-{step}");
            Check(AccelerationStep(Row(0,need,33),step)==1,$"slot-open-{step}");
            Check(AccelerationStep(Row(0,need-1,33),step)==0,$"slot-locked-{step}");
            Check(AccelerationStep(Row(0,need,33,",\"ex_equip_slot_stat\":"+bit),step)==2,$"slot-done-{step}");
        }
        // 提交：一覺走獨立路線、SP 結算不倒扣、二覺自動技能不吃 SP。
        string dir=System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "acc-guide-selftest-"+Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(dir);
        try
        {
            var store=new CharStore(new AppConfig(),new FileLog(dir),dir);
            store.CreateAccount("one","p");
            var row=store.CreateCharacter("one","guide",0,0,1)!;
            var state=WithExpAndLevel(row.StateJson,TotalExpForLevel(50),50);
            row=store.CommitCharacterState(row,state,50)!;
            var song=store.GetBladeSong("one");
            song=song.RegisterCharacter(row,0);
            song.AccelerationConfirmed=true;
            Check(store.SaveBladeSong(song),"register-acceleration");
            long spentBefore=GetSpSpent(row);
            var first=store.ConfirmAccelerationStep(row,1,out var quests);
            Check(first!=null && quests.Length>0,"confirm-first");
            if (first!=null)
            {
                Check((GetGrowType(first)>>4)==1,"first-stage");
                Check(GetCompletedQuests(first).Contains(quests[^1]),"first-route-completed");
                Check(GetSpSpent(first)<=spentBefore,"first-sp-settled");
                Check(store.ConfirmAccelerationStep(first,1,out _)==null,"confirm-first-twice");
                // 升到 75 提交二覺：階段推進、SP 不因二覺主動增加。
                var grown=store.CommitCharacterState(first,
                    WithExpAndLevel(first.StateJson,TotalExpForLevel(75),75),75)!;
                long spent75=GetSpSpent(grown);
                var second=store.ConfirmAccelerationStep(grown,2,out var quests2);
                Check(second!=null && quests2.Length>0 && (GetGrowType(second)>>4)==2,"confirm-second");
                if (second!=null)
                    Check(GetSpSpent(second)<=spent75,"second-no-sp");
            }
            // 未轉換加速的角色不可提交。
            var plain=store.CreateCharacter("one","plain",0,1,1)!;
            plain=store.CommitCharacterState(plain,
                WithExpAndLevel(plain.StateJson,TotalExpForLevel(50),50),50)!;
            Check(store.ConfirmAccelerationStep(plain,1,out _)==null,"confirm-not-accelerated");
        }
        finally { System.IO.Directory.Delete(dir,true); }
        return failed.Count==0 ? $"acceleration-guide-selftest PASS checks={checks}"
            : "acceleration-guide-selftest FAIL "+string.Join(",",failed);
    }
}

public static partial class QuestCatalog
{
    internal static int AccelerationSlotLevel(uint terminal) =>
        ById.Value.TryGetValue(terminal,out var quest) && quest.EquipSlotBit!=0 ? quest.Min : int.MaxValue;

}
