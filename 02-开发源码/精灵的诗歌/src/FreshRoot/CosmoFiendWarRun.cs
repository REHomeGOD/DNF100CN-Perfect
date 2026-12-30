using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// CN100 etc/raid/fiendwar_kr/fiendwar.etc. 5346 and 400000016 are separate legacy maps.
public sealed partial class CosmoFiendWarRun
{
    public const byte Kind = 12;
    public const long EntryCostItem = 10306760L; // 微型粒子加速器
    public const long EntryCostItemGuide = 10309054L;
    public const int EntryCostCount = 1;
    public const int DailyEntryCap = 1;
    public const int WeeklyClearCap = 2;
    public const int MinLevel = 95;
    public const int MemberMax = 8;
    public const int TotalSeconds = 3600;
    public const int CoinLimit = 4;
    public const int GuideSeconds = 1800;
    public static int CoinCap(uint dungeon) => dungeon is 291100339 or 291100364 ? 8 : CoinLimit;
    public static bool IsClassicRaid(uint id) => IsRaidMap(id) || IsGuideMap(id);

    public static bool IsRaidMap(uint id) => id is >= 291100339u and <= 291100364u;
    public static bool IsGuideMap(uint id) => id is >= 5350u and <= 5358u;
    public static bool IsSoloMap(uint id) => id == 5346u;
    public static bool IsNormalSpaceMap(uint id) => id == 400000016u;
    public static bool IsCosmoFiendDungeon(uint id) => IsRaidMap(id) || IsGuideMap(id) || IsSoloMap(id) || IsNormalSpaceMap(id);
    public static bool IsBossDungeon(uint id) => id is 291100339u or 291100364u or 5356u or 5346u or 400000016u;

    public uint Id;
    internal RaidAdmission Admission;
    public bool Finished;
    public bool Failed;
    public DateTimeOffset StartedAt;
    public DateTimeOffset ExpiresAt;
    public readonly ClearedMaps Cleared = new();
    public readonly Dictionary<uint, byte> Symbols = new();
    public int CoinsUsed;
    // Only the ordinary solo raid has explicit per-map caps (4 or 8).
    // Returning to an unfinished map restores its own usage, never the other side's.
    private readonly Dictionary<uint,int> _soloCoinsByDungeon=new();
    private uint _soloCoinDungeon;

    public int GuideType { get; }
    public uint FinalDungeon { get; private set; }
    private uint firstDungeon;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<uint, (uint Id, DateTimeOffset Until)> entered = new();
    private readonly HashSet<(uint Character,uint Dungeon)> credit = new();
    private readonly byte[] outposts=[0,1,2];
    private readonly byte[] barracks=[0,1,2];

    public CosmoFiendWarRun(uint leaderCharId, DateTimeOffset now, int guideType=0)
    {
        GuideType=guideType&1;
        // Assign the three PVF outpost and command centre variants once per run.
        Random.Shared.Shuffle(outposts);
        Random.Shared.Shuffle(barracks);
        Id = 0xCA0000u | (leaderCharId & 0xFFFFu);
        StartedAt = now;
        ExpiresAt = now.AddSeconds(TotalSeconds);
    }

    public void Tick(DateTimeOffset now)
    {
        if (Finished || Failed) return;
        Field?.Tick(now);
        if (now >= ExpiresAt) Failed = true;
        else if (Field?.Failed==true) { Failed=true; ExpiresAt=now; }
    }

    public uint Remaining(DateTimeOffset now)
    {
        if (Finished || Failed) return 0;
        return (uint)Math.Clamp(Math.Ceiling((ExpiresAt - now).TotalSeconds), 0, TotalSeconds);
    }

    // Empty battlefields can be crossed. A live outpost or command centre cannot.
    // Both boss areas become available only after all three command centres fall.
    internal static bool StartReachable(uint id) => Reachable(id,null);
    private static bool Reachable(uint id,ClearedMaps cleared)
    {
        if (id is 291100339 or 291100364)
            return cleared!=null && cleared.Contains(291100361) && cleared.Contains(291100362) && cleared.Contains(291100363);
        var reached=new HashSet<int> { 3,4,5 };
        bool more;
        do
        {
            more=false;
            foreach (var (d,a) in Areas)
            {
                if (!IsRaidMap(d) || a.Index>=30 || reached.Contains(a.Index) ||
                    !a.Neighbours.Any(reached.Contains)) continue;
                if (id==d) return true;
                if (a.Index is 19 or 21 or 23 or 27 or 28 or 29 && cleared?.Contains(d)!=true) continue;
                more|=reached.Add(a.Index);
            }
        } while (more);
        return false;
    }
    private bool GuideNext(uint id)
    {
        // Radar (type 0) and battery (type 1) are alternative paths. Only type 1
        // creates a fight in area 41. Both pass through 42 before the final room.
        ReadOnlySpan<uint> path=GuideType==0
            ? [5350,5351,5352,5353,5354,5358,5356]
            : [5350,5351,5352,5357,5354,5355,5358,5356];
        foreach (uint d in path) if (!Cleared.Contains(d)) return d==id;
        return false;
    }
    public bool CanEnter(uint id, DateTimeOffset now)
    {
        Tick(now);
        if (Finished || Failed) return false;
        if (Field?.Manages(id)==true) return Reachable(id,Cleared) && Field.CanEnter(id);
        if (Cleared.Contains(id)) return false;
        if (IsGuideMap(id)) return (firstDungeon==0 || IsGuideMap(firstDungeon)) &&
            now<StartedAt.AddSeconds(GuideSeconds) && GuideNext(id);
        if (IsRaidMap(id)) return (firstDungeon==0 || IsRaidMap(firstDungeon)) && Reachable(id,Cleared);
        return IsSoloMap(id) && (firstDungeon==0 || firstDungeon==id);
    }
    public byte Maze(uint id)
    {
        if (IsGuideMap(id)) return (byte)GuideType;
        return id switch
        {
            291100353 => outposts[0], 291100355 => outposts[1], 291100357 => outposts[2],
            >=291100361 and <=291100363 => barracks[id-291100361],
            // 普通格的迷宫由正在交战的敌军或怪物决定。
            _ => Field?.Maze(id) ?? 0
        };
    }
    public SpecialDungeons.Layout Layout(uint id)
    {
        if (!Areas.TryGetValue(id,out var a)) return SpecialDungeons.Find(id);
        var cells=a.Mazes[Maze(id)];
        return new(id,cells[0],cells[^1],cells.Select((m,x)=>new SpecialDungeons.Room(m,(byte)x,0)).ToArray());
    }
    public (uint MapId,int Index) RoomAt(uint id,byte x,byte y)
    {
        if (!Areas.TryGetValue(id,out var area)) return Packets.RoomAt(id,x,y);
        var cells=area.Mazes[Maze(id)];
        return y==0 && x<cells.Length ? (cells[x],(int)x) : (0u,-1);
    }
    public bool Enter(uint id,uint character,DateTimeOffset now)
    {
        if (character==0 || !CanEnter(id,now)) return false;
        bool roaming=Field?.Manages(id)==true;
        if (roaming)
        {
            if (!Field.Join(id,character,now,Areas[id].Seconds)) return false;
            // 敌军会再次占领同一格，每次进场都重新认定通关。
            credit.Remove((character,id));
            entered.TryRemove(character,out _);
        }
        if (firstDungeon==0)
        {
            firstDungeon=id;
            if (IsGuideMap(id)) ExpiresAt=StartedAt.AddSeconds(GuideSeconds);
        }
        if (!entered.TryGetValue(character,out var old) || old.Id!=id)
            entered[character]=(id,Areas.TryGetValue(id,out var area) ? now.AddSeconds(area.Seconds) : ExpiresAt);
        if (!Inside(id,character,now)) return false;
        if (IsRaidMap(id) && SoloPlanets && Admission.Members[0].Id==character && _soloCoinDungeon!=id)
        {
            if (_soloCoinDungeon!=0) _soloCoinsByDungeon[_soloCoinDungeon]=CoinsUsed;
            CoinsUsed=_soloCoinsByDungeon.GetValueOrDefault(id);
            _soloCoinDungeon=id;
        }
        return true;
    }
    // 7004：fiendwar.etc 在敌军进入基地前 5 秒发出警告。以战场上实际的敌军为准。
    internal bool BaseAlert => Field?.BaseAlert==true;
    internal bool BaseDefended => !BaseAlert && Finished && !Failed &&
        Admission is {Paid:EntryCostItem,Paths:RaidPath.FiendWarRaid} &&
        Cleared.Contains(291100339) && Cleared.Contains(291100364);

    public void Leave(uint character)
    {
        entered.TryRemove(character,out _);
        Field?.Leave(character,DateTimeOffset.UtcNow);
    }
    public bool Inside(uint id,uint character,DateTimeOffset now) =>
        entered.TryGetValue(character,out var entry) && entry.Id==id &&
        (Field?.Manages(id)==true ? !Finished && Field.Inside(id,character,now) : Cleared.Contains(id) || now<entry.Until && CanEnter(id,now));
    public bool Credited(uint id,uint character) => credit.Contains((character,id));
    public bool MarkCleared(uint id,uint character,DateTimeOffset now)
    {
        if (!Inside(id,character,now) || !credit.Add((character,id))) return false;
        entered.TryRemove(character,out _);
        if (Field?.Manages(id)==true ? !Field.Complete(id,now) : !Cleared.Add(id)) return false;
        clearedOn[id]=now;
        CoinsUsed=0;
        if (id is 5356 or 5346 || Cleared.Contains(291100339) && Cleared.Contains(291100364))
        {
            Finished=true;
            FinalDungeon=id;
        }
        return true;
    }
    public bool CompletedAt(uint dungeon) => Finished && !Failed && FinalDungeon==dungeon;

    public byte[] TimerPacket(DateTimeOffset now)
    {
        Tick(now);
        var p = new List<byte> { 0 };
        Wire.PutU32(p, 0);
        Wire.PutU32(p, (uint)Math.Max(0, ExpiresAt.ToUnixTimeSeconds()));
        Wire.PutU32(p, Remaining(now));
        return p.ToArray();
    }

    public static byte[] CostPacket(ushort charId, bool ready, long itemCount)
    {
        var p = new List<byte>();
        Wire.PutU32(p, 1);
        Wire.PutU16(p, charId);
        p.Add(ready ? (byte)1 : (byte)0);
        Wire.PutU16(p, (ushort)Math.Clamp(itemCount, 0, 65535));
        return p.ToArray();
    }

}
