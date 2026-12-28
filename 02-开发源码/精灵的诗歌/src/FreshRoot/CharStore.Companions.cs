#if CN100_SHORTCUTS
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Only selected jobs occupy space on disk. Their IDs are stable catalog
    // keys, never player IDs, slots, or indices into the current formation.
    private sealed record CompanionBook(int Version, int Revision, bool Enabled,
        int[] Members, CompanionProgress[] Known, Guid LastBattle,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        CompanionAlias[]? Names = null);

    // V1 is kept byte-schema compatible until a custom name is actually saved.
    // A name can be assigned before recruitment, without granting battle XP or
    // creating a roster entry. Names are local to the same account/owner slot.
    private sealed record CompanionAlias(int Id, string Name);

    private static bool ValidCompanionName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 12 ||
            name[0] == '·' || name[^1] == '·') return false;
        bool separator = false;
        foreach (char c in name)
        {
            if (c == '·')
            {
                if (separator) return false;
                separator = true;
                continue;
            }
            separator = false;
            if (c is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9'
                or >= '\u3400' and <= '\u4DBF' or >= '\u4E00' and <= '\u9FFF')) return false;
        }
        // Same wire encoding and byte budget as C684/C5. UTF-8 is only used
        // for the shortcut transport, never as the native name-length metric.
        var native = Encoding.GetEncoding(54936);
        var bytes = native.GetBytes(name);
        return bytes.Length is >= 1 and <= 12 && native.GetString(bytes) == name;
    }

    private static readonly JsonSerializerOptions CompanionJson = new()
    {
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private static bool ValidCompanionMembers(int[]? ids, bool enabled)
    {
        if (ids == null || ids.Length > 3 || (enabled && ids.Length == 0)) return false;
        for (int i = 0; i < ids.Length; ++i)
            if (ids[i] < 1 || ids[i] > CompanionRoster.Count ||
                Array.IndexOf(ids, ids[i], 0, i) >= 0) return false;
        return true;
    }

    // All accesses below use the current row under _gate. Combat may already
    // have saved a new owner level, items or quests since the entry snapshot.
    private CompanionBook? OpenCompanionsLocked(CharRow owner, out int level)
    {
        level = 0;
        if (owner == null || owner.Id <= 0 || string.IsNullOrEmpty(owner.AccountId)) return null;
        int index = IndexOfRosterRowLocked(owner.Id, owner.AccountId);
        if (index < 0) return null;
        var row = _file.Characters[index];
        if (row.Job != owner.Job || row.Level is < 1 or > 100) return null;
        // One account + character key must resolve to exactly one owner.
        for (int i = index + 1; i < _file.Characters.Count; ++i)
        {
            var other = _file.Characters[i];
            if (other.Id == row.Id && other.AccountId == row.AccountId) return null;
        }
        level = row.Level;
        if (_file.NativeOptions == null || !_file.NativeOptions.TryGetValue(row.AccountId, out var options))
            return new CompanionBook(1, 0, false, [], [], Guid.Empty);
        if (options == null) return null;
        if (options.Characters == null || !options.Characters.TryGetValue(row.Id, out var slot))
            return new CompanionBook(1, 0, false, [], [], Guid.Empty);
        if (slot == null) return null;
        var data = slot.Companions;
        if (data.ValueKind == JsonValueKind.Undefined)
            return new CompanionBook(1, 0, false, [], [], Guid.Empty);

        // Never turn malformed or future data into a fresh, writable team.
        if (data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("Members", out var ids) || ids.ValueKind != JsonValueKind.Array ||
            ids.GetArrayLength() > 3 ||
            !data.TryGetProperty("Known", out var known) || known.ValueKind != JsonValueKind.Array ||
            known.GetArrayLength() > CompanionRoster.Count) return null;
        bool hasNames = data.TryGetProperty("Names", out var names);
        if (hasNames && (names.ValueKind != JsonValueKind.Array || names.GetArrayLength() < 1 ||
            names.GetArrayLength() > CompanionRoster.Count)) return null;
        CompanionBook? book;
        try { book = data.Deserialize<CompanionBook>(CompanionJson); }
        catch (JsonException) { return null; }
        if (book == null || book.Version != (hasNames ? 2 : 1) || book.Revision < 1 ||
            !ValidCompanionMembers(book.Members, book.Enabled) || book.Known == null) return null;
        if (hasNames)
        {
            if (book.Names == null || book.Names.Length != names.GetArrayLength()) return null;
            int last = 0;
            var occupied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var alias in book.Names)
            {
                if (alias == null || alias.Id <= last || alias.Id > CompanionRoster.Count ||
                    !ValidCompanionName(alias.Name) || !occupied.Add(alias.Name)) return null;
                last = alias.Id;
            }
        }
        int previous = 0;
        foreach (var p in book.Known)
        {
            if (p == null || p.Id <= previous || p.Id > CompanionRoster.Count ||
                p.Level is < 1 or > 100 || p.Xp is < 0 or >= 100 || (p.Level == 100 && p.Xp != 0) ||
                p.Seconds < 0 || p.Battles < 0) return null;
            previous = p.Id;
        }
        foreach (int id in book.Members)
            if (!Array.Exists(book.Known, p => p.Id == id)) return null;
        return book;
    }

    private static CompanionProgress NewCompanion(int id, int level) =>
        new(id, Math.Max(1, level - Math.Min(5, (level + 9) / 10)), 0, 0, 0);

    private static CompanionTeam CompanionView(CompanionBook book, int level)
    {
        var all = new CompanionProgress[CompanionRoster.Count];
        int next = 0;
        for (int id = 1; id <= all.Length; ++id)
        {
            var p = next < book.Known.Length && book.Known[next].Id == id
                ? book.Known[next++] : NewCompanion(id, level);
            // 出場等級固定為主人等級加 5。存檔裡的成長等級照舊累積，不改寫。
            all[id - 1] = p with { Level = CompanionRoster.LevelFor(level), Xp = 0 };
        }
        var team = new CompanionTeam(book.Revision, book.Members, all, book.Enabled);
        if (book.Names == null) return team;
        var names = new Dictionary<int, string>(book.Names.Length);
        foreach (var alias in book.Names) names.Add(alias.Id, alias.Name);
        return team with { CustomNames = names };
    }

    internal CompanionTeam? ReadCompanions(CharRow owner)
    {
        if (PostgresUp || !ModCatalog.CollectionEnabled) return null;
        lock (_gate)
        {
            var book = OpenCompanionsLocked(owner, out int level);
            return book == null ? null : CompanionView(book, level);
        }
    }

    internal string CompanionDisplayName(CharRow owner, int id) =>
        id < 1 || id > CompanionRoster.Count ? string.Empty :
        ReadCompanions(owner)?.DisplayName(id) ?? string.Empty;

    // The real party state is checked in the command gate. The saved preference
    // can still be enabled after relog even though the party is no longer formed.
    // A rename must not change that preference or allocate fresh actor numbers.
    internal CompanionTeam? RenameCompanion(CharRow owner, int expectedRevision, int[] members,
        bool formed, int id, string name, out string failure)
    {
        failure = "conflict";
        if (PostgresUp || !ModCatalog.CollectionEnabled || expectedRevision < 0 ||
            expectedRevision == int.MaxValue || id < 1 || id > CompanionRoster.Count ||
            members == null || members.Length > 3) return null;
        if (name == null || (name.Length != 0 && !ValidCompanionName(name)))
        {
            failure = "nameinvalid";
            return null;
        }
        var ids = (int[])members.Clone();
        lock (_gate)
        {
            var book = OpenCompanionsLocked(owner, out int level);
            if (book == null || book.Revision != expectedRevision ||
                (formed && (!book.Enabled || ids.Length > CompanionRoster.Capacity(level))) ||
                !book.Members.AsSpan().SequenceEqual(ids)) return null;
            var aliases = new List<CompanionAlias>(book.Names ?? []);
            aliases.RemoveAll(entry => entry.Id == id);
            if (name.Length != 0)
            {
                failure = "nametaken";
                if (FileCharacterNameTaken(name) ||
                    aliases.Exists(entry => StringComparer.OrdinalIgnoreCase.Equals(entry.Name, name)))
                    return null;
                // Reserve every default, even for an absent or renamed teammate.
                // Otherwise restoring its default could impersonate another job.
                for (int other = 1; other <= CompanionRoster.Count; ++other)
                    if (StringComparer.OrdinalIgnoreCase.Equals(CompanionNames.Default(other), name))
                        return null;
                aliases.Add(new CompanionAlias(id, name));
                aliases.Sort(static (a, b) => a.Id.CompareTo(b.Id));
            }

            failure = "conflict";
            return CommitCompanionsLocked(owner, level, book with {
                Version = aliases.Count == 0 ? 1 : 2,
                Revision = book.Revision + 1,
                Names = aliases.Count == 0 ? null : aliases.ToArray()
            });
        }
    }

    internal CompanionTeam? SaveCompanions(CharRow owner, int expectedRevision, int[] members, bool enabled)
    {
        if (PostgresUp || !ModCatalog.CollectionEnabled || expectedRevision < 0 ||
            expectedRevision == int.MaxValue || members == null || members.Length > 3) return null;
        var ids = (int[])members.Clone();
        if (!ValidCompanionMembers(ids, enabled)) return null;
        lock (_gate)
        {
            var book = OpenCompanionsLocked(owner, out int level);
            if (book == null || book.Revision != expectedRevision ||
                ids.Length > CompanionRoster.Capacity(level)) return null;
            var known = new List<CompanionProgress>(book.Known);
            foreach (int id in ids)
                if (!known.Exists(p => p.Id == id)) known.Add(NewCompanion(id, level));
            known.Sort(static (a, b) => a.Id.CompareTo(b.Id));
            return CommitCompanionsLocked(owner, level, book with {
                Revision = book.Revision + 1, Enabled = enabled, Members = ids, Known = known.ToArray()
            });
        }
    }

    // P captures owner:revision:guidN once on entry, including across retries.
    // A successful change consumes that revision permanently. A later save
    // cannot make an old encounter valid again, even after a fresh login.
    internal CompanionTeam? AdvanceCompanions(CharRow owner, int[] members, string encounter,
        int seconds, int kills, bool cleared)
    {
        if (PostgresUp || !ModCatalog.CollectionEnabled || members == null ||
            members.Length is < 1 or > 3 || string.IsNullOrEmpty(encounter) ||
            seconds < 0 || kills < 0 || (kills == 0 && !cleared)) return null;
        var ids = (int[])members.Clone();
        lock (_gate)
        {
            var book = OpenCompanionsLocked(owner, out int level);
            if (book == null || !book.Enabled || book.Revision == int.MaxValue ||
                book.Members.Length > CompanionRoster.Capacity(level)) return null;
            string prefix = FormattableString.Invariant($"{owner.Id}:{book.Revision}:");
            if (encounter.Length != prefix.Length + 32 ||
                !encounter.StartsWith(prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(encounter.AsSpan(prefix.Length), "N", out var battle) ||
                battle == Guid.Empty || battle == book.LastBattle) return null;

            // P may omit actors which never became active. Require an ordered
            // subset of this exact formation, not merely other unlocked jobs.
            int start = 0;
            foreach (int id in ids)
            {
                int slot = Array.IndexOf(book.Members, id, start);
                if (slot < 0) return null;
                start = slot + 1;
            }

            int active = (int)Math.Min(Math.Min(seconds, 1800), 30L * kills + (cleared ? 60 : 0));
            int earned = 3 * Math.Min(kills, 20) + (cleared ? 35 : 0) + Math.Min(active, 120) / 5;
            // Deserialization gave this operation a private copy, never a
            // reference to the committed character options or player state.
            foreach (int id in ids)
            {
                int index = Array.FindIndex(book.Known, p => p.Id == id);
                var p = book.Known[index];
                int gap = Math.Max(0, level - p.Level);
                int xp = p.Xp + earned * (1 + Math.Min(4, gap / 5));
                int gained = Math.Min(gap, xp / 100);
                book.Known[index] = p with {
                    Level = p.Level + gained,
                    Xp = gained == gap ? 0 : xp % 100,
                    Seconds = (int)Math.Min(int.MaxValue, (long)p.Seconds + active),
                    Battles = p.Battles == int.MaxValue ? int.MaxValue : p.Battles + 1
                };
            }
            return CommitCompanionsLocked(owner, level, book with {
                Revision = book.Revision + 1, LastBattle = battle
            });
        }
    }

    // Stage only the options branch, preserving current bindings, account
    // settings, inventory and the live session's immutable CharRow snapshot.
    private CompanionTeam? CommitCompanionsLocked(CharRow owner, int level, CompanionBook book)
    {
        var options = _file.NativeOptions?.GetValueOrDefault(owner.AccountId) ?? new NativeGameOptions();
        var slots = options.Characters == null ? new Dictionary<int, NativeCharacterOptions>()
            : new Dictionary<int, NativeCharacterOptions>(options.Characters);
        var next = _file.Stage();
        next.NativeOptions = _file.NativeOptions == null ? new(StringComparer.Ordinal)
            : new(_file.NativeOptions, StringComparer.Ordinal);
        try
        {
            slots[owner.Id] = options.Character(owner.Id) with {
                Companions = JsonSerializer.SerializeToElement(book, CompanionJson)
            };
            next.NativeOptions[owner.AccountId] = options with { Characters = slots };
            SaveFile(next);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or NotSupportedException or InvalidDataException)
        {
            return null;
        }
        return CompanionView(book, level);
    }
}
#endif
