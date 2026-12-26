#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace FreshRoot;

public sealed partial class CharStore
{
    // A durable auction receipt requires a previously flushed prepared file.
    // Journey kills can use the main file alone only after an existing festival
    // book has been established for that day and week in the auction file.
    internal (bool Required, bool Journey) AuctionFileEvidence()
    {
        lock (_gate)
        {
            bool journey = _file.JourneyKills?.Values.Any(run =>
                run is { Day: >= 0, Week: >= 0, FromVersion: >= 0, Today: > 0, Total: > 0 } &&
                run.Version > run.FromVersion) == true;
            return (_file.LatestAuctionChange != Guid.Empty || journey, journey);
        }
    }

    // Used only for a missing sidecar. Keep JSON work outside the roster lock.
    internal bool HasDeliveredMailEvidence()
    {
        List<CharRow> rows;
        lock (_gate)
        {
            // CommitClearProgress can temporarily replace an account entry under _gate.
            // Read it here, without normalizing old missions or consulting today's switches.
            if (_file.BladeSong != null)
            {
                foreach (var account in _file.BladeSong.Values)
                {
                    if (HasSentGrowthMail(account)) return true;
                    if (account?.AdditionalCharacters is not {} members) continue;
                    foreach (var (id, member) in members)
                        if (member?.CharId == id && HasSentGrowthMail(member)) return true;
                }
            }
            rows = _file.Characters;
        }
        foreach (var row in rows)
            if (HasStoredMailReceipt(row)) return true;
        return false;
    }

    // Registration, progress and pending mail alone are not proof of a sent letter.
    private static bool HasSentGrowthMail(BladeSongState? member) =>
        member is { CharId: > 0 } &&
        (member.FirstRewardSent ||
         BladeSongCatalog.LevelRewards.Any(tier => tier.Level == member.ClaimedLevelReward) ||
         member.Missions?.Any(row => row is { Claimed: true } &&
             BladeSongCatalog.MissionById(row.Id) is { RewardItem: > 0, RewardCount: > 0 }) == true);

    private static bool HasStoredMailReceipt(CharRow? row)
    {
        if (row?.StateJson is not string state ||
            (!state.Contains("\"mail_receipts\"", StringComparison.Ordinal) &&
             !state.Contains("\"level100_highest_mail_sent\"", StringComparison.Ordinal))) return false;
        try
        {
            var root = ReadState(state).RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (root.TryGetProperty("level100_highest_mail_sent", out var highest) &&
                highest.ValueKind == JsonValueKind.True) return true;
            if (!root.TryGetProperty("mail_receipts", out var book) || book.ValueKind != JsonValueKind.Object)
                return false;
            foreach (var entry in book.EnumerateObject())
            {
                // ReceiveMail wrote this receipt with its grant. An expired receipt
                // still establishes prior delivery, but never authorizes a new claim.
                if (entry.Value.ValueKind != JsonValueKind.Number || !entry.Value.TryGetInt64(out long until) ||
                    until <= 0) continue;
                var key = entry.Name.AsSpan();
                int split = key.IndexOf('/');
                if (split <= 0 || !ulong.TryParse(key[..split], NumberStyles.None, CultureInfo.InvariantCulture,
                    out ulong mail) || mail == 0) continue;
                key = key[(split + 1)..];
                split = key.IndexOf('/');
                if (split <= 0 || !long.TryParse(key[..split], NumberStyles.None, CultureInfo.InvariantCulture,
                    out long created) || created >= until) continue;
                var suffix = key[(split + 1)..];
                if (suffix.SequenceEqual("wallet") ||
                    int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out _)) return true;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException)
        {
            // An unreadable row is not evidence. Other characters may still have a receipt.
        }
        return false;
    }
}

public sealed partial class GameServer
{
    private static string AuctionFileIn(string stateDir) => Path.Combine(stateDir, "auction.json");

    private static AuctionState DecodeAuctionFile(string json, bool required = false, bool journey = false)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(json);
        var st = JsonSerializer.Deserialize<AuctionState>(utf8)
            ?? throw new InvalidDataException("邮箱内容为空。");
        if (st.Mails == null || st.Listings == null || st.Bids == null || st.History == null)
            throw new InvalidDataException("邮箱或拍卖记录不完整。");
        if (required || st.Pending != null) CheckAuctionHeaders(utf8, journey);
        return st;
    }

    // Initializers make missing collections look empty. Inspect only the envelope,
    // Pending and Pending.Added, skipping the contents of the large market arrays.
    private static void CheckAuctionHeaders(ReadOnlySpan<byte> utf8, bool journey)
    {
        static InvalidDataException Invalid() => new("拍卖附档或待提交记录不完整，已保留原文件。");
        static bool Complete(HashSet<string> fields) =>
            fields.Contains(nameof(AuctionState.NextId)) && fields.Contains(nameof(AuctionState.BotGoldPool)) &&
            fields.Contains(nameof(AuctionState.Listings)) && fields.Contains(nameof(AuctionState.Bids)) &&
            fields.Contains(nameof(AuctionState.History)) && fields.Contains(nameof(AuctionState.Mails));

        var reader = new Utf8JsonReader(utf8);
        var root = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string>? pending = null, added = null;
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName) continue;
            var keys = reader.CurrentDepth switch { 1 => root, 2 => pending, 3 => added, _ => null };
            string name = reader.GetString()!;
            if (keys == null || !reader.Read()) throw Invalid();
            bool core = keys == pending
                ? name is nameof(AuctionChange.Key) or nameof(AuctionChange.Replaces) or
                    nameof(AuctionChange.Closed) or nameof(AuctionChange.Added)
                : name is nameof(AuctionState.NextId) or nameof(AuctionState.BotGoldPool) or
                    nameof(AuctionState.Listings) or nameof(AuctionState.Bids) or nameof(AuctionState.History) or
                    nameof(AuctionState.Mails) or nameof(AuctionState.Pending) or nameof(AuctionState.Festivals);
            if (!core) { reader.Skip(); continue; }
            if (!keys.Add(name)) throw Invalid();
            if (keys == root && name == nameof(AuctionState.Pending) && reader.TokenType == JsonTokenType.StartObject)
                pending = new(StringComparer.Ordinal);
            else if (keys == pending && name == nameof(AuctionChange.Added) && reader.TokenType == JsonTokenType.StartObject)
                added = new(StringComparer.Ordinal);
            else
            {
                if (reader.TokenType == JsonTokenType.Null && name != nameof(AuctionState.Pending)) throw Invalid();
                reader.Skip();
            }
        }
        if (!Complete(root) || journey && !root.Contains(nameof(AuctionState.Festivals))) throw Invalid();
        if (pending == null) return;
        if (!pending.Contains(nameof(AuctionChange.Key)) || !pending.Contains(nameof(AuctionChange.Replaces)) ||
            !pending.Contains(nameof(AuctionChange.Closed)) || added == null || !Complete(added))
            throw Invalid();
        // Both snapshots use the same AuctionState model and are flushed together.
        // A pre-festival file may omit this dictionary on both sides.
        if (root.Contains(nameof(AuctionState.Festivals)) != added.Contains(nameof(AuctionState.Festivals)))
            throw Invalid();
    }

    // Called only before creating a missing local store. The bot may have
    // populated the market on an earlier start before any character existed.
    // Do not settle, clear or rewrite a pending transaction during this check.
    internal static void EnsureNoOrphanedAuction(string stateDir)
    {
        string json;
        try { json = File.ReadAllText(AuctionFileIn(stateDir)); }
        catch (FileNotFoundException) { return; }

        var st = DecodeAuctionFile(json);
        if (st.Pending != null || st.Mails.Count != 0 || st.Bids.Count != 0 ||
            st.History.Any(entry => entry.CharId > 0) ||
            st.Listings.Any(lot => lot.SellerCharId > 0 || lot.TopBidderCharId > 0 ||
                lot.TopBidPrice > 0 || lot.IsConsignment) ||
            st.Festivals is { Count: > 0 } || st.StoryCardDeliveries is { Count: > 0 } ||
            st.Level100Deliveries is { Count: > 0 } || st.BladeSongDeliveries is { Count: > 0 } ||
            st.DevilHelperDeliveries is { Count: > 0 } || st.AssaultGiftDays is { Count: > 0 } ||
            st.GmDeliveries is { Count: > 0 })
            throw new InvalidDataException("主档缺失，拍卖附档仍有玩家记录或待提交交易。已保留原文件，未新建主档。");
    }
}
