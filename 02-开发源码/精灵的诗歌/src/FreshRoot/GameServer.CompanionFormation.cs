#if CN100_SHORTCUTS
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// A saved lineup is a preference. A group belongs to one live character and
// keeps its member/actor pairs until the player edits it or leaves the party.
internal sealed record CompanionFormation(int Owner,string Account,int[] Members,int[] Numbers,ushort PartyNumber)
{
    internal bool Matches(GameSession s,CompanionTeam? team) =>
        PartyNumber is >0 and <9999 && team is {Enabled:true} && s.Selected is {} row && row.Id==Owner &&
        Account==s.Account && row.AccountId==Account && Members.Length is >=1 and <=3 &&
        Members.Length<=CompanionRoster.Capacity(row.Level) && Numbers.Length==Members.Length &&
        Members.SequenceEqual(team.Members) && Numbers.All(n=>n is >0 and <ushort.MaxValue && n!=Owner) &&
        Numbers.Distinct().Count()==Numbers.Length;
}

public sealed partial class GameServer
{
    // Under the command gate. No peer connection, reward slot or account is
    // created for an AI. Establish stable actor numbers before committing.
    private CompanionFormation? PlanCompanionGroup(GameSession s,int[] members)
    {
        if (!CanEditCompanions(s) || s.Selected is not {} row || row.Id is <=0 or >=ushort.MaxValue ||
            members.Length is <1 or >3 || BladeSongRestricted(s)) return null;
        var taken=new HashSet<int>(s.Roster.Select(p=>p.Id)) {row.Id};
        taken.UnionWith(_online.Keys);
        taken.UnionWith(s.KnownTownActors.Keys);
        var previous=s.CompanionGroup;
        var keep=new Dictionary<int,int>();
        if (previous!=null && previous.Owner==row.Id && previous.Account==s.Account)
        {
            for (int i=0;i<previous.Members.Length;i++)
                if (members.Contains(previous.Members[i])) keep.Add(previous.Members[i],previous.Numbers[i]);
            taken.UnionWith(previous.Numbers);
        }
        int required=members.Length-keep.Count;
        int[] extra=required==0 ? [] : _store.ReserveCompanionNumbers(taken,required);
        if (extra.Length!=required) return null;
        int index=0;
        int[] numbers=members.Select(id=>keep.TryGetValue(id,out int n) ? n : extra[index++]).ToArray();
        ushort party=previous!=null && previous.Owner==row.Id && previous.Account==s.Account
            ? previous.PartyNumber : _parties.LocalPartyNumber();
        return party==0 ? null : new(row.Id,row.AccountId,(int[])members.Clone(),numbers,party);
    }

    private async Task DismissCompanionGroupAsync(GameSession s)
    {
        if (s.CompanionGroup is not {} previous) return;
        s.CompanionGroup=null;
        if (s.Phase=="Town" && s.Stream!=null && s.Selected?.Id==previous.Owner && CurrentPlayer(s))
            await SyncCompanionTownAsync(s,previous);
        else await ClearCompanionRosterAsync(s,previous);
    }
}
#endif
