#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 048 引導石/通行證自測：純 plan 驗證，不連正式服、不寫存檔。
    internal static string GuidanceSelfTest()
    {
        int checks=0; var failed=new List<string>();
        void Check(bool ok,string name){checks++; if(!ok) failed.Add(name);}
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        CharRow Row((int Slot,long Item,long Count)[] bag,long gauge=200000,
            (int Slot,long Item,long End)[]? expiry=null,int[]? locked=null)
        {
            var root=new JsonObject{
                ["inventory"]=new JsonArray(bag.Select(i=>(JsonNode)new JsonArray(i.Slot,i.Item,i.Count)).ToArray()),
                ["watcher_gauge"]=gauge};
            if(expiry!=null) root[AdventureExpiry]=new JsonObject(
                expiry.Select(e=>new KeyValuePair<string,JsonNode?>(e.Slot.ToString(),new JsonArray(e.Item,e.End))));
            if(locked!=null) root["inventory_locks"]=new JsonObject(
                locked.Select(s=>new KeyValuePair<string,JsonNode?>(s.ToString(),1)));
            return new CharRow(1,"selftest",0,"selftest",100,0,root.ToJsonString());
        }
        List<(int Slot,long ItemId,long Count)> BagOf(string? state) =>
            state==null ? [] : GetInventory(new CharRow(1,"selftest",0,"selftest",100,0,state));
        long Held(string? state,long item)=>BagOf(state).Where(i=>i.ItemId==item).Sum(i=>i.Count);
        long RecordEnd(string? state,int slot,long item) =>
            state!=null && ExpiryRecord(JsonNode.Parse(state)!.AsObject(),slot,item,out long end) ? end : 0;
        long GaugeOf(string? state) =>
            state==null ? -1 : ReadWatcherGauge(JsonNode.Parse(state)!.AsObject());

        // 每種石單獨進：三通用 78 種進智慧(18)/裂縫(27)/終末(27+凝视之光)，
        // 僅智慧 10 種只進智慧、裂縫拒絕且不扣。
        int bad=0;
        foreach(long stone in ThreeUseStones)
        {
            var w=PlanGuideCost(Row([(65,stone,18)]),WisdomDungeon);
            var v=PlanGuideCost(Row([(65,stone,27)]),WatcherDungeon);
            var e=PlanGuideCost(Row([(65,stone,27)]),EndDungeon);
            if(Held(w,stone)!=0||Held(v,stone)!=0||Held(e,stone)!=0||GaugeOf(e)!=100000) bad++;
        }
        Check(bad==0,$"three-use-stones-{ThreeUseStones.Count}-bad{bad}");
        bad=0;
        foreach(long stone in WisdomOnlyStones)
        {
            var w=PlanGuideCost(Row([(65,stone,18)]),WisdomDungeon);
            var v=PlanGuideCost(Row([(65,stone,100)]),WatcherDungeon);
            var mix=PlanGuideCost(Row([(65,stone,100),(66,10312874,27)]),WatcherDungeon);
            if(Held(w,stone)!=0||v!=null||Held(mix,stone)!=100||Held(mix,10312874)!=0) bad++;
        }
        Check(bad==0,$"wisdom-only-stones-{WisdomOnlyStones.Count}-bad{bad}");
        Check(ThreeUseStones.Count==78&&WisdomOnlyStones.Count==10,"stone-counts");

        // 混用與排序：[期限]石先於普通石、日刪先於週刪先於一般[期限]、
        // 有到期記錄者最早先扣；數量不夠一個都不扣。
        var mixPlan=PlanGuideCost(Row([(65,490014608,10),(66,10312874,100)]),WatcherDungeon);
        Check(Held(mixPlan,490014608)==0&&Held(mixPlan,10312874)==83,"mix-expiring-first");
        var dailyPlan=PlanGuideCost(Row([(65,490705561,5),(66,490708185,5),(67,490706031,20)]),WisdomDungeon);
        Check(Held(dailyPlan,490705561)==0&&Held(dailyPlan,490708185)==0&&Held(dailyPlan,490706031)==12,"order-daily-weekly-plain");
        var datedPlan=PlanGuideCost(Row([(65,490014608,20),(66,SharedGuidanceStone,20)],
            expiry:[(66,SharedGuidanceStone,now+3600)]),WatcherDungeon);
        Check(Held(datedPlan,SharedGuidanceStone)==0&&Held(datedPlan,490014608)==13,"order-dated-first");
        Check(PlanGuideCost(Row([(65,490014608,10),(66,10312874,16)]),WatcherDungeon)==null,"short-mix-no-debit");
        Check(PlanGuideCost(Row([(65,10312874,17)]),WisdomDungeon)==null,"short-wisdom-no-debit");

        // 無限票：有效票不消耗、不扣石；舊票第一次進場補寫當下+天數，
        // 第二次不重起算；併堆拆格同一起算；過期/上鎖不擋其他材料。
        var valid=PlanGuideCost(Row([(121,490026291,1),(65,10312874,27)],
            expiry:[(121,490026291,now+86400)]),WatcherDungeon);
        Check(Held(valid,490026291)==1&&Held(valid,10312874)==27,"unlimited-valid-kept");
        foreach(var (item,days) in new[]{(490023670L,14),(490025380L,7),(490024918L,14),(490025194L,14)})
        {
            var first=PlanGuideCost(Row([(121,item,1),(65,10312874,27)]),WatcherDungeon);
            long end=RecordEnd(first,121,item);
            Check(Held(first,item)==1&&Held(first,10312874)==27&&
                end>=now+86400L*days-5&&end<=now+86400L*days+5,$"activate-{item}");
            var again=PlanGuideCost(new CharRow(1,"selftest",0,"selftest",100,0,first!),WatcherDungeon);
            Check(RecordEnd(again,121,item)==end,$"activate-once-{item}");
        }
        var split=PlanGuideCost(Row([(121,490023670,2)]),WatcherDungeon);
        var splitBag=BagOf(split).Where(i=>i.ItemId==490023670).ToArray();
        Check(splitBag.Length==2&&splitBag.All(i=>i.Count==1)&&
            splitBag.Select(i=>RecordEnd(split,i.Slot,490023670)).Distinct().Count()==1&&
            RecordEnd(split,121,490023670)>now,"split-merged-unlimited");
        var expiredMix=PlanGuideCost(Row([(121,490023670,1),(65,10312874,27)],
            expiry:[(121,490023670,now-10)]),WatcherDungeon);
        Check(Held(expiredMix,10312874)==0,"expired-ticket-stones-ok");
        Check(PlanGuideCost(Row([(121,490023670,1)],expiry:[(121,490023670,now-10)]),WatcherDungeon)==null,
            "expired-ticket-alone-rejected");
        var lockedMix=PlanGuideCost(Row([(121,490023670,1),(65,10312874,27)],locked:[121]),WatcherDungeon);
        Check(Held(lockedMix,10312874)==0&&RecordEnd(lockedMix,121,490023670)==0,"locked-ticket-not-activated");
        Check(PlanGuideCost(Row([(65,10312874,27)],locked:[65]),WatcherDungeon)==null,"locked-stones-rejected");
        var lockedPass=PlanGuideCost(Row([(121,490709286,1),(65,10312874,27)],locked:[121]),WatcherDungeon);
        Check(Held(lockedPass,490709286)==1&&Held(lockedPass,10312874)==0,"locked-single-pass-stones-ok");

        // 單次票扣1不扣石；無限之智慧票只進智慧、不消耗。
        var single=PlanGuideCost(Row([(121,490709286,2),(65,10312874,27)]),WatcherDungeon);
        Check(Held(single,490709286)==1&&Held(single,10312874)==27,"single-pass");
        var wisdomPass=PlanGuideCost(Row([(121,WisdomUnlimitedPass,1),(65,10312874,18)]),WisdomDungeon);
        Check(Held(wisdomPass,WisdomUnlimitedPass)==1&&Held(wisdomPass,10312874)==18,"wisdom-unlimited");
        Check(PlanGuideCost(Row([(121,WisdomUnlimitedPass,1)]),WatcherDungeon)==null,"wisdom-unlimited-not-watcher");

        // 終末的引导：用票/用石都扣凝视之光 100000，不足拒絕。
        var endPass=PlanGuideCost(Row([(121,490026291,1)],gauge:100000,
            expiry:[(121,490026291,now+86400)]),EndDungeon);
        Check(GaugeOf(endPass)==0&&Held(endPass,490026291)==1,"end-gauge-with-pass");
        Check(PlanGuideCost(Row([(121,490026291,1)],gauge:99999,
            expiry:[(121,490026291,now+86400)]),EndDungeon)==null,"end-gauge-short");
        var endSingle=PlanGuideCost(Row([(121,490709286,1)],gauge:150000),EndDungeon);
        Check(GaugeOf(endSingle)==50000&&Held(endSingle,490709286)==0,"end-gauge-single-pass");

        // VoucherDays 37+2 種與分格：新入包蓋章、第二張不併堆。
        var voucherCases=new (long Item,int Days)[]{
            (490023670,14),(490025380,7),(490024918,14),(490025194,14),
            (10002839,15),(10002840,15),(10002841,15),(10101840,30),(10101841,30),
            (490002811,14),(490002812,14),(490003591,7),(490003593,7),
            (490005700,7),(490005701,7),(490006308,5),(490006311,7),(490006314,7),
            (490008443,7),(490013834,7),(490013876,7),(490013844,7),
            (490014360,30),(490014361,30),(490014362,30),(490014363,30),(490014364,30),
            (490014517,7),(490014518,7),(490014519,7),(490017615,7),(490017630,7),
            (490705652,15),(490706811,9),(490707439,30),(490708122,30),
            (490708573,30),(490709069,15),(490709285,30)};
        bad=voucherCases.Count(c=>VoucherDays(c.Item)!=c.Days||!SeparateCopies(c.Item));
        Check(bad==0,$"voucher-days-{voucherCases.Length}-bad{bad}");
        var grantRow=Row([]);
        var grantBag=new List<(int Slot,long ItemId,long Count)>();
        bool placed=PlaceInBag(grantRow,grantBag,490023670,1,out var firstSlot);
        string stamped=WithInventory(grantRow.StateJson,grantBag);
        var grantRow2=grantRow with {StateJson=stamped};
        bool placed2=PlaceInBag(grantRow2,grantBag,490023670,1,out var secondSlot);
        Check(placed&&placed2&&firstSlot.Slot!=secondSlot.Slot&&
            RecordEnd(stamped,firstSlot.Slot,490023670)>=now+14*86400-5,"stamp-and-separate");

        // 深淵/星空/靈石：新票認、靈石混扣、不足拒絕、上鎖不算。
        bool Price((int,long,long)[] bag,uint dungeon,int invitations,out int[] cost,int[]? locked=null)
            => TryTimeRiftPrice(Row(bag,locked:locked),dungeon,invitations,out cost,out _);
        bad=0;
        foreach(int passItem in new[]{2749403,2749501,2749535,10002197})
            if(!Price([(121,passItem,1)],7542,22,out var c)||!c.SequenceEqual(new[]{passItem,1})) bad++;
        Check(bad==0,"hell-passes-added");
        Check(Price([(121,490703080,1),(122,490013823,1),(123,10305821,1)],7191,40,out var starCost)&&
            starCost.SequenceEqual(new[]{490703080,1,490013823,1,10305821,1}),"star-pass-spirit-mix");
        Check(!Price([(121,490703080,1),(122,10305821,1)],7191,40,out _),"spirit-short-rejected");
        Check(Price([(121,2749403,1),(122,490013823,4)],7191,40,out var hellCost)&&
            hellCost.SequenceEqual(new[]{2749403,1,490013823,4}),"hell-pass-activity-spirit");
        Check(!Price([(121,490703080,1),(122,490013823,2)],7191,40,out _,locked:[122]),"locked-spirit-rejected");

        // 哈林星空：star 門圖認星空票、普通門圖不認、star 無星空票可用深淵票。
        EpicQuests.Entry HarlemEntry(uint door)=>new(291100268,90,-1,1,[3330,30],
            [new SirocoQuestChain.Layout(0,291100268,292103107,292104858,0,
                [new SirocoQuestChain.Room(door,0,0,false)],Maze:0)]);
        var starRow=Row([(121,490703080,1)]);
        Check(ManualHellPrice(starRow,291100268,HarlemEntry(313167)).SequenceEqual(new[]{490703080,1}),
            "harlem-star-pass");
        Check(!ManualHellPrice(starRow,291100268,HarlemEntry(313161)).Contains(490703080),
            "harlem-ordinary-no-star-pass");
        var hellRow=Row([(121,2749403,1)]);
        Check(ManualHellPrice(hellRow,291100268,HarlemEntry(313167)).SequenceEqual(new[]{2749403,1}),
            "harlem-star-hell-fallback");

        return $"guidance-selftest {(failed.Count==0?"PASS":"FAIL")} checks={checks}"+
            (failed.Count==0?"":" failed="+string.Join(",",failed));
    }
}
