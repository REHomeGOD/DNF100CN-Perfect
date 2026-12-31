using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Dnf100Launcher;

// 客戶端插件載入（機制同 Gitee nnlt/dof100service 的 DebugPlugin）：
// 遊戲主窗口出現後，對其窗口線程掛一次 WH_GETMESSAGE 線程鉤子，
// 由遊戲自己的消息線程裝入 DLL，隨後取消鉤子。不創建遠程線程，不寫遊戲內存。
// 內嵌的 DnfIme.dll 會在缺少時釋放／更新到客戶端 DnfDebug\。
// 每個插件的每一步都寫入 DnfDebug\launcher-plugin.log，並各自回報狀態。
internal static class PluginLoader
{
    private const string HookExport = "DnfDebugGetMsgHook";
    private const int WhGetMessage = 3;
    private const string Folder = "DnfDebug";
    private static readonly object FileLock = new();

    internal static void LoadAll(Process started, string clientDir, string gameExe, Action<string> log)
    {
        string target = Path.Combine(clientDir, Folder);
        try { Directory.CreateDirectory(target); } catch { }
        void Diag(string line)
        {
            lock (FileLock)
            {
                try
                {
                    File.AppendAllText(Path.Combine(target, "launcher-plugin.log"),
                        $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}\r\n", Encoding.UTF8);
                }
                catch { }
            }
        }

        var summary = new List<string>();
        bool imeOk = false;
        try
        {
            Diag($"=== 開始載入插件 clientDir={clientDir} game={gameExe} startedPid={SafePid(started)} IsAdmin={IsAdmin()}");
            var dlls = Prepare(clientDir, target, Diag);
            Diag("待載入 DLL：" + (dlls.Count == 0 ? "（無）" : string.Join(", ", dlls)));
            if (!dlls.Any(d => Path.GetFileName(d).Equals("DnfIme.dll", StringComparison.OrdinalIgnoreCase)))
            {
                summary.Add("輸入法插件 DnfIme.dll 不存在");
                Diag("DnfIme.dll 不存在，無法載入輸入法插件。");
            }
            if (dlls.Count == 0)
            {
                log(string.Join("；", summary));
                return;
            }
            var found = WaitForGameWindow(started, gameExe, log, Diag);
            if (found == null)
            {
                Diag("90 秒內未找到可處理訊息的遊戲主窗口，跳過載入。");
                log("插件：90 秒內未找到可處理訊息的遊戲主窗口，跳過載入。");
                return;
            }
            var game = found.Value;
            Diag($"遊戲主窗口 PID {game.pid} hwnd=0x{game.window:X}");
            foreach (var dll in dlls)
            {
                string name = Path.GetFileNameWithoutExtension(dll);
                string status;
                try { status = Load(game.pid, game.window, dll, name, Diag); }
                catch (Exception error)
                {
                    status = "載入失敗：" + error.Message;
                    Diag($"插件 {name} 例外：{error}");
                }
                Diag($"插件 {name} 結果：{status}");
                summary.Add($"{name}：{status}");
                if (name.Equals("DnfIme", StringComparison.OrdinalIgnoreCase) && status.StartsWith("已安裝")) imeOk = true;
            }
        }
        catch (Exception error)
        {
            Diag("插件載入例外：" + error);
            summary.Add("插件載入失敗：" + error.Message);
        }
        string text = string.Join("；", summary);
        try { log(text); } catch { }
        Diag("狀態列：" + text + (imeOk ? "" : "（輸入法插件未確認安裝）"));
    }

    private static int SafePid(Process p) { try { return p.Id; } catch { return -1; } }

    // 登入器啟動時：整理登入器所在資料夾與上次使用的遊戲資料夾，只保留最近一次日誌。
    internal static void ClearOldLogsAtStartup()
    {
        ClientCleaner.Clean(Program.ExeDir);
        try
        {
            string settings = Path.Combine(Program.ExeDir, "launcher-settings.json");
            if (!File.Exists(settings)) return;
            var s = Settings.Load(File.ReadAllText(settings));
            if (s == null || string.IsNullOrWhiteSpace(s.GamePath)) return;
            ClientCleaner.Clean(Path.GetDirectoryName(Path.GetFullPath(s.GamePath.Trim())));
        }
        catch { }
    }

    private static List<string> Prepare(string clientDir, string target, Action<string> diag)
    {
        // 1. 內嵌插件：客戶端沒有、或與內嵌版本不同時寫入。
        foreach (var file in new[] { "DnfIme.dll", "DnfRapid.dll", "DnfNoWeb.dll", "DnfVending.dll", "DnfAntonRaid.dll", "RapidInputHelper.exe" })
        {
            try
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(file);
                if (stream == null) { diag($"登入器內沒有內嵌 {file}。"); continue; }
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                byte[] embedded = ms.ToArray();
                string dst = Path.Combine(target, file);
                bool same = File.Exists(dst) && File.ReadAllBytes(dst).AsSpan().SequenceEqual(embedded);
                if (!same)
                {
                    Directory.CreateDirectory(target);
                    File.WriteAllBytes(dst, embedded);
                    diag($"已從登入器釋放 {file} 到 {dst}（{embedded.Length} 位元組）。");
                }
                else diag($"客戶端已有相同的 {file}：{dst}");
            }
            catch (Exception e) { diag($"釋放內嵌 {file} 失敗：{e.Message}"); }
        }

        // 2. 登入器旁 DnfDebug\ 內其他檔案，複製到客戶端。
        string bundled = Path.Combine(Program.ExeDir, Folder);
        if (Directory.Exists(bundled) &&
            !string.Equals(Path.GetFullPath(bundled).TrimEnd('\\'), Path.GetFullPath(target).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            foreach (var src in Directory.GetFiles(bundled))
            {
                if (new[] { "DnfIme.dll", "DnfRapid.dll", "DnfNoWeb.dll", "DnfVending.dll", "DnfAntonRaid.dll", "RapidInputHelper.exe" }.Contains(Path.GetFileName(src), StringComparer.OrdinalIgnoreCase)) continue;
                if (Path.GetExtension(src).Equals(".log", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    string dst = Path.Combine(target, Path.GetFileName(src));
                    if (!File.Exists(dst) || new FileInfo(dst).Length != new FileInfo(src).Length ||
                        File.GetLastWriteTimeUtc(dst) < File.GetLastWriteTimeUtc(src))
                    {
                        File.Copy(src, dst, overwrite: true);
                        diag($"已複製 {src} -> {dst}");
                    }
                }
                catch (Exception e) { diag($"複製 {src} 失敗：{e.Message}"); }
            }
        }
        if (!Directory.Exists(target)) return new List<string>();
        return Directory.GetFiles(target, "*.dll")
            .OrderBy(p => Path.GetFileName(p).Equals("DnfIme.dll", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static (int pid, IntPtr window)? WaitForGameWindow(Process started, string gameExe, Action<string> log, Action<string> diag)
    {
        var clock = Stopwatch.StartNew();
        int lastReport = -1;
        while (clock.Elapsed < TimeSpan.FromSeconds(90))
        {
            var candidates = new List<Process>();
            try { started.Refresh(); if (!started.HasExited) candidates.Add(started); } catch { }
            try { candidates.AddRange(Process.GetProcessesByName("DNF")); } catch { }
            Process? best = null;
            foreach (var p in candidates)
            {
                try
                {
                    p.Refresh();
                    if (p.MainWindowHandle == IntPtr.Zero) continue;
                    if (p.Id != started.Id && !string.IsNullOrEmpty(gameExe))
                    {
                        string? image = null;
                        try { image = p.MainModule?.FileName; } catch { }
                        if (image != null &&
                            !string.Equals(Path.GetFullPath(image), Path.GetFullPath(gameExe), StringComparison.OrdinalIgnoreCase))
                            continue;
                    }
                    if (best == null || p.StartTime > best.StartTime) best = p;
                }
                catch { }
            }
            if (best != null)
            {
                IntPtr hwnd = best.MainWindowHandle;
                bool visible = IsWindowVisible(hwnd);
                bool responds = Responds(hwnd, out uint respErr);
                if (!visible || !responds)
                {
                    int s2 = (int)clock.Elapsed.TotalSeconds;
                    if (s2 != lastReport)
                    {
                        lastReport = s2;
                        diag($"遊戲窗口 PID {best.Id} hwnd=0x{hwnd:X} visible={visible} responds={responds} err={respErr}，等待窗口開始處理訊息…（{s2} 秒）");
                    }
                    Thread.Sleep(500);
                    continue;
                }
                string image = "?";
                try { image = best.MainModule?.FileName ?? "?"; } catch { }
                diag($"選中遊戲窗口 PID {best.Id} hwnd=0x{hwnd:X} image={image} title={SafeTitle(best)} visible={visible} responds={responds} 經過 {(int)clock.Elapsed.TotalMilliseconds} ms");
                return (best.Id, hwnd);
            }
            int sec = (int)clock.Elapsed.TotalSeconds;
            if (sec >= 5 && sec / 5 != lastReport)
            {
                lastReport = sec / 5;
                log($"等待遊戲窗口載入插件…（{sec} 秒）");
            }
            Thread.Sleep(300);
        }
        return null;
    }

    private static string SafeTitle(Process p) { try { return p.MainWindowTitle; } catch { return "?"; } }

    private static string Load(int pid, IntPtr window, string dll, string name, Action<string> diag)
    {
        diag($"--- {name}: {dll} size={(File.Exists(dll) ? new FileInfo(dll).Length : -1)}");
        uint thread = GetWindowThreadProcessId(window, out uint owner);
        if (thread == 0 || owner != (uint)pid) return "遊戲主窗口線程無效，跳過";

        string ready = Path.Combine(Path.GetDirectoryName(dll)!, $"{name.ToLowerInvariant()}-{pid}.log");
        long beforeLen = File.Exists(ready) ? new FileInfo(ready).Length : -1;
        DateTime before = File.Exists(ready) ? File.GetLastWriteTimeUtc(ready) : DateTime.MinValue;

        IntPtr module = LoadLibraryW(dll);
        int err = Marshal.GetLastWin32Error();
        diag($"{name}: LoadLibrary={(module == IntPtr.Zero ? "失敗" : "0x" + module.ToString("X"))} GetLastError={err}");
        if (module == IntPtr.Zero) return $"LoadLibrary 失敗 Win32={err}";
        IntPtr hook = IntPtr.Zero;
        try
        {
            IntPtr proc = GetProcAddress(module, HookExport);
            diag($"{name}: GetProcAddress({HookExport})={(proc == IntPtr.Zero ? "失敗" : "0x" + proc.ToString("X"))}");
            if (proc == IntPtr.Zero) return "不是可載入的插件（缺少 " + HookExport + "）";
            hook = SetWindowsHookExW(WhGetMessage, proc, module, thread);
            err = Marshal.GetLastWin32Error();
            diag($"{name}: SetWindowsHookEx={(hook == IntPtr.Zero ? "失敗" : "0x" + hook.ToString("X"))} GetLastError={err} thread={thread}");
            if (hook == IntPtr.Zero) return $"SetWindowsHookEx 失敗 Win32={err}";
            diag($"{name}: hwnd=0x{window:X} visible={IsWindowVisible(window)} IsAdmin={IsAdmin()}");
            var clock = Stopwatch.StartNew();
            bool seen = false;
            int currentPid = pid;
            IntPtr currentWindow = window;
            uint currentThread = thread;
            int lastTick = -1;
            int posts = 0, postFails = 0;
            while (clock.Elapsed < TimeSpan.FromSeconds(90))
            {
                if (LogChanged(ready, beforeLen, before)) { seen = true; break; }
                // 窗口或線程換了（例如啟動初期的窗口被正式窗口取代）就重新掛鉤。
                var latest = FindWindow(currentPid);
                if (latest != IntPtr.Zero && latest != currentWindow)
                {
                    uint t2 = GetWindowThreadProcessId(latest, out uint owner2);
                    if (t2 != 0 && owner2 == (uint)currentPid)
                    {
                        diag($"{name}: 遊戲窗口改變 0x{currentWindow:X}/thread {currentThread} -> 0x{latest:X}/thread {t2}，重新掛鉤");
                        if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
                        currentWindow = latest; currentThread = t2;
                        hook = SetWindowsHookExW(WhGetMessage, proc, module, currentThread);
                        diag($"{name}: 重新 SetWindowsHookEx={(hook == IntPtr.Zero ? "失敗" : "0x" + hook.ToString("X"))} GetLastError={Marshal.GetLastWin32Error()}");
                    }
                }
                bool posted = PostMessageW(currentWindow, 0, IntPtr.Zero, IntPtr.Zero);
                int perr = posted ? 0 : Marshal.GetLastWin32Error();
                bool postedThread = PostThreadMessageW(currentThread, 0, IntPtr.Zero, IntPtr.Zero);
                posts++;
                if (!posted) postFails++;
                int sec = (int)clock.Elapsed.TotalSeconds;
                if (sec / 5 != lastTick)
                {
                    lastTick = sec / 5;
                    bool responds = Responds(currentWindow, out uint rerr);
                    diag($"{name}: {sec}s hwnd=0x{currentWindow:X} visible={IsWindowVisible(currentWindow)} responds={responds}/{rerr} PostMessage={posted}/{perr} PostThreadMessage={postedThread} posts={posts} fail={postFails}");
                }
                Thread.Sleep(200);
            }
            // 日誌由 DLL 的啟動線程寫入，稍等它寫完第一行。
            if (seen) Thread.Sleep(300);
            string content = ReadLog(ready);
            diag($"{name}: 等待日誌 {(seen ? "有更新" : "無更新")} {ready}\n{content}");
            if (!seen) return "90 秒內未確認載入（遊戲內沒有產生日誌）";
            if (name.Equals("DnfIme", StringComparison.OrdinalIgnoreCase))
            {
                if (content.Contains("installed hwnd=")) return "已安裝，輸入法修復生效";
                if (content.Contains("unsupported DNF.exe build")) return "已載入但不支援此 DNF.exe 版本，未生效";
                if (content.Contains("game window not found")) return "已載入但找不到遊戲輸入法窗口，未生效";
                // 安裝最多重試 120 秒，稍後再讀一次。
                for (int i = 0; i < 20 && !content.Contains("installed hwnd=") && !content.Contains("plugin idle"); i++)
                {
                    Thread.Sleep(250);
                    content = ReadLog(ready);
                }
                if (content.Contains("installed hwnd=")) return "已安裝，輸入法修復生效";
                if (content.Contains("unsupported DNF.exe build")) return "已載入但不支援此 DNF.exe 版本，未生效";
                return "已載入，尚未確認安裝（見 DnfDebug\\dnfime 日誌）";
            }
            if (name.Equals("DnfNoWeb", StringComparison.OrdinalIgnoreCase))
                return content.Contains("installed browser=1 browserEx=1 embedded=1")
                    ? "已安裝，官網頁面不再彈出" : "已載入，但部分網頁沒擋到（見 DnfDebug\\dnfnoweb 日誌）";
            if (name.Equals("DnfVending", StringComparison.OrdinalIgnoreCase))
                return content.Contains("installed vending=1")
                    ? "已安裝，寵物蛋與寵物寶珠售貨機可用" : "已載入但未生效，兩台寵物售貨機不能用（見 DnfDebug\\dnfvending 日誌）";
            if (name.Equals("DnfAntonRaid", StringComparison.OrdinalIgnoreCase))
                return content.Contains("installed anton=1")
                    ? "已安裝，安徒恩攻堅可單人開始" : "已載入但未生效，安徒恩攻堅單人時不能按開始（見 DnfDebug\\dnfantonraid 日誌）";
            return "已載入（PID " + pid + "）";
        }
        finally
        {
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            FreeLibrary(module);
        }
    }


    private static bool IsAdmin()
    {
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    private static bool Responds(IntPtr hwnd, out uint err)
    {
        IntPtr r = SendMessageTimeoutW(hwnd, 0, IntPtr.Zero, IntPtr.Zero, 0x0002 /* SMTO_ABORTIFHUNG */, 1000, out _);
        err = r == IntPtr.Zero ? (uint)Marshal.GetLastWin32Error() : 0;
        return r != IntPtr.Zero;
    }

    private static IntPtr FindWindow(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            p.Refresh();
            return p.MainWindowHandle;
        }
        catch { return IntPtr.Zero; }
    }

    private static bool LogChanged(string ready, long beforeLen, DateTime before)
    {
        try
        {
            if (!File.Exists(ready)) return false;
            var fi = new FileInfo(ready);
            fi.Refresh();
            return beforeLen < 0 || fi.Length != beforeLen || fi.LastWriteTimeUtc > before;
        }
        catch { return false; }
    }

    private static string ReadLog(string path)
    {
        try
        {
            if (!File.Exists(path)) return "(無日誌)";
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            string s = sr.ReadToEnd();
            return s.Length > 4000 ? s[^4000..] : s;
        }
        catch (Exception e) { return "(讀取日誌失敗：" + e.Message + ")"; }
    }

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookExW(int id, IntPtr proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr window, uint message, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr LoadLibraryW(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("kernel32.dll")] private static extern bool FreeLibrary(IntPtr module);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostThreadMessageW(uint thread, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
}
