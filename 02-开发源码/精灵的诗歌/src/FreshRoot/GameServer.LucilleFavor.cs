using System;
using System.Linq;

namespace FreshRoot;

public sealed partial class GameServer
{
    // ChestTown.twn, phase 1, Destroyed_ChestTown_Main.map.
    // 12401 replaces the destination 100000602 with Lucille 100000665.
    private static bool LucilleMoved(CharRow row) =>
        row!=null && CharStore.GetCompletedQuests(row).Contains(12401u);

    private static bool AtChestTownLucille(GameSession s) =>
        s.Phase=="Town" && s.Town==80 && s.Area==0 &&
        Math.Abs((long)s.X-1613)<=160 && Math.Abs((long)s.Y-185)<=110;
}
