#if CN100_SHORTCUTS
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // The owner occupies slot 0. The same three character numbers identify
    // the party members in N2, N9, the player menu, loading and room changes.
    // Only the owner has a network stream. Companions are simulated locally.
    private static bool OwnsCompanionRoster(GameSession s,CompanionFormation group) =>
        s.IsLoopback && s.PartyId==0 && s.SpecialRunPartyId==0 &&
        group.PartyNumber is >0 and <9999 && s.Selected is {} owner &&
        owner.Id==group.Owner && s.Account==group.Account && owner.AccountId==s.Account &&
        group.Numbers.Length is >=1 and <=3 && group.Numbers.Length==group.Members.Length;

    private CompanionFormation? ActiveCompanionRoster(GameSession s)
    {
        if (s.CompanionGroup is not {} group || s.CompanionRosterNumber!=group.PartyNumber ||
            !OwnsCompanionRoster(s,group) || !ModCatalog.CollectionEnabled || !CurrentPlayer(s) ||
            s.Closing || s.ExitHandled) return null;
        return s.Phase=="Town" || (s.Phase is "DungeonSelect" or "Dungeon" &&
            s.CompanionTrip is {} trip && trip.Current(s)) ? group : null;
    }

    private byte[] CompanionNativeInfo(GameSession s,CompanionFormation group,bool refresh)
    {
        var seats=new List<(string,uint)>(4) { (group.Account,(uint)group.Owner) };
        foreach (int id in group.Numbers) seats.Add((string.Empty,(uint)id));
        return ComposePartyInfo(s,group.PartyNumber,seats,4,0,refresh,true);
    }

    // Called after the appearance packets are available. N9 uses the same
    // roster and slot numbering as a user-created party. N26 names this client
    // as host. No UDP peer address or connection is allocated for an AI.
    private async Task PublishCompanionRosterAsync(GameSession s,CompanionFormation group)
    {
        if (!ReferenceEquals(s.CompanionGroup,group) || !OwnsCompanionRoster(s,group) ||
            !CurrentPlayer(s) || s.Stream is not {} stream || s.Closing || s.ExitHandled ||
            !ModCatalog.CollectionEnabled) return;
        await SendAsync(stream,s,0,9,CompanionNativeInfo(s,group,false),"companion-party9");
        await SendAsync(stream,s,0,26,PartyUdp.BuildHost26(0),"companion-host26");
        s.CompanionRosterNumber=group.PartyNumber;
    }

    private async Task ClearCompanionRosterAsync(GameSession s,CompanionFormation previous)
    {
        if (s.CompanionRosterNumber!=previous.PartyNumber) return;
        s.CompanionRosterNumber=0;
        if (s.Stream==null || s.Closing || s.ExitHandled || !CurrentPlayer(s) ||
            previous.Owner!=s.Selected?.Id || previous.Account!=s.Account ||
            s.PartyId==previous.PartyNumber) return;
        await SendToSessionAsync(s,0,9,NativePartyRemoval(s,previous.PartyNumber),"companion-remove9");
    }
}
#endif
