#nullable enable
using System;

namespace FreshRoot;

public sealed partial class OzmaRun
{
    internal bool SoloThrone => Admission is {Members.Length:1,Paid:>0,Paths:
        RaidPath.OzmaNormal or RaidPath.OzmaGuide or RaidPath.OzmaSquad};
    internal bool SoloNormal => SoloThrone && Admission.Paths==RaidPath.OzmaNormal;
    internal DateTimeOffset SoloMainRetry { get; private set; }
    internal DateTimeOffset SoloRetry { get; private set; }
    private uint _soloDungeon,_soloRoom,_savedHp=10000;
    private DateTimeOffset _entry,_recovery;
    private bool _waiting;
    // 同一次入场的王座与内心图往返共享战况。只有身处对应王座时接受战斗上报。
    private ThroneBattle? _throneBattle,_guideOpening;
    internal ThroneBattle? Throne => !IsThroneRoom(_soloDungeon,_soloRoom) ? null :
        _soloRoom==400004368 ? _guideOpening : _throneBattle;
    internal uint SoloThroneHp(DateTimeOffset now)
    {
        RecoverBoss(now);
        return _savedHp;
    }

    internal static bool IsThroneRoom(uint id,uint map) => (id,map) is
        (100000610,100002924) or (100000611,100002926) or (100000612,100002928) or
        (400001555 or 400001560,400004368 or 400004370);

    private void RecoverBoss(DateTimeOffset now)
    {
        if (_recovery==default || now<_recovery || _savedHp>=10000) return;
        uint steps=(uint)((now-_recovery).Ticks/(5*TimeSpan.TicksPerSecond));
        _savedHp=Math.Min(10000u,_savedHp+100*steps);
        _recovery=_recovery.AddSeconds(5*steps);
    }

    internal void EndSoloVisit()
    {
        if (!SoloThrone) return;
        if (SoloNormal) LeaveSoloKhazan();
        var now=DateTimeOffset.UtcNow;
        // ozma.etc 的组 1 只包括一阶段三张主图，撤退后可继续打支援图。
        if (SoloNormal && Phase1Main.AsSpan().Contains(_soloDungeon) && !ClearedThisVisit(_soloDungeon,_entry))
            SoloMainRetry=now.AddSeconds(150);
        if (SoloNormal && _soloDungeon is >=100000608 and <=100000612 && !ClearedThisVisit(_soloDungeon,_entry)) {
            // 608..612 共用 RETRY TIME GROUP 2。仅撤退计冷却，正常通关回城不重算。
            SoloRetry=now.AddSeconds(60);
            _waiting=true;
            // 从内心地图撤退也按同一次普通王座的实际血量恢复。
            if (_throneBattle is {} battle) {
                _savedHp=battle.Hp;
                _recovery=now;
            }
        }
        if (!SoloNormal || Phase2Throne.AsSpan().Contains(_soloDungeon) && Cleared.Contains(_soloDungeon)) {
            _savedHp=10000;
            _recovery=default;
        }
        _soloDungeon=_soloRoom=0;
        _entry=default;
        _throneBattle=_guideOpening=null;
    }

    internal bool RetryReady(DateTimeOffset now)
    {
        if (!_waiting || now<SoloRetry) return false;
        _waiting=false;
        RecoverBoss(now);
        return true;
    }

    internal void EnterSoloRoom(uint id,uint map,DateTimeOffset entry,DateTimeOffset now)
    {
        if (!SoloThrone || (_entry==entry && _soloDungeon==id && _soloRoom==map)) return;
        if (_entry!=entry || _soloDungeon!=id) _throneBattle=_guideOpening=null;
        _entry=entry;
        _soloDungeon=id;
        _soloRoom=map;
        if (!IsThroneRoom(id,map)) return;
        if (Throne is {} resumed) {
            resumed.Tick(now);
            return;
        }
        RecoverBoss(now);
        _recovery=default;
        if (!SoloNormal && map==400004368) {
            _guideOpening=new ThroneBattle(now,_savedHp,false,false);
            return;
        }
        if (!SoloNormal && _guideOpening!=null) _savedHp=_guideOpening.Hp;
        _throneBattle=new ThroneBattle(now,_savedHp,SoloNormal?Cleared.Contains(100000608u):map==400004370,SoloNormal);
    }

    internal bool OnThrone(uint id,uint map,DateTimeOffset entry) => _entry==entry &&
        _soloDungeon==id && _soloRoom==map && Throne!=null;

    internal sealed class ThroneBattle(DateTimeOffset now,uint initial,bool second,bool normal)
    {
        internal bool Second => second;
        internal uint Initial => initial;
        internal uint Hp => Math.Max(1u,initial-Damage);
        internal uint Damage { get; private set; }
        internal bool Deathless => normal && !second && Hp<=5000;
        internal bool ReportedLock;
        internal byte Timer { get; private set; }=21;
        internal DateTimeOffset Due { get; private set; }=now.AddSeconds(60);
        internal uint Pattern { get; private set; }
        internal bool LastPattern { get; private set; }
        internal uint Result { get; private set; }
        internal uint Count { get; private set; }
        internal uint Emblem { get; private set; }

        // 计时与本版 21..26 一致。单人印记只等本队，反击采用同版单人表的 5 次。
        private void End(uint result,DateTimeOffset time)
        {
            Result=result;
            LastPattern=false;
            Pattern=0;
            Timer=21;
            Due=time.AddSeconds(second?90:60);
        }

        internal bool Tick(DateTimeOffset time)
        {
            if (time<Due) return false;
            if (Timer!=21) {
                End(Timer switch {25=>254,26=>259,_=>0},time);
                return true;
            }
            (byte timer,uint pattern,int seconds) next=(second,Hp) switch {
                (false,>8000)=>(22,246,40),
                (false,>4000)=>(23,247,34),
                // 普通二段的 LAST PATTERN START。单人沿用 2p_EndGame_Start
                // 与 Guide_Emblem 指向的同一徽章动作，6000 两支重叠时保留原有 248。
                (true,>6000) when normal=>(25,249,35),
                (true,>4000 and <=6000)=>(24,248,45),
                (true,>2000 and <=4000)=>(25,249,35),
                (true,>500 and <=2000)=>(26,255,30),
                _ => default
            };
            if (next.timer==0) return false;
            LastPattern=normal && second && Hp>6000;
            Timer=next.timer;
            Pattern=next.pattern;
            Due=time.AddSeconds(next.seconds);
            Result=Emblem=0;
            Count=Timer switch {25=>1,26=>5,_=>0};
            return true;
        }

        internal bool Apply(uint key,uint value,DateTimeOffset time)
        {
            // 00697382、00697727 以角色队号减一再加 234。单人只有第一队。
            if (key==234 && value<=10000) {
                Damage=Math.Min(initial,Math.Max(value,Damage));
                return true;
            }
            if (key==250 && value==1 && Timer==25 && time<Due && Count==1) {
                Count=0;
                Emblem=1;
                End(253,time);
                return true;
            }
            if (key==257 && value==1 && Timer==26 && time<Due && Count>0) {
                if (--Count==0) End(258,time);
                return true;
            }
            return false;
        }
    }

    // 普通多人王座：一团共用一份状态，最多三队同时在三王座。
    // 依据 ozma.etc 普通团二阶段第1719-2887行；单人 ThroneBattle 不动。
    internal bool MultiNormal => Admission is {Members.Length:>1,Paid:EntryCostItem};
    private readonly object _multiGate=new();
    private bool _multiInit,_multiStart,_multiSecond,_multiDeathless,_multiDie,_multiRecovery,_multiLast;
    private uint _multiHp=10000,_multiMax=10000,_multiPattern,_multiResult,_multiCount,_multiEmblemParty;
    private readonly uint[] _multiDamage=new uint[3];
    private readonly bool[] _multiEnter=new bool[3],_multiEmblemEnd=new bool[3];
    private readonly uint[] _multiParty=new uint[3];
    private readonly int[] _multiSquad=new int[3];
    private readonly System.Collections.Generic.Dictionary<int,DateTimeOffset> _multiCounterAt=new();
    private byte _multiTimer=21;
    private DateTimeOffset _multiDue,_multiRecoveryDue;
    internal bool MultiDeathless { get { lock(_multiGate) return _multiDeathless; } }

    internal sealed class MultiThroneView
    {
        internal uint Hp,Max,PatternHp,Pattern,Result,Count,EmblemParty,InParty;
        internal uint[] Damage=new uint[3];
        internal bool[] Enter=new bool[3],EmblemEnd=new bool[3];
        internal bool Start,Second,Deathless,Die,Recovery,Last;
        internal byte Timer;
        internal DateTimeOffset Due;
    }

    private uint MultiPatternHpLocked() =>
        Math.Max(1u,_multiMax-Math.Min(_multiMax,_multiDamage[0]+_multiDamage[1]+_multiDamage[2]));
    private int MultiCountLocked() => (_multiEnter[0]?1:0)+(_multiEnter[1]?1:0)+(_multiEnter[2]?1:0);

    private void EnsureMultiLocked()
    {
        if (_multiInit || Phase!=2) return;
        // 二阶段初始化。依据 ozma.etc 第1719-1756行：237/302/303=10000、
        // 239=1、216=1、304=0、227=0、245=0。
        _multiInit=true;
        _multiHp=_multiMax=10000;
        _multiSecond=Cleared.Contains(100000608u);
    }

    private bool SyncMultiSecondLocked(DateTimeOffset now)
    {
        // 608 通关设240=1、242=0。依据 ozma.etc 第2206-2219行。
        if (_multiSecond || !Cleared.Contains(100000608u)) return false;
        _multiSecond=true;
        _multiDeathless=false;
        // 在场时重设计时21为60秒。依据 ozma.etc 第2220-2236行；机制进行中
        // 不打断机制计时，机制结束行为本身会把计时21设为90秒。
        if (_multiPattern==0 && MultiCountLocked()>=1) { _multiTimer=21; _multiDue=now.AddSeconds(60); }
        return true;
    }

    private bool MultiThresholdsLocked(out bool supportOpened,out bool deathlessNow)
    {
        supportOpened=deathlessNow=false;
        if (_multiSecond) return false;
        uint hp=MultiPatternHpLocked();
        bool changed=false;
        // 302<=7000 且608隐藏时开放608。依据 ozma.etc 第2173-2189行。
        if (hp<=7000 && Unlocked.Add(100000608u)) { supportOpened=true; changed=true; }
        // 302<=5000 且未进240时242=1。依据 ozma.etc 第2190-2205行。
        if (hp<=5000 && !_multiDeathless) { _multiDeathless=true; deathlessNow=true; changed=true; }
        return changed;
    }

    private void EndMultiPatternLocked(uint result,DateTimeOffset now)
    {
        _multiResult=result;
        _multiPattern=0;
        _multiLast=false;
        _multiTimer=21;
        _multiDue=now.AddSeconds(_multiSecond?90:60);
    }

    private bool TickMultiLocked(DateTimeOffset now,int[] occupiedSquads)
    {
        bool changed=false;
        // 无人在王座时每5秒回100，上限10000。依据 ozma.etc 第1991-2060行：
        // 计时11每5秒设241=1，随后237/302/303各+100，超过10000截断并停恢复。
        if (MultiCountLocked()==0 && _multiRecovery && _multiHp<10000 && now>=_multiRecoveryDue)
        {
            uint steps=(uint)((now-_multiRecoveryDue).Ticks/(5*TimeSpan.TicksPerSecond))+1;
            _multiHp=Math.Min(10000u,_multiHp+100*steps);
            _multiMax=Math.Min(10000u,_multiMax+100*steps);
            _multiRecoveryDue=_multiRecoveryDue.AddSeconds(5*steps);
            if (_multiHp>=10000) _multiRecovery=false;
            changed=true;
        }
        if (MultiCountLocked()==0 || _multiDue==default || now<_multiDue) return changed;
        if (_multiTimer!=21)
        {
            // 机制计时结束：黑白/五连锁/独自由计时结束收尾，纹章/反击超时失败。
            // 依据 ozma.etc 第2405-2423、2464-2482、2523-2541、2669-2693、2847-2871行。
            EndMultiPatternLocked(_multiTimer switch {25=>254u,26=>259u,_=>0u},now);
            if (_multiResult==254) _multiCount=0;
            return true;
        }
        uint hp=MultiPatternHpLocked();
        (byte timer,uint pattern,int seconds) next=(_multiSecond,hp) switch {
            // 240=0：302>8000黑白40秒、4000<302<=8000五连锁34秒。
            // 依据 ozma.etc 第2365-2404、2424-2463行。
            (false,>8000)=>(22,246,40),
            (false,>4000 and <=8000)=>(23,247,34),
            // 240=1：302>=6000最后机制，沿用单人同一纹章动作；4000<302<=6000
            // 独自45秒、2000<302<=4000纹章35秒、500<302<=2000反击30秒。
            // 依据 ozma.etc 第2483-2522、2542-2595、2694-2738、2872-2887行。
            (true,>=6000)=>(25,249,35),
            (true,>4000 and <=6000)=>(24,248,45),
            (true,>2000 and <=4000)=>(25,249,35),
            (true,>500 and <=2000)=>(26,255,30),
            _=>default
        };
        if (next.timer==0) return changed;
        uint emblemParty=0;
        if (next.pattern==249)
        {
            // 纹章由随机一队执行，249的值是队号。依据 ozma.etc 第2542-2559行
            // [OZMA PATTERN EMBLE ADVENT RANDOM PARTY] 与 2p_emblem_start.act
            // 第48行检查249==raidPartyIndex()。无在场小队时不开始，下次再试。
            var squads=new System.Collections.Generic.List<int>();
            foreach (int squad in occupiedSquads)
                if (squad is >=1 and <=3 && !squads.Contains(squad)) squads.Add(squad);
            if (squads.Count==0) return changed;
            emblemParty=(uint)squads[Random.Shared.Next(squads.Count)];
        }
        _multiLast=_multiSecond && hp>=6000;
        _multiTimer=next.timer;
        _multiPattern=next.pattern;
        _multiDue=now.AddSeconds(next.seconds);
        _multiResult=0;
        _multiEmblemParty=emblemParty;
        if (next.pattern==249)
        {
            _multiEmblemEnd[0]=_multiEmblemEnd[1]=_multiEmblemEnd[2]=false;
            _multiCount=1;
        }
        // 反击总次数按混沌阶段30/35/40/45。依据 ozma.etc 第2739-2806行。
        else _multiCount=next.timer==26 ? (uint)(30+5*Math.Clamp(ChaosLevel,0,3)) : 0;
        return true;
    }

    // present[i]=仍在第i个王座地下城内的小队PartyId；bossParty/bossSquad[i]=
    // 已载入第i个王座领主房的小队（0=无）。只在锁内改状态，不等待、不发包。
    internal bool ReconcileMultiThrone(uint[][] present,uint[] bossParty,int[] bossSquad,
        DateTimeOffset now,out bool supportOpened,out bool boardOpened)
    {
        supportOpened=boardOpened=false;
        if (!MultiNormal || Phase!=2) return false;
        lock(_multiGate)
        {
            EnsureMultiLocked();
            bool changed=SyncMultiSecondLocked(now);
            int was=MultiCountLocked(),before=was;
            for (int i=0;i<3;i++)
            {
                if (bossParty[i]!=0 && !_multiEnter[i])
                {
                    // 进领主房231/232/233=1、229+1。依据 ozma.etc 第1757-1804行。
                    _multiEnter[i]=true;
                    _multiParty[i]=bossParty[i];
                    _multiSquad[i]=bossSquad[i];
                    changed=true;
                    if (before==0)
                    {
                        // 首队进场或全员离开后重进：停恢复、计时21设60秒。
                        // 依据 ozma.etc 第1805-1846、1897-1913行。
                        _multiRecovery=false;
                        if (_multiPattern==0) { _multiTimer=21; _multiDue=now.AddSeconds(60); }
                        if (!_multiStart)
                        {
                            // 229首次变1设230=1并开放609。依据 ozma.etc 第1880-1896行。
                            _multiStart=true;
                            if (Unlocked.Add(100000609u)) boardOpened=true;
                        }
                    }
                    before++;
                }
                else if (_multiEnter[i] && Array.IndexOf(present[i],_multiParty[i])<0)
                {
                    // 放弃/撤退/断线离开该王座图：231/232/233=0、229-1。
                    // 依据 ozma.etc 第2074-2121行。伤害保留到全员离开才结算。
                    _multiEnter[i]=false;
                    _multiParty[i]=0;
                    _multiSquad[i]=0;
                    changed=true;
                    before--;
                }
            }
            if (was>0 && MultiCountLocked()==0 && _multiStart)
            {
                // 全员离开：伤害从237/303扣除后234-236清零，机制清零，
                // 227=1开始恢复。依据 ozma.etc 第1914-1990行。
                uint damage=Math.Min(_multiMax,_multiDamage[0]+_multiDamage[1]+_multiDamage[2]);
                _multiHp=Math.Max(1u,_multiHp-Math.Min(_multiHp,damage));
                _multiMax=Math.Max(1u,_multiMax-damage);
                _multiDamage[0]=_multiDamage[1]=_multiDamage[2]=0;
                _multiPattern=0;
                _multiLast=false;
                _multiTimer=21;
                _multiDue=default;
                _multiRecovery=_multiHp<10000;
                _multiRecoveryDue=now.AddSeconds(5);
                changed=true;
            }
            var occupied=new System.Collections.Generic.List<int>();
            foreach (int squad in bossSquad) if (squad!=0) occupied.Add(squad);
            foreach (int squad in _multiSquad) if (squad!=0) occupied.Add(squad);
            changed|=TickMultiLocked(now,occupied.ToArray());
            changed|=MultiThresholdsLocked(out supportOpened,out _);
            boardOpened|=supportOpened;
            return changed;
        }
    }

    internal bool ApplyMultiThrone(int squad,int character,uint key,uint value,DateTimeOffset now,
        int[] occupiedSquads,out bool changed,out bool supportOpened,out bool deathlessNow)
    {
        changed=supportOpened=deathlessNow=false;
        if (!MultiNormal || Phase!=2 || squad is <1 or >3) return false;
        lock(_multiGate)
        {
            EnsureMultiLocked();
            changed=SyncMultiSecondLocked(now);
            changed|=TickMultiLocked(now,occupiedSquads);
            if (key is >=234 and <=236)
            {
                // 234-236按队号上报累计伤害，只接受本队键、0..10000、单调不减，
                // 重复/旧上报不重复计算。302=303-三队伤害之和。
                if (key-233!=(uint)squad || value>10000) return false;
                uint others=_multiDamage[0]+_multiDamage[1]+_multiDamage[2]-_multiDamage[squad-1];
                uint capped=Math.Min(value,_multiMax>others?_multiMax-others:0);
                if (capped>_multiDamage[squad-1])
                {
                    _multiDamage[squad-1]=capped;
                    changed=true;
                }
                changed|=MultiThresholdsLocked(out supportOpened,out deathlessNow);
                return true;
            }
            if (key is >=250 and <=252)
            {
                // 纹章完成250-252按队号，只接受被选中的一队且只算一次；
                // 301减到0成功253。依据 ozma.etc 第2596-2668行与
                // 2p_emblem_loop.act 第203行按队号写250+队号-1。
                if (key-249!=(uint)squad || value!=1 || _multiTimer!=25 || now>=_multiDue ||
                    _multiEmblemParty!=(uint)squad || _multiEmblemEnd[squad-1]) return false;
                _multiEmblemEnd[squad-1]=true;
                if (_multiCount>0) _multiCount--;
                if (_multiCount==0) EndMultiPatternLocked(253,now);
                changed=true;
                return true;
            }
            if (key==257)
            {
                // 反击成功257每次使256总次数-1，减到0成功258。
                // 依据 ozma.etc 第2807-2846行。单人冷却300毫秒：
                // .act 只有 [RAID SET SYMBOL] 写入点，动作 .ani 长度
                // 在参考资料查不到，依任务指示用300毫秒并注明。
                // 同一人连发不能自己刷完30-45次，不同人互不影响。
                if (value!=1 || _multiTimer!=26 || now>=_multiDue || _multiCount==0) return false;
                if (character!=0 && _multiCounterAt.TryGetValue(character,out var last) &&
                    now-last<TimeSpan.FromMilliseconds(300)) return false;
                if (character!=0) _multiCounterAt[character]=now;
                if (--_multiCount==0) EndMultiPatternLocked(258,now);
                changed=true;
                return true;
            }
            return false;
        }
    }

    internal void MarkMultiThroneDie()
    {
        if (!MultiNormal) return;
        lock(_multiGate)
        {
            EnsureMultiLocked();
            // 任一王座通关238=1。依据 ozma.etc 第2276-2326行。
            _multiDie=true;
            _multiPattern=0;
            _multiLast=false;
            _multiTimer=21;
            _multiDue=default;
            _multiRecovery=false;
        }
    }

    internal MultiThroneView MultiThroneSnapshot()
    {
        lock(_multiGate)
        {
            EnsureMultiLocked();
            return new MultiThroneView {
                Hp=_multiHp,Max=_multiMax,PatternHp=MultiPatternHpLocked(),
                Damage=(uint[])_multiDamage.Clone(),Enter=(bool[])_multiEnter.Clone(),
                EmblemEnd=(bool[])_multiEmblemEnd.Clone(),InParty=(uint)MultiCountLocked(),
                Start=_multiStart,Second=_multiSecond,Deathless=_multiDeathless,Die=_multiDie,
                Recovery=_multiRecovery,Last=_multiLast,Pattern=_multiPattern,Result=_multiResult,
                Count=_multiCount,EmblemParty=_multiEmblemParty,Timer=_multiTimer,Due=_multiDue
            };
        }
    }
}
