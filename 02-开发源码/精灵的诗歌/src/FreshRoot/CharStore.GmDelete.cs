#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

public sealed partial class CharStore
{
    // GM 徹底刪除角色。與遊戲內刪角的差別：一般會員自動退出公會、清掉活動登記與
    // 所有以角色 ID 為鍵的紀錄，之後角色 ID 可再分配。帳號級資料（點券、帳號倉庫、
    // 冒險團累計經驗）保留，與遊戲內刪角一致。
    // 會長不在此處理：不替玩家決定由誰接任，請先轉讓。
    internal (CharRow Row, bool IdFree) GmDeleteCharacter(int id, string name)
    {
        lock (_gate)
        {
            if (PostgresUp) throw new InvalidDataException("資料庫模式不支援刪除角色。");
            int index = _file.Characters.FindIndex(c => c.Id == id);
            if (index < 0) throw new InvalidDataException("找不到角色 ID=" + id + "，可能已被刪除，請重新整理。");
            var row = _file.Characters[index];
            if (_file.Characters.Count(c => c.Id == id) != 1)
                throw new InvalidDataException("角色 ID=" + id + " 重複，已取消刪除。");
            if (row.Name != name) throw new InvalidDataException("角色名稱與目前存檔不符，請重新整理後再試。");
            if (_file.Guilds?.Groups.Values.FirstOrDefault(g => g.Leader == id) is { } led)
                throw new InvalidDataException($"{name} 是公會「{led.Name}」的會長，請先把會長轉讓給其他成員再刪除。");
            if (WeddingDeleteBlocked(row))
                throw new InvalidDataException(name + " 仍有婚約，請先在遊戲內退婚再刪除。");

            var next = _file.StageRoster();
            next.AdventureAccounts = new(_file.AdventureAccounts)
            {
                [row.AccountId] = RetainedAdventureContribution(row)
            };
            if (!StageWeddingRemoval(next, row)) throw new InvalidDataException("婚姻資料無法核對，已取消刪除。");
            DropGuildLedger(next, id);
            if (next.Guilds is { } book)
                foreach (var group in book.Groups.Values.ToArray())
                    book.Groups[group.Id] = SmallGroupDeparted(group, id);
            DropCharacterOptions(next, row);
            RemoveRosterPosition(next, row);
            StageSocialRemoval(next, id);
            StageBladeSongRemoval(next, row);
            if (next.PcRoomClaims.GetValueOrDefault(row.AccountId) is { RentalCharacters: { } rented } claim &&
                rented.Contains(id))
                next.PcRoomClaims = new(next.PcRoomClaims)
                {
                    [row.AccountId] = claim with { RentalCharacters = rented.Where(c => c != id).ToArray() }
                };
            next.Characters.RemoveAt(index);
            // 婚姻對象的紀念資料仍指向這個 ID，再分配會讓新角色被誤認。
            bool idFree = !next.Characters.Any(c => c.AccountId == row.AccountId &&
                c.StateJson.Contains("\"wedding_", StringComparison.Ordinal));

            WriteDeletedCharacterCopy(row);
            SaveFile(next);
            return (row, idFree);
        }
    }

    // 主檔與附檔的殘留都清完後才呼叫，中途失敗時這個 ID 只是不再使用。
    internal void ReleaseDeletedCharacterId(int id)
    {
        lock (_gate)
        {
            if (id is <= 0 or > ushort.MaxValue || _file.Characters.Any(c => c.Id == id) ||
                _file.FreedCharIds?.Contains(id) == true) return;
            var next = _file.Stage();
            next.FreedCharIds = [.. _file.FreedCharIds ?? [], id];
            SaveFile(next);
        }
    }

    private static int TakeFreedCharacterId(FileDb next)
    {
        if (next.FreedCharIds is not { Count: > 0 } freed) return 0;
        var live = next.Characters.Select(c => c.Id).ToHashSet();
        var usable = freed.Where(id => id is > 0 and <= ushort.MaxValue && !live.Contains(id)).Order().ToList();
        int taken = usable.FirstOrDefault();
        if (usable.Count > 0) usable.RemoveAt(0);
        next.FreedCharIds = usable.Count == 0 ? null : usable;
        return taken;
    }

    // 刪除前留一份該角色的完整資料，誤刪時可人工救回。寫不出來就不刪。
    private void WriteDeletedCharacterCopy(CharRow row)
    {
        string dir = Path.Combine(StateDir, "gm-backups");
        Directory.CreateDirectory(dir);
        var copy = new
        {
            deletedAt = DateTimeOffset.Now, character = row,
            guild = _file.Guilds?.People.GetValueOrDefault(row.Id),
            bladeSong = _file.BladeSong.GetValueOrDefault(row.AccountId),
        };
        File.WriteAllText(Path.Combine(dir, $"character-{row.Id}.{DateTime.Now:yyyyMMdd-HHmmss-fff}.json"),
            JsonSerializer.Serialize(copy));
    }

    private static void StageSocialRemoval(FileDb next, int id)
    {
        var edited = new Dictionary<string, SocialAccount>(next.SocialAccounts);
        foreach (var (account, data) in next.SocialAccounts)
            edited[account] = data with
            {
                Standing = data.Standing?.Where(p => p.Key != id).ToDictionary(),
                Friends = data.Friends?.Where(p => p.Key != id)
                    .ToDictionary(p => p.Key, p => p.Value.Where(f => f != id).ToArray()),
            };
        next.SocialAccounts = edited;
    }

    // 帳號共用的次數、徽章兌換與已領首獎保留，只清掉這個角色的登記與任務進度。
    private static void StageBladeSongRemoval(FileDb next, CharRow row)
    {
        if (next.BladeSong.GetValueOrDefault(row.AccountId) is not { } saved) return;
        var song = CopyBladeSong(saved);
        bool changed = song.AdditionalCharacters?.Remove(row.Id) == true;
        if (song.CharId == row.Id)
        {
            song = new BladeSongState
            {
                AccountId = song.AccountId, Revision = song.Revision,
                AdditionalCharacters = song.AdditionalCharacters,
                FirstRewardSent = song.FirstRewardSent, GuidePreference = song.GuidePreference,
                GrowthEntryDay = song.GrowthEntryDay, GrowthEntries = song.GrowthEntries,
                TrainLevel = song.TrainLevel, TrainExp = song.TrainExp, BadgeExchanges = song.BadgeExchanges,
            };
            changed = true;
        }
        if (!changed) return;
        NormalizeBladeSong(song);
        song.Revision = checked(song.Revision + 1);
        next.BladeSong = new(next.BladeSong) { [row.AccountId] = song };
    }
}
