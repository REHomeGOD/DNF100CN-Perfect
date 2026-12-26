#if CN100_SHORTCUTS
#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // C10/15 and C8/3 refer to the same N2 and N9 actor. Never resolve a
    // temporary number in the character store or create a second session.
    private CompanionTownActor? PublishedCompanionProfile(GameSession s, CompanionFormation group, ushort number)
    {
        if (s.Phase != "Town" || s.TownAvatarRefreshPending ||
            !TryGetCompanionTownActor(s, number, out var actor) ||
            !_companionViews.TryGetValue(s, out var view) || !view.Here(s) ||
            (uint)actor.Slot >= (uint)view.Actors.Length ||
            !ReferenceEquals(view.Actors[actor.Slot].Actor, actor) ||
            actor.Role.AccountId != string.Empty || actor.Role.Id == group.Owner)
            return null;
        return view.Actors[actor.Slot];
    }

    private async Task<bool> TryInspectCompanionAsync(Stream stream, GameSession s, ushort number)
    {
        if (ActiveCompanionRoster(s) is not { } group ||
            PublishedCompanionProfile(s, group, number) is not { } displayed) return false;

        // Refresh the exact published appearance and skills. N2 can clear the
        // native party link, so bind the same seats again before opening N7.
        await SendAsync(stream, s, 0, 2, displayed.Summary, $"companion-inspect-summary2 actor={number}");
        await SendAsync(stream, s, 0, 2, displayed.Details, $"companion-inspect-details2 actor={number}");
        await PublishCompanionRosterAsync(s, group);
        if (!ReferenceEquals(ActiveCompanionRoster(s), group)) return false;
        await SendPlayerMenuAsync(stream, s, number, group.PartyNumber);
        return true;
    }

    private async Task<bool> TryHandleCompanionProfileAsync(Stream stream, GameSession s, byte[] body)
    {
        // 02FEE53C: login requests FF FF 02. 04693AAB: the ordinary menu
        // requests U16 actor, U8 3. Mode 7 addresses a separate indexed list.
        if (!s.IsLoopback || s.Selected == null || s.Phase == "CharacterList" ||
            s.PartyId != 0 || _online.Count != 1 || !ModCatalog.CollectionEnabled) return false;
        ushort number = body.Length >= 2 ? BinaryPrimitives.ReadUInt16LittleEndian(body) : (ushort)0;
        bool profile = body.Length >= 3 && body[2] is 3 or 7;
        if (!profile && (s.CompanionGroup is not { } current ||
            (body.Length >= 3 && Array.IndexOf(current.Numbers, (int)number) < 0))) return false;

        // Reject stale clicks even after dismissal. No lookup by name, no
        // roster response and no mode-7 conversion to a party seat.
        if (body.Length != 3 || body[2] != 3 ||
            ActiveCompanionRoster(s) is not { } group ||
            PublishedCompanionProfile(s, group, number) is not { } displayed ||
            !CompanionProfilePacket.TryMode3(displayed.Actor, displayed.Details, out var packet))
        {
            await SendAsync(stream, s, 1, 8, Packets.Fail(1), "companion-profile-rejected8");
            return true;
        }

        // 03363973 -> 033641F7 -> 0336CE60 opens the native inspect window.
        await SendAsync(stream, s, 0, 2, packet, $"companion-profile-mode3 actor={number}");
        await PublishCompanionRosterAsync(s, group);
        return true;
    }
}
#endif
