#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

// 战场计时与多个队员的连接会同时读写，整份替换才不会读到一半。
public sealed class ClearedMaps : IEnumerable<uint>
{
    private ImmutableHashSet<uint> maps=ImmutableHashSet<uint>.Empty;
    public bool Contains(uint id) => Volatile.Read(ref maps).Contains(id);
    public bool Add(uint id) => ImmutableInterlocked.Update(ref maps,m=>m.Add(id));
    public bool Remove(uint id) => ImmutableInterlocked.Update(ref maps,m=>m.Remove(id));
    public IEnumerator<uint> GetEnumerator() => Volatile.Read(ref maps).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

// etc/raid/fiendwar_kr/fiendwar.etc [RAID PHASE] 的推进规则，只用于正式攻坚。
// 敌军沿三路推进，走到 3/4/5 即攻坚失败；交战中的一格暂停推进，放弃或超时则立即前进。
internal sealed class FiendField
{
    internal readonly record struct Unit(uint Serial,byte Kind);
    internal sealed record View(IReadOnlyDictionary<byte,Unit> Enemies,IReadOnlyDictionary<byte,Unit> Monsters,
        IReadOnlyDictionary<(byte Area,byte Kind),(uint End,uint Seconds)> Timers,
        IReadOnlyDictionary<byte,long> Warnings,IReadOnlyDictionary<uint,uint> States);
    private enum Side { Enemy, Monster, Facility }
    private sealed class Fight
    {
        internal Side Side; internal uint Serial; internal bool Done, Expired;
        internal DateTimeOffset Reserved; internal DateTimeOffset? Until;
        internal readonly HashSet<uint> Inside=new();
        internal bool Open => !Done && !Expired;
    }
    private sealed class Cell
    {
        internal int Lane=-1, Step=-1; internal uint Dungeon; internal byte Area, LastMaze;
        internal Unit? Enemy, Monster; internal Fight? Fight;
        internal DateTimeOffset? Due; internal int Seconds; internal bool Warned; internal TimeSpan? Frozen;
    }
    private sealed class Lane
    {
        internal bool Outpost=true, Centre=true, CreateWarned;
        internal DateTimeOffset? Create, Restore, Retry; internal int RetryAt;
    }

    private static readonly int[][] Routes=[[24,20,14,9,10,6,3],[25,16,11,7,4],[26,22,18,13,12,8,5]];
    private static readonly int[] Outposts=[19,21,23], Centres=[27,28,29], Forward=[14,16,18], Rear=[24,25,26], Revival=[20,25,22];
    // [ENEMY CREATE RATE]：1～3 各三成，4 为一成。种类依次对应地下城的前四张迷宫，怪物 1、2 对应后两张。
    private static readonly int[] Rates=[30000,30000,30000,10000];
    internal const int CreateSeconds=300, RestoreSeconds=720, MonsterSeconds=90, WarningSeconds=5;
    private const int ReserveSeconds=180;

    private readonly object gate=new();
    private readonly Dictionary<int,Cell> cells=new();
    private readonly Lane[] lanes=[new(),new(),new()];
    private readonly ClearedMaps cleared;
    private readonly Random random;
    private readonly Dictionary<byte,long> warnings=new();
    private DateTimeOffset clock;
    private DateTimeOffset? monsters;
    private uint serial; private long warningCount;
    internal bool Failed { get; private set; }
    internal bool BossOpen { get; private set; }
    internal bool Stopped { get; private set; }
    internal bool BaseAlert { get; private set; }
    internal long Version { get; private set; }

    internal FiendField(IEnumerable<(int Area,uint Dungeon)> maps,ClearedMaps cleared,DateTimeOffset now,uint first,int? seed=null)
    {
        this.cleared=cleared; clock=now; random=seed is {} n ? new(n) : new();
        foreach (var (area,dungeon) in maps)
        {
            var cell=new Cell {Area=(byte)area,Dungeon=dungeon};
            for (int lane=0;lane<3;lane++)
            {
                int step=Array.IndexOf(Routes[lane],area);
                if (step>=0) (cell.Lane,cell.Step)=(lane,step);
                if (Outposts[lane]==area || Centres[lane]==area) cell.Lane=lane;
            }
            if (cell.Lane>=0) cells[area]=cell;
        }
        for (int lane=0;lane<3;lane++)
        {
            Create(Forward[lane],now);
            lanes[lane].Create=now.AddSeconds(CreateSeconds);
        }
        // 扣票前客户端可选任一格作为第一场；该格没有敌军时先占用一个怪物名额。
        if (cells.Values.FirstOrDefault(c=>c.Dungeon==first) is {Step:>=0,Enemy:null} start) Beast(start);
        monsters=now.AddSeconds(1);
        foreach (var cell in cells.Values) Mark(cell);
    }

    internal bool Manages(uint dungeon) { lock (gate) return Find(dungeon)!=null; }
    private Cell? Find(uint dungeon) => cells.Values.FirstOrDefault(c=>c.Dungeon==dungeon);

    internal bool CanEnter(uint dungeon)
    {
        lock (gate)
        {
            if (Failed || Find(dungeon) is not {} cell) return false;
            // 上一场的人还没离开时不开第二场。
            if (cell.Fight is {} fight) return fight.Open;
            return cell.Step>=0 ? cell.Enemy!=null || cell.Monster!=null : Alive(cell);
        }
    }
    private bool Alive(Cell cell) => Array.IndexOf(Outposts,(int)cell.Area)>=0 ? lanes[cell.Lane].Outpost : lanes[cell.Lane].Centre;

    // 选图时锁定对手，读图期间敌军不能走掉，否则房间会和战况不符。
    internal void Reserve(uint dungeon,DateTimeOffset now)
    {
        lock (gate)
        {
            Run(now);
            if (Failed || Find(dungeon) is not {Fight:null} cell) return;
            if (cell.Step>=0 && cell.Enemy==null && cell.Monster==null) Beast(cell);
            Pick(cell,now);
        }
    }
    private void Pick(Cell cell,DateTimeOffset now)
    {
        var fight=new Fight {Reserved=now.AddSeconds(ReserveSeconds)};
        if (cell.Step<0) fight.Side=Side.Facility;
        else if (cell.Enemy is {} enemy) { fight.Side=Side.Enemy; fight.Serial=enemy.Serial; cell.LastMaze=(byte)(enemy.Kind-1); }
        else { var beast=cell.Monster!.Value; fight.Side=Side.Monster; fight.Serial=beast.Serial; cell.LastMaze=(byte)(3+beast.Kind); }
        cell.Fight=fight;
        if (cell.Due is {} due) { cell.Frozen=due-now; cell.Due=null; }
        if (cell.Step<0 && lanes[cell.Lane] is {Create:{} make} lane && Source(cell.Lane)==cell.Area)
        { cell.Frozen=make-now; lane.Create=null; }
        Version++;
    }
    internal byte Maze(uint dungeon) { lock (gate) return Find(dungeon)?.LastMaze ?? 0; }

    internal bool Join(uint dungeon,uint character,DateTimeOffset now,int seconds)
    {
        lock (gate)
        {
            Run(now);
            if (Failed || Find(dungeon) is not {} cell) return false;
            if (cell.Fight==null)
            {
                if (cell.Step>=0 && cell.Enemy==null && cell.Monster==null || cell.Step<0 && !Alive(cell)) return false;
                byte loaded=cell.LastMaze;
                Pick(cell,now);
                if (cell.LastMaze!=loaded) { cell.LastMaze=loaded; Release(cell,now,retreat:false); return false; }
            }
            if (!cell.Fight!.Open) return false;
            cell.Fight.Until??=now.AddSeconds(seconds);
            cell.Fight.Inside.Add(character);
            Version++;
            return true;
        }
    }
    internal bool Inside(uint dungeon,uint character,DateTimeOffset now)
    {
        lock (gate) return Find(dungeon)?.Fight is {} fight && fight.Inside.Contains(character) &&
            (fight.Done || !Failed && !fight.Expired && now<fight.Until);
    }
    internal bool Complete(uint dungeon,DateTimeOffset now)
    {
        lock (gate)
        {
            Run(now);
            if (Failed || Find(dungeon) is not {Fight:{Open:true} fight} cell) return false;
            fight.Done=true;
            if (fight.Side==Side.Enemy && cell.Enemy?.Serial==fight.Serial) { cell.Enemy=null; cell.Frozen=null; }
            if (fight.Side==Side.Monster && cell.Monster?.Serial==fight.Serial) { cell.Monster=null; Beasts(now); }
            if (fight.Side==Side.Facility)
            {
                var lane=lanes[cell.Lane]; cell.Frozen=null;
                if (cell.Area==Outposts[cell.Lane])
                {
                    lane.Outpost=false; lane.CreateWarned=false;
                    lane.Create=lane.Centre && !Stopped ? now.AddSeconds(CreateSeconds) : null;
                    if (cells[Revival[cell.Lane]] is {Enemy:not null,Due:null,Fight:null} held) Arm(held,now);
                }
                else
                {
                    lane.Centre=false;
                    if (!lane.Outpost) lane.Create=null;
                    if (!BossOpen) lane.Restore=now.AddSeconds(RestoreSeconds);
                    if (!lanes.Any(l=>l.Centre))
                    {
                        // [MOVIE COMMAND CENTER ON] 只触发一次；首领开放后指挥所不再重建。
                        BossOpen=true;
                        foreach (var l in lanes) l.Restore=null;
                    }
                }
            }
            Mark(cell); Version++;
            return true;
        }
    }
    internal void Leave(uint character,DateTimeOffset now)
    {
        lock (gate)
        {
            if (!cells.Values.Any(c=>c.Fight?.Inside.Contains(character)==true)) return;
            Run(now);
            foreach (var cell in cells.Values.Where(c=>c.Fight?.Inside.Contains(character)==true).ToArray()) Depart(cell,character,now);
        }
    }
    private void Depart(Cell cell,uint character,DateTimeOffset now)
    {
        cell.Fight!.Inside.Remove(character);
        Version++;
        if (cell.Fight.Inside.Count==0) Release(cell,now,retreat:cell.Fight.Open);
    }
    // 掉线或被移出的人没有离场包，用实际位置补上。
    internal void Sync(IReadOnlyDictionary<uint,uint> positions,DateTimeOffset now)
    {
        lock (gate)
        {
            foreach (var cell in cells.Values)
                foreach (uint who in cell.Fight?.Inside.Where(c=>positions.GetValueOrDefault(c)!=cell.Dungeon).ToArray() ?? [])
                    Depart(cell,who,now);
            Run(now);
        }
    }

    private void Release(Cell cell,DateTimeOffset now,bool retreat)
    {
        var fight=cell.Fight!;
        cell.Fight=null; Version++;
        if (retreat) { GiveUp(cell,fight,now); if (Failed) return; }
        else if (fight.Open && cell.Frozen is {} left)
        {
            // 只选图、没有进场，按原剩余时间继续。
            if (cell.Step>=0) cell.Due=now+left;
            else if (Source(cell.Lane)==cell.Area) lanes[cell.Lane].Create??=now+left;
        }
        cell.Frozen=null;
        if (cell.Enemy!=null && cell.Due==null) Arm(cell,now);
    }
    private void GiveUp(Cell cell,Fight fight,DateTimeOffset now)
    {
        cell.Frozen=null;
        if (fight.Side==Side.Enemy && cell.Enemy?.Serial==fight.Serial && cell.Monster==null) Advance(cell,now);
        if (fight.Side!=Side.Facility || Stopped || !Alive(cell) || Source(cell.Lane)!=cell.Area) return;
        var lane=lanes[cell.Lane];
        lane.Create=now.AddSeconds(CreateSeconds); lane.CreateWarned=false;
        Create(cell.Area==Outposts[cell.Lane] ? Forward[cell.Lane] : Rear[cell.Lane],now);
    }

    private int Source(int lane) => lanes[lane].Outpost ? Outposts[lane] : lanes[lane].Centre ? Centres[lane] : 0;
    private void Create(int area,DateTimeOffset now)
    {
        var cell=cells[area]; var lane=lanes[cell.Lane];
        if (cell.Enemy!=null) { lane.Retry=now.AddSeconds(5); lane.RetryAt=area; return; }
        int roll=random.Next(Rates.Sum()), kind=0;
        while ((roll-=Rates[kind])>=0) kind++;
        cell.Enemy=new(++serial,(byte)(kind+1)); lane.Retry=null;
        Arrive(cell,now);
    }
    private void Arrive(Cell cell,DateTimeOffset now)
    {
        cell.Due=null; cell.Frozen=null; cell.Warned=false;
        if (cell.Fight==null) Arm(cell,now);
        Mark(cell); Version++;
    }
    private void Arm(Cell cell,DateTimeOffset now)
    {
        // 前哨仍在时，停在复活点的敌军不再推进（[TOP OUTPOST STATE] 0 才设计时）。
        if (Stopped || cell.Area==Revival[cell.Lane] && lanes[cell.Lane].Outpost && cell.Monster==null) { cell.Due=null; return; }
        cell.Seconds=(cell.Area is 7 or 11 or 16 ? 130 : 100)+(cell.Monster!=null ? 60 : 0);
        cell.Due=now.AddSeconds(cell.Seconds); cell.Warned=false;
    }
    private void Warn(int area) => warnings[(byte)area]=++warningCount;
    private void WarnNext(Cell cell)
    {
        cell.Warned=true; Version++;
        int next=Routes[cell.Lane][cell.Step+1];
        if (next<=5) { BaseAlert=true; foreach (int area in new[]{2,3,4,5}) Warn(area); return; }
        Warn(next);
        if (cell.Area==Revival[cell.Lane]) Warn(Outposts[cell.Lane]);
    }
    private void Advance(Cell cell,DateTimeOffset now)
    {
        int next=Routes[cell.Lane][cell.Step+1];
        if (next<=5) { BaseAlert=true; Failed=true; Version++; return; }
        var target=cells[next];
        // 前面还有一支时在后方等候，不合并。
        if (target.Enemy!=null) { cell.Due=now.AddSeconds(5); cell.Seconds=5; cell.Warned=true; Version++; return; }
        target.Enemy=cell.Enemy; cell.Enemy=null; cell.Due=null; cell.Frozen=null;
        if (cell.Area==Revival[cell.Lane])
        {
            var lane=lanes[cell.Lane];
            lane.Outpost=true; lane.CreateWarned=false;
            if (!Stopped) lane.Create=now.AddSeconds(CreateSeconds);
            Mark(cells[Outposts[cell.Lane]]);
        }
        else if (cell.Monster!=null) { cell.Monster=null; Beasts(now); }
        Mark(cell); Arrive(target,now);
    }
    private void Beast(Cell cell) { cell.Monster=new(++serial,(byte)random.Next(1,3)); Mark(cell); Version++; }
    private void Beasts(DateTimeOffset now)
    { if (monsters==null && cells.Values.Count(c=>c.Monster!=null)<3) monsters=now.AddSeconds(MonsterSeconds); }

    // 空的普通格沿用“已清”状态，可以走过但不能进入。
    private void Mark(Cell cell)
    {
        bool live=cell.Step>=0 ? cell.Enemy!=null || cell.Monster!=null : Alive(cell);
        if (live) cleared.Remove(cell.Dungeon); else cleared.Add(cell.Dungeon);
    }

    // 两侧首领都在交战时 [DELETE ALL ENEMY]。
    internal void StopEnemies(DateTimeOffset now)
    {
        lock (gate)
        {
            if (Stopped || !BossOpen) return;
            Run(now);
            if (Failed) return;
            Stopped=true; Version++;
            foreach (var lane in lanes) lane.Create=lane.Retry=null;
            foreach (var cell in cells.Values)
            { cell.Enemy=null; cell.Due=null; cell.Frozen=null; Mark(cell); }
        }
    }

    internal void Tick(DateTimeOffset now) { lock (gate) Run(now); }
    // 原计时均为整秒。逐秒推进，迟到的呼叫也按正确先后处理。
    private void Run(DateTimeOffset now)
    {
        while (!Failed && clock.AddSeconds(1)<=now) { clock=clock.AddSeconds(1); Second(clock); }
    }
    private void Second(DateTimeOffset now)
    {
        foreach (var cell in cells.Values)
            if (cell.Fight is {Open:true} fight)
            {
                if (fight.Until==null && fight.Reserved<=now) Release(cell,now,retreat:false);
                else if (fight.Until<=now) { fight.Expired=true; GiveUp(cell,fight,now); Version++; }
                if (Failed) return;
            }
        for (int i=0;i<3;i++)
        {
            var lane=lanes[i];
            if (lane.Restore<=now)
            {
                lane.Restore=null; lane.Centre=true; Mark(cells[Centres[i]]); Version++;
                if (!Stopped) Create(Rear[i],now);
            }
            if (lane.Retry<=now) Create(lane.RetryAt,now);
            if (lane.Create is not {} make) continue;
            int from=Source(i), to=from==Outposts[i] ? Forward[i] : Rear[i];
            if (!lane.CreateWarned && make.AddSeconds(-WarningSeconds)<=now) { lane.CreateWarned=true; Warn(to); Version++; }
            if (make>now) continue;
            lane.Create=now.AddSeconds(CreateSeconds); lane.CreateWarned=false; Version++;
            Create(to,now);
        }
        if (monsters<=now)
        {
            monsters=null;
            var empty=cells.Values.Where(c=>c.Step>=0 && c.Enemy==null && c.Monster==null && c.Fight==null).ToList();
            for (int n=cells.Values.Count(c=>c.Monster!=null);n<3 && empty.Count>0;n++)
            { int pick=random.Next(empty.Count); Beast(empty[pick]); empty.RemoveAt(pick); }
            Beasts(now);
        }
        // 从靠近基地的一端先走，后方才有位置。
        foreach (var route in Routes)
            for (int step=route.Length-2;step>=0;step--)
            {
                var cell=cells[route[step]];
                if (cell.Enemy==null || cell.Fight!=null || cell.Due is not {} due) continue;
                if (!cell.Warned && due.AddSeconds(-WarningSeconds)<=now) WarnNext(cell);
                if (due<=now) Advance(cell,now);
                if (Failed) return;
            }
    }

    internal View Read(bool reveal)
    {
        lock (gate)
        {
            // 没占领雷达时种类为 0，只知道有敌军、不知道是谁。
            Unit Show(Unit unit) => reveal ? unit : unit with {Kind=0};
            var timers=new Dictionary<(byte,byte),(uint,uint)>();
            void Timer(int area,byte kind,DateTimeOffset? end,int seconds)
            { if (end is {} at) timers[((byte)area,kind)]=((uint)at.ToUnixTimeSeconds(),(uint)seconds); }
            foreach (var cell in cells.Values.Where(c=>c.Fight==null && c.Enemy!=null)) Timer(cell.Area,0,cell.Due,cell.Seconds);
            for (int i=0;i<3;i++)
            {
                Timer(Centres[i],2,lanes[i].Restore,RestoreSeconds);
                if (Source(i) is var from and not 0) Timer(from,2,lanes[i].Create,CreateSeconds);
            }
            static uint State(Cell c) => c.Fight is {Inside.Count:>0} ? c.Enemy!=null ? 3u : c.Monster!=null ? 4u : 0u :
                c.Enemy!=null ? c.Monster!=null ? 5u : 1u : c.Monster!=null ? 2u : 0u;
            return new(cells.Values.Where(c=>c.Enemy!=null).ToDictionary(c=>c.Area,c=>Show(c.Enemy!.Value)),
                cells.Values.Where(c=>c.Monster!=null).ToDictionary(c=>c.Area,c=>Show(c.Monster!.Value)),
                timers,new Dictionary<byte,long>(warnings),
                cells.Values.Where(c=>c.Step>=0).ToDictionary(c=>48u+c.Area,State));
        }
    }
}

public sealed partial class CosmoFiendWarRun
{
    internal static string FieldSelfTest()
    {
        int checks=0; var failed=new List<string>();
        void Check(bool ok,string what) { checks++; if (!ok) failed.Add(what); }
        var start=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        DateTimeOffset At(int seconds) => start.AddSeconds(seconds);
        uint Id(int area) => Areas.First(a=>IsRaidMap(a.Key) && a.Value.Index==area).Key;
        (CosmoFiendWarRun Run,FiendField Field) New(int seed,int first=14)
        {
            var run=new CosmoFiendWarRun(7,start);
            run.OpenField(start,Id(first),seed);
            return (run,run.Field!);
        }
        int[] Enemies(FiendField f) => f.Read(true).Enemies.Keys.Select(a=>(int)a).Order().ToArray();
        bool Go(CosmoFiendWarRun run,int area,int at)
        { run.Prepare(Id(area),At(at)); return run.Enter(Id(area),7,At(at)); }
        // 直接打掉一格：选图、进场、通关、离场。
        bool Kill(CosmoFiendWarRun run,int area,int enter,int win)
        {
            bool ok=Go(run,area,enter) && run.MarkCleared(Id(area),7,At(win));
            run.entered.TryRemove(7,out _); run.Field!.Leave(7,At(win));
            return ok;
        }

        // 不拦截：中路 130×3 秒先到基地，前 5 秒警告。
        var (idle,field)=New(1);
        Check(Enemies(field).SequenceEqual([14,16,18]),"opening-wave");
        field.Tick(At(1)); Check(field.Read(true).Monsters.Count==3,"three-monsters");
        field.Tick(At(94)); Check(field.Read(true).Warnings.Count==0,"no-early-warning");
        (idle,field)=New(2,6);
        Check(field.Read(true).Monsters.ContainsKey(6) && idle.CanEnter(Id(6),start) && !idle.CanEnter(Id(9),start),"first-room-seeded");
        for (int seed=1;seed<=40;seed++)
        {
            var (run,f)=New(seed); int fell=0, alert=0;
            for (int t=1;t<=1200 && fell==0;t++)
            {
                run.Tick(At(t));
                if (alert==0 && run.BaseAlert) alert=t;
                if (run.Failed) fell=t;
            }
            Check(fell is >=390 and <=700 && alert==fell-5 && f.Failed && run.ExpiresAt==At(fell) &&
                !run.CanEnter(Id(14),At(fell)),"idle-falls"+seed+":"+fell+"/"+alert);
            // 一次跳到底与逐秒推进必须相同。
            var (jump,_)=New(seed); jump.Tick(At(fell-1)); bool early=jump.Failed; jump.Tick(At(fell));
            Check(!early && jump.Failed,"jump"+seed);
        }

        // 地图种类跟着敌军；交战中不推进，通关后该格清空、不能重进。
        (idle,field)=New(3);
        byte kind=field.Read(true).Enemies[14].Kind;
        Check(field.Read(false).Enemies[14].Kind==0 && kind is >=1 and <=4,"radar-hides-kind");
        field.Reserve(Id(14),At(60));
        Check(idle.Maze(Id(14))==kind-1 && idle.Enter(Id(14),7,At(70)),"maze-of-enemy");
        field.Tick(At(200));
        Check(Enemies(field).Contains(14) && !field.Read(true).Timers.ContainsKey((14,0)) && field.Read(true).States[62]==3,"fight-holds");
        Check(idle.Enter(Id(14),8,At(201)) && idle.MarkCleared(Id(14),7,At(210)),"clear");
        Check(idle.Inside(Id(14),8,At(500)) && !idle.MarkCleared(Id(14),8,At(210)) && idle.Credited(Id(14),8),"teammate-credit");
        Check(!Enemies(field).Contains(14) && !idle.CanEnter(Id(14),At(211)) && idle.Cleared.Contains(Id(14)),"empty-shut");
        field.Leave(7,At(212)); field.Leave(8,At(212));
        field.Tick(At(300));
        Check(Enemies(field).Contains(14) && idle.CanEnter(Id(14),At(300)) && !idle.Cleared.Contains(Id(14)),"outpost-sends-more");
        Check(Go(idle,14,301) && !idle.Credited(Id(14),7) && idle.Credited(Id(14),8),"new-visit-new-credit");

        // 放弃和超时：敌军立即前进一格。只选图没进场则按原剩余时间。
        (idle,field)=New(4);
        Go(idle,14,10); field.Leave(7,At(20));
        Check(Enemies(field).SequenceEqual([9,16,18]),"retreat-advances");
        Go(idle,18,30); field.Tick(At(239));
        bool held=Enemies(field).Contains(18); field.Tick(At(240));
        Check(held && !Enemies(field).Contains(18) && Enemies(field).Contains(13) && !idle.Inside(Id(18),7,At(240)) &&
            !idle.MarkCleared(Id(18),7,At(240)),"timeout-advances");
        (idle,field)=New(4);
        field.Reserve(Id(14),At(40)); field.Tick(At(219)); field.Tick(At(279));
        Check(Enemies(field).Contains(14),"reserve-keeps-remainder"); field.Tick(At(280));
        Check(!Enemies(field).Contains(14),"reserve-then-moves");
        // 掉线没有离场包。
        (idle,field)=New(4);
        Go(idle,14,10); field.Sync(new Dictionary<uint,uint>{[7]=Id(14)},At(12));
        bool still=Enemies(field).Contains(14); field.Sync(new Dictionary<uint,uint>(),At(13));
        Check(still && Enemies(field).Contains(9),"disconnect-advances");

        // 前哨：摧毁后由指挥所 300 秒增援，敌军经过复活点使前哨复活。
        (idle,field)=New(5);
        Check(Kill(idle,14,5,10) && Kill(idle,19,11,20),"outpost-down");
        Check(idle.Cleared.Contains(Id(19)) && field.Read(true).Timers[(27,2)].End==At(320).ToUnixTimeSeconds() &&
            !field.Read(true).Timers.ContainsKey((19,2)),"centre-takes-over");
        // 中下两路先停掉，只看上路。
        Kill(idle,16,21,22); Kill(idle,18,23,24);
        field.Tick(At(319)); bool none=!Enemies(field).Contains(24); field.Tick(At(320));
        Check(none && Enemies(field).Contains(24),"centre-wave");
        for (int t=321;t<=620 && idle.Cleared.Contains(Id(19));t++)
        {
            field.Tick(At(t));
            foreach (int a in new[]{16,18}) if (Enemies(field).Contains(a)) Kill(idle,a,t,t);
        }
        Check(!idle.Cleared.Contains(Id(19)) && Enemies(field).Contains(14) && !Reachable(Id(20),idle.Cleared),"outpost-revives");

        // 指挥所：720 秒重建；三座同时倒下则首领永久开放。
        (idle,field)=New(6);
        foreach (int a in new[]{14,16,18,19,21,23}) Kill(idle,a,1,1);
        Check(Kill(idle,27,2,3) && idle.Cleared.Contains(Id(27)) && field.Read(true).Timers[(27,2)].End==At(723).ToUnixTimeSeconds(),"centre-down");
        for (int t=4;t<=723;t++) { field.Tick(At(t)); foreach (int a in Enemies(field)) Kill(idle,a,t,t); }
        Check(!idle.Failed && !idle.Cleared.Contains(Id(27)) && !field.BossOpen,"centre-restored");
        foreach (int a in new[]{19,21,23}) if (!idle.Cleared.Contains(Id(a))) Kill(idle,a,724,724);
        foreach (int a in new[]{27,28,29}) Check(Kill(idle,a,725,725),"centre"+a);
        Check(field.BossOpen && idle.CanEnter(291100364,At(726)) && idle.CanEnter(291100339,At(726)),"bosses-open");
        field.StopEnemies(At(727)); field.Tick(At(3000)); idle.Tick(At(3000));
        Check(Enemies(field).Length==0 && !idle.Failed && field.Read(true).Timers.Count==0,"boss-stops-enemies");

        // 封包：敌军 14 字节、怪物 10 字节、警告 2 字节；移动时先移除后出现。
        (idle,field)=New(4);
        var board=new FiendBoard(); var where=new Dictionary<ushort,uint>{[7]=0};
        var sent=board.Update(idle.Id,idle.Board(where,0,start));
        byte[]? Frame(ushort op) => sent.FirstOrDefault(p=>p.Op==op).Body;
        Check(Frame(1515) is {Length:43} e && e[0]==3 && e[1]==14 && e[6]==0 && BitConverter.ToUInt32(e,7)==1 && BitConverter.ToUInt32(e,11)==2,"enemy-wire");
        Check(Frame(1516) is {Length:61} c && c[0]==6 && c[1]==14 && c[2]==0 && BitConverter.ToUInt32(c,3)==At(100).ToUnixTimeSeconds(),"timer-wire");
        field.Tick(At(1)); sent=board.Update(idle.Id,idle.Board(where,0,At(1)));
        Check(Frame(1514) is {Length:31} m && m[0]==3 && Frame(1515)==null,"monster-wire");
        Check(board.Update(idle.Id,idle.Board(where,0,At(1))).Count==0,"quiet");
        Go(idle,14,20); field.Leave(7,At(21)); sent=board.Update(idle.Id,idle.Board(where,0,At(21)));
        Check(Frame(1515) is {Length:29} v && v[1]==14 && v[7]==2 && v[15]==9 && v[21]==1,"move-wire");
        return failed.Count==0 ? $"fiend-field-selftest PASS checks={checks}" : "fiend-field-selftest FAIL "+string.Join(",",failed);
    }

    internal FiendField? Field { get; private set; }
    private bool FieldRaid => Admission is {Paid:EntryCostItem,Paths:RaidPath.FiendWarRaid};
    private void OpenField(DateTimeOffset now,uint first,int? seed=null) =>
        Field??=new(Areas.Where(a=>IsRaidMap(a.Key)).Select(a=>(a.Value.Index,a.Key)),Cleared,now,first,seed);

    // 选图扣票之后调用。引导、单人地图和未扣票的预览不建立战场。
    internal SpecialDungeons.Layout Prepare(uint id,DateTimeOffset now)
    {
        if (IsRaidMap(id) && FieldRaid) OpenField(now,id);
        Field?.Reserve(id,now);
        return Layout(id);
    }
}

public sealed partial class GameServer
{
    // 每秒推进一次战场。战况有变化才发送；团结束或全员离线超过重连期限后停止。
    private async Task RunFiendFieldAsync(CosmoFiendWarRun run)
    {
        long seen=-1; bool alerted=false; var last=DateTimeOffset.UtcNow;
        try
        {
            while (!run.Finished)
            {
                await Task.Delay(1000);
                var now=DateTimeOffset.UtcNow;
                var members=FiendMembers(run);
                if (members.Length>0) last=now;
                else if (now-last>TimeSpan.FromSeconds(330)) return;
                if (run.Field is {} field)
                {
                    field.Sync(members.Where(p=>p.Phase is "Dungeon" or "DungeonSelect")
                        .ToDictionary(p=>(uint)p.Selected!.Id,p=>p.DungeonId),now);
                    bool In(uint id) => members.Any(p=>p.Phase=="Dungeon" && p.DungeonId==id);
                    bool black=In(291100364), white=In(291100339);
                    // 单人或只有一队时无法同时开两侧，进入任一侧就视为首领战开始。
                    if ((black || white) && (black && white || members.Select(p=>p.PartyId).Distinct().Count()==1 ||
                        run.Cleared.Contains(291100364) || run.Cleared.Contains(291100339))) field.StopEnemies(now);
                }
                run.Tick(now);
                if (run.Failed) { await FailFiendRaidAsync(run,now); return; }
                if (run.Finished || run.Field is not {} state || state.Version==seen) continue;
                seen=state.Version;
                await PublishFiendBoardAsync(run);
                foreach (var member in members)
                {
                    if (!FiendMember(member,run)) continue;
                    if (!alerted && run.BaseAlert)
                        await ActivityFeedbackAsync(member.Stream,member,"我军基地有危险！敌军即将攻入基地，请立即拦截。" +
                            (member.AcceptedQuests.Contains(7004u) ? "本轮不计入称号 7004。" : ""));
                    if (member.Phase!="Town" || ActiveAdmission(member) is not {} pass) continue;
                    var maps=ModernRaidMaps(member,pass,now);
                    if (maps.AsSpan().SequenceEqual(member.RaidBoardView)) continue;
                    await SendToSessionAsync(member,0,572,maps,"fiend-field-maps572");
                    member.RaidBoardView=maps;
                }
                alerted|=run.BaseAlert;
            }
        }
        catch (Exception ex) { _log.Write($"DIAG fiend-field-stopped raid={run.Id} {ex.GetType().Name}: {ex.Message}"); }
    }

    private async Task FailFiendRaidAsync(CosmoFiendWarRun run,DateTimeOffset now)
    {
        bool fallen=run.Field?.Failed==true;
        _log.Write($"DIAG fiend-raid-failed raid={run.Id} base={fallen} cleared=[{string.Join(",",run.Cleared)}]");
        foreach (var member in FiendMembers(run))
        {
            await SendToSessionAsync(member,0,574,[(byte)AntonState.Failed,0],"fiend-failed574");
            await SendToSessionAsync(member,0,583,run.TimerPacket(now),"fiend-failed583");
            await ActivityFeedbackAsync(member.Stream,member,fallen
                ? "敌军已攻入我方基地，本次攻坚失败。请返回等待区后退出攻坚队。" : "攻坚时间已到，本次攻坚失败。请返回等待区后退出攻坚队。");
        }
    }
}
