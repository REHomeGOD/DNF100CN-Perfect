using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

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

// 伺服器地址不顯示在介面、也不以明文寫入源碼：編譯時以
// -p:ServerHostEncoded=<編碼值> 注入（UTF-8 後 XOR 再 Base64，
// 僅為避免明文外露的混淆，不是加密）。未注入時用本機佔位，
// 供開發測試。頻道／驗證 Port 為固定值，同樣不顯示。
internal static class ServerConfig
{
    internal const int ChannelPort = 7001;
    internal const int AuthPort = 5052;

    private static readonly byte[] Key = { 0x44, 0x4E, 0x46, 0x31, 0x30, 0x30, 0x21, 0x7E };

    internal static string Host { get; } = Decode();

    private static string Decode()
    {
        try
        {
            var encoded = typeof(ServerConfig).Assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "ServerHostEncoded")?.Value;
            if (!string.IsNullOrWhiteSpace(encoded))
            {
                var bytes = Convert.FromBase64String(encoded.Trim());
                for (int i = 0; i < bytes.Length; i++) bytes[i] ^= Key[i % Key.Length];
                var host = Encoding.UTF8.GetString(bytes).Trim();
                if (host.Length > 0 && host.All(c => !char.IsWhiteSpace(c) && c != '/' && c != ':'))
                    return host;
            }
        }
        catch { }
        return "127.0.0.1";
    }
}

internal sealed class Settings
{
    public string Account { get; set; } = "";
    public bool RememberAccount { get; set; } = true;
    public string GamePath { get; set; } = "";
    // 舊版設定（DnfBridge 路徑），僅用於推導 DNF.exe 位置，不再使用橋接器。
    public string BridgePath { get; set; } = "";
}

internal sealed class MainForm : Form
{
    private readonly TextBox txtGame = new();
    private readonly Button btnBrowse = new() { Text = "瀏覽…" };
    private readonly TextBox txtAccount = new();
    private readonly TextBox txtPassword = new() { UseSystemPasswordChar = true };
    private readonly CheckBox chkRemember = new() { Text = "記住帳號", Checked = true, AutoSize = true };
    private readonly Button btnRegister = new() { Text = "註冊帳號" };
    private readonly Button btnLogin = new() { Text = "啟動遊戲" };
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
        ClientSize = new Size(500, 330);
        BackColor = Color.FromArgb(245, 246, 248);

        var title = new Label
        {
            Text = "DNF100 登入器", Font = new Font("Microsoft JhengHei UI", 15f, FontStyle.Bold),
            ForeColor = Color.FromArgb(40, 60, 110), AutoSize = true, Location = new Point(22, 14)
        };
        Controls.Add(title);

        int y = 60;
        var lg = MakeLabel("遊戲位置", 22, y + 4);
        txtGame.SetBounds(110, y, 270, 26);
        btnBrowse.SetBounds(388, y - 1, 90, 28);
        btnBrowse.Click += (_, _) => Browse();
        Controls.AddRange(new Control[] { lg, txtGame, btnBrowse });
        y += 38;
        AddRow("帳號", txtAccount, y, 368); y += 38;
        AddRow("密碼", txtPassword, y, 368); y += 36;

        chkRemember.Location = new Point(110, y);
        Controls.Add(chkRemember);
        y += 34;

        btnRegister.SetBounds(110, y, 170, 38);
        btnLogin.SetBounds(288, y, 190, 38);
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
                    chkRemember.Checked = s.RememberAccount;
                    if (s.RememberAccount) txtAccount.Text = s.Account ?? "";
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
            if (found != null) txtGame.Text = found;
        }
        if (txtGame.Text.Length > 0 && File.Exists(txtGame.Text))
        {
            bool sameDir = string.Equals(
                Path.GetDirectoryName(Path.GetFullPath(txtGame.Text)),
                Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
            Status(sameDir ? "已找到同資料夾的 DNF.exe" : "已找到 DNF.exe：" + txtGame.Text);
        }
        else Status("就緒（找不到 DNF.exe，請按「瀏覽…」選擇遊戲目錄的 DNF.exe）");
        (txtAccount.Text.Length == 0 ? txtAccount : txtPassword).Focus();
    }

    private void SaveSettings()
    {
        try
        {
            var s = new Settings
            {
                Account = chkRemember.Checked ? txtAccount.Text.Trim() : "",
                RememberAccount = chkRemember.Checked,
                GamePath = txtGame.Text.Trim()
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
        // 常見安裝位置：各磁碟根目錄下的 DNF100\DNF.exe。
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
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            txtGame.Text = dlg.FileName;
            Status("已選擇 DNF.exe：" + dlg.FileName);
            SaveSettings();
        }
    }

    private async Task RunAsync(Func<Task> action)
    {
        btnRegister.Enabled = btnLogin.Enabled = false;
        try { await action(); }
        catch (HttpRequestException ex) { Status("無法連線伺服器：" + (ex.InnerException?.Message ?? ex.Message), true); }
        catch (TaskCanceledException) { Status("連線逾時，請確認網路與伺服器狀態。", true); }
        catch (Exception ex) { Status("錯誤：" + ex.Message, true); }
        finally { btnRegister.Enabled = btnLogin.Enabled = true; }
    }

    private bool ValidateCommon(bool needGame, out string account, out string password)
    {
        account = txtAccount.Text.Trim(); password = txtPassword.Text;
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

    private static async Task<(int Status, JsonElement Json, string Raw)> PostAuthAsync(string path, object body)
    {
        var host = ServerConfig.Host;
        var urlHost = host.Contains(':') && !host.StartsWith('[') ? "[" + host + "]" : host;
        using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var resp = await Http.PostAsync($"http://{urlHost}:{ServerConfig.AuthPort}{path}", content);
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
            "not found" => "伺服器找不到此介面。",
            _ => err
        };
        return $"（HTTP {status}）{zh}";
    }

    private async Task RegisterAsync()
    {
        if (!ValidateCommon(false, out var account, out var password)) return;
        Status("正在連線…");
        var (st, j, raw) = await PostAuthAsync("/auth/register", new { account, password });
        if (st == 200 && IsOk(j)) Status($"註冊成功：{account}，請按「啟動遊戲」。");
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
        if (!ValidateCommon(true, out var account, out var password)) return;
        string gameExe = Path.GetFullPath(txtGame.Text.Trim());
        string clientDir = Path.GetDirectoryName(gameExe)!;

        var macs = LocalMacs();
        if (macs.Count == 0) { Status("無法取得本機網卡 MAC，無法登入。", true); return; }

        Status("正在連線…");
        bool loggedIn = false; string lastErr = "";
        foreach (var mac in macs)
        {
            var (st, j, raw) = await PostAuthAsync("/auth/login", new { account, password, mac });
            if (st == 200 && IsOk(j)) { loggedIn = true; continue; }
            lastErr = ServerError(st, j, raw);
            if (st == 401 || st == 400 || st == 409) break;
        }
        if (!loggedIn) { Status("登入失敗" + lastErr, true); return; }
        SaveSettings();

        // 直接啟動 DNF.exe，不經 DnfBridge。啟動票據沿用成品客戶端格式
        // （明文 codec 方案的 outer token），頻道地址直接指向伺服器；
        // 帳號綁定仍由伺服器以登入時送出的 MAC／IP 對應遊戲回報完成。
        // 登入器以管理員權限執行（app.manifest），遊戲繼承同一權限，
        // 與現用登入器跳管理員確認的行為一致。
        // 啟動方式：優先自動搜尋遊戲包內的橋接組件（單机通信\\DnfBridge.exe，
        // 不需用戶在介面選擇）。成品客戶端需要橋接組件做 TCLS／協議修補
        // 才能起來；2026-12-26 實測直啟 DNF.exe 認證成功但 bootstrap
        // 靜默退出、無窗口無頻道連線。找不到橋接組件才直啟作後備，
        // 並監控 bootstrap 退出碼明確報錯，不無限卡在「正在載入插件」。
        string? bridge = FindBridge(clientDir);
        if (bridge != null)
        {
            Status("登入成功，正在透過橋接組件啟動遊戲…");
            bool ok = await LaunchViaBridgeAsync(bridge, clientDir, account);
            if (!ok) return;
            Status($"已啟動遊戲（{account}），等待遊戲窗口載入輸入法插件…");
            await Task.Run(() => ImePlugin.TryLoad(clientDir, gameExe,
                msg => { try { BeginInvoke(() => Status(msg)); } catch { } }));
            return;
        }

        Status("登入成功，未找到橋接組件，嘗試直接啟動遊戲…");
        string ticket = $"99?{ServerConfig.Host}?{ServerConfig.ChannelPort}?0?de509f65e9ccaae621cb7278fc2b8e6c?01?1?0?0?0?0?1?9n2b1c8r3w7y?0?0?19847";
        var psi = new ProcessStartInfo(gameExe)
        {
            UseShellExecute = false, WorkingDirectory = clientDir
        };
        psi.ArgumentList.Add(ticket);
        psi.Environment["AMIOKWSDOLN16HCHF9YWS530KM5D78QA"] = "06B07E94";
        string multi = Path.Combine(clientDir, "100Plugins", "MultiInstance", "MultiInstance.ini");
        if (File.Exists(multi) &&
            GetPrivateProfileIntW("MultiInstance", "Enabled", 0, multi) == 1)
            psi.Environment["DNF_MULTI_CLIENT"] = "1";
        else
            psi.Environment.Remove("DNF_MULTI_CLIENT");

        var game = Process.Start(psi) ?? throw new IOException("無法啟動 DNF.exe。");
        Status($"已啟動遊戲（{account}，PID {game.Id}），等待遊戲窗口…");
        // 監控 bootstrap：15 秒內退出且無 DNF 窗口＝直啟失敗，明確報錯。
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(15))
        {
            if (Process.GetProcessesByName("DNF").Any(p => { try { return p.MainWindowHandle != IntPtr.Zero; } catch { return false; } }))
                break;
            game.Refresh();
            if (game.HasExited)
            {
                Status($"遊戲啟動後立即退出（退出碼 {game.ExitCode}），未找到橋接組件（單机通信\\DnfBridge.exe）。請確認遊戲包完整，或把橋接組件放到遊戲目錄旁再試。", true);
                return;
            }
            Status($"等待遊戲窗口…（{clock.Elapsed.TotalSeconds:0} 秒）");
            await Task.Delay(500);
        }
        await Task.Run(() => ImePlugin.TryLoad(clientDir, gameExe,
            msg => { try { BeginInvoke(() => Status(msg)); } catch { } }));
    }

    // 在遊戲目錄、登入器目錄及其上層目錄附近搜尋橋接組件（深度有限，
    // 只找已知相對位置與兩層子目錄，避免全碟掃描）。
    private static string? FindBridge(string clientDir)
    {
        string[] rel =
        {
            "DnfBridge.exe", @"单机通信\DnfBridge.exe", @"程序\单机通信\DnfBridge.exe",
            @"单机版本\单机通信\DnfBridge.exe", @"服务端\单机通信\DnfBridge.exe",
        };
        var roots = new List<string>();
        foreach (var start in new[] { clientDir, AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(start);
            for (int i = 0; i < 4 && dir != null; i++, dir = dir.Parent)
                if (!roots.Contains(dir.FullName)) roots.Add(dir.FullName);
        }
        foreach (var root in roots)
            foreach (var r in rel)
            {
                try { var p = Path.GetFullPath(Path.Combine(root, r)); if (File.Exists(p)) return p; } catch { }
            }
        foreach (var root in roots)
        {
            try
            {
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

    private async Task<bool> LaunchViaBridgeAsync(string bridge, string clientDir, string account)
    {
        string bridgeDir = Path.GetDirectoryName(bridge)!;
        // 寫橋接組件設定：頻道地址指向伺服器（地址不顯示在介面）。
        try
        {
            string configDir = Path.Combine(bridgeDir, "Config");
            Directory.CreateDirectory(configDir);
            string config = Path.Combine(configDir, "launcher.json");
            JsonElement root = default;
            if (File.Exists(config))
            {
                try { root = JsonDocument.Parse(File.ReadAllText(config)).RootElement.Clone(); } catch { }
            }
            var dict = new Dictionary<string, object?>();
            if (root.ValueKind == JsonValueKind.Object)
                foreach (var prop in root.EnumerateObject()) dict[prop.Name] = prop.Value.Clone();
            dict["serverAddress"] = $"{ServerConfig.Host}:{ServerConfig.ChannelPort}";
            File.WriteAllText(config, JsonSerializer.Serialize(dict, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Status("寫入橋接組件設定失敗：" + ex.Message, true); return false; }

        int localPort;
        using (var l = new TcpListener(IPAddress.Loopback, 0)) { l.Start(); localPort = ((IPEndPoint)l.LocalEndpoint).Port; }
        var psi = new ProcessStartInfo(bridge)
        {
            UseShellExecute = false, WorkingDirectory = bridgeDir,
            CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
        };
        psi.ArgumentList.Add("--port");
        psi.ArgumentList.Add(localPort.ToString());
        string multi = Path.Combine(clientDir, "100Plugins", "MultiInstance", "MultiInstance.ini");
        if (File.Exists(multi) && GetPrivateProfileIntW("MultiInstance", "Enabled", 0, multi) == 1)
            psi.Environment["DNF_MULTI_CLIENT"] = "1";
        else
            psi.Environment.Remove("DNF_MULTI_CLIENT");
        var comp = Process.Start(psi) ?? throw new IOException("無法啟動橋接組件。");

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
                if (ping.IsSuccessStatusCode && IsOk(JsonDocument.Parse(await ping.Content.ReadAsStringAsync()).RootElement)) { ready = true; break; }
            }
            catch { }
            Status($"等待橋接組件就緒…（{sw.Elapsed.TotalSeconds:0} 秒）");
            await Task.Delay(300);
        }
        if (!ready)
        {
            Status(comp.HasExited ? $"橋接組件啟動後立即結束（退出碼 {comp.ExitCode}）。" : "橋接組件未就緒（等待逾時）。", true);
            return false;
        }
        var payload = JsonSerializer.Serialize(new { clientDir, account, host = ServerConfig.Host, port = ServerConfig.ChannelPort });
        using var body = new StringContent(payload, Encoding.UTF8);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var resp = await local.PostAsync("api/launch", body);
        bool ok = resp.IsSuccessStatusCode && IsOk(JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement);
        if (!ok) Status($"橋接組件拒絕啟動遊戲（HTTP {(int)resp.StatusCode}）。請查看橋接組件旁 Logs\\launcher.log。", true);
        return ok;
    }

    [DllImport("kernel32.dll", EntryPoint = "GetPrivateProfileIntW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetPrivateProfileIntW(string section, string key, int fallback, string path);
}
