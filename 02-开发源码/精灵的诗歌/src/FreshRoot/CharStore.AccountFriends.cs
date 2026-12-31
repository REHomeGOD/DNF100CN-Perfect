#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// Adventure-group (account) friends, C1431-1435 / C1675 / N1363-1366 /
// N1690. Protocol fields were checked against the client handlers and
// senders in DNF.exe (see done/039 result for addresses); the storage
// and rules here are written against this server's own account save:
// one _gate lock, one staged FileDb snapshot, both accounts' records
// replaced in the same SaveFile, so a pair either both change or
// neither does. There is no per-account lock to order, so two accounts
// adding each other at the same time cannot deadlock; the second
// request simply sees the first one's pending request.
public sealed partial class CharStore
{
    internal const byte AccountFriendStateFriend = 1;
    internal const byte AccountFriendStateIncoming = 2;
    internal const byte AccountFriendStateOutgoing = 3;
    internal const int AccountFriendLimit = 100;
    internal const int AccountFriendRequestLimit = 50;
    internal const long AccountFriendRequestLifetime = 7L * 24 * 3600;

    // State is from the owning account's point of view. Memo and Group
    // are the owner's private filing of the peer; Message is the text
    // the requester wrote, kept on both sides so either list can show
    // it. Expires is a unix time for pending requests, 0 for friends.
    internal sealed record AccountFriendContact(string Account, byte State, byte Group,
        string Memo, string Message, long Expires);
    internal sealed record AccountFriendGroup(byte Icon, string Name);
    internal sealed record AccountFriendRow(string Account, string AdventureName,
        CharRow? Character, byte Group, string Memo, long LastSeen);
    internal sealed record AccountFriendRequestRow(bool Sent, string AdventureName,
        string Message, long Expires);
    internal sealed record AccountFriendBook(AccountFriendRow[] Friends,
        AccountFriendRequestRow[] Requests, AccountFriendGroup[] Groups);

    private static AccountFriendGroup[] DefaultAccountFriendGroups() =>
        [new(0, ""), new(0, ""), new(0, ""), new(0, "")];

    private static AccountFriendContact[] LiveContacts(SocialAccount data, long now) =>
        (data.AccountFriends ?? [])
            .Where(c => c.State == AccountFriendStateFriend || c.Expires > now)
            .ToArray();

    // The adventure name is the only identifier the client sends.
    // Registration already refuses a second account with the same name
    // (RegisterAdventureName, case-insensitive); if a legacy or imported
    // save still holds duplicates, refuse instead of guessing which
    // account was meant, because the client itself treats a same-named
    // group as the player.
    private string? AccountByAdventureName(string name)
    {
        var matches = _file.AdventureGroups
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Value) && SameSocialName(kv.Value, name))
            .Select(kv => kv.Key).Distinct().ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }


    private bool BlockedEitherWay(string a, string b) =>
        SocialData(a).Blocks?.Any(x => x.Account == b) == true ||
        SocialData(b).Blocks?.Any(x => x.Account == a) == true;

    // Error codes are the client's own message ids for these ACKs
    // (failure switch in each handler covers 2..159): 3 invalid /
    // self / not found / blocked / unnamed, 4 friend list full,
    // 18 already friends, 20 duplicate or malformed state,
    // 21 no such relation, 95 request list full.
    internal ushort EditAccountFriend(string owner, ushort op, string name, byte group,
        string memo, string message, byte action, long now,
        out string peerAccount, out string peerName, out string ownerName)
    {
        peerAccount = ""; peerName = ""; ownerName = "";
        if (PostgresUp || string.IsNullOrEmpty(owner) || group > 4) return 3;
        lock (_gate)
        {
            ownerName = _file.AdventureGroups.GetValueOrDefault(owner) ?? "";
            if (string.IsNullOrWhiteSpace(ownerName)) return 3;
            string? peer = AccountByAdventureName(name);
            if (peer == null || peer == owner) return 3;
            peerAccount = peer;
            peerName = _file.AdventureGroups.GetValueOrDefault(peer) ?? "";
            if (string.IsNullOrWhiteSpace(peerName)) return 3;
            if (op is 1431 or 1432 && BlockedEitherWay(owner, peer)) return 3;

            var mine = LiveContacts(SocialData(owner), now).ToList();
            var theirs = LiveContacts(SocialData(peer), now).ToList();
            var mySide = mine.FirstOrDefault(c => c.Account == peer);
            var theirSide = theirs.FirstOrDefault(c => c.Account == owner);
            bool FriendFull(List<AccountFriendContact> list) =>
                list.Count(c => c.State == AccountFriendStateFriend) >= AccountFriendLimit;

            switch (op)
            {
                case 1431:
                    if (mySide?.State == AccountFriendStateFriend) return 18;
                    if (mySide != null || theirSide != null) return 20;
                    if (FriendFull(mine) || FriendFull(theirs)) return 4;
                    if (mine.Count(c => c.State == AccountFriendStateOutgoing) >= AccountFriendRequestLimit ||
                        theirs.Count(c => c.State == AccountFriendStateIncoming) >= AccountFriendRequestLimit)
                        return 95;
                    mine.Add(new(peer, AccountFriendStateOutgoing, group, memo, message,
                        now + AccountFriendRequestLifetime));
                    theirs.Add(new(owner, AccountFriendStateIncoming, 0, "", message,
                        now + AccountFriendRequestLifetime));
                    break;
                case 1432:
                    if (mySide?.State != AccountFriendStateIncoming ||
                        theirSide?.State != AccountFriendStateOutgoing) return 21;
                    if (FriendFull(mine) || FriendFull(theirs)) return 4;
                    mine[mine.IndexOf(mySide)] = mySide with
                        { State = AccountFriendStateFriend, Group = group, Memo = memo, Expires = 0 };
                    theirs[theirs.IndexOf(theirSide)] = theirSide with
                        { State = AccountFriendStateFriend, Expires = 0 };
                    break;
                case 1433:
                    if (mySide?.State != AccountFriendStateFriend ||
                        theirSide?.State != AccountFriendStateFriend) return 21;
                    mine.Remove(mySide); theirs.Remove(theirSide);
                    break;
                case 1434:
                    // action 4 refuses an incoming request, 5 cancels an
                    // outgoing one (client sender writes exactly these).
                    byte wantMine = action == 4 ? AccountFriendStateIncoming
                        : action == 5 ? AccountFriendStateOutgoing : (byte)0;
                    byte wantTheirs = action == 4 ? AccountFriendStateOutgoing
                        : action == 5 ? AccountFriendStateIncoming : (byte)0;
                    if (wantMine == 0 || mySide?.State != wantMine ||
                        theirSide?.State != wantTheirs) return 21;
                    mine.Remove(mySide); theirs.Remove(theirSide);
                    break;
                case 1435:
                    if (mySide?.State != AccountFriendStateFriend) return 21;
                    mine[mine.IndexOf(mySide)] = mySide with { Group = group, Memo = memo };
                    break;
                default:
                    return 20;
            }

            var next = _file.Stage();
            var accounts = new Dictionary<string, SocialAccount>(_file.SocialAccounts)
            {
                [owner] = SocialData(owner) with { AccountFriends = mine.ToArray() },
            };
            if (op != 1435)
                accounts[peer] = SocialData(peer) with { AccountFriends = theirs.ToArray() };
            next.SocialAccounts = accounts;
            try { SaveFile(next); return 0; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 3; }
        }
    }

    internal bool SetAccountFriendGroups(string owner, AccountFriendGroup[] groups)
    {
        if (PostgresUp || groups.Length != 4) return false;
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(_file.AdventureGroups.GetValueOrDefault(owner)))
                return false;
            var next = _file.Stage();
            next.SocialAccounts = new(_file.SocialAccounts)
                { [owner] = SocialData(owner) with { FriendGroups = groups } };
            try { SaveFile(next); return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    // Remember which character the account was last seen on, so the
    // offline row and offline duration have something true to show.
    internal void NoteAccountFriendPresence(string account, int characterId, long now)
    {
        if (PostgresUp || string.IsNullOrEmpty(account)) return;
        lock (_gate)
        {
            var data = SocialData(account);
            if (data.LastFriendChar == characterId && now - data.LastFriendSeen < 60) return;
            var next = _file.Stage();
            next.SocialAccounts = new(_file.SocialAccounts)
            {
                [account] = data with { LastFriendChar = characterId, LastFriendSeen = now },
            };
            try { SaveFile(next); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal string[] AccountFriendAccounts(string account, long now)
    {
        lock (_gate)
            return LiveContacts(SocialData(account), now)
                .Where(c => c.State == AccountFriendStateFriend)
                .Select(c => c.Account).ToArray();
    }

    internal AccountFriendBook AccountFriendBookFor(string account, long now)
    {
        lock (_gate)
        {
            var data = SocialData(account);
            var contacts = LiveContacts(data, now);
            var friends = contacts
                .Where(c => c.State == AccountFriendStateFriend)
                .Select(c =>
                {
                    var peerData = SocialData(c.Account);
                    var roster = _file.Characters.Where(r => r.AccountId == c.Account).ToArray();
                    var shown = roster.FirstOrDefault(r => r.Id == peerData.LastFriendChar)
                        ?? roster.OrderByDescending(r => r.Level).ThenBy(r => r.Id).FirstOrDefault();
                    return new AccountFriendRow(c.Account,
                        _file.AdventureGroups.GetValueOrDefault(c.Account) ?? "",
                        shown, c.Group, c.Memo, peerData.LastFriendSeen);
                })
                .Where(r => r.AdventureName.Length > 0)
                .ToArray();
            var requests = contacts
                .Where(c => c.State != AccountFriendStateFriend)
                .Select(c => new AccountFriendRequestRow(
                    c.State == AccountFriendStateOutgoing,
                    _file.AdventureGroups.GetValueOrDefault(c.Account) ?? "",
                    c.Message, c.Expires))
                .Where(r => r.AdventureName.Length > 0)
                .ToArray();
            var groups = data.FriendGroups is { Length: 4 } saved
                ? saved : DefaultAccountFriendGroups();
            return new(friends, requests, groups);
        }
    }

    internal static string AccountFriendSelfTest()
    {
        int checks = 0;
        var failed = new List<string>();
        void Check(bool ok, string name) { checks++; if (!ok) failed.Add(name); }
        string dir = Path.Combine(Path.GetTempPath(),
            "account-friend-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            long now = 1_800_000_000;
            var store = new CharStore(new AppConfig(), new FileLog(dir), dir);
            foreach (var account in new[] { "alpha", "beta", "gamma" })
            {
                store.CreateAccount(account, "p");
                store.CreateCharacter(account, account + "-char", 0, 0);
            }
            Check(store.RegisterAdventureName("alpha", "AlphaTeam", preview: false), "name-alpha");
            Check(store.RegisterAdventureName("beta", "BetaTeam", preview: false), "name-beta");
            Check(!store.RegisterAdventureName("gamma", "alphateam", preview: true), "name-duplicate-refused");
            Check(store.RegisterAdventureName("gamma", "GammaTeam", preview: false), "name-gamma");

            ushort Edit(string owner, ushort op, string name, byte group = 0,
                string memo = "", string message = "", byte action = 0, long at = 0) =>
                store.EditAccountFriend(owner, op, name, group, memo, message, action,
                    at == 0 ? now : at, out _, out _, out _);

            // apply -> duplicate -> self -> accept -> already friends
            Check(Edit("alpha", 1431, "BetaTeam", 2, "memo-a", "hello") == 0, "apply");
            Check(Edit("alpha", 1431, "BetaTeam") == 20, "duplicate-apply");
            Check(Edit("beta", 1431, "AlphaTeam") == 20, "reverse-apply-duplicate");
            Check(Edit("alpha", 1431, "AlphaTeam") == 3, "add-self");
            Check(Edit("alpha", 1431, "NoSuchTeam") == 3, "add-missing");
            var betaBook = store.AccountFriendBookFor("beta", now);
            Check(betaBook.Requests.Length == 1 && !betaBook.Requests[0].Sent &&
                betaBook.Requests[0].Message == "hello", "incoming-visible-offline");
            Check(Edit("alpha", 1432, "BetaTeam") == 21, "accept-wrong-side");
            Check(Edit("beta", 1432, "AlphaTeam", 3, "memo-b") == 0, "accept");
            Check(Edit("alpha", 1431, "BetaTeam") == 18, "already-friends");
            var alphaBook = store.AccountFriendBookFor("alpha", now);
            Check(alphaBook.Friends.Length == 1 && alphaBook.Friends[0].Group == 2 &&
                alphaBook.Friends[0].Memo == "memo-a", "own-group-memo-kept");
            Check(store.AccountFriendBookFor("beta", now).Friends[0].Memo == "memo-b",
                "peer-group-memo-kept");

            // edit group/memo, group names
            Check(Edit("alpha", 1435, "BetaTeam", 4, "memo-a2") == 0, "update");
            Check(store.AccountFriendBookFor("alpha", now).Friends[0].Memo == "memo-a2", "update-visible");
            Check(store.SetAccountFriendGroups("alpha",
                [new(1, "one"), new(2, "two"), new(3, "three"), new(4, "four")]), "groups-set");
            Check(store.AccountFriendBookFor("alpha", now).Groups[2].Name == "three", "groups-visible");

            // refuse and cancel
            Check(Edit("gamma", 1431, "AlphaTeam", 0, "", "hi") == 0, "apply-gamma");
            Check(Edit("alpha", 1434, "GammaTeam", action: 5) == 21, "refuse-wrong-action");
            Check(Edit("alpha", 1434, "GammaTeam", action: 4) == 0, "refuse");
            Check(store.AccountFriendBookFor("gamma", now).Requests.Length == 0, "refuse-clears-both");
            Check(Edit("gamma", 1431, "AlphaTeam") == 0, "reapply-after-refuse");
            Check(Edit("gamma", 1434, "AlphaTeam", action: 5) == 0, "cancel");
            Check(store.AccountFriendBookFor("alpha", now).Requests.Length == 0, "cancel-clears-both");

            // expiry: a request older than seven days is gone for both
            Check(Edit("gamma", 1431, "BetaTeam", at: now) == 0, "apply-expiring");
            long later = now + AccountFriendRequestLifetime + 1;
            Check(store.AccountFriendBookFor("beta", later).Requests.Length == 0, "expired-hidden");
            Check(Edit("beta", 1432, "GammaTeam", at: later) == 21, "expired-not-acceptable");
            Check(Edit("gamma", 1434, "BetaTeam", action: 5) == 0, "cancel-expiring");

            // persistence across a fresh store on the same directory
            store.FlushPendingSave();
            var reopened = new CharStore(new AppConfig(), new FileLog(dir), dir);
            var reopenedBook = reopened.AccountFriendBookFor("alpha", now);
            Check(reopenedBook.Friends.Length == 1 &&
                reopenedBook.Friends[0].AdventureName == "BetaTeam" &&
                reopenedBook.Groups[0].Name == "one", "survives-relogin");
            store = reopened;

            // delete removes both sides
            Check(Edit("beta", 1433, "AlphaTeam") == 0, "delete");
            Check(store.AccountFriendBookFor("alpha", now).Friends.Length == 0 &&
                store.AccountFriendBookFor("beta", now).Friends.Length == 0, "delete-both-sides");
            Check(Edit("beta", 1433, "AlphaTeam") == 21, "delete-again");

            // simultaneous mutual applies: exactly one wins, no deadlock,
            // and the pair ends up one outgoing + one incoming.
            var results = new ushort[2];
            var race = Task.Run(() => Parallel.Invoke(
                () => results[0] = Edit("alpha", 1431, "GammaTeam"),
                () => results[1] = Edit("gamma", 1431, "AlphaTeam")));
            Check(race.Wait(TimeSpan.FromSeconds(10)), "mutual-apply-no-deadlock");
            Check(results.Count(r => r == 0) == 1 && results.Count(r => r == 20) == 1,
                "mutual-apply-one-wins");
            int pending = store.AccountFriendBookFor("alpha", now).Requests.Length +
                store.AccountFriendBookFor("gamma", now).Requests.Length;
            Check(pending == 2, "mutual-apply-consistent");

            // limits: seed a full friend list and a full request list
            var seeded = store._file.Stage();
            var full = Enumerable.Range(0, AccountFriendLimit)
                .Select(i => new AccountFriendContact("seed" + i,
                    AccountFriendStateFriend, 0, "", "", 0)).ToArray();
            seeded.SocialAccounts = new(seeded.SocialAccounts)
            {
                ["beta"] = store.SocialData("beta") with { AccountFriends = full },
            };
            store.SaveFile(seeded);
            Check(Edit("beta", 1431, "AlphaTeam") == 4, "friend-limit");
            var seeded2 = store._file.Stage();
            var manyRequests = Enumerable.Range(0, AccountFriendRequestLimit)
                .Select(i => new AccountFriendContact("seed" + i,
                    AccountFriendStateOutgoing, 0, "", "", now + 3600)).ToArray();
            seeded2.SocialAccounts = new(seeded2.SocialAccounts)
            {
                ["beta"] = store.SocialData("beta") with { AccountFriends = manyRequests },
            };
            store.SaveFile(seeded2);
            Check(Edit("beta", 1431, "AlphaTeam") == 95, "request-limit");

            // a blocked pair cannot apply (existing block list untouched)
            var seeded3 = store._file.Stage();
            seeded3.SocialAccounts = new(seeded3.SocialAccounts)
            {
                ["beta"] = store.SocialData("beta") with
                {
                    AccountFriends = [],
                    Blocks = [new BlockedAccount("alpha", "alpha-char", "AlphaTeam", "",
                        0, 0, 0, DateOnly.FromDateTime(DateTime.UtcNow))],
                },
            };
            store.SaveFile(seeded3);
            Check(Edit("alpha", 1431, "BetaTeam") == 3, "blocked-apply-refused");
            store.FlushPendingSave();
        }
        catch (Exception ex)
        {
            failed.Add("exception:" + ex.GetType().Name);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
        return failed.Count == 0
            ? $"account-friend-selftest PASS checks={checks}"
            : $"account-friend-selftest FAIL checks={checks} failed={string.Join(",", failed)}";
    }
}
