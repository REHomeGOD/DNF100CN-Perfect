using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace GMWorkbench
{
    // Old B-version GM panel (GmHttpHost UI + API), ported to a standalone
    // service editing the 1.1 local-file saves. The old panel ran inside
    // the game server with online hot-refresh; this one cannot, so writes
    // while the game server runs are refused unless the UI confirms the
    // force flag (the server holds saves in memory and would overwrite).
    // BCL only (HttpListener), no NuGet, builds offline. No login password:
    // forced loopback bind, LAN access via nginx allow-list proxy.
    public static class Program
    {
        private sealed class Config
        {
            public int Port = 18081;
            public string Bind = "127.0.0.1";
            public string GameRoot = "";
        }

        private static Config _cfg;
        private static GameStore _store;
        private static readonly JsonSerializerOptions JsonOpts =
            new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = false };

        // ---- item catalog (ported from GmHttpHost) --------------------------

        private sealed class CatalogEntry
        {
            public int Id; public string Name; public string NormName;
            public string Kind; public string Path;
        }

        private static volatile CatalogEntry[] _catalog = new CatalogEntry[0];
        private static volatile bool _catalogLoading = true;
        private static volatile string _catalogSource = "100級 Script.pvf (CN100.Items.gz)";
        private static readonly Dictionary<char, char> T2S = BuildT2S();

        private static Dictionary<char, char> BuildT2S()
        {
            const string trad = "裝備強補禮稱寵時護符神話史詩傳說武防飾藥劑經驗疲勞轉覺點幣公會靈結晶寶珠附徽卡隨機選擇換升級護券劍槍鬥師聖職夜魔龍紅藍綠黃紫銀黑雙無歸冒險團圖鑑包書卷軸玉榮辟爐炭深淵導時間奧茲瑪希黑鴉流脈啟顯示門鑰匙進階覺醒鍛造增幅純淨達霸王免修寶箱自選袋體氣擊傷害屬斬鐵鋼銅鑽碎片塊顆瓶罐個張枚隻頭腳護鍊環鐲輔稱號勳紋顏色輝煌閃耀燦爛華麗極終絕滅毀壞創雲霧電風聖潔淨偽異變幻煞魂獄災厄運輪迴移動飛鎧袍褲帶戰兵將軍帥獸蟲魚鳥鳳凰獅鷹龜萬億開關啟閉鎖證書箋紙筆畫冊錄記憶夢願禱賜賞獎勵贈領獲得買賣舖場拍倉庫櫃區鎮莊殿宮樓橋徑嶺海淵業專師藝術奧義秘籍訣陣勢氣波藥劑湯麵餅發臉齒頸歲節慶活動賽週單獨組隊幫與為從對於讓給進來過還這裡邊優良長寬廣輕舊遠內間際處數量額價值費稅錢財貴貧賤榮譽聲級階層質類種碼編單頁條項實際現象狀態況總計體衛守禦襲殺戮討伐徵勝敗復蘇醒覺徹鐵鍛鑄煉熔燒烤煮飾裝點綴繡織縫補還歸收納儲擴張減少縮強硬軟堅脆韌鋒銳鈍損耗節約亂雜純細粗滑澀乾濕冷熱溫暖陰陽響鳴叫喊呼喚唱舞樂曲調韻彈吹打敲擊撞碰擦磨刮切割砍劈刺戳投擲拋丟撿拾抓握抱扛背抬舉推拉拖拽扯撕裂斷折彎曲伸縮捲展鋪蓋遮擋攔阻礙隔離別散聚合併融混粹濃清濁髒污洗滌刷掃除去消滅崩塌陷沉浮漂流淌湧噴灑滴漏滲透過跨越跳躍跑奔馳邁踏踩踢跪躺臥站靠倚潛藏躲避逃竄追趕捕獵誅屠宰烹蒸燃熾烈炎爆轟震顫抖搖晃擺動靜止停頓歇休養療癒治救保護留遺棄捨離開辭告訴說講談論議評價估測驗試考查詢問答應諾許允准批審核定決斷判裁處罰懲戒警告勸導引領帶率統治管理控制操縱駕馭乘騎驅使耗費花賺贏輸賠虧欠借貸還償付繳納捐獻貢奉供給予";
            const string simp = "装备强补礼称宠时护符神话史诗传说武防饰药剂经验疲劳转觉点币公会灵结晶宝珠附徽卡随机选择换升级护券剑枪斗师圣职夜魔龙红蓝绿黄紫银黑双无归冒险团图鉴包书卷轴玉荣辟炉炭深渊导时间奥兹玛希黑鸦流脉启显示门钥匙进阶觉醒锻造增幅纯净达霸王免修宝箱自选袋体气击伤害属斩铁钢铜钻碎片块颗瓶罐个张枚只头脚护链环镯辅称号勋纹颜色辉煌闪耀灿烂华丽极终绝灭毁坏创云雾电风圣洁净伪异变幻煞魂狱灾厄运轮回移动飞铠袍裤带战兵将军帅兽虫鱼鸟凤凰狮鹰龟万亿开关启闭锁证书笺纸笔画册录记忆梦愿祷赐赏奖励赠领获得买卖铺场拍仓库柜区镇庄殿宫楼桥径岭海渊业专师艺术奥义秘籍诀阵势气波药剂汤面饼发脸齿颈岁节庆活动赛周单独组队帮与为从对于让给进来过还这里边优良长宽广轻旧远内间际处数量额价值费税钱财贵贫贱荣誉声级阶层质类种码编单页条项实际现象状态况总计体卫守御袭杀戮讨伐征胜败复苏醒觉彻铁锻铸炼熔烧烤煮饰装点缀绣织缝补还归收纳储扩张减少缩强硬软坚脆韧锋锐钝损耗节约乱杂纯细粗滑涩干湿冷热温暖阴阳响鸣叫喊呼唤唱舞乐曲调韵弹吹打敲击撞碰擦磨刮切割砍劈刺戳投掷抛丢捡拾抓握抱扛背抬举推拉拖拽扯撕裂断折弯曲伸缩卷展铺盖遮挡拦阻碍隔离别散聚合並融混粹浓清浊脏污洗涤刷扫除去消灭崩塌陷沉浮漂流淌涌喷洒滴漏渗透过跨越跳跃跑奔驰迈踏踩踢跪躺卧站靠倚潜藏躲避逃窜追赶捕猎诛屠宰烹蒸燃炽烈炎爆轰震颤抖摇晃摆动静止停顿歇休养疗愈治救保护留遗弃舍离开辞告诉说讲谈论议评价估测验试考查询问答应诺许允准批审核定决断判裁处罚惩戒警告劝导引领带率统治管理控制操纵驾驭乘骑驱使耗费花赚赢输赔亏欠借贷还偿付缴纳捐献贡奉供给予";
            Dictionary<char, char> map = new Dictionary<char, char>();
            int len = Math.Min(trad.Length, simp.Length);
            for (int i = 0; i < len; i++)
                if (trad[i] != simp[i]) map[trad[i]] = simp[i];
            return map;
        }

        private static string NormalizeSearch(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            foreach (char ch in s)
            {
                char c = T2S.TryGetValue(ch, out char mapped) ? mapped : ch;
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        private static void LoadCatalog()
        {
            try
            {
                string[] candidates =
                {
                    Path.Combine(_store.StateDir, "CN100.Items.gz"),
                    Path.Combine(Directory.GetCurrentDirectory(), "CN100.Items.gz"),
                    Path.Combine(AppContext.BaseDirectory, "CN100.Items.gz"),
                    Path.Combine(_store.StateDir, "..", "CN100.Items.gz"),
                    Path.Combine(_store.GameRoot, "CN100.Items.gz"),
                };
                string path = candidates.FirstOrDefault(File.Exists);
                if (path == null)
                {
                    _catalogSource = "未找到 100 級 CN100.Items.gz";
                    Console.WriteLine("gm catalog missing: CN100.Items.gz not found");
                    return;
                }
                List<CatalogEntry> list = new List<CatalogEntry>(300000);
                using (FileStream fs = File.OpenRead(path))
                using (GZipStream gz = new GZipStream(fs, CompressionMode.Decompress))
                using (StreamReader sr = new StreamReader(gz, Encoding.UTF8))
                {
                    sr.ReadLine(); // header
                    string line;
                    while ((line = sr.ReadLine()) != null)
                    {
                        if (line.Length < 4 || line == "END") continue;
                        try
                        {
                            using (JsonDocument doc = JsonDocument.Parse(line))
                            {
                                JsonElement root = doc.RootElement;
                                if (!root.TryGetProperty("id", out JsonElement idEl)
                                    || !idEl.TryGetInt32(out int id) || id <= 0) continue;
                                string name = root.TryGetProperty("name", out JsonElement nEl)
                                    ? (nEl.GetString() ?? "").Trim() : "";
                                if (name.Length == 0) continue;
                                list.Add(new CatalogEntry
                                {
                                    Id = id,
                                    Name = name,
                                    NormName = NormalizeSearch(name),
                                    Kind = root.TryGetProperty("kind", out JsonElement kEl)
                                        ? kEl.GetString() ?? "" : "",
                                    Path = root.TryGetProperty("path", out JsonElement pEl)
                                        ? pEl.GetString() ?? "" : "",
                                });
                            }
                        }
                        catch { /* skip malformed catalog lines */ }
                    }
                }
                _catalog = list.ToArray();
                _catalogSource = "100級 Script.pvf (" + _catalog.Length.ToString("N0") + " 筆)";
                Console.WriteLine("gm catalog loaded " + _catalog.Length + " items from " + path);
            }
            catch (Exception ex)
            {
                _catalogSource = "索引載入失敗";
                Console.WriteLine("gm catalog load error: " + ex.Message);
            }
            finally
            {
                _catalogLoading = false;
            }
        }

        // ---- main -------------------------------------------------------------

        public static int Main(string[] args)
        {
            try { _cfg = LoadConfig(args); }
            catch (Exception ex)
            {
                Console.Error.WriteLine("config error: " + ex.Message);
                return 2;
            }
            // Passwordless by design (LAN-only via nginx proxy): the
            // listener must stay on loopback no matter what config says.
            _cfg.Bind = "127.0.0.1";
            if (string.IsNullOrEmpty(_cfg.GameRoot))
                _cfg.GameRoot = Directory.Exists("/opt/dnf100-cloud/game-11")
                    ? "/opt/dnf100-cloud/game-11"
                    : Directory.GetCurrentDirectory();
            _store = new GameStore(_cfg.GameRoot);

            string prefix = "http://" + _cfg.Bind + ":" + _cfg.Port + "/";
            using (HttpListener listener = new HttpListener())
            {
                listener.Prefixes.Add(prefix);
                try { listener.Start(); }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("listen failed on " + prefix + ": " + ex.Message);
                    return 3;
                }
                Console.WriteLine("GM workbench (old panel UI) listening on " + prefix
                    + " gameRoot=" + _store.GameRoot
                    + " store=" + _store.StorePath
                    + " gameRunning=" + _store.GameRunning());
                Task.Run(() => LoadCatalog());
                while (true)
                {
                    HttpListenerContext ctx;
                    try { ctx = listener.GetContext(); }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine("accept error: " + ex.Message);
                        Thread.Sleep(200);
                        continue;
                    }
                    ThreadPool.QueueUserWorkItem(_ => Handle(ctx));
                }
            }
        }

        private static Config LoadConfig(string[] args)
        {
            Config cfg = new Config();
            string configPath = Environment.GetEnvironmentVariable("GM_WORKBENCH_CONFIG");
            if (string.IsNullOrEmpty(configPath))
            {
                string beside = Path.Combine(AppContext.BaseDirectory, "config.json");
                string cwd = Path.Combine(Directory.GetCurrentDirectory(), "config.json");
                configPath = File.Exists(beside) ? beside : cwd;
            }
            if (File.Exists(configPath))
            {
                using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(configPath)))
                {
                    JsonElement r = doc.RootElement;
                    if (r.TryGetProperty("Port", out JsonElement port)) cfg.Port = port.GetInt32();
                    if (r.TryGetProperty("GameRoot", out JsonElement root)) cfg.GameRoot = root.GetString() ?? "";
                }
                Console.WriteLine("config loaded from " + configPath);
            }
            string envPort = Environment.GetEnvironmentVariable("GM_WORKBENCH_PORT");
            if (!string.IsNullOrEmpty(envPort)) cfg.Port = int.Parse(envPort);
            string envRoot = Environment.GetEnvironmentVariable("GM_WORKBENCH_GAME_ROOT");
            if (!string.IsNullOrEmpty(envRoot)) cfg.GameRoot = envRoot;
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i] == "--root") cfg.GameRoot = args[i + 1];
            if (cfg.Port < 1 || cfg.Port > 65535)
                throw new InvalidDataException("Port out of range: " + cfg.Port);
            return cfg;
        }

        // ---- HTTP plumbing ------------------------------------------------------

        private static void Handle(HttpListenerContext ctx)
        {
            try { Route(ctx); }
            catch (Exception ex)
            {
                Console.Error.WriteLine("request error: " + ex);
                try { WriteJson(ctx, 400, new { ok = false, error = ex.Message }); }
                catch { /* client gone */ }
            }
        }

        private static void Send(HttpListenerContext ctx, int status,
                                 string contentType, byte[] bytes)
        {
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = contentType;
            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["X-Frame-Options"] = "DENY";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }

        private static void WriteJson(HttpListenerContext ctx, int status, object payload)
        {
            string text = JsonSerializer.Serialize(payload, JsonOpts);
            Send(ctx, status, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(text));
        }

        private static JsonDocument ReadJsonBody(HttpListenerContext ctx)
        {
            const int maxBytes = 1048576;
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buffer = new byte[8192];
                int read;
                while ((read = ctx.Request.InputStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ms.Write(buffer, 0, read);
                    if (ms.Length > maxBytes)
                        throw new InvalidDataException("request body too large");
                }
                byte[] body = ms.ToArray();
                return JsonDocument.Parse(body.Length == 0 ? "{}" : Encoding.UTF8.GetString(body));
            }
        }

        private static string ClientIp(HttpListenerContext ctx)
        {
            IPEndPoint ep = ctx.Request.RemoteEndPoint;
            return ep == null ? "?" : ep.Address.ToString();
        }

        // Writes while the game server runs can be overwritten by its next
        // save. The old UI confirms and retries with force=true.
        private static void RequireWritable(JsonElement body)
        {
            bool force = GameStore.PBool(body, "force")
                || (body.ValueKind == JsonValueKind.Object
                    && body.TryGetProperty("payload", out JsonElement payload)
                    && GameStore.PBool(payload, "force"));
            if (_store.GameRunning() && !force)
                throw new InvalidDataException(
                    "FORCE_REQUIRED: 遊戲服務運行中，寫入可能被覆蓋。");
        }

        // ---- routing (old GmHttpHost paths) --------------------------------------

        private static void Route(HttpListenerContext ctx)
        {
            string path = ctx.Request.Url.AbsolutePath;
            string method = ctx.Request.HttpMethod;
            string actor = ClientIp(ctx);

            if (path == "/healthz" && method == "GET")
            {
                Send(ctx, 200, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("ok"));
                return;
            }
            if (path == "/login" || path == "/logout")
            {
                ctx.Response.StatusCode = 303;
                ctx.Response.Headers["Location"] = "/";
                ctx.Response.ContentLength64 = 0;
                ctx.Response.Close();
                return;
            }
            if (method == "GET" && (path == "/" || path == "/gm100" || path == "/gm100/"))
            {
                Send(ctx, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(OldUi.Html));
                return;
            }
            if (method == "GET" && (path == "/api/health" || path == "/api/status"))
            {
                JsonObject node = JsonSerializer.SerializeToNode(_store.StatusData(), JsonOpts) as JsonObject
                                  ?? new JsonObject();
                node["catalogCount"] = _catalog.Length;
                node["catalogLoading"] = _catalogLoading;
                node["catalogSource"] = _catalogSource;
                WriteJson(ctx, 200, new { ok = true, data = node });
                return;
            }
            if (method == "GET" && path == "/api/characters")
            {
                WriteJson(ctx, 200, new { ok = true, data = _store.CharactersData() });
                return;
            }
            if (method == "GET" && path == "/api/items/search")
            {
                ItemSearch(ctx);
                return;
            }
            if (method == "GET" && path == "/api/guild/status")
            {
                WriteJson(ctx, 200, new { ok = true, data = _store.GuildStatusData() });
                return;
            }
            if (method == "POST")
            {
                using (JsonDocument doc = ReadJsonBody(ctx))
                {
                    JsonElement body = doc.RootElement;
                    object data;
                    switch (path)
                    {
                        case "/api/create-account":
                            RequireWritable(body);
                            data = _store.CreateAccountOp(
                                GameStore.PStr(body, "account"), GameStore.PStr(body, "password"), actor);
                            break;
                        case "/api/tutorial/finish":
                            RequireWritable(body);
                            data = _store.TutorialFinish(GameStore.PInt(body, "characterId", 0), actor);
                            break;
                        case "/api/guild/max":
                            RequireWritable(body);
                            data = _store.GuildMaxOp(body, actor);
                            break;
                        case "/api/guild/create":
                            RequireWritable(body);
                            data = _store.GuildCreateOp(body, actor);
                            break;
                        case "/api/guild/join":
                            RequireWritable(body);
                            data = _store.GuildJoinOp(body, actor);
                            break;
                        case "/api/guild/leave":
                            RequireWritable(body);
                            data = _store.GuildLeaveOp(body, actor);
                            break;
                        case "/api/inbox-clear":
                            RequireWritable(body);
                            data = _store.InboxClearOp(GameStore.RequireCharId(body), actor);
                            break;
                        case "/api/gm":
                            data = DispatchGm(body, actor);
                            break;
                        default:
                            WriteJson(ctx, 404, new { ok = false, error = "not found" });
                            return;
                    }
                    WriteJson(ctx, 200, new { ok = true, data });
                    return;
                }
            }
            WriteJson(ctx, 404, new { ok = false, error = "not found" });
        }

        private static readonly HashSet<string> ReadOnlyOps = new HashSet<string>
        {
            "status", "characters", "fatigue-status", "gold-status", "cera-status",
            "quests", "inbox", "gm-counts", "gm-gear", "gm-history", "events-status",
        };

        private static object DispatchGm(JsonElement body, string actor)
        {
            string op = (GameStore.PStr(body, "op") ?? "").Trim();
            if (op.Length == 0) throw new InvalidDataException("缺少 op 參數。");
            JsonElement payload = body.TryGetProperty("payload", out JsonElement p) ? p : body;
            if (!ReadOnlyOps.Contains(op)) RequireWritable(body);
            switch (op)
            {
                case "status": return _store.StatusData();
                case "characters": return _store.CharactersData();
                case "events-status": return _store.EventsData();
                case "events-update": return _store.EventsUpdateOp(payload, actor);
                case "fatigue": return _store.FatigueOp(payload, actor);
                case "gold": return _store.GoldOp(payload, actor);
                case "cera": return _store.CeraOp(payload, actor);
                case "level": return _store.LevelOp(payload, actor);
                case "quests": return _store.QuestsData(payload);
                case "quest-complete": return _store.QuestCompleteOp(payload, actor);
                case "quest-uncomplete": return _store.QuestUncompleteOp(payload, actor);
                case "quest-preview":
                case "quest-level":
                    // Needs the server's embedded quest catalog and its
                    // grow/awaken/event exclusion rules; not replicated
                    // offline. Manual quest complete/uncomplete works.
                    throw new InvalidDataException(
                        "離線工作台不支援一鍵完成等級範圍任務（需服務端任務目錄與排除規則），請用手動完成/取消任務。");
                case "mail": return _store.MailOp(payload, actor);
                case "inbox": return _store.InboxData(payload);
                case "inbox-clear":
                    return _store.InboxClearOp(GameStore.RequireCharId(payload), actor);
                case "gm-counts": return _store.CountsData(payload);
                case "gm-count-set": return _store.CountSetOp(payload, actor);
                case "gm-gear": return _store.GearData(payload);
                case "gm-gear-set": return _store.GearSetOp(payload, actor);
                case "gm-history": return _store.HistoryData(payload);
                case "gm-undo": return _store.UndoOp(payload, actor);
                default:
                    throw new InvalidDataException("未知 GM 操作：" + op + "。");
            }
        }

        private static void ItemSearch(HttpListenerContext ctx)
        {
            System.Collections.Specialized.NameValueCollection q = ctx.Request.QueryString;
            string query = (q["q"] ?? "").Trim();
            string kind = (q["kind"] ?? "").Trim();
            int limit = int.TryParse(q["limit"], out int lim) ? Math.Clamp(lim, 1, 200) : 60;
            CatalogEntry[] catalog = _catalog;
            if (_catalogLoading && catalog.Length == 0)
            {
                WriteJson(ctx, 200, new
                {
                    ok = true, loading = true, total = 0, catalogCount = 0,
                    source = _catalogSource, items = new object[0],
                });
                return;
            }
            string normKind = NormalizeSearch(kind);
            List<CatalogEntry> results = new List<CatalogEntry>(limit);
            int totalMatches = 0;
            if (int.TryParse(query, out int exactId) && exactId > 0)
            {
                foreach (CatalogEntry e in catalog)
                {
                    if (normKind.Length > 0 && NormalizeSearch(e.Kind) != normKind) continue;
                    if (e.Id == exactId)
                    {
                        totalMatches++;
                        if (results.Count < limit) results.Add(e);
                    }
                }
                if (results.Count < limit)
                    foreach (CatalogEntry e in catalog)
                    {
                        if (normKind.Length > 0 && NormalizeSearch(e.Kind) != normKind) continue;
                        if (e.Id != exactId && e.Id.ToString().Contains(query))
                        {
                            totalMatches++;
                            if (results.Count < limit) results.Add(e);
                        }
                    }
            }
            else
            {
                string[] terms = NormalizeSearch(query)
                    .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (CatalogEntry e in catalog)
                {
                    if (normKind.Length > 0 && NormalizeSearch(e.Kind) != normKind) continue;
                    bool ok = true;
                    foreach (string t in terms)
                        if (!e.NormName.Contains(t)) { ok = false; break; }
                    if (!ok) continue;
                    totalMatches++;
                    if (results.Count < limit) results.Add(e);
                }
            }
            WriteJson(ctx, 200, new
            {
                ok = true,
                loading = _catalogLoading,
                total = totalMatches,
                catalogCount = catalog.Length,
                source = _catalogSource,
                items = results.Select(e => new { id = e.Id, name = e.Name, kind = e.Kind, path = e.Path }).ToArray(),
            });
        }
    }
}
