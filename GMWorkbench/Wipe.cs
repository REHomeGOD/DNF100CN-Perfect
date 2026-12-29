using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace GMWorkbench
{
    public sealed partial class GameStore
    {
        private static readonly string[] PreferenceFiles =
            { "shortcut-sale.json", "shortcut-disjoint.json" }; // 以角色 ID 為鍵

        // 一鍵清檔：刪除全部帳號、角色、郵件、拍賣與活動進度，只保留滿級公會。
        // 必須在遊戲服停止時呼叫（Program 的 RunWrite）。
        // 新角色的 100 萬點券、滿格倉庫、自動入會都由遊戲服的創角流程給予，
        // 不在存檔內，清檔後照常生效。config／活動開關／MOD 清單／公告不動。
        public object WipeOp(string actor)
        {
            lock (_gate)
            {
                using (AcquireFileLock(Path.Combine(StateDir, "gm-workbench.lock")))
                {
                    byte[] oldStore = File.Exists(StorePath) ? File.ReadAllBytes(StorePath) : null;
                    byte[] oldAuction = File.Exists(AuctionPath) ? File.ReadAllBytes(AuctionPath) : null;
                    JsonObject store = ParseStore(oldStore);
                    JsonObject auction = ParseAuction(oldAuction);
                    int accounts = ((JsonArray)store["Accounts"]).Count;
                    int characters = ((JsonArray)store["Characters"]).Count;
                    RequireWipeable(store);

                    byte[] newStore = Encode(WipedStore(store, out bool guildKept));
                    byte[] newAuction = Encode(WipedAuction(auction));

                    string backups = Path.Combine(StateDir, "gm-backups");
                    string name = "pre-wipe-" + DateTime.Now.ToString(
                        "yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
                    string backup = Path.Combine(backups, name);
                    Directory.CreateDirectory(backup);
                    WriteSynced(Path.Combine(backup, "store.json"), oldStore);
                    if (oldAuction != null)
                        WriteSynced(Path.Combine(backup, "auction.json"), oldAuction);
                    foreach (string file in PreferenceFiles)
                        if (File.Exists(Path.Combine(StateDir, file)))
                            File.Copy(Path.Combine(StateDir, file), Path.Combine(backup, file));

                    // 主檔最後換上；失敗就把附檔放回，不留下新舊混用的存檔。
                    ReplaceFile(AuctionPath, newAuction);
                    try { ReplaceFile(StorePath, newStore); }
                    catch
                    {
                        if (oldAuction != null) ReplaceFile(AuctionPath, oldAuction);
                        else File.Delete(AuctionPath);
                        throw;
                    }
                    foreach (string file in PreferenceFiles)
                        File.Delete(Path.Combine(StateDir, file));

                    // 清檔備份只留最新一份。
                    foreach (string old in Directory.GetDirectories(backups, "pre-wipe-*"))
                        if (Path.GetFileName(old) != name)
                            try { Directory.Delete(old, true); }
                            catch (Exception ex) { Console.Error.WriteLine("old wipe backup: " + ex.Message); }

                    Audit(actor, "wipe", "accounts=" + accounts + " characters=" + characters
                        + " guildKept=" + guildKept + " backup=" + name);
                    return new
                    {
                        accounts, characters, guildKept, backup,
                        message = "清檔完成：已清除 " + accounts + " 個帳號、" + characters + " 個角色，"
                            + (guildKept ? "滿級公會已保留。" : "滿級公會會在第一位新角色建立時自動產生。"),
                    };
                }
            }
        }

        public void RequireWipeable() => RequireWipeable(LoadStore());

        // 空存檔再清一次只會讓空資料蓋掉上一份備份。
        private static void RequireWipeable(JsonObject store)
        {
            if (((JsonArray)store["Accounts"]).Count == 0 && ((JsonArray)store["Characters"]).Count == 0)
                throw new InvalidDataException("目前沒有任何帳號與角色，不需要清檔。");
        }

        private static JsonObject WipedStore(JsonObject old, out bool guildKept)
        {
            var root = new JsonObject
            {
                ["Accounts"] = new JsonArray(),
                ["Characters"] = new JsonArray(),
                ["NextCharId"] = 1,
            };
            // 新角色依這個名稱自動入會（FreshRoot AutoJoinDefaultGuild），
            // 會長不存在時由首位新角色接任。
            JsonObject book = old["Guilds"] as JsonObject;
            JsonObject guild = (book?["Groups"] as JsonObject)?
                .Select(p => p.Value).OfType<JsonObject>()
                .FirstOrDefault(g => string.Equals(GetString(g, "Name"), DefaultGuildName,
                                                   StringComparison.OrdinalIgnoreCase));
            guildKept = guild != null;
            if (guild == null) return root;

            guild = (JsonObject)guild.DeepClone();
            long id = GetLong(guild, "Id", 1);
            guild["Leader"] = 1; // 首位新角色
            guild["Tier"] = 5;
            guild["Xp"] = Math.Max(GetLong(guild, "Xp", 0), 371740446);
            guild["Funds"] = Math.Max(GetLong(guild, "Funds", 0), 10000000);
            guild["Crystals"] = Math.Max(GetLong(guild, "Crystals", 0), 25000);
            // 這些欄位指向舊角色、舊帳號或舊賽季，拿掉後由遊戲服補預設值；
            // 公告、設施等級、入會方式等其餘欄位原樣保留。
            foreach (string key in new[] { "SmallGroups", "NextSmallGroupId", "Hongbaos",
                         "NextHongbaoId", "Purity", "RankMonth", "RankLast", "RankPrev", "RankClears" })
                guild.Remove(key);
            root["Guilds"] = new JsonObject
            {
                ["Serial"] = Math.Max(GetLong(book, "Serial", 0), id),
                ["Groups"] = new JsonObject { [id.ToString(CultureInfo.InvariantCulture)] = guild },
                ["People"] = new JsonObject(),
                ["Applications"] = new JsonObject(),
            };
            return root;
        }

        // 清空所有集合（郵件、上架、出價、投遞與活動紀錄），數值欄位照舊。
        private static JsonObject WipedAuction(JsonObject old)
        {
            var root = (JsonObject)old.DeepClone();
            root.Remove("Pending"); // 未完成交易的角色已不存在
            foreach (string key in root.Select(p => p.Key).ToArray())
                if (root[key] is JsonArray) root[key] = new JsonArray();
                else if (root[key] is JsonObject) root[key] = new JsonObject();
            root["NextId"] = 1;
            return root;
        }

        private static byte[] Encode(JsonObject root)
        {
            string text = root.ToJsonString();
            JsonNode.Parse(text);
            return Encoding.UTF8.GetBytes(text);
        }

        private static void WriteSynced(string path, byte[] bytes)
        {
            using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
        }

        private static void ReplaceFile(string path, byte[] bytes)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                WriteSynced(temp, bytes);
                File.Move(temp, path, true);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch { /* best effort */ }
            }
        }
    }
}
