#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed class GmHttpHost
{
    private readonly int _port;
    private readonly CharStore _store;
    private readonly GmApplication _app;
    private readonly FileLog _log;
    private TcpListener? _listener;
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    private sealed record CatalogEntry(int Id, string Name, string NormName, string Kind, string Path);
    private volatile CatalogEntry[] _catalog = Array.Empty<CatalogEntry>();
    private volatile bool _catalogLoading = true;
    private volatile string _catalogSource = "100級 Script.pvf (CN100.Items.gz)";

    private static readonly Dictionary<char, char> T2S = BuildT2S();

    private static Dictionary<char, char> BuildT2S()
    {
        const string trad = "裝備強補禮稱寵時護符神話史詩傳說武防飾藥劑經驗疲勞轉覺點幣公會靈結晶寶珠附徽卡隨機選擇換升級護券劍槍鬥師聖職夜魔龍紅藍綠黃紫銀黑雙無歸冒險團圖鑑包書卷軸玉榮辟爐炭深淵導時間奧茲瑪希黑鴉流脈啟顯示門鑰匙進階覺醒鍛造增幅純淨達霸王免修寶箱自選袋體氣擊傷害屬斬鐵鋼銅鑽碎片塊顆瓶罐個張枚隻頭腳護鍊環鐲輔稱號勳紋顏色輝煌閃耀燦爛華麗極終絕滅毀壞創雲霧電風聖潔淨偽異變幻煞魂獄災厄運輪迴移動飛鎧袍褲帶戰兵將軍帥獸蟲魚鳥鳳凰獅鷹龜萬億開關啟閉鎖證書箋紙筆畫冊錄記憶夢願禱賜賞獎勵贈領獲得買賣舖場拍倉庫櫃區鎮莊殿宮樓橋徑嶺海淵業專師藝術奧義秘籍訣陣勢氣波藥劑湯麵餅發臉齒頸歲節慶活動賽週單獨組隊幫與為從對於讓給進來過還這裡邊優良長寬廣輕舊遠內間際處數量額價值費稅錢財貴貧賤榮譽聲級階層質類種碼編單頁條項實際現象狀態況總計體衛守禦襲殺戮討伐徵勝敗復蘇醒覺徹鐵鍛鑄煉熔燒烤煮飾裝點綴繡織縫補還歸收納儲擴張減少縮強硬軟堅脆韌鋒銳鈍損耗節約亂雜純細粗滑澀乾濕冷熱溫暖陰陽響鳴叫喊呼喚唱舞樂曲調韻彈吹打敲擊撞碰擦磨刮切割砍劈刺戳投擲拋丟撿拾抓握抱扛背抬舉推拉拖拽扯撕裂斷折彎曲伸縮捲展鋪蓋遮擋攔阻礙隔離別散聚合併融混粹濃清濁髒污洗滌刷掃除去消滅崩塌陷沉浮漂流淌湧噴灑滴漏滲透過跨越跳躍跑奔馳邁踏踩踢跪躺臥站靠倚潛藏躲避逃竄追趕捕獵誅屠宰烹蒸燃熾烈炎爆轟震顫抖搖晃擺動靜止停頓歇休養療癒治救保護留遺棄捨離開辭告訴說講談論議評價估測驗試考查詢問答應諾許允准批審核定決斷判裁處罰懲戒警告勸導引領帶率統治管理控制操縱駕馭乘騎驅使耗費花賺贏輸賠虧欠借貸還償付繳納捐獻貢奉供給予";
        const string simp = "装备强补礼称宠时护符神话史诗传说武防饰药剂经验疲劳转觉点币公会灵结晶宝珠附徽卡随机选择换升级护券剑枪斗师圣职夜魔龙红蓝绿黄紫银黑双无归冒险团图鉴包书卷轴玉荣辟炉炭深渊导时间奥兹玛希黑鸦流脉启显示门钥匙进阶觉醒锻造增幅纯净达霸王免修宝箱自选袋体气击伤害属斩铁钢铜钻碎片块颗瓶罐个张枚只头脚护链环镯辅称号勋纹颜色辉煌闪耀灿烂华丽极终绝灭毁坏创云雾电风圣洁净伪异变幻煞魂狱灾厄运轮回移动飞铠袍裤带战兵将军帅兽虫鱼鸟凤凰狮鹰龟万亿开关启闭锁证书笺纸笔画册录记忆梦愿祷赐赏奖励赠领获得买卖铺场拍仓库柜区镇庄殿宫楼桥径岭海渊业专师艺术奥义秘籍诀阵势气波药剂汤面饼发脸齿颈岁节庆活动赛周单独组队帮与为从对于让给进来过还这里边优良长宽广轻旧远内间际处数量额价值费税钱财贵贫贱荣誉声级阶层质类种码编单页条项实际现象状态况总计体卫守御袭杀戮讨伐征胜败复苏醒觉彻铁锻铸炼熔烧烤煮饰装点缀绣织缝补还归收纳储扩张减少缩强硬软坚脆韧锋锐钝损耗节约乱杂纯细粗滑涩干湿冷热温暖阴阳响鸣叫喊呼唤唱舞乐曲调韵弹吹打敲击撞碰擦磨刮切割砍劈刺戳投掷抛丢捡拾抓握抱扛背抬举推拉拖拽扯撕裂断折弯曲伸缩卷展铺盖遮挡拦阻碍隔离别散聚合並融混粹浓清浊脏污洗涤刷扫除去消灭崩塌陷沉浮漂流淌涌喷洒滴漏渗透过跨越跳跃跑奔驰迈踏踩踢跪躺卧站靠倚潜藏躲避逃窜追赶捕猎诛屠宰烹蒸燃炽烈炎爆轰震颤抖摇晃摆动静止停顿歇休养疗愈治救保护留遗弃舍离开辞告诉说讲谈论议评价估测验试考查询问答应诺许允准批审核定决断判裁处罚惩戒警告劝导引领带率统治管理控制操纵驾驭乘骑驱使耗费花赚赢输赔亏欠借贷还偿付缴纳捐献贡奉供给予";
        var map = new Dictionary<char, char>();
        int len = Math.Min(trad.Length, simp.Length);
        for (int i = 0; i < len; i++)
        {
            if (trad[i] != simp[i]) map[trad[i]] = simp[i];
        }
        return map;
    }

    private static string NormalizeSearch(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length);
        foreach (char ch in s)
        {
            char c = T2S.TryGetValue(ch, out char mapped) ? mapped : ch;
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    public GmHttpHost(int port, CharStore store, GmApplication app, FileLog log)
    {
        _port = port > 0 ? port : 18081;
        _store = store;
        _app = app;
        _log = log;
    }

    public Task RunAsync(CancellationToken ct)
    {
        // Strictly loopback-only; LAN access is exposed via nginx with allow 192.168.0.0/24; deny all;
        _listener = new TcpListener(IPAddress.Loopback, _port);
        _listener.Start();
        _log.Write($"gm-http listening {_listener.LocalEndpoint}");
        _ = Task.Run(() => LoadCatalog(), ct);
        return AcceptAsync(ct);
    }

    private void LoadCatalog()
    {
        try
        {
            string[] candidates = {
                Path.Combine(_store.StateDir, "CN100.Items.gz"),
                Path.Combine(Directory.GetCurrentDirectory(), "CN100.Items.gz"),
                Path.Combine(AppContext.BaseDirectory, "CN100.Items.gz"),
                Path.Combine(_store.StateDir, "..", "CN100.Items.gz")
            };
            string? path = candidates.FirstOrDefault(File.Exists);
            if (path == null)
            {
                _catalogSource = "未找到 100 級 CN100.Items.gz";
                _catalogLoading = false;
                _log.Write("gm-http catalog missing: CN100.Items.gz not found");
                return;
            }
            var list = new List<CatalogEntry>(300000);
            using var fs = File.OpenRead(path);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var sr = new StreamReader(gz, Encoding.UTF8);
            string? header = sr.ReadLine();
            string? line;
            while ((line = sr.ReadLine()) != null)
            {
                if (line.Length < 4 || line == "END") continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("id", out var idEl) || !idEl.TryGetInt32(out int id) || id <= 0) continue;
                    string name = root.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "").Trim() : "";
                    if (name.Length == 0) continue;
                    string kind = root.TryGetProperty("kind", out var kEl) ? (kEl.GetString() ?? "") : "";
                    string itemPath = root.TryGetProperty("path", out var pEl) ? (pEl.GetString() ?? "") : "";
                    list.Add(new CatalogEntry(id, name, NormalizeSearch(name), kind, itemPath));
                }
                catch { }
            }
            _catalog = list.ToArray();
            _catalogSource = $"100級 Script.pvf ({_catalog.Length:N0} 筆)";
            _log.Write($"gm-http catalog loaded {_catalog.Length} items from {path}");
        }
        catch (Exception ex)
        {
            _catalogSource = "索引載入失敗";
            _log.Write("gm-http catalog load error: " + ex.Message);
        }
        finally
        {
            _catalogLoading = false;
        }
    }

    private async Task AcceptAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener!.AcceptTcpClientAsync(ct); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                _ = HandleAsync(client, ct);
            }
        }
        finally
        {
            try { _listener?.Stop(); } catch { }
        }
    }

    private static Dictionary<string, string> ParseQuery(string rawPath)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int qIdx = rawPath.IndexOf('?');
        if (qIdx < 0 || qIdx + 1 >= rawPath.Length) return map;
        foreach (string part in rawPath[(qIdx + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq < 0) map[Uri.UnescapeDataString(part)] = "";
            else map[Uri.UnescapeDataString(part[..eq])] = Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' '));
        }
        return map;
    }

    private async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                using var stream = client.GetStream();
                var req = await ReadHttpAsync(stream, ct);
                if (req is null) return;
                var (method, rawPath, body) = req.Value;
                string path = rawPath.Split('?')[0];
                var query = ParseQuery(rawPath);

                if (method == "GET" && (path == "/" || path == "/gm100" || path == "/gm100/"))
                {
                    await WriteResponseAsync(stream, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(HtmlUi), ct);
                    return;
                }
                if (method == "GET" && (path == "/api/health" || path == "/api/status"))
                {
                    using var empty = JsonDocument.Parse("{}");
                    var data = await _app.Dispatch("status", empty.RootElement);
                    var node = JsonSerializer.SerializeToNode(data, JsonOpts)?.AsObject() ?? new JsonObject();
                    node["catalogCount"] = _catalog.Length;
                    node["catalogLoading"] = _catalogLoading;
                    node["catalogSource"] = _catalogSource;
                    await WriteJsonAsync(stream, 200, new { ok = true, data = node }, ct);
                    return;
                }
                if (method == "GET" && path == "/api/characters")
                {
                    using var empty = JsonDocument.Parse("{}");
                    var data = await _app.Dispatch("characters", empty.RootElement);
                    var node = JsonSerializer.SerializeToNode(data, JsonOpts);
                    JsonArray? arr = node as JsonArray ?? (node as JsonObject)?["characters"] as JsonArray;
                    if (arr != null)
                    {
                        foreach (var item in arr)
                        {
                            if (item is JsonObject co && co["characterId"]?.GetValue<int>() is int cid)
                            {
                                var ext = JsonSerializer.SerializeToNode(_store.GmCharacterExtras(cid), JsonOpts) as JsonObject;
                                if (ext != null)
                                {
                                    foreach (var kv in ext)
                                        co[kv.Key] = kv.Value?.DeepClone();
                                }
                            }
                        }
                    }
                    await WriteJsonAsync(stream, 200, new { ok = true, data = node }, ct);
                    return;
                }
                if (method == "GET" && path == "/api/items/search")
                {
                    string q = (query.GetValueOrDefault("q") ?? "").Trim();
                    string kind = (query.GetValueOrDefault("kind") ?? "").Trim();
                    int limit = int.TryParse(query.GetValueOrDefault("limit"), out int lim) ? Math.Clamp(lim, 1, 200) : 60;
                    var catalog = _catalog;
                    if (_catalogLoading && catalog.Length == 0)
                    {
                        await WriteJsonAsync(stream, 200, new { ok = true, loading = true, total = 0, catalogCount = 0, source = _catalogSource, items = Array.Empty<object>() }, ct);
                        return;
                    }
                    string normKind = NormalizeSearch(kind);
                    var results = new List<CatalogEntry>(limit);
                    int totalMatches = 0;

                    if (int.TryParse(q, out int exactId) && exactId > 0)
                    {
                        foreach (var e in catalog)
                        {
                            if (normKind.Length > 0 && NormalizeSearch(e.Kind) != normKind) continue;
                            if (e.Id == exactId)
                            {
                                totalMatches++;
                                if (results.Count < limit) results.Add(e);
                            }
                        }
                        if (results.Count < limit)
                        {
                            foreach (var e in catalog)
                            {
                                if (normKind.Length > 0 && NormalizeSearch(e.Kind) != normKind) continue;
                                if (e.Id != exactId && e.Id.ToString().Contains(q, StringComparison.Ordinal))
                                {
                                    totalMatches++;
                                    if (results.Count < limit) results.Add(e);
                                }
                            }
                        }
                    }
                    else
                    {
                        string[] terms = NormalizeSearch(q).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        foreach (var e in catalog)
                        {
                            if (normKind.Length > 0 && NormalizeSearch(e.Kind) != normKind) continue;
                            if (terms.Length > 0)
                            {
                                bool ok = true;
                                foreach (var t in terms)
                                {
                                    if (!e.NormName.Contains(t, StringComparison.Ordinal)) { ok = false; break; }
                                }
                                if (!ok) continue;
                            }
                            totalMatches++;
                            if (results.Count < limit) results.Add(e);
                        }
                    }
                    await WriteJsonAsync(stream, 200, new
                    {
                        ok = true,
                        loading = _catalogLoading,
                        total = totalMatches,
                        catalogCount = catalog.Length,
                        source = _catalogSource,
                        items = results.Select(e => new { id = e.Id, name = e.Name, kind = e.Kind, path = e.Path }).ToArray()
                    }, ct);
                    return;
                }
                if (method == "POST" && path == "/api/create-account")
                {
                    using var doc = JsonDocument.Parse(body.Length == 0 ? "{}"u8.ToArray() : body);
                    string acc = doc.RootElement.TryGetProperty("account", out var a) ? (a.GetString() ?? "").Trim() : "";
                    string pwd = doc.RootElement.TryGetProperty("password", out var p) ? (p.GetString() ?? "") : "";
                    if (acc.Length < 1 || pwd.Length < 1)
                    {
                        await WriteJsonAsync(stream, 400, new { ok = false, error = "請填寫帳號與密碼。" }, ct);
                        return;
                    }
                    _store.CreateAccount(acc, pwd);
                    await WriteJsonAsync(stream, 200, new { ok = true, account = acc }, ct);
                    return;
                }
                if (method == "POST" && path == "/api/tutorial/finish")
                {
                    using var doc = JsonDocument.Parse(body.Length == 0 ? "{}"u8.ToArray() : body);
                    int cid = doc.RootElement.TryGetProperty("characterId", out var cEl) && cEl.TryGetInt32(out int v) ? v : 0;
                    var data = _store.GmTutorialFinish(cid);
                    await WriteJsonAsync(stream, 200, new { ok = true, data }, ct);
                    return;
                }
                if (method == "GET" && path == "/api/guild/status")
                {
                    var data = _store.GmGuildStatus();
                    await WriteJsonAsync(stream, 200, new { ok = true, data }, ct);
                    return;
                }
                if (method == "POST" && path == "/api/guild/max")
                {
                    using var doc = JsonDocument.Parse(body.Length == 0 ? "{}"u8.ToArray() : body);
                    var r = doc.RootElement;
                    int? gid = r.TryGetProperty("guildId", out var gEl) && gEl.TryGetInt32(out int gv) && gv > 0 ? gv : null;
                    string? name = r.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString() : null;
                    string? notice = r.TryGetProperty("notice", out var noEl) && noEl.ValueKind == JsonValueKind.String ? noEl.GetString() : null;
                    int? leader = r.TryGetProperty("leaderCharId", out var lEl) && lEl.TryGetInt32(out int lv) && lv > 0 ? lv : null;
                    bool joinAll = !r.TryGetProperty("joinAll", out var jEl) || jEl.ValueKind == JsonValueKind.True;
                    var data = _store.GmGuildMaxOut(gid, name, notice, leader, joinAll);
                    await WriteJsonAsync(stream, 200, new { ok = true, data }, ct);
                    return;
                }
                if (method == "POST" && path == "/api/guild/create")
                {
                    using var doc = JsonDocument.Parse(body.Length == 0 ? "{}"u8.ToArray() : body);
                    var r = doc.RootElement;
                    string name = r.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                    int leader = r.TryGetProperty("leaderCharId", out var lEl) && lEl.TryGetInt32(out int lv) ? lv : 0;
                    string? notice = r.TryGetProperty("notice", out var noEl) && noEl.ValueKind == JsonValueKind.String ? noEl.GetString() : null;
                    var data = _store.GmGuildCreateMax(name, leader, notice);
                    await WriteJsonAsync(stream, 200, new { ok = true, data }, ct);
                    return;
                }
                if (method == "POST" && path == "/api/guild/join")
                {
                    using var doc = JsonDocument.Parse(body.Length == 0 ? "{}"u8.ToArray() : body);
                    var r = doc.RootElement;
                    int cid = r.TryGetProperty("characterId", out var cEl) && cEl.TryGetInt32(out int cv) ? cv : 0;
                    int? gid = r.TryGetProperty("guildId", out var gEl) && gEl.TryGetInt32(out int gv) && gv > 0 ? gv : null;
                    var data = _store.GmGuildJoin(cid, gid);
                    await WriteJsonAsync(stream, 200, new { ok = true, data }, ct);
                    return;
                }
                if (method == "POST" && path == "/api/guild/leave")
                {
                    using var doc = JsonDocument.Parse(body.Length == 0 ? "{}"u8.ToArray() : body);
                    var r = doc.RootElement;
                    int cid = r.TryGetProperty("characterId", out var cEl) && cEl.TryGetInt32(out int cv) ? cv : 0;
                    var data = _store.GmGuildLeave(cid);
                    await WriteJsonAsync(stream, 200, new { ok = true, data }, ct);
                    return;
                }
                if (method == "POST" && path == "/api/inbox-clear")
                {
                    using var doc = JsonDocument.Parse(body.Length == 0 ? "{}"u8.ToArray() : body);
                    int cid = doc.RootElement.TryGetProperty("characterId", out var cEl) && cEl.TryGetInt32(out int v) ? v : 0;
                    using var payload = JsonDocument.Parse($"{{\"characterId\":{cid}}}");
                    var data = await _app.Dispatch("inbox-clear", payload.RootElement);
                    await WriteJsonAsync(stream, 200, new { ok = true, data }, ct);
                    return;
                }
                if (method == "POST" && path == "/api/gm")
                {
                    using var doc = JsonDocument.Parse(body.Length == 0 ? "{}"u8.ToArray() : body);
                    string op = doc.RootElement.TryGetProperty("op", out var opEl) ? (opEl.GetString() ?? "").Trim() : "";
                    if (op.Length == 0)
                    {
                        await WriteJsonAsync(stream, 400, new { ok = false, error = "缺少 op 參數。" }, ct);
                        return;
                    }
                    JsonElement payload = doc.RootElement.TryGetProperty("payload", out var pEl) ? pEl : doc.RootElement;
                    var data = await _app.Dispatch(op, payload);
                    await WriteJsonAsync(stream, 200, new { ok = true, data }, ct);
                    return;
                }

                await WriteJsonAsync(stream, 404, new { ok = false, error = "not found" }, ct);
            }
            catch (Exception ex)
            {
                try
                {
                    await WriteJsonAsync(client.GetStream(), 400, new { ok = false, error = ex.Message }, ct);
                }
                catch { }
            }
        }
    }

    private static async Task<(string Method, string Path, byte[] Body)?> ReadHttpAsync(NetworkStream stream, CancellationToken ct)
    {
        var ms = new MemoryStream();
        var buf = new byte[4096];
        int headerEnd = -1;
        while (headerEnd < 0 && ms.Length < 65536)
        {
            int n = await stream.ReadAsync(buf, ct);
            if (n <= 0) return null;
            ms.Write(buf, 0, n);
            headerEnd = FindHeaderEnd(ms.GetBuffer(), (int)ms.Length);
        }
        if (headerEnd < 0) return null;
        string headerText = Encoding.ASCII.GetString(ms.GetBuffer(), 0, headerEnd);
        string[] lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;
        string[] parts = lines[0].Split(' ');
        if (parts.Length < 2) return null;
        string method = parts[0].ToUpperInvariant();
        string rawPath = parts[1];
        int contentLength = 0;
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon > 0 && lines[i][..colon].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                int.TryParse(lines[i][(colon + 1)..].Trim(), out contentLength);
        }
        if (contentLength > 2 * 1024 * 1024) contentLength = 2 * 1024 * 1024;
        int bodyStart = headerEnd + 4;
        var bodyMs = new MemoryStream();
        int already = (int)ms.Length - bodyStart;
        if (already > 0) bodyMs.Write(ms.GetBuffer(), bodyStart, Math.Min(already, contentLength));
        while (bodyMs.Length < contentLength)
        {
            int toRead = (int)Math.Min(buf.Length, contentLength - bodyMs.Length);
            int n = await stream.ReadAsync(buf.AsMemory(0, toRead), ct);
            if (n <= 0) break;
            bodyMs.Write(buf, 0, n);
        }
        return (method, rawPath, bodyMs.ToArray());
    }

    private static int FindHeaderEnd(byte[] buf, int len)
    {
        for (int i = 0; i + 3 < len; i++)
            if (buf[i] == '\r' && buf[i + 1] == '\n' && buf[i + 2] == '\r' && buf[i + 3] == '\n')
                return i;
        return -1;
    }

    private static Task WriteJsonAsync(NetworkStream stream, int code, object obj, CancellationToken ct)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(obj, JsonOpts);
        return WriteResponseAsync(stream, code, "application/json; charset=utf-8", data, ct);
    }

    private static async Task WriteResponseAsync(NetworkStream stream, int code, string contentType, byte[] data, CancellationToken ct)
    {
        string status = code switch { 200 => "OK", 400 => "Bad Request", 404 => "Not Found", _ => "Error" };
        string head = $"HTTP/1.1 {code} {status}\r\nContent-Type: {contentType}\r\nContent-Length: {data.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
        byte[] headBytes = Encoding.ASCII.GetBytes(head);
        await stream.WriteAsync(headBytes, ct);
        await stream.WriteAsync(data, ct);
        await stream.FlushAsync(ct);
    }

    private const string HtmlUi = """
<!doctype html>
<html lang="zh-Hant">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>DNF100 · GM 營運工作台</title>
<style>
:root{--bg:#f4f6fb;--card:#fff;--line:#e2e8f0;--ink:#0f172a;--muted:#64748b;--pri:#2563eb;--pri-d:#1d4ed8;--ok:#16a34a;--warn:#d97706;--err:#dc2626;--soft:#eff6ff;--r:10px}
*{box-sizing:border-box}
body{margin:0;background:var(--bg);color:var(--ink);font:14px/1.5 "Microsoft JhengHei","PingFang TC",system-ui,-apple-system,sans-serif}
header{position:sticky;top:0;z-index:20;background:#fff;border-bottom:1px solid var(--line);padding:10px 18px;display:flex;align-items:center;gap:12px;flex-wrap:wrap}
.brand{display:flex;align-items:center;gap:8px;font-weight:800;font-size:17px;color:var(--ink);text-decoration:none}
.brand-mark{width:28px;height:28px;border-radius:8px;background:var(--pri);color:#fff;display:grid;place-items:center;font-weight:900}
.brand small{font-weight:500;font-size:12px;color:var(--muted);margin-left:4px}
.tag{background:var(--soft);color:var(--pri);padding:3px 9px;border-radius:99px;font-size:12px;font-weight:600}
.pills{display:flex;gap:8px;margin-left:auto;align-items:center;flex-wrap:wrap}
.pill{background:#f1f5f9;border:1px solid var(--line);padding:4px 10px;border-radius:99px;font-size:12px;color:#334155}
.pill.ok{background:#dcfce7;border-color:#bbf7d0;color:#15803d}
.shell{display:grid;grid-template-columns:300px 1fr;min-height:calc(100vh - 51px)}
@media(max-width:900px){.shell{grid-template-columns:1fr}}
aside{background:#fff;border-right:1px solid var(--line);padding:14px;display:flex;flex-direction:column;gap:12px}
.focus{border:1px solid #bfdbfe;background:linear-gradient(180deg,#eff6ff,#fff);border-radius:var(--r);padding:12px}
.focus-head{display:flex;justify-content:space-between;font-size:12px;color:var(--muted)}
.focus-name{display:flex;align-items:center;gap:8px;font-size:16px;font-weight:800;margin:4px 0}
.dot{width:9px;height:9px;border-radius:50%;background:#94a3b8;display:inline-block}
.dot.on{background:var(--ok);box-shadow:0 0 0 3px #dcfce7}
.focus-meta{font-size:12px;color:#334155;display:grid;grid-template-columns:1fr 1fr;gap:4px 8px;margin-top:8px}
.char-list{display:flex;flex-direction:column;gap:6px;max-height:calc(100vh - 330px);overflow:auto}
.char-item{border:1px solid var(--line);border-radius:8px;padding:8px 10px;cursor:pointer;background:#fff;text-align:left;transition:.12s}
.char-item:hover{border-color:#93c5fd;background:#f8fafc}
.char-item.active{border-color:var(--pri);background:var(--soft)}
.char-row1{display:flex;justify-content:space-between;align-items:center;font-weight:700}
.char-row2{font-size:12px;color:var(--muted);margin-top:2px;display:flex;gap:6px;flex-wrap:wrap}
main{padding:16px 20px;display:flex;flex-direction:column;gap:14px;max-width:1280px}
.tabs{display:flex;gap:6px;flex-wrap:wrap;border-bottom:1px solid var(--line);padding-bottom:8px}
.tab{border:1px solid transparent;background:transparent;padding:7px 14px;border-radius:8px;cursor:pointer;font-weight:600;color:#475569;font-size:14px}
.tab:hover{background:#e2e8f0}
.tab.active{background:var(--pri);color:#fff}
.pane{display:none;flex-direction:column;gap:14px}
.pane.active{display:flex}
.card{background:var(--card);border:1px solid var(--line);border-radius:var(--r);padding:16px}
.card h3{margin:0 0 10px;font-size:15px;display:flex;align-items:center;justify-content:space-between}
.grid2{display:grid;grid-template-columns:repeat(auto-fit,minmax(280px,1fr));gap:14px}
.row{display:flex;gap:8px;align-items:center;flex-wrap:wrap}
.field{display:flex;flex-direction:column;gap:4px;font-size:12px;color:#475569;flex:1;min-width:120px}
input,select{border:1px solid #cbd5e1;border-radius:7px;padding:7px 10px;font:14px inherit;background:#fff;color:var(--ink)}
input:focus,select:focus{outline:2px solid #93c5fd;border-color:var(--pri)}
button{border:1px solid #cbd5e1;background:#fff;color:var(--ink);border-radius:7px;padding:7px 12px;font:13px/1.2 inherit;font-weight:600;cursor:pointer}
button:hover{background:#f1f5f9}
button.pri{background:var(--pri);border-color:var(--pri);color:#fff}
button.pri:hover{background:var(--pri-d)}
button.ok{background:var(--ok);border-color:var(--ok);color:#fff}
button.warn{background:#fef3c7;border-color:#fde68a;color:#92400e}
button.err{background:#fee2e2;border-color:#fecaca;color:#b91c1c}
button.sm{padding:4px 9px;font-size:12px}
table{width:100%;border-collapse:collapse;font-size:13px}
th,td{padding:7px 8px;border-bottom:1px solid var(--line);text-align:left}
th{background:#f8fafc;color:#475569;font-weight:600}
.scroll-box{max-height:360px;overflow:auto;border:1px solid var(--line);border-radius:8px}
.badge{display:inline-block;padding:2px 7px;border-radius:99px;font-size:11px;font-weight:700;background:#e2e8f0;color:#334155}
.badge.eq{background:#dbeafe;color:#1d4ed8}
.badge.it{background:#dcfce7;color:#15803d}
.badge.pet{background:#fce7f3;color:#be185d}
.badge.sk{background:#fef3c7;color:#b45309}
.toast{position:fixed;right:20px;bottom:20px;z-index:50;padding:10px 16px;border-radius:9px;color:#fff;font-weight:600;box-shadow:0 8px 24px rgba(15,23,42,.2);display:none;max-width:460px}
.toast.ok{background:#15803d}.toast.err{background:#b91c1c}.toast.info{background:#1d4ed8}
.hint{font-size:12px;color:var(--muted);margin:4px 0 0}
.notice{background:#fffbeb;border:1px solid #fde68a;color:#92400e;padding:9px 12px;border-radius:8px;font-size:13px}
</style>
</head>
<body>
<header>
  <a class="brand" href="/"><span class="brand-mark">D</span>DNF100 <small>GM 營運工作台</small></a>
  <span class="tag">100級原生檔案模式 · 區網專用</span>
  <div class="pills">
    <span id="pill-online" class="pill">在線 — 人</span>
    <span id="pill-cat" class="pill">PVF 索引載入中…</span>
    <span id="pill-conn" class="pill ok">連線正常</span>
    <button id="btn-refresh" type="button">重新整理</button>
  </div>
</header>

<div class="shell">
  <aside>
    <div class="focus">
      <div class="focus-head"><span>目前聚焦角色</span><span id="f-acc">未選擇</span></div>
      <div class="focus-name"><span id="f-dot" class="dot"></span><span id="f-name">請點擊下方角色</span></div>
      <div class="focus-meta" id="f-meta"></div>
    </div>
    <input id="char-filter" type="search" placeholder="篩選角色名 / 帳號 / ID">
    <div id="char-list" class="char-list">載入角色中…</div>
    <p class="hint">發送郵件可於角色在線時直接寄出；修改等級、金幣、點券、疲勞、任務與裝備需先返回選角畫面。</p>
  </aside>

  <main>
    <nav class="tabs">
      <button class="tab active" data-pane="pane-items">發送郵件與物品搜尋</button>
      <button class="tab" data-pane="pane-role">角色屬性與貨幣</button>
      <button class="tab" data-pane="pane-quest">任務與副本次數</button>
      <button class="tab" data-pane="pane-gear">裝備強化打造</button>
      <button class="tab" data-pane="pane-guild">滿級公會管理</button>
      <button class="tab" data-pane="pane-sys">活動、帳號與系統</button>
    </nav>

    <section id="pane-items" class="pane active">
      <div class="card">
        <h3>100 級 Script.pvf 物品搜尋 <span id="search-stat" class="hint">支援繁體／簡體中文名稱或物品 ID</span></h3>
        <div class="row">
          <input id="q-text" type="search" style="flex:2;min-width:220px" placeholder="輸入物品名稱（如 疲勞、強化券、史詩、無色）或數字 ID">
          <select id="q-kind">
            <option value="">全部類別</option>
            <option value="装备">裝備</option>
            <option value="道具">道具</option>
            <option value="宠物">寵物</option>
            <option value="皮肤">皮膚</option>
          </select>
          <button id="btn-search" class="pri" type="button">搜尋物品</button>
        </div>
        <div class="row" style="margin-top:8px">
          <span class="hint">常用快搜：</span>
          <button class="sm" data-q="疲劳">疲勞藥</button>
          <button class="sm" data-q="强化券">強化券</button>
          <button class="sm" data-q="增幅券">增幅券</button>
          <button class="sm" data-q="无色小晶块">無色小晶塊</button>
          <button class="sm" data-q="时间引导石">時間引導石</button>
          <button class="sm" data-q="契约">契約</button>
          <button class="sm" data-q="礼盒">禮盒</button>
        </div>
        <div class="scroll-box" style="margin-top:10px">
          <table>
            <thead><tr><th style="width:105px">物品 ID</th><th>物品名稱</th><th style="width:70px">類別</th><th style="width:150px">操作</th></tr></thead>
            <tbody id="search-tbody"><tr><td colspan="4" class="hint">輸入關鍵字後按 Enter 或點「搜尋物品」</td></tr></tbody>
          </table>
        </div>
      </div>

      <div class="grid2">
        <div class="card">
          <h3>發送物品郵件（角色在線可直發）</h3>
          <div class="row">
            <label class="field">物品 ID<input id="m-item" type="number" placeholder="點上方搜尋結果自動填入"></label>
            <label class="field">數量<input id="m-count" type="number" value="1" min="1"></label>
          </div>
          <div class="row" style="margin-top:8px">
            <label class="field">隨信金幣<input id="m-gold" type="number" value="0" min="0"></label>
            <label class="field">郵件標題<input id="m-subject" type="text" value="GM發放" maxlength="40"></label>
          </div>
          <div class="row" style="margin-top:8px">
            <button class="sm" onclick="document.getElementById('m-gold').value=1000000">100萬</button>
            <button class="sm" onclick="document.getElementById('m-gold').value=10000000">1000萬</button>
            <button class="sm" onclick="document.getElementById('m-gold').value=100000000">1億</button>
            <button id="btn-send-mail" class="pri" style="margin-left:auto" type="button">發送郵件</button>
          </div>
        </div>
        <div class="card">
          <h3>角色收件箱 <button id="btn-inbox" class="sm" type="button">重新載入</button> <button id="btn-inbox-clear" class="sm err" type="button">刪除所有信件</button></h3>
          <div id="inbox-box" class="scroll-box" style="max-height:200px;padding:8px">選擇角色後點擊「重新載入」檢視郵件。</div>
        </div>
      </div>
    </section>

    <section id="pane-role" class="pane">
      <div class="notice">提醒：等級、金幣、點券、疲勞值修改前請先讓角色退回「選角畫面」，改完再重新進遊戲即可立即生效。</div>
      <div class="grid2">
        <div class="card">
          <h3>等級調整 (1–100)</h3>
          <div class="row">
            <input id="r-level" type="number" min="1" max="100" value="100" style="width:110px">
            <button id="btn-level" class="pri" type="button">設定等級</button>
          </div>
          <div class="row" style="margin-top:8px">
            <button class="sm" onclick="setLevelQuick(50)">Lv.50</button>
            <button class="sm" onclick="setLevelQuick(85)">Lv.85</button>
            <button class="sm" onclick="setLevelQuick(95)">Lv.95</button>
            <button class="sm" onclick="setLevelQuick(100)">Lv.100 滿級</button>
          </div>
        </div>
        <div class="card">
          <h3>金幣調整</h3>
          <div class="row">
            <input id="r-gold" type="number" value="100000000" min="0" style="flex:1">
            <button id="btn-gold-add" class="pri" type="button">增加</button>
            <button id="btn-gold-set" type="button">直接設為</button>
          </div>
          <div class="row" style="margin-top:8px">
            <button class="sm" onclick="doGold(10000000,false)">+1000萬</button>
            <button class="sm" onclick="doGold(100000000,false)">+1億</button>
            <button class="sm" onclick="doGold(900000000,true)">設為 9億</button>
          </div>
        </div>
        <div class="card">
          <h3>點券調整 (Cera)</h3>
          <div class="row">
            <input id="r-cera" type="number" value="1000000" min="0" style="flex:1">
            <button id="btn-cera-add" class="pri" type="button">增加</button>
            <button id="btn-cera-set" type="button">直接設為</button>
          </div>
          <div class="row" style="margin-top:8px">
            <button class="sm" onclick="doCera(100000,false)">+10萬</button>
            <button class="sm" onclick="doCera(1000000,false)">+100萬</button>
            <button class="sm" onclick="doCera(10000000,true)">設為 1000萬</button>
          </div>
        </div>
        <div class="card">
          <h3>疲勞值與新手教學</h3>
          <div class="row">
            <input id="r-ftg" type="number" value="156" min="0" max="9999" style="width:110px">
            <button id="btn-ftg" class="pri" type="button">設定疲勞</button>
            <button class="sm" onclick="doFtg(156)">回滿 156</button>
            <button class="sm" onclick="doFtg(999)">設為 999</button>
          </div>
          <div class="row" style="margin-top:12px;border-top:1px solid var(--line);padding-top:10px">
            <button id="btn-tut-one" class="ok" type="button">標記此角色跳過新手教學</button>
            <button id="btn-tut-all" type="button">全部角色跳過教學</button>
          </div>
        </div>
      </div>
    </section>

    <section id="pane-quest" class="pane">
      <div class="grid2">
        <div class="card">
          <h3>任務管理 <button id="btn-q-load" class="sm" type="button">讀取任務狀態</button></h3>
          <div id="q-summary" class="hint" style="margin-bottom:10px">點擊「讀取任務狀態」檢視進行中與已完成任務。</div>
          <div class="row">
            <button id="btn-q-level" class="pri" type="button">一鍵完成當前等級範圍主線任務</button>
          </div>
          <div class="row" style="margin-top:10px">
            <input id="q-id" type="number" placeholder="輸入任務 ID" style="width:140px">
            <button id="btn-q-comp" type="button">手動完成</button>
            <button id="btn-q-uncomp" class="warn" type="button">取消完成</button>
          </div>
        </div>
        <div class="card">
          <h3>副本次數檢視與重置 <button id="btn-cnt-load" class="sm" type="button">讀取副本次數</button></h3>
          <div id="cnt-box" class="scroll-box" style="max-height:260px;padding:8px">選擇角色後點擊「讀取副本次數」。</div>
        </div>
      </div>
    </section>

    <section id="pane-gear" class="pane">
      <div class="card">
        <h3>裝備強化／增幅／鍛造 <button id="btn-gear-load" class="sm pri" type="button">讀取角色裝備</button></h3>
        <div class="scroll-box">
          <table>
            <thead><tr><th>欄位</th><th>物品 ID</th><th>強化/增幅</th><th>鍛造</th><th>調整操作</th></tr></thead>
            <tbody id="gear-tbody"><tr><td colspan="5" class="hint">點擊「讀取角色裝備」載入穿戴與背包可編輯裝備（需角色離線修改）。</td></tr></tbody>
          </table>
        </div>
      </div>
    </section>

    <section id="pane-guild" class="pane">
      <div class="card">
        <h3>公會現況 <button id="btn-g-load" class="sm" type="button">重新整理</button></h3>
        <div id="guild-list">載入中…</div>
      </div>
      <div class="grid2">
        <div class="card">
          <h3>滿級公會一鍵設定／改名／全員入會</h3>
          <div class="row">
            <label class="field">公會名稱（2~8中文字）<input id="g-name" type="text" placeholder="留空維持原名，預設 阿拉德公会"></label>
            <label class="field">公會公告<input id="g-notice" type="text" placeholder="留空維持原公告"></label>
          </div>
          <div class="row" style="margin-top:10px">
            <label><input id="g-joinall" type="checkbox" checked> 同時將所有角色加入此公會</label>
            <button id="btn-g-max" class="pri" style="margin-left:auto" type="button">更新為 Lv.50 滿級公會</button>
          </div>
        </div>
        <div class="card">
          <h3>角色入會／退會與新建公會</h3>
          <div class="row">
            <button id="btn-g-join" class="ok" type="button">聚焦角色加入公會</button>
            <button id="btn-g-leave" class="err" type="button">聚焦角色退出公會</button>
          </div>
          <div class="row" style="margin-top:10px;border-top:1px solid var(--line);padding-top:10px">
            <input id="g-new-name" type="text" placeholder="新建滿級公會名稱（以聚焦角色為會長）" style="flex:1">
            <button id="btn-g-create" type="button">新建滿級公會</button>
          </div>
        </div>
      </div>
    </section>

    <section id="pane-sys" class="pane">
      <div class="grid2">
        <div class="card">
          <h3>快速建立遊戲帳號</h3>
          <div class="row">
            <label class="field">帳號<input id="acc-u" type="text" placeholder="英文或數字"></label>
            <label class="field">密碼<input id="acc-p" type="password" placeholder="密碼"></label>
            <button id="btn-acc" class="pri" style="align-self:flex-end" type="button">建立帳號</button>
          </div>
        </div>
        <div class="card">
          <h3>修改紀錄與撤銷 <button id="btn-hist" class="sm" type="button">讀取紀錄</button></h3>
          <div id="hist-box" class="scroll-box" style="max-height:200px;padding:8px">點擊「讀取紀錄」檢視聚焦角色最近 GM 修改。</div>
        </div>
      </div>
      <div class="card">
        <h3>伺服器活動開關 <button id="btn-ev-load" class="sm" type="button">讀取活動清單</button></h3>
        <div id="ev-box" class="scroll-box" style="max-height:260px;padding:8px">點擊「讀取活動清單」檢視目前活動設定。</div>
      </div>
    </section>
  </main>
</div>

<div id="toast" class="toast"></div>

<script>
const $=id=>document.getElementById(id);
let chars=[], selId=0, evState=null;

function toast(msg, kind){
  kind = kind || 'ok';
  const t=$('toast'); t.textContent=msg; t.className='toast '+kind; t.style.display='block';
  clearTimeout(toast._tm); toast._tm=setTimeout(()=>t.style.display='none', 3800);
}
async function api(url, body){
  const opt = body===undefined ? {method:'GET'} : {method:'POST', headers:{'Content-Type':'application/json'}, body:JSON.stringify(body)};
  const r = await fetch(url, opt);
  const j = await r.json();
  if(!j.ok) throw new Error(j.error || '操作失敗');
  return j;
}
const gm=(op, payload)=>api('/api/gm', {op, payload});
function needChar(){
  if(!selId) throw new Error('請先從左側點選一個角色');
  return selId;
}

document.querySelectorAll('.tab').forEach(b=>b.onclick=()=>{
  document.querySelectorAll('.tab').forEach(x=>x.classList.remove('active'));
  document.querySelectorAll('.pane').forEach(x=>x.classList.remove('active'));
  b.classList.add('active'); $(b.dataset.pane).classList.add('active');
  if(b.dataset.pane==='pane-guild') loadGuilds();
});

async function refreshAll(){
  try{
    const [st, ch] = await Promise.all([api('/api/health'), api('/api/characters')]);
    const d = st.data || {};
    chars = Array.isArray(ch.data) ? ch.data : ((ch.data && ch.data.characters) ? ch.data.characters : []);
    const onCnt = chars.filter(c=>c.online).length;
    $('pill-online').textContent = '在線 ' + onCnt + ' / ' + chars.length + ' 人';
    $('pill-cat').textContent = d.catalogLoading ? 'PVF 索引載入中…' : (d.catalogSource || ('PVF ' + (d.catalogCount||0) + ' 筆'));
    $('pill-conn').textContent = '連線正常 (' + (d.backend||'local-file') + ')';
    if(!selId && chars.length) selId = chars[0].characterId;
    renderChars();
  }catch(e){
    $('pill-conn').textContent = '連線異常';
    toast(e.message, 'err');
  }
}

function esc(s){ return String(s??'').replace(/[&<>"']/g, m=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[m])); }
function fmt(n){ return Number(n||0).toLocaleString('zh-TW'); }

function renderChars(){
  const kw = ($('char-filter').value||'').trim().toLowerCase();
  const list = chars.filter(c=>!kw || (c.name||'').toLowerCase().includes(kw) || (c.accountId||'').toLowerCase().includes(kw) || String(c.characterId)===kw);
  const box = $('char-list');
  if(!list.length){ box.innerHTML='<div class="hint">尚無符合的角色</div>'; }
  else{
    box.innerHTML = list.map(c=>
      '<button type="button" class="char-item '+(c.characterId===selId?'active':'')+'" onclick="selectChar('+c.characterId+')">'+
      '<div class="char-row1"><span><span class="dot '+(c.online?'on':'')+'"></span> '+esc(c.name)+'</span><span>Lv.'+c.level+'</span></div>'+
      '<div class="char-row2"><span>ID:'+c.characterId+'</span><span>帳號:'+esc(c.accountId)+'</span>'+(c.guildName?'<span>公會:'+esc(c.guildName)+'(Lv.'+c.guildLevel+')</span>':'')+'</div>'+
      '</button>'
    ).join('');
  }
  const cur = chars.find(c=>c.characterId===selId);
  if(cur){
    $('f-name').textContent = cur.name + ' · Lv.' + cur.level;
    $('f-acc').textContent = '帳號 ' + cur.accountId + ' (ID:' + cur.characterId + ')';
    $('f-dot').className = 'dot ' + (cur.online?'on':'');
    $('f-meta').innerHTML =
      '<div>金幣：<b>'+fmt(cur.gold)+'</b></div>'+
      '<div>點券：<b>'+fmt(cur.cera)+'</b></div>'+
      '<div>疲勞：<b>'+(cur.fatigue??0)+'/'+(cur.fatigueLimit??156)+'</b></div>'+
      '<div>教學：<b>'+(cur.tutorialFinished?'已跳過':'未完成')+'</b></div>'+
      '<div style="grid-column:1/-1">公會：<b>'+(cur.guildName?(esc(cur.guildName)+' (Lv.'+cur.guildLevel+')'):'未加入')+'</b></div>';
  }
}
window.selectChar = id => { selId = id; renderChars(); };

$('char-filter').oninput = renderChars;
$('btn-refresh').onclick = refreshAll;

async function doSearch(){
  const q = $('q-text').value.trim();
  const kind = $('q-kind').value;
  $('search-stat').textContent = '搜尋中…';
  try{
    const r = await api('/api/items/search?q='+encodeURIComponent(q)+'&kind='+encodeURIComponent(kind)+'&limit=80');
    $('search-stat').textContent = r.loading ? 'PVF 索引仍在背景載入，請稍後再試' : ('找到 '+fmt(r.total)+' 筆（顯示前 '+r.items.length+' 筆 · 來源 '+r.source+'）');
    const tb = $('search-tbody');
    if(!r.items.length){ tb.innerHTML='<tr><td colspan="4" class="hint">查無符合項目</td></tr>'; return; }
    tb.innerHTML = r.items.map(it=>{
      const cls = it.kind==='装备'?'eq':it.kind==='道具'?'it':it.kind==='宠物'?'pet':'sk';
      const safeName = esc(it.name).replace(/'/g, '');
      return '<tr>'+
        '<td><code>'+it.id+'</code></td>'+
        '<td><b>'+esc(it.name)+'</b></td>'+
        '<td><span class="badge '+cls+'">'+esc(it.kind)+'</span></td>'+
        '<td><button class="sm" onclick="pickItem('+it.id+')">填入</button> <button class="sm pri" onclick="quickMail('+it.id+',\''+safeName+'\')">直發×1</button></td>'+
        '</tr>';
    }).join('');
  }catch(e){ toast(e.message,'err'); }
}
window.pickItem = id => { $('m-item').value = id; toast('已填入物品 ID: ' + id, 'info'); };
window.quickMail = async (id, name) => {
  try{
    const cid = needChar();
    await gm('mail', {characterId:cid, itemId:id, count:1, gold:0, subject:'GM發放'});
    toast('已寄出 ' + name + ' (ID:' + id + ') ×1 至角色郵箱');
  }catch(e){ toast(e.message,'err'); }
};
$('btn-search').onclick = doSearch;
$('q-text').onkeydown = e => { if(e.key==='Enter') doSearch(); };
document.querySelectorAll('[data-q]').forEach(b=>b.onclick=()=>{ $('q-text').value=b.dataset.q; doSearch(); });

$('btn-send-mail').onclick = async () => {
  try{
    const cid = needChar();
    const itemId = Number($('m-item').value);
    const count = Number($('m-count').value||1);
    const gold = Number($('m-gold').value||0);
    const subject = $('m-subject').value.trim() || 'GM發放';
    if(!itemId) throw new Error('請輸入或選取物品 ID');
    await gm('mail', {characterId:cid, itemId, count, gold, subject});
    toast('郵件已寄出：物品 ' + itemId + ' ×' + count + (gold ? (' + 金幣 ' + fmt(gold)) : ''));
  }catch(e){ toast(e.message,'err'); }
};

$('btn-inbox-clear').onclick = async () => {
  try{
    const cid = needChar();
    if(!confirm('確定刪除此角色的所有信件？此操作無法復原。')) return;
    const r = await api('/api/inbox-clear', {characterId:cid});
    toast('已刪除 ' + ((r.data && r.data.removed) || 0) + ' 封信件');
    $('btn-inbox').click();
  }catch(e){ toast(e.message,'err'); }
};

$('btn-inbox').onclick = async () => {
  try{
    const cid = needChar();
    const r = await gm('inbox', {characterId:cid});
    const d = (r.data && r.data.inbox) ? r.data.inbox : (r.data || {});
    const mails = d.mails || [];
    $('inbox-box').innerHTML = '<div class="hint">共 '+(d.total||mails.length)+' 封 · 未讀 '+(d.unread||0)+' 封</div>' +
      (mails.length ? mails.slice(0,30).map(m=>'<div style="padding:5px 0;border-bottom:1px solid var(--line)"><b>'+esc(m.title||m.subject||'系統郵件')+'</b> · 來自 '+esc(m.sender||'系統')+(m.gold?' · 金幣 '+fmt(m.gold):'')+'</div>').join('') : '<div class="hint">收件箱為空</div>');
  }catch(e){ toast(e.message,'err'); }
};

window.setLevelQuick = async lv => {
  $('r-level').value = lv;
  try{ const cid=needChar(); await gm('level',{characterId:cid, level:lv}); toast('等級已設為 Lv.'+lv); refreshAll(); }catch(e){ toast(e.message,'err'); }
};
$('btn-level').onclick = () => setLevelQuick(Number($('r-level').value));

window.doGold = async (amt, isSet) => {
  try{ const cid=needChar(); await gm('gold',{characterId:cid, amount:amt, set:isSet}); toast(isSet?('金幣已設為 '+fmt(amt)):('金幣已增加 '+fmt(amt))); refreshAll(); }catch(e){ toast(e.message,'err'); }
};
$('btn-gold-add').onclick = () => doGold(Number($('r-gold').value), false);
$('btn-gold-set').onclick = () => doGold(Number($('r-gold').value), true);

window.doCera = async (amt, isSet) => {
  try{ const cid=needChar(); await gm('cera',{characterId:cid, amount:amt, set:isSet}); toast(isSet?('點券已設為 '+fmt(amt)):('點券已增加 '+fmt(amt))); refreshAll(); }catch(e){ toast(e.message,'err'); }
};
$('btn-cera-add').onclick = () => doCera(Number($('r-cera').value), false);
$('btn-cera-set').onclick = () => doCera(Number($('r-cera').value), true);

window.doFtg = async amt => {
  $('r-ftg').value = amt;
  try{ const cid=needChar(); await gm('fatigue',{characterId:cid, fatigue:amt, amount:amt, set:true}); toast('疲勞值已設為 '+amt); refreshAll(); }catch(e){ toast(e.message,'err'); }
};
$('btn-ftg').onclick = () => doFtg(Number($('r-ftg').value));

$('btn-tut-one').onclick = async () => {
  try{ const cid=needChar(); await api('/api/tutorial/finish',{characterId:cid}); toast('已標記此角色完成新手教學'); refreshAll(); }catch(e){ toast(e.message,'err'); }
};
$('btn-tut-all').onclick = async () => {
  try{ const r=await api('/api/tutorial/finish',{characterId:0}); toast('已檢查 '+r.data.checkedCount+' 名角色，補標記 '+r.data.updatedCount+' 名'); refreshAll(); }catch(e){ toast(e.message,'err'); }
};

$('btn-q-load').onclick = async () => {
  try{
    const cid=needChar();
    const r=await gm('quests',{characterId:cid});
    const d=r.data||{};
    $('q-summary').innerHTML = '進行中任務：<b>'+(d.active||[]).length+'</b> 個 · 已完成任務：<b>'+(d.completedCount||0)+'</b> 個';
  }catch(e){ toast(e.message,'err'); }
};
$('btn-q-level').onclick = async () => {
  try{
    const cid=needChar();
    const prev=await gm('quest-preview',{characterId:cid, awaken:false, faction:0});
    const token = prev.data && prev.data.token;
    if(!token) throw new Error('目前沒有可批次完成的等級範圍任務');
    await gm('quest-level',{characterId:cid, token, awaken:false, faction:0});
    toast('已完成等級範圍內主線任務，請重新登入查看');
  }catch(e){ toast(e.message,'err'); }
};
$('btn-q-comp').onclick = async () => {
  try{ const cid=needChar(); const qid=Number($('q-id').value); await gm('quest-complete',{characterId:cid, questId:qid}); toast('任務 '+qid+' 已標記完成'); }catch(e){ toast(e.message,'err'); }
};
$('btn-q-uncomp').onclick = async () => {
  try{ const cid=needChar(); const qid=Number($('q-id').value); await gm('quest-uncomplete',{characterId:cid, questId:qid}); toast('任務 '+qid+' 已取消完成'); }catch(e){ toast(e.message,'err'); }
};
$('btn-cnt-load').onclick = async () => {
  try{
    const cid=needChar();
    const r=await gm('gm-counts',{characterId:cid});
    const list = (r.data && (r.data.items || r.data.counts)) || [];
    $('cnt-box').innerHTML = list.length ? list.map(x=>'<div class="row" style="justify-content:space-between;padding:5px 0;border-bottom:1px solid var(--line)"><span>'+esc(x.label||x.key)+' ('+(x.used??x.value??0)+'/'+(x.limit??'-')+')</span><button class="sm" onclick="resetCnt(\''+esc(x.key)+'\')">歸零</button></div>').join('') : '<div class="hint">目前無副本次數紀錄</div>';
  }catch(e){ toast(e.message,'err'); }
};
window.resetCnt = async key => {
  try{ const cid=needChar(); await gm('gm-count-set',{characterId:cid, key, value:0}); toast('副本次數已重置'); $('btn-cnt-load').click(); }catch(e){ toast(e.message,'err'); }
};

$('btn-gear-load').onclick = async () => {
  try{
    const cid=needChar();
    const r=await gm('gm-gear',{characterId:cid});
    const items=(r.data && r.data.items)||[];
    $('gear-tbody').innerHTML = items.length ? items.map(g=>'<tr>'+
      '<td>'+esc(g.location||g.slot)+'</td>'+
      '<td><code>'+g.itemId+'</code></td>'+
      '<td><input id="glv-'+g.slot+'" type="number" value="'+(g.level||0)+'" min="0" max="31" style="width:70px"></td>'+
      '<td><input id="gfg-'+g.slot+'" type="number" value="'+(g.forge||0)+'" min="0" max="8" style="width:65px"></td>'+
      '<td><button class="sm pri" onclick="saveGear('+g.slot+')">套用強化</button></td>'+
      '</tr>').join('') : '<tr><td colspan="5" class="hint">此角色目前無可編輯裝備</td></tr>';
  }catch(e){ toast(e.message,'err'); }
};
window.saveGear = async slot => {
  try{
    const cid=needChar();
    const level=Number($('glv-'+slot).value||0);
    const forge=Number($('gfg-'+slot).value||0);
    await gm('gm-gear-set',{characterId:cid, slot, mode: level>0?'Upgrade':'None', level, forge, attribute:'None'});
    toast('裝備強化已更新');
  }catch(e){ toast(e.message,'err'); }
};

async function loadGuilds(){
  try{
    const r=await api('/api/guild/status');
    const gs=(r.data && r.data.guilds)||[];
    $('guild-list').innerHTML = gs.length ? gs.map(g=>
      '<div style="border:1px solid var(--line);border-radius:8px;padding:12px;margin-bottom:8px;background:#f8fafc">'+
      '<div class="row" style="justify-content:space-between"><div><b>'+esc(g.name)+'</b> <span class="badge eq">Lv.'+g.level+' · '+esc(g.tierName)+'</span></div><span class="hint">ID:'+g.id+' · 會長：'+esc(g.leaderName)+'</span></div>'+
      '<div class="hint" style="margin-top:4px">經驗：'+fmt(g.xp)+' / '+fmt(g.maxXp)+' · 公會資金：'+fmt(g.funds)+' / '+fmt(g.maxFunds)+' · 晶體：'+fmt(g.crystals)+' / '+fmt(g.maxCrystals)+'</div>'+
      '<div class="hint">公告：'+esc(g.notice||'（無）')+'</div>'+
      '<div class="hint" style="margin-top:4px">成員 ('+g.memberCount+')：'+(g.members||[]).map(m=>esc(m.name)+(m.isLeader?'[會長]':'')).join('、')+'</div>'+
      '</div>'
    ).join('') : '<div class="hint">尚未建立公會，點擊下方按鈕可一鍵建立 Lv.50 滿級公會。</div>';
  }catch(e){ toast(e.message,'err'); }
}
$('btn-g-load').onclick = loadGuilds;
$('btn-g-max').onclick = async () => {
  try{
    const body = { joinAll: $('g-joinall').checked };
    if($('g-name').value.trim()) body.name = $('g-name').value.trim();
    if($('g-notice').value.trim()) body.notice = $('g-notice').value.trim();
    const r = await api('/api/guild/max', body);
    toast('公會「'+r.data.name+'」已更新為 Lv.'+r.data.level+' 滿級（新加入 '+r.data.joined+' 人）');
    loadGuilds(); refreshAll();
  }catch(e){ toast(e.message,'err'); }
};
$('btn-g-join').onclick = async () => {
  try{ const cid=needChar(); const r=await api('/api/guild/join',{characterId:cid}); toast('已加入公會：'+r.data.guildName); loadGuilds(); refreshAll(); }catch(e){ toast(e.message,'err'); }
};
$('btn-g-leave').onclick = async () => {
  try{ const cid=needChar(); await api('/api/guild/leave',{characterId:cid}); toast('已退出公會'); loadGuilds(); refreshAll(); }catch(e){ toast(e.message,'err'); }
};
$('btn-g-create').onclick = async () => {
  try{
    const cid=needChar();
    const name=$('g-new-name').value.trim();
    if(!name) throw new Error('請輸入新公會名稱');
    const r=await api('/api/guild/create',{name, leaderCharId:cid});
    toast('已建立滿級公會「'+r.data.name+'」Lv.'+r.data.level);
    loadGuilds(); refreshAll();
  }catch(e){ toast(e.message,'err'); }
};

$('btn-acc').onclick = async () => {
  try{
    const account=$('acc-u').value.trim(), password=$('acc-p').value;
    await api('/api/create-account',{account, password});
    toast('帳號已建立：'+account); $('acc-u').value=''; $('acc-p').value='';
  }catch(e){ toast(e.message,'err'); }
};
$('btn-hist').onclick = async () => {
  try{
    const cid=needChar();
    const r=await gm('gm-history',{characterId:cid});
    const list=(r.data && r.data.items)||[];
    $('hist-box').innerHTML = list.length ? list.map(h=>'<div class="row" style="justify-content:space-between;padding:4px 0;border-bottom:1px solid var(--line)"><span>'+esc(h.time)+' · '+esc(h.label)+'</span><button class="sm warn" onclick="undoSnap(\''+esc(h.id)+'\')">撤銷</button></div>').join('') : '<div class="hint">尚無修改紀錄</div>';
  }catch(e){ toast(e.message,'err'); }
};
window.undoSnap = async id => {
  try{ const cid=needChar(); await gm('gm-undo',{characterId:cid, snapshot:id}); toast('已撤銷該筆修改'); $('btn-hist').click(); refreshAll(); }catch(e){ toast(e.message,'err'); }
};
$('btn-ev-load').onclick = async () => {
  try{
    const r=await gm('events-status',{});
    evState = r.data;
    const evs = (evState && evState.events) || [];
    $('ev-box').innerHTML = '<div class="row" style="margin-bottom:8px"><label><input id="ev-master" type="checkbox" '+(evState.masterEnabled?'checked':'')+'> 總活動開關</label><button class="sm pri" onclick="saveEvents()">儲存活動設定</button></div>' +
      evs.map(e=>'<div class="row" style="padding:4px 0;border-bottom:1px solid var(--line)"><label><input type="checkbox" class="ev-chk" data-id="'+e.id+'" data-name="'+esc(e.name)+'" '+(e.enabled?'checked':'')+'> ['+e.id+'] '+esc(e.name)+'</label></div>').join('');
  }catch(e){ toast(e.message,'err'); }
};
window.saveEvents = async () => {
  try{
    if(!evState) return;
    const changes = Array.from(document.querySelectorAll('.ev-chk')).map(x=>({id:Number(x.dataset.id), name:x.dataset.name, enabled:x.checked}));
    const r = await gm('events-update', {revision:evState.revision, masterEnabled:$('ev-master').checked, changes});
    evState = r.data;
    toast('活動設定已儲存');
  }catch(e){ toast(e.message,'err'); }
};

refreshAll();
setTimeout(refreshAll, 2500);
<\/script>
</body>
</html>
""";
}
