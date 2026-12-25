using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dnf100Launcher;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

internal sealed class Settings
{
    public string Ip { get; set; } = "127.0.0.1";
    public string ChannelPort { get; set; } = "7001";
    public string AuthPort { get; set; } = "5052";
    public string Account { get; set; } = "";
    public string GamePath { get; set; } = "";
    // 舊版設定（DnfBridge 路徑），僅用於推導 DNF.exe 位置，不再使用橋接器。
    public string BridgePath { get; set; } = "";
}

internal sealed class MainForm : Form
{
    private readonly TextBox txtIp = new() { Text = "127.0.0.1" };
    private readonly TextBox txtChannel = new() { Text = "7001" };
    private readonly TextBox txtAuth = new() { Text = "5052" };
    private readonly TextBox txtAccount = new();
    private readonly TextBox txtPassword = new() { UseSystemPasswordChar = true };
    private readonly TextBox txtGame = new();
    private readonly Button btnBrowse = new() { Text = "瀏覽…" };
    private readonly Button btnRegister = new() { Text = "註冊帳號" };
    private readonly Button btnLogin = new() { Text = "登入並啟動遊戲" };
    private readonly Label lblStatus = new() { Text = "就緒", AutoEllipsis = true };
    private readonly string settingsPath = Path.Combine(AppContext.BaseDirectory, "launcher-settings.json");

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(8)
    }) { Timeout = TimeSpan.FromSeconds(15) };

    public MainForm()
    {
        Text = "DNF100 登入器";
        Font = new Font("Microsoft JhengHei UI", 9.5f);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(500, 372);
        BackColor = Color.FromArgb(245, 246, 248);

        var title = new Label
        {
            Text = "DNF100 登入器", Font = new Font("Microsoft JhengHei UI", 15f, FontStyle.Bold),
            ForeColor = Color.FromArgb(40, 60, 110), AutoSize = true, Location = new Point(22, 14)
        };
        Controls.Add(title);

        int y = 60;
        AddRow("伺服器 IP", txtIp, y, 300); y += 38;
        var lc = MakeLabel("頻道 Port", 22, y + 4);
        txtChannel.SetBounds(110, y, 90, 26);
        var la = MakeLabel("驗證 Port", 230, y + 4);
        txtAuth.SetBounds(310, y, 90, 26);
        Controls.AddRange(new Control[] { lc, txtChannel, la, txtAuth });
        y += 38;
        AddRow("帳號", txtAccount, y, 300); y += 38;
        AddRow("密碼", txtPassword, y, 300); y += 38;

        var lb = MakeLabel("DNF.exe", 22, y + 4);
        txtGame.SetBounds(110, y, 270, 26);
        btnBrowse.SetBounds(388, y - 1, 90, 28);
        btnBrowse.Click += (_, _) => Browse();
        Controls.AddRange(new Control[] { lb, txtGame, btnBrowse });
        y += 46;

        btnRegister.SetBounds(110, y, 130, 38);
        btnLogin.SetBounds(250, y, 228, 38);
        btnLogin.BackColor = Color.FromArgb(52, 96, 190);
        btnLogin.ForeColor = Color.White;
        btnLogin.FlatStyle = FlatStyle.Flat;
        btnLogin.FlatAppearance.BorderSize = 0;
        btnRegister.Click += async (_, _) => await RunAsync(RegisterAsync);
        btnLogin.Click += async (_, _) => await RunAsync(LoginAndLaunchAsync);
        AcceptButton = btnLogin;
        Controls.AddRange(new Control[] { btnRegister, btnLogin });
        y += 50;

        lblStatus.SetBounds(22, y, 456, 44);
        lblStatus.ForeColor = Color.FromArgb(70, 70, 70);
        Controls.Add(lblStatus);

        Load += (_, _) => LoadSettings();
        FormClosing += (_, _) => SaveSettings();
    }

    private Label MakeLabel(string text, int x, int y) =>
        new() { Text = text, AutoSize = true, Location = new Point(x, y) };

    private void AddRow(string label, TextBox box, int y, int width)
    {
        Controls.Add(MakeLabel(label, 22, y + 4));
        box.SetBounds(110, y, width, 26);
        Controls.Add(box);
    }

    private void Status(string text, bool error = false)
    {
        lblStatus.Text = text;
        lblStatus.ForeColor = error ? Color.FromArgb(190, 40, 40) : Color.FromArgb(30, 120, 60);
    }

    private void LoadSettings()
    {
        try
        {
            if (File.Exists(settingsPath))
            {
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(settingsPath));
                if (s != null)
                {
                    if (!string.IsNullOrWhiteSpace(s.Ip)) txtIp.Text = s.Ip;
                    if (!string.IsNullOrWhiteSpace(s.ChannelPort)) txtChannel.Text = s.ChannelPort;
                    if (!string.IsNullOrWhiteSpace(s.AuthPort)) txtAuth.Text = s.AuthPort;
                    txtAccount.Text = s.Account ?? "";
                    if (!string.IsNullOrWhiteSpace(s.GamePath) && File.Exists(s.GamePath)) txtGame.Text = s.GamePath;
                    else if (!string.IsNullOrWhiteSpace(s.BridgePath))
                    {
                        // 舊設定只有 DnfBridge 路徑時，在其附近找 DNF.exe。
                        var derived = FindGameNear(Path.GetDirectoryName(s.BridgePath));
                        if (derived != null) txtGame.Text = derived;
                    }
                }
            }
        }
        catch { }
        if (txtGame.Text.Length == 0)
        {
            var found = AutoDetectGame();
            if (found != null) { txtGame.Text = found; Status("已自動找到 DNF.exe：" + found); }
            else Status("就緒（找不到 DNF.exe，請按「瀏覽…」選擇遊戲目錄的 DNF.exe）");
        }
        (txtAccount.Text.Length == 0 ? txtAccount : txtPassword).Focus();
    }

    private void SaveSettings()
    {
        try
        {
            var s = new Settings
            {
                Ip = txtIp.Text.Trim(), ChannelPort = txtChannel.Text.Trim(), AuthPort = txtAuth.Text.Trim(),
                Account = txtAccount.Text.Trim(), GamePath = txtGame.Text.Trim()
            };
            File.WriteAllText(settingsPath, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private static string? AutoDetectGame()
    {
        string b = AppContext.BaseDirectory;
        string[] rel =
        {
            "DNF.exe", @"客户端\DNF.exe", @"..\DNF.exe", @"..\客户端\DNF.exe",
            @"DNF100\DNF.exe", @"..\DNF100\DNF.exe",
        };
        foreach (var r in rel)
        {
            try { var p = Path.GetFullPath(Path.Combine(b, r)); if (File.Exists(p)) return p; } catch { }
        }
        // 常見安裝位置：各磁碟根目錄下的 DNF100\DNF.exe（如 F:\\DNF100\\DNF.exe）。
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                var p = Path.Combine(d.RootDirectory.FullName, "DNF100", "DNF.exe");
                if (File.Exists(p)) return p;
            }
        }
        catch { }
        return FindGameNear(b);
    }

    // 在指定資料夾往下找兩層 DNF.exe（舊 DnfBridge 設定推導用）。
    private static string? FindGameNear(string? dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;
        try
        {
            var direct = Path.Combine(dir, "DNF.exe");
            if (File.Exists(direct)) return direct;
            foreach (var d in Directory.EnumerateDirectories(dir))
            {
                var p = Path.Combine(d, "DNF.exe");
                if (File.Exists(p)) return p;
                foreach (var d2 in Directory.EnumerateDirectories(d))
                {
                    p = Path.Combine(d2, "DNF.exe");
                    if (File.Exists(p)) return p;
                }
            }
            var parent = Directory.GetParent(dir)?.FullName;
            if (parent != null)
            {
                foreach (var rel in new[] { "DNF.exe", @"客户端\DNF.exe", @"DNF100\DNF.exe" })
                {
                    var p = Path.Combine(parent, rel);
                    if (File.Exists(p)) return p;
                }
            }
        }
        catch { }
        return null;
    }

    private void Browse()
    {
        using var dlg = new OpenFileDialog { Title = "選擇遊戲 DNF.exe", Filter = "DNF.exe|DNF.exe|執行檔 (*.exe)|*.exe" };
        if (File.Exists(txtGame.Text)) dlg.InitialDirectory = Path.GetDirectoryName(txtGame.Text);
        if (dlg.ShowDialog(this) == DialogResult.OK) txtGame.Text = dlg.FileName;
    }

    private async Task RunAsync(Func<Task> action)
    {
        btnRegister.Enabled = btnLogin.Enabled = false;
        try { await action(); }
        catch (HttpRequestException ex) { Status("無法連線伺服器：" + (ex.InnerException?.Message ?? ex.Message), true); }
        catch (TaskCanceledException) { Status("連線逾時，請確認 IP、Port 與網路。", true); }
        catch (Exception ex) { Status("錯誤：" + ex.Message, true); }
        finally { btnRegister.Enabled = btnLogin.Enabled = true; }
    }

    private bool ValidateCommon(bool needGame, out string ip, out int channelPort, out int authPort, out string account, out string password)
    {
        ip = txtIp.Text.Trim(); channelPort = 0; authPort = 0;
        account = txtAccount.Text.Trim(); password = txtPassword.Text;
        if (ip.Length == 0 || ip.Any(c => char.IsWhiteSpace(c) || c == '/' || c == ':'))
        { Status("請輸入正確的伺服器 IP 或網域名稱。", true); return false; }
        if (!int.TryParse(txtChannel.Text.Trim(), out channelPort) || channelPort < 1 || channelPort > 65535)
        { Status("頻道 Port 不正確。", true); return false; }
        if (!int.TryParse(txtAuth.Text.Trim(), out authPort) || authPort < 1 || authPort > 65535)
        { Status("驗證 Port 不正確。", true); return false; }
        if (account.Length < 1 || account.Length > 30 || account.Any(c => c < '!' || c > '~'))
        { Status("帳號需為 1～30 個英數字或符號（不可有空白或中文）。", true); return false; }
        if (password.Length < 1 || password.Length > 64)
        { Status("請輸入密碼（最多 64 字元）。", true); return false; }
        if (needGame)
        {
            var p = txtGame.Text.Trim();
            if (p.Length == 0 || !File.Exists(p))
            { Status("找不到 DNF.exe，請按「瀏覽…」選擇遊戲目錄的 DNF.exe。", true); return false; }
        }
        return true;
    }

    private static async Task<(int Status, JsonElement Json, string Raw)> PostAuthAsync(string ip, int port, string path, object body)
    {
        var host = ip.Contains(':') && !ip.StartsWith('[') ? "[" + ip + "]" : ip;
        using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var resp = await Http.PostAsync($"http://{host}:{port}{path}", content);
        var raw = await resp.Content.ReadAsStringAsync();
        JsonElement json = default;
        try { json = JsonDocument.Parse(raw).RootElement.Clone(); } catch { }
        return ((int)resp.StatusCode, json, raw);
    }

    private static bool IsOk(JsonElement j) =>
        j.ValueKind == JsonValueKind.Object && j.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;

    private static string ServerError(int status, JsonElement j, string raw)
    {
        string err = j.ValueKind == JsonValueKind.Object && j.TryGetProperty("error", out var e) ? e.GetString() ?? "" : raw.Trim();
        string zh = err switch
        {
            "账号已存在，请直接登录" => "帳號已存在，請直接登入。",
            "账号不存在，请先注册" => "帳號不存在，請先註冊。",
            "密码不对" => "密碼錯誤。",
            "bad account" => "帳號格式不正確。",
            "password required" => "請輸入密碼。",
            "需要本机 MAC，请更新登录器" => "伺服器要求本機 MAC，登入器未能取得。",
            "not found" => "伺服器找不到此介面，請確認驗證 Port。",
            _ => err
        };
        return $"（HTTP {status}）{zh}";
    }

    private async Task RegisterAsync()
    {
        if (!ValidateCommon(false, out var ip, out _, out var authPort, out var account, out var password)) return;
        Status("正在連線…");
        var (st, j, raw) = await PostAuthAsync(ip, authPort, "/auth/register", new { account, password });
        if (st == 200 && IsOk(j)) Status($"註冊成功：{account}，請按「登入並啟動遊戲」。");
        else Status("註冊失敗" + ServerError(st, j, raw), true);
    }

    // 服務端以「登入時送出的 MAC」對應遊戲回報的 MAC，兩者必須一致。
    // 這裡送出本機所有可用網卡的 MAC，讓遊戲不論回報哪一張網卡都能對上。
    private static List<string> LocalMacs()
    {
        var list = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var m = ni.GetPhysicalAddress().ToString().ToLowerInvariant();
                if (m.Length == 12 && m != "000000000000" && !list.Contains(m)) list.Add(m);
            }
        }
        catch { }
        return list;
    }

    private async Task LoginAndLaunchAsync()
    {
        if (!ValidateCommon(true, out var ip, out var channelPort, out var authPort, out var account, out var password)) return;
        string gameExe = Path.GetFullPath(txtGame.Text.Trim());
        string clientDir = Path.GetDirectoryName(gameExe)!;

        var macs = LocalMacs();
        if (macs.Count == 0) { Status("無法取得本機網卡 MAC，無法登入。", true); return; }

        Status("正在連線…");
        bool loggedIn = false; string lastErr = "";
        foreach (var mac in macs)
        {
            var (st, j, raw) = await PostAuthAsync(ip, authPort, "/auth/login", new { account, password, mac });
            if (st == 200 && IsOk(j)) { loggedIn = true; continue; }
            lastErr = ServerError(st, j, raw);
            if (st == 401 || st == 400 || st == 409) break;
        }
        if (!loggedIn) { Status("登入失敗" + lastErr, true); return; }
        SaveSettings();

        // 遊戲必須由客戶端自帶的 DnfBridge 啟動（正確票據/環境由它生成）；
        // 直接啟動 DNF.exe 會因票據格式不符靜默退出、無窗口。
        // 介面仍選 DNF.exe，Bridge 在遊戲目錄附近自動尋找。
        string? bridge = FindBridge(clientDir);
        if (bridge == null)
        {
            Status("找不到 DnfBridge.exe（遊戲目錄附近），無法啟動遊戲。請確認客戶端完整。", true);
            return;
        }
        string bridgeDir = Path.GetDirectoryName(bridge)!;
        Status("登入成功，正在設定並啟動遊戲…");
        string config = Path.Combine(bridgeDir, "Config", "launcher.json");
        UpdateLauncherConfig(config, bridgeDir, ip, channelPort, clientDir);

        int localPort = FreePort();
        var psi = new ProcessStartInfo(bridge)
        {
            UseShellExecute = false, WorkingDirectory = bridgeDir, CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        psi.ArgumentList.Add("--port");
        psi.ArgumentList.Add(localPort.ToString());
        var comp = Process.Start(psi) ?? throw new IOException("無法啟動 DnfBridge.exe。");

        using var local = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{localPort}/"), Timeout = TimeSpan.FromSeconds(15)
        };
        bool ready = false;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(12) && !comp.HasExited)
        {
            try
            {
                using var ping = await local.GetAsync("api/ping");
                if (ping.IsSuccessStatusCode && HasOk(await ping.Content.ReadAsStringAsync())) { ready = true; break; }
            }
            catch (HttpRequestException) { }
            await Task.Delay(150);
        }
        if (!ready)
        {
            Status(comp.HasExited ? $"DnfBridge 啟動後立即結束（退出碼 {comp.ExitCode}）。" : "DnfBridge 未就緒（等待逾時）。", true);
            return;
        }
        var payload = JsonSerializer.Serialize(new { clientDir, account, host = ip, port = channelPort });
        using var body = new StringContent(payload, Encoding.UTF8);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var resp = await local.PostAsync("api/launch", body);
        bool ok = resp.IsSuccessStatusCode && HasOk(await resp.Content.ReadAsStringAsync());
        if (!ok)
        {
            Status($"DnfBridge 拒絕啟動遊戲（HTTP {(int)resp.StatusCode}）。請查看 DnfBridge 旁 Logs\\launcher.log。", true);
            return;
        }
        Status($"已啟動遊戲（{account} → {ip}:{channelPort}），等待遊戲窗口…");
        await Task.Run(() => ImePlugin.TryLoad(clientDir, gameExe, msg => BeginInvoke(() => Status(msg))));
    }

    private static bool HasOk(string raw)
    {
        try
        {
            var r = JsonDocument.Parse(raw).RootElement;
            return r.ValueKind == JsonValueKind.Object &&
                   ((r.TryGetProperty("ok", out var ok) || r.TryGetProperty("Ok", out ok)) && ok.ValueKind == JsonValueKind.True);
        }
        catch { return false; }
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    // 在遊戲目錄、登入器目錄及其附近兩層找 DnfBridge.exe。
    private static string? FindBridge(string clientDir)
    {
        var roots = new List<string> { clientDir, AppContext.BaseDirectory };
        var parent = Directory.GetParent(clientDir)?.FullName;
        if (parent != null) roots.Add(parent);
        foreach (var root in roots)
        {
            foreach (var rel in new[] { "DnfBridge.exe", @"单机通信\DnfBridge.exe", @"程序\单机通信\DnfBridge.exe", @"服务端\单机通信\DnfBridge.exe" })
            {
                try { var p = Path.GetFullPath(Path.Combine(root, rel)); if (File.Exists(p)) return p; } catch { }
            }
        }
        foreach (var root in roots)
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (var d in Directory.EnumerateDirectories(root))
                {
                    var p = Path.Combine(d, "DnfBridge.exe");
                    if (File.Exists(p)) return p;
                    foreach (var d2 in Directory.EnumerateDirectories(d))
                    {
                        p = Path.Combine(d2, "DnfBridge.exe");
                        if (File.Exists(p)) return p;
                    }
                }
            }
            catch { }
        }
        return null;
    }

    private static void UpdateLauncherConfig(string config, string bridgeDir, string ip, int channelPort, string clientDir)
    {
        JsonObject root;
        if (File.Exists(config))
        {
            root = JsonNode.Parse(File.ReadAllText(config), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                   ?? new JsonObject();
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(config)!);
            root = new JsonObject();
        }
        root["mode"] = "online";
        root["serverAddress"] = $"{ip}:{channelPort}";
        root["clientDirectory"] = clientDir;
        if (root["server"] is not JsonObject server) { server = new JsonObject(); root["server"] = server; }
        server["host"] = ip;
        server["port"] = channelPort;
        string text = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        string tmp = config + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, config, true);
    }

    [DllImport("kernel32.dll", EntryPoint = "GetPrivateProfileIntW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetPrivateProfileIntW(string section, string key, int fallback, string path);
}
