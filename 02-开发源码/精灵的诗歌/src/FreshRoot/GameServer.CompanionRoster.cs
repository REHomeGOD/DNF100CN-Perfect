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
        s.PartyId==0 && s.SpecialRunPartyId==0 &&
        group.PartyNumber is >0 and <9999 && s.Selected is {} owner &&
        owner.Id==group.Owner && s.Account==group.Account && owner.AccountId==s.Account &&
        group.Numbers.Length is >=1 and <=3 && group.Numbers.Length==group.Members.Length;

    // 副本內客戶端會把怪物與友軍 APC 的 AI 分給隊伍席位。假人沒有真實客戶端，
    // 分到的那幾份就沒人執行。普通圖改以單人身分進場，假人只以 N29 友軍出場。
    // 城鎮隊伍不變。設 DNF_AI_DUNGEON_PARTY=1 可還原舊行為。
    private static readonly bool CompanionDungeonParty =
        Environment.GetEnvironmentVariable("DNF_AI_DUNGEON_PARTY") == "1";
    private static bool CompanionSoloView(GameSession s) =>
        !CompanionDungeonParty && (s.Phase == "DungeonSelect" || s.Phase == "Dungeon") &&
        s.CompanionTrip is {} trip && trip.Pending is not { NativeElite: true } &&
        s.CompanionVisit is not { NativeElite: true };

    // 先撤隊伍引用，再撤城鎮人物，順序與不支援假人的副本相同。
    // 伺服器端的編組與席位保留，回城時照常整組重發。
    private async Task HideCompanionPartyAsync(GameSession s,CompanionFormation group)
    {
        if (s.Stream is not {} stream || s.Closing || s.ExitHandled || !CurrentPlayer(s)) return;
        await SendAsync(stream,s,0,9,NativePartyRemoval(s,group.PartyNumber),"companion-dungeon-solo9");
        foreach (int id in group.Numbers)
        {
            if (_online.ContainsKey(id) || s.KnownTownActors.ContainsKey(id)) continue;
            await SendAsync(stream,s,0,6,BitConverter.GetBytes(checked((ushort)id)),
                $"companion-dungeon-hide6 actor={id}");
        }
    }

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
        // Do not publish synthetic N11 peers for AI companions. N11 writes
        // 0x7E000000|id into member+0x44, and the local companion bind
        // (us100_shortcuts / DnfCompanion) only accepts member+0x44 == 0.
        // The original local server never sent this N11.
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
