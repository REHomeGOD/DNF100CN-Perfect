using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace GMWorkbench
{
    // GM 熱更新通道客戶端：遊戲服進程內的 loopback HTTP 通道
    // （FreshRoot GmHttpHost，預設 127.0.0.1:18082，token 鑑權）。
    // 寫入經通道由遊戲服在記憶體中應用並走正常持久化，在線城鎮角色
    // 即時刷新，玩家不斷線；通道不可用（遊戲服未啟動/舊版/綁定失敗）
    // 時回報 transport 錯誤，由 Program 回退舊的停服改文件流程並明示。
    // 業務錯誤（success=false，如角色在副本中）直接拋出，不回退——
    // 停服重寫也解決不了，還會白斷一次線。
    // token 從 <GameRoot>/state/gm-token 讀（遊戲服生成，0600，不入庫）；
    // GM_WORKBENCH_GM_TOKEN_FILE / GM_WORKBENCH_GM_PORT 可覆寫，
    // GM_WORKBENCH_GM_CHANNEL=off 停用通道（只走停服流程）。
    public static class GmChannel
    {
        private static readonly HttpClient Http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(20),
        };

        private static string _gameRoot = "";
        private static DateTime _healthAt = DateTime.MinValue;
        private static bool _healthOk;
        private static readonly object _healthGate = new object();

        public static void Init(string gameRoot)
        {
            _gameRoot = gameRoot ?? "";
        }

        public static bool Enabled
        {
            get
            {
                string v = Environment.GetEnvironmentVariable("GM_WORKBENCH_GM_CHANNEL");
                return !string.Equals(v, "off", StringComparison.OrdinalIgnoreCase);
            }
        }

        private static int Port
        {
            get
            {
                string v = Environment.GetEnvironmentVariable("GM_WORKBENCH_GM_PORT")
                    ?? Environment.GetEnvironmentVariable("DNF_GM_HTTP_PORT");
                return int.TryParse(v, out int p) && p > 0 && p < 65536 ? p : 18082;
            }
        }

        private static string TokenPath
        {
            get
            {
                string v = Environment.GetEnvironmentVariable("GM_WORKBENCH_GM_TOKEN_FILE");
                return !string.IsNullOrEmpty(v)
                    ? v
                    : Path.Combine(_gameRoot, "state", "gm-token");
            }
        }

        private static string BaseUrl => "http://127.0.0.1:" + Port;

        // 通道健康檢查（快取 5 秒，供面板狀態列顯示）。
        public static bool Healthy()
        {
            if (!Enabled) return false;
            lock (_healthGate)
            {
                if ((DateTime.UtcNow - _healthAt).TotalSeconds < 5) return _healthOk;
                bool ok = false;
                try
                {
                    using (var cts = new System.Threading.CancellationTokenSource(
                               TimeSpan.FromSeconds(2)))
                    using (HttpResponseMessage resp = Http.GetAsync(
                               BaseUrl + "/healthz", cts.Token).GetAwaiter().GetResult())
                    {
                        ok = resp.IsSuccessStatusCode;
                    }
                }
                catch { ok = false; }
                _healthOk = ok;
                _healthAt = DateTime.UtcNow;
                return ok;
            }
        }

        // 成功回 true，data 為遊戲服回傳的 JSON（已 Clone，可直接序列化）。
        // transport 失敗回 false 並給原因（呼叫端決定回退）。
        // 業務錯誤拋 InvalidDataException（不回退）。
        public static bool TryCall(string operation, JsonElement payload,
                                   out JsonElement data, out string transportError)
        {
            data = default;
            transportError = null;
            if (!Enabled)
            {
                transportError = "GM 熱更新通道已停用（GM_WORKBENCH_GM_CHANNEL=off）";
                return false;
            }
            string token;
            try
            {
                token = File.ReadAllText(TokenPath).Trim();
                if (token.Length < 32) throw new InvalidDataException("token 太短");
            }
            catch (Exception ex)
            {
                transportError = "讀不到 GM 通道 token（" + ex.GetType().Name
                    + "），遊戲服可能未啟動或仍是舊版";
                return false;
            }
            try
            {
                string body = "{\"operation\":" + JsonSerializer.Serialize(operation)
                    + ",\"payload\":"
                    + (payload.ValueKind == JsonValueKind.Undefined
                        ? "{}" : payload.GetRawText())
                    + "}";
                using (var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/gm"))
                {
                    req.Headers.Authorization =
                        new AuthenticationHeaderValue("Bearer", token);
                    req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                    using (HttpResponseMessage resp =
                           Http.SendAsync(req).GetAwaiter().GetResult())
                    {
                        string text = resp.Content.ReadAsStringAsync()
                            .GetAwaiter().GetResult();
                        if (!resp.IsSuccessStatusCode)
                        {
                            transportError = "GM 通道回應 HTTP "
                                + (int)resp.StatusCode;
                            return false;
                        }
                        using (JsonDocument doc = JsonDocument.Parse(text))
                        {
                            JsonElement root = doc.RootElement;
                            bool success = root.TryGetProperty("success", out JsonElement s)
                                && s.ValueKind == JsonValueKind.True;
                            if (!success)
                            {
                                string error = root.TryGetProperty("error", out JsonElement e)
                                    && e.ValueKind == JsonValueKind.String
                                    ? e.GetString() : "GM 操作失敗";
                                throw new InvalidDataException(error);
                            }
                            data = root.TryGetProperty("data", out JsonElement d)
                                ? d.Clone() : default;
                            return true;
                        }
                    }
                }
            }
            catch (InvalidDataException)
            {
                throw; // 業務錯誤，不回退
            }
            catch (Exception ex)
            {
                transportError = "GM 熱更新通道不可用（" + ex.GetType().Name
                    + "），遊戲服可能未啟動或仍是舊版";
                return false;
            }
        }
    }
}
