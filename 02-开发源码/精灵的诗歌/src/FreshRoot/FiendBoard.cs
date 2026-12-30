#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

// 魔界大战（超时空漩涡）战况板。客户端 38.9.12.0 用 8D512E8 的独立管理器显示，不读 N570/N572：
// 017EFC70 N1513 队员 13 字节、017EFBC0 N1516 计时 10 字节、017F04D0 N1518 符号 8 字节。
// 017EFDC0 N1512 警告 2 字节、017EFA70 N1514 怪物 10 字节、017EF6F0 N1515 敌军 14 字节。
// 各包均为 U8 数量加定长行。只发本团真实状态。
internal sealed class FiendBoard
{
    internal sealed record Snapshot(IReadOnlyDictionary<ushort,byte> Users,
        IReadOnlyDictionary<(byte Area,byte Kind),(uint End,uint Seconds)> Timers,IReadOnlyDictionary<uint,uint> Symbols)
    { internal FiendField.View? Field { get; init; } }

    internal readonly SemaphoreSlim Gate=new(1,1);
    private uint raid;
    private Dictionary<ushort,byte> users=new();
    private Dictionary<(byte Area,byte Kind),(uint End,uint Seconds)> timers=new();
    private Dictionary<byte,FiendField.Unit> enemies=new(), monsters=new();
    private Dictionary<byte,long> warnings=new();
    private Dictionary<uint,uint> symbols=new();

    // 每个连接各自保存已发内容。换团或重连后从空白开始，补发完整状态。
    internal List<(ushort Op,byte[] Body)> Update(uint run,Snapshot next)
    {
        var frames=new List<(ushort,byte[])>();
        if (raid!=run) { raid=run; users=new(); timers=new(); symbols=new(); enemies=new(); monsters=new(); warnings=new(); }

        // 017F7060：1 加入区域，2 从指定区域移除。换区要先移除旧的。
        var rows=new List<byte>(); int count=0;
        void User(uint operation,byte area,ushort actor)
        {
            Wire.PutU32(rows,operation); rows.Add(area); Wire.PutU32(rows,actor); Wire.PutU32(rows,0); count++;
        }
        foreach (var (actor,area) in users.OrderBy(p=>p.Key))
            if (!next.Users.TryGetValue(actor,out byte now) || now!=area) User(2,area,actor);
        foreach (var (actor,area) in next.Users.OrderBy(p=>p.Key))
            if (!users.TryGetValue(actor,out byte old) || old!=area) User(1,area,actor);
        Add(1513);

        if (next.Field is {} field)
        {
            foreach (var (area,at) in field.Warnings.OrderBy(p=>p.Value))
                if (warnings.GetValueOrDefault(area)!=at) { rows.Add(area); rows.Add(1); count++; }
            Add(1512);
            monsters=Units(monsters,field.Monsters,false); Add(1514);
            enemies=Units(enemies,field.Enemies,true); Add(1515);
            warnings=new(field.Warnings);
        }
        // 1 出现，2 消失。017F5D49 移除敌军时会一并清掉该格的推进计时。
        Dictionary<byte,FiendField.Unit> Units(Dictionary<byte,FiendField.Unit> old,IReadOnlyDictionary<byte,FiendField.Unit> now,bool enemy)
        {
            void Unit(byte area,FiendField.Unit unit,uint operation)
            {
                rows.Add(area); Wire.PutU32(rows,unit.Serial); rows.Add(unit.Kind); Wire.PutU32(rows,operation);
                if (enemy) Wire.PutU32(rows,2);
                count++;
            }
            foreach (var (area,unit) in old.OrderBy(p=>p.Key))
                if (!now.TryGetValue(area,out var after) || after!=unit)
                { Unit(area,unit,2); if (enemy) timers.Remove((area,0)); }
            foreach (var (area,unit) in now.OrderBy(p=>p.Key))
                if (!old.TryGetValue(area,out var before) || before!=unit) Unit(area,unit,1);
            return new(now);
        }

        // 017F6DC0：类型 0 是敌军推进，2 是据点增援或重建，12 是地下城限时。结束秒与 N583 同为 Unix 秒。
        void Timer((byte Area,byte Kind) key,uint end,uint seconds)
        {
            rows.Add(key.Area); rows.Add(key.Kind); Wire.PutU32(rows,end); Wire.PutU32(rows,seconds); count++;
        }
        foreach (var area in timers.Keys.Where(a=>!next.Timers.ContainsKey(a)).Order()) Timer(area,0,0);
        foreach (var (area,time) in next.Timers.OrderBy(p=>p.Key))
            if (!timers.TryGetValue(area,out var old) || old!=time) Timer(area,time.End,time.Seconds);
        Add(1516);

        // 017F3A80 收到 105 后才播报据点变化。首次先放好初值，再发 105，避免误报。
        foreach (var (key,value) in next.Symbols.OrderBy(p=>p.Key))
            if (!symbols.TryGetValue(key,out uint old) || old!=value)
            { Wire.PutU32(rows,key); Wire.PutU32(rows,value); count++; }
        Add(1518);

        users=new(next.Users); timers=new(next.Timers);
        // 首领房内由行星流程直接写 92/93。这里没列出的键须忘掉，离开后重发。
        symbols=new(next.Symbols);
        return frames;

        void Add(ushort op)
        {
            if (count>0) frames.Add((op,[checked((byte)count),..rows]));
            rows.Clear(); count=0;
        }
    }
}

public sealed partial class CosmoFiendWarRun
{
    private const int BatterySeconds=60;
    private readonly Dictionary<uint,DateTimeOffset> clearedOn=new();
    internal bool HasBoard => Admission is {Paid:>0} && !Finished && !Failed && !IsSoloMap(firstDungeon);
    internal byte BoardArea(uint dungeon) => Areas.TryGetValue(dungeon,out var area) ? (byte)area.Index : (byte)0;
    private bool GuideBoard => Admission is {Paid:EntryCostItemGuide};

    internal DateTimeOffset BatteryEnd =>
        clearedOn.TryGetValue(291100351,out var at) ? at.AddSeconds(BatterySeconds) : default;

    // positions 是仍在线且属于本团的队员；不在地下城时填 0，显示在等待区。
    internal FiendBoard.Snapshot Board(IReadOnlyDictionary<ushort,uint> positions,uint viewer,DateTimeOffset now)
    {
        byte waiting=GuideBoard ? (byte)33 : (byte)2;
        var users=new Dictionary<ushort,byte>();
        var timers=new Dictionary<(byte Area,byte Kind),(uint,uint)>();
        foreach (var (actor,dungeon) in positions)
        {
            byte area=BoardArea(dungeon);
            users[actor]=area==0 ? waiting : area;
            if (area==0 || Cleared.Contains(dungeon) ||
                !entered.TryGetValue(actor,out var visit) || visit.Id!=dungeon || visit.Until<=now) continue;
            var row=((uint)visit.Until.ToUnixTimeSeconds(),(uint)Areas[dungeon].Seconds);
            // 同区先进场的队员决定显示时间。
            if (!timers.TryGetValue((area,12),out var old) || row.Item1<old.Item1) timers[(area,12)]=row;
        }
        var symbols=new Dictionary<uint,uint>();
        if (GuideBoard)
        {
            // fiendwar.etc [SINGLE RAID PHASE]：类型 0 开炮台，类型 1 开雷达。
            symbols[81]=GuideType==1 ? 1u : 0u;
            symbols[82]=GuideType==0 ? 1u : 0u;
            symbols[129]=(uint)GuideType;
        }
        else
        {
            uint Alive(uint dungeon) => Cleared.Contains(dungeon) ? 0u : 1u;
            symbols[81]=Cleared.Contains(291100349) ? 1u : 0u;
            symbols[82]=now<BatteryEnd ? 1u : 0u;
            symbols[83]=Alive(291100353); symbols[84]=Alive(291100355); symbols[85]=Alive(291100357);
            symbols[86]=Alive(291100361); symbols[87]=Alive(291100362); symbols[88]=Alive(291100363);
            if (viewer is not (291100339 or 291100364))
            {
                bool open=symbols[86]+symbols[87]+symbols[88]==0;
                uint Boss(uint dungeon) => Cleared.Contains(dungeon) ? 10u :
                    positions.Values.Contains(dungeon) ? 2u : open ? 1u : 0u;
                symbols[92]=Boss(291100364); symbols[93]=Boss(291100339);
            }
        }
        symbols[105]=1;
        var field=Field?.Read(Cleared.Contains(291100349));
        if (field!=null)
        {
            foreach (var (key,row) in field.Timers) timers[key]=row;
            foreach (var (key,value) in field.States) symbols[key]=value;
        }
        return new(users,timers,symbols) {Field=field};
    }

    // 多人的黑白两侧。每侧沿用单人已核对的四星流程，首领血量按侧计算。
    internal bool SharedPlanets => Admission is {Members.Length:>1,Paid:EntryCostItem,Paths:RaidPath.FiendWarRaid};
    private readonly Dictionary<uint,PlanetBattle> planets=new();
    internal PlanetBattle? Planet(uint dungeon) { lock (planets) return planets.GetValueOrDefault(dungeon); }

    // 房内已有队员时，后到的人加入同一场；全员离开后重新进入才重开。
    internal void JoinPlanet(uint dungeon,DateTimeOffset entry,bool occupied)
    {
        lock (planets) if (!occupied || !planets.ContainsKey(dungeon)) planets[dungeon]=new PlanetBattle(dungeon,entry);
    }
    // 全队客户端都可能上报同一颗星。阶段不符的重复上报不再推进。
    internal bool ReportPlanet(uint dungeon,uint kind,uint value)
    {
        lock (planets) return planets.TryGetValue(dungeon,out var battle) && battle.Report(kind,value);
    }

    // 0183BA77：两侧体力都为零，本侧首领才结束动作。本侧打完就把另一侧显示为零，
    // 不必等另一队，也不会替另一侧记通关。
    internal (uint Key,uint Value)[] PlanetSymbols(uint dungeon,bool otherOccupied)
    {
        bool black=dungeon==291100364;
        uint other=black ? 291100339u : 291100364u;
        lock (planets)
        {
            var mine=planets.GetValueOrDefault(dungeon);
            bool won=Cleared.Contains(dungeon), otherWon=Cleared.Contains(other);
            var theirs=otherOccupied ? planets.GetValueOrDefault(other) : null;
            uint mode=won ? 10u : mine?.Mode ?? 2u, hp=won ? 0u : mine?.Hp ?? 100u;
            uint otherMode=otherWon ? 10u : theirs?.Mode ?? (mine==null ? 2u : 4u);
            uint otherHp=otherWon || hp==0 ? 0u : theirs?.Hp ?? 100u;
            return [(92u,black?mode:otherMode),(93u,black?otherMode:mode),(94u,won?0u:mine?.Mask??0u),
                (95u,black?hp:otherHp),(96u,black?otherHp:hp)];
        }
    }

    internal static string BoardSelfTest()
    {
        int checks=0; var failed=new List<string>();
        void Check(bool ok,string what) { checks++; if (!ok) failed.Add(what); }
        var start=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        var run=new CosmoFiendWarRun(7,start);
        var board=new FiendBoard();
        var where=new Dictionary<ushort,uint> {[7]=0,[8]=0};
        byte[]? Frame(List<(ushort Op,byte[] Body)> sent,ushort op) => sent.FirstOrDefault(f=>f.Op==op).Body;
        uint Symbol(byte[]? body,uint key)
        {
            for (int i=1;body!=null && i+8<=body.Length;i+=8)
                if (BitConverter.ToUInt32(body,i)==key) return BitConverter.ToUInt32(body,i+4);
            return 999;
        }

        var first=board.Update(run.Id,run.Board(where,0,start));
        Check(Convert.ToHexString(Frame(first,1513)!)=="0201000000020700000000000000010000000208000000"+"00000000","users-wire");
        Check(Frame(first,1516)==null,"no-timer");
        var symbols=Frame(first,1518);
        Check(symbols!.Length==1+8*symbols[0] && Symbol(symbols,81)==0 && Symbol(symbols,83)==1 && Symbol(symbols,88)==1 &&
            Symbol(symbols,92)==0 && Symbol(symbols,105)==1 && BitConverter.ToUInt32(symbols,symbols.Length-8)==105,"first-symbols");
        Check(board.Update(run.Id,run.Board(where,0,start)).Count==0,"no-repeat");

        // 进入 6 号区：先移出等待区，再加入新区，并显示 210 秒限时。
        Check(run.Enter(291100340,8,start),"enter");
        where[8]=291100340;
        var move=board.Update(run.Id,run.Board(where,0,start));
        Check(Convert.ToHexString(Frame(move,1513)!)=="0202000000020800000000000000"+"01000000060800000000000000","move-wire");
        var timer=Frame(move,1516);
        Check(timer is {Length:11} && timer[1]==6 && timer[2]==12 &&
            BitConverter.ToUInt32(timer,3)==start.AddSeconds(210).ToUnixTimeSeconds() && BitConverter.ToUInt32(timer,7)==210,"timer-wire");
        Check(run.MarkCleared(291100340,8,start.AddSeconds(30)),"clear");
        where[8]=0;
        var back=board.Update(run.Id,run.Board(where,0,start.AddSeconds(30)));
        Check(Frame(back,1516) is {Length:11} stop && BitConverter.ToUInt32(stop,3)==0 && Frame(back,1518)==null,"timer-stop");

        // 炮台只开 60 秒；雷达一直保留。
        var late=start.AddSeconds(100);
        run.Cleared.Add(291100351); run.clearedOn[291100351]=late; run.Cleared.Add(291100349);
        var power=Frame(board.Update(run.Id,run.Board(where,0,late)),1518);
        Check(Symbol(power,82)==1 && Symbol(power,81)==1,"radar-battery");
        var off=Frame(board.Update(run.Id,run.Board(where,0,late.AddSeconds(60))),1518);
        Check(Symbol(off,82)==0 && off![0]==1,"battery-off");
        foreach (uint id in new uint[]{291100361,291100362,291100363}) run.Cleared.Add(id);
        var open=Frame(board.Update(run.Id,run.Board(where,0,late.AddSeconds(61))),1518);
        Check(Symbol(open,86)==0 && Symbol(open,92)==1 && Symbol(open,93)==1,"boss-open");
        Check(!run.Board(where,291100364,late).Symbols.ContainsKey(92),"boss-room-left-alone");
        Check(new FiendBoard().Update(run.Id,run.Board(where,0,late.AddSeconds(61))).Count==2,"reconnect-full");

        // 黑侧先水晶、火，再虚弱；重复上报不推进。
        const uint black=291100364, white=291100339;
        run.JoinPlanet(black,start,false);
        Check(Mode(black,black)==5 && Mode(black,white)==4,"black-start");
        Check(run.ReportPlanet(black,1,5) && !run.ReportPlanet(black,1,5) && Mode(black,black)==6,"duplicate-star");
        run.JoinPlanet(black,start.AddSeconds(5),true);
        Check(Mode(black,black)==6,"late-join-keeps");
        run.JoinPlanet(white,start,false);
        Check(run.PlanetSymbols(white,true).First(p=>p.Key==93).Value==7 &&
            run.PlanetSymbols(white,true).First(p=>p.Key==92).Value==6,"both-sides");
        Check(run.ReportPlanet(black,1,6) && run.ReportPlanet(black,2,40) && !run.ReportPlanet(black,2,30) &&
            Mode(black,black)==5 && Hp(black,95)==40,"window-hp");
        run.ReportPlanet(black,1,5); run.ReportPlanet(black,1,6);
        Check(run.ReportPlanet(black,2,0) && Hp(black,95)==0 && Hp(black,96)==0,"own-win-ends");
        Check(run.PlanetSymbols(white,true).First(p=>p.Key==96).Value==100,"other-side-unaffected");
        run.JoinPlanet(black,start.AddSeconds(9),false);
        Check(Mode(black,black)==5 && Hp(black,95)==100,"restart-when-empty");

        var guide=new CosmoFiendWarRun(9,start,1);
        Check(!guide.HasBoard && !guide.SharedPlanets,"needs-admission");
        return failed.Count==0 ? $"fiend-board-selftest PASS checks={checks}" : "fiend-board-selftest FAIL "+string.Join(",",failed);

        uint Mode(uint side,uint of) => run.PlanetSymbols(side,false).First(p=>p.Key==(of==black?92u:93u)).Value;
        uint Hp(uint side,uint key) => run.PlanetSymbols(side,true).First(p=>p.Key==key).Value;
    }
}

public sealed partial class GameServer
{
    private bool FiendMember(GameSession s,CosmoFiendWarRun run) =>
        CurrentPlayer(s) && s.Stream!=null && s.CosmoFiend==run && s.SpecialRunKind==CosmoFiendWarRun.Kind &&
        s.PartyId!=0 && s.PartyId==s.SpecialRunPartyId && s.Selected is {} row &&
        run.Admission?.Members.Contains((row.Id,row.AccountId))==true;

    private GameSession[] FiendMembers(CosmoFiendWarRun run) =>
        _online.Values.Where(p=>FiendMember(p,run)).OrderBy(p=>p.Selected!.Id).ToArray();

    // 不取 _partyGate，调用方可能已持有。每个连接只收自己缺的部分。
    private async Task PublishFiendBoardAsync(CosmoFiendWarRun? run)
    {
        if (run is not {HasBoard:true}) return;
        foreach (var viewer in FiendMembers(run))
        {
            await viewer.FiendBoard.Gate.WaitAsync();
            try
            {
                var now=DateTimeOffset.UtcNow;
                var positions=FiendMembers(run).ToDictionary(p=>(ushort)p.Selected!.Id,
                    p=>p.Phase=="Dungeon" ? p.DungeonId : 0u);
                if (!FiendMember(viewer,run)) continue;
                uint inside=viewer.Phase=="Dungeon" ? viewer.DungeonId : 0u;
                foreach (var (op,body) in viewer.FiendBoard.Update(run.Id,run.Board(positions,inside,now)))
                    await SendToSessionAsync(viewer,0,op,body,"fiend-board"+op);
            }
            finally { viewer.FiendBoard.Gate.Release(); }
        }
    }

    // 炮台 60 秒后关闭，没有其他事件时也要通知客户端。
    private async Task EndFiendBatteryAsync(CosmoFiendWarRun run)
    {
        try
        {
            var wait=run.BatteryEnd-DateTimeOffset.UtcNow;
            if (wait>TimeSpan.Zero) await Task.Delay(wait+TimeSpan.FromMilliseconds(200));
            await PublishFiendBoardAsync(run);
        }
        catch (Exception ex) { _log.Write($"DIAG fiend-battery-end raid={run.Id} {ex.GetType().Name}: {ex.Message}"); }
    }

    private bool InFiendBossRoom(GameSession s,CosmoFiendWarRun run,uint dungeon) =>
        FiendMember(s,run) && s.Phase=="Dungeon" && s.DungeonId==dungeon &&
        CosmoFiendWarRun.PlanetMap(dungeon,s.MapId) && s.SpecialPeerReadyMap==s.MapId &&
        !s.SettlementStarted && !s.SettlementPublished;

    // 多人原本没有收到行星阶段，客户端 0183B38F 会一直等 5～8。
    private async Task LoadSharedFiendAsync(GameSession s)
    {
        if (s.CosmoFiend is not {SharedPlanets:true} run || !FiendMember(s,run) || s.Phase!="Dungeon" ||
            s.DungeonId is not (291100364 or 291100339) || run.Cleared.Contains(s.DungeonId) ||
            !run.Inside(s.DungeonId,(uint)s.Selected!.Id,DateTimeOffset.UtcNow)) return;
        if (!CosmoFiendWarRun.PlanetMap(s.DungeonId,s.MapId))
        {
            // 首房先建立符号表，和单人相同，不在加载时消耗行星。
            await SendToSessionAsync(s,0,1518,RaidSymbols((92,run.Cleared.Contains(291100364u)?10u:2u),
                (93,run.Cleared.Contains(291100339u)?10u:2u),(94,0),
                (95,run.Cleared.Contains(291100364u)?0u:100u),(96,run.Cleared.Contains(291100339u)?0u:100u)),
                "fiend-shared-ready1518");
            return;
        }
        if (!InFiendBossRoom(s,run,s.DungeonId)) return;
        run.JoinPlanet(s.DungeonId,s.DungeonEnteredAt,
            FiendMembers(run).Any(p=>p!=s && InFiendBossRoom(p,run,s.DungeonId)));
        await SendSharedPlanetsAsync(run);
    }

    private async Task SendSharedPlanetsAsync(CosmoFiendWarRun run)
    {
        var members=FiendMembers(run);
        bool black=members.Any(p=>InFiendBossRoom(p,run,291100364)), white=members.Any(p=>InFiendBossRoom(p,run,291100339));
        foreach (var member in members)
            if (member.Phase=="Dungeon" && member.DungeonId is 291100364 or 291100339 &&
                CosmoFiendWarRun.PlanetMap(member.DungeonId,member.MapId))
                await SendToSessionAsync(member,0,1518,
                    RaidSymbols(run.PlanetSymbols(member.DungeonId,member.DungeonId==291100364 ? white : black)),
                    "fiend-shared-planet1518");
    }

    private async Task SharedPlanetReportAsync(GameSession s,CosmoFiendWarRun run,byte[] body)
    {
        if (body.Length!=8 || s.PlayerDead || !InFiendBossRoom(s,run,s.DungeonId) || run.Cleared.Contains(s.DungeonId) ||
            !run.Inside(s.DungeonId,(uint)s.Selected!.Id,DateTimeOffset.UtcNow)) return;
        uint kind=BitConverter.ToUInt32(body,0), value=BitConverter.ToUInt32(body,4);
        if (kind!=0 && run.ReportPlanet(s.DungeonId,kind,value)) await SendSharedPlanetsAsync(run);
    }
}
