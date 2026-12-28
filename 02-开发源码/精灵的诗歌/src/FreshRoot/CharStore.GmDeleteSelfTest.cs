#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    // GM 徹底刪除角色：拒絕條件、殘留清理、名稱與 ID 釋出。使用暫存資料夾，不碰正式 state。
    internal static string GmDeleteSelfTest()
    {
        int checks = 0;
        var failed = new List<string>();
        void Check(bool ok, string name) { checks++; if (!ok) failed.Add(name); }
        string dir = Path.Combine(Path.GetTempPath(), "character-delete-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new CharStore(new AppConfig(), new FileLog(dir), dir);
            bool Refused(int id, string name)
            {
                var before = store._file;
                try { store.GmDeleteCharacter(id, name); return false; }
                catch (InvalidDataException) { return ReferenceEquals(before, store._file); }
            }
            store.CreateAccount("one", "p"); store.CreateAccount("two", "p");
            var lead = store.CreateCharacter("one", "lead", 0, 0)!;
            var gone = store.CreateCharacter("one", "gone", 0, 1)!;
            var other = store.CreateCharacter("two", "other", 0, 0)!;
            Check(store._file.Guilds!.People[gone.Id].Guild > 0, "auto-guild");
            Check(!store.DeleteCharacter("one", gone.Id), "game-delete-still-guild-blocked");
            Check(Refused(lead.Id, "lead"), "leader-refused");
            Check(Refused(gone.Id, "wrong"), "name-mismatch-refused");
            Check(Refused(999, "gone"), "missing-refused");

            var seeded = store._file.Stage();
            var group = seeded.Guilds!.Groups.Values.Single();
            seeded.Guilds = seeded.Guilds.Copy();
            seeded.Guilds.Groups[group.Id] = group with { SmallGroups =
                [new(1, "a", "", "", lead.Id, [lead.Id, gone.Id]), new(2, "b", "", "", gone.Id, [gone.Id, other.Id])] };
            seeded.SocialAccounts = new()
            {
                ["one"] = new(null, new() { [gone.Id] = 5, [lead.Id] = 6 }, new() { [gone.Id] = [other.Id], [lead.Id] = [gone.Id, other.Id] }),
                ["two"] = new(null, null, new() { [other.Id] = [gone.Id] }),
            };
            seeded.RosterOrders = new() { ["one"] = new([gone.Id, lead.Id], new() { [1] = gone.Id }) };
            seeded.PcRoomClaims = new() { ["one"] = new("20260101", RentalCharacters: [gone.Id, lead.Id]) };
            var song = new BladeSongState { AccountId = "one", Revision = 4, CharId = gone.Id, ClaimedLevelReward = 40, FirstRewardSent = true,
                GrowthEntryDay = "20260101", AdditionalCharacters = new() { [lead.Id] = new() { AccountId = "one", CharId = lead.Id } } };
            song.Mission(3).Progress = 9;
            seeded.BladeSong = new() { ["one"] = song };
            store.SaveFile(seeded);
            int people = seeded.Guilds.People.Count;

            var (row, free) = store.GmDeleteCharacter(gone.Id, "gone");
            var now = store._file;
            Check(row.Id == gone.Id && free, "deleted");
            Check(store.FindCharacter(gone.Id) == null && now.Characters.Count == 2, "row-gone");
            Check(now.Guilds!.People.Count == people - 1 && !now.Guilds.People.ContainsKey(gone.Id), "guild-member-gone");
            var kept = now.Guilds.Groups[group.Id];
            Check(kept.Leader == lead.Id && kept with { SmallGroups = null } == group with { SmallGroups = null }, "guild-kept");
            Check(kept.SmallGroups!.Length == 1 && kept.SmallGroups[0].Members.SequenceEqual([lead.Id]), "small-groups");
            Check(now.SocialAccounts.Values.All(a => a.Friends?.Any(p => p.Key == gone.Id || p.Value.Contains(gone.Id)) != true &&
                a.Standing?.ContainsKey(gone.Id) != true), "social-gone");
            Check(now.SocialAccounts["one"].Friends![lead.Id].SequenceEqual([other.Id]) && now.SocialAccounts["one"].Standing![lead.Id] == 6, "social-kept");
            Check(now.RosterOrders!["one"].Favorites.Count == 0 && now.RosterOrders["one"].Ordinary.SequenceEqual([lead.Id]), "roster-order");
            Check(now.PcRoomClaims["one"].RentalCharacters!.SequenceEqual([lead.Id]), "pc-room");
            var left = store.GetBladeSong("one");
            Check(left.CharId == 0 && left.ClaimedLevelReward == 0 && left.Mission(3).Progress == 0 && left.Revision == 5, "blade-song-reset");
            Check(left.FirstRewardSent && left.GrowthEntryDay == "20260101" && left.AdditionalCharacters!.ContainsKey(lead.Id), "blade-song-account-kept");
            Check(Directory.GetFiles(Path.Combine(dir, "state", "gm-backups"), $"character-{gone.Id}.*.json").Length == 1, "copy-written");
            Check(Refused(gone.Id, "gone"), "second-delete-refused");

            // 未釋出前不可重用；釋出後先用舊 ID，再回到原本的序號。
            var third = store.CreateCharacter("two", "gone", 0, 1)!;
            Check(third.Id == 4, "name-free-id-held");
            store.ReleaseDeletedCharacterId(gone.Id); store.ReleaseDeletedCharacterId(gone.Id);
            store.ReleaseDeletedCharacterId(lead.Id);
            Check(store._file.FreedCharIds!.SequenceEqual([gone.Id]), "release-once-live-refused");
            store.FlushPendingSave();
            store = new CharStore(new AppConfig(), new FileLog(dir), dir);
            store.InitializeDb();
            var reused = store.CreateCharacter("two", "again", 0, 2)!;
            Check(reused.Id == gone.Id && reused.AccountId == "two" && store._file.FreedCharIds == null, "id-reused-after-restart");
            Check(store.CreateCharacter("two", "last", 0, 3)!.Id == 5, "serial-continues");
            Check(store._file.Characters.Select(c => c.Id).Distinct().Count() == store._file.Characters.Count, "ids-unique");
            store.FlushPendingSave();
        }
        finally { Directory.Delete(dir, true); }
        return failed.Count == 0 ? $"character-delete-selftest PASS checks={checks}" : "character-delete-selftest FAIL " + string.Join(",", failed);
    }
}
