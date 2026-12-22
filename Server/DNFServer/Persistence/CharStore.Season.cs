using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json;
using Npgsql;
namespace FreshRoot;

public sealed partial class CharStore
{
    public sealed class SeasonState
    {
        public string AccountId { get; set; } = "";
        public long Revision { get; set; }
        public string Day { get; set; } = "";
        public string Week { get; set; } = "";
        public int ForestStage { get; set; }
        public int ForestRewards { get; set; }
        public int TreePoints { get; set; }
        public int Mileage {get;set;}
        public MineState Mines {get;set;} = new();
        public int MileageCash {get;set;}
        public int Research { get; set; } = SeasonCatalog.Data.DefenseResearch;
        public int AngelPoints { get; set; }
        public int MaxDefense { get; set; }
        public int[] Tree { get; set; } = new int[18];
        public HashSet<int> Recipes { get; set; } = new();
        public int Ring { get; set; }
        public long RingUntil { get; set; }
        public Dictionary<string, int> Counts { get; set; } = new();
        public Dictionary<int, int> WatcherGauge { get; set; } = new();
        public int RingOwner { get; set; }
        public bool HasOpal { get; set; }
        public int ActiveRing(int character) => RingOwner == character && RingUses > 0 ? Ring : 0;
        public int RingUses { get; set; }
        public Dictionary<int, Dictionary<int, int>> Undelivered { get; set; } = new();
        [System.Text.Json.Serialization.JsonIgnore]
        internal Dictionary<int, int> Pending { get; } = new();

        public void Reset(DateTimeOffset now)
        {
            string day = FatigueDay(now), week = DungeonCountsWeek(now);
            if (week != Week)
            {
                Array.Clear(Tree, 4, 4);
                foreach (var k in Counts.Keys.Where(k => k.StartsWith("w/")).ToArray()) Counts.Remove(k);
                Week = week;
            }
            if (day != Day)
            {
                Array.Clear(Tree, 0, 4);
                foreach (var k in Counts.Keys.Where(k => k.StartsWith("d/")).ToArray()) Counts.Remove(k);
                var delta = DateTime.TryParseExact(Day, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var old)
                    ? Math.Max(1, (DateTime.ParseExact(day, "yyyyMMdd", null) - old).Days) : 1;
                ForestRewards = Math.Min(3, ForestRewards + delta);
                Day = day;
            }
        }

        public void Grant(int item, int count = 1) => Pending[item] = checked(Pending.GetValueOrDefault(item) + count);
        public bool Take(string key, int limit = 1, int count = 1)
        {
            int used = Counts.GetValueOrDefault(key);
            if (count <= 0 || used > limit - count) return false;
            Counts[key] = used + count;
            return true;
        }
        public void Advance(int id, int amount = 1)
        {
            var mission = SeasonCatalog.Data.Tree[id];
            if (Tree[id] >= mission[0]) return;
            Tree[id] = Math.Min(mission[0], Tree[id] + amount);
            if (Tree[id] != mission[0]) return;
            Grant(mission[1], mission[2]);
            int old = TreePoints;
            TreePoints += mission[3];
            foreach (var milestone in SeasonCatalog.Data.Milestones)
                if (old < milestone[0] && TreePoints >= milestone[0]) Grant(milestone[1], milestone[2]);
        }
        public void Login()
        {
            if (!Take("d/login")) return;
            Advance(4); Advance(8);
        }
        public void CourtClear(int character, int floor, DateTimeOffset now)
        {
            Reset(now);
            if (floor is < 1 or > 20) return;
            if (Take($"w/court/{character}/{floor}"))
            {
                Grant(490016958);
                Grant(490016968);
            }
            if (!SeasonCatalog.DarkHunt(now)) return;
            if (Take($"w/attend/{character}")) Grant(490016960);
            // Local solo clear condition until the channel-wide HP event is available.
            if (floor == 20 && Take($"w/intercept/{character}")) Grant(490016959);
        }
        public void ForestClear(int index, bool tree)
        {
            var table = SeasonCatalog.Data.Forest[index];
            bool first = index == ForestStage;
            if (first)
            {
                ForestStage++;
                Grant(table[1]);
                if (tree) Advance(17, 1);
            }
            if (ForestRewards > 0)
            {
                ForestRewards--;
                Grant(table[2]);
                if (tree) { Advance(2); Advance(6); Advance(16); }
            }
        }
    }

    internal static bool NeedsFestivalSort(CharRow row) =>
        GetInventory(row).Any(x=>x.ItemId==490023476 || Festival.IsMaterial(x.ItemId) && x.Slot is <121 or >176);

    internal CharRow SettleSeason(CharRow row, SeasonState state, List<(int Slot, long ItemId, long Count)> inventory = null)
    {
        inventory ??= GetInventory(row);
        // Account progress is shared. A full bag must never transfer the prize to another character.
        if (state.Undelivered.Remove(row.Id, out var retry))
            foreach (var (item, count) in retry) state.Grant(item, count);
        // Move an existing stack only when its full amount fits. A full
        // materials tab must never lose a stack or mint a second one.
        foreach(var old in inventory.Where(x=>x.ItemId==490023476 || Festival.IsMaterial(x.ItemId) && x.Slot is <121 or >176).ToArray())
        {
            long item=old.ItemId==490023476 ? 490024893 : old.ItemId;
            var copy=inventory.ToList();
            if(!copy.Remove(old) || !BladeSongGrant(copy,item,old.Count,new()))continue;
            inventory=copy;
        }
        foreach (var (item, count) in state.Pending.ToArray())
        {
            int remaining = count;
            int batch = IsKnownEquipment(item) ? 1 : count;
            while (remaining > 0 && BladeSongGrant(inventory, item, batch, new())) remaining -= batch;
            if (remaining > 0)
            {
                if (!state.Undelivered.ContainsKey(row.Id)) state.Undelivered[row.Id] = new();
                state.Undelivered[row.Id][item] = remaining;
            }
        }
        state.Pending.Clear();
        return SaveSeason(row, state, inventory);
    }
    internal CharRow ChargeGrowthCard(CharRow row)
    {
        var inv = GetInventory(row);
        if (!BladeSongConsume(inv, 490025849, 1, new()) && !BladeSongConsume(inv, 490025850, 1, new())) return null;
        return CommitCharacterState(row, WithInventory(row.StateJson, inv));
    }

    internal NpcBuyResult BuySeason(CharRow row, uint npc, uint shop, uint item, uint qty, DateTimeOffset now)
    {
        if (row == null || qty == 0 || qty > 65535) return null;
        var offer = SeasonCatalog.Data.Shop.FirstOrDefault(o => o.Item == item && o.Shop == shop && o.Npc == npc);
        if (offer == null) return null;
        var state = GetSeason(row.AccountId);
        state.Reset(now);
        var inv = GetInventory(row);
        if (offer.Limit > 0 && !state.Take(offer.Key, offer.Limit, (int)qty)) return null;
        if (offer.Stack > 0 && inv.Where(i => i.ItemId == item).Sum(i => i.Count) + qty > offer.Stack) return null;
        var updates = new List<(int Slot, long Item, long Count)>();
        if (!BladeSongConsume(inv, offer.Currency, (long)qty * offer.Cost, updates) ||
           !BladeSongGrant(inv, item, qty, updates)) return null;
        var saved = SaveSeason(row, state, inv);
        return saved == null ? null : new(saved, updates[^1].Slot, item, qty);
    }
    private static SeasonState CopySeason(SeasonState value) => JsonSerializer.Deserialize<SeasonState>(JsonSerializer.Serialize(value))!;
    public SeasonState GetSeason(string account)
    {
        if (!PostgresUp)
        {
            lock (_gate)
                return _file.Seasons.TryGetValue(account, out var state)
                    ? CopySeason(state) : new() { AccountId = account };
        }
        using var c = new NpgsqlConnection(_cfg.ConnectionString);
        c.Open();
        return ReadSeason(c, account);
    }

    private static SeasonState ReadSeason(NpgsqlConnection c, string account)
    {
        using var cmd = new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=-4182", c);
        cmd.Parameters.AddWithValue("a", account);
        var bytes = cmd.ExecuteScalar() as byte[];
        return bytes == null ? new() { AccountId = account } : JsonSerializer.Deserialize<SeasonState>(bytes)!;
    }

    // Save the character inventory and account counters under the same revision check.
    internal CharRow SaveSeason(CharRow expected, SeasonState state, List<(int Slot, long ItemId, long Count)> inventory)
    {
        if (expected == null || state.AccountId != expected.AccountId) return null;
        var json = WithInventory(expected.StateJson, inventory);
        var next = expected with { StateJson = json };
        return CommitSeasonState(expected,state,next);
    }
    private CharRow CommitSeasonState(CharRow expected,SeasonState state,CharRow next)
    {
        if(expected.AccountId!=state.AccountId)return null;
        var saved = CopySeason(state);
        saved.Revision = checked(saved.Revision + 1);
        if (PostgresUp)
        {
            try
            {
                using var c = new NpgsqlConnection(_cfg.ConnectionString);
                c.Open();
                using var tx = c.BeginTransaction();
                using (var guard = new NpgsqlCommand("SELECT id FROM accounts WHERE id=@a FOR UPDATE", c, tx))
                {
                    guard.Parameters.AddWithValue("a", state.AccountId);
                    if (guard.ExecuteScalar() == null) return null;
                }
                if (ReadSeason(c, state.AccountId).Revision != state.Revision) return null;
                using (var update = new NpgsqlCommand(
                    "UPDATE characters SET state_json=@n,revision=revision+1 WHERE id=@id AND account_id=@a AND state_json=@old", c, tx))
                {
                    update.Parameters.AddWithValue("n", next.StateJson);
                    update.Parameters.AddWithValue("id", expected.Id);
                    update.Parameters.AddWithValue("a", expected.AccountId);
                    update.Parameters.AddWithValue("old", expected.StateJson);
                    if (update.ExecuteNonQuery() != 1) return null;
                }
                using (var write = new NpgsqlCommand(
                    "INSERT INTO settings(account_id,kind,body) VALUES(@a,-4182,@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body", c, tx))
                {
                    write.Parameters.AddWithValue("a", state.AccountId);
                    write.Parameters.AddWithValue("b", JsonSerializer.SerializeToUtf8Bytes(saved));
                    write.ExecuteNonQuery();
                }
                tx.Commit();
                state.Revision = saved.Revision;
                return next;
            }
            catch (Exception e)
            {
                _log.Write("DIAG season database commit rejected: " + e.Message);
                return null;
            }
        }
        lock (_gate)
        {
            int index = _file.Characters.FindIndex(r => r.Id == expected.Id && r.AccountId == expected.AccountId && r.StateJson == expected.StateJson);
            _file.Seasons.TryGetValue(state.AccountId, out var before);
            if (index < 0 || (before?.Revision ?? 0) != state.Revision) return null;
            string temp = _filePath + ".season-" + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                _file.Characters[index] = next;
                _file.Seasons[state.AccountId] = saved;
                using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(f, _file);
                    f.Flush(true);
                }
                File.Move(temp, _filePath, true);
                state.Revision = saved.Revision;
                return next;
            }
            catch (Exception e)
            {
                _file.Characters[index] = expected;
                if (before == null) _file.Seasons.Remove(state.AccountId);
                else _file.Seasons[state.AccountId] = before;
                try { File.Delete(temp); } catch (IOException) { }
                _log.Write("DIAG season commit rolled back: " + e.Message);
                return null;
            }
        }
    }
}

