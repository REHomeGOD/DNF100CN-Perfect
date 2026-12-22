import sys, pathlib

fr_dir = pathlib.Path(sys.argv[1])

# 1. Program.cs: honor config.json PublicAddress, bind IPAddress.Any, start GmHttpHost
prog_p = fr_dir / "Program.cs"
prog = prog_p.read_text(encoding="utf-8")

old_ip = '''			int ipArg = Array.IndexOf(args, "--game-ip");
			if (ipArg >= 0 && args.ElementAtOrDefault(ipArg + 1) != "127.0.0.1")
				throw new ArgumentException("本地单机版只支持 127.0.0.1");
			appConfig.PublicAddress = IPAddress.Loopback.ToString();'''
new_ip = '''			int ipArg = Array.IndexOf(args, "--game-ip");
			if (ipArg >= 0 && !string.IsNullOrWhiteSpace(args.ElementAtOrDefault(ipArg + 1)))
				appConfig.PublicAddress = args[ipArg + 1].Trim();'''
assert old_ip in prog, "Program.cs IP block not found"
prog = prog.replace(old_ip, new_ip, 1)

old_listen = '		var listener = new TcpListener(IPAddress.Loopback, port);'
new_listen = '		var listener = new TcpListener(IPAddress.Any, port);'
assert old_listen in prog, "Program.cs Listen block not found"
prog = prog.replace(old_listen, new_listen, 1)

old_gm = '''			gm = new GmPipeHost(root, new GmApplication(store, game, log, root), log)
			{
				ProfileLogin = (pipe, payload) => SoloLogin.AuthorizeProfile(pipe, payload, store, pending)
			};
			gm.Start();'''
new_gm = '''			var gmApp = new GmApplication(store, game, log, root);
			gm = new GmPipeHost(root, gmApp, log)
			{
				ProfileLogin = (pipe, payload) => SoloLogin.AuthorizeProfile(pipe, payload, store, pending)
			};
			gm.Start();
			var gmHttp = new GmHttpHost(cfg.GmPort, store, gmApp, log);
			workers.Add(gmHttp.RunAsync(cts.Token));'''
assert old_gm in prog, "Program.cs GM block not found"
prog = prog.replace(old_gm, new_gm, 1)
prog_p.write_text(prog, encoding="utf-8")

# 2. AuthHttpHost.cs: bind IPAddress.Any on port 5052
auth_p = fr_dir / "AuthHttpHost.cs"
auth = auth_p.read_text(encoding="utf-8")
old_auth = '		_listener = new TcpListener(IPAddress.Loopback, Port);'
new_auth = '		_listener = new TcpListener(IPAddress.Any, Port);'
assert old_auth in auth, "AuthHttpHost.cs Listen block not found"
auth = auth.replace(old_auth, new_auth, 1)
auth_p.write_text(auth, encoding="utf-8")

# 3. CharStore.cs: keep native local-file backend (PostgresUp stays false),
#    auto-skip newbie tutorial on new + existing characters, and auto-join max-level guild.
cs_p = fr_dir / "CharStore.cs"
cs = cs_p.read_text(encoding="utf-8")

old_tut = '\t\t\ttutorial_finished = false,'
new_tut = '\t\t\ttutorial_finished = true,'
assert old_tut in cs, "CharStore.cs NewState tutorial_finished not found"
cs = cs.replace(old_tut, new_tut, 1)

old_ctor_end = '''\t\t\tif (_file.Accounts == null || _file.Characters == null)
\t\t\t\tthrow new InvalidDataException("存档内容不完整。" + _filePath);
\t\t}'''
new_ctor_end = '''\t\t\tif (_file.Accounts == null || _file.Characters == null)
\t\t\t\tthrow new InvalidDataException("存档内容不完整。" + _filePath);
\t\t}
\t\tEnsureStartupDefaults();'''
assert old_ctor_end in cs, "CharStore.cs ctor end not found"
cs = cs.replace(old_ctor_end, new_ctor_end, 1)

old_create_add = '''            next.NextCharId = id + 1;
            next.Characters.Add(charRow);
            SaveFile(next);'''
new_create_add = '''            next.NextCharId = id + 1;
            next.Characters.Add(charRow);
            EnsureCharInDefaultGuild(next, charRow);
            SaveFile(next);'''
assert old_create_add in cs, "CharStore.cs CreateCharacter block not found"
cs = cs.replace(old_create_add, new_create_add, 1)
cs_p.write_text(cs, encoding="utf-8")

# 4. GameServer.SoloLogin.cs: allow remote/LAN (non-loopback) players who logged in
#    via POST /auth/login (account+password+mac) to be bound by MAC in BindSolo,
#    and to resume via the one-use MAC channel-handoff ticket in BindChannel.
solo_p = fr_dir / "GameServer.SoloLogin.cs"
solo = solo_p.read_text(encoding="utf-8")
old_bind_solo = """        if (s.LoginRejected || !s.IsLoopback || s.Authed || s.Account != null || s.Selected != null ||
            _pending == null || !_pending.Take(s.LoginClient, report, requested, out var account, out var mac))"""
new_bind_solo = """        // Remote/LAN: no bridge process identity exists, so only the legacy MAC
        // report path (report != null) may bind a non-loopback connection.
        if (s.LoginRejected || (!s.IsLoopback && (report == null || s.LoginClient != null)) || s.Authed || s.Account != null || s.Selected != null ||
            _pending == null || !_pending.Take(s.LoginClient, report, requested, out var account, out var mac))"""
assert old_bind_solo in solo, "BindSolo loopback check not found"
solo = solo.replace(old_bind_solo, new_bind_solo, 1)

old_bind_ch = """        if (!s.IsLoopback || s.LoginRejected || s.Authed || s.Account != null || s.Selected != null ||
            _handoff == null) return false;"""
new_bind_ch = """        // Remote/LAN channel switches resume only through the MAC ticket.
        if ((!s.IsLoopback && string.IsNullOrEmpty(report)) || s.LoginRejected || s.Authed || s.Account != null || s.Selected != null ||
            _handoff == null) return false;"""
assert old_bind_ch in solo, "BindChannel loopback check not found"
solo = solo.replace(old_bind_ch, new_bind_ch, 1)
solo_p.write_text(solo, encoding="utf-8")

# 5. Write CharStore.Enhancements.cs (auto-skip tutorial, max-level guild & auto-join, GM helpers)
enh_cs = r'''#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal const string DefaultGuildName = "阿拉德公会";
    internal const string DefaultGuildNotice = "欢迎加入满级公会！";
    internal const int MaxGuildTier = 5;
    internal const int MaxGuildCrystals = 5000;

    internal void EnsureStartupDefaults()
    {
        lock (_gate)
        {
            if (PostgresUp || _file.Characters.Count == 0) return;
            var next = _file.StageRoster();
            bool changed = false;
            int tutFixed = 0;
            int guildJoined = 0;

            for (int i = 0; i < next.Characters.Count; i++)
            {
                var c = next.Characters[i];
                if (!IsTutorialFinished(c))
                {
                    next.Characters[i] = c with { StateJson = WithTutorialFinished(c.StateJson) };
                    tutFixed++;
                    changed = true;
                }
            }

            foreach (var c in next.Characters)
            {
                if (EnsureCharInDefaultGuild(next, c))
                {
                    guildJoined++;
                    changed = true;
                }
            }

            if (next.Guilds != null)
            {
                var charIds = next.Characters.Select(c => c.Id).ToHashSet();
                foreach (var gId in next.Guilds.Groups.Keys.ToArray())
                {
                    var g = next.Guilds.Groups[gId];
                    if (!charIds.Contains(g.Leader))
                    {
                        var replacement = next.Characters.FirstOrDefault(c =>
                            next.Guilds.People.TryGetValue(c.Id, out var pm) && pm.Guild == gId);
                        if (replacement != null)
                        {
                            next.Guilds.Groups[gId] = g with { Leader = replacement.Id };
                            changed = true;
                        }
                    }
                }
            }

            if (changed)
            {
                SaveFile(next);
                _log.Write($"startup-defaults applied: tutorialFixed={tutFixed} guildJoined={guildJoined} guilds={next.Guilds?.Groups.Count ?? 0}");
            }
        }
    }

    private static GuildGroup BuildMaxGuild(int id, string name, int leaderCharId, string? notice)
    {
        int nowUnix = checked((int)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        string safeNotice = !string.IsNullOrWhiteSpace(notice) && GuildCN.Line(notice.Trim(), 160)
            ? notice.Trim()
            : DefaultGuildNotice;
        return new GuildGroup(
            Id: id,
            Name: name,
            Leader: leaderCharId,
            Created: nowUnix,
            Notice: safeNotice,
            Xp: GuildCN.Goals[^1],
            Funds: GuildCN.FundsCap[MaxGuildTier],
            Crystals: MaxGuildCrystals,
            Tier: MaxGuildTier,
            Promotion: 0,
            Wins: 0
        );
    }

    private static bool EnsureCharInDefaultGuild(FileDb next, CharRow charRow)
    {
        var book = next.Guilds?.Copy() ?? GuildBook.Empty();
        if (book.People.TryGetValue(charRow.Id, out var existingMember) &&
            existingMember.Guild > 0 &&
            book.Groups.ContainsKey(existingMember.Guild))
        {
            return false;
        }

        GuildGroup target;
        if (book.Groups.Count == 0)
        {
            int newId = checked(book.Serial + 1);
            book = book with { Serial = newId };
            target = BuildMaxGuild(newId, DefaultGuildName, charRow.Id, DefaultGuildNotice);
            book.Groups[newId] = target;
        }
        else
        {
            target = book.Groups.Values.OrderBy(g => g.Id).First();
            if (!next.Characters.Any(c => c.Id == target.Leader))
            {
                target = target with { Leader = charRow.Id };
                book.Groups[target.Id] = target;
            }
        }

        var prev = book.People.GetValueOrDefault(charRow.Id) ?? new GuildMember();
        book.People[charRow.Id] = prev with { Guild = target.Id, Left = -1, SoloGoal = false };
        next.Guilds = book;
        return true;
    }

    internal object GmCharacterExtras(int charId)
    {
        lock (_gate)
        {
            var c = _file.Characters.FirstOrDefault(x => x.Id == charId);
            if (c == null) return new { tutorialFinished = false, guildId = 0, guildName = "", guildLevel = 0, gold = 0, cera = 0, fatigue = 0, fatigueLimit = 156 };
            int guildId = 0;
            string guildName = "";
            int guildLevel = 0;
            if (_file.Guilds is { } b &&
                b.People.TryGetValue(c.Id, out var pm) &&
                pm.Guild > 0 &&
                b.Groups.TryGetValue(pm.Guild, out var g))
            {
                guildId = g.Id;
                guildName = g.Name;
                guildLevel = GuildCN.Level(g);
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
            var book = _file.Guilds ?? GuildBook.Empty();
            var charMap = _file.Characters.ToDictionary(c => c.Id);
            var guilds = book.Groups.Values.OrderBy(g => g.Id).Select(g =>
            {
                var members = book.People
                    .Where(kv => kv.Value.Guild == g.Id && charMap.ContainsKey(kv.Key))
                    .Select(kv =>
                    {
                        var cr = charMap[kv.Key];
                        return new
                        {
                            characterId = cr.Id,
                            accountId = cr.AccountId,
                            name = cr.Name,
                            level = cr.Level,
                            isLeader = cr.Id == g.Leader,
                            points = kv.Value.Points,
                            monthly = kv.Value.Monthly
                        };
                    })
                    .OrderByDescending(m => m.isLeader)
                    .ThenBy(m => m.characterId)
                    .ToArray();
                charMap.TryGetValue(g.Leader, out var leaderRow);
                return new
                {
                    id = g.Id,
                    name = g.Name,
                    level = GuildCN.Level(g),
                    tier = g.Tier,
                    tierName = g.Tier >= 1 && g.Tier < GuildCN.Tiers.Length ? GuildCN.Tiers[g.Tier] : "",
                    xp = g.Xp,
                    maxXp = GuildCN.Goals[^1],
                    funds = g.Funds,
                    maxFunds = GuildCN.FundsCap[MaxGuildTier],
                    crystals = g.Crystals,
                    maxCrystals = MaxGuildCrystals,
                    notice = g.Notice,
                    leaderId = g.Leader,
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
            var next = _file.StageRoster();
            var book = next.Guilds?.Copy() ?? GuildBook.Empty();
            if (next.Characters.Count == 0)
                throw new InvalidDataException("目前尚未建立任何角色，請先在遊戲內建立至少一個角色後再建立公會。");

            GuildGroup target;
            if (guildId is int gid && book.Groups.TryGetValue(gid, out var found))
            {
                target = found;
            }
            else if (book.Groups.Count > 0)
            {
                target = book.Groups.Values.OrderBy(g => g.Id).First();
            }
            else
            {
                int newId = checked(book.Serial + 1);
                book = book with { Serial = newId };
                int initialLeader = leaderCharId is int lid && next.Characters.Any(c => c.Id == lid)
                    ? lid
                    : next.Characters[0].Id;
                string gName = !string.IsNullOrWhiteSpace(newName) ? newName.Trim() : DefaultGuildName;
                if (!GuildCN.ValidName(gName))
                    throw new InvalidDataException("公會名稱請用 2 至 8 個中文字或 2 至 16 個英數字。");
                target = BuildMaxGuild(newId, gName, initialLeader, newNotice);
                book.Groups[newId] = target;
            }

            if (!string.IsNullOrWhiteSpace(newName))
            {
                string trimmed = newName.Trim();
                if (!GuildCN.ValidName(trimmed))
                    throw new InvalidDataException("公會名稱請用 2 至 8 個中文字或 2 至 16 個英數字。");
                if (book.Groups.Values.Any(g => g.Id != target.Id && string.Equals(g.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("已有同名公會。");
                target = target with { Name = trimmed };
            }

            if (newNotice != null)
            {
                string trimmedNotice = newNotice.Trim();
                if (trimmedNotice.Length > 0 && !GuildCN.Line(trimmedNotice, 160))
                    throw new InvalidDataException("公會公告最多 80 個中文字。");
                target = target with { Notice = trimmedNotice };
            }

            if (leaderCharId is int reqLeader && reqLeader > 0)
            {
                if (!next.Characters.Any(c => c.Id == reqLeader))
                    throw new InvalidDataException($"找不到會長角色 ID={reqLeader}。");
                target = target with { Leader = reqLeader };
            }
            else if (!next.Characters.Any(c => c.Id == target.Leader))
            {
                target = target with { Leader = next.Characters[0].Id };
            }

            target = target with
            {
                Tier = MaxGuildTier,
                Xp = GuildCN.Goals[^1],
                Funds = GuildCN.FundsCap[MaxGuildTier],
                Crystals = MaxGuildCrystals,
                Promotion = 0
            };
            book.Groups[target.Id] = target;

            // Ensure leader is a member of this guild
            var leaderPrev = book.People.GetValueOrDefault(target.Leader) ?? new GuildMember();
            book.People[target.Leader] = leaderPrev with { Guild = target.Id, Left = -1, SoloGoal = false };

            int joined = 0;
            if (joinAllChars)
            {
                foreach (var c in next.Characters)
                {
                    var pm = book.People.GetValueOrDefault(c.Id) ?? new GuildMember();
                    if (pm.Guild != target.Id)
                    {
                        book.People[c.Id] = pm with { Guild = target.Id, Left = -1, SoloGoal = false };
                        joined++;
                    }
                }
            }

            next.Guilds = book;
            SaveFile(next);
            return new { guildId = target.Id, name = target.Name, level = GuildCN.Level(target), tier = target.Tier, funds = target.Funds, crystals = target.Crystals, joined };
        }
    }

    internal object GmGuildCreateMax(string name, int leaderCharId, string? notice)
    {
        lock (_gate)
        {
            string trimmed = (name ?? "").Trim();
            if (!GuildCN.ValidName(trimmed))
                throw new InvalidDataException("公會名稱請用 2 至 8 個中文字或 2 至 16 個英數字。");
            var next = _file.StageRoster();
            if (!next.Characters.Any(c => c.Id == leaderCharId))
                throw new InvalidDataException($"找不到角色 ID={leaderCharId}。");
            var book = next.Guilds?.Copy() ?? GuildBook.Empty();
            if (book.Groups.Values.Any(g => string.Equals(g.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("公會名稱已被使用。");

            int newId = checked(book.Serial + 1);
            book = book with { Serial = newId };
            var g = BuildMaxGuild(newId, trimmed, leaderCharId, notice);
            book.Groups[newId] = g;
            var prev = book.People.GetValueOrDefault(leaderCharId) ?? new GuildMember();
            book.People[leaderCharId] = prev with { Guild = newId, Left = -1, SoloGoal = false };
            next.Guilds = book;
            SaveFile(next);
            return new { guildId = g.Id, name = g.Name, level = GuildCN.Level(g), leaderId = leaderCharId };
        }
    }

    internal object GmGuildJoin(int charId, int? guildId)
    {
        lock (_gate)
        {
            var next = _file.StageRoster();
            var cr = next.Characters.FirstOrDefault(c => c.Id == charId)
                ?? throw new InvalidDataException($"找不到角色 ID={charId}。");
            var book = next.Guilds?.Copy() ?? GuildBook.Empty();
            GuildGroup target;
            if (guildId is int gid && book.Groups.TryGetValue(gid, out var found))
                target = found;
            else if (book.Groups.Count > 0)
                target = book.Groups.Values.OrderBy(g => g.Id).First();
            else
            {
                int newId = checked(book.Serial + 1);
                book = book with { Serial = newId };
                target = BuildMaxGuild(newId, DefaultGuildName, cr.Id, DefaultGuildNotice);
                book.Groups[newId] = target;
            }
            var prev = book.People.GetValueOrDefault(cr.Id) ?? new GuildMember();
            book.People[cr.Id] = prev with { Guild = target.Id, Left = -1, SoloGoal = false };
            next.Guilds = book;
            SaveFile(next);
            return new { characterId = cr.Id, guildId = target.Id, guildName = target.Name };
        }
    }

    internal object GmGuildLeave(int charId)
    {
        lock (_gate)
        {
            var next = _file.StageRoster();
            var book = next.Guilds?.Copy();
            if (book == null || !book.People.TryGetValue(charId, out var pm) || pm.Guild == 0)
                return new { characterId = charId, left = false };
            int oldGid = pm.Guild;
            book.People[charId] = pm with { Guild = 0, Left = -1, SoloGoal = false, Memo = "" };
            if (book.Groups.TryGetValue(oldGid, out var g) && g.Leader == charId)
            {
                var remaining = book.People.Where(kv => kv.Value.Guild == oldGid && kv.Key != charId).Select(kv => kv.Key).FirstOrDefault();
                if (remaining > 0)
                    book.Groups[oldGid] = g with { Leader = remaining };
                else
                    book.Groups.Remove(oldGid);
            }
            next.Guilds = book;
            SaveFile(next);
            return new { characterId = charId, left = true, oldGuildId = oldGid };
        }
    }
}
'''
(fr_dir / "CharStore.Enhancements.cs").write_text(enh_cs, encoding="utf-8")

print("All patches applied cleanly (Program.cs, AuthHttpHost.cs, CharStore.cs + Enhancements, GameServer.SoloLogin.cs).")
