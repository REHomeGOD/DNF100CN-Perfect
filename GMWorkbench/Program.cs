using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace GMWorkbench
{
    // Old B-version GM panel (GmHttpHost UI + API), ported to a standalone
    // service for the 1.1 local-file saves. Writes go through the game
    // server's in-process GM hot channel first (GmChannel -> FreshRoot
    // GmHttpHost on loopback, token auth): applied in memory, persisted
    // via the normal save path, online town characters refreshed live,
    // nobody disconnects. Only when the channel is unavailable (game
    // server down / old build) does it fall back to the old flow of
    // stopping the game service, editing save files, and restarting
    // (RunWrite below) — and the response says so explicitly.
    // BCL only (HttpListener), no NuGet, builds offline. No login password:
    // binds loopback by default, or one private LAN address; clients outside
    // that subnet are always refused (see IsAllowedClient).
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
            // Passwordless by design: only loopback or a private LAN address
            // of this machine is accepted, never a public or wildcard address.
            try { ConfigureBind(_cfg); }
            catch (Exception ex)
            {
                Console.Error.WriteLine("config error: " + ex.Message);
                return 2;
            }
            if (string.IsNullOrEmpty(_cfg.GameRoot))
                _cfg.GameRoot = Directory.Exists("/opt/dnf100-cloud/game-11")
                    ? "/opt/dnf100-cloud/game-11"
                    : Directory.GetCurrentDirectory();
            _store = new GameStore(_cfg.GameRoot);
            GmChannel.Init(_store.GameRoot);

            string prefix = "http://" + _cfg.Bind + ":" + _cfg.Port + "/";
            using (HttpListener listener = new HttpListener())
            {
                listener.Prefixes.Add(prefix);
                // 本機瀏覽器一律可用 127.0.0.1 開啟。
                if (_lanAddress != null) listener.Prefixes.Add("http://127.0.0.1:" + _cfg.Port + "/");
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

        private static IPAddress _lanAddress; // null = loopback only
        private static int _lanPrefix;

        private static void ConfigureBind(Config cfg)
        {
            if (!IPAddress.TryParse((cfg.Bind ?? "").Trim(), out IPAddress ip)
                || ip.AddressFamily != AddressFamily.InterNetwork)
                throw new InvalidDataException("Bind must be an IPv4 address: " + cfg.Bind);
            cfg.Bind = ip.ToString();
            if (IPAddress.IsLoopback(ip))
            {
                cfg.Bind = "127.0.0.1";
                return;
            }
            byte[] b = ip.GetAddressBytes();
            bool isPrivate = b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168);
            if (!isPrivate)
                throw new InvalidDataException("Bind must be 127.0.0.1 or a private LAN address: " + cfg.Bind);
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                foreach (UnicastIPAddressInformation own in nic.GetIPProperties().UnicastAddresses)
                    if (own.Address.Equals(ip))
                    {
                        _lanAddress = ip;
                        _lanPrefix = own.PrefixLength;
                        return;
                    }
            throw new InvalidDataException("Bind address is not assigned to this machine: " + cfg.Bind);
        }

        // The panel has no password, so the peer address is checked on every
        // request: this machine, plus the same subnet when a LAN address is bound.
        private static bool IsAllowedClient(IPAddress peer)
        {
            if (peer == null) return false;
            if (peer.IsIPv4MappedToIPv6) peer = peer.MapToIPv4();
            if (IPAddress.IsLoopback(peer)) return true;
            if (_lanAddress == null || peer.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] a = _lanAddress.GetAddressBytes(), b = peer.GetAddressBytes();
            for (int bit = 0; bit < _lanPrefix; bit++)
                if (((a[bit / 8] ^ b[bit / 8]) & (0x80 >> (bit % 8))) != 0) return false;
            return _lanPrefix > 0 || _lanAddress.Equals(peer);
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
                    if (r.TryGetProperty("Bind", out JsonElement bind)) cfg.Bind = bind.GetString() ?? "";
                    if (r.TryGetProperty("GameRoot", out JsonElement root)) cfg.GameRoot = root.GetString() ?? "";
                }
                Console.WriteLine("config loaded from " + configPath);
            }
            string envPort = Environment.GetEnvironmentVariable("GM_WORKBENCH_PORT");
            if (!string.IsNullOrEmpty(envPort)) cfg.Port = int.Parse(envPort);
            string envBind = Environment.GetEnvironmentVariable("GM_WORKBENCH_BIND");
            if (!string.IsNullOrEmpty(envBind)) cfg.Bind = envBind;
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
            try
            {
                if (!IsAllowedClient(ctx.Request.RemoteEndPoint?.Address))
                {
                    ctx.Response.StatusCode = 403;
                    ctx.Response.ContentLength64 = 0;
                    ctx.Response.Close();
                    return;
                }
                Route(ctx);
            }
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

        // ---- write serialization: stop game -> write -> start game --------
        //
        // The game server loads store.json into memory once and rewrites
        // the whole file on every save, so an external edit made while it
        // runs is silently overwritten (this is why granting cera from the
        // panel appeared to do nothing). Wrap every write op: if the game
        // service is running, stop it first (its shutdown save lands before
        // our edit), apply the edit, then start it again so it reloads the
        // edited save. Set GM_WORKBENCH_GAME_SERVICE=none to disable (tests
        // / manual stop-start workflows).
        private static readonly object _writeGate = new object();

        private static string GameServiceName()
        {
            string name = Environment.GetEnvironmentVariable("GM_WORKBENCH_GAME_SERVICE");
            if (name == null) return "dnf100.service";
            name = name.Trim();
            return (name.Length == 0 || name == "none") ? "" : name;
        }

        private static void Systemctl(string verb, string unit)
        {
            string exe = Environment.GetEnvironmentVariable("GM_WORKBENCH_SYSTEMCTL");
            if (string.IsNullOrEmpty(exe)) exe = "systemctl";
            ProcessStartInfo psi = new ProcessStartInfo(exe, verb + " " + unit)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using (Process proc = Process.Start(psi))
            {
                string err = proc.StandardError.ReadToEnd();
                proc.StandardOutput.ReadToEnd();
                if (!proc.WaitForExit(60000))
                {
                    try { proc.Kill(); } catch { }
                    throw new InvalidDataException(
                        "systemctl " + verb + " " + unit + " 超時。");
                }
                if (proc.ExitCode != 0)
                    throw new InvalidDataException(
                        "systemctl " + verb + " " + unit + " 失敗：" + err.Trim());
            }
        }

        private static object RunWrite(Func<object> op)
        {
            lock (_writeGate)
            {
                string unit = GameServiceName();
                bool wasRunning = _store.GameRunning();
                // 無法代為停服時不能硬寫：遊戲服下次存檔會把改動蓋掉。
                if (wasRunning && (unit.Length == 0 || OperatingSystem.IsWindows()))
                    throw new InvalidDataException(
                        "未保存：遊戲伺服器執行中，但工作台連不上它的 GM 熱更新通道。"
                        + (OperatingSystem.IsWindows()
                            ? "請用最新版「一鍵部置windows環境.CMD」重新部署；自行啟動伺服器時，要先設定環境變數 DNF_GM_HTTP=1。"
                            : "請重啟遊戲伺服器後再試，或先停止伺服器再保存。"));
                if (wasRunning)
                {
                    Console.WriteLine("[gm-write] stopping " + unit + " for save edit");
                    Systemctl("stop", unit);
                    for (int i = 0; i < 50 && _store.GameRunning(); i++)
                        Thread.Sleep(200);
                    if (_store.GameRunning())
                        throw new InvalidDataException(
                            "遊戲服務未能停止，已取消寫入以免存檔被覆蓋。");
                }
                try
                {
                    return op();
                }
                finally
                {
                    if (wasRunning)
                    {
                        Console.WriteLine("[gm-write] starting " + unit + " after save edit");
                        try { Systemctl("start", unit); }
                        catch (Exception ex)
                        {
                            Console.Error.WriteLine(
                                "[gm-write] restart failed: " + ex.Message);
                            throw new InvalidDataException(
                                "存檔已寫入，但遊戲服務重啟失敗，請手動啟動 " + unit + "：" + ex.Message);
                        }
                    }
                }
            }
        }

        // 遊戲服把整份存檔放在記憶體，清檔必須停服改檔再啟動。
        private static object WipeAll(string actor)
        {
            bool wasRunning = _store.GameRunning();
            if (wasRunning && (GameServiceName().Length == 0 || OperatingSystem.IsWindows()))
                throw new InvalidDataException("未清檔：請先停止遊戲伺服器，再按一次「一鍵清檔」。");
            _store.RequireWipeable(); // 沒有資料就不必停服
            object result = RunWrite(() => _store.WipeOp(actor));
            if (!wasRunning) return result;
            bool ready = false;
            for (int i = 0; i < 60 && !ready; i++)
            {
                Thread.Sleep(1000);
                ready = GmChannel.Enabled
                    ? GmChannel.TryCall("status", default, out _, out _)
                    : _store.GameRunning();
            }
            JsonNode node = JsonSerializer.SerializeToNode(result, JsonOpts);
            node["message"] = (string)node["message"] + (ready
                ? "伺服器已重新啟動，玩家需重新註冊帳號。"
                : "伺服器尚未回應，請檢查服務狀態。");
            return node;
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
                JsonObject node;
                if (GmChannel.TryCall("status", default, out JsonElement hotStatus, out _)
                    && JsonNode.Parse(hotStatus.GetRawText()) is JsonObject hotNode)
                {
                    node = hotNode;
                    node["gameRunning"] = true;
                    node["gmChannel"] = true;
                }
                else
                {
                    node = JsonSerializer.SerializeToNode(_store.StatusData(), JsonOpts) as JsonObject
                           ?? new JsonObject();
                    node["gmChannel"] = false;
                }
                node["catalogCount"] = _catalog.Length;
                node["catalogLoading"] = _catalogLoading;
                node["catalogSource"] = _catalogSource;
                WriteJson(ctx, 200, new { ok = true, data = node });
                return;
            }
            if (method == "GET" && path == "/api/characters")
            {
                object data = GmChannel.TryCall("workbench-characters", default,
                                    out JsonElement hotChars, out _)
                    ? (object)hotChars
                    : _store.CharactersData();
                WriteJson(ctx, 200, new { ok = true, data });
                return;
            }
            if (method == "GET" && path == "/api/items/search")
            {
                ItemSearch(ctx);
                return;
            }
            if (method == "GET" && path == "/api/guild/status")
            {
                object data = GmChannel.TryCall("guild-status", default,
                                    out JsonElement hotGuild, out _)
                    ? (object)hotGuild
                    : _store.GuildStatusData();
                WriteJson(ctx, 200, new { ok = true, data });
                return;
            }
            // GB-80: 智能队友面板代理（只经 127.0.0.1:18082 GM 通道）
            if (path.StartsWith("/api/companions/", StringComparison.Ordinal))
            {
                string companionOp = (method == "GET" && path == "/api/companions/online") ? "companion-gm-online"
                    : (method == "POST" && path == "/api/companions/state") ? "companion-gm-state"
                    : (method == "POST" && path == "/api/companions/save") ? "companion-gm-save"
                    : (method == "POST" && path == "/api/companions/rename") ? "companion-gm-rename"
                    : null;
                if (companionOp == null)
                {
                    WriteJson(ctx, 404, new { ok = false, error = "not found" });
                    return;
                }
                JsonElement companionBody = default;
                JsonDocument companionDoc = null;
                try
                {
                    if (method == "POST")
                    {
                        companionDoc = ReadJsonBody(ctx);
                        companionBody = companionDoc.RootElement;
                    }
                    if (!GmChannel.TryCall(companionOp, companionBody, out JsonElement companionData, out string companionErr))
                    {
                        WriteJson(ctx, 502, new { ok = false, error = companionErr ?? "GM 通道不可用" });
                        return;
                    }
                    WriteJson(ctx, 200, new { ok = true, data = companionData });
                }
                finally { if (companionDoc != null) companionDoc.Dispose(); }
                return;
            }
            if (method == "POST")
            {
                using (JsonDocument doc = ReadJsonBody(ctx))
                {
                    JsonElement body = doc.RootElement;
                    object data;
                    if (path == "/api/character-delete")
                    {
                        // 只經遊戲服刪除：離線改檔無法一併清掉記憶體與附檔的紀錄，不走停服回退。
                        if (!GmChannel.TryCall("character-delete", body,
                                out JsonElement deleted, out string deleteError))
                            throw new InvalidDataException("未刪除：" + deleteError);
                        _store.Audit(actor, "character-delete",
                            "char=" + GameStore.RequireCharId(body));
                        data = MarkHot(deleted);
                    }
                    else if (path == "/api/wipe")
                    {
                        // 面板沒有密碼：要求 JSON 類型，瀏覽器就不會放行其他網站代送的清檔請求。
                        if (!(ctx.Request.ContentType ?? "").StartsWith("application/json",
                                StringComparison.OrdinalIgnoreCase)
                            || GameStore.PStr(body, "confirm") != "WIPE")
                            throw new InvalidDataException("清檔需從工作台確認後執行。");
                        data = WipeAll(actor);
                    }
                    else if (path == "/api/gm")
                    {
                        data = DispatchGm(body, actor);
                    }
                    else if (HotOpForPath(path) != null
                             && GmChannel.TryCall(HotOpForPath(path), body,
                                    out JsonElement hotData, out _))
                    {
                        data = MarkHot(hotData);
                    }
                    else
                    {
                        string fallbackReason = HotOpForPath(path) == null
                            ? null : LastHotError(path, body);
                        data = WrapFallback(RunWrite(() =>
                        {
                            switch (path)
                            {
                                case "/api/create-account":
                                    return _store.CreateAccountOp(
                                        GameStore.PStr(body, "account"), GameStore.PStr(body, "password"), actor);
                                case "/api/tutorial/finish":
                                    return _store.TutorialFinish(GameStore.PInt(body, "characterId", 0), actor);
                                case "/api/guild/max":
                                    return _store.GuildMaxOp(body, actor);
                                case "/api/guild/create":
                                    return _store.GuildCreateOp(body, actor);
                                case "/api/guild/join":
                                    return _store.GuildJoinOp(body, actor);
                                case "/api/guild/leave":
                                    return _store.GuildLeaveOp(body, actor);
                                case "/api/guild/grade":
                                    return _store.GuildGradeOp(body, actor);
                                case "/api/inbox-clear":
                                    return _store.InboxClearOp(GameStore.RequireCharId(body), actor);
                                default:
                                    throw new InvalidDataException("not found");
                            }
                        }), fallbackReason);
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
            "quests", "inbox", "gm-counts", "gm-gear", "gm-history", "events-status", "duel-status", "pickup-broadcast-status",
        };

        private static object DispatchGm(JsonElement body, string actor)
        {
            string op = (GameStore.PStr(body, "op") ?? "").Trim();
            if (op.Length == 0) throw new InvalidDataException("缺少 op 參數。");
            if (op == "character-delete")
                throw new InvalidDataException("請用「刪除角色」按鈕。");
            JsonElement payload = body.TryGetProperty("payload", out JsonElement p) ? p : body;
            // 熱更新優先：業務錯誤由 GmChannel 直接拋出（不回退停服）。
            if (GmChannel.TryCall(op, payload, out JsonElement hotData,
                                  out string hotError))
                return op == "gm-gear" ? EnrichGearNames(MarkHot(hotData)) : MarkHot(hotData);
            Console.WriteLine("[gm-hot] channel unavailable for " + op
                + ": " + hotError + " (falling back)");
            if (ReadOnlyOps.Contains(op))
            {
                object read = DispatchGmOp(op, payload, actor);
                return op == "gm-gear" ? EnrichGearNames(read) : read;
            }
            return WrapFallback(
                RunWrite(() => DispatchGmOp(op, payload, actor)), hotError);
        }

        // 非 /api/gm 的寫入路徑對應的熱更新操作名。
        private static string HotOpForPath(string path)
        {
            switch (path)
            {
                case "/api/create-account": return "create-account";
                case "/api/tutorial/finish": return "tutorial-finish";
                case "/api/guild/max": return "guild-max";
                case "/api/guild/create": return "guild-create";
                case "/api/guild/join": return "guild-join";
                case "/api/guild/leave": return "guild-leave";
                case "/api/guild/grade": return "guild-grade";
                case "/api/inbox-clear": return "inbox-clear";
                default: return null;
            }
        }

        // 上面 TryCall 失敗時的原因（重查一次健康狀態給面板提示用；
        // 寫入本身已由回退流程完成，這裡不重送操作）。
        private static string LastHotError(string path, JsonElement body)
        {
            return GmChannel.Enabled
                ? "GM 熱更新通道不可用，遊戲服可能未啟動或仍是舊版"
                : "GM 熱更新通道已停用";
        }

        // 裝備名稱只在工作台的 PVF 物品目錄裡（服務端無名稱表）：
        // gm-gear 結果逐件補 name，目錄未載入完時留空，UI 顯示 ID。
        private static CatalogEntry[] _nameCatalog;
        private static Dictionary<int, string> _nameById;

        private static object EnrichGearNames(object data)
        {
            JsonNode node = data as JsonNode
                ?? JsonSerializer.SerializeToNode(data, JsonOpts);
            if (!(node is JsonObject obj) || !(obj["items"] is JsonArray items))
                return data;
            CatalogEntry[] catalog = _catalog;
            if (!ReferenceEquals(catalog, _nameCatalog))
            {
                var map = new Dictionary<int, string>();
                foreach (CatalogEntry e in catalog)
                    if (!map.ContainsKey(e.Id)) map[e.Id] = e.Name;
                _nameById = map;
                _nameCatalog = catalog;
            }
            foreach (JsonNode entry in items)
            {
                if (!(entry is JsonObject gear)) continue;
                long id = 0;
                try { id = gear["itemId"]?.GetValue<long>() ?? 0; } catch { }
                string name;
                gear["name"] = id > 0 && id <= int.MaxValue
                    && _nameById.TryGetValue((int)id, out name) ? name : "";
            }
            return obj;
        }

        private static object MarkHot(JsonElement data)
        {
            if (data.ValueKind == JsonValueKind.Object
                && JsonNode.Parse(data.GetRawText()) is JsonObject node)
            {
                node["hotUpdate"] = true;
                return node;
            }
            return data;
        }

        // 回退停服寫入時在回應中明確標記，面板會跳提示，不靜默。
        private static object WrapFallback(object data, string reason)
        {
            if (reason == null) return data;
            Console.WriteLine("[gm-hot] fallback stop-service write: " + reason);
            JsonNode node = JsonSerializer.SerializeToNode(data, JsonOpts);
            if (node is JsonObject obj)
            {
                obj["hotUpdate"] = false;
                obj["fallbackNote"] = reason
                    + "；本次已改走停服寫入（遊戲服已自動重啟，玩家需重新登入）。";
                return obj;
            }
            return data;
        }

        private static object DispatchGmOp(string op, JsonElement payload, string actor)
        {
            switch (op)
            {
                case "status": return _store.StatusData();
                case "characters": return _store.CharactersData();
                case "pickup-broadcast-status":
                case "pickup-broadcast-update":
                case "pickup-broadcast-test":
                    // 拾取播報設定與發送都在遊戲服進程內，離線無法代辦，
                    // 也不走停服寫入（設定檔由遊戲服持有）。
                    throw new InvalidDataException(
                        "GM 熱更新通道不可用，拾取播報需遊戲服在線才能讀取/保存/測試，請等遊戲服啟動後再試。");
                case "events-status": return _store.EventsData();
                case "events-update": return _store.EventsUpdateOp(payload, actor);
                case "fatigue": return _store.FatigueOp(payload, actor);
                case "gold": return _store.GoldOp(payload, actor);
                case "cera": return _store.CeraOp(payload, actor);
                case "level": return _store.LevelOp(payload, actor);
                case "duel": return _store.DuelOp(payload, actor);
                case "quests": return _store.QuestsData(payload);
                case "quest-complete": return _store.QuestCompleteOp(payload, actor);
                case "quest-uncomplete": return _store.QuestUncompleteOp(payload, actor);
                case "quest-preview":
                case "quest-level":
                    // Needs the server's embedded quest catalog and its
                    // grow/awaken/event exclusion rules; not replicated
                    // offline. Manual quest complete/uncomplete works.
                    throw new InvalidDataException(
                        "GM 熱更新通道不可用，離線模式不支援一鍵完成等級範圍任務（需服務端任務目錄與排除規則），請用手動完成/取消任務，或等遊戲服啟動後再試。");
                case "mail": return _store.MailOp(payload, actor);
                case "inbox": return _store.InboxData(payload);
                case "inbox-clear":
                    return _store.InboxClearOp(GameStore.RequireCharId(payload), actor);
                case "gm-counts": return _store.CountsData(payload);
                case "gm-count-set": return _store.CountSetOp(payload, actor);
                case "gm-count-reset": return _store.CountResetOp(payload, actor);
                case "gm-gear": return _store.GearData(payload);
                case "gm-gear-set": return _store.GearSetOp(payload, actor);
                case "gm-gear-quality-all": return _store.GearQualityAllOp(payload, actor);
                case "gm-gear-plus15": return _store.GearPlus15Op(payload, actor);
                case "gm-history": return _store.HistoryData(payload);
                case "gm-undo": return _store.UndoOp(payload, actor);
                default:
                    throw new InvalidDataException("未知 GM 操作：" + op + "。");
            }
        }

        private static readonly Lazy<char[]> HanInitials = new(() =>
        {
            const string first = "啊芭擦搭蛾发噶哈击喀垃妈拿哦啪期然撒塌挖昔压匝";
            const string letters = "ABCDEFGHJKLMNOPQRSTWXYZ";
            var gbk = System.Text.CodePagesEncodingProvider.Instance.GetEncoding(936);
            if (gbk == null) return Array.Empty<char>();
            var bytes = new byte[3755 * 2];
            for (int i = 0; i < bytes.Length / 2; i++)
            {
                bytes[2 * i] = (byte)(0xB0 + i / 94);
                bytes[2 * i + 1] = (byte)(0xA1 + i % 94);
            }
            var map = new char[0xA000 - 0x4E00];
            int group = -1;
            foreach (char c in gbk.GetString(bytes))
            {
                if (group + 1 < first.Length && c == first[group + 1]) group++;
                if (group < 0 || c < '一' || c > '鿿') return Array.Empty<char>();
                map[c - 0x4E00] = letters[group];
            }
            return group == letters.Length - 1 ? map : Array.Empty<char>();
        });

        private static bool MatchesInitials(string name, string query, char[] map)
        {
            int matched = 0, start = 0;
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i], initial;
                if (char.IsAsciiLetter(c))
                {
                    if (i > 0 && char.IsAsciiLetter(name[i - 1]) &&
                        !(char.IsAsciiLetterLower(name[i - 1]) && char.IsAsciiLetterUpper(c))) continue;
                    initial = char.ToUpperInvariant(c);
                }
                else if (char.IsWhiteSpace(c) || char.IsPunctuation(c)) continue;
                else initial = (uint)(c - 0x4E00) < (uint)map.Length ? map[c - 0x4E00] : ' ';
                if (initial == query[matched])
                {
                    if (matched == 0) start = i;
                    if (++matched == query.Length) return true;
                }
                else if (matched != 0)
                {
                    i = start;
                    matched = 0;
                }
            }
            return false;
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
                string initials = query.Length >= 2 && query.All(char.IsAsciiLetter) ? query.ToUpperInvariant() : null;
                char[] initMap = initials == null ? Array.Empty<char>() : HanInitials.Value;
                foreach (CatalogEntry e in catalog)
                {
                    if (normKind.Length > 0 && NormalizeSearch(e.Kind) != normKind) continue;
                    bool ok = true;
                    foreach (string t in terms)
                        if (!e.NormName.Contains(t)) { ok = false; break; }
                    if (!ok && initials != null && MatchesInitials(e.Name ?? "", initials, initMap)) ok = true;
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
