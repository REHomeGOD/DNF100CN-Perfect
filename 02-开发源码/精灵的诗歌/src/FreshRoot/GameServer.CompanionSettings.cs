#if CN100_SHORTCUTS
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

internal sealed record CompanionProgress(int Id,int Level,int Xp,int Seconds,int Battles);
internal sealed record CompanionTeam(int Revision,int[] Members,CompanionProgress[] Roster,bool Enabled)
{
    // The roster ID, never a slot or a visible name, identifies a companion.
    // Several male/female careers legitimately share their third awakening name.
    internal IReadOnlyDictionary<int,string>? CustomNames { get; init; }
    internal bool IsCustomName(int id) => id >= 1 && id <= CompanionRoster.Count &&
        CustomNames?.ContainsKey(id) == true;

    internal string DisplayName(int id)
    {
        if (id < 1 || id > CompanionRoster.Count) return string.Empty;
        return CustomNames != null && CustomNames.TryGetValue(id, out string? alias)
            ? alias : CompanionNames.Default(id);
    }
}
internal sealed record CompanionProfile(int Id,string Name,string Profession,int Job,int Grow,int Role);
internal sealed record CompanionSituation(int Allies,int Enemies,bool Boss,int Threat,bool Support);

public sealed partial class GameServer
{
    private static readonly UTF8Encoding CompanionNameUtf8 = new(false, true);

    private static bool DecodeCompanionAlias(JsonElement raw, out string name)
    {
        name = "";
        if (raw.ValueKind != JsonValueKind.String) return false;
        try
        {
            // Even 12 BMP characters cannot exceed 36 UTF-8 bytes. Validate the
            // smaller native GB18030 limit and the actual characters in storage.
            string? hex = raw.GetString();
            if (hex == null || hex.Length > 72 || (hex.Length & 1) != 0) return false;
            if (hex.Length == 0) return true; // Explicit reset, not an omitted edit.
            name = CompanionNameUtf8.GetString(Convert.FromHexString(hex));
            return name.Length != 0;
        }
        catch (Exception ex) when (ex is FormatException or DecoderFallbackException or InvalidOperationException)
        {
            return false;
        }
    }

    // HandleShortcutAsync has already checked the loopback owner, timestamp and command gate.
    // A late save must not replace a newer formation or write into a different character.
    private async Task<object> CompanionSettingsAsync(GameSession session, JsonElement payload, bool save)
    {
        if (!ModCatalog.CollectionEnabled) return new { status = "disabled" };
        if (session.Selected is not { } owner || session.Account != owner.AccountId)
            return new { status = "character" };
        // The old panel may still be loaded during a rolling client update.
        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in payload.EnumerateObject())
            if (!fields.Add(entry.Name)) return new { status = "invalid" };
        bool Read(string field,out int value)
        {
            value=0;
            return payload.TryGetProperty(field,out var raw) && raw.ValueKind == JsonValueKind.Number &&
                raw.TryGetInt32(out value);
        }

        if (!Read("v",out int version) || version is not (10 or 11 or 12)) return new { status = "version" };
        bool rename = payload.TryGetProperty("namehex",out var encodedName);
        if (rename && (!save || version != 12)) return new { status = "invalid" };
        if (version == 12)
        {
            // Misspelling a rename field must never turn the request into a
            // formation save, especially after relog with an unformed party.
            foreach (var field in fields)
            {
                if (field is "action" or "v" or "cid" or "pressed" or "focus") continue;
                if (save && field is ("rev" or "enabled" or "a" or "b" or "c" or "namehex")) continue;
                return new { status = "invalid" };
            }
        }
        int total = CompanionRoster.Count, capacity = CompanionRoster.Capacity(owner.Level);
        if (!Read("focus",out int focus) || focus<1 || focus>total) return new { status = "invalid" };
        bool editable = CanEditCompanions(session);
        CompanionTeam? team;
        if (save)
        {
            if (!editable) return new { status = "town" };
            if (!Read("rev",out int expected) || expected<0 ||
                !Read("enabled",out int enabled) || enabled is not (0 or 1) ||
                !Read("a",out int a) || !Read("b",out int b) || !Read("c",out int c))
                return new { status = "invalid" };
            int[] slots = [a,b,c];
            int[] active = slots.TakeWhile(id=>id!=0).ToArray();
            if ((active.Length>capacity && (!rename || enabled==1)) || (enabled==1 && active.Length==0) ||
                slots.Skip(active.Length).Any(id=>id!=0) || active.Any(id=>id<1 || id>total) ||
                active.Distinct().Count()!=active.Length)
                return new { status = "invalid" };
            var previous=session.CompanionGroup;
            if (rename)
            {
                if (!DecodeCompanionAlias(encodedName,out var name)) return new { status = "nameinvalid" };
                // The UI sends its committed slots and actual party state, not
                // any draft or the saved auto-party preference. Never form or
                // dismiss a group on a name edit. Recheck revision under _gate.
                var published = ActiveCompanionRoster(session);
                bool wasFormed = published?.Matches(session, _store.ReadCompanions(owner)) == true;
                if (wasFormed != (enabled == 1)) return new { status = "conflict" };
                team = _store.RenameCompanion(owner,expected,active,enabled==1,focus,name,out var failure);
                if (team==null) return new { status = failure };
                if (wasFormed && published != null && published.Members.Contains(focus))
                    await SyncCompanionTownAsync(session,published);
            }
            else
            {
                var planned=enabled==1 ? PlanCompanionGroup(session,active) : null;
                if (enabled==1 && planned==null) return new { status = "party" };
                team = _store.SaveCompanions(owner,expected,active,enabled==1);
                if (team==null) return new { status = "conflict" };
                // No town notification is allowed before the revision check commits.
                session.CompanionGroup=planned;
                if (previous!=null || planned!=null)
                    await SyncCompanionTownAsync(session,previous);
            }
        }
        else team = _store.ReadCompanions(owner);

        if (team==null || team.Roster.Length!=total || team.Members.Length>3 ||
            team.Members.Any(id=>id<1 || id>total) ||
            team.Roster.Where((p,index)=>p.Id!=index+1).Any())
            return new { status = "invalid" };
        CompanionProgress view = team.Roster[focus-1];
        int Member(int index) => index<team.Members.Length ? team.Members[index] : 0;
        int Level(int index) => index<team.Members.Length ? team.Roster[team.Members[index]-1].Level : 0;
        if (version==12)
        {
            var gate=CompanionGear.NextThreshold(view);
            bool formed=ActiveCompanionRoster(session)?.Matches(session,team)==true;
            string Hex(int id) => Convert.ToHexString(CompanionNameUtf8.GetBytes(team.DisplayName(id)));
            return new {
                status="companions", v=version, cid=owner.Id, rev=team.Revision,
                a=Member(0), b=Member(1), c=Member(2), enabled=team.Enabled?1:0,
                editable=editable?1:0, capacity, total, focus, lv=view.Level, xp=view.Xp,
                tier=CompanionGear.Tier(view), runs=view.Battles, mins=view.Seconds/60,
                la=Level(0), lb=Level(1), lc=Level(2), formed=formed?1:0, ownerlv=(int)owner.Level,
                secs=view.Seconds, nextlv=gate.Level, nextsec=gate.Seconds,
                custom=team.IsCustomName(focus)?1:0, namehex=Hex(focus),
                nahex=Hex(Member(0)), nbhex=Hex(Member(1)), nchex=Hex(Member(2))
            };
        }
        if (version==11)
        {
            var gate=CompanionGear.NextThreshold(view);
            bool formed=ActiveCompanionRoster(session)?.Matches(session,team)==true;
            return new {
                status="companions", v=version, cid=owner.Id, rev=team.Revision,
                a=Member(0), b=Member(1), c=Member(2), enabled=team.Enabled?1:0,
                editable=editable?1:0, capacity, total, focus, lv=view.Level, xp=view.Xp,
                tier=CompanionGear.Tier(view), runs=view.Battles, mins=view.Seconds/60,
                la=Level(0), lb=Level(1), lc=Level(2), formed=formed?1:0, ownerlv=(int)owner.Level,
                secs=view.Seconds, nextlv=gate.Level, nextsec=gate.Seconds
            };
        }
        // Keep the reply small. Job names and portraits use the same indexed catalog in the UI.
        return new {
            status="companions", v=version, cid=owner.Id, rev=team.Revision,
            a=Member(0), b=Member(1), c=Member(2), enabled=team.Enabled?1:0,
            editable=editable?1:0, capacity, total, focus, lv=view.Level, xp=view.Xp,
            tier=CompanionGear.Tier(view), runs=view.Battles, mins=view.Seconds/60,
            la=Level(0), lb=Level(1), lc=Level(2)
        };
    }
}
#endif
