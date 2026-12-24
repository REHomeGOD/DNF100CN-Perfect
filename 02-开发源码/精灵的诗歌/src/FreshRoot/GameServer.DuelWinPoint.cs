#nullable enable
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // NOTI37 offset 21 is a gain delta, not the wallet total (see
    // CharStore.DuelWinPointGainDelta). Every ExpBody caller routes
    // through here so routine kill/settlement/mastery/quest packets
    // carry 0 while the total is unchanged, and only the first sync
    // of a session/character or a real increase (duel reward, GM
    // raise) carries a value. The synced marker advances with the
    // packet, mirroring LastMasteryExperience.
    private int DuelWinPointGain(GameSession s, CharRow? row)
    {
        if (row == null || row.AccountId != s.Account) return 0;
        int total = CharStore.GetDuel(row).WinPoint;
        int? synced = s.DuelWinPointSyncedCharacter == row.Id
            ? s.DuelWinPointSyncedValue : null;
        int gain = CharStore.DuelWinPointGainDelta(synced, total);
        s.DuelWinPointSyncedCharacter = row.Id;
        s.DuelWinPointSyncedValue = total;
        return gain;
    }

    // One-time session sync on town entry, before any dungeon EXP or
    // mastery packet can carry the total as a farming gain. Later
    // town entries in the same session send nothing here; the
    // mastery/EXP packets that follow carry a 0 delta.
    private async Task SyncDuelWinPointAsync(Stream stream, GameSession s)
    {
        var row = s.Selected;
        if (row == null || row.AccountId != s.Account) return;
        if (s.DuelWinPointSyncedCharacter == row.Id &&
            s.DuelWinPointSyncedValue != null) return;
        await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)row.Level,
            CharStore.GetExp(row), (ushort)AvailableSp(s, row.Level),
            DuelWinPointGain(s, row)), "duel-winpoint-sync37");
    }
}
