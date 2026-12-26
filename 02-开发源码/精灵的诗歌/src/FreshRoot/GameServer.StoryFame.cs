#nullable enable
using System.Linq;
namespace FreshRoot;

public sealed partial class GameServer
{
    // 同版皇宫、矿山的七张单人挑战图有独立地下城号，普通图不在此列。
    private static bool IsFieldChallenge(uint dungeon) =>
        dungeon is 100000199 or 100000209 or 100000210 or 100000211
            or 100000212 or 100000214 or 100000215;

    private bool FieldChallengeCleared(GameSession s)
    {
        if (!IsFieldChallenge(s.DungeonId) || !CurrentPlayer(s) || s.SpecialRunKind!=0 ||
            s.Phase!="Dungeon" || !s.SettlementStarted || s.DungeonEnteredAt==default ||
            s.ActiveDungeonRoute is not { Quest:0 } route || route.Dungeon!=s.DungeonId ||
            route.Boss!=s.MapId || !s.KilledByMap.TryGetValue(s.MapId,out var killed)) return false;
        int count=Packets.RoomMonsterCount(s.MapId);
        return count>0 && Packets.ClearedEnemyCount(s.MapId,killed)==count;
    }

    // CN100 DGN [enter limit anti evil] together with the same dungeon's
    // [difficult] all value in etc/dungeonetc/antievilinfo.etc.
    // Do not promote the standard mine's recommended value to an entry lock.
    private bool MeetsStoryFame(GameSession s, uint dungeon)
    {
        int minimum = StormLane.Is(dungeon) ? 7743
            : IsFieldChallenge(dungeon) ? 9885 : 0;
        if (minimum == 0) return true;

        bool Eligible(CharRow character)
        {
            int current = _store.EquippedFame(character,out bool missing);
            if (current >= minimum) return true;
            // Unknown contributions must not wrongly lock this member out.
            // The rest of the roster is still checked independently.
            if (missing) return true;
            _log.Write($"DIAG story-entry16 dungeon={dungeon} reason=fame value={current} required={minimum}");
            return false;
        }

        if (!CurrentPlayer(s) || s.Selected is not { } currentRow ||
            currentRow.AccountId!=s.Account || !Eligible(currentRow)) return false;
        if (s.PartyId == 0) return true;
        var members=_parties.Members(s.PartyId);
        if (!members.Any(p=>p.Item1==s.Account && p.Item2==currentRow.Id)) return false;
        foreach (var (account, id) in members)
        {
            if (id == currentRow.Id) continue;
            if (!_online.TryGetValue((int)id, out var member) || !CurrentPlayer(member) ||
                member.Selected is not { } row || row.Id != id || member.Account != account ||
                member.PartyId != s.PartyId || member.GamePort != s.GamePort || !Eligible(row)) return false;
        }
        return true;
    }
}
