#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private static bool TayberrsBossRoomCleared(GameSession s)
    {
        if (!RiftAdmissionPolicy.IsTayberrsFormal(s.DungeonId) || s.SpecialRunKind != 0 ||
            s.Selected is not { } row || s.Account != row.AccountId) return false;
        uint[] route = Packets.DungeonRooms(s.DungeonId);
        if (route.Length != 6 || s.MapId != route[5] || !s.KilledByMap.TryGetValue(s.MapId, out var killed)) return false;
        int required = Packets.RoomMonsterCount(s.MapId);
        return required == 1 && Packets.ClearedEnemyCount(s.MapId, killed) >= required;
    }

    // C39 is fanned out before C46. Snapshot the roster on the first C46,
    // including late viewers. Receipts remain per character and per entry.
    private SettlementCardRound? PrepareTayberrsRound(GameSession s)
    {
        if (s.CardRound is { } previous)
        {
            int slot = Array.IndexOf(previous.Members, s);
            return slot >= 0 && previous.CharacterIds[slot] == s.Selected!.Id &&
                previous.TayberrsMaterials != null && s.TayberrsPaid?.Key == $"tayberrs-paid:{s.DungeonEnteredAt.UtcTicks}"
                ? previous : null;
        }

        GameSession[] members = s.DungeonId == 291100320 && s.PartyId != 0
            ? SpecialMembers(s).Where(p => p.PartyId == s.PartyId && p.DungeonId == s.DungeonId &&
                p.MapId == s.MapId && p.Phase == "Dungeon" && p.SettlementStarted &&
                !p.SettlementPublished && CurrentPlayer(p) && p.Authed && TayberrsBossRoomCleared(p)).ToArray()
            : [s];
        if (members.Length is < 1 or > 4 || !members.Contains(s) ||
            members.Any(p => p.CardRound != null) ||
            members.Select(p => p.Selected!.Id).Distinct().Count() != members.Length) return null;

        var upper = new TayberrsRewardFreezeResult[members.Length];
        var lower = new TayberrsPaidFreezeResult[members.Length];
        var now = DateTimeOffset.UtcNow;
        for (int i = 0; i < members.Length; i++)
        {
            var p = members[i];
            var entry = p.DungeonEnteredAt.UtcTicks;
            var free = _store.FreezeTayberrsReward(p.Selected!, $"tayberrs:{entry}", p.DungeonId, now);
            if (free == null) return null;
            // Retain each persisted revision for retries, even if a later
            // member cannot save. No claims or charges during preparation.
            if (free.Row.StateJson != p.Selected!.StateJson) ApplyTicketRow(p, free.Row);
            var paid = _store.FreezeTayberrsPaid(free.Row, $"tayberrs-paid:{entry}", now);
            if (paid?.Reward == null) return null;
            if (paid.Row.StateJson != p.Selected!.StateJson) ApplyTicketRow(p, paid.Row);
            upper[i] = free;
            lower[i] = paid;
        }

        var round = new SettlementCardRound(members) { TayberrsMaterials = new(), TayberrsFatigue = new ushort[members.Length] };
        for (int i = 0; i < members.Length; i++)
        {
            var p = members[i];
            var paid = lower[i].Reward!;
            round.Rewards[i] = round.Gold[i] = p.CardEquipment = 0;
            round.PaidRewards[i] = paid.Item;
            round.PaidCounts[i] = checked((uint)paid.Count);
            round.TayberrsFatigue[i] = (ushort)CharStore.GetFatigue(p.Selected!);
            round.TayberrsMaterials[i] = upper[i].Reward is { } reward
                ? [(reward.PrimaryItem, checked((uint)reward.PrimaryCount)),
                   (TayberrsMaterialCardPolicy.Wish, checked((uint)reward.WishCount))]
                : [(0u, 0u)];
            p.CardRound = round;
            p.TayberrsCard = upper[i].Reward;
            p.TayberrsPaid = paid;
            p.CardScrollReady = p.CardLayoutReady = false;
            p.FreeCardClaimed = upper[i].AlreadyClaimed;
            p.PaidCardRevealed = lower[i].AlreadyClaimed;
            p.FreeCardIndex = p.FreeCardClaimed ? i : -1;
            p.PaidCardIndex = p.PaidCardRevealed ? i : -1;
            if (p.FreeCardClaimed) round.FreeOwners[i] = i;
            if (p.PaidCardRevealed) round.PaidOwners[i] = i;
            p.AutoCardDue = default;
        }
        return round;
    }

    private async Task PublishTayberrsSettlementAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Selected is not { } before || s.Phase != "Dungeon" ||
            s.SettlementPublished || !s.SettlementStarted || !TayberrsBossRoomCleared(s)) return;
        var round = PrepareTayberrsRound(s);
        if (round == null)
        {
            _log.Write($"DIAG tayberrs-settle-deferred char={before.Id} dungeon={s.DungeonId}");
            return;
        }
        s.TayberrsSettlement = true;
        s.SettlementPublished = true;
        long elapsedMs = s.DungeonEnteredAt == default ? 0 :
            Math.Clamp((long)(DateTimeOffset.UtcNow - s.DungeonEnteredAt).TotalMilliseconds, 0, int.MaxValue);
        byte rankPoint = body.Length > 10 ? body[10] : (byte)0;
        await SendAsync(stream, s, 0, 34,
            Packets.PlayResult((ushort)s.Selected!.Id, (uint)elapsedMs, rankPoint, round.CharacterIds.Select(id => (ushort)id).ToArray()),
            "tayberrs-settle34");
        await SendAsync(stream, s, 0, 37,
            Packets.ExpBody((byte)s.Selected.Level, CharStore.GetExp(s.Selected),
                (ushort)AvailableSp(s, s.Selected.Level), DuelWinPointGain(s, s.Selected)), "tayberrs-settle37");
        // Paid drops are disclosed exclusively in ACK71 after the owner pays.
        await SendAsync(stream, s, 0, 35,
            Packets.ClearReward(0, partyRewards: round.Rewards, materialRewards: round.TayberrsMaterials,
                paidCost: TayberrsMaterialCardPolicy.PaidPrice), "tayberrs-settle35");
        await SendAsync(stream, s, 0, 561,
            Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected), "tayberrs-settle561");
        await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "tayberrs-settle36");
        _log.Write($"DIAG tayberrs-settle char={before.Id} dungeon={s.DungeonId} members={round.Members.Length} slot={CardMemberSlot(s)} cost={TayberrsMaterialCardPolicy.PaidPrice}");
    }

    // The client selects a visual column. Both receipts belong to the sender.
    private async Task<bool> ClaimTayberrsFreeCardAsync(Stream stream, GameSession s, int requested, string reason)
    {
        if (!s.TayberrsSettlement || s.Selected is not { } before || s.Account != before.AccountId ||
            s.Phase != "Dungeon" || !s.SettlementPublished || !CurrentPlayer(s) || !s.Authed) return false;
        if (requested < -1 || requested > 3) return false;
        if (s.CardRound?.TayberrsMaterials == null) return false;
        int chosen = CardMemberSlot(s);
        if (chosen < 0 || before.Id != s.CardRound.CharacterIds[chosen]) return false;
        if (s.FreeCardClaimed) return s.FreeCardIndex == chosen;
        if (s.CardRound.FreeOwners.ContainsKey(chosen)) return false;
        bool overflowMail = false;
        if (s.TayberrsCard is { } reward)
        {
            var result = _store.ClaimTayberrsReward(before, reward.Key);
            if (result is null)
            {
                // Full bag: atomically consume the reward receipt into a durable
                // mail queue before touching auction mail. A failed reserve
                // leaves the card unclaimed and retryable.
                var reserved = _store.ReserveTayberrsRewardMail(before, reward.Key);
                if (reserved is null)
                {
                    s.AutoCardDue = DateTimeOffset.UtcNow.AddSeconds(5);
                    _log.Write($"DIAG tayberrs-claim-deferred char={before.Id} key={reward.Key} reason=bag-full-or-cas");
                    return false;
                }
                ApplyTicketRow(s, reserved);
                await DeliverTayberrsRewardMailAsync(s);
                overflowMail = true;
            }
            else if (result.Row.StateJson != before.StateJson)
            {
                ApplyTicketRow(s, result.Row);
                s.CardRound.TayberrsRefreshFrom[s] = before;
            }
            _log.Write($"DIAG tayberrs-claim char={before.Id} key={reward.Key} duplicate={result?.Duplicate == true} mail={overflowMail} primary={reward.PrimaryItem}x{reward.PrimaryCount} wish={reward.WishCount}");
        }
        s.FreeCardIndex = chosen;
        s.FreeCardClaimed = true;
        s.AutoCardDue = default;
        s.CardRound.FreeOwners[chosen] = chosen;
        _log.Write($"DIAG tayberrs-free-card char={before.Id} card={chosen} reason={reason} empty={s.TayberrsCard is null}");
        return true;
    }

    // C71 row 1 only. The isolated FreshRoot has no equivalent golden-card
    // membership/double-event state, so this always charges the verified
    // normal price and never doubles or substitutes generic paid equipment.
    // Row 2/golden clients are rejected by the existing C71 shape/rejection.
    private async Task<bool> ClaimTayberrsPaidCardAsync(Stream stream, GameSession s, int requested)
    {
        if (!s.TayberrsSettlement || s.Selected is not { } before || s.Account != before.AccountId ||
            s.Phase != "Dungeon" || !s.SettlementPublished || !CurrentPlayer(s) || !s.Authed ||
            s.TayberrsPaid is not { } paid || s.CardRound is null || requested is < 0 or > 3) return false;
        int card = CardMemberSlot(s);
        if (card < 0 || before.Id != s.CardRound.CharacterIds[card]) return false;
        if (s.PaidCardRevealed) return s.PaidCardIndex == card;
        if (s.CardRound.PaidOwners.ContainsKey(card)) return false;
        var result = _store.ClaimTayberrsPaidReward(before, paid.Key, TayberrsMaterialCardPolicy.PaidPrice);
        bool overflowMail = false;
        if (result is null)
        {
            var reserved = _store.ReserveTayberrsPaidMail(before, paid.Key, TayberrsMaterialCardPolicy.PaidPrice);
            if (reserved is null) return false;
            ApplyTicketRow(s, reserved);
            await DeliverTayberrsRewardMailAsync(s);
            overflowMail = true;
        }
        else if (!result.Duplicate) ApplyTicketRow(s, result.Row);
        // ACK71 carries this claim's amount. Inventory messages carry the absolute stack.
        uint item = result?.Item ?? paid.Item;
        int count = result?.Count ?? paid.Count;
        int charged = result?.Charged ?? TayberrsMaterialCardPolicy.PaidPrice;
        s.CardRound.PaidRewards[card] = item;
        s.CardRound.PaidCounts[card] = checked((uint)count);
        if (charged > 0) s.CardRound.TayberrsRefreshFrom[s] = before;
        s.PaidCardIndex = card;
        s.PaidCardRevealed = true;
        s.CardRound.PaidOwners[card] = card;
        _log.Write($"DIAG tayberrs-paid-claim char={before.Id} key={paid.Key} card={card} item={item}x{count} " +
            $"charged={charged} mail={overflowMail} goldNow={CharStore.GetGold(s.Selected)}");
        return true;
    }

    // Publish the card before updating the wallet and bag, including auto-flips.
    // Reopening the layout or replaying C71 has no pending inventory change.
    private async Task RefreshTayberrsClaimAsync(Stream stream, GameSession s, CharRow before)
    {
        if (s.Selected is not { } row || row.Id != before.Id) return;
        bool paid = CharStore.GetGold(row) != CharStore.GetGold(before);
        if (paid)
            await SendAsync(stream, s, 0, 14, Packets.GoldWallet14((uint)CharStore.GetGold(row)), "tayberrs-paid-gold14");
        var previous = CharStore.GetInventory(before).ToHashSet();
        foreach (var changed in CharStore.GetInventory(row).Where(entry => !previous.Contains(entry)))
            await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(changed.Slot, changed.ItemId, changed.Count,
                CharStore.GetUnsealed(row), CharStore.GetDurability(row)), paid ? "tayberrs-paid14" : "tayberrs-claim14");
        await SendItemMain13Async(stream, s);
    }

    // Two-phase overflow: character state already holds the unique pending
    // mail row and consumed reward receipt. AuctionState.StoryCardDeliveries
    // makes the append idempotent; after its fsynced rename we confirm/remove
    // the character marker. A crash on either side is completed on town entry.
    private async Task DeliverTayberrsRewardMailAsync(GameSession s)
    {
        var row = s.Selected;
        if (row is null || row.AccountId != s.Account ||
            !row.StateJson.Contains(CharStore.TayberrsMailQueue, StringComparison.Ordinal) &&
            !row.StateJson.Contains(CharStore.TayberrsPaidMailQueue, StringComparison.Ordinal) &&
            !row.StateJson.Contains(CharStore.TayberrsLordMailQueue, StringComparison.Ordinal)) return;
        var auction = await EnsureAuctionStateAsync();
        bool sent = false;
        await _auctionLock.WaitAsync();
        try
        {
            if (s.Selected != row || _store.FindCharacter(row.Id)?.StateJson != row.StateJson) return;
            var root = System.Text.Json.Nodes.JsonNode.Parse(row.StateJson)!;
            var currentRow = row;
            if (root[CharStore.TayberrsMailQueue] is System.Text.Json.Nodes.JsonObject pending)
            {
            var confirmed = new Dictionary<string, string>();
            foreach (var (key, value) in pending)
            {
                if (root["dungeon_reward_receipts"]?[key]?.GetValue<bool>() != true ||
                    value is not System.Text.Json.Nodes.JsonObject entry ||
                    entry["primary"] is not System.Text.Json.Nodes.JsonValue pv || !pv.TryGetValue<uint>(out uint primary) ||
                    entry["primaryCount"] is not System.Text.Json.Nodes.JsonValue pcv || !pcv.TryGetValue<int>(out int primaryCount) ||
                    entry["wishCount"] is not System.Text.Json.Nodes.JsonValue wv || !wv.TryGetValue<int>(out int wishCount) ||
                    primaryCount <= 0 || wishCount <= 0) continue;
                string unique = $"tayberrs/{row.AccountId}/{row.Id}/{key}";
                if (auction.StoryCardDeliveries.Add(unique))
                {
                    var contents = new List<(long, long)> { (primary, primaryCount), (TayberrsMaterialCardPolicy.Wish, wishCount) };
                    var mail = AppendAuctionMail(auction, row.Id, row.AccountId, "泰波尔斯奖励", "泰波尔斯通关奖励",
                        "物品栏空间不足，泰波尔斯通关材料牌奖励已转存邮箱。请腾出空间后领取。",
                        0, 0, contents, deferSave: true);
                    if (!SaveAuctionState(auction))
                    {
                        auction.Mails.Remove(mail);
                        auction.StoryCardDeliveries.Remove(unique);
                        break;
                    }
                    sent = true;
                }
                confirmed[key] = unique;
            }
            if (confirmed.Count > 0 && _store.ConfirmTayberrsRewardMail(row, confirmed.Keys) is { } saved)
            {
                ApplyTicketRow(s, saved);
                currentRow = saved;
                foreach (string unique in confirmed.Values) auction.StoryCardDeliveries.Remove(unique);
            }
            }
            if (root[CharStore.TayberrsPaidMailQueue] is System.Text.Json.Nodes.JsonObject paidPending)
            {
                var confirmedPaid = new Dictionary<string, string>();
                foreach (var (key, value) in paidPending)
                {
                    if (root["dungeon_reward_receipts"]?[key]?.GetValue<bool>() != true ||
                        value is not System.Text.Json.Nodes.JsonObject entry ||
                        entry["item"] is not System.Text.Json.Nodes.JsonValue iv || !iv.TryGetValue<uint>(out uint item) ||
                        entry["count"] is not System.Text.Json.Nodes.JsonValue cv || !cv.TryGetValue<int>(out int count) ||
                        count <= 0) continue;
                    string unique = $"tayberrs-paid/{row.AccountId}/{row.Id}/{key}";
                    if (auction.StoryCardDeliveries.Add(unique))
                    {
                        var mail = AppendAuctionMail(auction, row.Id, row.AccountId, "泰波尔斯奖励", "泰波尔斯付费翻牌奖励",
                            "物品栏空间不足，泰波尔斯付费翻牌奖励已转存邮箱。请腾出空间后领取。",
                            0, 0, new List<(long, long)> { (item, count) }, deferSave: true);
                        if (!SaveAuctionState(auction))
                        {
                            auction.Mails.Remove(mail);
                            auction.StoryCardDeliveries.Remove(unique);
                            break;
                        }
                        sent = true;
                    }
                    confirmedPaid[key] = unique;
                }
                if (confirmedPaid.Count > 0 && _store.ConfirmTayberrsPaidMail(currentRow, confirmedPaid.Keys) is { } savedPaid)
                {
                    ApplyTicketRow(s, savedPaid);
                    currentRow = savedPaid;
                    foreach (string unique in confirmedPaid.Values) auction.StoryCardDeliveries.Remove(unique);
                }
            }
            if (root[CharStore.TayberrsLordMailQueue] is System.Text.Json.Nodes.JsonObject lordPending)
            {
                var confirmedLord = new Dictionary<string, string>();
                foreach (var (key, value) in lordPending)
                {
                    if (root["dungeon_reward_receipts"]?[key]?.GetValue<bool>() != true ||
                        value is not System.Text.Json.Nodes.JsonObject entry ||
                        entry["stone"] is not System.Text.Json.Nodes.JsonValue sv || !sv.TryGetValue<int>(out int stone) ||
                        entry["ore"] is not System.Text.Json.Nodes.JsonValue ov || !ov.TryGetValue<int>(out int ore) ||
                        stone != TayberrsLordRewardPolicy.StoneCount || ore is not (0 or TayberrsLordRewardPolicy.OreCount)) continue;
                    string unique = $"tayberrs-lord/{row.AccountId}/{row.Id}/{key}";
                    if (auction.StoryCardDeliveries.Add(unique))
                    {
                        var contents = new List<(long, long)> { (TayberrsLordRewardPolicy.Stone, stone) };
                        if (ore > 0) contents.Add((TayberrsLordRewardPolicy.Ore, ore));
                        var mail = AppendAuctionMail(auction, row.Id, row.AccountId, "泰波尔斯奖励", "泰波尔斯领主奖励",
                            "物品栏空间不足，泰波尔斯领主奖励已转存邮箱。请腾出空间后领取。",
                            0, 0, contents, deferSave: true);
                        if (!SaveAuctionState(auction))
                        {
                            auction.Mails.Remove(mail);
                            auction.StoryCardDeliveries.Remove(unique);
                            break;
                        }
                        sent = true;
                    }
                    confirmedLord[key] = unique;
                }
                if (confirmedLord.Count > 0 && _store.ConfirmTayberrsLordMail(currentRow, confirmedLord.Keys) is { } savedLord)
                {
                    ApplyTicketRow(s, savedLord);
                    foreach (string unique in confirmedLord.Values) auction.StoryCardDeliveries.Remove(unique);
                }
            }
        }
        finally { _auctionLock.Release(); }
        if (sent) await AlarmMailboxAsync(row.Id);
    }
}
