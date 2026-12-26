#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FreshRoot;

// GM 熱更新補齊：工作台（GMWorkbench）過去靠停服改文件做的操作，
// 在進程內用同一套存檔模型實現，語意與工作台離線版一致：
//   guild-max / guild-create / guild-join / guild-leave（滿級公會）
//   疲勞 set（含 999 抬上限）
//   workbench-characters / guild-status（帶在線標記的面板讀取形狀）
// 全部在 _gate 內改 _file 並 SaveFile，與遊戲內寫入同一條持久化路徑。
public sealed partial class CharStore
{
    private const string GmDefaultGuildName = "阿拉德公会";
    private const string GmDefaultGuildNotice = "欢迎加入满级公会！";

    private static int GmPInt(JsonElement p, string key, int fallback = 0) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(key, out var v)
        && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : fallback;

    private static string? GmPStr(JsonElement p, string key) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(key, out var v)
        && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // 疲勞直接設值（工作台 set 語意）：超過上限時抬上限保留數值，
    // 每日刷新按新上限回滿。回傳更新後的行。
    internal CharRow? GmSetFatigueExact(string accountId, int charId, int target)
    {
        if (target < 0 || target > 65535)
            throw new InvalidDataException("疲勞必須是 0 到 65535。");
        return MutateState(accountId, charId, st =>
        {
            var root = JsonNode.Parse(NormalizeFatigueState(st, DateTimeOffset.UtcNow))!.AsObject();
            int limit = root["fatigue_limit"]?.GetValue<int>() ?? 156;
            if (target > limit) root["fatigue_limit"] = target;
            root["fatigue"] = target;
            root["fatigue_day"] = FatigueDay(DateTimeOffset.UtcNow);
            return root.ToJsonString();
        });
    }

    // ---- 面板讀取形狀（在線標記由 GameServer 提供）----------------------

    internal object GmWorkbenchCharacters(Func<int, (bool Online, bool InTown)> presence)
    {
        lock (_gate)
        {
            var book = _file.Guilds;
            return _file.Characters
                .OrderBy(c => c.AccountId).ThenBy(c => c.Slot)
                .Select(c =>
                {
                    GuildGroup? g = null;
                    if (book != null && book.People.TryGetValue(c.Id, out var m)
                        && m.Guild > 0)
                        book.Groups.TryGetValue(m.Guild, out g);
                    var (online, inTown) = presence(c.Id);
                    return new
                    {
                        characterId = c.Id,
                        accountId = c.AccountId,
                        name = c.Name,
                        level = c.Level,
                        job = c.Job,
                        growType = (int)GetGrowType(c),
                        online,
                        inTown,
                        tutorialFinished = IsTutorialFinished(c),
                        guildId = g?.Id ?? 0,
                        guildName = g?.Name ?? "",
                        guildLevel = g == null ? 0 : GuildCN.Level(g),
                        gold = GetGold(c),
                        cera = GetCera(c),
                        fatigue = GetFatigue(c),
                        fatigueLimit = GetFatigueLimit(c),
                        duelGrade = GetDuel(c).Grade,
                        duelWinPoint = GetDuel(c).WinPoint,
                        duelWins = GetDuel(c).Wins,
                    };
                }).ToArray();
        }
    }

    internal object GmGuildStatus()
    {
        lock (_gate)
        {
            var book = _file.Guilds;
            var charMap = _file.Characters.ToDictionary(c => c.Id);
            var guilds = new List<object>();
            if (book != null)
            {
                foreach (var g in book.Groups.Values.OrderBy(g => g.Id))
                {
                    var members = book.People
                        .Where(kv => kv.Value.Guild == g.Id && charMap.ContainsKey(kv.Key))
                        .Select(kv =>
                        {
                            var cr = charMap[kv.Key];
                            return new
                            {
                                characterId = kv.Key,
                                accountId = cr.AccountId,
                                name = cr.Name,
                                level = cr.Level,
                                isLeader = kv.Key == g.Leader,
                                grade = kv.Key == g.Leader ? 1
                                    : kv.Value.Grade is >= 2 and <= 4 ? kv.Value.Grade : 4,
                                points = kv.Value.Points,
                                monthly = kv.Value.Monthly,
                            };
                        })
                        .OrderByDescending(m => m.isLeader)
                        .ThenBy(m => m.characterId)
                        .ToArray();
                    guilds.Add(new
                    {
                        id = g.Id,
                        name = g.Name,
                        level = GuildCN.Level(g),
                        tier = g.Tier,
                        tierName = g.Tier >= 1 && g.Tier < GuildCN.Tiers.Length
                            ? GuildCN.Tiers[g.Tier] : "",
                        xp = g.Xp,
                        maxXp = GuildCN.Goals[^1],
                        funds = g.Funds,
                        maxFunds = 10000000,
                        crystals = g.Crystals,
                        maxCrystals = 25000,
                        notice = g.Notice,
                        leaderId = g.Leader,
                        leaderName = charMap.TryGetValue(g.Leader, out var lr) ? lr.Name : "",
                        memberCount = members.Length,
                        members,
                    });
                }
            }
            return new
            {
                defaultGuildName = GmDefaultGuildName,
                maxLevel = 50,
                maxTier = 5,
                maxXp = GuildCN.Goals[^1],
                maxFunds = 10000000,
                maxCrystals = 25000,
                guilds = guilds.ToArray(),
            };
        }
    }

    // ---- 公會寫入（語意同工作台離線版 Guild*Op）-------------------------

    private static void GmEnsureGuildName(string name, GuildBook book, int keepId)
    {
        if (!Regex.IsMatch(name ?? "", @"^[\p{L}\p{Nd}]{2,12}$"))
            throw new InvalidDataException("公會名稱請用 2 至 12 個中文字或英數字。");
        foreach (var g in book.Groups.Values)
            if (g.Id != keepId
                && string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("已有同名公會。");
    }

    private static GuildGroup GmMaxGuildGroup(int id, string name, int leader, string? notice) =>
        new(id, name, leader, (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            string.IsNullOrWhiteSpace(notice) ? GmDefaultGuildNotice : notice.Trim(),
            GuildCN.Goals[^1], 10000000, 25000, 5, 0, 0);

    private static GuildGroup GmApplyMax(GuildGroup g) =>
        g with { Tier = 5, Xp = GuildCN.Goals[^1], Funds = 10000000, Crystals = 25000, Promotion = 0 };

    private static void GmEnsureMember(GuildBook book, int charId, int guildId)
    {
        book.People[charId] = book.People.TryGetValue(charId, out var m)
            ? m with { Guild = guildId, Left = -1 }
            : new GuildMember(Guild: guildId);
    }

    // 在 _gate 內執行：mutate 改副本 book，回傳 API data；成功才 SaveFile。
    private object GmGuildEdit(Func<GuildBook, List<CharRow>, object> mutate)
    {
        lock (_gate)
        {
            var book = _file.Guilds?.Copy() ?? GuildBook.Empty();
            PendingGuildSerial = book.Serial;
            object data = mutate(book, _file.Characters);
            if (PendingGuildSerial != book.Serial)
                book = book with { Serial = PendingGuildSerial };
            var next = _file.Stage();
            next.Guilds = book;
            SaveFile(next);
            return data;
        }
    }

    internal object GmGuildMax(JsonElement p)
    {
        int guildId = GmPInt(p, "guildId");
        string? name = GmPStr(p, "name");
        string? notice = GmPStr(p, "notice");
        int leader = GmPInt(p, "leaderCharId");
        bool joinAll = !(p.ValueKind == JsonValueKind.Object
                         && p.TryGetProperty("joinAll", out var j)
                         && j.ValueKind == JsonValueKind.False);
        return GmGuildEdit((book, chars) =>
        {
            if (chars.Count == 0)
                throw new InvalidDataException("目前尚未建立任何角色，請先在遊戲內建立至少一個角色後再建立公會。");
            GuildGroup target;
            if (guildId > 0)
            {
                if (!book.Groups.TryGetValue(guildId, out target!))
                    throw new InvalidDataException("找不到公會 ID=" + guildId + "。");
            }
            else if (book.Groups.Count > 0)
            {
                target = book.Groups.Values.OrderBy(g => g.Id).First();
            }
            else
            {
                int initialLeader = leader > 0 && chars.Any(c => c.Id == leader)
                    ? leader : chars[0].Id;
                string gName = !string.IsNullOrWhiteSpace(name) ? name.Trim() : GmDefaultGuildName;
                GmEnsureGuildName(gName, book, 0);
                int id = book.Serial + 1;
                target = GmMaxGuildGroup(id, gName, initialLeader, notice);
                book.Groups[id] = target;
                PendingGuildSerial = id;
            }
            if (!string.IsNullOrWhiteSpace(name))
            {
                string trimmed = name.Trim();
                GmEnsureGuildName(trimmed, book, target.Id);
                target = target with { Name = trimmed };
            }
            if (notice != null)
            {
                string trimmedNotice = notice.Trim();
                if (trimmedNotice.Length > 80)
                    throw new InvalidDataException("公會公告最多 80 個中文字。");
                target = target with { Notice = trimmedNotice };
            }
            if (leader > 0)
            {
                if (!chars.Any(c => c.Id == leader))
                    throw new InvalidDataException("找不到會長角色 ID=" + leader + "。");
                target = target with { Leader = leader };
            }
            else if (!chars.Any(c => c.Id == target.Leader))
            {
                target = target with { Leader = chars[0].Id };
            }
            target = GmApplyMax(target);
            book.Groups[target.Id] = target;
            GmEnsureMember(book, target.Leader, target.Id);
            int joined = 0;
            if (joinAll)
            {
                foreach (var c in chars)
                {
                    if (book.People.TryGetValue(c.Id, out var m) && m.Guild == target.Id)
                        continue;
                    GmEnsureMember(book, c.Id, target.Id);
                    joined++;
                }
            }
            return new
            {
                guildId = target.Id,
                name = target.Name,
                level = GuildCN.Level(target),
                tier = target.Tier,
                funds = target.Funds,
                crystals = target.Crystals,
                joined,
            };
        });
    }

    // GuildBook 是 record，Serial 不可變；GmGuildEdit 在 _gate 內串行執行，
    // 用此欄位把新建公會的 Serial 帶回存檔（同鎖內讀寫，無競態）。
    private int PendingGuildSerial;

    internal object GmGuildCreate(JsonElement p)
    {
        string name = (GmPStr(p, "name") ?? "").Trim();
        int leader = GmPInt(p, "leaderCharId");
        string? notice = GmPStr(p, "notice");
        return GmGuildEdit((book, chars) =>
        {
            if (!chars.Any(c => c.Id == leader))
                throw new InvalidDataException("找不到角色 ID=" + leader + "。");
            GmEnsureGuildName(name, book, 0);
            int id = book.Serial + 1;
            PendingGuildSerial = id;
            var g = GmMaxGuildGroup(id, name, leader, notice);
            book.Groups[id] = g;
            GmEnsureMember(book, leader, id);
            return new { guildId = id, name, level = GuildCN.Level(g), leaderId = leader };
        });
    }

    internal object GmGuildJoin(JsonElement p)
    {
        int charId = GmPInt(p, "characterId");
        int guildId = GmPInt(p, "guildId");
        return GmGuildEdit((book, chars) =>
        {
            if (!chars.Any(c => c.Id == charId))
                throw new InvalidDataException("找不到角色 ID=" + charId + "。");
            GuildGroup target;
            if (guildId > 0)
            {
                if (!book.Groups.TryGetValue(guildId, out target!))
                    throw new InvalidDataException("找不到公會 ID=" + guildId + "。");
            }
            else if (book.Groups.Count > 0)
            {
                target = book.Groups.Values.OrderBy(g => g.Id).First();
            }
            else
            {
                int id = book.Serial + 1;
                PendingGuildSerial = id;
                target = GmMaxGuildGroup(id, GmDefaultGuildName, charId, GmDefaultGuildNotice);
                book.Groups[id] = target;
            }
            GmEnsureMember(book, charId, target.Id);
            return new { characterId = charId, guildId = target.Id, guildName = target.Name };
        });
    }

    internal object GmGuildLeave(JsonElement p)
    {
        int charId = GmPInt(p, "characterId");
        return GmGuildEdit((book, chars) =>
        {
            if (!book.People.TryGetValue(charId, out var m) || m.Guild <= 0)
                return new { characterId = charId, left = false };
            long gid = m.Guild;
            // 服務日戳記：與遊戲內退會一致，重新加入冷卻照常生效。
            int today = GuildCN.Period(DateTimeOffset.UtcNow).Day;
            book.People[charId] = m with { Guild = 0, Left = today };
            if (book.Groups.TryGetValue((int)gid, out var g) && g.Leader == charId)
            {
                int remaining = book.People
                    .Where(kv => kv.Value.Guild == gid)
                    .Select(kv => kv.Key)
                    .FirstOrDefault(cid => cid > 0);
                if (remaining > 0) book.Groups[g.Id] = g with { Leader = remaining };
                else book.Groups.Remove(g.Id);
            }
            return new { characterId = charId, left = true, oldGuildId = gid };
        });
    }

    // GM member grade (reliable entry while the in-game right-click
    // "adjust grade" item does not render): grade 2 vice, 3 elite,
    // 4 member; the leader stays grade 1 and cannot be demoted here.
    // Works for offline members.
    internal object GmGuildGrade(JsonElement p)
    {
        int charId = GmPInt(p, "characterId");
        int grade = GmPInt(p, "grade");
        if (grade is < 2 or > 4)
            throw new InvalidDataException("等級請選 2 副會長、3 資深會員或 4 普通會員。");
        return GmGuildEdit((book, chars) =>
        {
            var target = chars.FirstOrDefault(c => c.Id == charId)
                ?? throw new InvalidDataException("找不到角色 ID=" + charId + "。");
            if (!book.People.TryGetValue(charId, out var m) || m.Guild <= 0
                || !book.Groups.TryGetValue(m.Guild, out var g))
                throw new InvalidDataException(target.Name + " 不在任何公會。");
            if (g.Leader == charId)
                throw new InvalidDataException("會長等級固定，請先在遊戲內轉讓會長。");
            book.People[charId] = m with { Grade = grade };
            return new { characterId = charId, name = target.Name, guildId = g.Id, grade };
        });
    }
}
