using System;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 与 C16 选首房的顺序一致：任务路线、专用普通路线、旧房间表都没有时，才算没有房间资料。
    private bool NoRoomData(GameSession s) =>
        SpecialDungeons.Find(s.DungeonId) == null && !SiroccoChallengeDungeons.IsChallengeDungeon(s.DungeonId) &&
        !TutorialCatalog.IsTutorial(s.DungeonId) && !Packets.HasStartRoom(s.DungeonId) &&
        Packets.DungeonRooms(s.DungeonId).Length == 0 &&
        SirocoQuestChain.ForDungeon(s.DungeonId, s.AcceptedQuests, s.Selected) == null &&
        KurunCN.Find(s.DungeonId) == null && StormLane.Find(s.DungeonId) == null &&
        NativeRooms.Find(s.DungeonId) == null && !PalaceAndMines.Is(s.DungeonId);
}

public static partial class Packets
{
    // 少数图的首房编号与副本编号相同。
    internal static bool HasStartRoom(uint map) => StartMapRooms.ContainsKey(map);
}
