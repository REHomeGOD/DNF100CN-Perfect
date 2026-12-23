using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Web;

namespace GMWorkbench
{
    // Standalone GM workbench for the FreshRoot 1.1 local-file deployment.
    // BCL only (HttpListener), no NuGet, builds offline.
    //
    // The in-game GM channel (GmPipeHost/GmApplication) is Windows named-pipe
    // only and is skipped on Linux, so this tool edits state/store.json and
    // state/auction.json directly. The game server holds both in memory and
    // rewrites them wholesale on save: edit while it is stopped, or accept
    // that a running server will overwrite the edit (UI enforces an explicit
    // confirmation in that case; see Store.GameRunning).
    public static class Program
    {
        private sealed class Config
        {
            public string Password = "";
            public int Port = 18081;
            public string Bind = "+";
            public string GameRoot = "";
            public bool CookieSecure = false;
        }

        private sealed class Session
        {
            public string Csrf;
            public DateTime ExpiresUtc;
        }

        private static Config _cfg;
        private static GameStore _store;
        private static readonly Dictionary<string, Session> Sessions =
            new Dictionary<string, Session>();
        private static readonly Dictionary<string, Tuple<int, DateTime>> LoginFails =
            new Dictionary<string, Tuple<int, DateTime>>();
        private static readonly object SessionGate = new object();

        public static int Main(string[] args)
        {
            try
            {
                _cfg = LoadConfig(args);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("config error: " + ex.Message);
                return 2;
            }

            if (_cfg.Password == "CHANGE_ME_use_a_long_random_password")
            {
                Console.Error.WriteLine(
                    "refusing to start: config still contains the example placeholder password.");
                return 2;
            }
            bool allowNoPassword =
                Environment.GetEnvironmentVariable("GM_WORKBENCH_ALLOW_NO_PASSWORD") == "1";
            if (string.IsNullOrEmpty(_cfg.Password))
            {
                if (!allowNoPassword)
                {
                    Console.Error.WriteLine(
                        "refusing to start: no password set. Set GM_WORKBENCH_PASSWORD "
                        + "or Password in config.json (see config.example.json). "
                        + "GM_WORKBENCH_ALLOW_NO_PASSWORD=1 forces loopback-only without auth.");
                    return 2;
                }
                _cfg.Bind = "127.0.0.1";
                Console.WriteLine("WARNING: no password; loopback-only mode.");
            }

            if (string.IsNullOrEmpty(_cfg.GameRoot))
                _cfg.GameRoot = Directory.Exists("/opt/dnf100-cloud/game-11")
                    ? "/opt/dnf100-cloud/game-11"
                    : Directory.GetCurrentDirectory();
            _store = new GameStore(_cfg.GameRoot);

            string prefix = "http://" + _cfg.Bind + ":" + _cfg.Port + "/";
            using (HttpListener listener = new HttpListener())
            {
                listener.Prefixes.Add(prefix);
                try
                {
                    listener.Start();
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("listen failed on " + prefix + ": " + ex.Message);
                    return 3;
                }
                Console.WriteLine("GM workbench listening on " + prefix
                    + " gameRoot=" + _store.GameRoot
                    + " store=" + _store.StorePath
                    + " gameRunning=" + _store.GameRunning());
                while (true)
                {
                    HttpListenerContext ctx;
                    try
                    {
                        ctx = listener.GetContext();
                    }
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
                    if (r.TryGetProperty("Password", out JsonElement pw)) cfg.Password = pw.GetString() ?? "";
                    if (r.TryGetProperty("Port", out JsonElement port)) cfg.Port = port.GetInt32();
                    if (r.TryGetProperty("Bind", out JsonElement bind)) cfg.Bind = bind.GetString() ?? "+";
                    if (r.TryGetProperty("GameRoot", out JsonElement root)) cfg.GameRoot = root.GetString() ?? "";
                    if (r.TryGetProperty("CookieSecure", out JsonElement sec)) cfg.CookieSecure = sec.GetBoolean();
                }
                Console.WriteLine("config loaded from " + configPath);
            }
            string envPw = Environment.GetEnvironmentVariable("GM_WORKBENCH_PASSWORD");
            if (!string.IsNullOrEmpty(envPw)) cfg.Password = envPw;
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

        // ---- HTTP plumbing --------------------------------------------------

        private static void Handle(HttpListenerContext ctx)
        {
            try
            {
                Route(ctx);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("request error: " + ex);
                try { Send(ctx, 500, "text/plain; charset=utf-8", "internal error"); }
                catch { /* client gone */ }
            }
        }

        private static void Send(HttpListenerContext ctx, int status,
                                 string contentType, string body)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = contentType;
            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["X-Frame-Options"] = "DENY";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }

        private static void SendHtml(HttpListenerContext ctx, int status, string html)
        {
            Send(ctx, status, "text/html; charset=utf-8", html);
        }

        private static void Redirect(HttpListenerContext ctx, string location)
        {
            ctx.Response.StatusCode = 303;
            ctx.Response.Headers["Location"] = location;
            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.ContentLength64 = 0;
            ctx.Response.Close();
        }

        private static NameValueCollection ReadForm(HttpListenerContext ctx)
        {
            const int maxBytes = 65536;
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
                string text = Encoding.UTF8.GetString(ms.ToArray());
                return HttpUtility.ParseQueryString(text);
            }
        }

        private static string ClientIp(HttpListenerContext ctx)
        {
            IPEndPoint ep = ctx.Request.RemoteEndPoint;
            return ep == null ? "?" : ep.Address.ToString();
        }

        // ---- auth -----------------------------------------------------------

        private static bool FixedTimeEquals(string a, string b)
        {
            byte[] ha = SHA256.HashData(Encoding.UTF8.GetBytes(a ?? ""));
            byte[] hb = SHA256.HashData(Encoding.UTF8.GetBytes(b ?? ""));
            return CryptographicOperations.FixedTimeEquals(ha, hb);
        }

        private static string NewToken()
        {
            return Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        }

        private static Session CurrentSession(HttpListenerContext ctx)
        {
            if (string.IsNullOrEmpty(_cfg.Password))
                return new Session { Csrf = "no-password-mode", ExpiresUtc = DateTime.MaxValue };
            Cookie cookie = ctx.Request.Cookies["gm_session"];
            if (cookie == null || string.IsNullOrEmpty(cookie.Value)) return null;
            lock (SessionGate)
            {
                if (!Sessions.TryGetValue(cookie.Value, out Session s)) return null;
                if (s.ExpiresUtc <= DateTime.UtcNow)
                {
                    Sessions.Remove(cookie.Value);
                    return null;
                }
                return s;
            }
        }

        private static bool LoginLockedOut(string ip)
        {
            lock (SessionGate)
            {
                return LoginFails.TryGetValue(ip, out Tuple<int, DateTime> f)
                       && f.Item1 >= 5 && f.Item2 > DateTime.UtcNow;
            }
        }

        private static void RecordLoginFailure(string ip)
        {
            lock (SessionGate)
            {
                int fails = LoginFails.TryGetValue(ip, out Tuple<int, DateTime> f)
                    && f.Item2 > DateTime.UtcNow.AddMinutes(-10) ? f.Item1 + 1 : 1;
                LoginFails[ip] = Tuple.Create(fails, DateTime.UtcNow.AddSeconds(60));
            }
        }

        // ---- routing --------------------------------------------------------

        private static void Route(HttpListenerContext ctx)
        {
            string path = ctx.Request.Url.AbsolutePath;
            string method = ctx.Request.HttpMethod;

            if (path == "/healthz" && method == "GET")
            {
                Send(ctx, 200, "text/plain; charset=utf-8", "ok");
                return;
            }

            if (path == "/login")
            {
                if (method == "GET")
                {
                    if (CurrentSession(ctx) != null) { Redirect(ctx, "/"); return; }
                    SendHtml(ctx, 200, Pages.Login(null));
                    return;
                }
                if (method == "POST")
                {
                    string ip = ClientIp(ctx);
                    if (LoginLockedOut(ip))
                    {
                        SendHtml(ctx, 429, Pages.Login("失敗次數過多，請一分鐘後再試。"));
                        return;
                    }
                    NameValueCollection form = ReadForm(ctx);
                    if (!FixedTimeEquals(form["password"], _cfg.Password))
                    {
                        RecordLoginFailure(ip);
                        Thread.Sleep(500);
                        SendHtml(ctx, 401, Pages.Login("密碼錯誤。"));
                        return;
                    }
                    string token = NewToken();
                    lock (SessionGate)
                    {
                        Sessions[token] = new Session
                        {
                            Csrf = NewToken(),
                            ExpiresUtc = DateTime.UtcNow.AddHours(12),
                        };
                        LoginFails.Remove(ip);
                    }
                    ctx.Response.Headers.Add("Set-Cookie",
                        "gm_session=" + token + "; HttpOnly; SameSite=Strict; Path=/; Max-Age=43200"
                        + (_cfg.CookieSecure ? "; Secure" : ""));
                    Redirect(ctx, "/");
                    return;
                }
            }

            Session session = CurrentSession(ctx);
            if (session == null)
            {
                Redirect(ctx, "/login");
                return;
            }

            if (path == "/logout" && method == "POST")
            {
                Cookie cookie = ctx.Request.Cookies["gm_session"];
                if (cookie != null)
                    lock (SessionGate) { Sessions.Remove(cookie.Value); }
                ctx.Response.Headers.Add("Set-Cookie",
                    "gm_session=; HttpOnly; SameSite=Strict; Path=/; Max-Age=0");
                Redirect(ctx, "/login");
                return;
            }

            if (method == "GET" && path == "/")
            {
                NameValueCollection q = ctx.Request.QueryString;
                try
                {
                    System.Text.Json.Nodes.JsonObject root = _store.LoadStore();
                    SendHtml(ctx, 200, Pages.Dashboard(
                        _store.Accounts(root), _store.Characters(root),
                        _store.GameRunning(), q["msg"], q["err"]));
                }
                catch (Exception ex)
                {
                    SendHtml(ctx, 200, Pages.Dashboard(
                        new List<GameStore.AccountView>(), new List<GameStore.CharView>(),
                        _store.GameRunning(), null, ex.Message));
                }
                return;
            }

            if (method == "GET" && path == "/char")
            {
                int id = ParseInt(ctx.Request.QueryString["id"], -1);
                GameStore.CharView c = FindChar(id);
                if (c == null) { Redirect(ctx, "/?err=" + Uri.EscapeDataString("角色不存在")); return; }
                NameValueCollection q = ctx.Request.QueryString;
                SendHtml(ctx, 200, Pages.CharEdit(c, _store.GameRunning(),
                                                  session.Csrf, q["msg"], q["err"]));
                return;
            }

            if (method == "GET" && path == "/guilds")
            {
                try
                {
                    SendHtml(ctx, 200, Pages.Guilds(
                        _store.Guilds(_store.LoadStore()), _store.GameRunning()));
                }
                catch (Exception ex)
                {
                    SendHtml(ctx, 500, Pages.Guilds(
                        new List<GameStore.GuildView>(), _store.GameRunning())
                        + "<!-- " + Pages.Esc(ex.Message) + " -->");
                }
                return;
            }

            if (method == "GET" && path == "/inbox")
            {
                int id = ParseInt(ctx.Request.QueryString["id"], -1);
                GameStore.CharView c = FindChar(id);
                if (c == null) { Redirect(ctx, "/?err=" + Uri.EscapeDataString("角色不存在")); return; }
                SendHtml(ctx, 200, Pages.Inbox(c, _store.Inbox(id), _store.GameRunning()));
                return;
            }

            if (method == "POST" && path.StartsWith("/edit/"))
            {
                HandleEdit(ctx, path, session);
                return;
            }

            Send(ctx, 404, "text/plain; charset=utf-8", "not found");
        }

        private static GameStore.CharView FindChar(int id)
        {
            foreach (GameStore.CharView c in _store.Characters(_store.LoadStore()))
                if (c.Id == id) return c;
            return null;
        }

        private static int ParseInt(string s, int fallback)
        {
            return int.TryParse(s, out int v) ? v : fallback;
        }

        private static long ParseLong(string s, string label)
        {
            if (!long.TryParse(s, out long v))
                throw new InvalidDataException(label + "必須是整數。");
            return v;
        }

        private static void HandleEdit(HttpListenerContext ctx, string path, Session session)
        {
            NameValueCollection form = ReadForm(ctx);
            int charId = ParseInt(form["charId"], -1);
            string back = "/char?id=" + charId;
            try
            {
                if (!FixedTimeEquals(form["csrf"], session.Csrf))
                    throw new InvalidDataException("CSRF 校驗失敗，請刷新頁面重試。");
                if (charId <= 0)
                    throw new InvalidDataException("角色 ID 無效。");
                if (_store.GameRunning() && form["force"] != "1")
                    throw new InvalidDataException(
                        "遊戲服務運行中：寫入可能被覆蓋。請先停服，或勾選確認後再提交。");
                string actor = ClientIp(ctx);
                string detail;
                switch (path)
                {
                    case "/edit/gold":
                        detail = _store.EditGold(charId, ParseLong(form["amount"], "金幣"),
                                                 form["mode"] == "set", actor);
                        break;
                    case "/edit/cera":
                        detail = _store.EditCera(charId, ParseLong(form["amount"], "點券"),
                                                 form["mode"] == "set", actor);
                        break;
                    case "/edit/fatigue":
                        detail = _store.EditFatigue(charId,
                            (int)ParseLong(form["amount"], "疲勞"), actor);
                        break;
                    case "/edit/level":
                        detail = _store.EditLevel(charId,
                            (int)ParseLong(form["level"], "等級"), actor);
                        break;
                    case "/edit/mail":
                        detail = _store.SendMail(charId,
                            ParseLong(form["itemId"], "物品 ID"),
                            ParseLong(form["count"], "數量"),
                            string.IsNullOrEmpty(form["gold"]) ? 0 : ParseLong(form["gold"], "金幣"),
                            form["title"] ?? "", form["body"] ?? "", actor);
                        break;
                    default:
                        Send(ctx, 404, "text/plain; charset=utf-8", "not found");
                        return;
                }
                Redirect(ctx, back + "&msg=" + Uri.EscapeDataString("已寫入：" + detail));
            }
            catch (Exception ex)
            {
                Redirect(ctx, back + "&err=" + Uri.EscapeDataString(ex.Message));
            }
        }
    }
}
