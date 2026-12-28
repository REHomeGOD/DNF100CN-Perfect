#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using static FreshRoot.SirocoQuestChain;

namespace FreshRoot;

// CN100 GuildDungeon. The eight layouts have separate map IDs. The first
// room is index zero of each layout. Maze passes directly into N28[7].
internal static partial class GuildDungeonCN
{
    internal static bool Is(uint dungeon) => dungeon is 8500 or 8503 or 8504 or 8505 or 8507 or 8508;

    internal static Layout? Find(uint dungeon, int maze) => LayoutsByKey.GetValueOrDefault((dungeon,maze));

    internal static Layout? Pick(uint dungeon, Random random) =>
        Find(dungeon, dungeon == 8500 ? random.Next(3) : 0);

    internal static bool CanMove(uint from, uint to) =>
        Neighbors.TryGetValue(from,out var cells) && Array.IndexOf(cells,to) >= 0;

    internal static bool OnRoute(GameSession s) =>
        s.SpecialRunKind == 0 && s.SpecialRunPartyId == 0 && s.SirocoChainQuest == 0 &&
        s.Selected is {} member && member.AccountId == s.Account && s.DungeonEnteredAt != default &&
        s.ActiveDungeonRoute is {Quest:0} route && route.Dungeon == s.DungeonId &&
        Find(s.DungeonId,route.Maze) is {} pvf && pvf.First == route.First && pvf.Boss == route.Boss &&
        pvf.Rooms.Any(room => room.Id == s.MapId) && CurrentRoom(route,s) != null;

    // All 386 MAP slots use relative level +0. Keep the DGN basis in the
    // catalog. Both the N29 and defeat/EXP paths use the current character
    // level for [mob level charac level replace flag] 1.
    internal static (ushort,uint,byte,byte,byte,byte)[] Monsters(GameSession s,uint map)
    {
        var slots = Packets.BaseRoomMonsters(map);
        if (!Neighbors.ContainsKey(map) || !Is(s.DungeonId) || s.Selected is not {} row) return slots;
        byte level = checked((byte)row.Level);
        return slots.Select(m => (m.Item1,m.Item2,level,m.Item4,m.Item5,m.Item6)).ToArray();
    }

    internal static byte[] Map(GameSession s,uint map,HashSet<uint>? dead)
    {
        if (dead == null) s.KilledByMap.TryGetValue(map,out dead);
        return Packets.StartMap(map,523124044u,dead,placements:Monsters(s,map));
    }

    // The actor and object reports describe the same mechanism. Keep them
    // separate, so receiving one never fabricates the other, XP or a drop.
    internal static uint ObjectFor(uint map) => map switch
    {
        33952 => 74030,            // Ghost/Proc.act checks the fire symbol
        33971 => 73000,            // Chilling_Ghost dies below two ice blocks
        33982 or 33984 => 74090,   // Dummy/Proc.act and Defence_obj_Last2.act
        _ => 0
    };

    private static bool RoomDone(GameSession s,uint map)
    {
        s.KilledByMap.TryGetValue(map,out var dead);
        bool broken = ObjectFor(map) is >0 and var code && s.DestroyedQuestObjects.ContainsKey((map,code));
        foreach(var actor in Packets.BaseRoomMonsters(map))
        {
            if (dead?.Contains(actor.Item1) == true) continue;
            // The tower checks 56042 and immediately disappears without
            // it. This MAP has no such placement. It is never a kill target.
            if (map == 33933 && actor.Item2 == 63758) continue;
            if (broken && (map,actor.Item2) is (33952,65716) or (33971,71103)
                    or (33982,70704) or (33984,70704)) continue;
            return false;
        }
        return true;
    }

    // The two side wards do not share a flag. Clearing either twice cannot
    // open the other. The gate itself is in 33985; allow retreat from it.
    private static bool BothWards(GameSession s) => RoomDone(s,33982) && RoomDone(s,33984);

    internal static bool CanMove(GameSession s,uint to) =>
        OnRoute(s) && s.Phase == "Dungeon" && !s.SettlementStarted && !s.SettlementPublished &&
        !s.PlayerDead && CanMove(s.MapId,to) && RoomDone(s,s.MapId) &&
        (to != 33981 || BothWards(s));

    internal static bool Won(GameSession s) =>
        OnRoute(s) && !s.PlayerDead && s.ActiveDungeonRoute!.Boss == s.MapId &&
        (s.DungeonId != 8508 || BothWards(s)) &&
        Packets.BaseRoomMonsters(s.MapId).Any(m => m.Item4 == 3) && RoomDone(s,s.MapId);
}

public sealed partial class GameServer
{
    // Called before the ordinary quest object path in C39. A false result
    // lets only a live, known monster through the existing combat path.
    private async Task<bool> HandleGuildDungeonReportAsync(Stream stream,GameSession s,byte[] body)
    {
        if (!CurrentPlayer(s) || !GuildDungeonCN.OnRoute(s) || s.PlayerDead ||
            s.SettlementStarted || s.SettlementPublished || s.Phase != "Dungeon" || body.Length < 4)
            return true;
        uint id = BitConverter.ToUInt32(body,0);
        if (QuestObjects.IsObjectReport(body))
        {
            if (id != 0 && id == GuildDungeonCN.ObjectFor(s.MapId))
                s.DestroyedQuestObjects[(s.MapId,id)] = 1;
            return true;
        }
        if (body.Length < 47 || !CombatDeathFrame.ActorFlag(body) || id > ushort.MaxValue) return true;
        var actor = Packets.BaseRoomMonsters(s.MapId).FirstOrDefault(m => m.Item1 == id);
        // 首领被场景收走而没有击杀者时不算通关。
        if (actor.Item2 == 0 || actor.Item4 == 3 && CombatDeathFrame.UnownedExit(body) &&
            (body.Length == 70 || AwakeningTrial.DeathFrame(body))) return true;
        // Both dummies have no attack AI and self-destruct in Proc.act.
        // They stay in the native actor vector, but never earn kill rewards.
        // 33952 的 417 号只在机关 74030 毁掉后由场景收走，33971 的 71103 同为场景物。
        bool sceneActor = s.DungeonId == 8505 && s.MapId == 33952 && id == 417 && actor.Item2 == 65716 &&
            s.DestroyedQuestObjects.ContainsKey((33952u,74030u)) &&
            AwakeningTrial.DeathFrame(body) && CombatDeathFrame.UnownedExit(body);
        if (!sceneActor && (s.MapId,actor.Item2) is not
            ((33933,63758) or (33971,71103) or (33982,70704) or (33984,70704)))
            return false;
        if (!s.KilledByMap.TryGetValue(s.MapId,out var dead))
            s.KilledByMap[s.MapId] = dead = new();
        dead.Add(id);
        await SendAsync(stream,s,0,38,Packets.GroundDeath((ushort)id,0,[]),"guild-dummy38");
        return true;
    }
}

internal static partial class GuildDungeonCN
{
    private static readonly Dictionary<(uint Dungeon,int Maze),Layout> LayoutsByKey = new()
    {
        [(8500,0)] = new(0,8500,33900,33907,0,
            [new(33900,1,5,false),new(33901,1,3,false),new(33902,0,3,false),new(33903,2,3,false),new(33904,0,2,false),new(33905,2,2,false),new(33906,1,2,false),new(33907,1,0,false),new(33908,1,1,false),new(33909,1,4,false)],0),
        [(8500,1)] = new(0,8500,33911,33910,0,
            [new(33911,4,2,false),new(33910,0,0,false),new(33912,4,1,false),new(33913,3,1,false),new(33914,2,1,false),new(33915,1,1,false),new(33916,0,1,false)],1),
        [(8500,2)] = new(0,8500,33918,33917,0,
            [new(33918,0,2,false),new(33917,4,0,false),new(33919,0,1,false),new(33920,1,1,false),new(33921,2,1,false),new(33922,3,1,false),new(33923,4,1,false)],2),
        [(8503,0)] = new(0,8503,33930,33934,0,
            [new(33930,4,0,false),new(33931,3,0,false),new(33932,2,0,false),new(33933,1,0,false),new(33934,0,0,false)],0),
        [(8504,0)] = new(0,8504,33940,33944,0,
            [new(33940,0,0,false),new(33941,1,0,false),new(33942,2,0,false),new(33943,3,0,false),new(33944,4,0,false)],0),
        [(8505,0)] = new(0,8505,33950,33954,0,
            [new(33950,0,5,false),new(33951,0,4,false),new(33952,0,3,false),new(33953,0,1,false),new(33954,0,0,false),new(33955,0,2,false)],0),
        [(8507,0)] = new(0,8507,33970,33974,0,
            [new(33970,3,1,false),new(33971,2,1,false),new(33972,1,1,false),new(33973,0,1,false),new(33974,0,0,false)],0),
        [(8508,0)] = new(0,8508,33980,33981,0,
            [new(33980,1,3,false),new(33981,1,0,false),new(33982,0,1,false),new(33983,1,2,false),new(33984,2,3,false),new(33985,1,1,false),new(33986,2,1,false),new(33987,0,2,false),new(33988,2,2,false),new(33989,0,3,false)],0),
    };

    private static readonly Dictionary<uint,uint[]> Neighbors = new()
    {
        [33900] = [33909],
        [33901] = [33903,33902,33909],
        [33902] = [33901,33904],
        [33903] = [33905,33901],
        [33904] = [33906,33902],
        [33905] = [33906,33903],
        [33906] = [33905,33908,33904],
        [33907] = [33908],
        [33908] = [33907,33906],
        [33909] = [33901,33900],
        [33911] = [33912],
        [33910] = [33916],
        [33912] = [33913,33911],
        [33913] = [33912,33914],
        [33914] = [33913,33915],
        [33915] = [33914,33916],
        [33916] = [33915,33910],
        [33918] = [33919],
        [33917] = [33923],
        [33919] = [33920,33918],
        [33920] = [33921,33919],
        [33921] = [33922,33920],
        [33922] = [33923,33921],
        [33923] = [33917,33922],
        [33930] = [33931],
        [33931] = [33930,33932],
        [33932] = [33931,33933],
        [33933] = [33932,33934],
        [33934] = [33933],
        [33940] = [33941],
        [33941] = [33942,33940],
        [33942] = [33943,33941],
        [33943] = [33944,33942],
        [33944] = [33943],
        [33950] = [33951],
        [33951] = [33952,33950],
        [33952] = [33955,33951],
        [33953] = [33954,33955],
        [33954] = [33953],
        [33955] = [33953,33952],
        [33970] = [33971],
        [33971] = [33970,33972],
        [33972] = [33971,33973],
        [33973] = [33972,33974],
        [33974] = [33973],
        [33980] = [33989],
        [33981] = [33985],
        [33982] = [33987],
        [33983] = [33988,33987],
        [33984] = [33988],
        [33985] = [33986,33981],
        [33986] = [33985,33988],
        [33987] = [33983,33982,33989],
        [33988] = [33986,33983,33984],
        [33989] = [33980,33987],
    };
}

public static partial class Packets
{
    private static void LoadGuildDungeonRooms(Dictionary<uint,ExtendedRoom> rooms)
    {
        // [monster] order is the client placement index. Negative codes denote [boss].
        // No MAP here defines [monster team], [ai character] or a phase trigger.
        void Add(uint map,byte x,byte y,int first,int[] codes)
        {
            var actors = codes.Select((code,i) => new long[]{first+i,Math.Abs(code),86,code<0 ? 3 : 0,0,255}).ToArray();
            rooms.Add(map,new ExtendedRoom(map,x,y,actors,Enumerable.Range(first,codes.Length).ToArray(),
                Indexes:Enumerable.Range(0,codes.Length).ToDictionary(i=>first+i,i=>(uint)i)));
        }
        Add(33900,1,5,402,[65724,65724,65724,65724,65724]);
        Add(33901,1,3,407,[65722,65722,65722,65722,65722,65719,65719,65719,65722,58534]);
        Add(33902,0,3,417,[65719,65719,65719,65719,65720,65720,65720,65720,65719]);
        Add(33903,2,3,426,[65725,65725,65725,65725,65721,65721,65721,65721]);
        Add(33904,0,2,434,[65719,65719,65719,65726,65724,65724,65724,65724,65724]);
        Add(33905,2,2,443,[65722,65722,65722,65722,58534,65726,65724,65724,65724,65724]);
        Add(33906,1,2,453,[65725,65725,65725,65725,65726,65724,65724,65724,65725,65725]);
        Add(33907,1,0,463,[-65727,65721,65721,65721,65721,65725,65725]);
        Add(33908,1,1,470,[65721,65721,65721,65721,65719,65719,65719,65719,65719,65719,65719]);
        Add(33909,1,4,481,[65721,65721,65721,65721,65721,65724,65724,65724,65724,65724,65724]);
        Add(33911,4,2,402,[65721,65725,65721,65725,65721]);
        Add(33910,0,0,407,[-65727,63754,63754,63754,63754,63754,63754,63754,63754,63754]);
        Add(33912,4,1,417,[65719,65719,65719,65720,65720,65720]);
        Add(33913,3,1,423,[65720,65720,65720,65724,65724,65724,65724,65724,65724,65724,65726]);
        Add(33914,2,1,434,[65721,65721,65725,65725,65725,65721,65725,65725,65721]);
        Add(33915,1,1,443,[65722,65722,65722,65722,65722,58534,65722]);
        Add(33916,0,1,450,[63754,63754,63754,63754,63754,65724,65724,63754,65724,65724,65724]);
        Add(33918,0,2,402,[65725,65721,65725,65721,65721]);
        Add(33917,4,0,407,[-65727,63757,63757,63757,63757,63760,63760]);
        Add(33919,0,1,414,[65719,65719,65719,65720,65720,65720]);
        Add(33920,1,1,420,[65725,65725,65725,65725,65721,65721,65721,65721]);
        Add(33921,2,1,428,[65721,65725,65725,65725,65721,65725,65721,65721,65726]);
        Add(33922,3,1,437,[63760,63760,63757,63757,63757,63757]);
        Add(33923,4,1,443,[65719,65719,65719,65720,65720,65720,63757,63757,63757]);
        Add(33930,4,0,402,[63760,63760,63760,63760,63760,63760,63760]);
        Add(33931,3,0,409,[63760,63760,63760,63760,63760,63760,63757,63757,63757,63757,63757,63757,63757,63757]);
        Add(33932,2,0,423,[59529]);
        Add(33933,1,0,424,[59526,63760,63760,63760,63760,63757,63757,63757,63758,63757,63757,63757,63763,63763,63763,63763,63763,63763,63763,63763,63763,63763,63763,63763,63763,63763,63763,63763,63763,63763,63763,63763,63763]);
        Add(33934,0,0,457,[-63759]);
        Add(33940,0,0,402,[63754,63754,63754,63754,63754,63754,63754,63754,63754,63754,63754,63754]);
        Add(33941,1,0,414,[63756,63756,63756,63756,63756,63756,63756,63756,63756,63756,63756,63756,63756,63756,63756,63754,63754,63754,63754,63754,63754,63754,63754,63754,63754,63754,63754,63754,63754,63754,63754,63754]);
        Add(33942,2,0,446,[59527,63754,63754,63754,63754,63754,63754,63754]);
        Add(33943,3,0,454,[59528]);
        Add(33944,4,0,455,[-63762]);
        Add(33950,0,5,402,[65713,65713,65713,65713,65713]);
        Add(33951,0,4,407,[65713,65713,65713,65713,65713,65713,65713,65713,65713,65713]);
        Add(33952,0,3,417,[65716]);
        Add(33953,0,1,418,[58535,58535,58535]);
        Add(33954,0,0,421,[-65717]);
        Add(33955,0,2,422,[65714,65714,65714,65715,65715,65715]);
        Add(33970,3,1,402,[71102,71102,71102,71102,71102]);
        Add(33971,2,1,407,[71103,71104,71104]);
        Add(33972,1,1,410,[57070]);
        Add(33973,0,1,411,[57071,57072]);
        Add(33974,0,0,413,[-71101]);
        Add(33980,1,3,402,[65728,65728,65728,65728]);
        Add(33981,1,0,406,[-65718]);
        Add(33982,0,1,407,[58537,70704]);
        Add(33983,1,2,409,[65728,65728,65722,65722,65722,65722,65722,65719,65719,65719,65719,65719,65719]);
        Add(33984,2,3,422,[58536,70704]);
        Add(33985,1,1,424,[]);
        Add(33986,2,1,424,[]);
        Add(33987,0,2,424,[65720,65720,65720,65720,65728,65728,65728,65728,65728]);
        Add(33988,2,2,433,[58538]);
        Add(33989,0,3,434,[65722,65722,65722,65722,58539,65722,65722]);
    }
}
