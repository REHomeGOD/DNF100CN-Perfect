using System;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class PreyRun
{
    // 观测塔到时必须先撤出巢穴。激战地和大庭院的增益到期不结束战斗。
    internal bool TowerRetreatDue(DateTimeOffset now) =>
        SoloPrey && _towerEnd != default && now >= _towerEnd;
}

public sealed partial class GameServer
{
    // 战斗指令才经过这里，保留有效击杀之后的 C46、领牌和退出。
    // CanEnter 用于选图，会切阶段，且已清的支援图可能允许重打。
    // 这里仅推进本团原有计时，并核对本次入场的限时。
    private static bool RaidCombatOpen(GameSession s, DateTimeOffset now)
    {
        if (s.SpecialRunKind is not (8 or 9 or 10 or 12)) return true;
        if (s.Selected == null || s.Phase != "Dungeon" || s.SettlementStarted ||
            s.SettlementPublished || ActiveAdmission(s) is not {Paid:>0} pass ||
            !pass.Members.Contains((s.Selected.Id,s.Account)) || !pass.Allows(s.DungeonId)) return false;
        switch (s.SpecialRunKind)
        {
            case 8 when s.Ozma is {} ozma:
                ozma.Tick(now);
                return !ozma.Failed && !ozma.Finished && !ozma.InBreak;
            case 9 when s.Prey is {} prey:
                prey.Tick(now);
                return !prey.Failed && !prey.Finished && !prey.TowerRetreatDue(now) &&
                    prey.Inside(s.DungeonId,(uint)s.Selected.Id);
            case 10 when s.Sirocco is {} sirocco:
                sirocco.Tick(now);
                if (sirocco.Failed || sirocco.Finished || sirocco.InBreak) return false;
                if (sirocco.IsGate(s.DungeonId) && sirocco.GateEnd != default &&
                    now >= sirocco.GateEnd) return false;
                return SiroccoRun.CoffinKey(s.DungeonId)==0 ||
                    sirocco.SupportEnd==default || now < sirocco.SupportEnd;
            case 12 when s.CosmoFiend is {} war:
                war.Tick(now);
                return !war.Failed && !war.Finished && war.Inside(s.DungeonId,(uint)s.Selected.Id,now);
            default:
                return false;
        }
    }

    // C39 与实际推进阶段之间仍可能跨过截止时间。只在本次地图获得通关
    // 凭据后通知结算。已清图的队友也能通过，不要求每人都推进一次阶段。
    // 存盘暂时失败仍交给 C46 重试，不能用是否已有翻牌来判断通关。
    private async Task<bool> ConfirmRaidClearAsync(GameSession s)
    {
        switch (s.SpecialRunKind)
        {
            case 8: await MarkOzmaClearAsync(s); break;
            case 9: await MarkPreyClearAsync(s); break;
            case 10: await MarkSiroccoClearAsync(s); break;
            case 12: await MarkCosmoFiendClearAsync(s); break;
            default: return true;
        }
        bool confirmed = ClearedPaidRaidRoom(s);
        // 区域和旧阻击图可以重打，不能拿上次的 Cleared 代替这次过期后的击杀。
        if (confirmed && s.SpecialRunKind==8 && s.Ozma is {} ozma)
        {
            if (ozma.IsArea(s.DungeonId))
                confirmed=ozma.ClearedThisVisit(s.DungeonId,s.DungeonEnteredAt);
            else if (s.DungeonId==100000607 && ozma.Failed)
                confirmed=false;
        }
        if (confirmed && s.SpecialRunKind==9 && s.Prey is {Failed:true}) confirmed=false;
        if (confirmed) return true;
        s.SettlementStarted=false;
        _log.Write($"DIAG raid-clear-unconfirmed kind={s.SpecialRunKind} char={s.Selected?.Id} dungeon={s.DungeonId} map={s.MapId}");
        return false;
    }
}