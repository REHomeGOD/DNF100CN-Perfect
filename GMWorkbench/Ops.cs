using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace GMWorkbench
{
    // Old B-version GM panel operations (GmApplication + CharStore.GmHttp /
    // GmTools in the retired /opt/dnf100-src tree), reimplemented over the
    // 1.1 local-file save format. Field mapping:
    //   characters  store.json Characters[] + StateJson (gold/cera/fatigue/
    //               level/accepted_quests/completed_quests/tutorial_finished/
    //               equipment/inventory/equipment_craft)
    //   guilds      store.json Guilds{Serial,Groups,People} (1.1 GuildBook;
    //               the B GuildRegistry shape is gone)
    //   mail/inbox  auction.json Mails[]
    //   activities  activities.json {Revision,MasterEnabled,Events[]}
    // All writes go through the same backup/atomic-write/audit protocol as
    // Store.cs. Character edits also record a gm_edits snapshot in the
    // character state (same key the old panel used) so gm-history/gm-undo
    // keep working.
    public sealed partial class GameStore
    {
        // ---- payload helpers ------------------------------------------------

        internal static int PInt(JsonElement p, string key, int fallback)
        {
            return p.ValueKind == JsonValueKind.Object
                && p.TryGetProperty(key, out JsonElement v)
                && v.ValueKind == JsonValueKind.Number
                && v.TryGetInt32(out int n) ? n : fallback;
        }

        internal static long PLong(JsonElement p, string key, long fallback)
        {
            return p.ValueKind == JsonValueKind.Object
                && p.TryGetProperty(key, out JsonElement v)
                && v.ValueKind == JsonValueKind.Number
                && v.TryGetInt64(out long n) ? n : fallback;
        }

        internal static string PStr(JsonElement p, string key)
        {
            return p.ValueKind == JsonValueKind.Object
                && p.TryGetProperty(key, out JsonElement v)
                && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : null;
        }

        internal static bool PBool(JsonElement p, string key)
        {
            return p.ValueKind == JsonValueKind.Object
                && p.TryGetProperty(key, out JsonElement v)
                && v.ValueKind == JsonValueKind.True;
        }

        internal static int RequireCharId(JsonElement p)
        {
            int id = PInt(p, "characterId", 0);
            if (id <= 0) throw new InvalidDataException("characterId 必須是正整數。");
            return id;
        }

        private static List<JsonObject> CharList(JsonObject root)
        {
            return ((JsonArray)root["Characters"]).OfType<JsonObject>().ToList();
        }

        private static List<long> QuestIds(JsonObject state, string key)
        {
            List<long> list = new List<long>();
            JsonArray arr = state[key] as JsonArray;
            if (arr != null)
                foreach (JsonNode n in arr)
                {
                    try { list.Add(n.GetValue<long>()); }
                    catch { /* skip malformed entries, like the server does */ }
                }
            return list;
        }

        private static JsonArray QuestArray(List<long> ids)
        {
            JsonArray arr = new JsonArray();
            foreach (long id in ids) arr.Add(id);
            return arr;
        }

        // ---- character edit with gm_edits snapshot --------------------------

        // mutate(root, character, state) edits state (and root/character for
        // wallet/roster mirrors) and returns the API data payload. Changed
        // state keys are diffed into a gm_edits snapshot for undo.
        private object EditChar(int charId, string label, string actor,
                                Func<JsonObject, JsonObject, JsonObject, object> mutate)
        {
            return EditFileData(StorePath, root =>
            {
                JsonObject c = RequireCharacter(root, charId);
                JsonObject state = ParseState(c);
                JsonObject before = JsonNode.Parse(state.ToJsonString()) as JsonObject;
                object data = mutate(root, c, state);
                InsertSnapshot(before, state, label);
                SaveState(c, state);
                return ("char=" + charId + " name=" + GetString(c, "Name") + " " + label, data);
            }, ParseStore, label, actor).Data;
        }

        private static void InsertSnapshot(JsonObject before, JsonObject after, string label)
        {
            JsonArray changes = new JsonArray();
            HashSet<string> keys = new HashSet<string>();
            foreach (KeyValuePair<string, JsonNode> kv in before) keys.Add(kv.Key);
            foreach (KeyValuePair<string, JsonNode> kv in after) keys.Add(kv.Key);
            foreach (string key in keys)
            {
                if (key == "gm_edits") continue;
                JsonNode b = before[key];
                JsonNode a = after[key];
                if (JsonNode.DeepEquals(b, a)) continue;
                changes.Add(new JsonObject
                {
                    ["Key"] = key,
                    ["Before"] = b == null ? null : b.DeepClone(),
                    ["After"] = a == null ? null : a.DeepClone(),
                });
            }
            if (changes.Count == 0) return;
            JsonArray history = after["gm_edits"] as JsonArray ?? new JsonArray();
            JsonArray next = new JsonArray
            {
                new JsonObject
                {
                    ["Id"] = Guid.NewGuid().ToString("N"),
                    ["Label"] = label,
                    ["Time"] = DateTime.Now.ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    ["Changes"] = changes,
                    ["Slot"] = null,
                }
            };
            foreach (JsonNode item in history.Take(29)) next.Add(item.DeepClone());
            after["gm_edits"] = next;
        }

        // ---- status / characters --------------------------------------------

        public object StatusData()
        {
            JsonObject root = LoadStore();
            return new
            {
                ready = true,
                profile = "FreshRoot",
                backend = "local-file",
                accounts = ((JsonArray)root["Accounts"]).Count,
                characters = ((JsonArray)root["Characters"]).Count,
                gameRunning = GameRunning(),
            };
        }

        public object CharactersData()
        {
            JsonObject root = LoadStore();
            List<JsonObject> chars = CharList(root);
            Dictionary<int, (int Id, string Name, int Level)> guildOf = GuildOfChar(root);
            return chars.OrderBy(c => GetString(c, "AccountId"))
                        .ThenBy(c => GetLong(c, "Slot", 0))
                        .Select(c =>
                        {
                            JsonObject state = ParseState(c);
                            int id = (int)GetLong(c, "Id", 0);
                            string account = GetString(c, "AccountId");
                            (int Id, string Name, int Level) g =
                                guildOf.TryGetValue(id, out var gv) ? gv : (0, "", 0);
                            return new
                            {
                                characterId = id,
                                accountId = account,
                                name = GetString(c, "Name"),
                                level = (int)GetLong(state, "level", GetLong(c, "Level", 1)),
                                job = (int)GetLong(state, "job", GetLong(c, "Job", 0)),
                                growType = (int)GetLong(state, "grow_type", 0),
                                // Standalone file editing cannot know who is
                                // online; the old in-process panel could.
                                online = false,
                                inTown = false,
                                tutorialFinished = IsTrue(state, "tutorial_finished"),
                                guildId = g.Id,
                                guildName = g.Name,
                                guildLevel = g.Level,
                                gold = GetLong(state, "gold", 0),
                                cera = AccountCeraOf(root, account, chars),
                                fatigue = (int)GetLong(state, "fatigue", 156),
                                fatigueLimit = (int)GetLong(state, "fatigue_limit", 156),
                                duelGrade = (int)GetLong(state, "duel_grade", 0),
                                duelWinPoint = GetLong(state, "duel_win_point", 0),
                                duelWins = GetLong(state, "duel_wins", 0),
                            };
                        }).ToArray();
        }

        // ---- role edits -------------------------------------------------------

        public object GoldOp(JsonElement p, string actor)
        {
            int charId = RequireCharId(p);
            long amount = PLong(p, "amount", long.MinValue);
            if (amount == long.MinValue) throw new InvalidDataException("amount 必須是整數。");
            bool set = PBool(p, "set");
            return EditChar(charId, "金幣", actor, (root, c, state) =>
            {
                long before = GetLong(state, "gold", 0);
                long after = ApplyAmount(before, amount, set, "金幣");
                state["gold"] = after;
                return new
                {
                    characterId = charId, before, after,
                    changed = after - before, mode = set ? "set" : "add",
                    note = "金幣已保存，啟服後進遊戲生效。",
                };
            });
        }

        public object CeraOp(JsonElement p, string actor)
        {
            int charId = RequireCharId(p);
            long amount = PLong(p, "amount", long.MinValue);
            if (amount == long.MinValue) throw new InvalidDataException("amount 必須是整數。");
            bool set = PBool(p, "set");
            return EditChar(charId, "點券", actor, (root, c, state) =>
            {
                string account = GetString(c, "AccountId");
                List<JsonObject> chars = CharList(root);
                long before = AccountCeraOf(root, account, chars);
                long after = ApplyAmount(before, amount, set, "點券");
                SetWallet(root, account, after, charId, state);
                return new
                {
                    characterId = charId, beforeCera = before, afterCera = after,
                    changed = after - before, mode = set ? "set" : "add",
                    note = "點券已保存，啟服後進遊戲生效。",
                };
            });
        }

        // AccountCera is authoritative; every character mirrors it in
        // state.cera. The target character's state is the live object the
        // caller saves, so it is updated in place instead of via SaveState.
        private static void SetWallet(JsonObject root, string account, long after,
                                      int targetCharId, JsonObject targetState)
        {
            JsonObject wallets = root["AccountCera"] as JsonObject;
            if (wallets == null)
            {
                wallets = new JsonObject();
                root["AccountCera"] = wallets;
            }
            wallets[account] = after;
            foreach (JsonObject other in CharList(root))
            {
                if (GetString(other, "AccountId") != account) continue;
                if ((int)GetLong(other, "Id", 0) == targetCharId)
                {
                    targetState["cera"] = after;
                }
                else
                {
                    JsonObject s = ParseState(other);
                    s["cera"] = after;
                    SaveState(other, s);
                }
            }
        }

        public object LevelOp(JsonElement p, string actor)
        {
            int charId = RequireCharId(p);
            int level = PInt(p, "level", 0);
            if (level < 1 || level > 100)
                throw new InvalidDataException("level 必須是 1 到 100。");
            return EditChar(charId, "等級", actor, (root, c, state) =>
            {
                long beforeLevel = GetLong(state, "level", GetLong(c, "Level", 1));
                long beforeExp = GetLong(state, "exp", 0);
                state["level"] = level;
                state["exp"] = TotalExpForLevel(level);
                c["Level"] = level;
                return new
                {
                    characterId = charId, beforeLevel, beforeExp,
                    afterLevel = level, afterExp = TotalExpForLevel(level),
                    note = "SP 按等級派生，改級後 SP 自動對上；TP 在 50 級以下本來就是 0。",
                };
            });
        }

        // Duel grade 0..34 （10級..斗神， 20=至尊1), win point and wins.
        // Offline fallback mirrors the hot-channel "duel" op; the snapshot
        // label matches the server so history/undo read the same.
        public object DuelOp(JsonElement p, string actor)
        {
            int charId = RequireCharId(p);
            int grade = PInt(p, "duelGrade", -1);
            long winPoint = PLong(p, "duelWinPoint", -1);
            long wins = PLong(p, "duelWins", -1);
            if (grade < 0 || grade > 34)
                throw new InvalidDataException("决斗等级应在 0 至 34 之间。");
            if (winPoint < 0 || winPoint > 999999999)
                throw new InvalidDataException("决斗胜点超出范围。");
            if (wins < 0 || wins > 999999999)
                throw new InvalidDataException("决斗胜场超出范围。");
            return EditChar(charId, "决斗数据", actor, (root, c, state) =>
            {
                long beforeGrade = GetLong(state, "duel_grade", 0);
                long beforeWinPoint = GetLong(state, "duel_win_point", 0);
                long beforeWins = GetLong(state, "duel_wins", 0);
                state["duel_grade"] = grade;
                state["duel_win_point"] = winPoint;
                state["duel_wins"] = wins;
                return new
                {
                    characterId = charId, beforeGrade, beforeWinPoint, beforeWins,
                    duelGrade = grade, duelWinPoint = winPoint, duelWins = wins,
                    note = "决斗等级/胜点/胜场已保存，啟服後進遊戲生效。",
                };
            });
        }

        public object FatigueOp(JsonElement p, string actor)
        {
            int charId = RequireCharId(p);
            bool full = PBool(p, "full");
            bool set = PBool(p, "set");
            long amount = PLong(p, "amount", PLong(p, "fatigue", long.MinValue));
            if (!full && amount == long.MinValue)
                throw new InvalidDataException("amount 必須是整數，或用 full=true 回滿。");
            if (set && amount < 0)
                throw new InvalidDataException("set 的 amount/fatigue 不能小於 0。");
            if (!set && !full && amount <= 0)
                throw new InvalidDataException("amount 必須是正數，或用 full=true 回滿。");
            return EditChar(charId, "疲勞", actor, (root, c, state) =>
            {
                int limit = (int)GetLong(state, "fatigue_limit", 156);
                long before = GetLong(state, "fatigue", limit);
                long target = set ? amount
                    : full ? limit
                    : Math.Min(limit, before + amount);
                if (target > 65535) throw new InvalidDataException("疲勞不能超過 65535。");
                // The old UI's "999" button: raising the limit keeps the
                // value instead of the old in-process clamp silently
                // discarding it. Daily refill then refills to the new cap.
                if (target > limit) state["fatigue_limit"] = target;
                state["fatigue"] = target;
                state["fatigue_day"] = FatigueDay(DateTimeOffset.UtcNow);
                return new
                {
                    characterId = charId,
                    beforeUsed = Math.Max(0, limit - before), beforeMaximum = limit,
                    afterUsed = Math.Max(0, (int)Math.Max(limit, target) - target),
                    afterMaximum = (int)Math.Max(limit, target),
                    recovered = target - before,
                    note = "已更新疲勞，啟服後進遊戲生效。",
                };
            });
        }

        public object TutorialFinish(int charId, string actor)
        {
            return EditFileData(StorePath, root =>
            {
                int total = 0, updated = 0;
                foreach (JsonObject c in CharList(root))
                {
                    if (charId > 0 && GetLong(c, "Id", 0) != charId) continue;
                    total++;
                    JsonObject state = ParseState(c);
                    if (!IsTrue(state, "tutorial_finished"))
                    {
                        state["tutorial_finished"] = true;
                        SaveState(c, state);
                        updated++;
                    }
                }
                if (charId > 0 && total == 0)
                    throw new InvalidDataException("找不到角色 ID=" + charId + "。");
                // 全部角色略過時一併記住，之後新建的角色也不再進教學。
                if (charId <= 0) File.WriteAllText(Path.Combine(Path.GetDirectoryName(StorePath), "skip-new-tutorial"), "1");
                object data = new { characterId = charId, checkedCount = total, updatedCount = updated };
                return ("tutorial-finish char=" + charId + " updated=" + updated, data);
            }, ParseStore, "tutorial-finish", actor).Data;
        }

        public object CreateAccountOp(string account, string password, string actor)
        {
            account = (account ?? "").Trim();
            if (account.Length < 1 || string.IsNullOrEmpty(password))
                throw new InvalidDataException("請填寫帳號與密碼。");
            // Same PBKDF2 format as CharStore.HashPassword. Like the old
            // panel (and CharStore.CreateAccount), an existing account id
            // is replaced, i.e. its password is reset.
            byte[] salt = RandomNumberGenerator.GetBytes(16);
            byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 100000,
                                                    HashAlgorithmName.SHA256, 32);
            string stored = "pbkdf2-sha256$100000$" + Convert.ToBase64String(salt)
                          + "$" + Convert.ToBase64String(hash);
            return EditFileData(StorePath, root =>
            {
                JsonArray accounts = (JsonArray)root["Accounts"];
                for (int i = accounts.Count - 1; i >= 0; i--)
                {
                    JsonObject a = accounts[i] as JsonObject;
                    if (a != null && GetString(a, "Id") == account) accounts.RemoveAt(i);
                }
                accounts.Add(new JsonObject
                {
                    ["Id"] = account,
                    ["Created"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    ["PasswordHash"] = stored,
                });
                return ("create-account account=" + account, (object)new { account });
            }, ParseStore, "create-account", actor).Data;
        }

        // ---- quests -----------------------------------------------------------

        // 任務名稱表(啟動器任務名稱.js 2941 筆)內嵌,離線讀取也顯示名字;
        // 在線熱通道由遊戲服回傳名稱/類型/等級,兩邊欄位一致。
        private static readonly Lazy<Dictionary<string, string>> QuestNames =
            new Lazy<Dictionary<string, string>>(() =>
            {
                try
                {
                    var asm = typeof(GameStore).Assembly;
                    using (Stream input = asm.GetManifestResourceStream(
                        asm.GetManifestResourceNames().Single(n => n.EndsWith("quest-names.json"))))
                        return JsonSerializer.Deserialize<Dictionary<string, string>>(input)
                            ?? new Dictionary<string, string>();
                }
                catch { return new Dictionary<string, string>(); }
            });

        internal static string QuestName(long id) =>
            QuestNames.Value.TryGetValue(id.ToString(), out string n) ? n : "";

        private static string QuestProgress(JsonObject state, long id)
        {
            string key = id.ToString();
            if (state["npc_quest_ready"] is JsonObject ready
                && ready[key] is JsonValue rv && rv.TryGetValue<bool>(out bool b) && b)
                return "可交付";
            foreach (string field in new[] { "epic_hunt_counts", "quest_clear_counts" })
                if (state[field] is JsonObject map && map[key] != null)
                    return "進度 " + map[key].ToJsonString();
            return "";
        }

        public object QuestsData(JsonElement p)
        {
            int charId = RequireCharId(p);
            JsonObject root = LoadStore();
            JsonObject c = RequireCharacter(root, charId);
            JsonObject state = ParseState(c);
            List<long> active = QuestIds(state, "accepted_quests");
            List<long> done = QuestIds(state, "completed_quests");
            done.Sort();
            return new
            {
                characterId = charId,
                online = false,
                active = active.Select((q, i) => new
                {
                    slot = i, questId = q, name = QuestName(q), grade = "",
                    minLevel = 0, maxLevel = 0, progress = QuestProgress(state, q),
                    triggerValue = 0
                }).ToArray(),
                completedCount = done.Count,
                completed = done.ToArray(),
            };
        }

        public object QuestCompleteOp(JsonElement p, string actor)
        {
            int charId = RequireCharId(p);
            List<long> ids = new List<long>();
            if (p.TryGetProperty("questIds", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in arr.EnumerateArray())
                {
                    if (!item.TryGetInt64(out long v))
                        throw new InvalidDataException("questIds 裡有非整數。");
                    ids.Add(v);
                }
            }
            else if (p.TryGetProperty("questId", out JsonElement one))
            {
                if (!one.TryGetInt64(out long v))
                    throw new InvalidDataException("questId 必須是整數。");
                ids.Add(v);
            }
            ids = ids.Distinct().ToList();
            if (ids.Count < 1 || ids.Count > 100)
                throw new InvalidDataException("一次最多完成 100 個任務，至少 1 個。");
            foreach (long id in ids)
                if (id < 1 || id > 65535)
                    throw new InvalidDataException("任務編號超出範圍：" + id + "。");
            List<long> blocked = ids.Where(id => ProtectedQuests.Reason(id) != null).ToList();
            ids = ids.Except(blocked).ToList();
            if (ids.Count == 0)
                throw new InvalidDataException("任務 " + blocked[0] + " 是" + ProtectedQuests.Reason(blocked[0]) + "，直接標記完成會讓角色失去對應功能，未作改動。");
            return EditChar(charId, "手動完成任務", actor, (root, c, state) =>
            {
                List<long> accepted = QuestIds(state, "accepted_quests");
                List<long> completed = QuestIds(state, "completed_quests");
                List<long> doneNow = new List<long>();
                List<long> already = new List<long>();
                foreach (long id in ids)
                {
                    if (completed.Contains(id)) { already.Add(id); continue; }
                    completed.Add(id);
                    accepted.Remove(id);
                    doneNow.Add(id);
                }
                state["accepted_quests"] = QuestArray(accepted);
                state["completed_quests"] = QuestArray(completed);
                return new
                {
                    characterId = charId,
                    completed = doneNow.ToArray(),
                    alreadyCompleted = already.ToArray(),
                    titlesDelivered = 0,
                    growChanged = false,
                    note = "只標記完成，不發任務獎勵經驗/金幣/物品，不處理轉職/覺醒/稱號。啟服後重新打開任務欄查看。",
                };
            });
        }

        public object QuestUncompleteOp(JsonElement p, string actor)
        {
            int charId = RequireCharId(p);
            long questId = PLong(p, "questId", 0);
            if (questId < 1 || questId > 65535)
                throw new InvalidDataException("questId 必須是 1 到 65535 的整數。");
            return EditChar(charId, "取消完成任務", actor, (root, c, state) =>
            {
                List<long> completed = QuestIds(state, "completed_quests");
                int deleted = completed.Remove(questId) ? 1 : 0;
                state["completed_quests"] = QuestArray(completed);
                return new { characterId = charId, questId, deleted };
            });
        }

        // ---- dungeon counts -----------------------------------------------------

        // Same list as CharStore.GmTools CountsGm (keep both in sync).
        // Values are used counts; stamped entries read 0 when their day/week
        // stamp is stale. Unstamped entries rely on the server's login
        // normalization, so a stale day may show yesterday's use offline
        // until the character logs in once. Virtual keys map onto their
        // state objects in Read/WriteGmCount, mirroring the server.
        private static readonly (string Group, string Title, string Key, int Limit, string Stamp)[] CountsGm =
        {
            ("亡者峽谷", "無盡的祭壇 · 每日入場", "infinite_altar_entries", 3, "day:altar_entry_day"),
            ("亡者峽谷", "極限的祭壇 · 每日入場", "ultimate_altar_entries", 3, "day:altar_entry_day"),
            ("亡者峽谷", "悲嘆之塔 · 每日挑戰", "grief_tower_tries", 2, ""),
            ("亡者峽谷", "艾肯神殿 · 每日入場", "ekern_entries", 3, "day:ekern_day"),
            ("亡者峽谷", "艾肯神殿 · 每日通關", "ekern_clears", 3, "day:ekern_day"),
            ("亡者峽谷", "艾肯試煉 · 每日入場", "ekern_trials", 1, "day:ekern_day"),
            ("哈林", "強襲模式 · 每日入場", "assault_spent", 3, "day:assault_day"),
            ("哈林", "強襲隱藏關 · 每日入場", "assault_hidden_spent", 1, "day:assault_day"),
            ("哈林", "黎明裂縫 · 每日入場", "daybreak_spent", 2, "day:daybreak_day"),
            ("洞察之眼", "洞察之眼 · 每日入場", "oculus_daily", 1, ""),
            ("洞察之眼", "洞察之眼 · 每周入場", "oculus_weekly", 3, ""),
            ("洞察之眼", "洞察之眼 · 每周翻牌", "oculus_reward_weekly", 2, ""),
            ("洞察之眼", "洞察之眼 · 深淵每日獎勵", "oculus_abyss_reward_daily", 1, ""),
            ("魔界大戰", "魔界大戰 · 每日入場", "fiend_daily", 1, ""),
            ("魔界大戰", "魔界大戰 · 每周入場", "fiend_weekly", 1, ""),
            ("流放者山脈", "流放者山脈 · 每日入場", "exile_daily", 1, ""),
            ("流放者山脈", "流放者山脈 · 每周入場", "exile_weekly", 2, ""),
            ("流放者山脈", "流放者山脈 · 首領獎勵", "exile_boss_reward_weekly", 1, ""),
            ("流放者山脈", "流放者山脈 · 翻牌獎勵", "exile_card_weekly", 1, ""),
            ("黑鴉之境", "黑鴉之境 · 每日入場", "blackcrow_daily", 1, ""),
            ("黑鴉之境", "黑鴉之境 · 每周入場", "blackcrow_weekly", 2, ""),
            ("黑鴉之境", "黑鴉之境 · 每周翻牌", "blackcrow_reward_weekly", 1, ""),
            ("黑鴉之境", "黑鴉之境 · 每日最終獎勵", "blackcrow_final_daily", 1, ""),
            ("黑鴉之境", "黑鴉之境 · 每日 522", "blackcrow_daily_522", 1, ""),
            ("黑鴉之境", "黑鴉之境 · 每日 523", "blackcrow_daily_523", 1, ""),
            ("黑鴉之境", "黑鴉之境 · 每日 524", "blackcrow_daily_524", 1, ""),
            ("黑鴉之境", "黑鴉之境 · 每日 525", "blackcrow_daily_525", 1, ""),
            ("攻堅戰", "普雷 · 每日入場", "prey_daily", 1, ""),
            ("攻堅戰", "普雷 · 每周入場", "prey_weekly", 2, ""),
            ("攻堅戰", "超時空漩渦 · 每日入場", "cosmofiend_daily", 1, ""),
            ("攻堅戰", "超時空漩渦 · 每周通關", "cosmofiend_weekly", 2, ""),
            ("攻堅戰", "希洛克攻堅 · 每日入場", "sirocco_raid_daily", 1, ""),
            ("攻堅戰", "希洛克攻堅 · 每周通關", "sirocco_raid_weekly", 2, ""),
            ("攻堅戰", "奧茲瑪 · 每日入場", "ozma_daily", 1, ""),
            ("攻堅戰", "奧茲瑪 · 每周通關", "ozma_weekly", 2, ""),
            ("攻堅戰", "安徒恩 · 每周通關", "anton_week_clears", 2, "week:anton_week"),
            ("其他有限次", "希洛克挑戰 · 每日入場", "sirocochallenge_daily", 1, "day:sirocochallenge_day"),
            ("其他有限次", "希洛克挑戰 · 每周入場", "sirocochallenge_weekly", 2, "week:sirocochallenge_week"),
            ("其他有限次", "作戰的希望 · 每日入場", "hope_daily", 6, "day:hope_day"),
            ("其他有限次", "作戰的希望 · 每周入場", "hope_weekly", 30, "week:hope_week"),
            ("其他有限次", "遺忘之地 · 每日入場", "lost_land_used", 1, ""),
            ("其他有限次", "啟示之夜 · 每日入場", "revelation_daily", 2, ""),
        };

        private static string CountsWeek(DateTimeOffset now)
        {
            var china = now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
            int daysSinceThursday = ((int)china.DayOfWeek - 4 + 7) % 7;
            return china.Date.AddDays(-daysSinceThursday)
                .ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        }

        private static int ServiceDayNumber() =>
            DateOnly.FromDateTime(DateTimeOffset.UtcNow
                .ToOffset(TimeSpan.FromHours(8)).AddHours(-6).Date).DayNumber;

        private static int ReadGmCount(JsonObject state,
            (string Group, string Title, string Key, int Limit, string Stamp) e,
            DateTimeOffset now)
        {
            switch (e.Key)
            {
                case "grief_tower_tries":
                {
                    JsonObject st = state["grief_tower_cn"] as JsonObject;
                    if (st == null || (st["Day"] as JsonValue)?.GetValue<string>()
                        != FatigueDay(now)) return 0;
                    return (st["Cleared"] as JsonValue)?.GetValue<bool>() == true
                        ? 2 : Math.Clamp((int)GetLong(st, "Tries", 0), 0, 2);
                }
                case "lost_land_used":
                {
                    JsonObject st = state["lost_land_day"] as JsonObject;
                    return st != null && GetLong(st, "day", -1) == ServiceDayNumber()
                        && (st["used"] as JsonValue)?.GetValue<bool>() == true ? 1 : 0;
                }
                case "revelation_daily":
                {
                    JsonObject st = state["adventure_special_reward_daily"] as JsonObject;
                    if (st == null || GetLong(st, "day", -1) != ServiceDayNumber())
                        return 0;
                    int[] counts = st["counts"]?.Deserialize<int[]>();
                    return counts != null && counts.Length == 29
                        ? Math.Clamp(counts[21], 0, 2) : 0;
                }
            }
            if (e.Stamp.Length > 0)
            {
                string want = e.Stamp.StartsWith("week:", StringComparison.Ordinal)
                    ? CountsWeek(now) : FatigueDay(now);
                string stampKey = e.Stamp.Substring(e.Stamp.IndexOf(':') + 1);
                if ((state[stampKey] as JsonValue)?.GetValue<string>() != want)
                    return 0;
            }
            return Math.Max(0, (int)GetLong(state, e.Key, 0));
        }

        private static void WriteGmCount(JsonObject state,
            (string Group, string Title, string Key, int Limit, string Stamp) e,
            int value, DateTimeOffset now)
        {
            switch (e.Key)
            {
                case "grief_tower_tries":
                {
                    JsonObject st = state["grief_tower_cn"] as JsonObject
                        ?? new JsonObject();
                    int passed = Math.Max(0, (int)GetLong(st, "Passed", 0));
                    bool cleared = (st["Day"] as JsonValue)?.GetValue<string>()
                            == FatigueDay(now)
                        && (st["Cleared"] as JsonValue)?.GetValue<bool>() == true;
                    if (cleared && value < 2) passed = Math.Max(0, passed - 1);
                    state["grief_tower_cn"] = new JsonObject
                    {
                        ["Day"] = FatigueDay(now), ["Passed"] = passed,
                        ["Tries"] = value, ["Cleared"] = value >= 2 && cleared,
                        ["Entry"] = "00000000-0000-0000-0000-000000000000",
                    };
                    return;
                }
                case "lost_land_used":
                {
                    JsonObject st = state["lost_land_day"] as JsonObject;
                    bool ticket = st != null
                        && GetLong(st, "day", -1) == ServiceDayNumber()
                        && (st["ticket"] as JsonValue)?.GetValue<bool>() == true;
                    state["lost_land_day"] = new JsonObject
                    {
                        ["day"] = ServiceDayNumber(),
                        ["used"] = value > 0, ["ticket"] = ticket,
                    };
                    return;
                }
                case "revelation_daily":
                {
                    JsonObject st =
                        state["adventure_special_reward_daily"] as JsonObject;
                    int[] counts = st != null
                        && GetLong(st, "day", -1) == ServiceDayNumber()
                        ? st["counts"]?.Deserialize<int[]>() ?? new int[29]
                        : new int[29];
                    if (counts.Length != 29) counts = new int[29];
                    counts[21] = value;
                    state["adventure_special_reward_daily"] = new JsonObject
                    {
                        ["day"] = ServiceDayNumber(),
                        ["counts"] = JsonSerializer.SerializeToNode(counts),
                    };
                    return;
                }
                case "sirocochallenge_daily" when value == 0:
                    state.Remove("sirocochallenge_cleared");
                    state.Remove("sirocochallenge_open");
                    break;
            }
            if (e.Stamp.Length > 0)
                state[e.Stamp.Substring(e.Stamp.IndexOf(':') + 1)] =
                    e.Stamp.StartsWith("week:", StringComparison.Ordinal)
                        ? CountsWeek(now) : FatigueDay(now);
            state[e.Key] = value;
        }

        public object CountsData(JsonElement p)
        {
            int charId = RequireCharId(p);
            JsonObject root = LoadStore();
            JsonObject state = ParseState(RequireCharacter(root, charId));
            DateTimeOffset now = DateTimeOffset.UtcNow;
            return new
            {
                day = FatigueDay(now),
                counts = CountsGm.Select(x => new
                {
                    key = x.Key, group = x.Group, label = x.Title,
                    limit = x.Limit, value = ReadGmCount(state, x, now),
                }).ToArray(),
            };
        }

        public object CountSetOp(JsonElement p, string actor)
        {
            int charId = RequireCharId(p);
            string key = PStr(p, "key") ?? "";
            int value = PInt(p, "value", -1);
            var entry = CountsGm.FirstOrDefault(x => x.Key == key);
            if (entry.Key == null || value < 0 || value > entry.Limit)
                throw new InvalidDataException("次數無變化、已刷新或超過範圍。");
            return EditChar(charId, "副本次數", actor, (root, c, state) =>
            {
                WriteGmCount(state, entry, value, DateTimeOffset.UtcNow);
                return new { message = entry.Title + " 已用 " + value + " 次。" };
            });
        }

        public object CountResetOp(JsonElement p, string actor)
        {
            int charId = RequireCharId(p);
            string group = PStr(p, "group") ?? "";
            var targets = CountsGm
                .Where(x => group.Length == 0 || x.Group == group).ToArray();
            if (targets.Length == 0)
                throw new InvalidDataException("未知次數分組：" + group + "。");
            return EditChar(charId, "副本次數", actor, (root, c, state) =>
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                foreach (var e in targets) WriteGmCount(state, e, 0, now);
                return new
                {
                    message = group.Length == 0
                        ? "已重置全部 " + targets.Length + " 項入場次數。"
                        : "已重置「" + group + "」" + targets.Length + " 項入場次數。",
                };
            });
        }

        // ---- gear -----------------------------------------------------------------

        // Worn equipment (state.equipment [[slot,itemId]], craft key
        // slot+65536) plus bag items that already carry an equipment_craft
        // record. The old in-process panel could also list plain bag gear
        // via PVF-derived worn-slot rules; standalone cannot reproduce
        // those, so unrecorded bag equipment is not listed.
        public object GearData(JsonElement p)
        {
            int charId = RequireCharId(p);
            JsonObject root = LoadStore();
            JsonObject state = ParseState(RequireCharacter(root, charId));
            JsonObject craft = state["equipment_craft"] as JsonObject ?? new JsonObject();
            List<object> items = new List<object>();
            JsonArray worn = state["equipment"] as JsonArray;
            if (worn != null)
                foreach (JsonArray row in worn.OfType<JsonArray>())
                {
                    if (row.Count < 2) continue;
                    long slot = NodeLong(row[0]), item = NodeLong(row[1]);
                    if (item <= 0) continue;
                    int key = (int)slot + 65536;
                    JsonObject rec = craft[key.ToString(CultureInfo.InvariantCulture)] as JsonObject;
                    items.Add(new
                    {
                        slot = key, itemId = item, location = "穿戴 " + slot,
                        level = rec == null ? 0 : (int)GetLong(rec, "Upgrade", 0),
                        attribute = rec == null ? 0 : (int)GetLong(rec, "Type", 0),
                        forge = rec == null ? 0 : (int)GetLong(rec, "Forge", 0),
                        quality = rec == null ? 0 : GetLong(rec, "Quality", 0),
                        qualityPercent = QualityPercent(rec == null ? 0 : GetLong(rec, "Quality", 0)),
                    });
                }
            JsonArray bag = state["inventory"] as JsonArray;
            if (bag != null)
                foreach (JsonArray row in bag.OfType<JsonArray>())
                {
                    if (row.Count < 3) continue;
                    long slot = NodeLong(row[0]), item = NodeLong(row[1]), count = NodeLong(row[2]);
                    if (item <= 0 || count != 1) continue;
                    JsonObject rec = craft[slot.ToString(CultureInfo.InvariantCulture)] as JsonObject;
                    if (rec == null || GetLong(rec, "Item", 0) != item) continue;
                    items.Add(new
                    {
                        slot = (int)slot, itemId = item, location = "背包 " + slot,
                        level = (int)GetLong(rec, "Upgrade", 0),
                        attribute = (int)GetLong(rec, "Type", 0),
                        forge = (int)GetLong(rec, "Forge", 0),
                        quality = GetLong(rec, "Quality", 0),
                        qualityPercent = QualityPercent(GetLong(rec, "Quality", 0)),
                    });
                }
            return new { items = items.ToArray() };
        }

        // 品級編碼與服務端一致：100% = 999999998，p<100% = 999999893+p；
        // 0 = 未調整（預設），回 null 讓 UI 顯示「預設」。
        internal static int? QualityPercent(long quality)
        {
            if (quality == 999999998L) return 100;
            if (quality >= 999999893L && quality <= 999999992L)
                return (int)(quality - 999999893L);
            return null;
        }

        // 離線回退的全部 100% 品級：範圍同 GearData（穿戴全部 + 背包已有
        // 打造記錄的單件裝備）；熱通道可用時走服務端，含無記錄背包裝備。
        public object GearQualityAllOp(JsonElement p, string actor)
        {
            int charId = RequireCharId(p);
            return EditChar(charId, "全部裝備品級100%", actor, (root, c, state) =>
            {
                JsonObject craft = state["equipment_craft"] as JsonObject;
                if (craft == null)
                {
                    craft = new JsonObject();
                    state["equipment_craft"] = craft;
                }
                int total = 0, changed = 0;
                void Apply(long slot, long item)
                {
                    string key = slot.ToString(CultureInfo.InvariantCulture);
                    JsonObject rec = craft[key] as JsonObject;
                    if (rec != null && GetLong(rec, "Item", 0) != item) return;
                    total++;
                    if (rec != null && GetLong(rec, "Quality", 0) == 999999998L) return;
                    if (rec == null)
                    {
                        rec = new JsonObject
                        {
                            ["Item"] = item, ["Type"] = 0, ["Value"] = 0, ["Upgrade"] = 0,
                            ["Quality"] = 0, ["Myth"] = "", ["Gems"] = "", ["Emblems"] = null,
                            ["EnchantCard"] = 0, ["EnchantStage"] = 0, ["Forge"] = 0,
                            ["NoDisassembly"] = false, ["NoEpicExchange"] = false,
                            ["GrowthUntil"] = 0, ["PurifiedSoul"] = false,
                        };
                        craft[key] = rec;
                    }
                    rec["Quality"] = 999999998L;
                    changed++;
                }
                JsonArray worn = state["equipment"] as JsonArray;
                if (worn != null)
                    foreach (JsonArray row in worn.OfType<JsonArray>())
                    {
                        if (row.Count < 2) continue;
                        long slot = NodeLong(row[0]), item = NodeLong(row[1]);
                        if (item > 0) Apply(slot + 65536, item);
                    }
                JsonArray bag = state["inventory"] as JsonArray;
                if (bag != null)
                    foreach (JsonArray row in bag.OfType<JsonArray>())
                    {
                        if (row.Count < 3) continue;
                        long slot = NodeLong(row[0]), item = NodeLong(row[1]), count = NodeLong(row[2]);
                        if (item <= 0 || count != 1) continue;
                        JsonObject rec = craft[slot.ToString(CultureInfo.InvariantCulture)] as JsonObject;
                        if (rec == null || GetLong(rec, "Item", 0) != item) continue;
                        Apply(slot, item);
                    }
                if (total == 0)
                    throw new InvalidDataException("此角色目前無可調整品級的裝備。");
                return new
                {
                    message = changed == 0
                        ? "全部 " + total + " 件裝備品級已是 100%，無需調整。"
                        : "全部裝備品級已設為 100%（共 " + total + " 件，本次調整 " + changed + " 件）。",
                    total,
                    changed,
                };
            });
        }

        // 離線回退的一鍵 +15：範圍同 GearQualityAllOp；熱通道可用時走
        // 服務端（含無記錄背包裝備與不可增幅判定）。離線無 PVF 規則，
        // 只跳過未淨化異次元（Type>=128）；已是目標類型且 >=+15 不降級。
        public object GearPlus15Op(JsonElement p, string actor)
        {
            int charId = RequireCharId(p);
            string mode = PStr(p, "mode") ?? "";
            int attribute = PInt(p, "attribute", 0);
            if ((mode != "reinforce" && mode != "amplify")
                || (mode == "amplify" && (attribute < 1 || attribute > 4)))
                throw new InvalidDataException("一鍵 +15 模式或增幅屬性無效，請刷新後重選。");
            int targetType = mode == "amplify" ? attribute : 0;
            string label = mode == "amplify"
                ? "增幅" + new[] { "", "體力", "精神", "力量", "智力" }[attribute] + " +15"
                : "強化 +15";
            return EditChar(charId, "一鍵+15", actor, (root, c, state) =>
            {
                JsonObject craft = state["equipment_craft"] as JsonObject;
                if (craft == null)
                {
                    craft = new JsonObject();
                    state["equipment_craft"] = craft;
                }
                int total = 0, changed = 0, already = 0, skipped = 0;
                void Apply(long slot, long item)
                {
                    string key = slot.ToString(CultureInfo.InvariantCulture);
                    JsonObject rec = craft[key] as JsonObject;
                    if (rec != null && GetLong(rec, "Item", 0) != item) return;
                    total++;
                    long type = rec == null ? 0 : GetLong(rec, "Type", 0);
                    long level = rec == null ? 0 : GetLong(rec, "Upgrade", 0);
                    if (type >= 128) { skipped++; return; }
                    if (type == targetType && level >= 15) { already++; return; }
                    if (rec == null)
                    {
                        rec = new JsonObject
                        {
                            ["Item"] = item, ["Type"] = 0, ["Value"] = 0, ["Upgrade"] = 0,
                            ["Quality"] = 0, ["Myth"] = "", ["Gems"] = "", ["Emblems"] = null,
                            ["EnchantCard"] = 0, ["EnchantStage"] = 0, ["Forge"] = 0,
                            ["NoDisassembly"] = false, ["NoEpicExchange"] = false,
                            ["GrowthUntil"] = 0, ["PurifiedSoul"] = false,
                        };
                        craft[key] = rec;
                    }
                    if (type != targetType) rec["Value"] = 0;
                    rec["Type"] = targetType;
                    rec["Upgrade"] = 15;
                    changed++;
                }
                JsonArray worn = state["equipment"] as JsonArray;
                if (worn != null)
                    foreach (JsonArray row in worn.OfType<JsonArray>())
                    {
                        if (row.Count < 2) continue;
                        long slot = NodeLong(row[0]), item = NodeLong(row[1]);
                        if (item > 0) Apply(slot + 65536, item);
                    }
                JsonArray bag = state["inventory"] as JsonArray;
                if (bag != null)
                    foreach (JsonArray row in bag.OfType<JsonArray>())
                    {
                        if (row.Count < 3) continue;
                        long slot = NodeLong(row[0]), item = NodeLong(row[1]), count = NodeLong(row[2]);
                        if (item <= 0 || count != 1) continue;
                        JsonObject rec = craft[slot.ToString(CultureInfo.InvariantCulture)] as JsonObject;
                        if (rec == null || GetLong(rec, "Item", 0) != item) continue;
                        Apply(slot, item);
                    }
                if (total == 0)
                    throw new InvalidDataException("此角色目前無可調整的裝備。");
                return new
                {
                    message = changed == 0
                        ? "全部裝備已是" + label + "或不可調整（共 " + total + " 件，已達 "
                            + already + " 件，跳過 " + skipped + " 件），無需調整。"
                        : "一鍵" + label + "完成（共 " + total + " 件，調整 " + changed + " 件"
                            + (already > 0 ? "，已達 +15 不降級 " + already + " 件" : "")
                            + (skipped > 0 ? "，跳過 " + skipped + " 件" : "") + "）。",
                    total,
                    changed,
                    already,
                    skipped,
                };
            });
        }

        private static long NodeLong(JsonNode n)
        {
            if (n == null) return 0;
            try { return n.GetValue<long>(); }
            catch
            {
                try { return n.GetValue<int>(); }
                catch
                {
                    try { return (long)n.GetValue<double>(); }
                    catch { return 0; }
                }
            }
        }

        public object GearSetOp(JsonElement p, string actor)
        {
            int charId = RequireCharId(p);
            int slot = PInt(p, "slot", -1);
            int level = PInt(p, "level", -1);
            int forge = PInt(p, "forge", 0);
            // attribute：0=強化，1體力/2精神/3力量/4智力=增幅（與
            // CraftState.Type 一致）；未送或送字串視為不改類型。
            // 離線無 PVF 規則表，改造/不可增幅的拒絕只在熱通道做。
            int attribute = PInt(p, "attribute", -1);
            if (slot < 0 || level < 0 || level > 49 || forge < 0 || forge > 8
                || attribute < -1 || attribute > 4)
                throw new InvalidDataException("裝備已變化或屬性無效，請刷新後重選。");
            return EditChar(charId, "單件裝備", actor, (root, c, state) =>
            {
                long item = GearItemAt(state, slot);
                if (item <= 0)
                    throw new InvalidDataException("裝備已變化或屬性無效，請刷新後重選。");
                JsonObject craft = state["equipment_craft"] as JsonObject;
                if (craft == null)
                {
                    craft = new JsonObject();
                    state["equipment_craft"] = craft;
                }
                string key = slot.ToString(CultureInfo.InvariantCulture);
                JsonObject rec = craft[key] as JsonObject;
                if (rec == null)
                {
                    // Full CraftState shape so the server deserializes it
                    // exactly like a record it wrote itself.
                    rec = new JsonObject
                    {
                        ["Item"] = item, ["Type"] = 0, ["Value"] = 0, ["Upgrade"] = 0,
                        ["Quality"] = 0, ["Myth"] = "", ["Gems"] = "", ["Emblems"] = null,
                        ["EnchantCard"] = 0, ["EnchantStage"] = 0, ["Forge"] = 0,
                        ["NoDisassembly"] = false, ["NoEpicExchange"] = false,
                        ["GrowthUntil"] = 0, ["PurifiedSoul"] = false,
                    };
                    craft[key] = rec;
                }
                if (GetLong(rec, "Item", 0) != item)
                    throw new InvalidDataException("裝備已變化或屬性無效，請刷新後重選。");
                rec["Upgrade"] = level;
                rec["Forge"] = forge;
                if (attribute >= 0)
                {
                    if (GetLong(rec, "Type", 0) != attribute) rec["Value"] = 0;
                    rec["Type"] = attribute;
                }
                int shown = attribute >= 0 ? attribute : (int)GetLong(rec, "Type", 0);
                string label = shown == 0 ? "強化 +" + level
                    : "增幅" + new[] { "", "體力", "精神", "力量", "智力" }[shown] + " +" + level;
                return new { message = "裝備 #" + item + " 已調整為" + label + "。" };
            });
        }

        private static long GearItemAt(JsonObject state, int slot)
        {
            if (slot >= 65536)
            {
                JsonArray worn = state["equipment"] as JsonArray;
                if (worn != null)
                    foreach (JsonArray row in worn.OfType<JsonArray>())
                        if (row.Count >= 2 && NodeLong(row[0]) + 65536 == slot)
                            return NodeLong(row[1]);
                return 0;
            }
            JsonArray bag = state["inventory"] as JsonArray;
            if (bag != null)
                foreach (JsonArray row in bag.OfType<JsonArray>())
                    if (row.Count >= 3 && NodeLong(row[0]) == slot && NodeLong(row[2]) == 1)
                        return NodeLong(row[1]);
            return 0;
        }

        // ---- history / undo ---------------------------------------------------------

        private static string ShowNode(JsonNode x)
        {
            if (x == null) return "無";
            if (x is JsonArray a) return a.Count + " 項";
            if (x is JsonObject o)
                return o["Upgrade"] != null
                    ? "+" + o["Upgrade"] + " 屬性 " + o["Type"]
                    : o.Count + " 項";
            return x.ToString();
        }

        public object HistoryData(JsonElement p)
        {
            int charId = RequireCharId(p);
            JsonObject root = LoadStore();
            JsonObject state = ParseState(RequireCharacter(root, charId));
            JsonArray history = state["gm_edits"] as JsonArray ?? new JsonArray();
            return new
            {
                items = history.OfType<JsonObject>().Select(s => new
                {
                    id = GetString(s, "Id"),
                    label = GetString(s, "Label"),
                    time = GetString(s, "Time"),
                    slot = s["Slot"] == null ? (long?)null : NodeLong(s["Slot"]),
                    conflict = SnapshotConflict(state, s),
                    changes = ((s["Changes"] as JsonArray) ?? new JsonArray())
                        .OfType<JsonObject>()
                        .Select(ch => new
                        {
                            key = GetString(ch, "Key"),
                            before = ShowNode(ch["Before"]),
                            after = ShowNode(ch["After"]),
                        }).ToArray(),
                }).ToArray(),
            };
        }

        private static string SnapshotConflict(JsonObject state, JsonObject snap)
        {
            JsonArray changes = snap["Changes"] as JsonArray;
            if (changes == null) return "記錄損壞";
            foreach (JsonObject ch in changes.OfType<JsonObject>())
            {
                string key = GetString(ch, "Key");
                if (!JsonNode.DeepEquals(state[key], ch["After"]))
                    return "操作後已有新進度";
            }
            return "";
        }

        public object UndoOp(JsonElement p, string actor)
        {
            int charId = RequireCharId(p);
            string id = PStr(p, "snapshot") ?? "";
            return EditFileData(StorePath, root =>
            {
                JsonObject c = RequireCharacter(root, charId);
                JsonObject state = ParseState(c);
                JsonArray history = state["gm_edits"] as JsonArray ?? new JsonArray();
                JsonObject snap = history.OfType<JsonObject>()
                    .FirstOrDefault(s => GetString(s, "Id") == id);
                if (snap == null)
                    throw new InvalidDataException("該角色沒有這條記錄，或已經撤銷。");
                string conflict = SnapshotConflict(state, snap);
                if (conflict.Length > 0)
                    throw new InvalidDataException(conflict + "，已保留新進度。");
                bool ceraTouched = false;
                long ceraBefore = 0;
                foreach (JsonObject ch in ((JsonArray)snap["Changes"]).OfType<JsonObject>())
                {
                    string key = GetString(ch, "Key");
                    JsonNode before = ch["Before"];
                    if (before == null) state.Remove(key);
                    else state[key] = before.DeepClone();
                    if (key == "cera")
                    {
                        ceraTouched = true;
                        ceraBefore = before == null ? 0 : NodeLong(before);
                    }
                }
                JsonArray next = new JsonArray();
                foreach (JsonNode item in history)
                    if (!ReferenceEquals(item, snap)) next.Add(item.DeepClone());
                state["gm_edits"] = next;
                if (state["level"] != null) c["Level"] = NodeLong(state["level"]);
                SaveState(c, state);
                if (ceraTouched)
                    SetWallet(root, GetString(c, "AccountId"), ceraBefore, charId, state);
                string label = GetString(snap, "Label");
                return ("char=" + charId + " undo " + label,
                        (object)new { message = "已撤銷" + label });
            }, ParseStore, "gm-undo", actor).Data;
        }

        // ---- mail / inbox --------------------------------------------------------------

        public object MailOp(JsonElement p, string actor)
        {
            int charId = RequireCharId(p);
            long itemId = PLong(p, "itemId", 0);
            long count = PLong(p, "count", 0);
            long gold = PLong(p, "gold", 0);
            string mode = PStr(p, "mode") ?? "None";
            int level = PInt(p, "level", 0);
            string attribute = PStr(p, "attribute") ?? "None";
            if (level < 0 || level > 31)
                throw new InvalidDataException("level 必須是 0 到 31。");
            if (mode != "None" && mode != "Reinforcement" && mode != "Amplification")
                throw new InvalidDataException("mode 不認識：" + mode + "。");
            if (level != 0 || !string.Equals(mode, "None", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(attribute, "None", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "強化/增幅發放暫不支持：郵件附件只存 itemId/count，帶強化/增幅的裝備領取後會丟屬性；請先發 +0 裝備。");
            string title = PStr(p, "text") ?? PStr(p, "subject") ?? "GM發放";
            string detail = SendMail(charId, itemId, count, gold, title, "", actor);
            return new
            {
                characterId = charId, itemId, count, gold,
                sender = "GM", title, online = false,
                note = "已發到郵箱，啟服後進遊戲開郵箱領取。(" + detail + ")",
            };
        }

        public object InboxData(JsonElement p)
        {
            int charId = RequireCharId(p);
            JsonObject root = LoadStore();
            JsonObject c = RequireCharacter(root, charId);
            List<MailView> mails = Inbox(charId);
            return new
            {
                characterId = charId,
                accountId = GetString(c, "AccountId"),
                name = GetString(c, "Name"),
                level = (int)GetLong(c, "Level", 1),
                inbox = new
                {
                    total = mails.Count,
                    unread = mails.Count(m => !m.Read),
                    mails = mails.Select(m => new
                    {
                        id = m.Id, title = m.Title, sender = m.Sender,
                        gold = m.Gold, items = m.Items,
                        read = m.Read, claimed = m.Claimed,
                    }).ToArray(),
                },
            };
        }

        public object InboxClearOp(int charId, string actor)
        {
            JsonObject store = LoadStore();
            JsonObject c = RequireCharacter(store, charId);
            string account = GetString(c, "AccountId");
            return EditFileData(AuctionPath, root =>
            {
                JsonArray mails = (JsonArray)root["Mails"];
                int removed = 0;
                for (int i = mails.Count - 1; i >= 0; i--)
                {
                    JsonObject m = mails[i] as JsonObject;
                    if (m != null && GetLong(m, "ToCharId", 0) == charId)
                    {
                        mails.RemoveAt(i);
                        removed++;
                    }
                }
                object data = new
                {
                    characterId = charId, accountId = account, removed,
                    note = "已清空該角色郵箱並保存。",
                };
                return ("inbox-clear char=" + charId + " removed=" + removed, data);
            }, ParseAuction, "inbox-clear", actor).Data;
        }

        // ---- guilds (1.1 GuildBook) -------------------------------------------------------

        private const string DefaultGuildName = "阿拉德公会";
        private const string DefaultGuildNotice = "欢迎加入满级公会！";
        private static readonly int[] GuildGoals =
        {
            150000, 305250, 465934, 632241, 804370, 982523, 1166911, 1357753, 1555274, 1759709,
            2394478, 3051465, 3731446, 4435226, 5163638, 5917545, 6697839, 7505443, 8341313, 9206439,
            11892654, 14672886, 17550427, 20528681, 23611175, 26801556, 30103600, 33521215, 37058447, 40719483,
            49139864, 57854958, 66875081, 76210908, 85873489, 95874260, 106225059, 116938135, 128026169, 139502284,
            159298583, 179787752, 200994042, 222942552, 245659260, 269171053, 293505758, 318692178, 344760123, 371740446,
        };
        private static readonly string[] GuildTiers = { "", "初级", "中级", "高级", "守护之翼", "征服之翼" };

        private static JsonObject GuildBookOf(JsonObject root, bool create)
        {
            JsonObject book = root["Guilds"] as JsonObject;
            if (book == null && create)
            {
                book = new JsonObject
                {
                    ["Serial"] = 0,
                    ["Groups"] = new JsonObject(),
                    ["People"] = new JsonObject(),
                };
                root["Guilds"] = book;
            }
            if (book != null)
            {
                if (!(book["Groups"] is JsonObject)) book["Groups"] = new JsonObject();
                if (!(book["People"] is JsonObject)) book["People"] = new JsonObject();
            }
            return book;
        }

        private static int GuildLevelOf(JsonObject g)
        {
            int tier = (int)GetLong(g, "Tier", 1);
            long xp = GetLong(g, "Xp", 0);
            return Math.Min(tier * 10, 1 + GuildGoals.Count(t => xp >= t));
        }

        private Dictionary<int, (int Id, string Name, int Level)> GuildOfChar(JsonObject root)
        {
            Dictionary<int, (int, string, int)> map = new Dictionary<int, (int, string, int)>();
            JsonObject book = GuildBookOf(root, false);
            if (book == null) return map;
            JsonObject groups = (JsonObject)book["Groups"];
            JsonObject people = (JsonObject)book["People"];
            foreach (KeyValuePair<string, JsonNode> kv in people)
            {
                JsonObject member = kv.Value as JsonObject;
                if (member == null) continue;
                long gid = GetLong(member, "Guild", 0);
                if (gid <= 0) continue;
                JsonObject g = groups[gid.ToString(CultureInfo.InvariantCulture)] as JsonObject;
                if (g != null && int.TryParse(kv.Key, out int charId))
                    map[charId] = ((int)gid, GetString(g, "Name"), GuildLevelOf(g));
            }
            return map;
        }

        public object GuildStatusData()
        {
            JsonObject root = LoadStore();
            JsonObject book = GuildBookOf(root, false);
            Dictionary<int, JsonObject> charMap = CharList(root)
                .ToDictionary(c => (int)GetLong(c, "Id", 0));
            List<object> guilds = new List<object>();
            if (book != null)
            {
                JsonObject groups = (JsonObject)book["Groups"];
                JsonObject people = (JsonObject)book["People"];
                foreach (JsonObject g in groups.Select(kv => kv.Value).OfType<JsonObject>()
                             .OrderBy(g => GetLong(g, "Id", 0)))
                {
                    int id = (int)GetLong(g, "Id", 0);
                    int leader = (int)GetLong(g, "Leader", 0);
                    int tier = (int)GetLong(g, "Tier", 1);
                    var members = people
                        .Where(kv => kv.Value is JsonObject m
                                     && GetLong(m, "Guild", 0) == id
                                     && int.TryParse(kv.Key, out int cid)
                                     && charMap.ContainsKey(cid))
                        .Select(kv =>
                        {
                            int cid = int.Parse(kv.Key, CultureInfo.InvariantCulture);
                            JsonObject cr = charMap[cid];
                            JsonObject m = (JsonObject)kv.Value;
                            return new
                            {
                                characterId = cid,
                                accountId = GetString(cr, "AccountId"),
                                name = GetString(cr, "Name"),
                                level = (int)GetLong(cr, "Level", 1),
                                isLeader = cid == leader,
                                grade = cid == leader ? 1
                                    : GetLong(m, "Grade", 0) is >= 2 and <= 4
                                        ? (int)GetLong(m, "Grade", 0) : 4,
                                points = (int)GetLong(m, "Points", 0),
                                monthly = (int)GetLong(m, "Monthly", 0),
                            };
                        })
                        .OrderByDescending(m => m.isLeader)
                        .ThenBy(m => m.characterId)
                        .ToArray();
                    guilds.Add(new
                    {
                        id,
                        name = GetString(g, "Name"),
                        level = GuildLevelOf(g),
                        tier,
                        tierName = tier >= 1 && tier < GuildTiers.Length ? GuildTiers[tier] : "",
                        xp = GetLong(g, "Xp", 0),
                        maxXp = GuildGoals[GuildGoals.Length - 1],
                        funds = GetLong(g, "Funds", 0),
                        maxFunds = 10000000,
                        crystals = GetLong(g, "Crystals", 0),
                        maxCrystals = 25000,
                        notice = GetString(g, "Notice"),
                        leaderId = leader,
                        leaderName = charMap.TryGetValue(leader, out JsonObject lr)
                            ? GetString(lr, "Name") : "",
                        memberCount = members.Length,
                        members,
                    });
                }
            }
            return new
            {
                defaultGuildName = DefaultGuildName,
                maxLevel = 50,
                maxTier = 5,
                maxXp = GuildGoals[GuildGoals.Length - 1],
                maxFunds = 10000000,
                maxCrystals = 25000,
                guilds = guilds.ToArray(),
            };
        }

        private static void EnsureGuildName(string name, JsonObject groups, int keepId)
        {
            if (!Regex.IsMatch(name ?? "", @"^[\p{L}\p{Nd}]{2,12}$"))
                throw new InvalidDataException("公會名稱請用 2 至 12 個中文字或英數字。");
            foreach (JsonObject g in groups.Select(kv => kv.Value).OfType<JsonObject>())
                if (GetLong(g, "Id", 0) != keepId
                    && string.Equals(GetString(g, "Name"), name, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("已有同名公會。");
        }

        private static JsonObject NewGuildGroup(int id, string name, int leader, string notice)
        {
            // Full GuildGroup shape, maxed out like the old panel's
            // BuildMaxGuild: Tier 5, full XP/funds/crystals.
            return new JsonObject
            {
                ["Id"] = id,
                ["Name"] = name,
                ["Leader"] = leader,
                ["Created"] = (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                ["Notice"] = string.IsNullOrWhiteSpace(notice) ? DefaultGuildNotice : notice.Trim(),
                ["Xp"] = GuildGoals[GuildGoals.Length - 1],
                ["Funds"] = 10000000,
                ["Crystals"] = 25000,
                ["Tier"] = 5,
                ["Promotion"] = 0,
                ["Wins"] = 0,
            };
        }

        private static void ApplyMaxGuild(JsonObject g)
        {
            g["Tier"] = 5;
            g["Xp"] = GuildGoals[GuildGoals.Length - 1];
            g["Funds"] = 10000000;
            g["Crystals"] = 25000;
            g["Promotion"] = 0;
        }

        private static void EnsureGuildMember(JsonObject people, int charId, int guildId)
        {
            string key = charId.ToString(CultureInfo.InvariantCulture);
            JsonObject m = people[key] as JsonObject;
            if (m == null)
            {
                // Full GuildMember shape with record defaults.
                m = new JsonObject
                {
                    ["Guild"] = guildId, ["Left"] = -1, ["Login"] = -1, ["Speech"] = -1,
                    ["Week"] = -1, ["Points"] = 0, ["Month"] = 0, ["Monthly"] = 0,
                    ["ClaimedMonth"] = 0, ["Due"] = 0, ["LastClear"] = 0,
                    ["SoloGoal"] = false, ["Memo"] = "", ["Bought"] = null,
                    ["ScrollDay"] = -1, ["Scrolls"] = null, ["ElixirUntil"] = 0,
                    ["ElixirNext"] = 0, ["HallDay"] = -1, ["Timed"] = null,
                };
                people[key] = m;
            }
            else
            {
                m["Guild"] = guildId;
                m["Left"] = -1;
            }
        }

        public object GuildMaxOp(JsonElement p, string actor)
        {
            int? guildId = PInt(p, "guildId", 0) > 0 ? PInt(p, "guildId", 0) : (int?)null;
            string name = PStr(p, "name");
            string notice = PStr(p, "notice");
            int? leader = PInt(p, "leaderCharId", 0) > 0 ? PInt(p, "leaderCharId", 0) : (int?)null;
            bool joinAll = !p.TryGetProperty("joinAll", out JsonElement j)
                           || j.ValueKind == JsonValueKind.True;
            return EditFileData(StorePath, root =>
            {
                List<JsonObject> chars = CharList(root);
                if (chars.Count == 0)
                    throw new InvalidDataException("目前尚未建立任何角色，請先在遊戲內建立至少一個角色後再建立公會。");
                JsonObject book = GuildBookOf(root, true);
                JsonObject groups = (JsonObject)book["Groups"];
                JsonObject people = (JsonObject)book["People"];
                JsonObject target;
                if (guildId.HasValue)
                {
                    target = groups[guildId.Value.ToString(CultureInfo.InvariantCulture)] as JsonObject
                        ?? throw new InvalidDataException("找不到公會 ID=" + guildId.Value + "。");
                }
                else if (groups.Count > 0)
                {
                    target = groups.Select(kv => kv.Value).OfType<JsonObject>()
                        .OrderBy(g => GetLong(g, "Id", 0)).First();
                }
                else
                {
                    int initialLeader = leader.HasValue
                        && chars.Any(c => GetLong(c, "Id", 0) == leader.Value)
                        ? leader.Value : (int)GetLong(chars[0], "Id", 0);
                    string gName = !string.IsNullOrWhiteSpace(name) ? name.Trim() : DefaultGuildName;
                    EnsureGuildName(gName, groups, 0);
                    int id = (int)GetLong(book, "Serial", 0) + 1;
                    book["Serial"] = id;
                    target = NewGuildGroup(id, gName, initialLeader, notice);
                    groups[id.ToString(CultureInfo.InvariantCulture)] = target;
                }
                int targetId = (int)GetLong(target, "Id", 0);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    string trimmed = name.Trim();
                    EnsureGuildName(trimmed, groups, targetId);
                    target["Name"] = trimmed;
                }
                if (notice != null)
                {
                    string trimmedNotice = notice.Trim();
                    if (trimmedNotice.Length > 80)
                        throw new InvalidDataException("公會公告最多 80 個中文字。");
                    target["Notice"] = trimmedNotice;
                }
                if (leader.HasValue)
                {
                    if (!chars.Any(c => GetLong(c, "Id", 0) == leader.Value))
                        throw new InvalidDataException("找不到會長角色 ID=" + leader.Value + "。");
                    target["Leader"] = leader.Value;
                }
                else if (!chars.Any(c => GetLong(c, "Id", 0) == GetLong(target, "Leader", 0)))
                {
                    target["Leader"] = (int)GetLong(chars[0], "Id", 0);
                }
                ApplyMaxGuild(target);
                EnsureGuildMember(people, (int)GetLong(target, "Leader", 0), targetId);
                int joined = 0;
                if (joinAll)
                {
                    foreach (JsonObject c in chars)
                    {
                        int cid = (int)GetLong(c, "Id", 0);
                        JsonObject m = people[cid.ToString(CultureInfo.InvariantCulture)] as JsonObject;
                        if (m != null && GetLong(m, "Guild", 0) == targetId) continue;
                        EnsureGuildMember(people, cid, targetId);
                        joined++;
                    }
                }
                object data = new
                {
                    guildId = targetId,
                    name = GetString(target, "Name"),
                    level = GuildLevelOf(target),
                    tier = (int)GetLong(target, "Tier", 1),
                    funds = GetLong(target, "Funds", 0),
                    crystals = GetLong(target, "Crystals", 0),
                    joined,
                };
                return ("guild-max id=" + targetId + " joined=" + joined, data);
            }, ParseStore, "guild-max", actor).Data;
        }

        public object GuildCreateOp(JsonElement p, string actor)
        {
            string name = (PStr(p, "name") ?? "").Trim();
            int leader = PInt(p, "leaderCharId", 0);
            string notice = PStr(p, "notice");
            return EditFileData(StorePath, root =>
            {
                if (!CharList(root).Any(c => GetLong(c, "Id", 0) == leader))
                    throw new InvalidDataException("找不到角色 ID=" + leader + "。");
                JsonObject book = GuildBookOf(root, true);
                JsonObject groups = (JsonObject)book["Groups"];
                JsonObject people = (JsonObject)book["People"];
                EnsureGuildName(name, groups, 0);
                int id = (int)GetLong(book, "Serial", 0) + 1;
                book["Serial"] = id;
                JsonObject g = NewGuildGroup(id, name, leader, notice);
                groups[id.ToString(CultureInfo.InvariantCulture)] = g;
                EnsureGuildMember(people, leader, id);
                object data = new
                {
                    guildId = id, name, level = GuildLevelOf(g), leaderId = leader,
                };
                return ("guild-create id=" + id + " leader=" + leader, data);
            }, ParseStore, "guild-create", actor).Data;
        }

        public object GuildJoinOp(JsonElement p, string actor)
        {
            int charId = RequireCharId(p);
            int? guildId = PInt(p, "guildId", 0) > 0 ? PInt(p, "guildId", 0) : (int?)null;
            return EditFileData(StorePath, root =>
            {
                JsonObject c = RequireCharacter(root, charId);
                JsonObject book = GuildBookOf(root, true);
                JsonObject groups = (JsonObject)book["Groups"];
                JsonObject people = (JsonObject)book["People"];
                JsonObject target;
                if (guildId.HasValue)
                {
                    target = groups[guildId.Value.ToString(CultureInfo.InvariantCulture)] as JsonObject
                        ?? throw new InvalidDataException("找不到公會 ID=" + guildId.Value + "。");
                }
                else if (groups.Count > 0)
                {
                    target = groups.Select(kv => kv.Value).OfType<JsonObject>()
                        .OrderBy(g => GetLong(g, "Id", 0)).First();
                }
                else
                {
                    int id = (int)GetLong(book, "Serial", 0) + 1;
                    book["Serial"] = id;
                    target = NewGuildGroup(id, DefaultGuildName, charId, DefaultGuildNotice);
                    groups[id.ToString(CultureInfo.InvariantCulture)] = target;
                }
                int targetId = (int)GetLong(target, "Id", 0);
                EnsureGuildMember(people, charId, targetId);
                object data = new
                {
                    characterId = charId, guildId = targetId,
                    guildName = GetString(target, "Name"),
                };
                return ("guild-join char=" + charId + " guild=" + targetId, data);
            }, ParseStore, "guild-join", actor).Data;
        }

        public object GuildLeaveOp(JsonElement p, string actor)
        {
            int charId = RequireCharId(p);
            return EditFileData(StorePath, root =>
            {
                JsonObject book = GuildBookOf(root, false);
                if (book == null)
                    return ("guild-leave char=" + charId + " left=false",
                            (object)new { characterId = charId, left = false });
                JsonObject groups = (JsonObject)book["Groups"];
                JsonObject people = (JsonObject)book["People"];
                string key = charId.ToString(CultureInfo.InvariantCulture);
                JsonObject m = people[key] as JsonObject;
                long gid = m == null ? 0 : GetLong(m, "Guild", 0);
                if (gid <= 0)
                    return ("guild-leave char=" + charId + " left=false",
                            (object)new { characterId = charId, left = false });
                m["Guild"] = 0;
                // Service-day stamp so the server's rejoin cooldown applies
                // exactly as an in-game leave would.
                m["Left"] = DateOnly.FromDateTime(
                    DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).Date).DayNumber;
                JsonObject g = groups[gid.ToString(CultureInfo.InvariantCulture)] as JsonObject;
                if (g != null && GetLong(g, "Leader", 0) == charId)
                {
                    int remaining = people
                        .Where(kv => kv.Value is JsonObject mm && GetLong(mm, "Guild", 0) == gid)
                        .Select(kv => int.TryParse(kv.Key, out int cid) ? cid : 0)
                        .FirstOrDefault(cid => cid > 0);
                    if (remaining > 0) g["Leader"] = remaining;
                    else groups.Remove(gid.ToString(CultureInfo.InvariantCulture));
                }
                object data = new { characterId = charId, left = true, oldGuildId = gid };
                return ("guild-leave char=" + charId + " guild=" + gid, data);
            }, ParseStore, "guild-leave", actor).Data;
        }

        public object GuildGradeOp(JsonElement p, string actor)
        {
            int charId = RequireCharId(p);
            int grade = PInt(p, "grade", 0);
            if (grade < 2 || grade > 4)
                throw new InvalidDataException("等級請選 2 副會長、3 資深會員或 4 普通會員。");
            return EditFileData(StorePath, root =>
            {
                JsonObject book = GuildBookOf(root, false);
                JsonObject people = book?["People"] as JsonObject;
                JsonObject groups = book?["Groups"] as JsonObject;
                string key = charId.ToString(CultureInfo.InvariantCulture);
                JsonObject m = people?[key] as JsonObject;
                long gid = m == null ? 0 : GetLong(m, "Guild", 0);
                JsonObject g = gid > 0
                    ? groups?[gid.ToString(CultureInfo.InvariantCulture)] as JsonObject : null;
                if (m == null || g == null)
                    throw new InvalidDataException("該角色不在任何公會。");
                if (GetLong(g, "Leader", 0) == charId)
                    throw new InvalidDataException("會長等級固定，請先在遊戲內轉讓會長。");
                m["Grade"] = grade;
                string name = CharList(root)
                    .Where(c => GetLong(c, "Id", 0) == charId)
                    .Select(c => GetString(c, "Name")).FirstOrDefault() ?? "";
                object data = new { characterId = charId, name, guildId = gid, grade };
                return ("guild-grade char=" + charId + " grade=" + grade, data);
            }, ParseStore, "guild-grade", actor).Data;
        }

        // ---- activities ---------------------------------------------------------------------

        private string ActivitiesPath
        {
            get { return Path.Combine(StateDir, "activities.json"); }
        }

        private JsonObject ParseActivities(byte[] bytes)
        {
            if (bytes == null)
                return new JsonObject
                {
                    ["Revision"] = 0, ["MasterEnabled"] = false, ["Events"] = new JsonArray(),
                };
            JsonObject root = JsonNode.Parse(System.Text.Encoding.UTF8.GetString(bytes)) as JsonObject;
            if (root == null || !(root["Events"] is JsonArray))
                throw new InvalidDataException("activities.json 結構不完整（缺 Events），拒絕操作。");
            return root;
        }

        private static object EventsView(JsonObject root)
        {
            return new
            {
                revision = GetLong(root, "Revision", 0),
                masterEnabled = IsTrue(root, "MasterEnabled"),
                events = ((JsonArray)root["Events"]).OfType<JsonObject>()
                    .OrderBy(e => GetLong(e, "Id", 0))
                    .Select(e => new
                    {
                        id = GetLong(e, "Id", 0),
                        name = GetString(e, "Name"),
                        enabled = IsTrue(e, "Enabled"),
                        startUtc = e["StartUtc"] == null ? null : e["StartUtc"].ToString(),
                        endUtc = e["EndUtc"] == null ? null : e["EndUtc"].ToString(),
                    }).ToArray(),
            };
        }

        public object EventsData()
        {
            if (!File.Exists(ActivitiesPath))
                return EventsView(ParseActivities(null));
            return EventsView(ParseActivities(File.ReadAllBytes(ActivitiesPath)));
        }

        public object EventsUpdateOp(JsonElement p, string actor)
        {
            // 活動清單由遊戲服建立，離線寫出空清單會讓預設活動消失。
            if (!File.Exists(ActivitiesPath))
                throw new InvalidDataException("還沒有活動設定，請先啟動遊戲伺服器，重新載入活動後再儲存。");
            long revision = PLong(p, "revision", -1);
            bool master = PBool(p, "masterEnabled");
            List<(long Id, string Name, bool Enabled)> changes =
                new List<(long, string, bool)>();
            if (p.TryGetProperty("changes", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (JsonElement e in arr.EnumerateArray())
                    changes.Add((PLong(e, "id", 0), PStr(e, "name") ?? "", PBool(e, "enabled")));
            return EditFileData(ActivitiesPath, root =>
            {
                if (GetLong(root, "Revision", 0) != revision)
                    throw new InvalidDataException("活動設置已被其他操作修改，請刷新後重試");
                JsonArray events = (JsonArray)root["Events"];
                foreach ((long id, string name, bool enabled) in changes)
                {
                    if (id < 1 || id > 65535 || string.IsNullOrWhiteSpace(name) || name.Length > 80)
                        throw new InvalidDataException("活動編號必須在1~65535之間，名稱1~80字");
                    JsonObject existing = events.OfType<JsonObject>()
                        .FirstOrDefault(e => GetLong(e, "Id", 0) == id);
                    if (existing == null)
                    {
                        existing = new JsonObject
                        {
                            ["Id"] = id, ["StartUtc"] = null, ["EndUtc"] = null,
                        };
                        events.Add(existing);
                    }
                    existing["Name"] = name.Trim();
                    existing["Enabled"] = enabled;
                }
                if (events.Count > 256)
                    throw new InvalidDataException("活動最多256項");
                root["MasterEnabled"] = master;
                root["Revision"] = revision + 1;
                // Keep the file sorted by Id like ActivityControl.Update.
                List<JsonNode> sorted = events
                    .OrderBy(e => e is JsonObject o ? GetLong(o, "Id", 0) : 0)
                    .Select(e => e.DeepClone()).ToList();
                events.Clear();
                foreach (JsonNode e in sorted) events.Add(e);
                object data = EventsView(root);
                return ("events-update revision=" + (revision + 1) + " master=" + master, data);
            }, ParseActivities, "events-update", actor).Data;
        }

        // ---- announcement -------------------------------------------------------------------

        // 與遊戲服 GameServer.Announcement 相同的上限，超過直接拒絕，不默默截斷。
        private const int AnnouncementMaxLines = 12, AnnouncementMaxLength = 120;

        private string AnnouncementPath
        {
            get { return Path.Combine(StateDir, "announcement.txt"); }
        }

        private static object AnnouncementView(byte[] bytes)
        {
            string text = bytes == null ? "" : System.Text.Encoding.UTF8.GetString(bytes);
            return new
            {
                exists = bytes != null,
                revision = AnnouncementRevision(bytes),
                lines = AnnouncementLines(text),
            };
        }

        private static string AnnouncementRevision(byte[] bytes)
        {
            return bytes == null ? "none" : Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(bytes));
        }

        private static string[] AnnouncementLines(string text)
        {
            return text.TrimStart('\uFEFF').Split('\n').Select(l => l.Trim())
                .Where(l => l.Length != 0).ToArray();
        }

        public object AnnouncementData()
        {
            return AnnouncementView(File.Exists(AnnouncementPath)
                ? File.ReadAllBytes(AnnouncementPath) : null);
        }

        public object AnnouncementUpdateOp(JsonElement p, string actor)
        {
            string revision = PStr(p, "revision") ?? "";
            if (!p.TryGetProperty("text", out JsonElement value) || value.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("缺少公告內容。");
            string[] lines = AnnouncementLines(value.GetString());
            if (lines.Length > AnnouncementMaxLines)
                throw new InvalidDataException("公告最多 " + AnnouncementMaxLines + " 行，目前 " + lines.Length + " 行。");
            int tooLong = Array.FindIndex(lines, l => l.Length > AnnouncementMaxLength);
            if (tooLong >= 0)
                throw new InvalidDataException("第 " + (tooLong + 1) + " 行有 " + lines[tooLong].Length
                    + " 字，每行最多 " + AnnouncementMaxLength + " 字。");
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(
                string.Concat(lines.Select(l => l + "\n")));
            WriteFileSafely(AnnouncementPath, original =>
            {
                if (AnnouncementRevision(original) != revision)
                    throw new InvalidDataException("公告已被其他人修改，請重新讀取後再改。");
                return bytes;
            }, "announcement-update", "lines=" + lines.Length, actor);
            return AnnouncementView(bytes);
        }
    }
}
