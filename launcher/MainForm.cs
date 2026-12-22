using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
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

internal sealed class Settings
{
    public string Ip { get; set; } = "127.0.0.1";
    public string ChannelPort { get; set; } = "7001";
    public string AuthPort { get; set; } = "5052";
    public string Account { get; set; } = "";
    public string GamePath { get; set; } = "";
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

        var lb = MakeLabel("遊戲位置", 22, y + 4);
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
        string? saved = null;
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
                    saved = s.GamePath;
                }
            }
        }
        catch { }

        // 優先使用登入器旁邊的 DNF.exe（放在 F:\DNF100\ 時就是這裡）
        var beside = Path.Combine(AppContext.BaseDirectory, "DNF.exe");
        if (File.Exists(beside)) { txtGame.Text = beside; Status("已找到同資料夾的 DNF.exe"); }
        else if (!string.IsNullOrWhiteSpace(saved) && File.Exists(saved)) { txtGame.Text = saved; Status("已找到 DNF.exe"); }
        else
        {
            var found = AutoDetectGame();
            if (found != null) { txtGame.Text = found; Status("已自動找到 DNF.exe"); }
            else Status("就緒（找不到 DNF.exe，請把登入器放到 DNF.exe 旁，或按「瀏覽…」選擇）");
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
        string[] rel = { @"客户端\DNF.exe", @"..\客户端\DNF.exe", @"..\DNF.exe" };
        foreach (var r in rel)
        {
            try { var p = Path.GetFullPath(Path.Combine(b, r)); if (File.Exists(p)) return p; } catch { }
        }
        return null;
    }

    private void Browse()
    {
        using var dlg = new OpenFileDialog { Title = "選擇遊戲的 DNF.exe", Filter = "DNF.exe|DNF.exe|執行檔 (*.exe)|*.exe" };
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
            if (p.Length == 0 || !File.Exists(p) || !Path.GetFileName(p).Equals("DNF.exe", StringComparison.OrdinalIgnoreCase))
            { Status("找不到 DNF.exe，請把登入器放到 DNF.exe 旁邊，或按「瀏覽…」選擇 DNF.exe。", true); return false; }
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
        string game = Path.GetFullPath(txtGame.Text.Trim());
        string clientDir = Path.GetDirectoryName(game)!;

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

        Status("登入成功，正在啟動遊戲…");
        try
        {
            var p = Process.Start(BuildStartInfo(game, clientDir, ip, channelPort, account));
            if (p == null) { Status("啟動 DNF.exe 失敗。", true); return; }
            Status($"已啟動遊戲（{account} → {ip}:{channelPort}）。");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 740)
        {
            Status("遊戲需要系統管理員權限：請對 DNF100-Launcher.exe 按右鍵，選「以系統管理員身分執行」。", true);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetPrivateProfileIntW", ExactSpelling = true)]
    private static extern uint ReadIniInt(string section, string key, int fallback, string path);

    // 與作者 DnfBridge 的 ClientLauncher.BuildStartInfo 完全相同的啟動方式：
    // 命令列 99?host?port?0?de509f65e9ccaae621cb7278fc2b8e6c?01?1?0?0?0?0?1?9n2b1c8r3w7y?0?0?19847
    // 工作目錄為客戶端目錄，並設定 DNF100_* 環境變數。
    internal static ProcessStartInfo BuildStartInfo(string game, string clientDir, string host, int port, string account)
    {
        string args = $"99?{host}?{port}?0?de509f65e9ccaae621cb7278fc2b8e6c?01?1?0?0?0?0?1?9n2b1c8r3w7y?0?0?19847";
        var psi = new ProcessStartInfo(game, args)
        {
            WorkingDirectory = clientDir,
            UseShellExecute = false
        };
        bool loopback = IPAddress.TryParse(host, out var addr) && IPAddress.IsLoopback(addr);
        string serverRoot = clientDir;
        if (loopback)
        {
            var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(clientDir));
            var fresh = parent == null ? null : Path.Combine(parent, "FreshRoot");
            if (fresh != null && Directory.Exists(fresh)) serverRoot = fresh;
        }
        psi.Environment["DNF100_SERVER_ROOT"] = serverRoot;
        psi.Environment["DNF100_CLIENT_ROOT"] = clientDir;
        psi.Environment["DNF100_PACKAGE1"] = clientDir;
        psi.Environment["DNF100_CHANNEL_HOST"] = host;
        psi.Environment["DNF100_CHANNEL_PORT"] = port.ToString();
        psi.Environment["DNF100_LOCAL_ACCOUNT"] = account;
        psi.Environment["AMIOKWSDOLN16HCHF9YWS530KM5D78QA"] = "06B07E94";

        try
        {
            var ini = Path.Combine(clientDir, "100Plugins", "MultiInstance", "MultiInstance.ini");
            if (ReadIniInt("MultiInstance", "Enabled", 0, ini) == 1) psi.Environment["DNF_MULTI_CLIENT"] = "1";
            else psi.Environment.Remove("DNF_MULTI_CLIENT");
        }
        catch { }
        return psi;
    }
}
