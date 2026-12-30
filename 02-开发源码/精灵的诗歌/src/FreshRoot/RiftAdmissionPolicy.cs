#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// Reference data extracted from nnlt/dof100service main 45fd34e:
// LocalDungeonCatalog.Rifts.cs + LegacyRaidDungeonTests.cs.
// This is a read-only admission catalogue. It is deliberately not wired to
// entry yet: resource-backed layouts/drops must be validated first.
internal static class RiftAdmissionPolicy
{
    internal enum Family { None, DawnFracture, Assault, Tayberrs, TimeRift, SuperStarry }

    internal static readonly uint[] DawnFractureDungeons = { 530 };
    internal static readonly uint[] DawnFracturePasses = { 10306648, 490703078, 490704555, 490013703, 490013878 };
    internal static readonly uint[] AssaultPasses = { 490704554, 490013877 };
    internal static readonly uint[] TayberrsDungeons = { 291100320, 291100322, 5349 };
    internal static readonly uint[] TayberrsPasses = { 10306643, 10309332, 490012364, 490013702, 490013879 };
    internal static bool IsTayberrsFormal(uint dungeon) => dungeon is 291100320u or 291100322u or 5349u;
    internal static readonly (uint Gate, uint Dungeon)[] TimeRifts =
        { (15,7542), (17,7527), (19,7530), (32,7533), (39,7539) };
    internal const uint TimeRiftPass = 490701702;
    internal const uint TimeRiftRiftPass = 10161613;
    internal const uint SuperStarryDungeon = 7191;
    internal const uint SuperStarryGate = 49;
    internal static readonly uint[] SuperStarryStoneItems = { 490013823, 10305821 };
    // Exported from Serve100 main 45fd34e PreparedDefinitions(): dungeon 7191,
    // entryOptions.passes in exact native option order. 35 full passes, then
    // 10 pass+2 stones, then 17 pass+4 stones (10161613 is excluded at gate49).
    internal static readonly (uint Item,int Count,int Stones)[] SuperStarryPasses =
    {
        (10310199,1,0),(10313419,1,0),(10313636,1,0),(490703919,1,0),(490704394,1,0),
        (490705058,1,0),(490705255,1,0),(490013630,1,0),(490013690,1,0),(490013738,1,0),
        (490013645,1,0),(490013949,1,0),(490013988,1,0),(490014063,1,0),(490014082,1,0),
        (490014196,1,0),(490014207,1,0),(490014261,1,0),(490013220,1,0),(490014271,1,0),
        (490705105,1,0),(490014279,1,0),(490014313,1,0),(490014339,1,0),(490014154,1,0),
        (490013975,1,0),(490705266,1,0),(490705587,1,0),(490013521,1,0),(490013000,1,0),
        (490704602,1,0),(490013128,1,0),(490013157,1,0),(490014233,1,0),(490013872,1,0),
        (10306033,1,2),(10307652,1,2),(490703917,1,2),(490704392,1,2),(490013701,1,2),
        (490011478,1,2),(490011805,1,2),(490012999,1,2),(490013127,1,2),(490703099,1,2),
        (10307590,1,4),(10300886,1,4),(8272,1,4),(8376,1,4),(8247,1,4),
        (10307420,1,4),(490703079,1,4),(490010242,1,4),(2749403,1,4),(2749501,1,4),
        (2682582,1,4),(2749535,1,4),(2749911,1,4),(10002090,1,4),(10002197,1,4),
        (10002586,1,4),(490000338,1,4)
    };
    internal const uint ExtraMaterial = 3330;
    internal const int SuperStarryStones = 4;

    internal static Family Classify(uint gate, uint dungeon, int difficulty)
    {
        if (gate == 49 && dungeon == SuperStarryDungeon && difficulty == 4) return Family.SuperStarry;
        if (TayberrsDungeons.Contains(dungeon) && gate == 45 && difficulty == 2) return Family.Tayberrs;
        if (gate == 49 && dungeon == DawnFractureDungeons[0] && difficulty == 3) return Family.DawnFracture;
        if (gate == 49 && dungeon is >= 7320 and <= 7336) return Family.Assault;
        if (TimeRifts.Any(x => x.Gate == gate && x.Dungeon == dungeon) && difficulty == 2) return Family.TimeRift;
        return Family.None;
    }

    // The reference checks every known pass against the player's inventory;
    // it never guesses a pass from the dungeon id alone. Keep this explicit
    // so a caller cannot silently charge the wrong ticket type.
    internal static uint? FirstHeld(IEnumerable<uint> accepted, IReadOnlyDictionary<uint,int> held)
    {
        foreach (uint id in accepted)
            if (held.TryGetValue(id, out int count) && count > 0) return id;
        return null;
    }

    internal readonly record struct RiftCharge(uint Item,int Count,int Stones,bool MaterialFallback);

    // Pure aggregate-count oracle for the reference payment order. A real
    // caller must additionally exclude locked/expired/special-slot stacks and
    // commit the chosen complete debit in the same state transaction.
    internal static RiftCharge? SuperStarryCharge(IReadOnlyDictionary<uint,int> held)
    {
        int StoneCount() => SuperStarryStoneItems.Sum(id => held.TryGetValue(id,out int n) ? Math.Max(0,n) : 0);
        foreach (var pass in SuperStarryPasses)
            if (held.TryGetValue(pass.Item,out int owned) && owned >= pass.Count &&
                StoneCount() >= pass.Stones)
                return new(pass.Item,pass.Count,pass.Stones,false);
        if (held.TryGetValue(ExtraMaterial,out int material) && material >= 40)
            return new(ExtraMaterial,40,0,true);
        return null;
    }

    internal static RiftCharge? TayberrsCharge(uint dungeon,IReadOnlyDictionary<uint,int> held)
    {
        if(!TayberrsDungeons.Contains(dungeon)) throw new ArgumentOutOfRangeException(nameof(dungeon));
        uint? pass=FirstHeld(TayberrsPasses,held);
        if(pass.HasValue)return new(pass.Value,1,0,false);
        uint material=dungeon==5349u?10158700u:10158964u;
        int count=dungeon==5349u?6:1;
        return held.TryGetValue(material,out int owned)&&owned>=count
            ?new(material,count,0,true):null;
    }

    internal static string SelfTest()
    {
        static void Check(bool ok,string name)
        { if(!ok) throw new InvalidOperationException("rift-admission-selftest FAIL "+name); }
        Check(TayberrsDungeons.Length == 3 && TayberrsDungeons.Distinct().Count() == 3, "tayberrs-dungeons");
        Check(TayberrsPasses.Length == 5 && TayberrsPasses.Distinct().Count() == 5, "tayberrs-passes");
        foreach(uint d in TayberrsDungeons)
            Check(Classify(45,d,2) == Family.Tayberrs && Classify(49,d,2) != Family.Tayberrs, "tayberrs-gate");
        Check(TayberrsDungeons.All(IsTayberrsFormal) && !IsTayberrsFormal(291100321u) && !IsTayberrsFormal(7191u), "formal-set");
        Check(StoryEntry.At(35,2) is { Id:45 }, "worldmap-gate-45");
        Check(StoryEntry.Linked(291100320u) is { Gate:45, Level:95, Party:0, Fatigue:10, FixedDifficulty:2, StartCost:10, LockQuest:0 } normalDoor &&
              normalDoor.Active.Length == 0 && normalDoor.Finished.Length == 0, "party-wdm-door");
        foreach (uint dungeon in new[] { 291100322u, 5349u })
            Check(StoryEntry.Linked(dungeon) is { Gate:45, Level:95, Party:1, Fatigue:10, FixedDifficulty:2, StartCost:10, LockQuest:0 } soloDoor &&
                  soloDoor.Active.Length == 0 && soloDoor.Finished.SequenceEqual(new[] { 6116u }), "restricted-wdm-door-" + dungeon);
        foreach (uint dungeon in TayberrsDungeons)
            Check(StoryEntry.NoCombatExp(dungeon) && StoryEntry.NoResultCard(dungeon),
                "unported-economy-guard-" + dungeon);
        CharRow GateRow(int level, bool clear6116) =>
            new(32101, "tayberrs-gate-selftest", 0, "GateSelfTest", level, 0,
                clear6116 ? "{\"completed_quests\":[6038,6116]}" : "{\"completed_quests\":[6038]}");
        GameSession GateSession(CharRow row) =>
            new() { Selected = row, Account = row.AccountId, Town = 35, Area = 2, Phase = "Town" };
        Check(StoryEntry.Check(GateSession(GateRow(95, false)), StoryEntry.Linked(291100320u)!, 1, 2) is null,
            "party-door-open-without-6116");
        Check(StoryEntry.Check(GateSession(GateRow(94, true)), StoryEntry.Linked(291100320u)!, 1, 2) == "level",
            "party-door-level-94");
        Check(StoryEntry.Check(GateSession(GateRow(95, false)), StoryEntry.Linked(291100322u)!, 1, 2) == "pass",
            "solo-door-needs-6116");
        Check(StoryEntry.Check(GateSession(GateRow(95, true)), StoryEntry.Linked(5349u)!, 1, 2) is null,
            "guide-door-open-with-6116");
        Check(StoryEntry.Check(GateSession(GateRow(95, true)), StoryEntry.Linked(291100322u)!, 2, 2) == "party",
            "solo-door-party-limit");
        var wrongArea = GateSession(GateRow(95, true)); wrongArea.Area = 1;
        Check(StoryEntry.Check(wrongArea, StoryEntry.Linked(5349u)!, 1, 2) == "gate", "wrong-area");
        Check(DawnFracturePasses.Length == 5 && DawnFracturePasses.Distinct().Count() == 5, "dawn-passes");
        Check(AssaultPasses.Length == 2 && AssaultPasses.Distinct().Count() == 2, "assault-passes");
        Check(TimeRifts.Length == 5 && TimeRifts.All(x => Classify(x.Gate,x.Dungeon,2) == Family.TimeRift), "time-rifts");
        Check(Classify(SuperStarryGate,SuperStarryDungeon,4) == Family.SuperStarry, "super-starry");
        Check(Classify(SuperStarryGate,7542,4) != Family.SuperStarry, "normal-does-not-borrow-super-ticket");
        Check(ExtraMaterial == 3330 && SuperStarryStones == 4, "super-starry-stones");
        Check(SuperStarryPasses.Length == 62 && SuperStarryPasses.Select(x=>x.Item).Distinct().Count() == 62, "super-starry-62");
        Check(SuperStarryPasses.Count(x=>x.Stones==0)==35 && SuperStarryPasses.Count(x=>x.Stones==2)==10 && SuperStarryPasses.Count(x=>x.Stones==4)==17, "super-starry-groups");
        Check(SuperStarryPasses.All(x=>x.Count==1) && SuperStarryPasses[0].Item==10310199 &&
              SuperStarryPasses.Single(x=>x.Item==10307420).Stones==4, "super-starry-known-options");
        Check(!SuperStarryPasses.Any(x=>x.Item==10161613), "super-starry-exception");
        Check(SuperStarryStoneItems.SequenceEqual(new uint[]{490013823,10305821}), "super-starry-stone-items");
        var held = new Dictionary<uint,int> { [10309332] = 1, [490013879] = 2 };
        Check(FirstHeld(TayberrsPasses,held) == 10309332, "ticket-held");
        Check(FirstHeld(TayberrsPasses,new Dictionary<uint,int>()) == null, "ticket-none-no-fallback");
        var full = new Dictionary<uint,int> { [10310199]=1 };
        Check(SuperStarryCharge(full) is {Item:10310199,Stones:0,MaterialFallback:false}, "super-first-full-pass");
        var two = new Dictionary<uint,int> { [10306033]=1, [490013823]=1, [10305821]=1 };
        Check(SuperStarryCharge(two) is {Item:10306033,Stones:2,MaterialFallback:false}, "super-mixed-two-stones");
        var shortStones = new Dictionary<uint,int> { [10306033]=1, [490013823]=1 };
        Check(SuperStarryCharge(shortStones) is null, "super-short-stones-no-partial-debit");
        var four = new Dictionary<uint,int> { [10307420]=1, [490013823]=2, [10305821]=2 };
        Check(SuperStarryCharge(four) is {Item:10307420,Stones:4}, "super-four-stones");
        var fallback = new Dictionary<uint,int> { [3330]=40 };
        Check(SuperStarryCharge(fallback) is {Item:3330,Count:40,Stones:0,MaterialFallback:true}, "super-material-fallback");
        Check(SuperStarryCharge(new Dictionary<uint,int> { [3330]=39 }) is null, "super-short-fallback");
        foreach(uint dungeon in TayberrsDungeons)
            Check(TayberrsCharge(dungeon,new Dictionary<uint,int>{[10309332]=1}) is {Item:10309332,Count:1,MaterialFallback:false},"tayberrs-pass-before-material");
        Check(TayberrsCharge(5349,new Dictionary<uint,int>{[10158700]=6}) is {Item:10158700,Count:6,MaterialFallback:true},"tayberrs-guide-material");
        Check(TayberrsCharge(5349,new Dictionary<uint,int>{[10158700]=5}) is null,"tayberrs-guide-short");
        Check(TayberrsCharge(291100320,new Dictionary<uint,int>{[10158964]=1}) is {Count:1,MaterialFallback:true},"tayberrs-normal-material");
        Check(TayberrsCharge(291100322,new Dictionary<uint,int>{[10158964]=1}) is {Count:1,MaterialFallback:true},"tayberrs-solo-material");
        Check(TayberrsCharge(291100320,new Dictionary<uint,int>{[10158700]=6}) is null,"tayberrs-material-not-shared-between-modes");
        string stateTest=CharStore.TayberrsRiftSelfTest();
        Check(stateTest.Contains(" PASS "),"tayberrs-entry-selftest");
        string roomTest=RiftRoomCatalog.SelfTest();
        Check(roomTest.Contains(" PASS "),"rift-room-catalog-selftest");
        string wireTest=TayberrsWireCatalog.SelfTest();
        Check(wireTest.Contains(" PASS "),"tayberrs-wire-selftest");
        string n29Test=Packets.TayberrsRoomsSelfTest();
        Check(n29Test.Contains(" PASS "),"tayberrs-n29-selftest");
        string dropTest=GameServer.TayberrsDropSelfTest();
        Check(dropTest.Contains(" PASS "),"tayberrs-drop-selftest");
        string cardPolicyTest=TayberrsMaterialCardPolicy.SelfTest();
        Check(cardPolicyTest.Contains(" PASS "),"tayberrs-card-policy-selftest");
        string cardStoreTest=CharStore.TayberrsRewardStoreSelfTest();
        Check(cardStoreTest.Contains(" PASS "),"tayberrs-reward-store-selftest");
        string lordTest=TayberrsLordRewardPolicy.SelfTest();
        Check(lordTest.Contains(" PASS "),"tayberrs-lord71-policy-selftest");
        return "rift-admission-selftest PASS tayberrs5 dawn5 assault2 time5 super-starry4 reference-only | "+stateTest+" | "+roomTest+" | "+wireTest+" | "+n29Test+" | "+dropTest+" | "+cardPolicyTest+" | "+cardStoreTest+" | "+lordTest;
    }
}
