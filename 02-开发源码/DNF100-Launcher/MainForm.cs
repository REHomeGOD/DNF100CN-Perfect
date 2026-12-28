using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Dnf100Launcher;

internal static class Program
{
    // 壓縮的單檔 bundle 會把內容解壓到暫存目錄，AppContext.BaseDirectory 會指向該暫存目錄；
    // 因此改用執行檔本身的所在目錄。
    internal static readonly string ExeDir =
        Path.GetDirectoryName(Environment.ProcessPath) is { Length: > 0 } d ? d : AppContext.BaseDirectory;

    [STAThread]
    private static void Main()
    {
        // 啟動時先清掉之前累積的日誌，再開始寫本次的日誌。
        PluginLoader.ClearOldLogsAtStartup();
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

// ===== 伺服器位址（明文，直接修改下面三行即可）=====
// DefaultServerIp   ：伺服器 IP 或網域名稱。公開源碼預設為 127.0.0.1 佔位，
//                     編譯前請改成自己的伺服器地址。
// DefaultChannelPort：遊戲頻道 Port（傳給 DNF.exe 的啟動參數與環境變數）。
// DefaultAuthPort   ：登入／註冊驗證用的 HTTP Port。
internal static class Endpoint
{
    internal const string DefaultServerIp = "127.0.0.1";
    internal const int DefaultChannelPort = 7001;
    internal const int DefaultAuthPort = 5052;

    internal static string Host => DefaultServerIp;
    internal static int ChannelPort => DefaultChannelPort;
    internal static int AuthPort => DefaultAuthPort;
}

// 只儲存遊戲位置、帳號與「記住帳號」，絕不寫入伺服器位址或 Port。
internal sealed class Settings
{
    public string Account { get; set; } = "";
    public string GamePath { get; set; } = "";
    public bool RememberAccount { get; set; } = true;

    internal static Settings? Load(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object) return null;
        var s = new Settings();
        if (r.TryGetProperty("Account", out var a) && a.ValueKind == JsonValueKind.String) s.Account = a.GetString() ?? "";
        if (r.TryGetProperty("GamePath", out var g) && g.ValueKind == JsonValueKind.String) s.GamePath = g.GetString() ?? "";
        if (r.TryGetProperty("RememberAccount", out var m) && (m.ValueKind == JsonValueKind.True || m.ValueKind == JsonValueKind.False)) s.RememberAccount = m.GetBoolean();
        return s;
    }

    internal string Save()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("Account", Account);
            w.WriteString("GamePath", GamePath);
            w.WriteBoolean("RememberAccount", RememberAccount);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}

internal sealed class MainForm : Form
{
    private readonly TextBox txtAccount = new();
    private readonly TextBox txtPassword = new() { UseSystemPasswordChar = true };
    private readonly TextBox txtGame = new();
    private readonly CheckBox chkRemember = new() { Text = "記住帳號", AutoSize = true, Checked = true };
    private readonly Button btnBrowse = new() { Text = "瀏覽…" };
    private readonly Button btnRegister = new() { Text = "註冊帳號" };
    private readonly Button btnLogin = new() { Text = "啟動遊戲" };
    private readonly Label lblStatus = new() { Text = "就緒", AutoEllipsis = true };
    private readonly string settingsPath = Path.Combine(Program.ExeDir, "launcher-settings.json");

    private const string ConnError = "無法連線到伺服器，請確認網路狀態或稍後再試。";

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
        ClientSize = new Size(500, 300);
        BackColor = Color.FromArgb(245, 246, 248);

        var title = new Label
        {
            Text = "DNF100 登入器", Font = new Font("Microsoft JhengHei UI", 15f, FontStyle.Bold),
            ForeColor = Color.FromArgb(40, 60, 110), AutoSize = true, Location = new Point(22, 14)
        };
        Controls.Add(title);

        int y = 62;
        var lb = MakeLabel("遊戲位置", 22, y + 4);
        txtGame.SetBounds(110, y, 270, 26);
        btnBrowse.SetBounds(388, y - 1, 90, 28);
        btnBrowse.Click += (_, _) => Browse();
        Controls.AddRange(new Control[] { lb, txtGame, btnBrowse });
        y += 40;
        AddRow("帳號", txtAccount, y, 300); y += 40;
        AddRow("密碼", txtPassword, y, 300); y += 36;

        chkRemember.Location = new Point(110, y);
        Controls.Add(chkRemember);
        y += 36;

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

        lblStatus.SetBounds(22, y, 456, 40);
        lblStatus.ForeColor = Color.FromArgb(70, 70, 70);
        Controls.Add(lblStatus);

        Load += (_, _) => LoadSettings();
        FormClosing += (_, e) =>
        {
            SaveSettings();
            if (e.CloseReason == CloseReason.UserClosing && CareerCaptions.InUse() &&
                MessageBox.Show(this, "遊戲還在進行中。關閉登入器後，協戰師與藍拳使者的技能會失效。\n（重新開啟登入器即可恢復）\n\n確定要關閉嗎？",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                e.Cancel = true;
        };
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
                // 舊版設定檔若含有 Ip / ChannelPort / AuthPort，讀取時會直接忽略，
                // 並在下次儲存時被移除。
                var s = Settings.Load(File.ReadAllText(settingsPath));
                if (s != null)
                {
                    chkRemember.Checked = s.RememberAccount;
                    txtAccount.Text = s.RememberAccount ? (s.Account ?? "") : "";
                    saved = s.GamePath;
                }
            }
        }
        catch { }

        // 優先使用登入器旁邊的 DNF.exe（放在 DNF100 資料夾時就是這裡）
        var beside = Path.Combine(Program.ExeDir, "DNF.exe");
        if (File.Exists(beside)) { txtGame.Text = beside; Status("已找到同資料夾的 DNF.exe"); }
        else if (!string.IsNullOrWhiteSpace(saved) && File.Exists(saved)) { txtGame.Text = saved; Status("已找到 DNF.exe"); }
        else
        {
            var found = AutoDetectGame();
            if (found != null) { txtGame.Text = found; Status("已自動找到 DNF.exe"); }
            else Status("就緒（找不到 DNF.exe，請把登入器放到 DNF.exe 旁，或按「瀏覽…」選擇）");
        }
        (txtAccount.Text.Length == 0 ? txtAccount : txtPassword).Focus();

        // 遊戲仍在執行時重開登入器，自動接續協戰師與藍拳使者的技能支援。
        try
        {
            if (File.Exists(txtGame.Text) && Path.GetDirectoryName(Path.GetFullPath(txtGame.Text)) is { } dir)
                CareerCaptions.Resume(dir, ServerAddress);
        }
        catch { }
    }

    private void SaveSettings()
    {
        try
        {
            var s = new Settings
            {
                RememberAccount = chkRemember.Checked,
                Account = chkRemember.Checked ? txtAccount.Text.Trim() : "",
                GamePath = txtGame.Text.Trim()
            };
            File.WriteAllText(settingsPath, s.Save());
        }
        catch { }
    }

    private static string? AutoDetectGame()
    {
        string b = Program.ExeDir;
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

    // 任何例外都只顯示不含位址的友善訊息（.NET 的例外訊息會帶出 (IP:Port)）。
    private async Task RunAsync(Func<Task> action)
    {
        btnRegister.Enabled = btnLogin.Enabled = false;
        try { await action(); }
        catch (HttpRequestException) { Status(ConnError, true); }
        catch (SocketException) { Status(ConnError, true); }
        catch (IOException) { Status(ConnError, true); }
        catch (TaskCanceledException) { Status("連線逾時，請確認網路狀態或稍後再試。", true); }
        catch (OperationCanceledException) { Status("連線逾時，請確認網路狀態或稍後再試。", true); }
        catch (Exception ex) when (ex.InnerException is SocketException or IOException or HttpRequestException)
        { Status(ConnError, true); }
        catch { Status("發生未預期的錯誤，請稍後再試。", true); }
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
            if (p.Length == 0 || !File.Exists(p) || !Path.GetFileName(p).Equals("DNF.exe", StringComparison.OrdinalIgnoreCase))
            { Status("找不到 DNF.exe，請把登入器放到 DNF.exe 旁邊，或按「瀏覽…」選擇 DNF.exe。", true); return false; }
        }
        return true;
    }

    private static async Task<(int Status, JsonElement Json, string Raw)> PostAuthAsync(string path, object body)
    {
        using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var resp = await Http.PostAsync($"http://{Endpoint.Host}:{Endpoint.AuthPort}{path}", content);
        var raw = await resp.Content.ReadAsStringAsync();
        JsonElement json = default;
        try { json = JsonDocument.Parse(raw).RootElement.Clone(); } catch { }
        return ((int)resp.StatusCode, json, raw);
    }

    private static string ServerAddress => "http://" + Endpoint.Host + ":" + Endpoint.AuthPort;

    // 只供查詢自己角色的職業狀態；舊版伺服器沒有這個欄位。
    private static string CareerKey(JsonElement j) =>
        j.ValueKind == JsonValueKind.Object && j.TryGetProperty("career", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() ?? "" : "";

    private static bool IsOk(JsonElement j) =>
        j.ValueKind == JsonValueKind.Object && j.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;

    // 只顯示已知的伺服器錯誤代碼對應的中文訊息；未知內容一律不原樣顯示，避免洩漏位址。
    private static string ServerError(int status, JsonElement j)
    {
        string err = j.ValueKind == JsonValueKind.Object && j.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String
            ? e.GetString() ?? "" : "";
        string zh = err switch
        {
            "账号已存在，请直接登录" => "帳號已存在，請直接登入。",
            "账号不存在，请先注册" => "帳號不存在，請先註冊。",
            "密码不对" => "密碼錯誤。",
            "bad account" => "帳號格式不正確。",
            "password required" => "請輸入密碼。",
            "需要本机 MAC，请更新登录器" => "伺服器要求本機 MAC，登入器未能取得。",
            "not found" => "伺服器暫時無法處理此請求，請稍後再試。",
            _ => status >= 500 ? "伺服器發生錯誤，請稍後再試。" : "伺服器回應異常，請稍後再試。"
        };
        return $"（HTTP {status}）{zh}";
    }

    private async Task RegisterAsync()
    {
        if (!ValidateCommon(false, out var account, out var password)) return;
        Status("正在連線…");
        var (st, j, _) = await PostAuthAsync("/auth/register", new Dictionary<string, object> { ["account"] = account, ["password"] = password });
        if (st == 200 && IsOk(j)) Status($"註冊成功：{account}，請按「啟動遊戲」。");
        else Status("註冊失敗" + ServerError(st, j), true);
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
        string game = Path.GetFullPath(txtGame.Text.Trim());
        string clientDir = Path.GetDirectoryName(game)!;

        var macs = LocalMacs();
        if (macs.Count == 0) { Status("無法取得本機網卡 MAC，無法登入。", true); return; }

        Status("正在連線…");
        bool loggedIn = false; string lastErr = "", careerKey = "";
        foreach (var mac in macs)
        {
            var (st, j, _) = await PostAuthAsync("/auth/login", new Dictionary<string, object> { ["account"] = account, ["password"] = password, ["mac"] = mac });
            if (st == 200 && IsOk(j)) { loggedIn = true; careerKey = CareerKey(j); continue; }
            lastErr = ServerError(st, j);
            if (st == 401 || st == 400 || st == 409) break;
        }
        if (!loggedIn) { Status("登入失敗" + lastErr, true); return; }
        SaveSettings();

        Status("登入成功，正在啟動遊戲…");
        await Task.Run(() => ClientCleaner.Clean(clientDir));
        await Task.Run(() => CareerCaptions.Start(clientDir, ServerAddress));
        try
        {
            var p = Process.Start(BuildStartInfo(game, clientDir, Endpoint.Host, Endpoint.ChannelPort, account));
            if (p == null) { Status("啟動 DNF.exe 失敗。", true); return; }
            CareerCaptions.Register(p, careerKey);
            Status($"已啟動遊戲（{account}）。");
            // 遊戲起來後載入客戶端 DnfDebug 內的插件（輸入法修復等），失敗不影響遊戲。
            string pluginClientDir = clientDir, pluginGame = game;
            _ = Task.Run(() => PluginLoader.LoadAll(p, pluginClientDir, pluginGame,
                msg => { try { BeginInvoke(() => Status(msg)); } catch { } }));
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 740)
        {
            Status("遊戲需要系統管理員權限：請對 DNF100-Launcher.exe 按右鍵，選「以系統管理員身分執行」。", true);
        }
        catch
        {
            Status("啟動 DNF.exe 失敗，請確認遊戲檔案是否完整。", true);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetPrivateProfileIntW", ExactSpelling = true)]
    private static extern uint ReadIniInt(string section, string key, int fallback, string path);

    // 與作者 DnfBridge 的 ClientLauncher.BuildStartInfo 完全相同的啟動方式：
    // 命令列 99?host?port?0?de509f65e9ccaae621cb7278fc2b8e6c?01?1?0?0?0?0?1?9n2b1c8r3w7y?0?0?19847
    // 工作目錄為客戶端目錄，並設定 DNF100_* 環境變數。
    internal static ProcessStartInfo BuildStartInfo(string game, string clientDir, string host, int port, string account)
    {
        string args = string.Format("99?{0}?{1}?0?de509f65e9ccaae621cb7278fc2b8e6c?01?1?0?0?0?0?1?9n2b1c8r3w7y?0?0?19847", host, port);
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
