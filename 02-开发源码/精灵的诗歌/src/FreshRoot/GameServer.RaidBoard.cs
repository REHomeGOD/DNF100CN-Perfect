using System;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 休整中允许提前进下一阶段。画面先翻页，奖励和扣费仍按实际阶段决定。
    private static byte RaidPanelPhase(GameSession s) =>
        s.Sirocco is {InBreak:true} || s.Ozma is {InBreak:true} ? (byte)1 : RaidPhase(s);

    // N5 的通用选图权限不更新客户端的攻坚地图。N572 和 N5 同用只读预览，
    // 已结束的支线若已按原规则再开，优先发可进入 (0) 而不是已清 (3)。
    private static byte[] ModernRaidMaps(GameSession s, RaidAdmission ticket, DateTimeOffset now)
    {
        var open=RaidSelection(s,ticket,now).ToHashSet();
        Func<uint,bool> cleared=s.SpecialRunKind switch {
            8=>s.Ozma.Cleared.Contains, 9=>s.Prey.Cleared.Contains, 10=>s.Sirocco.Cleared.Contains, _=>s.CosmoFiend.Cleared.Contains
        };
        byte State(uint id) => open.Contains(id) ? (byte)0 :
            s.SpecialRunKind==8 && (id is 100000605 or 100000607 or 100000609 ||
                id==100000593 && s.Ozma.IsArea(id)) ? (byte)2 :
            cleared(id) ? (byte)3 : (byte)2;
        return RaidStates(RaidMapIds(s).Order().Select(id=>(id,State(id))).ToArray());
    }

    // 02A57040 与 02A54410 写不同的表。先建立战局及当前地图，再用同一次
    // 计时所得的秒数补齐 0 号总时钟。分项倒计时（门将、辅助等）不改总时钟。
    private async Task PublishRaidBoardAsync(GameSession s, DateTimeOffset now, bool changesOnly=false)
    {
        if (!CurrentPlayer(s) || s.Stream==null || s.PartyId==0 || s.PartyId!=s.SpecialRunPartyId ||
            ActiveAdmission(s) is not {} pass || !pass.Members.Contains((s.Selected.Id,s.Account))) return;
        var timer=s.SpecialRunKind switch {
            8=>s.Ozma.TimerPacket(now),9=>s.Prey.TimerPacket(now),
            10=>s.Sirocco.TimerPacket(now),12=>s.CosmoFiend.TimerPacket(now),_=>null
        };
        if (timer==null) return;
        uint deadline=BitConverter.ToUInt32(timer,5);
        int seconds=checked((int)BitConverter.ToUInt32(timer,9));
        byte phase=RaidPanelPhase(s);
        if (s.Anton is {State:AntonState.Fighting} raid && raid.Phase!=phase)
        {
            raid.Phase=phase;
            await SendToSessionAsync(s,0,574,AntonPackets.State(raid),"raid-phase574");
            changesOnly=false;
        }
        if (s.SpecialRunKind==8) await PublishOzmaAreaAsync(s,now);
        if (s.SpecialRunKind==12) await PublishFiendBoardAsync(s.CosmoFiend);
        var maps=ModernRaidMaps(s,pass,now);
        if (changesOnly && s.RaidBoardDue==deadline && s.RaidBoardStopped==(seconds==0) &&
            maps.AsSpan().SequenceEqual(s.RaidBoardView)) return;
        await SendToSessionAsync(s,0,572,maps,"raid-maps572");
        await SendToSessionAsync(s,0,583,timer,"raid-stage-timer583");
        await SendToSessionAsync(s,0,584,AntonPackets.Remaining(0,seconds),"raid-total584");
        s.RaidBoardView=maps;
        s.RaidBoardDue=deadline;
        s.RaidBoardStopped=seconds==0;
    }
}
