#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// 普通深渊封印门的打柱。每次入场按 PVF [hellparty] 权重抽一组敌方，入场后不再变更。
// 两段门先抽第一、第二段（难度 1），只有单段的抽一组（难度 2）。
internal sealed partial class ManualHellPillar
{
    private sealed record Group(int Weight, (uint Code, byte Type)[] Actors);

    private sealed record Pools(Group[] First, Group[] Second, Group[] Single)
    {
        internal readonly int FirstWidth = First.Max(g => g.Actors.Length);
        internal readonly int SecondWidth = Second.Max(g => g.Actors.Length);
        internal readonly int SingleWidth = Single.Length == 0 ? 0 : Single.Max(g => g.Actors.Length);
    }

    private sealed record Gate(int Start, int ObjectId, Pools Groups);

    private readonly SirocoQuestChain.Layout layout;
    private readonly SirocoQuestChain.Room gate;
    private readonly Gate table;
    private readonly int character;
    private readonly string account;
    private readonly DateTimeOffset entered;
    internal readonly byte Difficulty;
    internal readonly (ushort, uint, byte, byte, byte, byte)[] Actors;

    private static Group Draw(Group[] choices)
    {
        int roll = Random.Shared.Next(choices.Sum(g => g.Weight));
        foreach (var group in choices)
            if ((roll -= group.Weight) < 0) return group;
        return choices[^1];
    }

    // 0 表示不是柱内敌人。封印门号段与原图敌人不重叠。
    internal static ushort Phase(uint map, uint actor)
    {
        if (actor > ushort.MaxValue || Lookup(map) is not { } gate) return 0;
        int offset = (int)actor - gate.Start;
        if (offset < 0 || offset % 8 != 0) return 0;
        int slot = offset / 8;
        var groups = gate.Groups;
        if (slot < groups.FirstWidth) return 1;
        slot -= groups.FirstWidth;
        if (slot < groups.SecondWidth) return 2;
        return slot - groups.SecondWidth < groups.SingleWidth ? (ushort)1 : (ushort)0;
    }

    private ManualHellPillar(GameSession s, SirocoQuestChain.Layout route, SirocoQuestChain.Room door,
        CharRow player, (ushort, uint, byte, byte, byte, byte)[] original, Gate plan, byte difficulty)
    {
        layout = route;
        gate = door;
        table = plan;
        character = player.Id;
        account = player.AccountId;
        entered = s.DungeonEnteredAt;
        Difficulty = difficulty;
        byte level = original[0].Item3;
        var actors = original.ToList();
        var groups = plan.Groups;
        if (difficulty == 1)
        {
            Add(Draw(groups.First), 0);
            Add(Draw(groups.Second), groups.FirstWidth);
        }
        else Add(Draw(groups.Single), groups.FirstWidth + groups.SecondWidth);
        Actors = actors.ToArray();

        void Add(Group group, int firstSlot)
        {
            int actor = plan.Start + 8 * firstSlot;
            foreach (var (code, type) in group.Actors)
            {
                actors.Add((checked((ushort)actor), code, level, type, 0, byte.MaxValue));
                actor += 8;
            }
        }
    }

    internal static ManualHellPillar? Open(GameSession s, SirocoQuestChain.Layout route)
    {
        if (!ReferenceEquals(s.ActiveDungeonRoute, route) || s.DungeonId != route.Dungeon ||
            s.SpecialRunKind != 0 || s.SirocoChainQuest != 0 || s.Selected is not { } player ||
            s.Account != player.AccountId || s.DungeonEnteredAt == default ||
            Packets.ManualHellGrid(route) == null ||
            route.Rooms.FirstOrDefault(r => Lookup(r.Id) != null) is not { } door ||
            Lookup(door.Id) is not { } plan) return null;
        var original = Packets.BaseRoomMonsters(door.Id);
        return original.Length == 0 ? null
            : new ManualHellPillar(s, route, door, player, original, plan,
                plan.Groups.Single.Length == 0 ? (byte)1 : (byte)2);
    }

    internal bool InRoom(GameSession s, uint map) => s.MapId == map && Matches(s, map);

    internal bool Matches(GameSession s, uint map) =>
        map == gate.Id && s.SpecialRunKind == 0 && s.SirocoChainQuest == 0 &&
        s.DungeonId == layout.Dungeon && ReferenceEquals(s.ActiveDungeonRoute, layout) &&
        s.Selected?.Id == character && s.Selected.AccountId == account && s.Account == account &&
        s.DungeonEnteredAt == entered;

    // 先清掉房内原有敌人，柱子才会放出第一段。16012 门的两段可同时在场，其余要先清第一段。
    internal bool CanDefeat(GameSession s, uint actor, byte[] body)
    {
        if (!InRoom(s, s.MapId) || s.Phase != "Dungeon" || s.PendingRoom != null || s.PlayerDead ||
            s.SettlementStarted || s.SettlementPublished ||
            !s.LoadedRooms.TryGetValue((gate.X, gate.Y), out var loaded) || loaded != gate.Id ||
            !CombatDeathFrame.DefeatReport(body) ||
            !s.KilledByMap.TryGetValue(gate.Id, out var dead) || dead.Contains(actor) ||
            !Actors.Any(a => a.Item1 == actor) || !Cleared(s)) return false;
        return Phase(gate.Id, actor) switch
        {
            1 => true,
            2 => Difficulty == 1 && (table.ObjectId == 16012 ||
                Actors.All(a => Phase(gate.Id, a.Item1) != 1 || dead.Contains(a.Item1))),
            _ => false
        };
    }

    internal bool Cleared(GameSession s) =>
        s.KilledByMap.TryGetValue(gate.Id, out var dead) &&
        Packets.BaseRoomMonsters(gate.Id).All(a => dead.Contains(a.Item1));

    internal bool LastEnemy(GameSession s,ushort actor) =>
        InRoom(s,s.MapId) && Phase(gate.Id,actor)!=0 &&
        s.KilledByMap.TryGetValue(gate.Id,out var dead) && !dead.Contains(actor) &&
        Actors.Any(a=>a.Item1==actor) && Actors.All(a=>a.Item1==actor || dead.Contains(a.Item1));
}
