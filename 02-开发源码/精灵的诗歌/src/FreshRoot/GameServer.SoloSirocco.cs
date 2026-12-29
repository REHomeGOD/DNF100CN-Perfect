#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class SiroccoRun
{
    internal bool SoloDoors => Admission is {Paid:>0,Members.Length:1,Paths:RaidPath.SiroccoNormal or RaidPath.SiroccoHard};
    internal bool HardDoors => Admission.Paths==RaidPath.SiroccoHard;
    private uint FirstGate => HardDoors ? 100000343u : 100000231u;
    internal bool IsGate(uint id) => SoloDoors && id>=FirstGate && id<FirstGate+4;
    internal bool MatchGate(uint id,uint map) => IsGate(id) && SpecialDungeons.Find(id)?.Boss==map;
    // 232～235 是各门的灵魂顺位，203～206 才是各门固定的脚本回报。
    // 一人无法同时看四个房间。把下一顺位交给本人本次选的未清门，
    // 已清的顺位不动。撤退或超时没有 Cleared 凭据，换门仍是同一步。
    private readonly uint[] _gateRank=[1,2,3,4];
    private uint NextGateRank => 1u+(uint)Cleared.Count(IsGate);

    private void SelectSoloGate(uint id)
    {
        if (!IsGate(id) || Cleared.Contains(id)) return;
        int selected=(int)(id-FirstGate);
        int next=Array.IndexOf(_gateRank,NextGateRank);
        if (next<0 || selected==next) return;
        (_gateRank[next],_gateRank[selected])=(_gateRank[selected],_gateRank[next]);
    }
    private uint _soloMap;
    private DateTimeOffset _visit,_gateDue,_supportEnd;
    private bool _gateAnswered, _supportSpent;
    // 226 是本轮真棺共享的剩余万分比，227～229 是本次虚弱内按线路上报的累计值。
    // 一名玩家一次只能在一张图中。换房或重发同一上报不能重复扣血。
    private uint _coffinHp=10000, _coffinDamage;
    // 引导和小队只有一条真棺线路。按原脚本列出的三种形态依次体验，
    // 仅原表 CHANGE BOSS TYPE 时切换。首房就下发，防止领主入场脚本先读到空值。
    private uint _singleCoffinType;
    // siroco.etc MEMBER RETRY TIME 按各真棺分别配置。该状态只属于本团的一名参战者。
    private readonly Dictionary<uint,DateTimeOffset> _coffinRetryUntil=new();
    private bool CoffinRetryReady(uint id,DateTimeOffset now) =>
        !_coffinRetryUntil.TryGetValue(id,out var until) || now>=until;

    internal int RecordCoffinRetreat(uint id,DateTimeOffset entry,DateTimeOffset now)
    {
        // 当前图已加载且未通关才算主动撤退。虚弱自然结束已由 MirrorSupportEnded
        // 标为 spent，按 KICK OUT DUNGEON NO PENALTY 保留即时重入权。
        if (!SoloSupport || _soloMap!=id || _visit!=entry || entry==default || Phase!=2 ||
            Finished || Failed || Cleared.Contains(id) || _supportSpent || CoffinKey(id)==0 ||
            !CoffinRetryReady(id,now)) return 0;
        // 虚弱时间在撤退前已到，按自然结束处理，不加重入等待。
        if (MirrorSupportEnded(now,out _)) return 0;
        int seconds=SingleLane(id) ? 5 : 150;
        _coffinRetryUntil[id]=now.AddSeconds(seconds);
        return seconds;
    }

    internal uint CoffinHp => _coffinHp;
    internal uint CoffinDamage => _coffinDamage;
    internal DateTimeOffset SupportEnd => _supportEnd;
    internal bool SoloSupport => SoloDoors || Admission is {Paid:10316916,Members.Length:1};

    // 只读取引导和小队的 RESERVE DUNGEON STATE，不把失守时钟当作清图冷却。
    // 预览不改原团，上一场的 Cleared 保留到下一次真实入场供 C46 校验。
    private readonly Dictionary<uint,DateTimeOffset> _supportReopens=new();
    private void ReserveSoloSupport(uint id,DateTimeOffset now)
    {
        int seconds=id switch {
            100000236 or 100000237 or 100000348 or 100000349 => 120,
            100000241 or 100000242 or 100000351 or 100000352 => 90,
            100000265 or 100000266 or 100000363 or 100000364 => 60,
            100000272 or 100000370 => 30,
            100000274 or 100000372 => 60,
            100000273 or 100000371 => 150,
            100000392 or 100000393 or 100000452 or 100000453 => 600,
            100000395 or 100000396 or 100000415 => 600,
            100000455 or 100000456 => 90,
            100000475 => 150,
            _ => 0
        };
        if (seconds>0 && SoloSupport) _supportReopens[id]=now.AddSeconds(seconds);
    }
    private bool SupportReopened(uint id,DateTimeOffset now) =>
        _supportReopens.TryGetValue(id,out var at) && now>=at;
    private DateTimeOffset DawnPausedUntil(uint id) =>
        !Cleared.Contains(id) ? default : _supportReopens.GetValueOrDefault(id,DateTimeOffset.MaxValue);

    internal IEnumerable<(uint Id,DateTimeOffset Until)> SupportTimers(uint cleared,DateTimeOffset now)
    {
        foreach (var (id,at) in _supportReopens) {
            if (id==cleared && now<at) yield return (id,at);
            else if (now<at && (InBreak || Finished || !FloorOpen(id))) yield return (id,default);
        }
    }

    internal void EnterSoloDungeon(uint id,DateTimeOffset now)
    {
        CoinsUsed=0;
        // 预留记录也标识本人选过的左右线。重入支援后再撤退不能借此改线。
        if (SupportReopened(id,now)) Cleared.Remove(id);
    }
    private static bool SingleLane(uint id) => id is 100000411 or 100000471;
    internal static uint CoffinKey(uint id) => id switch
    {
        100000269 or 100000367 or 100000411 or 100000471 => 227,
        100000270 or 100000368 => 228,
        100000271 or 100000369 => 229,
        _ => 0
    };
    internal (byte Kind,uint Key) CoffinTimer(uint id) =>
        SingleLane(id) ? ((byte)4,id) : ((byte)1,HardDoors?100000372u:100000274u);

    internal bool CoffinReport(uint id,uint room,DateTimeOffset entry,uint key,uint value,
        DateTimeOffset now,out bool started)
    {
        started=false;
        uint slot=CoffinKey(id);
        if (!SoloSupport || slot==0 || _soloMap!=id || entry!=_visit || Phase!=2 || _supportSpent ||
            SpecialDungeons.Find(id)?.Boss!=room || !CanEnter(id,now)) return false;
        if (SingleLane(id) && key==225 && value==1) {
            // 引导与小队在六层收到动作脚本的 225 时才开窗。重复通知不延长支援。
            if (_supportEnd!=default) return now<_supportEnd;
            _supportEnd=now.AddSeconds(34);
            started=true;
            return true;
        }
        if (key!=slot || value>_coffinHp || now>=_supportEnd) return false;
        // 同一次虚弱内 227～229 是本线路累计值。较早的值重发不能抹去已确认伤害。
        _coffinDamage=Math.Max(_coffinDamage,value);
        return true;
    }

    internal void FinishCoffin()
    {
        _coffinHp=_coffinDamage=0;
        _supportEnd=default;
        _supportSpent=true;
    }
    internal DateTimeOffset GateEnd => _gateDue;
    internal DawnVisit? Dawn { get; private set; }

    // siroco.etc 964、4515。梦幻之黎明入口同时激活三项支援，无法一人留在城内再去其他地图。
    // 已由本人打完的支援本次保留，未打的依照原生周期到期，进入其他房间不重置。
    internal sealed class DawnVisit(uint first,DateTimeOffset started,Func<uint,DateTimeOffset> pausedUntil)
    {
        private static readonly int[] Periods=[65,55,40];
        private readonly uint?[] _last=new uint?[3];
        internal uint Map(int i) => first+(uint)i;
        internal bool Active(int i,DateTimeOffset now) => now>=pausedUntil(Map(i));
        private DateTimeOffset From(int i)
        {
            var until=pausedUntil(Map(i));
            return until>started ? until : started;
        }
        internal uint Count(int i,DateTimeOffset now) => !Active(i,now) ? 0 :
            (uint)Math.Max(0,Math.Floor((now-From(i)).TotalSeconds/Periods[i]));
        internal DateTimeOffset Due(int i,DateTimeOffset now) =>
            From(i).AddSeconds((Count(i,now)+1)*Periods[i]);
        internal bool Changed(int i,DateTimeOffset now)
        {
            uint count=Count(i,now);
            if (_last[i]==count) return false;
            _last[i]=count;
            return true;
        }
    }

    internal void BeginSoloVisit(uint id,DateTimeOffset entry)
    {
        if (_soloMap==id && _visit==entry) return;
        EndSoloVisit();
        _soloMap=id;
        _visit=entry;
        // 普通和困难的 7/99999 均为 300 秒。单人每门单独计时，换房不重置。
        if (IsGate(id)) {
            SelectSoloGate(id);
            _gateDue=entry.AddSeconds(300);
        }
        if (SoloDoors && id==FirstGate+7) Dawn=new DawnVisit(FirstGate+4,entry,DawnPausedUntil);
        // 引导和小队在这一层任一图入场时启用 65、55、40 秒三项联动。
        if (!SoloDoors && SoloSupport && id is >=100000391 and <=100000394 or >=100000451 and <=100000454)
            Dawn=new DawnVisit(id<100000451 ? 100000391u : 100000451u,entry,DawnPausedUntil);
    }
    internal void EndSoloVisit()
    {
        _soloMap=0;
        _visit=_supportEnd=_gateDue=default;
        Dawn=null;
        _gateAnswered=_supportSpent=false;
        _coffinDamage=0;
    }
    internal bool WaitForGate(uint id,uint map,DateTimeOffset entry) => MatchGate(id,map) &&
        (!_gateAnswered || _soloMap!=id || _visit!=entry);

    internal bool GateReport(uint id,uint map,DateTimeOffset entry,uint key,uint value,DateTimeOffset now,
        out bool reset)
    {
        reset=false;
        if (!MatchGate(id,map) || _soloMap!=id || _visit!=entry || !CanEnter(id,now) ||
            key!=203+id-FirstGate || value!=1) return false;
        if (_gateAnswered && now<_gateDue) return true;
        // 每个门将自己的 proc.act 在 HP<=1 发 203..206，只有当前门可上报。
        // 仍须先到当前门将房并收到它自己的 1 HP 上报。只在 C39 真实击杀后记入 Cleared。
        reset=now>=_gateDue || _gateRank[id-FirstGate]!=NextGateRank;
        _gateAnswered=!reset;
        return true;
    }

    internal (uint Key,uint Value)[] GateSymbols(bool reset=false)
    {
        // etc_1.act、etc_2.act 要求四个标记都为 1 才能退出等待。
        // 只解除本次已打至 1 HP 的门将，先前或后续地图仍由各自的击杀记录推进。
        uint met=_gateAnswered?1u:0u;
        return [(201,0),(232,_gateRank[0]),(233,_gateRank[1]),(234,_gateRank[2]),(235,_gateRank[3]),
            (203,met),(204,met),(205,met),(206,met),(202,reset?1u:0u)];
    }

    internal (uint Dungeon,byte State)[] SoloFloorStates(DateTimeOffset now)
    {
        var states=new List<(uint,byte)>();
        uint from=Phase==1 && !InBreak ? FirstGate : HardDoors ? 100000359u : 100000261u;
        uint to=Phase==1 && !InBreak ? FirstGate+15 : from+13;
        void Add(uint dungeon) {
            if (Admission.Allows(dungeon))
                states.Add((dungeon,PreviewEntry(dungeon,now)?(byte)0:Cleared.Contains(dungeon)?(byte)3:(byte)2));
        }
        for (uint id=from;id<=to;id++) Add(id);
        if (HardDoors && Phase==1 && !InBreak) Add(100000374);
        return states.ToArray();
    }

    internal (uint Key,uint Value)[] MirrorSymbols(uint id,uint room,DateTimeOffset now)
    {
        bool boss=SpecialDungeons.Find(id)?.Boss==room;
        uint yes(bool b)=>b?1u:0u;
        if (!SoloDoors) {
            // 引导与小队共用怪物和机关，脚本读取 212～214、217/218 和 219。
            // 只把本团实际完成的同路线支援映射给房内脚本，不代替击杀。
            uint start=id<100000447 ? 100000387u : 100000447u;
            if (Phase==1) {
                uint index=id-start;
                uint layer=index==0 ? 0u : index<8 ? 1u : index<12 ? 2u : 3u;
                return [(201,layer),(203,yes(Cleared.Contains(start))),(204,1),(205,1),(206,1),
                    (211,yes(Dawn!=null)),(212,Dawn?.Count(0,now)??0),
                    (213,Dawn?.Count(1,now)??0),(214,Dawn?.Count(2,now)??0),
                    (217,yes(Cleared.Contains(start+12))),(218,yes(Cleared.Contains(start+13)))];
            }
            uint second=start+16;
            bool aligned=Cleared.Contains(second+11);
            bool lane=SingleLane(id);
            return [(201,id==second ? 4u : id==second+4 || id==second+6 ? 5u : 6u),
                (219,yes(id==second+6 && Cleared.Contains(second+4))),
                (221,_singleCoffinType),(225,yes(lane && boss && now<_supportEnd)),(226,_coffinHp),(227,lane?_coffinDamage:0),
                (230,yes(aligned)),(240,yes(Cleared.Contains(second+6)))];
        }
        if (Phase==1) {
            uint floor=id<FirstGate+8 ? 1u : id<FirstGate+12 ? 2u : 3u;
            return [(201,floor),(202,0),(203,0),(204,0),(205,0),(206,0),
                (211,yes(Dawn!=null)),(212,Dawn?.Count(0,now)??0),
                (213,Dawn?.Count(1,now)??0),(214,Dawn?.Count(2,now)??0),
                (217,yes(Cleared.Contains(FirstGate+12))),(218,yes(Cleared.Contains(FirstGate+(HardDoors?12u:13u))))];
        }
        uint first=HardDoors ? 100000359u : 100000261u;
        uint offset=id-first;
        bool one=offset==6 && Cleared.Contains(first+4);
        bool two=offset==7 && Cleared.Contains(first+5);
        bool lined=Cleared.Contains(first+11);
        bool final=offset is >=8 and <=10;
        bool loxy=final && lined && Cleared.Contains(first+13);
        if (boss && !_supportSpent && _supportEnd==default && (one || two || loxy))
            _supportEnd=now.AddSeconds(loxy ? (HardDoors?30:34) : 60);
        bool active=boss && now<_supportEnd;
        // 三个真棺分属三种本版形态，不能全用 0 号。支援的倒计时从本人进入对应首领房开始。
        return [(201,offset<4 ? 4u : offset<8 ? 5u : 6u),(219,yes(one && active)),(220,yes(two && active)),
            (221,0),(222,1),(223,2),(225,yes(loxy && active)),(226,_coffinHp),(230,yes(lined)),
            (227,offset==8?_coffinDamage:0),(228,offset==9?_coffinDamage:0),(229,offset==10?_coffinDamage:0),
            (236,yes(final)),(237,yes(offset==8)),(238,yes(offset==9)),(239,yes(offset==10)),
            (240,yes(offset==8 && boss)),(241,yes(offset==9 && boss)),(242,yes(offset==10 && boss))];
    }

    // 真棺虚弱结束后，两张支援图要重新打，客户端的倒计时一并清掉。
    internal bool CoffinSupportsReset => SoloDoors && _supportSpent && !Finished && CoffinKey(_soloMap)!=0;

    internal bool MirrorSupportEnded(DateTimeOffset now,out bool coffin)
    {
        coffin=false;
        if (_supportEnd==default || now<_supportEnd) return false;
        if (CoffinKey(_soloMap)!=0) {
            coffin=true;
            // 按真实击杀走原来的结束和翻牌。仅收到伤害报告不代替击杀。
            _coffinHp=Math.Max(1u,_coffinHp-_coffinDamage);
            _coffinDamage=0;
            if (SingleLane(_soloMap)) _singleCoffinType=(_singleCoffinType+1)%3;
            if (SoloDoors) {
                var (_,support)=CoffinTimer(_soloMap);
                Cleared.Remove(support-2);
                Cleared.Remove(support);
                _supportReopens.Remove(support-2);
                _supportReopens.Remove(support);
            }
        }
        _supportEnd=default;
        _supportSpent=true;
        return true;
    }
}

public sealed partial class GameServer
{
    private async Task PublishDawnAsync(GameSession s,SiroccoRun run,DateTimeOffset now,bool loading)
    {
        if (run.Dawn is not {} dawn) return;
        for (int i=0;i<3;i++) {
            if (!dawn.Active(i,now)) continue;
            bool changed=dawn.Changed(i,now);
            if (!loading && !changed) continue;
            if (!loading) await SendToSessionAsync(s,0,570,
                RaidSymbols((212u+(uint)i,dawn.Count(i,now))),"sirocco-dawn570");
            await SendToSessionAsync(s,0,583,RaidCountdown(1,dawn.Map(i),dawn.Due(i,now),now),"sirocco-dawn583");
        }
    }

    private async Task StopSiroccoSignalsAsync(GameSession s,SiroccoRun run,DateTimeOffset now)
    {
        if (!run.SoloSupport || !SoloRaidMember(s,run.Admission)) return;
        if (SiroccoRun.CoffinKey(s.DungeonId)!=0) {
            int wait=run.RecordCoffinRetreat(s.DungeonId,s.DungeonEnteredAt,now);
            if (wait>0)
                await ActivityFeedbackAsync(s.Stream!,s,$"已撤出真棺，{wait} 秒后可以再次进入这张图。");
            var (type,timer)=run.CoffinTimer(s.DungeonId);
            await SendToSessionAsync(s,0,570,
                RaidSymbols((225,0),(226,run.CoffinHp),(227,0),(228,0),(229,0)),"sirocco-coffin-end570");
            await SendToSessionAsync(s,0,583,RaidCountdown(type,timer,default,now),"sirocco-coffin-stop583");
            if (run.CoffinSupportsReset) {
                await SendToSessionAsync(s,0,583,RaidCountdown(2,timer-2,default,now),"sirocco-press-reset583");
                await SendToSessionAsync(s,0,583,RaidCountdown(2,timer,default,now),"sirocco-roxy-reset583");
            }
        }
        if (run.IsGate(s.DungeonId)) {
            await SendToSessionAsync(s,0,570,RaidSymbols((202,0),(203,0),(204,0),(205,0),(206,0)),"sirocco-gate-clear570");
            await SendToSessionAsync(s,0,583,RaidCountdown(7,99999,default,now),"sirocco-gate-stop583");
        }
        if (run.Dawn is {} dawn) {
            await SendToSessionAsync(s,0,570,RaidSymbols((211,0),(212,0),(213,0),(214,0)),"sirocco-dawn-clear570");
            for (int i=0;i<3;i++) if (dawn.Active(i,now) || dawn.Map(i)==s.DungeonId)
                await SendToSessionAsync(s,0,583,RaidCountdown(1,dawn.Map(i),default,now),"sirocco-dawn-stop583");
        }
    }

    private async Task LoadSoloSiroccoAsync(GameSession s,DateTimeOffset now)
    {
        if (s.Sirocco is not {SoloSupport:true} run ||
            !run.CanEnter(s.DungeonId,now)) return;
        run.BeginSoloVisit(s.DungeonId,s.DungeonEnteredAt);
        bool gate=run.IsGate(s.DungeonId);
        var fields=gate?run.GateSymbols():run.MirrorSymbols(s.DungeonId,s.MapId,now);
        await SendToSessionAsync(s,0,570,RaidSymbols(fields),"sirocco-solo570");
        if (SiroccoRun.CoffinKey(s.DungeonId)!=0 && now<run.SupportEnd)
            await SendCoffinTimerAsync(s,run,now);
        if (run.SoloDoors)
            await SendToSessionAsync(s,0,572,RaidStates(run.SoloFloorStates(now)),"sirocco-solo572");
        if (gate) {
            await SendToSessionAsync(s,0,583,RaidCountdown(7,99999,run.GateEnd,now),"sirocco-gate583");
            if (run.MatchGate(s.DungeonId,s.MapId))
                await ActivityFeedbackAsync(s.Stream!,s,$"这是第 {run.Cleared.Count(run.IsGate)+1} 扇破坏之门。击败门将后回营，可任选尚未攻破的门。");
        }
        else await PublishDawnAsync(s,run,now,true);
    }

    private async Task<bool> ReceiveSiroccoSymbolAsync(GameSession s,uint key,uint value,DateTimeOffset now)
    {
        if (s.Sirocco is not {SoloSupport:true} run) return false;
        if (SiroccoRun.CoffinKey(s.DungeonId)!=0) {
            if (run.SupportEnd!=default && now>=run.SupportEnd) {
                await CheckSiroccoSupportAsync(s,now);
                return s.Phase=="Town";
            }
            if (!run.CoffinReport(s.DungeonId,s.MapId,s.DungeonEnteredAt,key,value,now,out bool started)) return false;
            // 已经确认过更高的伤害时，同步本轮实际累计值。225 仍是开窗信号。
            uint confirmed=key==225 ? value : run.CoffinDamage;
            await SendToSessionAsync(s,0,570,RaidSymbols((key,confirmed)),"sirocco-coffin-report570");
            if (started) await SendCoffinTimerAsync(s,run,now);
            return true;
        }
        if (!run.GateReport(s.DungeonId,s.MapId,s.DungeonEnteredAt,key,value,now,out bool reset)) return false;
        await SendToSessionAsync(s,0,570,RaidSymbols(run.GateSymbols(reset)),"sirocco-gate-release570");
        if (reset) {
            await ActivityFeedbackAsync(s.Stream!,s,now>=run.GateEnd ? "本门 300 秒已到，请撤退重试。" :
                "门将顺序已变化，请回营重进尚未攻破的门。");
        }
        return true;
    }

    private async Task SendCoffinTimerAsync(GameSession s,SiroccoRun run,DateTimeOffset now)
    {
        var (type,key)=run.CoffinTimer(s.DungeonId);
        await SendToSessionAsync(s,0,583,RaidCountdown(type,key,run.SupportEnd,now),"sirocco-coffin583");
    }

    private async Task UpdateSiroccoDoorsAsync(GameSession s,SiroccoRun run,DateTimeOffset now)
    {
        if (!run.SoloSupport || !SoloRaidMember(s,run.Admission)) return;
        if (run.CompletedAt(s.DungeonId)) run.FinishCoffin();
        await StopSiroccoSignalsAsync(s,run,now);
        foreach (var (id,until) in run.SupportTimers(s.DungeonId,now))
            await SendToSessionAsync(s,0,583,RaidCountdown(2,id,until,now),"sirocco-support-reopen583");
        // 通关后的阶段与选图统一由 PublishRaidBoardAsync 按准入名单同步。
    }

    private async Task CheckSiroccoSupportAsync(GameSession s,DateTimeOffset now)
    {
        if (s.Sirocco is not {SoloSupport:true,Finished:false,Failed:false} run ||
            !SoloScriptRoom(s,run.Admission)) return;
        if (run.IsGate(s.DungeonId) && run.GateEnd!=default && now>=run.GateEnd) {
            await ActivityFeedbackAsync(s.Stream!,s,"本门 300 秒已到，已撤退。其他已攻破的门不重置。");
            await RetreatSpecialPartyAsync(s.Stream!,s,"sirocco-solo-gate",[1,2,1]);
            return;
        }
        await PublishDawnAsync(s,run,now,false);
        if (!run.MirrorSupportEnded(now,out bool coffin)) return;
        if (coffin) {
            // 本版支援结束后无惩罚退图，普通和困难需依次重新支援。原有阶段与门票仍有效。
            await ActivityFeedbackAsync(s.Stream!,s,run.SoloDoors
                ? "真棺虚弱结束，伤害已计入。可再次攻破支援地下城。"
                : "真棺虚弱结束，伤害已计入。可以重新进入真棺。");
            await RetreatSpecialPartyAsync(s.Stream!,s,"sirocco-coffin",[1,2,1]);
            return;
        }
        await SendToSessionAsync(s,0,570,RaidSymbols((219,0),(220,0),(225,0)),"sirocco-support-end570");
    }
}
