#nullable enable
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private static void ClearMiangPreview(GameSession s)
    {
        s.MiangPlacedSlot = -1;
        s.MiangPlacedOwner = 0;
        s.MiangPreview = null!;
        s.MiangFundingPrice = 0;
    }

    // C7 keeps the connection. Finish with the old character still selected so
    // the normal admission receipt, including a pending mail retry, stays theirs.
    private async Task LeaveMiangForRosterAsync(GameSession s)
    {
        ClearMiangPreview(s);
        if (s.MiangRun == null) return;
        await TryIssueDamagedCompassMailAsync(s);
        s.GroundDrops.Clear();
        s.PlayerDead = false;
    }
}
