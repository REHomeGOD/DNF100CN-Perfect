using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace GMWorkbench
{
    // Offline editor for the FreshRoot 1.1 local-file backend.
    //
    // Schema derived from FreshRoot source (CharStore.FileDb / AccountRow /
    // CharRow / GuildCN / AuctionHouse.AuctionState):
    //   state/store.json   PascalCase keys. Accounts[{Id,Created,PasswordHash}],
    //                      Characters[{Id,AccountId,Slot,Name,Level,Job,StateJson}],
    //                      NextCharId, AccountCera{accountId:int}, Guilds{...}, ...
    //                      StateJson is a JSON *string* with lowercase keys:
    //                      job/grow_type/level/exp/gold/cera/fatigue/fatigue_day/
    //                      inventory[[slot,itemId,count],...]/...
    //   state/auction.json PascalCase. NextId, Mails[{Id,ToCharId,ToAccount,
    //                      Sender,Title,Body,Gold,Cera,Items[{ItemId,Count,Claimed}],
    //                      CreatedAt,ExpiresAt,Read,Claimed,...}], ...
    //
    // Everything is edited through a JsonNode tree so fields this tool does
    // not know about are preserved verbatim. Never deserialize into a typed
    // model here: that would silently drop unknown save data on write.
    //
    // The game server loads both files into memory once and rewrites the
    // whole file on every save, so edits made while it runs are invisible to
    // it and get overwritten by its next save. GameRunning() detects the
    // server via state/server.lock (held FileShare.None for its lifetime).
    public sealed partial class GameStore
    {
        public string GameRoot { get; private set; }
        public string StateDir { get; private set; }
        public string StorePath { get; private set; }
        public string AuctionPath { get; private set; }

        private readonly object _gate = new object();

        public GameStore(string gameRoot)
        {
            GameRoot = Path.GetFullPath(gameRoot);
            StateDir = Path.Combine(GameRoot, "state");
            StorePath = Path.Combine(StateDir, "store.json");
            AuctionPath = Path.Combine(StateDir, "auction.json");
        }

        // ---- running-server detection -------------------------------------

        public bool GameRunning()
        {
            string lockPath = Path.Combine(StateDir, "server.lock");
            if (!File.Exists(lockPath)) return false;
            try
            {
                using (File.Open(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    return false; // nobody holds it
                }
            }
            catch (IOException)
            {
                return true; // held by the game server
            }
            catch (UnauthorizedAccessException)
            {
                return true; // cannot prove it is stopped; assume running
            }
        }

        // ---- read models ---------------------------------------------------

        public sealed class CharView
        {
            public int Id;
            public string AccountId = "";
            public int Slot;
            public string Name = "";
            public int Level;
            public int Job;
            public int GrowType;
            public long Gold;
            public long Cera;          // account wallet (AccountCera / mirror)
            public int Fatigue;
            public int FatigueLimit;
            public string GuildName = "";
            public int InventoryKinds;
        }

        public sealed class AccountView
        {
            public string Id = "";
            public long Created;
            public long Cera;
            public int CharacterCount;
        }

        public sealed class GuildView
        {
            public int Id;
            public string Name = "";
            public string LeaderName = "";
            public int Members;
            public int Tier;
            public long Xp;
            public long Funds;
            public long Crystals;
            public string Notice = "";
        }

        public sealed class MailView
        {
            public long Id;
            public string Sender = "";
            public string Title = "";
            public string Body = "";
            public long Gold;
            public long Cera;
            public long CreatedAt;
            public long ExpiresAt;
            public bool Read;
            public bool Claimed;
            public string Items = "";
        }

        public JsonObject LoadStore()
        {
            if (!File.Exists(StorePath))
                throw new InvalidDataException("找不到存檔：" + StorePath);
            return ParseStore(File.ReadAllBytes(StorePath));
        }

        private JsonObject ParseStore(byte[] bytes)
        {
            if (bytes == null)
                throw new InvalidDataException("找不到存檔：" + StorePath);
            JsonNode node = JsonNode.Parse(Encoding.UTF8.GetString(bytes));
            JsonObject root = node as JsonObject;
            if (root == null || !(root["Accounts"] is JsonArray) || !(root["Characters"] is JsonArray))
                throw new InvalidDataException("store.json 結構不完整（缺 Accounts/Characters），拒絕操作。");
            return root;
        }

        private JsonObject LoadAuctionOrSkeleton()
        {
            if (!File.Exists(AuctionPath)) return AuctionSkeleton();
            return ParseAuction(File.ReadAllBytes(AuctionPath));
        }

        private JsonObject ParseAuction(byte[] bytes)
        {
            if (bytes == null) return AuctionSkeleton();
            JsonObject root = JsonNode.Parse(Encoding.UTF8.GetString(bytes)) as JsonObject;
            if (root == null || !(root["Mails"] is JsonArray))
                throw new InvalidDataException("auction.json 結構不完整（缺 Mails），拒絕操作。");
            return root;
        }

        private static JsonObject AuctionSkeleton()
        {
            // Minimal AuctionState shape; the server fills defaults for
            // missing sections but requires Mails/Listings/Bids/History.
            return new JsonObject
            {
                ["NextId"] = 1,
                ["Listings"] = new JsonArray(),
                ["Bids"] = new JsonArray(),
                ["History"] = new JsonArray(),
                ["Mails"] = new JsonArray(),
            };
        }

        private static JsonObject ParseState(JsonObject character)
        {
            string text = GetString(character, "StateJson");
            if (string.IsNullOrEmpty(text)) return new JsonObject();
            try
            {
                return JsonNode.Parse(text) as JsonObject ?? new JsonObject();
            }
            catch (JsonException)
            {
                return new JsonObject();
            }
        }

        private static string GetString(JsonObject obj, string key)
        {
            JsonNode n = obj[key];
            if (n == null) return "";
            try { return n.GetValue<string>() ?? ""; }
            catch { return n.ToString(); }
        }

        private static long GetLong(JsonObject obj, string key, long fallback)
        {
            JsonNode n = obj[key];
            if (n == null) return fallback;
            try { return n.GetValue<long>(); }
            catch
            {
                // Nodes created in-memory from int (e.g. new guild groups)
                // do not convert to long via GetValue<long>().
                try { return n.GetValue<int>(); }
                catch
                {
                    try { return (long)n.GetValue<double>(); }
                    catch { return fallback; }
                }
            }
        }

        // Account wallet: AccountCera is authoritative once present; before
        // that the server sums the per-character mirrors (PrepareAccountCera).
        private static long AccountCeraOf(JsonObject root, string accountId, List<JsonObject> chars)
        {
            JsonObject wallets = root["AccountCera"] as JsonObject;
            if (wallets != null && wallets[accountId] != null)
                return GetLong(wallets, accountId, 0);
            long sum = 0;
            foreach (JsonObject c in chars)
                if (GetString(c, "AccountId") == accountId)
                    sum += GetLong(ParseState(c), "cera", 0);
            return sum;
        }

        public List<CharView> Characters(JsonObject root)
        {
            List<JsonObject> chars = ((JsonArray)root["Characters"])
                .OfType<JsonObject>().ToList();
            Dictionary<int, string> guildNames = GuildNamesByChar(root);
            List<CharView> result = new List<CharView>();
            foreach (JsonObject c in chars.OrderBy(c => GetString(c, "AccountId"))
                                            .ThenBy(c => GetLong(c, "Slot", 0)))
            {
                JsonObject state = ParseState(c);
                int id = (int)GetLong(c, "Id", 0);
                string account = GetString(c, "AccountId");
                JsonArray inventory = state["inventory"] as JsonArray;
                result.Add(new CharView
                {
                    Id = id,
                    AccountId = account,
                    Slot = (int)GetLong(c, "Slot", 0),
                    Name = GetString(c, "Name"),
                    Level = (int)GetLong(state, "level", GetLong(c, "Level", 1)),
                    Job = (int)GetLong(state, "job", GetLong(c, "Job", 0)),
                    GrowType = (int)GetLong(state, "grow_type", 0),
                    Gold = GetLong(state, "gold", 0),
                    Cera = AccountCeraOf(root, account, chars),
                    Fatigue = (int)GetLong(state, "fatigue", 156),
                    FatigueLimit = (int)GetLong(state, "fatigue_limit", 156),
                    GuildName = guildNames.TryGetValue(id, out string g) ? g : "",
                    InventoryKinds = inventory == null ? 0 : inventory.Count,
                });
            }
            return result;
        }

        public List<AccountView> Accounts(JsonObject root)
        {
            List<JsonObject> chars = ((JsonArray)root["Characters"])
                .OfType<JsonObject>().ToList();
            List<AccountView> result = new List<AccountView>();
            foreach (JsonObject a in ((JsonArray)root["Accounts"]).OfType<JsonObject>())
            {
                string id = GetString(a, "Id");
                result.Add(new AccountView
                {
                    Id = id,
                    Created = GetLong(a, "Created", 0),
                    Cera = AccountCeraOf(root, id, chars),
                    CharacterCount = chars.Count(c => GetString(c, "AccountId") == id),
                });
            }
            return result;
        }

        private Dictionary<int, string> GuildNamesByChar(JsonObject root)
        {
            Dictionary<int, string> map = new Dictionary<int, string>();
            JsonObject guilds = root["Guilds"] as JsonObject;
            JsonObject groups = guilds == null ? null : guilds["Groups"] as JsonObject;
            JsonObject people = guilds == null ? null : guilds["People"] as JsonObject;
            if (groups == null || people == null) return map;
            foreach (KeyValuePair<string, JsonNode> kv in people)
            {
                JsonObject member = kv.Value as JsonObject;
                if (member == null) continue;
                long guildId = GetLong(member, "Guild", 0);
                if (guildId <= 0) continue;
                JsonObject group = groups[guildId.ToString(CultureInfo.InvariantCulture)] as JsonObject;
                if (group != null && int.TryParse(kv.Key, out int charId))
                    map[charId] = GetString(group, "Name");
            }
            return map;
        }

        public List<GuildView> Guilds(JsonObject root)
        {
            List<GuildView> result = new List<GuildView>();
            JsonObject guilds = root["Guilds"] as JsonObject;
            JsonObject groups = guilds == null ? null : guilds["Groups"] as JsonObject;
            JsonObject people = guilds == null ? null : guilds["People"] as JsonObject;
            if (groups == null) return result;
            Dictionary<int, string> charNames = new Dictionary<int, string>();
            foreach (JsonObject c in ((JsonArray)root["Characters"]).OfType<JsonObject>())
                charNames[(int)GetLong(c, "Id", 0)] = GetString(c, "Name");
            foreach (KeyValuePair<string, JsonNode> kv in groups)
            {
                JsonObject g = kv.Value as JsonObject;
                if (g == null) continue;
                int id = (int)GetLong(g, "Id", 0);
                int members = 0;
                if (people != null)
                    foreach (KeyValuePair<string, JsonNode> p in people)
                    {
                        JsonObject m = p.Value as JsonObject;
                        if (m != null && GetLong(m, "Guild", 0) == id) members++;
                    }
                int leader = (int)GetLong(g, "Leader", 0);
                result.Add(new GuildView
                {
                    Id = id,
                    Name = GetString(g, "Name"),
                    LeaderName = charNames.TryGetValue(leader, out string n) ? n : ("#" + leader),
                    Members = members,
                    Tier = (int)GetLong(g, "Tier", 1),
                    Xp = GetLong(g, "Xp", 0),
                    Funds = GetLong(g, "Funds", 0),
                    Crystals = GetLong(g, "Crystals", 0),
                    Notice = GetString(g, "Notice"),
                });
            }
            return result.OrderBy(g => g.Id).ToList();
        }

        public List<MailView> Inbox(int charId)
        {
            List<MailView> result = new List<MailView>();
            if (!File.Exists(AuctionPath)) return result;
            JsonObject root = LoadAuctionOrSkeleton();
            foreach (JsonObject m in ((JsonArray)root["Mails"]).OfType<JsonObject>()
                         .Where(m => GetLong(m, "ToCharId", 0) == charId)
                         .OrderByDescending(m => GetLong(m, "Id", 0))
                         .Take(200))
            {
                List<string> items = new List<string>();
                JsonArray arr = m["Items"] as JsonArray;
                if (arr != null)
                    foreach (JsonObject it in arr.OfType<JsonObject>())
                        items.Add(GetLong(it, "ItemId", 0) + "×" + GetLong(it, "Count", 0)
                                  + (IsTrue(it, "Claimed") ? "(已領)" : ""));
                result.Add(new MailView
                {
                    Id = GetLong(m, "Id", 0),
                    Sender = GetString(m, "Sender"),
                    Title = GetString(m, "Title"),
                    Body = GetString(m, "Body"),
                    Gold = GetLong(m, "Gold", 0),
                    Cera = GetLong(m, "Cera", 0),
                    CreatedAt = GetLong(m, "CreatedAt", 0),
                    ExpiresAt = GetLong(m, "ExpiresAt", 0),
                    Read = IsTrue(m, "Read"),
                    Claimed = IsTrue(m, "Claimed"),
                    Items = string.Join(", ", items),
                });
            }
            return result;
        }

        private static bool IsTrue(JsonObject obj, string key)
        {
            JsonNode n = obj[key];
            if (n == null) return false;
            try { return n.GetValue<bool>(); }
            catch { return false; }
        }

        // ---- safe write protocol ------------------------------------------
        // In-process lock + cross-process lock file, fresh read, mutate,
        // serialize + reparse check, timestamped backup of the original
        // bytes, temp file in the same directory + flush-to-disk + atomic
        // rename over the target, audit log line. Backups pruned to 30/file.

        private string EditFile(string path, Func<JsonObject, string> loadAndMutate,
                                Func<byte[], JsonObject> load, string auditAction, string actor)
        {
            return EditFileData(path, root => (loadAndMutate(root), (object)null),
                                load, auditAction, actor).Detail;
        }

        // Same safe-write protocol, but the mutation also returns a data
        // payload for the old panel API responses.
        private (string Detail, object Data) EditFileData(
            string path, Func<JsonObject, (string, object)> loadAndMutate,
            Func<byte[], JsonObject> load, string auditAction, string actor)
        {
            lock (_gate)
            {
                Directory.CreateDirectory(StateDir);
                using (AcquireFileLock(Path.Combine(StateDir, "gm-workbench.lock")))
                {
                    bool existed = File.Exists(path);
                    byte[] original = existed ? File.ReadAllBytes(path) : null;
                    JsonObject root = load(original);
                    (string detail, object data) = loadAndMutate(root);
                    string text = root.ToJsonString();
                    JsonNode.Parse(text); // refuse to write unparseable output
                    if (existed) Backup(path, original);
                    string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        using (FileStream fs = new FileStream(temp, FileMode.CreateNew,
                                   FileAccess.Write, FileShare.None))
                        {
                            byte[] bytes = Encoding.UTF8.GetBytes(text);
                            fs.Write(bytes, 0, bytes.Length);
                            fs.Flush(true);
                        }
                        File.Move(temp, path, true);
                    }
                    finally
                    {
                        try { if (File.Exists(temp)) File.Delete(temp); }
                        catch { /* best effort */ }
                    }
                    Audit(actor, auditAction, detail);
                    return (detail, data);
                }
            }
        }

        // 純文字檔用的同一套安全寫入：鎖、備份、暫存檔換名、稽核。
        private void WriteFileSafely(string path, Func<byte[], byte[]> change,
            string auditAction, string detail, string actor)
        {
            lock (_gate)
            {
                Directory.CreateDirectory(StateDir);
                using (AcquireFileLock(Path.Combine(StateDir, "gm-workbench.lock")))
                {
                    byte[] original = File.Exists(path) ? File.ReadAllBytes(path) : null;
                    byte[] bytes = change(original);
                    if (original != null) Backup(path, original);
                    string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        using (FileStream fs = new FileStream(temp, FileMode.CreateNew,
                                   FileAccess.Write, FileShare.None))
                        {
                            fs.Write(bytes, 0, bytes.Length);
                            fs.Flush(true);
                        }
                        File.Move(temp, path, true);
                    }
                    finally
                    {
                        try { if (File.Exists(temp)) File.Delete(temp); }
                        catch { /* best effort */ }
                    }
                    Audit(actor, auditAction, detail);
                }
            }
        }

        private static FileStream AcquireFileLock(string lockPath)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (true)
            {
                try
                {
                    return File.Open(lockPath, FileMode.OpenOrCreate,
                                     FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException)
                {
                    if (DateTime.UtcNow >= deadline)
                        throw new InvalidDataException("另一個工作台寫入正在進行，請稍後再試。");
                    Thread.Sleep(100);
                }
            }
        }

        private void Backup(string path, byte[] original)
        {
            string dir = Path.Combine(StateDir, "gm-backups");
            Directory.CreateDirectory(dir);
            string name = Path.GetFileName(path) + "."
                + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)
                + ".bak";
            File.WriteAllBytes(Path.Combine(dir, name), original);
            string prefix = Path.GetFileName(path) + ".";
            List<string> old = Directory.GetFiles(dir, prefix + "*.bak")
                .OrderByDescending(f => f).Skip(30).ToList();
            foreach (string f in old)
            {
                try { File.Delete(f); }
                catch { /* best effort */ }
            }
        }

        internal void Audit(string actor, string action, string detail)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                + " actor=" + actor + " action=" + action + " " + detail + "\n";
            try
            {
                File.AppendAllText(Path.Combine(StateDir, "gm-workbench-audit.log"),
                                   line, Encoding.UTF8);
            }
            catch { /* audit failure must not undo a completed edit */ }
            Console.WriteLine("[audit] " + line.TrimEnd());
        }

        // ---- edits ----------------------------------------------------------

        private static JsonObject RequireCharacter(JsonObject root, int charId)
        {
            foreach (JsonObject c in ((JsonArray)root["Characters"]).OfType<JsonObject>())
                if (GetLong(c, "Id", 0) == charId) return c;
            throw new InvalidDataException("角色不存在：id=" + charId);
        }

        private static void SaveState(JsonObject character, JsonObject state)
        {
            character["StateJson"] = state.ToJsonString();
        }

        private static long ApplyAmount(long before, long amount, bool set, string label)
        {
            long after = set ? amount : before + amount;
            if (set && amount < 0)
                throw new InvalidDataException(label + "設定值不能小於 0。");
            if (!set && amount <= 0)
                throw new InvalidDataException(label + "增加量必須是正數，或改用「設定為」。");
            if (after < 0 || after > int.MaxValue)
                throw new InvalidDataException(label + "結果超出 0.." + int.MaxValue + "。");
            return after;
        }

        public string EditGold(int charId, long amount, bool set, string actor)
        {
            return EditFile(StorePath, root =>
            {
                JsonObject c = RequireCharacter(root, charId);
                JsonObject state = ParseState(c);
                long before = GetLong(state, "gold", 0);
                long after = ApplyAmount(before, amount, set, "金幣");
                state["gold"] = after;
                SaveState(c, state);
                return "char=" + charId + " name=" + GetString(c, "Name")
                     + " gold " + before + " -> " + after;
            }, ParseStore, "gold", actor);
        }

        // Cera is an account wallet: AccountCera[account] is authoritative and
        // every character of the account mirrors it in state.cera. Both must
        // move together, exactly like CharStore.StageAccountCera does.
        public string EditCera(int charId, long amount, bool set, string actor)
        {
            return EditFile(StorePath, root =>
            {
                JsonObject c = RequireCharacter(root, charId);
                string account = GetString(c, "AccountId");
                List<JsonObject> chars = ((JsonArray)root["Characters"])
                    .OfType<JsonObject>().ToList();
                long before = AccountCeraOf(root, account, chars);
                long after = ApplyAmount(before, amount, set, "點券");
                JsonObject wallets = root["AccountCera"] as JsonObject;
                if (wallets == null)
                {
                    wallets = new JsonObject();
                    root["AccountCera"] = wallets;
                }
                wallets[account] = after;
                foreach (JsonObject other in chars)
                {
                    if (GetString(other, "AccountId") != account) continue;
                    JsonObject state = ParseState(other);
                    state["cera"] = after;
                    SaveState(other, state);
                }
                return "char=" + charId + " account=" + account
                     + " cera " + before + " -> " + after;
            }, ParseStore, "cera", actor);
        }

        // Exp thresholds copied from CharStore.ExpThresholds (level n needs
        // ExpThresholds[n-2] total exp; level 1 = 0). Offline level edits set
        // level+exp only: growth skills / expert-job rank refresh that the
        // in-game GM path performs cannot be replicated here.
        private static readonly long[] ExpThresholds =
        {
            1000L, 2035L, 3315L, 5260L, 8500L, 13875L, 22435L, 35440L, 54360L, 80875L,
            116875L, 164460L, 225940L, 303835L, 400875L, 520000L, 720648L, 952342L, 1218958L, 1524600L,
            1873600L, 2270518L, 2720142L, 3227488L, 3797800L, 4436550L, 5140590L, 5928910L, 6807990L, 7784550L,
            8865550L, 10058190L, 11369910L, 12808390L, 14381550L, 16097550L, 18104758L, 20283837L, 22644333L, 25196050L,
            27949050L, 30913653L, 34100437L, 37520238L, 41184150L, 46014775L, 51174583L, 56678202L, 62540578L, 68776975L,
            75402975L, 82434478L, 89887702L, 97779183L, 108015343L, 118830718L, 130246758L, 142285303L, 154968583L, 168319218L,
            182360218L, 197114983L, 212607303L, 228359324L, 244631516L, 261440391L, 278802719L, 296735528L, 315256104L, 335553482L,
            356459482L, 377991744L, 400168160L, 423006874L, 446526282L, 470745032L, 495682024L, 521356410L, 547457770L, 574575915L,
            602736915L, 631967170L, 662293410L, 693742695L, 821159015L, 1026701515L, 1236191595L, 1449722135L, 1732686583L, 2021310320L,
            2315706532L, 2615990668L, 2922280486L, 3320457250L, 3719032191L, 4118005308L, 4517376603L, 4917146074L, 5317313722L, 5717879547L
        };

        public static long TotalExpForLevel(int level)
        {
            if (level <= 1) return 0;
            int idx = Math.Min(level - 2, ExpThresholds.Length - 1);
            return ExpThresholds[idx];
        }

        public string EditLevel(int charId, int level, string actor)
        {
            if (level < 1 || level > 100)
                throw new InvalidDataException("等級必須是 1 到 100。");
            return EditFile(StorePath, root =>
            {
                JsonObject c = RequireCharacter(root, charId);
                JsonObject state = ParseState(c);
                long before = GetLong(state, "level", GetLong(c, "Level", 1));
                state["level"] = level;
                state["exp"] = TotalExpForLevel(level);
                SaveState(c, state);
                c["Level"] = level; // roster column mirrors state.level
                return "char=" + charId + " name=" + GetString(c, "Name")
                     + " level " + before + " -> " + level;
            }, ParseStore, "level", actor);
        }

        // China time 06:00 service day, same rule as CharStore.FatigueDay.
        public static string FatigueDay(DateTimeOffset now)
        {
            return now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6)
                      .ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        }

        public string EditFatigue(int charId, int remaining, string actor)
        {
            return EditFile(StorePath, root =>
            {
                JsonObject c = RequireCharacter(root, charId);
                JsonObject state = ParseState(c);
                int limit = (int)GetLong(state, "fatigue_limit", 156);
                if (remaining < 0 || remaining > limit)
                    throw new InvalidDataException("疲勞必須是 0 到 " + limit + "。");
                long before = GetLong(state, "fatigue", limit);
                state["fatigue"] = remaining;
                state["fatigue_day"] = FatigueDay(DateTimeOffset.UtcNow);
                SaveState(c, state);
                return "char=" + charId + " name=" + GetString(c, "Name")
                     + " fatigue " + before + " -> " + remaining + "/" + limit;
            }, ParseStore, "fatigue", actor);
        }

        // Item grant via mailbox (state/auction.json Mails), mirroring
        // AuctionHouse.GmSendMailAsync/QueueAuctionMail: sender GM, 30-day
        // expiry, attachment (ItemId, Count). Claiming in game runs the
        // server's own bag placement, so category/stacking rules stay
        // correct. Direct bag writes are deliberately not offered: bag
        // category ranges depend on PVF-derived item sets this tool cannot
        // reproduce, and a wrong slot makes the item invisible.
        public string SendMail(int charId, long itemId, long count, long gold,
                               string title, string body, string actor)
        {
            if (itemId <= 0 || itemId > uint.MaxValue
                || (itemId >= 490840000 && itemId <= 490851474))
                throw new InvalidDataException("該物品編號不能作為實物發放。");
            if (count < 1 || count > int.MaxValue)
                throw new InvalidDataException("數量必須是 1 到 " + int.MaxValue + "。");
            if (gold < 0 || gold > int.MaxValue)
                throw new InvalidDataException("郵件金幣必須是 0 到 " + int.MaxValue + "。");
            if (title.Length > 60 || body.Length > 500)
                throw new InvalidDataException("標題/正文太長。");

            string account = null;
            string charName = null;
            JsonObject store = LoadStore();
            JsonObject target = RequireCharacter(store, charId);
            account = GetString(target, "AccountId");
            charName = GetString(target, "Name");

            return EditFile(AuctionPath, root =>
            {
                long nextId = GetLong(root, "NextId", 1);
                if (nextId < 1) nextId = 1;
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                JsonObject mail = new JsonObject
                {
                    ["Id"] = nextId,
                    ["ToCharId"] = charId,
                    ["ToAccount"] = account,
                    ["Sender"] = "GM",
                    ["Title"] = string.IsNullOrWhiteSpace(title) ? "GM發放" : title,
                    ["Body"] = string.IsNullOrWhiteSpace(body)
                        ? "GM發放：物品 " + itemId + "×" + count
                          + (gold > 0 ? "，金幣 " + gold : "") + "。請在郵箱領取。"
                        : body,
                    ["Gold"] = gold,
                    ["Cera"] = 0,
                    ["Items"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["ItemId"] = itemId,
                            ["Count"] = count,
                            ["Claimed"] = false,
                        }
                    },
                    ["CreatedAt"] = now,
                    ["ExpiresAt"] = now + 30L * 86400L,
                    ["Read"] = false,
                    ["Claimed"] = false,
                    ["GoldClaimed"] = false,
                    ["Saved"] = false,
                };
                ((JsonArray)root["Mails"]).Add(mail);
                root["NextId"] = nextId + 1;
                return "char=" + charId + " name=" + charName + " mail=" + nextId
                     + " item=" + itemId + "x" + count + " gold=" + gold;
            }, ParseAuction, "mail", actor);
        }
    }
}
