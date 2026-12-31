#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Layout = FreshRoot.SirocoQuestChain.Layout;

namespace FreshRoot;

internal static partial class TimeRifts
{
    internal static bool OnRoute(GameSession s) =>
        s.RiftVisit is { } visit && visit.Matches(s) &&
        s.ActiveDungeonRoute is { } route && InRiftRoom(s, route);

    internal static bool Won(GameSession s) =>
        OnRoute(s) && s.RiftVisit.PillarComplete(s) && BossDefeated(s);

    // Check the whole selected layout before any ticket, fatigue or quest write.
    internal static bool Ready(Layout route)
    {
        if (!Valid(route)) return false;
        foreach (var room in route.Rooms)
        {
            var actors = Packets.BaseRoomMonsters(room.Id);
            if (actors.Length == 0 || Packets.RoomMonsterCount(room.Id) == 0 ||
                actors.Any(m => m.Item1 >= 8000) ||
                (room.Id == route.Boss && !actors.Any(m => m.Item4 == 3))) return false;
        }
        if (route.Dungeon != 7191) return true;
        if (route.Rooms.Length != 4 || route.Rooms[2] is not { X: 2, Y: 1 } pillar ||
            pillar.Id is not (92673 or 92676 or 92682 or 92685 or 92688 or 92693)) return false;
        var guards = Packets.BaseRoomMonsters(pillar.Id);
        return guards.Length == 4 && guards.All(m => m.Item2 == 1006);
    }
}

// Created only after the one C16 transaction succeeds. No state is carried
// over by a re-entry, even when two visits draw exactly the same layout.
internal sealed class TimeRiftVisit
{
    internal sealed record Batch(byte[] Request, ushort First, byte Count, uint Code);
    private readonly Layout route;
    private readonly int character;
    private readonly string account;
    private readonly DateTimeOffset entered;
    private readonly uint pillar;
    private readonly Dictionary<uint,Batch> batches = new();
    private readonly List<uint> summons = new(8);
    // An ACT can retire a minion before the trigger's death reaches us.
    // A later report with a different killer must not turn this into loot.
    private readonly HashSet<(uint Map, uint Actor)> retired = new();

    internal bool ScriptedExit(GameSession s, uint actor, byte[] body)
    {
        if (!Matches(s) || !CombatDeathFrame.ActorFlag(body)) return false;
        var key = (s.MapId, actor);
        if (retired.Contains(key)) return true;
        if (!TimeRifts.BarielExit(s, actor, body) && !TimeRifts.DummyExit(s, actor, body))
            return false;
        retired.Add(key);
        return true;
    }

    private const ushort FirstActor = 8000;
    internal const byte Level = 95;
    internal (ushort,uint,byte,byte,byte,byte)[] Actors { get; private set; }

    internal TimeRiftVisit(GameSession s, Layout selected)
    {
        route = selected;
        var row = s.Selected!;
        character = row.Id;
        account = row.AccountId;
        entered = s.DungeonEnteredAt;
        pillar = selected.Dungeon == 7191 ? selected.Rooms[2].Id : 0;
        Actors = pillar == 0 ? [] : Packets.BaseRoomMonsters(pillar);
    }

    internal bool Matches(GameSession s) =>
        s.Authed && s.Account == account && s.Selected?.Id == character &&
        s.DungeonId == route.Dungeon && s.DungeonEnteredAt == entered &&
        s.SirocoChainQuest == 0 && ReferenceEquals(s.ActiveDungeonRoute, route) &&
        ReferenceEquals(s.RiftVisit, this);

    internal bool InPillarRoom(GameSession s) =>
        pillar != 0 && s.MapId == pillar && s.Room == 2 && TimeRifts.OnRoute(s);

    private bool DeadThrough(GameSession s, int count)
    {
        if (summons.Count < count || !s.KilledByMap.TryGetValue(pillar, out var dead)) return false;
        foreach (var guard in Packets.BaseRoomMonsters(pillar))
            if (!dead.Contains(guard.Item1)) return false;
        for (int i = 0; i < count; ++i)
            if (!dead.Contains((uint)(FirstActor+i))) return false;
        return true;
    }

    internal bool PillarComplete(GameSession s) => pillar == 0 || DeadThrough(s, 8);
    internal bool MayLeave(GameSession s) => s.MapId != pillar || PillarComplete(s);

    internal bool LastSummon(GameSession s, ushort actor) =>
        summons.Count == 8 && actor >= FirstActor && actor < FirstActor+8 &&
        InPillarRoom(s) && s.KilledByMap.TryGetValue(pillar,out var dead) && !dead.Contains(actor) &&
        Actors.All(a=>a.Item1==actor || dead.Contains(a.Item1));

    internal bool IsSummoned(GameSession s, uint actor, byte[] body) =>
        actor >= FirstActor && actor - FirstActor < summons.Count && InPillarRoom(s) &&
        !s.PlayerDead && !s.SettlementStarted && !s.SettlementPublished &&
        CombatDeathFrame.ActorFlag(body) && !CombatDeathFrame.UnownedExit(body) &&
        (!s.KilledByMap.TryGetValue(pillar, out var dead) || !dead.Contains(actor));

    // base_3.act picks exactly one trio. The passive object makes the draw.
    private static int Trio(uint code) => code switch
    {
        >= 107010514 and <= 107010516 => 1,
        >= 107000273 and <= 107000275 => 2,
        >= 107010517 and <= 107010519 => 3,
        _ => 0
    };

    private bool FitsScript(GameSession s, uint code, byte count)
    {
        if (summons.Count < 4)
        {
            // base_1.act has three independent 1006 placements and a
            // RANDOM SELECT of one 1050..1053. Packet order is immaterial.
            if (summons.Count + count > 4) return false;
            if (code == 1006) return count + summons.Count(c => c == 1006) <= 3;
            return count == 1 && code is >= 1050 and <= 1053 &&
                !summons.Any(c => c is >= 1050 and <= 1053);
        }
        if (count != 1 || summons.Count >= 8 || !DeadThrough(s, 4) ||
            summons.Contains(code)) return false;
        if (code == 107013803) return true;
        int group = Trio(code);
        return group != 0 && summons.All(c => Trio(c) == 0 || Trio(c) == group);
    }

    internal Batch? Summon(GameSession s, byte[] body)
    {
        if (body.Length != 19 || BitConverter.ToUInt16(body, 0) != 0 ||
            !InPillarRoom(s) || s.PlayerDead || s.SettlementStarted || s.SettlementPublished ||
            !DeadThrough(s, 0)) return null;
        // CN100 sends the MAP and maze grid of the summoner, including
        // for replays. A different pillar may have the same monster IDs.
        var room = route.Rooms[2];
        if (BitConverter.ToUInt32(body, 10) != pillar ||
            BitConverter.ToUInt16(body, 14) != room.X ||
            BitConverter.ToUInt16(body, 16) != room.Y) return null;
        uint code = BitConverter.ToUInt32(body, 2);
        uint token = BitConverter.ToUInt32(body, 6);
        byte count = body[18];
        if (count == 0) return null;
        if (batches.TryGetValue(token, out var previous))
        {
            if (!body.AsSpan().SequenceEqual(previous.Request)) return null;
            if (!s.KilledByMap.TryGetValue(pillar, out var dead)) return null;
            for (int i = 0; i < count; ++i)
                if (dead.Contains((uint)(previous.First + i))) return null;
            return previous;
        }
        // Each of these six MAPs has a single summoning pillar. Authorize
        // against the full script in addition to the room coordinates.
        if (!FitsScript(s, code, count)) return null;
        var batch = new Batch(body.ToArray(), checked((ushort)(FirstActor+summons.Count)), count, code);
        var next = Actors.ToList();
        for (int i = 0; i < count; ++i)
        {
            next.Add((checked((ushort)(batch.First + i)), code, Level, 0, 0, 255));
            summons.Add(code);
        }
        Actors = next.ToArray();
        batches.Add(token, batch);
        return batch;
    }
}
