#nullable enable
namespace FreshRoot;

public sealed partial class GameServer
{
    // 特殊玩法在通用 C39 之前结束分发。保留进方法时的房间和原请求；
    private readonly record struct EncounterDeath(
        int Owner, uint Dungeon, long Entry, uint Map, int Room, string Source, byte[] Packet)
    {
        internal EncounterDeath(GameSession s,string source,byte[] request) :
            this(s.Selected?.Id??0,s.DungeonId,s.DungeonEnteredAt.UtcTicks,s.MapId,s.Room,source,request) { }
    }

    // 仅在该玩法首次接受有效实敌击杀、且其必要保存成功后调用。
    private void ConfirmEncounterDeath(GameSession s,EncounterDeath report,bool participation=true)
    {
        if (s.Selected?.Id!=report.Owner || s.DungeonId!=report.Dungeon ||
            s.DungeonEnteredAt.UtcTicks!=report.Entry || s.MapId!=report.Map || s.Room!=report.Room ||
            s.PendingRoom!=null || s.Phase!="Dungeon" || !CombatDeathFrame.DefeatReport(report.Packet)) return;
        s.ConfirmedDeaths.Confirm(s,report.Packet);
    }
}
