#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

// 031 自測：多人任一王座610/611/612完成，任務結果/混沌獎勵/稱號/
// 隊伍卡成立；其他小隊階段獎勵參與門檻與只領一次；反擊257單人
// 冷卻；單人612與改前相同、單人610不算完成。未進遊戲實測。
internal sealed partial class RaidAdmission
{
    internal static RaidAdmission SelfTestAdmission(CharRow[] rows,long paid,RaidPath paths)
    {
        var admission=new RaidAdmission(rows,paths);
        admission.Paid=paid;
        return admission;
    }
}

public sealed partial class OzmaRun
{
    internal static string MultiRewardSelfTest()
    {
        int checks=0;
        var failed=new List<string>();
        void Check(bool ok,string name) { checks++; if(!ok) failed.Add(name); }
        var now=DateTimeOffset.UtcNow;

        CharRow Row(int id)=>new(id,"acc"+id,0,"char"+id,100,0,"{}");
        OzmaRun MakeRun(int members,uint throne,bool finished=true)
        {
            var rows=Enumerable.Range(1,members).Select(Row).ToArray();
            var run=new OzmaRun(1,now)
            {
                Admission=RaidAdmission.SelfTestAdmission(rows,EntryCostItem,RaidPath.OzmaNormal)
            };
            run.Phase=2;
            run.ChaosLevel=3;
            foreach (uint d in Phase1Main.Concat(Phase1Chaos)) run.Cleared.Add(d);
            run.FirstExit=100000601;
            if (finished)
            {
                run.Cleared.Add(throne);
                run.LastExit=throne;
                run.Finished=true;
            }
            return run;
        }
        GameSession Session(OzmaRun run,int id,uint dungeon)=>new()
        {
            Account="acc"+id,Selected=Row(id),DungeonId=dungeon,
            SpecialRunKind=8,Ozma=run,Phase="Dungeon",SettlementStarted=true
        };

        foreach (uint throne in Phase2Throne)
        {
            var run=MakeRun(4,throne);
            var s=Session(run,1,throne);
            Check(run.MultiNormal,$"multi-{throne}");
            Check(run.CompletedAt(throne),$"completed-{throne}");
            var result=EpicQuests.RaidResult.From(s);
            Check(result.Raid==7 && result.Chaos==3,$"quest-result-{throne}");
            var draw=RaidRewards.Final(throne);
            Check(draw.Length>0 && draw[0]==(10308807u,200u),$"party-card-draw-{throne}");
            var character=new JsonObject();
            var applied=OzmaPartyCard.Apply(run,character,draw);
            Check(applied.Length>=draw.Length && applied[0]==(10308807u,200u),
                $"chaos3-card-{throne}");
            // 稱號：通關小隊成員 Finish 應含7030，不要求610/611/608全通。
            var mate=Session(run,2,throne);
            RaidTitleProgress.Begin(run,s,new[]{s,mate});
            s.RaidTitles!.Enter(s);
            var credit=s.RaidTitles.Finish(s,confirmedStage:true);
            Check(credit!=null && credit.Quests.Contains(7030u),$"title-{throne}");
            // 其他小隊在608：參與二階段且還在圖內可領，只領一次。
            run.NotePhaseEntry(3,100000608);
            Check(run.TryClaimPhaseReward(3,2,inPhaseDungeon:true),$"other-squad-claim-{throne}");
            Check(!run.TryClaimPhaseReward(3,2,inPhaseDungeon:true),$"other-squad-once-{throne}");
            // 補發用臨時副本代表完成圖；本人連線仍在608，不算完成王座。
            var other=Session(run,3,100000608);
            var claim=GameServer.OzmaPhaseClaim(other,other.Selected!,run,2,throne,0);
            Check(EpicQuests.RaidResult.From(claim).Raid==7,$"other-squad-quest-{throne}");
            Check(EpicQuests.RaidResult.From(other).Raid==0 && other.DungeonId==100000608 &&
                !other.OzmaPhaseGrant,$"other-squad-untouched-{throne}");
            run.ReleasePhaseReward(3,2);
            Check(run.TryClaimPhaseReward(3,2,inPhaseDungeon:true),$"other-squad-retry-{throne}");
            // 營地掛機從未進圖：不可領。
            Check(!run.TryClaimPhaseReward(4,2,inPhaseDungeon:false),$"camp-idle-{throne}");
            // 進圖後回營且無通關紀錄：不可領。
            run.NotePhaseEntry(4,throne);
            Check(!run.TryClaimPhaseReward(4,2,inPhaseDungeon:false),$"camp-no-clear-{throne}");
            // 進圖後回營但有通關紀錄：可領。
            run.CountStageClear(4);
            Check(run.TryClaimPhaseReward(4,2,inPhaseDungeon:false),$"camp-with-clear-{throne}");
        }

        // 一階段：其他小隊參與可領一階段獎勵，營地掛機不可。
        {
            var run=MakeRun(4,100000612,finished:false);
            run.Phase=1;
            run.InBreak=true;
            run.NotePhaseEntry(3,100000599);
            Check(run.TryClaimPhaseReward(3,1,inPhaseDungeon:true),"phase1-other-claim");
            Check(!run.TryClaimPhaseReward(3,1,inPhaseDungeon:true),"phase1-once");
            Check(!run.TryClaimPhaseReward(4,1,inPhaseDungeon:false),"phase1-camp-idle");
            Check(RaidStageLoot.First(run.FirstExit).Length>0,"phase1-card-draw");
        }

        // 反擊257單人冷卻300毫秒：同人連發擋、他人可、301毫秒後可。
        {
            var run=MakeRun(4,100000612,finished:false);
            run._multiInit=true;
            run._multiTimer=26;
            run._multiPattern=255;
            run._multiCount=30;
            run._multiDue=now.AddSeconds(30);
            Check(run.ApplyMultiThrone(1,1,257,1,now,new[]{1},
                out _,out _,out _),"counter-first");
            Check(run._multiCount==29,"counter-count-29");
            Check(!run.ApplyMultiThrone(1,1,257,1,now.AddMilliseconds(100),new[]{1},
                out _,out _,out _),"counter-same-person-cooldown");
            Check(run._multiCount==29,"counter-cooldown-no-decrement");
            Check(run.ApplyMultiThrone(1,2,257,1,now.AddMilliseconds(100),new[]{1},
                out _,out _,out _),"counter-other-person");
            Check(run.ApplyMultiThrone(1,1,257,1,now.AddMilliseconds(301),new[]{1},
                out _,out _,out _),"counter-after-300ms");
            Check(run._multiCount==27,"counter-count-27");
        }

        // 單人612與改前相同；單人610未完成不給任務結果。
        {
            var solo=MakeRun(1,100000612);
            solo.Cleared.Add(100000610);
            solo.Cleared.Add(100000611);
            solo.Cleared.Add(100000608);
            var s=Session(solo,1,100000612);
            Check(!solo.MultiNormal,"solo-not-multi");
            Check(solo.CompletedAt(100000612),"solo-612-completed");
            Check(EpicQuests.RaidResult.From(s).Raid==7,"solo-612-quest");
            Check(RaidRewards.Final(100000612).Length>0,"solo-612-card");
            Check(!solo.TryClaimPhaseReward(1,2,inPhaseDungeon:true),"solo-no-phase-claim");
            var solo610=MakeRun(1,100000610,finished:false);
            var s610=Session(solo610,1,100000610);
            Check(EpicQuests.RaidResult.From(s610).Raid==0,"solo-610-not-complete");
        }

        // 實際存檔：補發存成待領卡，重試不多給，週次數只加一次，回營後入包一次。
        string dir=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"ozma-reward-selftest-"+Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(dir);
        try
        {
            var store=new CharStore(new AppConfig(),new FileLog(dir),dir);
            store.CreateAccount("selftest","selftest");
            var made=store.CreateCharacter("selftest","selftest",0,0)!;
            var row=store.FindCharacter(made.Id)!;
            var run=MakeRun(4,100000610);
            run.PhaseStartedAt=now;
            var member=new GameSession { Account="selftest",Selected=row,DungeonId=100000608,
                SpecialRunKind=8,Ozma=run,Phase="Dungeon" };
            CharRow? Grant(byte phase)
            {
                var saved=store.ReserveRaidCard(GameServer.OzmaPhaseClaim(member,member.Selected!,run,phase,
                    phase==2 ? run.LastExit : run.FirstExit,0),now,phase==2,1234,false,0,out _);
                if (saved!=null) member.Selected=saved;
                return saved;
            }
            int Cards()=>(JsonNode.Parse(member.Selected!.StateJson)![CharStore.RaidQueue] as JsonObject)?.Count ?? 0;
            long Weekly()=>JsonNode.Parse(member.Selected!.StateJson)!["ozma_weekly"]?.GetValue<long>() ?? 0;
            long gold=CharStore.GetGold(row);
            Check(Grant(2)!=null && Cards()==1 && Weekly()==1,"grant-final-saved");
            Check(Grant(2)!=null && Cards()==1 && Weekly()==1,"grant-final-retry-once");
            Check(Grant(1)!=null && Cards()==2 && Weekly()==1,"grant-first-saved");
            var home=store.RecoverRaidCards(member.Selected!);
            Check(CharStore.GetGold(home)==gold+2468,$"grant-gold-{CharStore.GetGold(home)-gold}");
            Check(home.StateJson!=member.Selected!.StateJson && CharStore.GetInventory(home).Count>CharStore.GetInventory(row).Count,
                "grant-items-"+string.Join("/",CharStore.GetInventory(home).Select(i=>i.ItemId)));
            member.Selected=home;
            Check(Cards()==0,"grant-queue-empty");
            Grant(2);
            Check(Cards()==0 && Weekly()==1 && CharStore.GetGold(member.Selected!)==gold+2468,"grant-no-repeat");
        }
        finally { System.IO.Directory.Delete(dir,true); }

        return failed.Count==0
            ? $"ozma-reward-selftest PASS checks={checks}"
            : $"ozma-reward-selftest FAIL checks={checks} failed=[{string.Join(",",failed)}]";
    }
}
