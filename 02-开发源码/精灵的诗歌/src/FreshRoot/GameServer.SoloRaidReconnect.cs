#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // prey.etc / fiendwar.etc / ozma.etc / siroco.etc [DISCONN MEMBER WAIT TIME].
    // CloseGameSessionAsync 与 C4 同持命令锁。只保留原战局对象，不保留连接、
    // 角色行、背包、房间击杀或本次牌位。发奖仍由原来的结算和待领牌回执负责。
    private sealed record SoloRaidWait(int Port, long Created, uint Party, DateTimeOffset Until,
        AntonRaid Raid, RaidTitleProgress? Titles, PreyRun? Prey, CosmoFiendWarRun? War, OzmaRun? Ozma, SiroccoRun? Sirocco)
    {
        internal bool Live(byte kind, DateTimeOffset now)
        {
            if (now>=Until || Raid.State!=AntonState.Fighting) return false;
            switch (kind)
            {
                case 10 when Sirocco!=null:
                    Sirocco.Tick(now);
                    return !Sirocco.Failed && !Sirocco.Finished;
                case 9 when Prey!=null:
                    Prey.Tick(now);
                    return !Prey.Failed && !Prey.Finished;
                case 12 when War!=null:
                    War.Tick(now);
                    return !War.Failed && !War.Finished;
                case 8 when Ozma!=null:
                    Ozma.Tick(now);
                    return !Ozma.Failed && !Ozma.Finished;
                default: return false;
            }
        }
    }

    private readonly Dictionary<(string Account,int Id,byte Kind),SoloRaidWait> _soloRaidWait=new();

    private byte RejoinKind(GameSession s) => IsSpecialChannel(s,114) ? (byte)9 :
        IsSpecialChannel(s,115) ? (byte)12 : IsSpecialChannel(s,109) ? (byte)8 :
        IsSpecialChannel(s,113) ? (byte)10 : (byte)0;

    private void ParkDisconnectedSoloRaid(GameSession s)
    {
        if (s.Stream!=null || !s.IsLoopback || !CurrentPlayer(s) ||
            s.Selected is not {} row || s.Phase is not ("Town" or "Dungeon" or "DungeonSelect") ||
            s.SpecialRunKind is not (8 or 9 or 10 or 12) || RejoinKind(s)!=s.SpecialRunKind ||
            s.PartyId==0 || s.SpecialRunPartyId!=s.PartyId || s.SpecialRunMembers!=1 ||
            s.Anton is not {State:AntonState.Fighting} raid || raid.CharacterId!=row.Id ||
            ActiveAdmission(s) is not {Paid:>0,Members.Length:1} pass ||
            pass.Members[0]!=(row.Id,row.AccountId) || RaidAdmission.KindOf(pass.Paid)!=s.SpecialRunKind ||
            _parties.Members(s.PartyId) is not [var owner] || owner!=(row.AccountId,(uint)row.Id)) return;

        var now=DateTimeOffset.UtcNow;
        foreach (var expired in _soloRaidWait.Where(p=>p.Value.Until<=now).Select(p=>p.Key).ToArray())
            _soloRaidWait.Remove(expired);
        var wait=new SoloRaidWait(s.GamePort,CharStore.GetCreated(row),s.PartyId,now.AddSeconds(300),
            raid,s.RaidTitles,s.Prey,s.CosmoFiend,s.Ozma,s.Sirocco);
        if (!wait.Live(s.SpecialRunKind,now)) return;
        // 与撤退使用同一套离场计时。等待区不重复离场，断线不能跳过惩罚。
        if (s.Phase!="Town")
        {
            if (s.Sirocco is {SoloSupport:true} run && !s.SettlementStarted && !s.SettlementPublished)
            {
                // 已到时的虚弱先按自然结束处理，断线不能绕过真棺主动撤退等待。
                run.MirrorSupportEnded(now,out _);
                run.RecordCoffinRetreat(s.DungeonId,s.DungeonEnteredAt,now);
            }
            LeaveClassicRaidMap(s);
        }
        if (!wait.Live(s.SpecialRunKind,now)) return;
        _soloRaidWait[(row.AccountId,row.Id,s.SpecialRunKind)]=wait;
        _log.Write($"DIAG raid-disconnect-wait id={row.Id} raid={raid.Id} until={wait.Until:o}");
    }

    private async Task ResumeDisconnectedSoloRaidAsync(GameSession s)
    {
        if (_soloRaidWait.Count==0 || !s.IsLoopback || !CurrentPlayer(s) ||
            s.Stream is not {} stream || s.Selected is not {} row || s.Phase!="Town" ||
            s.Anton!=null || s.PartyId!=0 || s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0 ||
            s.Prey!=null || s.Ozma!=null || s.CosmoFiend!=null || s.Sirocco!=null) return;
        byte kind=RejoinKind(s);
        var key=(row.AccountId,row.Id,kind);
        if (!_soloRaidWait.TryGetValue(key,out var wait)) return;
        var now=DateTimeOffset.UtcNow;
        if (wait.Created!=CharStore.GetCreated(row) || now>=wait.Until || wait.Raid.State!=AntonState.Fighting)
        {
            _soloRaidWait.Remove(key);
            return;
        }
        if (s.GamePort!=wait.Port) return;
        // 重进只恢复原团，C660 仍校验原团号。不能用已结束的团或其他角色的票。
        var admission=wait.Prey?.Admission ?? wait.War?.Admission ?? wait.Ozma?.Admission ?? wait.Sirocco?.Admission;
        if (admission is not {Paid:>0,Members.Length:1} ||
            admission.Members[0]!=(row.Id,row.AccountId) || wait.Raid.CharacterId!=row.Id ||
            RaidAdmission.KindOf(admission.Paid)!=kind) return;

        // 原团在 300 秒内已真实失败，仍按原实扣记录处理。等待期届满本身不构成失败。
        if (!wait.Live(kind,now))
        {
            if (RememberDisconnectedFailure(s,kind,admission,wait.Ozma,wait.Prey,wait.Sirocco,wait.War,now))
                _soloRaidWait.Remove(key);
            return;
        }
        s.SpecialRunPartyId=s.PartyId=_parties.Join(0,row.AccountId,(uint)row.Id).PartyId;
        s.SpecialRunMembers=1;
        s.SpecialPartyMode=0;
        s.SpecialRunKind=kind;
        s.Anton=wait.Raid;
        s.RaidWaiting=false;
        s.Prey=wait.Prey;
        s.CosmoFiend=wait.War;
        s.Ozma=wait.Ozma;
        s.Sirocco=wait.Sirocco;
        s.RaidTitles=wait.Titles?.ResumeSoloParty(s,wait.Party)==true ? wait.Titles : null;
        _soloRaidWait.Remove(key);
        await SendAsync(stream,s,0,9,NativePartyInfo(s),"raid-rejoin-party9");
        await AntonProjectAsync(stream,s,create:true);
        if (kind==8) await CampSanityAsync(s,arriving:true);
        if (kind==9) await PublishFlightAsync(s,force:true);
        await SendDungeonCountsAsync(stream,s);
        await ActivityFeedbackAsync(stream,s,"已回到原攻坚队。请在战况板选择地下城继续攻坚。");
        _log.Write($"DIAG raid-disconnect-return id={row.Id} raid={wait.Raid.Id} kind={kind}");
    }
}
