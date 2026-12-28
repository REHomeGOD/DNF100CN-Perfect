#nullable enable
using System;
using System.Linq;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 希洛克征讨只能走到相邻的房间，并且当前房间已经清完。重发当前房间放行。
    private bool CanMoveConquest(GameSession s,byte[] body)
    {
        if (body.Length<2 || !CurrentPlayer(s) || s.PartyId!=0 || s.SpecialRunKind!=0 || s.Phase!="Dungeon" ||
            s.PlayerDead || s.SettlementStarted || s.SettlementPublished || s.PendingRoom!=null ||
            s.SiroccoChallenge is not {} run || run.CharId!=s.Selected!.Id || run.CurrentDungeon!=s.DungeonId ||
            run.Expired(DateTimeOffset.UtcNow) || SiroccoChallengeDungeons.Find(s.DungeonId) is not {} layout) return false;
        var here=layout.Rooms.FirstOrDefault(r=>r.Id==s.MapId);
        var next=layout.Rooms.FirstOrDefault(r=>r.X==body[0] && r.Y==body[1]);
        if (here==null || next==null) return false;
        return here.Id==next.Id || here.Y==next.Y && Math.Abs(here.X-next.X)==1 && RoomClearedFor(s);
    }
}
