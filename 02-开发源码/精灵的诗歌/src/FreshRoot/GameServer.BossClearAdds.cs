using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
namespace FreshRoot;
// Ordinary dungeon boss room: native clear condition is [hunt boss] --
// when the boss dies the remaining adds die with it and settlement
// opens. Solo, the client kills the adds itself and reports each death
// (C39), which satisfies this server's all-monsters-dead settlement
// gate. In a party the host client does not do that (live evidence
// 2026-12-25 dungeon 1000 map 58596: boss actor 453 died 20:59:19,
// adds were then killed by hand until 20:59:28, kills=14/14), so the
// party had to clear every add manually before noti31.
//
// Fix at the shared path, solo and party alike: when the last boss
// placement in an ordinary boss room dies and adds remain, dispatch a
// synthetic C39 for each remaining add through the normal death
// handler (same body shape the clear-room shortcut uses). Each add
// therefore grants its EXP/drops/quest credit exactly once per member
// (KilledByMap dedup rejects any later client report of the same
// actor, and the party C39 fan-out runs this once per member session),
// sends its N38 so the client removes it, and the final add satisfies
// the existing settlement gate and opens noti31. No reward is skipped
// and none is duplicated.
//
// Scope: only the plain ordinary settlement branch. Special runs
// (raid/tower/activity kinds, story routes, growth/acceleration,
// BladeSong/SpecialDungeons layouts, tutorials, wisdom/hope/revelation
// and the other managed dungeons) keep their own clear rules.
public sealed partial class GameServer
{
    // Pure target selection for selftest: the adds to clear when the
    // just-killed actor is a boss placement and every boss in the room
    // is dead. Empty when the trigger is not a boss, a boss still
    // lives, or nothing eligible remains.
    internal static ushort[] BossClearAddTargets(uint map,
        (ushort, uint, byte, byte, byte, byte)[] monsters,
        HashSet<uint> dead, uint justKilled)
    {
        bool IsBoss((ushort, uint, byte, byte, byte, byte) m) =>
            Packets.RoomBossPlacement(map, m.Item1, m.Item2, m.Item4);
        if (!monsters.Any(m => m.Item1 == justKilled && IsBoss(m))) return [];
        if (!monsters.Any(IsBoss) || monsters.Any(m => IsBoss(m) && !dead.Contains(m.Item1)))
            return [];
        return monsters
            .Where(m => !IsBoss(m) && !dead.Contains(m.Item1) &&
                m.Item2 is not (0 or 56718) && m.Item5 != 1 &&
                !Packets.IsExtendedFriend(map, m.Item1))
            .Select(m => m.Item1)
            .ToArray();
    }

    private async Task BossClearAddsAsync(Stream stream, GameSession s, uint sid)
    {
        if (s.SettlementStarted || s.SettlementPublished || s.Phase != "Dungeon" ||
            s.Selected == null || !CurrentPlayer(s)) return;
        if (s.SpecialRunKind != 0 || s.SpecialRunPartyId != 0 || s.MiangRun != null ||
            s.Expedition != null || s.Neo != null || s.DarkRun != null ||
            s.SanctuaryRun != null || s.GrowthRun != null || s.AccelerationRun != null ||
            PartySoloRunState(s)) return;
        if (s.DungeonId == 7115 || TutorialCatalog.IsTutorial(s.DungeonId) ||
            s.DungeonId == CharStore.HopeDungeon ||
            s.DungeonId == CharStore.RevelationDungeon ||
            s.DungeonId == CharStore.WisdomDungeon) return;
        if (RubyFloor03.Managed(s.DungeonId) || AbaddonCN.Is(s.DungeonId) ||
            NeoDimensionCN.Dungeon(s.DungeonId) || Ekern.Is(s.DungeonId) ||
            WatcherDungeons.Handles(s.DungeonId) || Sanctuary.Handles(s.DungeonId) ||
            OrdinaryPrey.OnRoute(s) || SiroccoRandom.Current(s) != null ||
            SpecialDungeons.Find(s.DungeonId) != null) return;
        // Story-route rooms settle by their own clear/scene rules.
        if (s.ActiveDungeonRoute is { Quest: > 0 } route && route.Dungeon == s.DungeonId)
            return;
        if (!Packets.IsBossRoom(s.MapId)) return;
        if (!s.KilledByMap.TryGetValue(s.MapId, out var dead) || !dead.Contains(sid)) return;
        var adds = BossClearAddTargets(s.MapId, RoomMonstersFor(s), dead, sid);
        if (adds.Length == 0) return;
        _log.Write($"DIAG boss-clear-adds id={s.Selected.Id} dungeon={s.DungeonId} mapId={s.MapId} boss={sid} adds=[{string.Join(",", adds)}] party={s.PartyId}");
        foreach (ushort actor in adds)
        {
            if (s.SettlementStarted || s.Phase != "Dungeon" || s.Stream != stream) break;
            // C39, no damage history, reason 0 -- the existing handler
            // owns N38, EXP, drops, quest credit and the noti31 gate.
            // SpecialDispatchAsync keeps the party fan-out from
            // re-routing this per-member synthesis to the whole party.
            var body = new byte[74];
            BitConverter.TryWriteBytes(body.AsSpan(0), (uint)actor);
            BitConverter.TryWriteBytes(body.AsSpan(4), (ushort)s.Selected.Id);
            await SpecialDispatchAsync(s, "boss-clear-adds", 39, body);
        }
    }
}
