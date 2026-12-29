#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public MockBattleBook MockBattle { get; init; } = new();

        // 200 格空卡约 14 KB；没玩过的账号不写，玩过的只写到最后一张卡，读回时补齐。
        [System.Text.Json.Serialization.JsonPropertyName("MockBattle")]
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public MockBattleBook? MockBattleSaved
        {
            get => MockBattle.Initialized ? MockBattle.Trimmed() : null;
            init => MockBattle = value?.Normalized() ?? new();
        }
    }

    internal static string MockBattleSelfTest()
    {
        int checks = 0;
        var failed = new List<string>();
        void Check(bool ok, string name) { checks++; if (!ok) failed.Add(name); }
        static string Json(Festival f) => System.Text.Json.JsonSerializer.Serialize(f);

        Check(!Json(new Festival()).Contains("MockBattle"), "blank-not-written");
        var ready = new Festival { MockBattle = new MockBattleBook().EnsureReady(1, 1_700_000_000, "测试", new Random(1)) };
        string small = Json(ready);
        Check(small.Length - Json(new Festival()).Length < 2500, $"small-{small.Length}");
        var cards = (MockCard[])ready.MockBattle.Cards.Clone();
        cards[0] = new MockCard(3, 2, 1, 1, 5);
        cards[7] = new MockCard(4, 1, 0, 0, 0);
        var played = ready with { MockBattle = ready.MockBattle with { Cards = cards, RankPoint = 77 } };
        var back = System.Text.Json.JsonSerializer.Deserialize<Festival>(Json(played))!.MockBattle;
        Check(back.Cards.SequenceEqual(cards) && back.RankPoint == 77 && back.Initialized &&
            back.AttackDeck.Length == 9 && back.BlackMarketIds.SequenceEqual(played.MockBattle.BlackMarketIds), "round-trip");
        Check(!System.Text.Json.JsonSerializer.Deserialize<Festival>("{}")!.MockBattle.Initialized, "old-save");

        MonsterMockBattleCN.Run Fight() => new()
        {
            Account = "a", Character = 1, World = MonsterMockBattleCN.Worlds[0], ModeParam = 0, Spawns = [],
            PlayerActorIds = [1, 2], EnemyActorIds = [11, 12]
        };
        var claimed = Fight();
        Check(claimed.ClientResult([1]) == null && claimed.ClientResult([]) == null, "claim-without-kills");
        Check(claimed.ClientResult([0]) == false, "client-loss");
        Check(claimed.Down(11) == null && claimed.Down(11) == null && claimed.Down(99) == null &&
            claimed.ClientResult([1]) == null && claimed.Down(12) == true && claimed.ClientResult([1]) == true, "win-after-kills");
        var lost = Fight();
        Check(lost.Down(1) == null && lost.Down(2) == false, "loss-after-deaths");
        return failed.Count == 0 ? $"mock-battle-selftest PASS checks={checks}" :
            $"mock-battle-selftest FAIL {failed.Count}/{checks}: {string.Join(", ", failed)}";
    }

    private async Task PublishMockBattleAsync(Stream stream, GameSession s)
    {
        if (_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not { } row ||
            !VisibleTogether(MonsterMockBattleCN.Event))
            return;
        var state = await EnsureAuctionStateAsync();
        long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int day = FestivalDay(DateTimeOffset.UtcNow);
        MockBattleBook book;
        await _auctionLock.WaitAsync();
        try
        {
            if (s.Selected != row || !CurrentPlayer(s) || !VisibleTogether(MonsterMockBattleCN.Event))
                return;
            var fest = ReadFestival(state, row.AccountId);
            var ready = fest.MockBattle.EnsureReady(day, nowSec, row.Name, Random.Shared);
            if (!ReferenceEquals(ready, fest.MockBattle))
            {
                var change = BeginAuctionChange(state);
                change.Added.Festivals[row.AccountId] = fest with { MockBattle = ready };
                if (!CommitAuctionChange(state, change)) return;
            }
            book = ready;
        }
        finally { _auctionLock.Release(); }

        if (s.Selected == row && CurrentPlayer(s) && VisibleTogether(MonsterMockBattleCN.Event))
            await SendAsync(stream, s, 0, 1812, MonsterMockBattleCN.BuildNoti1812(book, nowSec), "mmb-info1812");
    }

    private static MockBattleBook ApplyDeckAchievement(MockBattleBook book)
    {
        int totalGrade = book.AttackDeckTotalGrade();
        if (totalGrade >= 25 && book.AchProgress[13] < 1)
        {
            var prog = (ushort[])book.AchProgress.Clone();
            prog[13] = 1;
            return book with { AchProgress = prog };
        }
        return book;
    }

    private static MockBattleBook IncrementAch(MockBattleBook book, int idx, int delta, bool daily = false)
    {
        if (delta <= 0) return book;
        if (daily)
        {
            if (idx < 0 || idx >= 6) return book;
            int cap = MonsterMockBattleCN.DailyAchievements[idx].Count;
            ushort next = (ushort)Math.Min(cap, book.DailyAchProgress[idx] + delta);
            if (next == book.DailyAchProgress[idx]) return book;
            var arr = (ushort[])book.DailyAchProgress.Clone();
            arr[idx] = next;
            return book with { DailyAchProgress = arr };
        }
        else
        {
            if (idx < 0 || idx >= 25) return book;
            int cap = MonsterMockBattleCN.Achievements[idx].Count;
            ushort next = (ushort)Math.Min(cap, book.AchProgress[idx] + delta);
            if (next == book.AchProgress[idx]) return book;
            var arr = (ushort[])book.AchProgress.Clone();
            arr[idx] = next;
            return book with { AchProgress = arr };
        }
    }

    private static MockBattleBook RemoveSlotFromDecks(MockBattleBook book, int slot)
    {
        MockDeckSlot[]? atk = null, def = null;
        for (int i = 0; i < 9; i++)
        {
            if (book.AttackDeck[i].CardSlotIdx == slot)
            {
                atk ??= (MockDeckSlot[])book.AttackDeck.Clone();
                atk[i] = MockDeckSlot.Empty;
            }
            if (book.DefenseDeck[i].CardSlotIdx == slot)
            {
                def ??= (MockDeckSlot[])book.DefenseDeck.Clone();
                def[i] = MockDeckSlot.Empty;
            }
        }
        if (atk == null && def == null) return book;
        return book with { AttackDeck = atk ?? book.AttackDeck, DefenseDeck = def ?? book.DefenseDeck };
    }

    private static MockOpponent[] CollectPvpCandidates(AuctionState state, string selfAccount, MockBattleBook selfBook)
    {
        var real = new List<MockOpponent>();
        foreach (var kv in state.Festivals)
        {
            if (string.Equals(kv.Key, selfAccount, StringComparison.OrdinalIgnoreCase)) continue;
            var snap = kv.Value.MockBattle.Normalized().BuildDefenseSnapshot("冒险家");
            if (snap != null) real.Add(snap);
        }
        var picked = new List<MockOpponent>(3);
        foreach (var opp in real.OrderBy(o => Math.Abs(o.TotalGrade - Math.Max(5, selfBook.AttackDeckTotalGrade()))).Take(3))
            picked.Add(opp);
        int baseStar = Math.Clamp(Math.Max(1, selfBook.AttackDeckTotalGrade() / 5), 1, 5);
        string[] aiNames = ["布万加战队", "索德罗斯战队", "西岚战队"];
        for (int i = picked.Count; i < 3; i++)
        {
            int seed = HashCode.Combine(selfAccount, selfBook.Day, selfBook.Revision, i);
            picked.Add(MonsterMockBattleCN.BuildAiOpponent(
                seed,
                Math.Max(0, selfBook.RankPoint + (i - 1) * 150),
                Math.Clamp(baseStar + (i - 1), 1, 5),
                Math.Clamp(i * 2, 0, 10),
                aiNames[i]));
        }
        return picked.ToArray();
    }

    private static MockOpponent? FindOpponentByName(AuctionState state, string selfAccount, string query, MockBattleBook selfBook)
    {
        string trimmed = query.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        foreach (var kv in state.Festivals)
        {
            if (string.Equals(kv.Key, selfAccount, StringComparison.OrdinalIgnoreCase)) continue;
            var mb = kv.Value.MockBattle.Normalized();
            if (string.Equals(mb.DefenseOwnerName, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                var snap = mb.BuildDefenseSnapshot(trimmed);
                if (snap != null) return snap;
            }
        }
        // Deterministic sparring opponent when searching "AI" / "训练" in solo mode.
        if (trimmed.StartsWith("AI", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("训练", StringComparison.Ordinal))
        {
            int star = Math.Clamp(Math.Max(1, selfBook.AttackDeckTotalGrade() / 5), 1, 5);
            return MonsterMockBattleCN.BuildAiOpponent(trimmed.GetHashCode(StringComparison.OrdinalIgnoreCase), selfBook.RankPoint, star, 2, trimmed);
        }
        return null;
    }

    private static MockOpponent MatchRankOpponent(AuctionState state, string selfAccount, MockBattleBook selfBook)
    {
        MockOpponent? best = null;
        int bestDiff = int.MaxValue;
        foreach (var kv in state.Festivals)
        {
            if (string.Equals(kv.Key, selfAccount, StringComparison.OrdinalIgnoreCase)) continue;
            var snap = kv.Value.MockBattle.Normalized().BuildDefenseSnapshot("决斗家");
            if (snap == null) continue;
            int diff = Math.Abs(snap.RankPoint - selfBook.RankPoint);
            if (diff < bestDiff) { bestDiff = diff; best = snap; }
        }
        if (best != null) return best;
        int tierStar = Math.Clamp(1 + selfBook.RankPoint / 1000, 1, 5);
        int tierRf = Math.Clamp(selfBook.RankPoint / 600, 0, 10);
        int seed = HashCode.Combine(selfAccount, selfBook.RankWins, selfBook.RankLosses, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 5);
        return MonsterMockBattleCN.BuildAiOpponent(seed, Math.Max(0, selfBook.RankPoint + Random.Shared.Next(-80, 81)), tierStar, tierRf, "排位挑战者");
    }

    // C1760 (0x6E0): fixed 65-byte command packet [13B pad][i32 cmd][i32 p1][i32 p2][40B payload].
    private async Task HandleMonsterMockBattleAsync(Stream stream, GameSession s, byte[] body)
    {
        if (_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not { } row ||
            row.AccountId != s.Account || s.Phase != "Town" || !VisibleTogether(MonsterMockBattleCN.Event) ||
            body.Length < 65)
        {
            int fallbackCmd = body.Length >= 17 ? BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(13, 4)) : 15;
            await SendAsync(stream, s, 1, 1760, MonsterMockBattleCN.BuildAck1760(1, fallbackCmd), "mmb-reject1760");
            return;
        }

        int cmd = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(13, 4));
        int p1 = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(17, 4));
        int p2 = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(21, 4));
        byte[] payload = body.AsSpan(25, 40).ToArray();

        var state = await EnsureAuctionStateAsync();
        long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int day = FestivalDay(DateTimeOffset.UtcNow);

        int result = 0;
        byte[]? ackCardIds = null;
        byte[]? ackVals = null;
        MockBattleBook? finalBook = null;
        MockBattleBook? n1812BookOverride = null;
        CharStore.AuctionEdit? appliedEdit = null;
        Letter[] sentLetters = [];
        MockOpponent[]? sendN1814 = null;
        bool shouldSendN1815 = false;
        MockOpponent? sendN1815 = null;
        bool shouldSendN1816 = false;
        MockOpponent? sendN1816 = null;
        int sendN1816State = 0;
        bool sendN1817 = false;
        bool sendN1812 = true;
        bool bmRefreshed = false;
        bool pushCommon45 = false;

        await _auctionLock.WaitAsync();
        try
        {
            if (s.Selected != row || !CurrentPlayer(s) || s.Phase != "Town" || !VisibleTogether(MonsterMockBattleCN.Event))
            {
                result = 1;
            }
            else
            {
                var fest = ReadFestival(state, row.AccountId);
                var book = fest.MockBattle.EnsureReady(day, nowSec, row.Name, Random.Shared);
                bool mutated = !ReferenceEquals(book, fest.MockBattle);
                CharStore.AuctionEdit? edit = null;
                var letters = new List<Letter>();

                switch (cmd)
                {
                    case 0: // Coin Summon (1x=100 or 5x=450, deducts MockBattleBook.MonsterCoin shown at N1812[0x000])
                    {
                        int count = p1 is 1 or 5 ? p1 : 0;
                        if (count == 0 || book.OwnedCardCount() + count > MonsterMockBattleCN.MaxCards)
                        {
                            result = 2;
                            break;
                        }
                        int totalCost = count == 5 ? 450 : MonsterMockBattleCN.CardBuyCost;
                        if (book.MonsterCoin < totalCost) { result = 3; break; }
                        var cards = (MockCard[])book.Cards.Clone();
                        var outIds = new byte[5];
                        var outVals = new byte[5];
                        Array.Fill(outIds, (byte)0xC8);
                        for (int i = 0; i < count; i++)
                        {
                            var rolled = MonsterMockBattleCN.RollWeighted(MonsterMockBattleCN.CoinBoosterPool, Random.Shared);
                            int emptySlot = Array.FindIndex(cards, c => c.IsEmpty);
                            if (emptySlot < 0) { result = 2; break; }
                            cards[emptySlot] = new MockCard((sbyte)rolled.CardIdx, (sbyte)rolled.StarGrade, 0, 0, 0);
                            // 0x140cbace0 -> [g_MMB+0x1770] -> 0x14118eb20 -> 0x140cc3290(g_MMB, slotIdx):
                            // ACK 1760 outIds[i] 必须为新卡所在槽位号 (0..199)，而非卡牌种类索引 (0..39)。
                            outIds[i] = (byte)emptySlot;
                            outVals[i] = (byte)rolled.StarGrade;
                        }
                        if (result != 0) break;
                        book = book with { MonsterCoin = book.MonsterCoin - totalCost, Cards = cards, TutorialMask = book.TutorialMask | 2, Revision = checked(book.Revision + 1) };
                        book = IncrementAch(book, 5, count);
                        book = IncrementAch(book, 6, count);
                        ackCardIds = outIds;
                        ackVals = outVals;
                        mutated = true;
                        break;
                    }
                    case 1: // Use Card Booster Item (490018567..490018571)
                    {
                        uint itemId = unchecked((uint)p1);
                        var booster = MonsterMockBattleCN.FindItemBooster(itemId);
                        if (booster == null || book.OwnedCardCount() >= MonsterMockBattleCN.MaxCards)
                        {
                            result = 2;
                            break;
                        }
                        MonsterMockBattleCN.BoosterEntry chosen;
                        if (booster.IsSelect)
                        {
                            int idx = p2 - 1;
                            if (idx < 0 || idx >= booster.Entries.Length) { result = 4; break; }
                            chosen = booster.Entries[idx];
                        }
                        else
                        {
                            chosen = MonsterMockBattleCN.RollWeighted(booster.Entries, Random.Shared);
                        }
                        edit = _store.MockBattleExchange(row, [(itemId, 1, null)], []);
                        if (edit == null) { result = 3; break; }
                        var cards = (MockCard[])book.Cards.Clone();
                        int emptySlot = Array.FindIndex(cards, c => c.IsEmpty);
                        if (emptySlot < 0) { edit = null; result = 2; break; }
                        cards[emptySlot] = new MockCard((sbyte)chosen.CardIdx, (sbyte)chosen.StarGrade, 0, 0, 0);
                        book = book with { Cards = cards, TutorialMask = book.TutorialMask | 2, Revision = checked(book.Revision + 1) };
                        book = IncrementAch(book, 5, 1);
                        book = IncrementAch(book, 6, 1);
                        ackCardIds = [(byte)emptySlot];
                        ackVals = [(byte)chosen.StarGrade];
                        pushCommon45 = true;
                        mutated = true;
                        break;
                    }
                    case 2: // Sell / Dismiss Card
                    {
                        if (p1 < 0 || p1 >= MonsterMockBattleCN.MaxCards) { result = 4; break; }
                        var target = book.Cards[p1];
                        if (target.IsEmpty || target.Locked != 0) { result = 5; break; }
                        var def = MonsterMockBattleCN.FindCard(target.CardIdx);
                        int sellCoins = def?.SellingPrice > 0 ? def.SellingPrice : 0;
                        var cards = (MockCard[])book.Cards.Clone();
                        cards[p1] = MockCard.Empty;
                        book = RemoveSlotFromDecks(book with { MonsterCoin = Math.Min(9_999_999, book.MonsterCoin + sellCoins), Cards = cards, Revision = checked(book.Revision + 1) }, p1);
                        mutated = true;
                        break;
                    }
                    case 3: // Compose / Upgrade Star Grade
                    {
                        if (p1 < 0 || p1 >= MonsterMockBattleCN.MaxCards || p2 < 0 || p2 >= MonsterMockBattleCN.MaxCards || p1 == p2)
                        {
                            result = 4;
                            break;
                        }
                        var baseCard = book.Cards[p1];
                        var matCard = book.Cards[p2];
                        if (baseCard.IsEmpty || matCard.IsEmpty || matCard.Locked != 0 ||
                            baseCard.CardIdx != matCard.CardIdx || baseCard.StarGrade != matCard.StarGrade ||
                            baseCard.StarGrade is < 1 or >= 5)
                        {
                            result = 5;
                            break;
                        }
                        int cost = MonsterMockBattleCN.ComposeCosts[baseCard.StarGrade - 1];
                        if (book.MonsterCoin < cost) { result = 3; break; }
                        var cards = (MockCard[])book.Cards.Clone();
                        cards[p1] = baseCard with { StarGrade = (sbyte)(baseCard.StarGrade + 1) };
                        cards[p2] = MockCard.Empty;
                        book = RemoveSlotFromDecks(book with { MonsterCoin = book.MonsterCoin - cost, Cards = cards, TutorialMask = book.TutorialMask | 2, Revision = checked(book.Revision + 1) }, p2);
                        book = ApplyDeckAchievement(book);
                        mutated = true;
                        break;
                    }
                    case 4: // Lock / Unlock Card
                    {
                        if (p1 < 0 || p1 >= MonsterMockBattleCN.MaxCards || book.Cards[p1].IsEmpty) { result = 4; break; }
                        byte lockFlag = p2 != 0 ? (byte)1 : (byte)0;
                        var cards = (MockCard[])book.Cards.Clone();
                        cards[p1] = cards[p1] with { Locked = lockFlag };
                        book = book with { Cards = cards, Revision = checked(book.Revision + 1) };
                        mutated = true;
                        break;
                    }
                    case 5: // Save Deck (0=Attack, 1=Defense)
                    {
                        if (p1 is not (0 or 1)) { result = 4; break; }
                        var newDeck = Enumerable.Repeat(MockDeckSlot.Empty, 9).ToArray();
                        var usedSlots = new HashSet<short>();
                        var usedPositions = new HashSet<byte>();
                        int count = 0;
                        for (int i = 0; i < 5; i++)
                        {
                            short slotIdx = BinaryPrimitives.ReadInt16LittleEndian(payload.AsSpan(i * 4, 2));
                            byte gridPos = payload[i * 4 + 2];
                            byte flag = payload[i * 4 + 3];
                            if (slotIdx < 0) continue;
                            if (slotIdx >= MonsterMockBattleCN.MaxCards || book.Cards[slotIdx].IsEmpty ||
                                gridPos >= 9 || !usedSlots.Add(slotIdx) || !usedPositions.Add(gridPos))
                            {
                                result = 4;
                                break;
                            }
                            newDeck[gridPos] = new MockDeckSlot(slotIdx, flag);
                            count++;
                        }
                        if (result != 0) break;
                        book = p1 == 0
                            ? book with { AttackDeck = newDeck, TutorialMask = book.TutorialMask | 2, Revision = checked(book.Revision + 1) }
                            : book with { DefenseDeck = newDeck, DefenseOwnerName = row.Name, TutorialMask = book.TutorialMask | 2, Revision = checked(book.Revision + 1) };
                        book = ApplyDeckAchievement(book);
                        mutated = true;
                        break;
                    }
                    case 6: // Select Card Trait (p1=slot, p2=tier 1..5, payload[0]=choice 0|1)
                    {
                        byte choice = payload[0];
                        if (p1 < 0 || p1 >= MonsterMockBattleCN.MaxCards || book.Cards[p1].IsEmpty ||
                            p2 is < 1 or > 5 || choice > 1)
                        {
                            result = 4;
                            break;
                        }
                        var card = book.Cards[p1];
                        if (card.StarGrade < p2) { result = 5; break; }
                        int bitBase = (p2 - 1) * 2;
                        uint mask = card.TraitMask & ~(3u << bitBase);
                        mask |= (1u << (bitBase + choice));
                        var cards = (MockCard[])book.Cards.Clone();
                        cards[p1] = card with { TraitMask = mask };
                        book = book with { Cards = cards, TutorialMask = book.TutorialMask | 2, Revision = checked(book.Revision + 1) };
                        mutated = true;
                        break;
                    }
                    case 7: // Fetch / Refresh 3 Normal PVP Opponents
                    {
                        var candidates = CollectPvpCandidates(state, row.AccountId, book);
                        s.MockBattleCandidates = candidates;
                        sendN1814 = candidates;
                        sendN1812 = false;
                        break;
                    }
                    case 8: // Search Friend / Player PVP Opponent by Name
                    {
                        string name = MonsterMockBattleCN.ReadFixedGbk(payload);
                        var opp = FindOpponentByName(state, row.AccountId, name, book);
                        s.MockBattleSearchedOpponent = opp;
                        shouldSendN1815 = true;
                        sendN1815 = opp;
                        sendN1812 = false;
                        break;
                    }
                    case 9: // Claim Achievement / Daily Achievement (p1=index, p2=0 normal | 1 daily)
                    {
                        if (p2 == 1)
                        {
                            if (p1 < 0 || p1 >= 6) { result = 4; break; }
                            var def = MonsterMockBattleCN.DailyAchievements[p1];
                            if (book.DailyAchClaimed[p1] != 0 || book.DailyAchProgress[p1] < def.Count) { result = 5; break; }
                            var grants = new List<(uint, int, bool)> { (def.RewardItem, def.RewardCount, false) };
                            edit = _store.MockBattleExchange(row, [], grants.ToArray());
                            if (edit == null)
                                letters.Add(new Letter("阿拉德谋略战", "每日成就奖励", "背包空间不足，已通过邮件发放每日成就奖励。", def.RewardItem, def.RewardCount));
                            var claimed = (byte[])book.DailyAchClaimed.Clone();
                            claimed[p1] = 1;
                            int addToken = def.RewardItem == MonsterMockBattleCN.OrdealTokenItem ? def.RewardCount : 0;
                            int addCoins = def.RewardItem == MonsterMockBattleCN.MonsterCoin ? def.RewardCount : 0;
                            if (FestivalMaterials.IsMmbShared(def.RewardItem)) pushCommon45 = true;
                            book = book with
                            {
                                DailyAchClaimed = claimed,
                                MonsterCoin = Math.Min(9_999_999, book.MonsterCoin + addCoins),
                                OrdealToken = checked(book.OrdealToken + addToken),
                                Revision = checked(book.Revision + 1)
                            };
                            mutated = true;
                        }
                        else if (p2 == 0)
                        {
                            // Collect either single target achievement or (when p1==20 and #20 itself isn't ready) all ready normal achievements.
                            var targets = new List<int>();
                            if (p1 >= 0 && p1 < 25 && book.AchClaimed[p1] == 0 && book.AchProgress[p1] >= MonsterMockBattleCN.Achievements[p1].Count)
                            {
                                targets.Add(p1);
                            }
                            else if (p1 == 20)
                            {
                                for (int i = 0; i < 25; i++)
                                    if (book.AchClaimed[i] == 0 && book.AchProgress[i] >= MonsterMockBattleCN.Achievements[i].Count)
                                        targets.Add(i);
                            }
                            if (targets.Count == 0) { result = 5; break; }
                            var bagGrants = new List<(uint, int, bool)>();
                            int addTokens = 0;
                            int addCoins = 0;
                            foreach (int idx in targets)
                            {
                                var def = MonsterMockBattleCN.Achievements[idx];
                                bagGrants.Add((def.RewardItem, def.RewardCount, false));
                                if (def.RewardItem == MonsterMockBattleCN.OrdealTokenItem) addTokens += def.RewardCount;
                                if (def.RewardItem == MonsterMockBattleCN.MonsterCoin) addCoins += def.RewardCount;
                                if (FestivalMaterials.IsMmbShared(def.RewardItem)) pushCommon45 = true;
                            }
                            edit = _store.MockBattleExchange(row, [], bagGrants.ToArray());
                            if (edit == null)
                            {
                                foreach (var g in bagGrants)
                                    letters.Add(new Letter("阿拉德谋略战", "成就奖励", "背包空间不足，已通过邮件发放成就奖励。", g.Item1, g.Item2));
                            }
                            var claimed = (byte[])book.AchClaimed.Clone();
                            foreach (int idx in targets) claimed[idx] = 1;
                            book = book with
                            {
                                AchClaimed = claimed,
                                MonsterCoin = Math.Min(9_999_999, book.MonsterCoin + addCoins),
                                OrdealToken = checked(book.OrdealToken + addTokens),
                                Revision = checked(book.Revision + 1)
                            };
                            mutated = true;
                        }
                        else
                        {
                            result = 4;
                        }
                        break;
                    }
                    case 10: // Rank PVP Match Start (p1=1) / Cancel (p1=0)
                    {
                        if (p1 == 1)
                        {
                            var opp = MatchRankOpponent(state, row.AccountId, book);
                            s.MockBattleRankOpponent = opp;
                            shouldSendN1816 = true;
                            sendN1816 = opp;
                            sendN1816State = 1;
                        }
                        else
                        {
                            s.MockBattleRankOpponent = null;
                            shouldSendN1816 = true;
                            sendN1816 = null;
                            sendN1816State = 0;
                        }
                        sendN1812 = false;
                        break;
                    }
                    case 11: // Reinforce Card (p1=slot)
                    {
                        if (p1 < 0 || p1 >= MonsterMockBattleCN.MaxCards) { result = 4; break; }
                        var card = book.Cards[p1];
                        if (card.IsEmpty || card.ReinforceLv is < 0 or >= 10) { result = 5; break; }
                        var rfDef = MonsterMockBattleCN.ReinforceTable[card.ReinforceLv];
                        var cardDef = MonsterMockBattleCN.FindCard(card.CardIdx);
                        int coinCost = cardDef?.IsThrone == true ? rfDef.ThroneCost : rfDef.NormalCost;
                        if (book.MonsterCoin < coinCost) { result = 3; break; }
                        bool success = Random.Shared.Next(1_000_000) < rfDef.RatePerMillion;
                        sbyte newLv = success ? (sbyte)(card.ReinforceLv + 1) : card.ReinforceLv;
                        var cards = (MockCard[])book.Cards.Clone();
                        cards[p1] = card with { ReinforceLv = newLv };
                        book = book with { MonsterCoin = book.MonsterCoin - coinCost, Cards = cards, TutorialMask = book.TutorialMask | 2, Revision = checked(book.Revision + 1) };
                        book = IncrementAch(book, 10, 1);
                        book = IncrementAch(book, 11, 1);
                        ackCardIds = [(byte)p1];
                        ackVals = [success ? (byte)1 : (byte)0, (byte)newLv];
                        mutated = true;
                        break;
                    }
                    case 12: // Buy Black Market Offer (p1=bmSlot 0..3)
                    {
                        if (p1 is < 0 or >= 4 || (book.BlackMarketBoughtMask & (1 << p1)) != 0 ||
                            book.OwnedCardCount() >= MonsterMockBattleCN.MaxCards)
                        {
                            result = 5;
                            break;
                        }
                        int offerId = book.BlackMarketIds[p1];
                        var offer = MonsterMockBattleCN.FindBlackMarketOffer(offerId);
                        if (offer == null || book.OrdealToken < offer.Cost) { result = 3; break; }
                        var cards = (MockCard[])book.Cards.Clone();
                        int emptySlot = Array.FindIndex(cards, c => c.IsEmpty);
                        if (emptySlot < 0) { result = 2; break; }
                        cards[emptySlot] = new MockCard((sbyte)offer.CardIdx, (sbyte)offer.StarGrade, 0, 0, 0);
                        book = book with
                        {
                            Cards = cards,
                            OrdealToken = book.OrdealToken - offer.Cost,
                            BlackMarketBoughtMask = (byte)(book.BlackMarketBoughtMask | (1 << p1)),
                            Revision = checked(book.Revision + 1)
                        };
                        ackCardIds = [(byte)emptySlot];
                        ackVals = [(byte)offer.StarGrade];
                        mutated = true;
                        break;
                    }
                    case 13: // Refresh Black Market (costs 500 OrdealToken)
                    {
                        if (book.OrdealToken < MonsterMockBattleCN.BlackMarketRefreshCost) { result = 3; break; }
                        book = book with
                        {
                            OrdealToken = book.OrdealToken - MonsterMockBattleCN.BlackMarketRefreshCost,
                            BlackMarketIds = MonsterMockBattleCN.RollBlackMarket(Random.Shared),
                            BlackMarketBoughtMask = 0,
                            Revision = checked(book.Revision + 1)
                        };
                        bmRefreshed = true;
                        mutated = true;
                        break;
                    }
                    case 14: // Open / Sync State (N1817 仅在有未读离线防守战绩时下发，避免弹出全 0 上次战斗结果空窗)
                    {
                        // 新玩家首次打开谋略战：本次 N1812 保留 bit1=0 让其体验一次 Null_0 引导，
                        // 同时库内落盘 bit1=1，确保即使按 ESC 跳过、重登也不再复弹。
                        if ((book.TutorialMask & 2) == 0)
                        {
                            n1812BookOverride = book;
                            book = book with { TutorialMask = book.TutorialMask | 2, Revision = checked(book.Revision + 1) };
                            mutated = true;
                        }
                        pushCommon45 = true;
                        sendN1817 = false;
                        break;
                    }
                    default:
                        result = 4;
                        break;
                }

                if (result == 0 && (mutated || edit != null || letters.Count > 0))
                {
                    var change = BeginAuctionChange(state);
                    change.Added.Festivals[row.AccountId] = fest with { MockBattle = book };
                    foreach (var letter in letters)
                        QueueAuctionMail(change.Added, row.Id, row.AccountId, letter.Sender, letter.Title, letter.Body, 0, 0, [(letter.Item, (long)letter.Count)]);
                    bool committed = edit != null
                        ? CommitAuctionChange(state, change, edit)
                        : CommitAuctionChange(state, change);
                    if (!committed)
                    {
                        result = 6;
                    }
                    else
                    {
                        if (edit != null)
                        {
                            ApplyTicketRow(s, edit.After);
                            appliedEdit = edit;
                        }
                        sentLetters = letters.ToArray();
                    }
                }
                finalBook = book;
            }
        }
        finally { _auctionLock.Release(); }

        if (appliedEdit != null) await SendQuestInventoryChangesAsync(stream, s, row, appliedEdit.After);
        if (result == 0 && pushCommon45 && CurrentPlayer(s))
            await SendAsync(stream, s, 0, 13, Packets.CommonInventory45(_store.AdventureMaterials(row.AccountId)), "mmb-common45-13");
        if (sentLetters.Length > 0)
        {
            await AlarmMailboxAsync(row.Id);
            await MailReceiptAsync(stream, s, sentLetters);
        }
        // 必须先下发 N1812 刷新客户端 [g_MMB+0x498] 槽位表，再发 ACK 1760 触发 0x141191450 -> 0x14118eb20 召唤弹窗，
        // 否则召唤弹窗按 slotIdx 查卡返回 NULL，画面退回占位符 Lotus / MonsterName / 100。
        var syncBook = n1812BookOverride ?? finalBook;
        if (result == 0 && syncBook != null && sendN1812)
            await SendAsync(stream, s, 0, 1812, MonsterMockBattleCN.BuildNoti1812(syncBook, nowSec, bmRefreshed), "mmb-sync1812");
        await SendAsync(stream, s, 1, 1760, MonsterMockBattleCN.BuildAck1760(result, cmd, ackCardIds, ackVals), $"mmb-ack1760-cmd{cmd}");
        if (result == 0 && finalBook != null)
        {
            if (sendN1814 != null)
                await SendAsync(stream, s, 0, 1814, MonsterMockBattleCN.BuildNoti1814(sendN1814), "mmb-pvp-list1814");
            if (shouldSendN1815)
                await SendAsync(stream, s, 0, 1815, MonsterMockBattleCN.BuildNoti1815(sendN1815), "mmb-pvp-search1815");
            if (shouldSendN1816)
                await SendAsync(stream, s, 0, 1816, MonsterMockBattleCN.BuildNoti1816(sendN1816, sendN1816State), "mmb-rank-match1816");
            if (sendN1817)
                await SendAsync(stream, s, 0, 1817, MonsterMockBattleCN.BuildNoti1817(finalBook.RankWins, finalBook.RankLosses, finalBook.RankPoint), "mmb-stats1817");
        }
    }

    // C16 dungeon entry validation & run construction for Monster Mock Battle S2 (400000922..400000997).
    private async Task<MonsterMockBattleCN.Run?> BeginMockBattleAsync(GameSession s, MonsterMockBattleCN.WorldDef world, byte[] c16Body)
    {
        if (_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not { } row || row.AccountId != s.Account ||
            s.PartyId != 0 || s.SpecialRunKind != 0 || s.SpecialRunPartyId != 0 ||
            s.MiangRun != null || s.GrowthRun != null || s.AccelerationRun != null || s.ForestRun != null ||
            s.MockBattle != null || !VisibleTogether(MonsterMockBattleCN.Event))
            return null;

        // C16 trailing int32 (written by 0x14492d400 from [g_MMB + 0x17f8]): 0=Friend, 1..3=NormalPVP candidate.
        int modeParam = c16Body.Length >= 9 ? BinaryPrimitives.ReadInt32LittleEndian(c16Body.AsSpan(c16Body.Length - 4, 4)) : 0;

        var state = await EnsureAuctionStateAsync();
        long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int day = FestivalDay(DateTimeOffset.UtcNow);
        await _auctionLock.WaitAsync();
        try
        {
            if (s.Selected != row || !CurrentPlayer(s) || !VisibleTogether(MonsterMockBattleCN.Event)) return null;
            var fest = ReadFestival(state, row.AccountId);
            var book = fest.MockBattle.EnsureReady(day, nowSec, row.Name, Random.Shared);
            if (!ReferenceEquals(book, fest.MockBattle))
            {
                var change = BeginAuctionChange(state);
                change.Added.Festivals[row.AccountId] = fest with { MockBattle = book };
                if (!CommitAuctionChange(state, change)) return null;
            }

            // Must have >= 1 valid card in Attack Deck.
            bool hasCard = book.AttackDeck.Any(d => d.CardSlotIdx >= 0 && d.CardSlotIdx < book.Cards.Length && !book.Cards[d.CardSlotIdx].IsEmpty);
            if (!hasCard) return null;

            // Validate stamina & unlock progression.
            // PVF [need stamina] a b = (BeginningAp 首通消耗, DuplicateAp 重复刷消耗)；剧情/试炼首通「挑战」为 0，重复「冒险」为 10/2，普通 PVP 为 3。
            if (world.Type == "scenario")
            {
                if (world.Index is < 0 or >= 20) return null;
                if (world.Index > 0 && !book.StoryCleared[world.Index - 1]) return null;
            }
            else if (world.Type == "ordeal tower")
            {
                int rel = world.Index - 50;
                if (rel is < 0 or >= 40) return null;
                int floor = rel / 4;
                if (floor > book.OrdealFloor) return null;
            }
            int needAp = ComputeMockBattleNeedAp(book, world);
            if (book.ActionPoint < needAp) return null;

            MockOpponent? opponent = null;
            if (world.Type == "pvp")
            {
                var cands = s.MockBattleCandidates ?? CollectPvpCandidates(state, row.AccountId, book);
                s.MockBattleCandidates = cands;
                int idx = modeParam is >= 1 and <= 3 ? modeParam - 1 : 0;
                opponent = cands[Math.Clamp(idx, 0, cands.Length - 1)];
            }
            else if (world.Type == "friendly pvp")
            {
                opponent = s.MockBattleSearchedOpponent ?? MonsterMockBattleCN.BuildAiOpponent(
                    row.Id ^ 0x4F1B, book.RankPoint, Math.Clamp(Math.Max(1, book.AttackDeckTotalGrade() / 5), 1, 5), 1, "切磋对手");
            }
            else if (world.Type == "rank pvp")
            {
                opponent = s.MockBattleRankOpponent ?? MatchRankOpponent(state, row.AccountId, book);
                s.MockBattleRankOpponent = opponent;
            }

            var spawns = MonsterMockBattleCN.BuildSpawns(book, world, opponent, out var playerActors, out var enemyActors);
            if (playerActors.Count == 0 || enemyActors.Count == 0) return null;
            return new MonsterMockBattleCN.Run
            {
                Account = row.AccountId,
                Character = row.Id,
                World = world,
                ModeParam = modeParam,
                Opponent = opponent,
                Spawns = spawns,
                PlayerActorIds = playerActors,
                EnemyActorIds = enemyActors,
            };
        }
        finally { _auctionLock.Release(); }
    }

    private static int ComputeMockBattleNeedAp(MockBattleBook book, MonsterMockBattleCN.WorldDef world)
    {
        if (world.Type == "scenario")
        {
            bool firstClear = world.Index >= 0 && world.Index < book.StoryCleared.Length && !book.StoryCleared[world.Index];
            return firstClear ? world.BeginningAp : world.DuplicateAp;
        }
        if (world.Type == "ordeal tower")
        {
            int rel = world.Index - 50;
            int floor = rel / 4, sub = rel % 4;
            bool firstClear = rel >= 0 && rel < 40 && floor == book.OrdealFloor && book.OrdealStageCleared[sub] == 0;
            return firstClear ? world.BeginningAp : world.DuplicateAp;
        }
        return world.DuplicateAp;
    }

    private async Task LoadMockBattleAsync(Stream stream, GameSession s)
    {
        if (s.MockBattle is not { } run || !run.Matches(s) || !CurrentPlayer(s) ||
            s.Phase is not ("DungeonSelect" or "Dungeon"))
            return;
        s.Phase = "Dungeon";
        await SendAsync(stream, s, 1, 37, Packets.Ack(), "mmb-load37");
        if (!run.SpawnPacketSent)
        {
            run.SpawnPacketSent = true;
            await SendAsync(stream, s, 0, 1813, MonsterMockBattleCN.BuildNoti1813(run.Spawns), "mmb-spawn1813");
        }
        await SendAsync(stream, s, 0, 30, new byte[5], "mmb-ready30");
        var state3 = S100LogBytes.DungeonOp3.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(state3.AsSpan(1), (ushort)run.Character);
        await SendAsync(stream, s, 0, 3, state3, "mmb-user-state3");
    }

    private async Task MockBattleDeathAsync(Stream stream, GameSession s, byte[] body)
    {
        if (s.MockBattle is not { } run || !run.Matches(s) || !CurrentPlayer(s) ||
            s.Phase != "Dungeon" || body.Length < 4)
            return;
        uint actor = BitConverter.ToUInt32(body, 0);
        await SendAsync(stream, s, 0, 38, [(byte)actor, (byte)(actor >> 8), 0, 0, 0, 0, 255, 0, 0], "mmb-defeat38");
        if (run.Settled) return;

        if (run.Down(actor) is { } won)
        {
            await SettleMockBattleAsync(stream, s, run, won);
            // 仅胜利时下发 N31 触发客户端 C46 -> N34+N35 胜利弹窗；战败由客户端本地 0x140cbbf00 弹失败界面，绝不能发 N31。
            if (won && !s.Op31Sent)
            {
                s.Op31Sent = true;
                await SendAsync(stream, s, 0, 31, new byte[1], "mmb-clear31");
            }
        }
    }

    private async Task FinishMockBattleAsync(Stream stream, GameSession s, byte[] body)
    {
        if (s.MockBattle is not { } run || !run.Matches(s) || !CurrentPlayer(s) || s.Selected is not { } row) return;
        if (!run.Settled)
        {
            // 正常胜利在最后一只敌怪倒下时就已结算；没有倒下记录的“胜利”不发奖。
            if (run.ClientResult(body) is not { } won) return;
            await SettleMockBattleAsync(stream, s, run, won);
        }
        // 客户端收到 N31 后立即发 C46，且仅在收到 N34 + N35 后才在 0x1430374cf -> 0x140cc7b40 -> 0x141165770(win,1) 弹胜利结算弹窗。
        if (!run.Won || run.ResultNotiSent) return;
        run.ResultNotiSent = true;
        uint elapsed = (uint)Math.Clamp((DateTimeOffset.UtcNow - run.EnteredAt).TotalMilliseconds, 1000, 600_000);
        await SendAsync(stream, s, 0, 34, Packets.PlayResult((ushort)row.Id, elapsed, 0, [(ushort)row.Id]), "mmb-result34");
        await SendAsync(stream, s, 0, 35, Packets.ClearReward(0, partyRewards: new Dictionary<int, uint>()), "mmb-clear35");
    }

    private async Task SettleMockBattleAsync(Stream stream, GameSession s, MonsterMockBattleCN.Run run, bool won)
    {
        if (run.Settled || !CurrentPlayer(s) || s.Selected is not { } row || row.AccountId != run.Account) return;
        run.Settled = true;
        run.Won = won;
        s.SettlementStarted = true;
        s.SettlementPublished = true;

        var state = await EnsureAuctionStateAsync();
        long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int day = FestivalDay(DateTimeOffset.UtcNow);
        MockBattleBook? savedBook = null;
        CharStore.AuctionEdit? appliedEdit = null;
        Letter[] sentLetters = [];

        await _auctionLock.WaitAsync();
        try
        {
            if (s.Selected != row || !CurrentPlayer(s)) return;
            var fest = ReadFestival(state, row.AccountId);
            var book = fest.MockBattle.EnsureReady(day, nowSec, row.Name, Random.Shared);
            var world = run.World;
            int needAp = ComputeMockBattleNeedAp(book, world);
            int spentAp = Math.Min(book.ActionPoint, needAp);
            long nextRecover = book.ActionPoint >= MonsterMockBattleCN.MaxActionPoint && spentAp > 0
                ? nowSec
                : book.LastRecoverUtcSec;
            book = book with
            {
                ActionPoint = book.ActionPoint - spentAp,
                LastRecoverUtcSec = nextRecover,
                TutorialMask = book.TutorialMask | 2,
                Revision = checked(book.Revision + 1)
            };
            if (spentAp > 0)
            {
                for (int i = 0; i <= 3; i++)
                    book = IncrementAch(book, i, spentAp, daily: true);
            }

            var bagGrants = new List<(uint ItemId, int Count, bool IsEquip)>();
            int addMonsterCoins = 0;
            int addOrdealTokens = 0;

            if (world.Type == "scenario" && won)
            {
                bool firstClear = !book.StoryCleared[world.Index];
                var rew = firstClear ? world.Beginning : world.Duplicate;
                addMonsterCoins += rew.MonsterCoin;
                addOrdealTokens += rew.OrdealToken;
                foreach (var it in rew.Items) bagGrants.Add((it.ItemId, it.Count, false));

                var story = (bool[])book.StoryCleared.Clone();
                story[world.Index] = true;
                book = book with { StoryCleared = story };

                // Stage clear achievements (indices 0..4)
                for (int i = 0; i <= 4; i++)
                    if (MonsterMockBattleCN.Achievements[i].Target == (int)world.DungeonId)
                        book = IncrementAch(book, i, 1);

                // Synergy clear achievements (indices 14..24)
                foreach (int synIdx in book.ActiveAttackSynergies())
                    book = IncrementAch(book, 14 + synIdx, 1);
            }
            else if (world.Type == "ordeal tower" && won)
            {
                int rel = world.Index - 50;
                int floor = rel / 4, sub = rel % 4;
                bool firstClear = floor == book.OrdealFloor && book.OrdealStageCleared[sub] == 0;
                var rew = firstClear ? world.Beginning : world.Duplicate;
                addMonsterCoins += rew.MonsterCoin;
                addOrdealTokens += rew.OrdealToken;
                foreach (var it in rew.Items) bagGrants.Add((it.ItemId, it.Count, false));

                if (firstClear && book.OrdealFloor < 10)
                {
                    var cleared = (byte[])book.OrdealStageCleared.Clone();
                    cleared[sub] = 1;
                    int nextFloor = book.OrdealFloor;
                    if (cleared[0] != 0 && cleared[1] != 0 && cleared[2] != 0 && cleared[3] != 0)
                    {
                        nextFloor++;
                        cleared = new byte[4];
                        // Floor clear bonus: also grant hidden reward on final stage of floor!
                        addOrdealTokens += world.Hidden.OrdealToken;
                        foreach (var it in world.Hidden.Items) bagGrants.Add((it.ItemId, it.Count, false));
                        if (nextFloor >= 10) book = IncrementAch(book, 12, 1);
                    }
                    book = book with { OrdealFloor = nextFloor, OrdealStageCleared = cleared };
                }
                foreach (int synIdx in book.ActiveAttackSynergies())
                    book = IncrementAch(book, 14 + synIdx, 1);
            }
            else if (world.Type == "pvp")
            {
                if (won)
                    book = book with { PvpDailyCount = book.PvpDailyCount + 1 };
                int oppGrade = Math.Max(5, run.Opponent?.TotalGrade ?? 10);
                int rfBonusPct = MonsterMockBattleCN.PvpReinforceBonusPercent(run.Opponent?.ReinforceSum ?? 0);
                int baseCoins = won ? oppGrade * 12 : oppGrade * 4;
                int totalCoins = baseCoins + (baseCoins * rfBonusPct / 100);
                addMonsterCoins += totalCoins;
                if (won) bagGrants.Add((MonsterMockBattleCN.EventCoin, 5, false));
                foreach (int synIdx in book.ActiveAttackSynergies())
                    if (won) book = IncrementAch(book, 14 + synIdx, 1);
            }
            else if (world.Type == "rank pvp")
            {
                int oppRank = run.Opponent?.RankPoint ?? book.RankPoint;
                int delta = MonsterMockBattleCN.ComputeRankDelta(book.RankPoint, oppRank, won);
                int newRank = Math.Max(0, book.RankPoint + delta);
                book = book with
                {
                    RankPoint = newRank,
                    RankWins = book.RankWins + (won ? 1 : 0),
                    RankLosses = book.RankLosses + (won ? 0 : 1)
                };
                book = IncrementAch(book, 7, 1); // rank pvp try
                if (won) book = IncrementAch(book, 8, 1); // rank pvp win
                if (newRank >= 5591) book = IncrementAch(book, 9, 1); // reach rank point >= 5591
                addMonsterCoins += won ? 120 : 40;
                bagGrants.Add((MonsterMockBattleCN.EventCoin, won ? 10 : 3, false));
                if (won)
                    foreach (int synIdx in book.ActiveAttackSynergies())
                        book = IncrementAch(book, 14 + synIdx, 1);
                s.MockBattleRankOpponent = null;
            }

            if (addMonsterCoins > 0 || addOrdealTokens > 0)
                book = book with
                {
                    MonsterCoin = Math.Min(9_999_999, book.MonsterCoin + addMonsterCoins),
                    OrdealToken = checked(book.OrdealToken + addOrdealTokens)
                };

            // Merge identical item IDs before placing into bag.
            var merged = bagGrants
                .GroupBy(g => (g.ItemId, g.IsEquip))
                .Select(g => (g.Key.ItemId, g.Sum(x => x.Count), g.Key.IsEquip))
                .ToArray();

            CharStore.AuctionEdit? edit = merged.Length > 0 ? _store.MockBattleExchange(row, [], merged) : null;
            var letters = new List<Letter>();
            if (merged.Length > 0 && edit == null)
            {
                foreach (var g in merged)
                    letters.Add(new Letter("阿拉德谋略战", "战斗奖励", "背包空间不足，已通过邮件发放战斗奖励。", g.Item1, g.Item2));
            }

            var change = BeginAuctionChange(state);
            change.Added.Festivals[row.AccountId] = fest with { MockBattle = book };
            foreach (var l in letters)
                QueueAuctionMail(change.Added, row.Id, row.AccountId, l.Sender, l.Title, l.Body, 0, 0, [(l.Item, (long)l.Count)]);
            bool committed = edit != null
                ? CommitAuctionChange(state, change, edit)
                : CommitAuctionChange(state, change);
            if (committed)
            {
                if (edit != null) { ApplyTicketRow(s, edit.After); appliedEdit = edit; }
                sentLetters = letters.ToArray();
                savedBook = book;
            }
        }
        finally { _auctionLock.Release(); }

        if (appliedEdit != null) await SendQuestInventoryChangesAsync(stream, s, row, appliedEdit.After);
        if (sentLetters.Length > 0)
        {
            await AlarmMailboxAsync(row.Id);
            await MailReceiptAsync(stream, s, sentLetters);
        }
        if (savedBook != null && CurrentPlayer(s))
        {
            // N1817 为离线防守战绩汇总弹窗，本局战斗结算绝不能无条件发送，否则回大厅会弹全 0「上次战斗结果」。
            await SendAsync(stream, s, 0, 1812, MonsterMockBattleCN.BuildNoti1812(savedBook, nowSec), "mmb-settle1812");
        }
    }

    // Hook for normal recommended dungeon clears -> advances Daily Achievements #4 & #5 (2 / 4 clears).
    private async Task RecordMockBattleProperClearAsync(Stream stream, GameSession s)
    {
        if (_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not { } row ||
            s.MockBattle != null || !VisibleTogether(MonsterMockBattleCN.Event))
            return;
        var state = await EnsureAuctionStateAsync();
        long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int day = FestivalDay(DateTimeOffset.UtcNow);
        MockBattleBook? updated = null;
        await _auctionLock.WaitAsync();
        try
        {
            if (s.Selected != row || !CurrentPlayer(s) || !VisibleTogether(MonsterMockBattleCN.Event)) return;
            var fest = ReadFestival(state, row.AccountId);
            var book = fest.MockBattle.EnsureReady(day, nowSec, row.Name, Random.Shared);
            var next = IncrementAch(IncrementAch(book, 4, 1, daily: true), 5, 1, daily: true);
            if (!ReferenceEquals(next, fest.MockBattle))
            {
                var change = BeginAuctionChange(state);
                change.Added.Festivals[row.AccountId] = fest with { MockBattle = next with { Revision = checked(next.Revision + 1) } };
                if (CommitAuctionChange(state, change)) updated = next;
            }
        }
        finally { _auctionLock.Release(); }
        if (updated != null && CurrentPlayer(s))
            await SendAsync(stream, s, 0, 1812, MonsterMockBattleCN.BuildNoti1812(updated, nowSec), "mmb-proper-clear1812");
    }

    // C507 action=276 (0x114 = [add mock battle action point]) handler for 490018827 (+20 AP) & 490018665 (+5 AP).
    // DNF.exe 0x1435b5d90 -> 0x1435c44e0 sends 19B C507 [u16 slot][u8 list=0][u32 0][u32 276][u32 0][u32 0], not C44.
    private async Task<bool> HandleMockBattlePotion507Async(Stream stream, GameSession s, byte[] body)
    {
        if (body == null || body.Length != 19) return false;
        int off = 0;
        ushort slot = Wire.ReadU16(body, ref off);
        byte list = body[off++];
        uint z1 = Wire.ReadU32(body, ref off);
        uint action = Wire.ReadU32(body, ref off);
        uint z2 = Wire.ReadU32(body, ref off);
        uint z3 = Wire.ReadU32(body, ref off);
        if (action != 276u) return false;
        if (!CurrentPlayer(s) || s.Selected is not { } row) return false;
        var bagItem = CharStore.GetInventory(row).FirstOrDefault(i => i.Slot == slot);
        if (bagItem.ItemId is not (MonsterMockBattleCN.StaminaPotion20 or MonsterMockBattleCN.StaminaPotion5))
            return false;

        if (list != 0 || z1 != 0 || z2 != 0 || z3 != 0 || _store.PostgresUp ||
            s.Phase != "Town" || !VisibleTogether(MonsterMockBattleCN.Event))
        {
            await SendTicket507FailAsync(stream, s, slot, 276u);
            return true;
        }

        int addAp = bagItem.ItemId == MonsterMockBattleCN.StaminaPotion20 ? 20 : 5;
        var state = await EnsureAuctionStateAsync();
        long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int day = FestivalDay(DateTimeOffset.UtcNow);
        CharStore.AuctionEdit? applied = null;
        MockBattleBook? saved = null;
        await _auctionLock.WaitAsync();
        try
        {
            if (s.Selected == row && CurrentPlayer(s) && s.Phase == "Town" && VisibleTogether(MonsterMockBattleCN.Event))
            {
                var edit = _store.MockBattleExchange(row, [(bagItem.ItemId, 1, (int)slot)], []);
                if (edit != null)
                {
                    var fest = ReadFestival(state, row.AccountId);
                    var book = fest.MockBattle.EnsureReady(day, nowSec, row.Name, Random.Shared);
                    var next = book with { ActionPoint = Math.Min(999, book.ActionPoint + addAp), Revision = checked(book.Revision + 1) };
                    var change = BeginAuctionChange(state);
                    change.Added.Festivals[row.AccountId] = fest with { MockBattle = next };
                    if (CommitAuctionChange(state, change, edit))
                    {
                        ApplyTicketRow(s, edit.After);
                        applied = edit;
                        saved = next;
                    }
                }
            }
        }
        finally { _auctionLock.Release(); }

        if (applied == null || saved == null)
        {
            await SendTicket507FailAsync(stream, s, slot, 276u);
            return true;
        }
        var ack = new byte[8];
        ack[0] = 1;
        BitConverter.GetBytes(slot).CopyTo(ack, 1);
        BitConverter.GetBytes(276u).CopyTo(ack, 4);
        await SendAsync(stream, s, 1, 507, ack, "mmb-potion507");
        await SendQuestInventoryChangesAsync(stream, s, row, applied.After);
        await SendAsync(stream, s, 0, 1812, MonsterMockBattleCN.BuildNoti1812(saved, nowSec), "mmb-potion507-1812");
        return true;
    }

    // C44 handler for stamina potions (490018665 / 490018827) and reward boxes (490018820..490018824, 490018666).
    private async Task<bool> TryUseMockBattleItemAsync(Stream stream, GameSession s, ushort slot, long itemId, byte[] body)
    {
        if (itemId is MonsterMockBattleCN.StaminaPotion5 or MonsterMockBattleCN.StaminaPotion20)
        {
            if (_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not { } row || !VisibleTogether(MonsterMockBattleCN.Event))
            {
                await SendAsync(stream, s, 1, 44, Packets.Fail(20), "mmb-potion-denied44");
                return true;
            }
            int addAp = itemId == MonsterMockBattleCN.StaminaPotion20 ? 20 : 5;
            var state = await EnsureAuctionStateAsync();
            long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            int day = FestivalDay(DateTimeOffset.UtcNow);
            CharStore.AuctionEdit? applied = null;
            MockBattleBook? saved = null;
            await _auctionLock.WaitAsync();
            try
            {
                if (s.Selected == row && CurrentPlayer(s) && VisibleTogether(MonsterMockBattleCN.Event))
                {
                    var edit = _store.MockBattleExchange(row, [(itemId, 1, (int)slot)], []);
                    if (edit != null)
                    {
                        var fest = ReadFestival(state, row.AccountId);
                        var book = fest.MockBattle.EnsureReady(day, nowSec, row.Name, Random.Shared);
                        var next = book with { ActionPoint = Math.Min(999, book.ActionPoint + addAp), Revision = checked(book.Revision + 1) };
                        var change = BeginAuctionChange(state);
                        change.Added.Festivals[row.AccountId] = fest with { MockBattle = next };
                        if (CommitAuctionChange(state, change, edit))
                        {
                            ApplyTicketRow(s, edit.After);
                            applied = edit;
                            saved = next;
                        }
                    }
                }
            }
            finally { _auctionLock.Release(); }

            if (applied == null || saved == null)
            {
                await SendAsync(stream, s, 1, 44, Packets.Fail(20), "mmb-potion-fail44");
                return true;
            }
            await SendQuestInventoryChangesAsync(stream, s, row, applied.After);
            await SendGrowthUseAckAsync(stream, s, slot, itemId, body);
            await SendAsync(stream, s, 0, 1812, MonsterMockBattleCN.BuildNoti1812(saved, nowSec), "mmb-potion1812");
            return true;
        }

        var box = MonsterMockBattleCN.FindRewardBox((uint)itemId);
        if (box != null)
        {
            if (_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not { } row)
            {
                await SendAsync(stream, s, 1, 44, Packets.Fail(20), "mmb-box-denied44");
                return true;
            }
            var (rewardItem, rewardCount) = MonsterMockBattleCN.RollRewardBox(box, Random.Shared);
            var state = await EnsureAuctionStateAsync();
            CharStore.AuctionEdit? applied = null;
            await _auctionLock.WaitAsync();
            try
            {
                if (s.Selected == row && CurrentPlayer(s))
                {
                    var edit = _store.MockBattleExchange(row, [(itemId, 1, (int)slot)], [(rewardItem, rewardCount, box.IsEquipment)]);
                    if (edit != null)
                    {
                        var change = BeginAuctionChange(state);
                        if (CommitAuctionChange(state, change, edit))
                        {
                            ApplyTicketRow(s, edit.After);
                            applied = edit;
                        }
                    }
                }
            }
            finally { _auctionLock.Release(); }

            if (applied == null)
            {
                await SendAsync(stream, s, 1, 44, Packets.Fail(20), "mmb-box-fail44");
                return true;
            }
            await SendQuestInventoryChangesAsync(stream, s, row, applied.After);
            await SendGrowthUseAckAsync(stream, s, slot, itemId, body);
            return true;
        }

        return false;
    }

    // C33 Nolan Event Shop handler (400000132..400000135 / NPC 400001107).
    private async Task BuyMockBattleShopAsync(Stream stream, GameSession s, byte[] body)
    {
        uint item = BitConverter.ToUInt32(body, 0);
        uint quantity = BitConverter.ToUInt32(body, 4);
        uint shop = BitConverter.ToUInt32(body, 8);
        uint npc = BitConverter.ToUInt32(body, 12);

        int outSlot = -1;
        long outCount = 0;
        bool ok = false;
        var before = s.Selected;
        CharStore.AuctionEdit? applied = null;
        long goldBefore = before != null ? CharStore.GetGold(before) : 0;

        if (!_store.PostgresUp && CurrentPlayer(s) && before != null && s.Phase == "Town" &&
            VisibleTogether(MonsterMockBattleCN.Event) && MonsterMockBattleCN.IsShop(shop, npc) &&
            quantity >= 1 && quantity <= 10 && MonsterMockBattleCN.FindShopGood(item) is { } good)
        {
            var state = await EnsureAuctionStateAsync();
            long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            int day = FestivalDay(DateTimeOffset.UtcNow);
            int week = FestivalRules.ThursdayWeek(DateTimeOffset.UtcNow);
            await _auctionLock.WaitAsync();
            try
            {
                if (s.Selected == before && CurrentPlayer(s) && s.Phase == "Town" && VisibleTogether(MonsterMockBattleCN.Event))
                {
                    var fest = ReadFestival(state, before.AccountId);
                    var book = fest.MockBattle.EnsureReady(day, nowSec, before.Name, Random.Shared);
                    int playerTier = MonsterMockBattleCN.ShopTierForRank(book.RankPoint);
                    if (playerTier >= good.MinShopTier)
                    {
                        bool withinLimit = true;
                        var nextAcc = new Dictionary<uint, int>(book.ShopAccumulate);
                        var nextWeek = new Dictionary<string, int>(book.ShopWeekly);
                        if (good.LimitKind == "accumulate" && good.LimitCount > 0)
                        {
                            int used = nextAcc.GetValueOrDefault(item);
                            if (used + (int)quantity > good.LimitCount) withinLimit = false;
                            else nextAcc[item] = used + (int)quantity;
                        }
                        else if (good.LimitKind == "weekly" && good.LimitCount > 0)
                        {
                            string wkey = $"{week}:{item}";
                            int used = nextWeek.GetValueOrDefault(wkey);
                            if (used + (int)quantity > good.LimitCount) withinLimit = false;
                            else nextWeek[wkey] = used + (int)quantity;
                        }

                        if (withinLimit)
                        {
                            long totalCost = checked((long)good.Price * quantity);
                            CharStore.AuctionEdit? edit = good.Currency == 0
                                ? _store.MockBattleExchange(before, [], [(item, (int)quantity, false)], goldCost: totalCost)
                                : _store.MockBattleExchange(before, [(good.Currency, checked((int)totalCost), null)], [(item, (int)quantity, false)]);
                            if (edit != null)
                            {
                                var prior = CharStore.GetInventory(before);
                                var afterInv = CharStore.GetInventory(edit.After);
                                var changed = afterInv.FirstOrDefault(i => i.ItemId == item &&
                                    prior.FirstOrDefault(p => p.Slot == i.Slot).Count != i.Count);
                                if (changed.ItemId == item)
                                {
                                    var nextBook = book with
                                    {
                                        ShopAccumulate = nextAcc,
                                        ShopWeekly = nextWeek,
                                        Revision = checked(book.Revision + 1)
                                    };
                                    var change = BeginAuctionChange(state);
                                    change.Added.Festivals[before.AccountId] = fest with { MockBattle = nextBook };
                                    if (CommitAuctionChange(state, change, edit))
                                    {
                                        ApplyTicketRow(s, edit.After);
                                        applied = edit;
                                        outSlot = changed.Slot;
                                        outCount = changed.Count;
                                        ok = true;
                                    }
                                }
                            }
                        }
                    }
                }
            }
            finally { _auctionLock.Release(); }
        }

        // DNF.exe ACK 21 (0x143002d75 / 0x143003558) 对背包槽与商店限购计数均按增量 += count 累加：
        // 必须先发 ACK 21(count=quantity 增量)，再发 N14(绝对值) 校准，否则会出现买1变2与限购暴涨(3/2、100/10)。
        await SendActivitySale03Async(stream, s, ok, item, outSlot, ok ? (long)quantity : 0, "mmb-shop");
        if (applied != null && before != null)
        {
            await SendQuestInventoryChangesAsync(stream, s, before, applied.After);
            long goldAfter = CharStore.GetGold(applied.After);
            if (goldAfter != goldBefore)
                await SendAsync(stream, s, 0, 14, Packets.GoldWallet14((uint)Math.Max(0, goldAfter)), "mmb-shop-gold14");
        }
    }
}
