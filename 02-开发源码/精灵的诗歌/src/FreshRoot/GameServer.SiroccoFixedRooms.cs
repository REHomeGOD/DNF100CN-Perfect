using System;
using System.Linq;

namespace FreshRoot;

public sealed partial class GameServer
{
    private static bool FixedSiroccoRoute(GameSession s) =>
        SiroccoChallengeDungeons.IsChallengeDungeon(s.DungeonId) ||
        s.SpecialRunKind==SiroccoDungeons.Kind && SiroccoDungeons.IsRaidDungeon(s.DungeonId) &&
        !SiroccoRandom.Applies(s.DungeonId);

    // 同版征战九图、攻坚 99 张固定图都只有一条双向走廊。
    // Rooms 按通路排列。235/347/391/451 的两排之间需要绕行，不能只看格子距离。
    // 不按 X 递增处理，以保留反向起点和回走。随机起点图仍走 SiroccoRandom。
    private bool CanMoveFixedSirocco(GameSession s,byte x,byte y)
    {
        if (!CurrentPlayer(s) || s.Phase!="Dungeon" || s.DungeonEnteredAt==default ||
            s.SettlementStarted || s.SettlementPublished) return false;
        bool conquest=SiroccoChallengeDungeons.IsChallengeDungeon(s.DungeonId);
        if (conquest)
        {
            if (s.PlayerDead || s.SpecialRunKind!=0 || s.PartyId!=0 ||
                s.SiroccoChallenge is not {} run || run.CharId!=s.Selected.Id ||
                run.CurrentDungeon!=s.DungeonId || run.Expired(DateTimeOffset.UtcNow)) return false;
        }
        else if (s.SpecialRunKind!=SiroccoDungeons.Kind || s.Sirocco==null ||
                 s.Sirocco.Cleared.Contains(s.DungeonId) || SiroccoRandom.Applies(s.DungeonId)) return false;

        var layout=conquest ? SiroccoChallengeDungeons.Find(s.DungeonId) : SiroccoDungeons.Find(s.DungeonId);
        if (layout==null) return false;
        var rooms=layout.Rooms;
        int from=Array.FindIndex(rooms,r=>r.Id==s.MapId);
        int to=Array.FindIndex(rooms,r=>r.X==x && r.Y==y);
        if (from<0 || to<0 || SpecialRoomAt(s,x,y).MapId!=rooms[to].Id) return false;
        if (from==to) return true; // 同格重发沿用原应答，不推进房间。
        return Math.Abs(to-from)==1 && Math.Abs(rooms[from].X-x)+Math.Abs(rooms[from].Y-y)==1 &&
            SiroccoDoorCleared(s);
    }

    // 引导、小队的 100001532 里，109012079 会在门将 109011991 消失时自行销毁，不是第二只要击杀的敌人。
    private bool SiroccoDoorCleared(GameSession s)
    {
        if (s.SpecialRunKind!=SiroccoDungeons.Kind || s.DungeonId is not (100000387 or 100000447) ||
            s.MapId!=100001532) return RoomClearedFor(s);
        var actors=RoomMonstersFor(s);
        return s.KilledByMap.TryGetValue(s.MapId,out var dead) &&
            actors.Any(m=>m.Item2==109011991 && dead.Contains(m.Item1)) &&
            actors.All(m=>m.Item2==109012079 || dead.Contains(m.Item1));
    }
}