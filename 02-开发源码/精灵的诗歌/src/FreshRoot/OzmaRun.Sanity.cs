#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace FreshRoot;

public sealed partial class OzmaRun
{
    // 按本次攻坚入场表保存。成员包 AntonPackets.Member 的第一个 U16 是本团 UID。
    // 当前值用完整角色号索引，仅在 N2066 写入时转成团员 UID。
    private sealed class Gauge
    {
        internal int Value=SanityStart;
        internal int PatternBonus;
        internal bool Camp;
        internal DateTimeOffset Since;
        internal bool Accelerated;
        internal DateTimeOffset LastLoad;
    }
    private readonly Dictionary<int,Gauge> _gauges=new();
    // 攻坚队名单的「地下城通关」。进入二阶段重新计算。
    private readonly Dictionary<int,(byte Phase,int Count)> _stageClears=new();
    // 多人階段獎勵參與/領取紀錄，只在記憶體。依據 ozma.etc 普通團
    // 一階段第137-143行、二階段第1546-1627行 [CLEAR REWARD ITEM] 是
    // 階段層級獎勵（party_card/squad_item），[MINIMAL DUNGEON CLEAR
    // COUNT] 一階段2、二階段1；全團發但要有參與，不能掛機營地領。
    private readonly HashSet<(int Character,byte Phase)> _phaseEntered=new();
    private readonly HashSet<(int Character,byte Phase)> _phaseRewarded=new();

    internal void NotePhaseEntry(int character,uint dungeon)
    {
        if (!MultiNormal) return;
        byte phase=IsPhase1(dungeon) ? (byte)1 : IsPhase2(dungeon) ? (byte)2 : (byte)0;
        if (phase==0) return;
        lock (_gauges) _phaseEntered.Add((character,phase));
    }

    internal bool PhaseRewardClaimed(int character,byte phase)
    {
        lock (_gauges) return _phaseRewarded.Contains((character,phase));
    }

    // 參與門檻：進過該階段地下城，且（該階段有通關紀錄，或階段結束
    // 當下人還在該階段地下城內）。只在營地掛機、從未進圖者不領；
    // 進圖後回營且無通關紀錄者也不領。同一人同一場每階段只領一次，
    // 領取標記在 run 記憶體，斷線重連不重發。
    internal bool TryClaimPhaseReward(int character,byte phase,bool inPhaseDungeon)
    {
        if (!MultiNormal) return false;
        bool complete=phase switch
        {
            1 => FirstExit!=0 && Phase1Main.All(Cleared.Contains),
            2 => Finished && !Failed && CompletedAt(LastExit),
            _ => false
        };
        if (!complete) return false;
        lock (_gauges)
        {
            if (!_phaseEntered.Contains((character,phase)) ||
                _phaseRewarded.Contains((character,phase))) return false;
            var clears=_stageClears.GetValueOrDefault(character);
            if (!inPhaseDungeon && !(clears.Phase==phase && clears.Count>=1)) return false;
            return _phaseRewarded.Add((character,phase));
        }
    }

    // 存檔失敗時退回標記，讓本人自己的結算仍可領。
    internal void ReleasePhaseReward(int character,byte phase)
    {
        lock (_gauges) _phaseRewarded.Remove((character,phase));
    }
    private int _sanityLimit=SanityMax;
    private DateTimeOffset _healingUntil;
    private int _sanityPhase=1;
    internal readonly SemaphoreSlim SanityDelivery=new(1,1);

    // 黑色大地纹样「毁灭」每阶提高理智上限。只看开团时的刻印，中途不变。
    internal void RegisterGauges(IEnumerable<CharRow> participants)
    {
        var rows=participants.ToArray();
        lock (_gauges)
            foreach (var member in Admission.Members)
            {
                var row=rows.FirstOrDefault(p=>p.Id==member.Id && p.AccountId==member.Item2);
                _gauges.TryAdd(member.Id,new Gauge
                {
                    PatternBonus=CharStore.OzmaPatternStages(row)[0] switch {1=>30,2=>50,3=>70,_=>0}
                });
            }
    }

    private int SanityCap(Gauge g) => _sanityLimit+g.PatternBonus;

    private bool GuideHealing => Admission.Paid==490021190;

    // ozma.etc 的普通团在二阶段初始化时回满。引导和小队在各自的
    // 卡赞通关、进入休整时已经回满，不等选下一张图，也不在换图时重复触发。
    private bool SyncSanityPhase(DateTimeOffset now)
    {
        if (_sanityPhase==2 || (Phase!=2 && !(InBreak && FirstExit is 400001552 or 400001557))) return false;
        _sanityPhase=2;
        foreach (var g in _gauges.Values)
        {
            g.Value=SanityCap(g);
            g.Since=now;
        }
        return true;
    }

    // 多人二阶段名单下发前先回满理智，SeatFor 才能读到新值。
    internal bool SyncSecondPhaseSanity(DateTimeOffset now) => SyncSanityPhase(now);

    internal bool MayEnterThrone(uint dungeon,int character,DateTimeOffset now)
    {
        if (!Phase2Throne.Contains(dungeon)) return true;
        lock (_gauges)
        {
            SyncSanityPhase(now);
            return _gauges.TryGetValue(character,out var g) && g.Value>=ThroneEnterSanity;
        }
    }

    internal void LoadSanity(int character,DateTimeOffset entry,DateTimeOffset now)
    {
        lock (_gauges)
        {
            SyncSanityPhase(now);
            if (_gauges.TryGetValue(character,out var g))
            {
                g.Camp=false;
                g.LastLoad=entry;
                g.Since=now;
            }
        }
    }

    internal bool ReportSanity(int character,DateTimeOffset entry,byte value)
    {
        lock (_gauges)
        {
            if (!_gauges.TryGetValue(character,out var g) || g.Camp ||
                entry==default || entry!=g.LastLoad || value>SanityCap(g) || value==g.Value) return false;
            // C1898 是已变化的余量，允许合并数次受击。营地、复活及阶段恢复由服务端处理。
            // 内心地图归零后客户端完成自我挑战回到 50，不能用普通上报任意加点。
            if (value>g.Value && !(g.Value==0 && value==50)) return false;
            g.Value=value;
            return true;
        }
    }

    internal void SanityCoin(int character,DateTimeOffset entry)
    {
        lock (_gauges)
            if (_gauges.TryGetValue(character,out var g) && !g.Camp && g.LastLoad==entry)
                g.Value=Math.Max(g.Value,50);
    }

    private bool _guideArmis;
    internal bool SanitySupport(bool expand,bool heal,DateTimeOffset now)
    {
        lock (_gauges)
        {
            bool changed=SyncSanityPhase(now);
            // 引导和小队以 AREA1 BUFF、ARMIS BUFF 从 0 变为 1 为触发条件。
            // 撤退只重开地图，不重新置零这两个标记。普通团的 609 仍能按原表再开。
            if (GuideHealing)
            {
                if (expand && _sanityLimit==SanityExpandMax || heal && _guideArmis) return changed;
                if (heal) _guideArmis=true;
            }
            if (expand) _sanityLimit=SanityExpandMax;
            if (expand || heal)
            {
                // 普通团 300 秒。引导与小队使用原表的第二套参数。
                _healingUntil=now.AddSeconds(GuideHealing ? 1800 : 300);
                foreach (var g in _gauges.Values) if (g.Camp) g.Since=now;
            }
            return changed || expand || heal;
        }
    }

    internal void ArriveCamp(int character,bool accelerated,DateTimeOffset now)
    {
        lock (_gauges)
        {
            SyncSanityPhase(now);
            if (!_gauges.TryGetValue(character,out var g) || g.Camp) return;
            g.Value=Math.Max(10,g.Value);
            g.Camp=true;
            g.Since=now;
            g.Accelerated=accelerated;
            g.LastLoad=default;
        }
    }

    // 按实际营地停留时间累计，不由心跳次数决定。换戒、GM 暂停不追溯加速。
    internal bool RecoverInCamp(int character,DateTimeOffset now,bool accelerate,out bool used)
    {
        used=false;
        lock (_gauges)
        {
            bool changed=SyncSanityPhase(now);
            if (!_gauges.TryGetValue(character,out var g) || !g.Camp || now<g.Since) return changed;
            if (g.Accelerated!=accelerate)
            {
                g.Accelerated=accelerate;
                g.Since=now;
                return changed;
            }
            long step=TimeSpan.TicksPerSecond*5/(accelerate?2:1);
            long intervals=(now-g.Since).Ticks/step;
            if (intervals==0) return changed;
            long bonus=Math.Clamp((_healingUntil-g.Since).Ticks/step,0,intervals);
            g.Since=g.Since.AddTicks(intervals*step);
            if (g.Value>=SanityCap(g)) return changed;
            int points=GuideHealing?10:5;
            g.Value=(int)Math.Min(SanityCap(g),g.Value+(intervals+bonus)*points);
            used=accelerate;
            return true;
        }
    }

    internal void CountStageClear(int character)
    {
        // 通关一阶段领主时 Phase 仍为 1，这次通关计入一阶段。
        lock (_gauges)
        {
            var old=_stageClears.GetValueOrDefault(character);
            _stageClears[character]=(Phase,old.Phase==Phase ? old.Count+1 : 1);
        }
    }

    internal AntonPackets.SeatState SeatFor(CharRow row)
    {
        lock (_gauges)
        {
            var clears=_stageClears.GetValueOrDefault(row.Id);
            byte count=clears.Phase==Phase ? (byte)Math.Min(byte.MaxValue,clears.Count) : (byte)0;
            return _gauges.TryGetValue(row.Id,out var g)
                ? new(count,CharStore.OzmaPatternStages(row),(uint)g.Value,(uint)SanityCap(g))
                : new(count,CharStore.OzmaPatternStages(row),0,0);
        }
    }

    // ozma.etc.symbol：305 为理智上限，214 为上限已扩展。未下发时客户端按 0 处理。
    // 201、211~213、221~223 是普通团的混沌阶段（右上角牛头）。
    internal (uint Key,uint Value)[] StageSymbols()
    {
        uint limit;
        lock (_gauges) limit=(uint)_sanityLimit;
        var list=new List<(uint,uint)> {(214,limit>SanityMax?1u:0u),(305,limit)};
        if (Admission?.Paid!=EntryCostItem) return list.ToArray();
        list.Add((201,(uint)ChaosLevel));
        for (uint i=0;i<3;i++)
        {
            uint done=Cleared.Contains(Phase1Chaos[i])?1u:0u;
            list.Add((211+i,done));
            list.Add((221+i,done));
        }
        return list.ToArray();
    }

    internal byte[] SanityPacket()
    {
        lock (_gauges)
        {
            var bytes=new List<byte>(4+13*_gauges.Count);
            Wire.PutU32(bytes,(uint)_gauges.Count);
            foreach (var member in Admission.Members)
            {
                Wire.PutU32(bytes,unchecked((ushort)member.Id));
                Wire.PutU32(bytes,(uint)_gauges[member.Id].Value);
                Wire.PutU32(bytes,(uint)SanityCap(_gauges[member.Id]));
                // 末位布尔标志的业务意义尚未核实，不借它触发死亡或强制离场。
                bytes.Add(0);
            }
            return bytes.ToArray();
        }
    }
}
