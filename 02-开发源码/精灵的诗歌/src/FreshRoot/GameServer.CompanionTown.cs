#if CN100_SHORTCUTS
#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Keep the published N2 identities through loading and combat. Never
    // put these local actors in _online, KnownTownActors, PartyHub or UDP lists.
    private readonly ConditionalWeakTable<GameSession, CompanionTownView> _companionViews = new();

    private sealed class CompanionTownView(CompanionFormation group, GameSession s, CompanionTownActor[] actors)
    {
        internal readonly CompanionFormation Group = group;
        internal CompanionTownActor[] Actors = actors;
        internal bool Away;
        internal readonly uint Town = s.Town, Area = s.Area;
        internal readonly int Port = s.GamePort;
        internal readonly List<(int X, int Y)> Trail = new() { (s.X, s.Y) };
        internal byte Direction = s.Dir;
        internal ushort Tail;
        internal bool Owns(GameSession viewer) => viewer.Selected is { } owner && owner.Id == Group.Owner &&
            viewer.Account == Group.Account && owner.AccountId == Group.Account;
        internal bool Here(GameSession viewer) => !Away && Owns(viewer) && viewer.Town == Town &&
            viewer.Area == Area && viewer.GamePort == Port;
        internal bool Same(CompanionFormation next) => Group.Owner == next.Owner &&
            Group.Account == next.Account && Group.PartyNumber == next.PartyNumber &&
            Group.Numbers.SequenceEqual(next.Numbers) &&
            Group.Members.SequenceEqual(next.Members);

        // Follow the owner's already accepted path. Never replay a portal jump
        // or feed generated movement back through the player's command path.
        internal void Step(int x, int y)
        {
            var last = Trail[0];
            if (last == (x, y)) return;
            if (Math.Abs(x - last.X) + Math.Abs(y - last.Y) > 420) Trail.Clear();
            Trail.Insert(0, (x, y));
            if (Trail.Count > 144) Trail.RemoveAt(Trail.Count - 1);
        }

        internal (ushort X, ushort Y) Position(int slot)
        {
            double remaining = (slot + 1) * 42;
            var pt = Trail[0];
            for (int n = 1; n < Trail.Count; ++n)
            {
                var prev = Trail[n];
                double dx = prev.X - pt.X, dy = prev.Y - pt.Y;
                double length = Math.Sqrt(dx * dx + dy * dy);
                if (length >= remaining && length > 0)
                    return ((ushort)Math.Round(pt.X + dx * remaining / length),
                        (ushort)Math.Round(pt.Y + dy * remaining / length));
                remaining -= length;
                pt = prev;
            }
            // At assembly there is no path yet. Stand alongside the owner, then
            // fade the starting offset out as the leader walks away.
            int side = pt.X >= 150 ? -1 : 1;
            int offset = (int)Math.Round(remaining);
            return ((ushort)Math.Clamp(pt.X + side * offset, 0, ushort.MaxValue),
                (ushort)Math.Clamp(pt.Y + (slot == 1 ? 1 : -1) * Math.Min(10, offset / 3), 0, ushort.MaxValue));
        }
    }

    private static byte[] CompanionTownArea(GameSession s, CompanionTownView view)
    {
        // TownAreaUsers: owner first, then one nine-byte row per displayed actor.
        var list = new List<byte>(Packets.AreaUsersSelf(s.Town, s.Area, (uint)view.Group.Owner, s.X, s.Y, s.Dir));
        list[5] = checked((byte)(1 + view.Group.Numbers.Length));
        for (int slot = 0; slot < view.Group.Numbers.Length; ++slot)
        {
            var p = view.Position(slot);
            Wire.PutU16(list, checked((ushort)view.Group.Numbers[slot]));
            Wire.PutU16(list, p.X);
            Wire.PutU16(list, p.Y);
            list.Add(s.Dir);
            list.Add(0);
            list.Add(1);
        }
        return list.ToArray();
    }

    // Drop the old party reference before deleting its departed actors. An
    // unchanged member retains the N2 identity even if its seat has moved.
    private async Task RemoveCompanionTownActorsAsync(GameSession s, int[]? retained = null)
    {
        if (!_companionViews.TryGetValue(s, out var shown)) return;
        _companionViews.Remove(s);
        if (s.Closing || s.ExitHandled || s.Stream is not { } stream || !shown.Owns(s) || !CurrentPlayer(s)) return;
        await ClearCompanionRosterAsync(s, shown.Group);
        foreach (int id in shown.Group.Numbers)
        {
            if (retained?.Contains(id) == true || _online.ContainsKey(id) || s.KnownTownActors.ContainsKey(id)) continue;
            await SendAsync(stream, s, 0, 6, BitConverter.GetBytes(checked((ushort)id)), $"companion-town-leave6 actor={id}");
        }
    }

    // The caller holds the command gate. The area transition asks for a single
    // N24 even when the group is unchanged. A settings commit can change a
    // name without changing any member ID, so re-read that committed snapshot.
    private async Task<bool> PublishCompanionTownAsync(GameSession s, bool areaChange)
    {
        if (s.CompanionGroup is not { } group || s.Stream is not { } stream ||
            !ModCatalog.CollectionEnabled || !CanEditCompanions(s) || !OwnsCompanionRoster(s, group) ||
            s.Selected?.Id != group.Owner || s.Account != group.Account || s.Area > byte.MaxValue ||
            s.X is < 0 or > ushort.MaxValue || s.Y is < 0 or > ushort.MaxValue) return false;
        _companionViews.TryGetValue(s, out var prior);
        bool sameGroup = prior != null && prior.Same(group);
        bool sameScene = prior != null && prior.Here(s) && !areaChange;
        CompanionTownActor[]? actors;
        try
        {
            actors = CompanionTownActors(s, group);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or InvalidOperationException
            or OverflowException or System.Text.Json.JsonException)
        {
            _log.Write($"companion-town-appearance owner={group.Owner} {ex.Message}");
            actors = null;
        }
        if (actors == null)
        {
            await RemoveCompanionTownActorsAsync(s);
            return false;
        }
        bool unchangedSeats = sameGroup && sameScene && s.CompanionRosterNumber == group.PartyNumber;
        var changed = unchangedSeats
            ? actors.Where((actor, slot) => !actor.SameAppearance(prior!.Actors[slot])).ToArray()
            : actors;
        if (unchangedSeats && changed.Length == 0)
        {
            prior!.Actors = actors;
            return true;
        }
        var view = unchangedSeats ? prior! : new CompanionTownView(group, s, actors);
        var list = CompanionTownArea(s, view);
        if (prior != null && !sameGroup)
            await RemoveCompanionTownActorsAsync(s, group.Numbers);
        // Use the owner's live stream. A failed write must not be accepted as
        // a displayed group, and C10 must never serve an old identity afterwards.
        try
        {
            foreach (var actor in changed)
            {
                await SendAsync(stream, s, 0, 2, actor.Summary, $"companion-town-summary2 actor={actor.Number}");
                await SendAsync(stream, s, 0, 2, actor.Details, $"companion-town-details2 actor={actor.Number}");
            }
            await PublishCompanionRosterAsync(s, group);
            if (!ReferenceEquals(stream, s.Stream) || !ReferenceEquals(ActiveCompanionRoster(s), group))
            {
                _companionViews.Remove(s);
                return false;
            }
            await SendAsync(stream, s, 0, 24, list, $"companion-town-members24 owner={group.Owner} count={actors.Length}");
        }
        catch
        {
            _companionViews.Remove(s);
            await ClearCompanionRosterAsync(s, group);
            throw;
        }
        view.Actors = actors;
        if (!ReferenceEquals(prior, view))
        {
            _companionViews.Remove(s);
            _companionViews.Add(s, view);
        }
        return true;
    }

    private async Task SyncCompanionTownAsync(GameSession s, CompanionFormation? previous)
    {
        if (s.CompanionGroup == null)
        {
            if (previous != null && s.Phase == "Town")
            {
                if (_companionViews.TryGetValue(s, out _)) await RemoveCompanionTownActorsAsync(s);
                else if (s.Selected?.Id == previous.Owner && s.Account == previous.Account && CurrentPlayer(s))
                    await ClearCompanionRosterAsync(s, previous);
            }
            else _companionViews.Remove(s);
            return;
        }
        // A committed user edit needs a matching "formed" response even if
        // town readiness is still pending. Replay once the fresh scene is ready.
        if (s.Phase == "Town" && await PublishCompanionTownAsync(s, areaChange: false) &&
            s.TownAvatarRefreshPending && _companionViews.TryGetValue(s, out var pending))
            pending.Away = true;
    }

    // P locks the departure before the first dungeon notice. Keep the same
    // actors for the full run, including story rooms with no active APC. Only
    // unsupported departures clear the roster. The post-dispatch call is safe.
    private async Task RefreshCompanionTownAsync(GameSession s, ushort op, byte[] body)
    {
        if (s.CompanionGroup == null || s.Selected == null || s.Closing || s.ExitHandled)
        {
            if (_companionViews.TryGetValue(s, out _)) _companionViews.Remove(s);
            return;
        }
        if (s.Phase != "Town")
        {
            if (!_companionViews.TryGetValue(s, out var entered)) return;
            if (s.CompanionTrip is { } trip && trip.Current(s) && entered.Same(s.CompanionGroup))
                entered.Away = true;
            else if (s.Phase is "DungeonSelect" or "Dungeon")
                await RemoveCompanionTownActorsAsync(s);
            else if (s.Phase == "CharacterList") _companionViews.Remove(s);
            return;
        }
        if (op is not (16 or 35 or 36 or 42 or 72 or 120 or 132 or 143 or 462 or 623 or 1633 or 1715 or 1858)) return;
        bool move = AcceptedTownMovement(s, op, body);
        if (s.TownAvatarRefreshPending && !move && op is not (143 or 1715))
            return;
        if (!_companionViews.TryGetValue(s, out var shown) || shown.Away || !shown.Here(s) || !shown.Same(s.CompanionGroup))
        {
            if (op is not (35 or 623) || move || shown != null && !shown.Here(s))
                await PublishCompanionTownAsync(s, areaChange: false);
            return;
        }
        // A successful teleport can also rebuild the original N24 in the same area.
        if ((op is 462 or 1633) && shown.Trail[0] != (s.X, s.Y))
        {
            await PublishCompanionTownAsync(s, areaChange: true);
            return;
        }
        if (!move || s.PartyId != 0 || s.Stream is not { } stream || !CurrentPlayer(s) ||
            s.CompanionRosterNumber != shown.Group.PartyNumber) return;
        ushort tail = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(5));
        if (shown.Trail[0] == (s.X, s.Y) && s.Dir == shown.Direction && shown.Tail == tail) return;
        shown.Step(s.X, s.Y);
        shown.Direction = s.Dir;
        shown.Tail = tail;
        for (int slot = 0; slot < shown.Group.Numbers.Length; ++slot)
        {
            int id = shown.Group.Numbers[slot];
            var point = shown.Position(slot);
            var step = new byte[9];
            BinaryPrimitives.WriteUInt16LittleEndian(step, checked((ushort)id));
            BinaryPrimitives.WriteUInt16LittleEndian(step.AsSpan(2), point.X);
            BinaryPrimitives.WriteUInt16LittleEndian(step.AsSpan(4), point.Y);
            step[6] = s.Dir;
            BinaryPrimitives.WriteUInt16LittleEndian(step.AsSpan(7), tail);
            await SendAsync(stream, s, 0, 22, step, $"companion-town-move22 actor={id}");
        }
    }
}
#endif
