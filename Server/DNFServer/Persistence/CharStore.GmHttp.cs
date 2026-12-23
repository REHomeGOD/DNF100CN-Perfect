#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal const string DefaultGuildName = "阿拉德公会";
    internal const string DefaultGuildNotice = "欢迎加入满级公会！";
    internal const int MaxGuildTier = 5;
    internal const int MaxGuildCrystals = 25000;

    internal object GmCharacterExtras(int charId)
    {
        lock (_gate)
        {
            var c = _file.Characters.FirstOrDefault(x => x.Id == charId);
            if (c == null) return new { tutorialFinished = false, guildId = 0, guildName = "", guildLevel = 0, gold = 0, cera = 0, fatigue = 0, fatigueLimit = 156 };
            int guildId = 0;
            string guildName = "";
            int guildLevel = 0;
            var guild = _file.GuildRegistry.Guilds.FirstOrDefault(g => g.Members.ContainsKey(c.Id));
            if (guild != null)
            {
                guildId = guild.Id;
                guildName = guild.Name;
                guildLevel = GuildDisplayLevel(guild);
            }
            return new
            {
                tutorialFinished = IsTutorialFinished(c),
                guildId,
                guildName,
                guildLevel,
                gold = GetGold(c),
                cera = GetCera(c),
                fatigue = GetFatigue(c),
                fatigueLimit = GetFatigueLimit(c)
            };
        }
    }

    internal object GmTutorialFinish(int charId)
    {
        lock (_gate)
        {
            var next = _file.StageRoster();
            int updated = 0;
            int total = 0;
            for (int i = 0; i < next.Characters.Count; i++)
            {
                var c = next.Characters[i];
                if (charId > 0 && c.Id != charId) continue;
                total++;
                if (!IsTutorialFinished(c))
                {
                    next.Characters[i] = c with { StateJson = WithTutorialFinished(c.StateJson) };
                    updated++;
                }
            }
            if (charId > 0 && total == 0)
                throw new InvalidDataException($"找不到角色 ID={charId}。");
            if (updated > 0) SaveFile(next);
            return new { characterId = charId, checkedCount = total, updatedCount = updated };
        }
    }

    internal object GmGuildStatus()
    {
        lock (_gate)
        {
            var book = CloneGuildBook();
            var charMap = _file.Characters.ToDictionary(c => c.Id);
            var guilds = book.Guilds.OrderBy(g => g.Id).Select(g =>
            {
                var members = g.Members
                    .Where(kv => charMap.ContainsKey(kv.Key))
                    .Select(kv =>
                    {
                        var cr = charMap[kv.Key];
                        return new
                        {
                            characterId = cr.Id,
                            accountId = cr.AccountId,
                            name = cr.Name,
                            level = cr.Level,
                            isLeader = cr.Id == g.Master,
                            points = kv.Value.Contribution,
                            monthly = kv.Value.MonthlyContribution
                        };
                    })
                    .OrderByDescending(m => m.isLeader)
                    .ThenBy(m => m.characterId)
                    .ToArray();
                charMap.TryGetValue(g.Master, out var leaderRow);
                int display = GuildDisplayLevel(g);
                return new
                {
                    id = g.Id,
                    name = g.Name,
                    level = display,
                    tier = (int)g.GuardianLevel,
                    tierName = g.GuardianLevel >= 1 && g.GuardianLevel < GuildCN.Tiers.Length ? GuildCN.Tiers[g.GuardianLevel] : "",
                    xp = g.Experience,
                    maxXp = GuildCN.Goals[^1],
                    funds = g.Funds,
                    maxFunds = GuildCN.FundsCap[MaxGuildTier],
                    crystals = g.GuildCrystal,
                    maxCrystals = MaxGuildCrystals,
                    notice = g.Notice,
                    leaderId = g.Master,
                    leaderName = leaderRow?.Name ?? "",
                    memberCount = members.Length,
                    members
                };
            }).ToArray();

            return new
            {
                defaultGuildName = DefaultGuildName,
                maxLevel = 50,
                maxTier = MaxGuildTier,
                maxXp = GuildCN.Goals[^1],
                maxFunds = GuildCN.FundsCap[MaxGuildTier],
                maxCrystals = MaxGuildCrystals,
                guilds
            };
        }
    }

    internal object GmGuildMaxOut(int? guildId, string? newName, string? newNotice, int? leaderCharId, bool joinAllChars)
    {
        lock (_gate)
        {
            if (_file.Characters.Count == 0)
                throw new InvalidDataException("目前尚未建立任何角色，請先在遊戲內建立至少一個角色後再建立公會。");
            var next = _file.StageRoster();
            var book = CloneGuildBook();
            Guild target;
            if (guildId is int gid)
            {
                target = book.Guilds.FirstOrDefault(g => g.Id == gid)
                    ?? throw new InvalidDataException($"找不到公會 ID={gid}。");
            }
            else if (book.Guilds.Count > 0)
            {
                target = book.Guilds.OrderBy(g => g.Id).First();
            }
            else
            {
                int initialLeader = leaderCharId is int lid && next.Characters.Any(c => c.Id == lid)
                    ? lid
                    : next.Characters[0].Id;
                string gName = !string.IsNullOrWhiteSpace(newName) ? newName.Trim() : DefaultGuildName;
                EnsureGuildName(gName, book, 0);
                target = BuildMaxGuild(book.Next++, gName, initialLeader, newNotice, next);
                book.Guilds.Add(target);
            }

            if (!string.IsNullOrWhiteSpace(newName))
            {
                string trimmed = newName.Trim();
                EnsureGuildName(trimmed, book, target.Id);
                target.Name = trimmed;
            }
            if (newNotice != null)
            {
                string trimmedNotice = newNotice.Trim();
                if (trimmedNotice.Length > 80)
                    throw new InvalidDataException("公會公告最多 80 個中文字。");
                target.Notice = trimmedNotice;
            }
            if (leaderCharId is int reqLeader && reqLeader > 0)
            {
                if (!next.Characters.Any(c => c.Id == reqLeader))
                    throw new InvalidDataException($"找不到會長角色 ID={reqLeader}。");
                target.Master = reqLeader;
            }
            else if (!next.Characters.Any(c => c.Id == target.Master))
            {
                target.Master = next.Characters[0].Id;
            }

            // GM 拉满/改名的公会即默认公会，之后新角色自动入会认标记不认名字。
            target.IsDefaultGuild = true;
            ApplyMaxGuild(target);
            EnsureMember(target, next, target.Master, leader: true);

            int joined = 0;
            if (joinAllChars)
            {
                foreach (var c in next.Characters)
                {
                    if (target.Members.ContainsKey(c.Id)) continue;
                    LeaveOtherGuilds(book, c.Id, target.Id);
                    EnsureMember(target, next, c.Id, leader: c.Id == target.Master);
                    joined++;
                }
            }

            next.GuildRegistry = book;
            SaveFile(next);
            return new { guildId = target.Id, name = target.Name, level = GuildDisplayLevel(target), tier = target.GuardianLevel, funds = target.Funds, crystals = target.GuildCrystal, joined };
        }
    }

    internal object GmGuildCreateMax(string name, int leaderCharId, string? notice)
    {
        lock (_gate)
        {
            string trimmed = (name ?? "").Trim();
            var next = _file.StageRoster();
            if (!next.Characters.Any(c => c.Id == leaderCharId))
                throw new InvalidDataException($"找不到角色 ID={leaderCharId}。");
            var book = CloneGuildBook();
            EnsureGuildName(trimmed, book, 0);
            var g = BuildMaxGuild(book.Next++, trimmed, leaderCharId, notice, next);
            book.Guilds.Add(g);
            next.GuildRegistry = book;
            SaveFile(next);
            return new { guildId = g.Id, name = g.Name, level = GuildDisplayLevel(g), leaderId = leaderCharId };
        }
    }

    internal object GmGuildJoin(int charId, int? guildId)
    {
        lock (_gate)
        {
            var next = _file.StageRoster();
            var cr = next.Characters.FirstOrDefault(c => c.Id == charId)
                ?? throw new InvalidDataException($"找不到角色 ID={charId}。");
            var book = CloneGuildBook();
            Guild target;
            if (guildId is int gid)
            {
                target = book.Guilds.FirstOrDefault(g => g.Id == gid)
                    ?? throw new InvalidDataException($"找不到公會 ID={gid}。");
            }
            else if (book.Guilds.Count > 0)
            {
                target = book.Guilds.OrderBy(g => g.Id).First();
            }
            else
            {
                target = BuildMaxGuild(book.Next++, DefaultGuildName, cr.Id, DefaultGuildNotice, next);
                target.IsDefaultGuild = true;
                book.Guilds.Add(target);
            }
            LeaveOtherGuilds(book, cr.Id, target.Id);
            EnsureMember(target, next, cr.Id, leader: cr.Id == target.Master);
            next.GuildRegistry = book;
            SaveFile(next);
            return new { characterId = cr.Id, guildId = target.Id, guildName = target.Name };
        }
    }

    internal object GmGuildLeave(int charId)
    {
        lock (_gate)
        {
            var next = _file.StageRoster();
            var book = CloneGuildBook();
            var guild = book.Guilds.FirstOrDefault(g => g.Members.ContainsKey(charId));
            if (guild == null)
                return new { characterId = charId, left = false };
            int oldGid = guild.Id;
            guild.Members.Remove(charId);
            if (guild.Master == charId)
            {
                int remaining = guild.Members.Keys.FirstOrDefault();
                if (remaining > 0)
                {
                    guild.Master = remaining;
                    guild.Members[remaining] = guild.Members[remaining] with { Grade = 1, Officer = false };
                }
                else book.Guilds.Remove(guild);
            }
            next.GuildRegistry = book;
            SaveFile(next);
            return new { characterId = charId, left = true, oldGuildId = oldGid };
        }
    }

    private GuildBook CloneGuildBook() =>
        JsonSerializer.Deserialize<GuildBook>(JsonSerializer.Serialize(_file.GuildRegistry ?? new GuildBook())) ?? new GuildBook();

    private static int GuildDisplayLevel(Guild g) => GuildClassOf(g) * 10 + GuildLevelOf(g);

    private static void EnsureGuildName(string name, GuildBook book, int keepId)
    {
        if (!Regex.IsMatch(name, @"^[\p{L}\p{Nd}]{2,12}$"))
            throw new InvalidDataException("公會名稱請用 2 至 12 個中文字或英數字。");
        if (book.Guilds.Any(g => g.Id != keepId && string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("已有同名公會。");
    }

    private static Guild BuildMaxGuild(int id, string name, int leaderCharId, string? notice, FileDb next)
    {
        string safeNotice = !string.IsNullOrWhiteSpace(notice) ? notice.Trim() : DefaultGuildNotice;
        if (safeNotice.Length > 80) safeNotice = DefaultGuildNotice;
        var g = new Guild
        {
            Id = id,
            Name = name,
            Master = leaderCharId,
            CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Notice = safeNotice,
            Introduction = safeNotice
        };
        ApplyMaxGuild(g);
        EnsureMember(g, next, leaderCharId, leader: true);
        return g;
    }

    private static void ApplyMaxGuild(Guild g)
    {
        g.GuardianLevel = 5;
        g.Experience = (ulong)GuildCN.Goals[^1];
        g.Funds = GuildCN.FundsCap[MaxGuildTier];
        g.PublicFunds = (uint)GuildCN.FundsCap[MaxGuildTier];
        g.GuildCrystal = (uint)MaxGuildCrystals;
        g.GuardianUpgradeEndsAt = 0;
        g.MemberCapacity = Math.Max(g.MemberCapacity, 300);
        if (g.GuildPoints < MaxGuildPoints) g.GuildPoints = MaxGuildPoints;
    }

    private static void EnsureMember(Guild g, FileDb next, int charId, bool leader)
    {
        var row = next.Characters.FirstOrDefault(c => c.Id == charId);
        string name = row?.Name ?? ("角色" + charId);
        g.Members[charId] = new Guild.Member(name, Officer: false, Grade: leader ? (byte)1 : (byte)4);
    }

    private static void LeaveOtherGuilds(GuildBook book, int charId, int keepId)
    {
        foreach (var g in book.Guilds)
        {
            if (g.Id == keepId) continue;
            if (!g.Members.Remove(charId)) continue;
            if (g.Master == charId)
            {
                int remaining = g.Members.Keys.FirstOrDefault();
                if (remaining > 0)
                {
                    g.Master = remaining;
                    g.Members[remaining] = g.Members[remaining] with { Grade = 1, Officer = false };
                }
            }
        }
        book.Guilds.RemoveAll(g => g.Members.Count == 0);
    }
}
