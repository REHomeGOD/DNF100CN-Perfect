#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 单人图内选图。普通 C45 继续走本房的门表。C15 只预览，C16 才离开当前图，
    // 回营成功后由原 C16 重新核验、开图。入场名单、票据和阶段都属于原攻坚队。
    private async Task<bool> HandleSoloRaidLinkAsync(Stream stream,GameSession s,string remote,
        ushort op,byte[] body)
    {
        if (op is 15 or 16 && _specialDispatch.Value!=s && s.Phase=="Dungeon" &&
            s.SpecialRunKind==8 && s.Ozma is {Phase:1} partyRun &&
            ActiveAdmission(s) is {Paid:>0,Members.Length:>1} partyPass &&
            partyRun.Admission==partyPass &&
            s.DungeonId is 100000592 or 100000597 or 100000602)
            return await HandleOzmaPartyLinkAsync(stream,s,remote,op,body,partyRun,partyPass);
        if (op is not (15 or 16) || _specialDispatch.Value==s || s.Phase!="Dungeon" ||
            s.SpecialRunKind is not (8 or 10) || ActiveAdmission(s) is not {Paid:>0,Members.Length:1} pass ||
            !SoloRaidMember(s,pass) || !pass.Allows(s.DungeonId)) return false;
        bool gates=s.SpecialRunKind==10 && s.Sirocco is {SoloSupport:true} mirrors &&
            (mirrors.IsGate(s.DungeonId) || s.DungeonId is 100000387 or 100000447);
        bool area=s.SpecialRunKind==8 && s.Ozma is {SoloNormal:true,Phase:1} &&
            s.DungeonId is 100000592 or 100000597 or 100000602;
        if (!gates && !area) return false;

        async Task<bool> Refuse(string reason)
        {
            await SendAsync(stream,s,1,op,Packets.Fail(20),"solo-raid-link-denied");
            await ActivityFeedbackAsync(stream,s,reason);
            return true;
        }

        if (s.Stream!=stream || !s.RaidMapOpen || s.PlayerDead || s.DungeonEnteredAt==default ||
            s.MapId==0 || s.SpecialPeerReadyMap!=s.MapId || s.PendingRoom!=null ||
            (op==15 ? body.Length!=4 : body.Length!=25 || body[4]>4))
            return await Refuse("请在当前房间加载完成后重新选图。");

        uint request=BitConverter.ToUInt32(body,0);
        uint target=0;
        var now=DateTimeOffset.UtcNow;
        if (area)
        {
            if (!RaidCombatOpen(s,now) || OzmaAreaDestination(s.DungeonId,s.MapId) is not {} link)
                return await Refuse("请先前往攻坚地图上对应的地下城入口。");
            if (!OzmaDoorCleared(s)) return await Refuse("请先清理当前房间的敌人。");
            target=link.Dungeon;
        }
        else if (!s.SettlementStarted || s.Sirocco is not {Phase:1,InBreak:false,Failed:false,Finished:false} run ||
            !run.Cleared.Contains(s.DungeonId) || !ClearedPaidRaidRoom(s) ||
            SpecialDungeons.Find(s.DungeonId)?.Boss!=s.MapId || !SiroccoDoorCleared(s))
            return await Refuse("请先击败本图的门将。");

        var open=RaidSelection(s,pass,now).Where(id=>target==0 || id==target).ToArray();
        if (open.Length==0 || (op==16 || request!=0) && !open.Contains(request))
            return await Refuse("当前入口不能进入该地下城，请查看攻坚地图上的开放状态。");
        if (op==15)
        {
            var list=new List<byte>(2+open.Length*5);
            Wire.PutU16(list,checked((ushort)open.Length));
            foreach (uint id in open) { Wire.PutU32(list,id); list.Add(1); }
            await SendAsync(stream,s,1,15,[1,1,0],"solo-raid-link15");
            await SendAsync(stream,s,0,5,list.ToArray(),"solo-raid-link5");
            await SendAsync(stream,s,0,27,new byte[47],"solo-raid-link27");
            return true;
        }

        // 门将有原生通关结算。区域走普通撤退，不结算区域，也不把占位物当首领。
        if (gates && !s.SettlementPublished)
        {
            await DispatchCoreAsync(stream,s,remote,46,[]);
            if (!s.SettlementPublished) return await Refuse("本次通关尚未保存，请先完成结算。");
        }
        await RetreatSpecialPartyAsync(stream,s,remote,gates ? [] : [1,2,1],clearedReturn:gates);
        if (s.Phase!="Town" || s.RaidMapOpen || ActiveAdmission(s)!=pass ||
            !SoloRaidMember(s,pass) || !RaidSelection(s,pass,DateTimeOffset.UtcNow).Contains(request))
            return await Refuse("攻坚状态已变化，请重新查看攻坚地图。");
        // false 让本次原始 C16 继续分派一次，绝不伪造第二次入场。
        return false;
    }

    // 多人区域门口进下一张。目标只认 ozma.etc 第84-85行
    // [CHECK ENTER DUNGEON] 对应表；C16 难度0-4都收，实际入场按
    // 目标 DGN 的 [designate dungeon difficulty] 4。只动本小队，
    // 先整队回营，再让原 C16 走既有小队入场分派。
    private async Task<bool> HandleOzmaPartyLinkAsync(Stream stream,GameSession s,string remote,
        ushort op,byte[] body,OzmaRun run,RaidAdmission pass)
    {
        async Task<bool> Refuse(string reason)
        {
            await SendAsync(stream,s,1,op,Packets.Fail(20),"ozma-party-link-denied");
            await ActivityFeedbackAsync(stream,s,reason);
            return true;
        }
        var now=DateTimeOffset.UtcNow;
        var party=SpecialMembers(s);
        if (s.Stream!=stream || !OzmaMember(s,run) || !pass.Allows(s.DungeonId) ||
            party.Length==0 || party.Length!=s.SpecialRunMembers || party.Length>4 ||
            (op==15 ? body.Length!=4 : body.Length!=25 || body[4]>4))
            return await Refuse("攻坚状态已变化，请重新查看攻坚地图。");
        if (op==16 && party[0]!=s)
            return await Refuse("请由小队队长在区域入口选择下一张地下城。");
        if (!RaidCombatOpen(s,now) || OzmaAreaDestination(s.DungeonId,s.MapId) is not {} link)
            return await Refuse("请先前往攻坚地图上对应的地下城入口。");
        // 全员同图、已加载、未结算。死亡或加载中不带走任何人，
        // 先复活或等加载完成再由队长重试；断线者按既有保留席位处理，
        // 人数对不上时整队拒绝，不会把剩下的人先送走。
        if (party.Any(p=>!OzmaMember(p,run) || p.Phase!="Dungeon" ||
                p.DungeonId!=s.DungeonId || p.MapId!=s.MapId || !p.RaidMapOpen ||
                p.DungeonEnteredAt==default || p.SpecialPeerReadyMap!=p.MapId ||
                p.PendingRoom!=null || p.SettlementStarted || p.SettlementPublished))
            return await Refuse("请等小队全员进入同一房间并加载完成后，再由队长选图。");
        if (party.Any(p=>p.PlayerDead))
            return await Refuse("小队有成员已死亡，请先复活后再由队长选图。");
        if (!OzmaDoorCleared(s))
            return await Refuse("请先清理当前房间的敌人。");
        uint request=BitConverter.ToUInt32(body,0);
        var open=RaidSelection(s,pass,now).Where(id=>id==link.Dungeon).ToArray();
        if (open.Length==0 || (op==16 || request!=0) && !open.Contains(request))
            return await Refuse("当前入口不能进入该地下城，请查看攻坚地图上的开放状态。");
        if (op==15)
        {
            var list=new List<byte>(2+open.Length*5);
            Wire.PutU16(list,checked((ushort)open.Length));
            foreach (uint id in open) { Wire.PutU32(list,id); list.Add(1); }
            await SendAsync(stream,s,1,15,[1,1,0],"ozma-party-link15");
            await SendAsync(stream,s,0,5,list.ToArray(),"ozma-party-link5");
            await SendAsync(stream,s,0,27,new byte[47],"ozma-party-link27");
            return true;
        }
        if (!run.TryBeginPartyLink(s.PartyId))
            return await Refuse("小队正在切换地下城，请稍候。");
        try
        {
            uint from=s.DungeonId;
            await RetreatSpecialPartyAsync(stream,s,remote,[1,2,1]);
            var back=SpecialMembers(s);
            if (back.Length!=party.Length || back[0]!=s ||
                back.Any(p=>p.Phase!="Town" || p.RaidMapOpen || !OzmaMember(p,run)) ||
                ActiveAdmission(s)!=pass ||
                !RaidSelection(s,pass,DateTimeOffset.UtcNow).Contains(request))
                return await Refuse("攻坚状态已变化，请在营地重新查看攻坚地图。");
            // 实际入场难度照 DGN 指定值4，不用门口包带的0-3。
            body[4]=4;
            _log.Write($"DIAG ozma-party-link party={s.PartyId} members={party.Length} from={from} to={request}");
            return false;
        }
        finally { run.EndPartyLink(s.PartyId); }
    }
}
