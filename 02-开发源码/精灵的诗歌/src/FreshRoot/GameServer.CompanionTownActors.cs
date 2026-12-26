#if CN100_SHORTCUTS
#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed record CompanionTownActor(EliteActor Actor, byte[] Summary, byte[] Details)
    {
        internal int Number => Actor.Role.Id;

        internal bool SameAppearance(CompanionTownActor other) =>
            Number == other.Number && Summary.AsSpan().SequenceEqual(other.Summary) &&
            Details.AsSpan().SequenceEqual(other.Details);
    }

    // The inspect and loading paths can read the exact published role without
    // a lookup by a temporary ID in the character store. Only its owner may do so.
    private bool TryGetCompanionTownActor(GameSession s, int number, [NotNullWhen(true)] out EliteActor? actor)
    {
        actor = null;
        if (!s.IsLoopback || s.Closing || s.ExitHandled || s.PartyId != 0 || !CurrentPlayer(s) ||
            !ModCatalog.CollectionEnabled || s.CompanionGroup is not { } group ||
            s.CompanionRosterNumber != group.PartyNumber || !_companionViews.TryGetValue(s, out var view) ||
            !view.Owns(s) || !view.Same(group) ||
            _online.ContainsKey(number) || s.KnownTownActors.ContainsKey(number)) return false;
        int slot = Array.IndexOf(group.Numbers, number);
        if ((uint)slot >= (uint)view.Actors.Length || view.Actors[slot].Number != number) return false;
        actor = view.Actors[slot].Actor;
        return true;
    }

    // Match the native appearance precedence. Mode 0 shows the worn avatar,
    // while Mode 1 iterates equipment rows and looks up the matching period.
    // Resolve both once, so neither view can retain the old piece on a swap.
    private static IReadOnlyList<(int EquipSlot, uint ItemId)> CompanionTownEquipment(
        BattleLoadout100 loadout, IReadOnlyList<(int Slot, long ItemId, int Period, long PurchasedAt, int Ability)> worn)
    {
        if (worn.Count == 0) return loadout.Gear;
        var items = loadout.Gear.ToDictionary(g => g.EquipSlot, g => g.ItemId);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var item in worn)
        {
            if (((item.Slot is < 0 or > 10) && item.Slot != 24) || item.ItemId is <= 0 or >= uint.MaxValue)
                continue;
            if (Packets.AvatarExpiry(item.Period, item.PurchasedAt, now).AvatarValue == uint.MaxValue)
            {
                if (items.GetValueOrDefault(item.Slot) == item.ItemId) items.Remove(item.Slot);
                continue;
            }
            items[item.Slot] = (uint)item.ItemId;
        }
        return items.OrderBy(g => g.Key).Select(g => (g.Key, g.Value)).ToArray();
    }

    // Town N2 mode 0. Only the owner supplies the channel. Never swap Selected,
    // construct a peer session or fetch personal settings for an APC.
    private byte[] CompanionTownSummary(GameSession owner, CharRow role,
        IReadOnlyList<(int EquipSlot, uint ItemId)> equipment)
    {
        byte[] packet = S100LogBytes.TownUserInfo637.ToArray();
        if (packet.Length != 637 || packet[0] != 0 || packet[160] != 14 ||
            BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(147)) != 4)
            throw new InvalidDataException("Unexpected CN100 town appearance layout");

        FillUserChannel(packet, owner);
        Packets.WriteSceneAdventureName(packet, null);
        packet[15] = packet[103] = packet[136] = 0;
        packet[137] = byte.MaxValue;
        packet.AsSpan(5 + 0x5a, 4).Clear();
        packet.AsSpan(556, 4).Clear();
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(145), checked((ushort)role.Id));
        packet[155] = checked((byte)role.Job);
        packet[156] = CharStore.GetGrowType(role);
        packet[157] = checked((byte)role.Level);
        ExpertJobs.WriteScene(packet, role);
        WriteSceneMood(packet, role);
        WriteStyleIndex(packet, role);
        WriteSceneNameTag(packet, role);
        WriteScenePerks(packet, default);
        SkinStorage.WriteAppearance(packet, role);

        // The temporary role contains only its own creation and progression gear.
        // Use the same 14 appearance slots and aura extension as FillTownAvatarSummary.
        for (int slot = 0; slot < 14; ++slot)
        {
            int at = 161 + 25 * slot;
            if (packet[at] != slot) throw new InvalidDataException("Unknown town appearance slot");
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(at + 1), uint.MaxValue);
        }
        uint aura = 0;
        foreach (var item in equipment)
        {
            if (item.ItemId is 0 or uint.MaxValue) continue;
            int slot = CharStore.ActorSlotForEquipSlot(item.EquipSlot);
            if ((uint)slot >= 14) continue;
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(162 + 25 * slot), item.ItemId);
            if (slot == 9) aura = item.ItemId;
        }
        if (aura != 0)
        {
            const int row = 161 + 9 * 25;
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(row + 12), aura);
            packet = [..packet.AsSpan(0, row + 20), 0, 0, 0, 0, ..packet.AsSpan(row + 20)];
        }
        var name = Encoding.GetEncoding(54936).GetBytes(role.Name);
        if (name.Length is < 1 or > 128) throw new InvalidDataException("Invalid companion name");
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(147), (uint)name.Length);
        return [..packet.AsSpan(0, 151), ..name, ..packet.AsSpan(155)];
    }

    private byte[] CompanionTownDetails(GameSession owner, EliteActor actor, BattleLoadout100 gear,
        IReadOnlyList<(int EquipSlot, uint ItemId)> equipment,
        IReadOnlyList<(int Slot, long ItemId, int Period, long PurchasedAt, int Ability)> worn)
    {
        var row = actor.Role;
        // actor.Skills is the combat hotbar. Inspection needs all learned
        // skills from this isolated role, with the same fixed ranks as a player
        // without a contract. Never read account perks for an empty actor account.
        byte grow = CharStore.GetGrowType(row);
        int first = FixedSkillLevels.Awakening(row.Job, grow);
        int second = FixedSkillLevels.Second(row.Job, grow);
        int Rank(int skill, int learned) =>
            second > 0 && skill == second && row.Level >= 85 && learned > 0
                ? 1 + (Math.Min(100, row.Level) - 85) / 5
                : FixedSkillLevels.Rank(skill, learned, first, row.Level, false);
        var skills = CharStore.GetSkills(row).Where(x => x.Value.Level > 0)
            .OrderBy(x => x.Key).Select(x => (Skill: x.Key, Level: Rank(x.Key, x.Value.Level))).ToArray();
        if (skills.Length is < 1 or > 255 || skills.Any(x => x.Skill is < 0 or > ushort.MaxValue))
            throw new InvalidDataException("Invalid companion skills");
        byte[] packet = Packets.Mode1Dynamic(equipment, skills, CharStore.GetExp(row),
            S100LogBytes.TownUserInfo549, worn, CharStore.GetUnsealed(row),
            row.Job, row.Level, grow, CharStore.GetEquipSlotStat(row),
            gear.Craft, gear.Durability, CharStore.GetChangeAbility(row));
        WriteActorNameTag(packet, skills.Length, row);
        FillUserChannel(packet, owner);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(26), checked((ushort)row.Id));
        return packet;
    }

    private CompanionTownActor[]? CompanionTownActors(GameSession s, CompanionFormation group)
    {
        if (s.Selected is not { } owner) return null;
        var team = _store.ReadCompanions(owner);
        if (team == null || !group.Matches(s, team) || team.Roster.Length != CompanionRoster.Count ||
            group.Members.Distinct().Count() != group.Members.Length) return null;
        var actors = new CompanionTownActor[group.Members.Length];
        for (int slot = 0; slot < actors.Length; slot++)
        {
            int id = group.Members[slot], number = group.Numbers[slot];
            if (id < 1 || id > team.Roster.Length || team.Roster[id - 1].Id != id ||
                s.KnownTownActors.ContainsKey(number) || _online.ContainsKey(number)) return null;
            var situation = new CompanionSituation(group.Members.Length, 0, false, 0, false);
            var actor = CompanionRoster.Build(_store, owner, team.Roster[id - 1], slot, number, situation, team);
            if (actor == null || actor.Slot != slot || actor.Role.Id != number ||
                actor.Role.AccountId != string.Empty || actor.Role.Name != team.DisplayName(id)) return null;
            var gear = new BattleLoadout100(actor.Role);
            var worn = CharStore.GetWornAvatars(actor.Role);
            var equipment = CompanionTownEquipment(gear, worn);
            actors[slot] = new(actor, CompanionTownSummary(s, actor.Role, equipment),
                CompanionTownDetails(s, actor, gear, equipment, worn));
        }
        return actors;
    }
}
#endif

internal sealed class BattleLoadout100
{
    internal readonly IReadOnlyList<(int EquipSlot,uint ItemId)> Gear;
    internal readonly Dictionary<int,CharStore.CraftState> Craft;
    internal readonly Dictionary<int,int> Durability;
    internal BattleLoadout100(CharRow? row)
    {
        Gear=row==null ? CharStore.StarterEquipmentForJob(0) : CharStore.EquipmentForClient(row);
        Craft=row==null ? new() : CharStore.GetCraftState(row);
        Durability=CharStore.GetDurability(row);
    }
}
