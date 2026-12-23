#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    // S9A4 公会：守护石 5 阶 × 每阶 10 级，显示等级最高 50。
    internal const long MaxGuildPoints = 1_000_000;

    internal void EnsureDefaultMaxGuildOnStartup()
    {
        try
        {
            lock (_gate)
            {
                if (PostgresUp) return;
                EnsureGuildRegistry();
                if (_file.Characters.Count == 0 && _file.GuildRegistry.Guilds.Count == 0) return;
                EnsureDefaultMaxGuildLocked(joinCharacterId: 0, joinAllGuildless: true);
            }
        }
        catch (Exception ex)
        {
            _log.Write("默认满级公会初始化失败: " + ex.GetType().Name + ":" + ex.Message);
        }
    }

    internal void EnsureCharacterDefaultGuild(int characterId)
    {
        if (characterId <= 0) return;
        try
        {
            lock (_gate)
            {
                if (PostgresUp) return;
                EnsureGuildRegistry();
                EnsureDefaultMaxGuildLocked(joinCharacterId: characterId, joinAllGuildless: false);
            }
        }
        catch (Exception ex)
        {
            _log.Write($"默认满级公会入会失败 char={characterId}: {ex.GetType().Name}:{ex.Message}");
        }
    }

    private void EnsureGuildRegistry()
    {
        _file.GuildRegistry ??= new GuildBook();
        _file.GuildRegistry.Guilds ??= new List<Guild>();
        if (_file.GuildRegistry.Next < 1) _file.GuildRegistry.Next = 1;
        foreach (var g in _file.GuildRegistry.Guilds)
        {
            g.Members ??= new Dictionary<int, Guild.Member>();
            g.Applications ??= new HashSet<int>();
            g.Invitations ??= new HashSet<int>();
            g.ApplicationMessages ??= new Dictionary<int, string>();
            g.ApplicationTimes ??= new Dictionary<int, long>();
            g.InviteTimes ??= new Dictionary<int, long>();
        }
        NormalizeGuildRanks(_file.GuildRegistry);
    }

    private void EnsureDefaultMaxGuildLocked(int joinCharacterId, bool joinAllGuildless)
    {
        var next = _file.StageRoster();
        var book = CloneGuildBook();
        bool changed = RaiseOrCreateDefaultGuild(book, next);
        if (joinAllGuildless)
        {
            foreach (var row in next.Characters)
                changed |= TryJoinDefaultGuild(book, next, row);
        }
        else if (joinCharacterId > 0)
        {
            var row = next.Characters.FirstOrDefault(c => c.Id == joinCharacterId);
            if (row != null) changed |= TryJoinDefaultGuild(book, next, row);
        }
        if (changed)
        {
            next.GuildRegistry = book;
            SaveFile(next);
        }
        // 启动时无论是否写入都打一行状态：日志里完全没有 default-guild 行，
        // 说明跑的不是这份代码（例如部署源码被本地改动禁用），而不是功能静默失败。
        if (joinAllGuildless || changed)
        {
            var guild = FindDefaultGuild(book);
            _log.Write(guild == null
                ? "DIAG default-guild-none (no characters yet)"
                : $"DIAG default-guild-ready name={guild.Name} id={guild.Id} guardian={guild.GuardianLevel} members={guild.Members.Count} joinAll={joinAllGuildless} char={joinCharacterId} changed={changed}");
        }
    }

    private bool RaiseOrCreateDefaultGuild(GuildBook book, FileDb next)
    {
        var guild = FindDefaultGuild(book);
        bool changed = false;
        if (guild == null)
        {
            if (next.Characters.Count == 0) return false;
            int masterId = FirstGuildlessCharacterId(book, next);
            guild = new Guild
            {
                Id = NextGuildId(book),
                IsDefaultGuild = true,
                Name = DefaultGuildName,
                Master = masterId,
                Mark = 1,
                CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                Notice = DefaultGuildNotice,
                Introduction = DefaultGuildNotice,
                MemberCapacity = 300,
                CargoCapacity = 8,
            };
            book.Guilds.Add(guild);
            changed = true;
        }
        if (!guild.IsDefaultGuild) { guild.IsDefaultGuild = true; changed = true; }
        changed |= RaiseGuildToMax(guild);
        changed |= RepairDefaultGuildMaster(book, guild, next);
        return changed;
    }

    private static Guild? FindDefaultGuild(GuildBook book) =>
        book.Guilds.FirstOrDefault(g => g.IsDefaultGuild)
        ?? book.Guilds.FirstOrDefault(g => string.Equals(g.Name, DefaultGuildName, StringComparison.OrdinalIgnoreCase));

    private static int NextGuildId(GuildBook book)
    {
        int id = Math.Max(book.Next, 1);
        int highest = book.Guilds.Count == 0 ? 0 : book.Guilds.Max(g => g.Id);
        id = Math.Max(id, highest + 1);
        book.Next = id + 1;
        return id;
    }

    private static bool RaiseGuildToMax(Guild g)
    {
        bool changed = false;
        if (g.GuardianLevel < MaxGuildTier) { g.GuardianLevel = (byte)MaxGuildTier; changed = true; }
        ulong maxExp = (ulong)GuildCN.Goals[^1];
        if (g.Experience < maxExp) { g.Experience = maxExp; changed = true; }
        if (g.GuildPoints < MaxGuildPoints) { g.GuildPoints = MaxGuildPoints; changed = true; }
        long maxFunds = GuildCN.FundsCap[MaxGuildTier];
        if (g.Funds < maxFunds) { g.Funds = maxFunds; changed = true; }
        if (g.PublicFunds < (uint)maxFunds) { g.PublicFunds = (uint)maxFunds; changed = true; }
        if (g.GuildCrystal < (uint)MaxGuildCrystals) { g.GuildCrystal = (uint)MaxGuildCrystals; changed = true; }
        if (g.MemberCapacity < 300) { g.MemberCapacity = 300; changed = true; }
        if (g.GuardianUpgradeEndsAt != 0 && g.GuardianLevel >= MaxGuildTier) { g.GuardianUpgradeEndsAt = 0; changed = true; }
        if (string.IsNullOrWhiteSpace(g.Notice)) { g.Notice = DefaultGuildNotice; changed = true; }
        if (string.IsNullOrWhiteSpace(g.Introduction)) { g.Introduction = DefaultGuildNotice; changed = true; }
        return changed;
    }

    private static int FirstGuildlessCharacterId(GuildBook book, FileDb next) =>
        next.Characters.FirstOrDefault(c => !book.Guilds.Any(g => g.Members.ContainsKey(c.Id)))?.Id ?? 0;

    private static bool RepairDefaultGuildMaster(GuildBook book, Guild g, FileDb next)
    {
        bool changed = false;
        bool InOtherGuild(int id) => book.Guilds.Any(other => other.Id != g.Id && other.Members.ContainsKey(id));
        if (g.Master > 0 && g.Members.TryGetValue(g.Master, out var master) && next.Characters.Any(c => c.Id == g.Master) && !InOtherGuild(g.Master))
        {
            if (master.Grade != 1)
            {
                g.Members[g.Master] = master with { Grade = 1, Officer = false };
                changed = true;
            }
            return changed;
        }
        int replacement = g.Members.Keys.FirstOrDefault(id => next.Characters.Any(c => c.Id == id) && !InOtherGuild(id));
        if (replacement == 0) replacement = FirstGuildlessCharacterId(book, next);
        if (g.Master != replacement)
        {
            g.Master = replacement;
            changed = true;
        }
        if (replacement > 0 && g.Members.TryGetValue(replacement, out var member) && member.Grade != 1)
        {
            g.Members[replacement] = member with { Grade = 1, Officer = false };
            changed = true;
        }
        return changed;
    }

    private bool TryJoinDefaultGuild(GuildBook book, FileDb next, CharRow row)
    {
        var current = book.Guilds.FirstOrDefault(g => g.Members.ContainsKey(row.Id));
        if (current != null)
        {
            if (!current.IsDefaultGuild && !string.Equals(current.Name, DefaultGuildName, StringComparison.OrdinalIgnoreCase)) return false;
            return RepairMemberEntry(current, row);
        }
        var guild = FindDefaultGuild(book);
        if (guild == null) return false;
        if (guild.Members.Count >= guild.EffectiveMemberCapacity)
        {
            _log.Write($"DIAG default-guild-full char={row.Id} guild={guild.Id}");
            return false;
        }
        foreach (var other in book.Guilds)
        {
            other.Applications.Remove(row.Id);
            other.ApplicationMessages.Remove(row.Id);
            other.ApplicationTimes.Remove(row.Id);
            other.Invitations.Remove(row.Id);
            other.InviteTimes.Remove(row.Id);
        }
        bool leader = guild.Master == row.Id || guild.Members.Count == 0;
        if (leader) guild.Master = row.Id;
        guild.Members[row.Id] = new Guild.Member(row.Name) { Grade = leader ? (byte)1 : (byte)4 };
        return true;
    }

    private static bool RepairMemberEntry(Guild g, CharRow row)
    {
        if (!g.Members.TryGetValue(row.Id, out var member)) return false;
        byte grade = g.Master == row.Id ? (byte)1 : (member.Grade is >= 1 and <= 5 ? member.Grade : (byte)4);
        if (member.Name == row.Name && member.Grade == grade) return false;
        g.Members[row.Id] = member with { Name = row.Name, Grade = grade };
        return true;
    }

    private void DetachDeletedCharacterFromGuilds(FileDb next, int characterId)
    {
        next.GuildRegistry ??= new GuildBook();
        next.GuildRegistry.Guilds ??= new List<Guild>();
        foreach (var guild in next.GuildRegistry.Guilds)
        {
            guild.Applications?.Remove(characterId);
            guild.ApplicationMessages?.Remove(characterId);
            guild.ApplicationTimes?.Remove(characterId);
            guild.Invitations?.Remove(characterId);
            guild.InviteTimes?.Remove(characterId);
            if (guild.Members == null || !guild.Members.Remove(characterId)) continue;
            if (guild.Master != characterId) continue;
            int replacement = guild.Members.Keys.FirstOrDefault();
            guild.Master = replacement;
            if (replacement > 0 && guild.Members.TryGetValue(replacement, out var member))
                guild.Members[replacement] = member with { Grade = 1, Officer = false };
        }
        next.GuildRegistry.Guilds.RemoveAll(g =>
            g.Members.Count == 0 &&
            !g.IsDefaultGuild &&
            !string.Equals(g.Name, DefaultGuildName, StringComparison.OrdinalIgnoreCase) &&
            (g.CargoItems == null || g.CargoItems.Count == 0) &&
            (g.Cargo == null || g.Cargo.Count == 0));
    }
}
