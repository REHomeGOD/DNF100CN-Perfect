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
}
