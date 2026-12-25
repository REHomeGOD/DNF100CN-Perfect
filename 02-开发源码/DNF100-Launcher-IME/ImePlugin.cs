using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Dnf100Launcher;

// 輸入法修復插件載入（移植自 Gitee nnlt/dof100service PR !32 的
// DebugPlugin，只保留 DnfIme 一項）：對遊戲主窗口線程掛一次
// WH_GETMESSAGE 線程鉤子，由遊戲自己的消息線程裝入 DLL，隨後立即
// 取消鉤子。不創建遠程線程，不寫遊戲內存。DLL 優先用客戶端目錄
// DnfDebug\DnfIme.dll；不存在時用登入器旁 DnfDebug\DnfIme.dll，
// 並盡量複製一份到客戶端目錄。DLL 不存在或載入失敗不影響遊戲。
internal static class ImePlugin
{
    private const string HookExport = "DnfDebugGetMsgHook";
    private const int WhGetMessage = 3;

    internal static void TryLoad(string? clientDir, string? gameExe, Action<string> log)
    {
        // clientDir 未知時直接用登入器旁的 DLL，不放棄載入。
        string dll = string.IsNullOrEmpty(clientDir)
            ? Path.Combine(AppContext.BaseDirectory, "DnfDebug", "DnfIme.dll")
            : Path.Combine(clientDir, "DnfDebug", "DnfIme.dll");
        if (!File.Exists(dll))
        {
            string bundled = Path.Combine(AppContext.BaseDirectory, "DnfDebug", "DnfIme.dll");
            if (!File.Exists(bundled))
                bundled = Path.Combine(AppContext.BaseDirectory, "DnfIme.dll");
            if (!File.Exists(bundled)) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dll)!);
                File.Copy(bundled, dll, overwrite: true);
            }
            catch { dll = bundled; } // 複製失敗就直接從登入器旁載入。
        }
        try { Load(dll, gameExe, log); }
        catch (Exception error) { log("輸入法插件載入失敗（不影響遊戲）：" + error.Message); }
    }

    private static void Load(string dll, string? gameExe, Action<string> log)
    {
        // 遊戲由登入器直接啟動，但可能再拉起子進程；等主窗口出現後
        // 取最新啟動、且映像路徑與所選 DNF.exe 一致的 DNF 進程。
        Process? game = null;
        var clock = Stopwatch.StartNew();
        int lastReport = -1;
        while (clock.Elapsed < TimeSpan.FromSeconds(45) && game == null)
        {
            foreach (var p in Process.GetProcessesByName("DNF"))
            {
                try
                {
                    p.Refresh();
                    if (p.MainWindowHandle == IntPtr.Zero) continue;
                    if (!string.IsNullOrEmpty(gameExe))
                    {
                        string? image = null;
                        try { image = p.MainModule?.FileName; } catch { }
                        if (image != null &&
                            !string.Equals(Path.GetFullPath(image), Path.GetFullPath(gameExe),
                                           StringComparison.OrdinalIgnoreCase))
                            continue;
                    }
                    if (game == null || p.StartTime > game.StartTime)
                        game = p;
                }
                catch { }
            }
            if (game == null)
            {
                int sec = (int)clock.Elapsed.TotalSeconds;
                if (sec >= 5 && sec / 5 != lastReport)
                {
                    lastReport = sec / 5;
                    log($"等待遊戲窗口載入輸入法插件…（{sec} 秒）");
                }
                Thread.Sleep(300);
            }
        }
        if (game == null) { log("輸入法插件：45 秒內未找到遊戲主窗口，跳過載入（遊戲若已起來可重開登入器再試）。"); return; }
        int pid = game.Id;
        IntPtr window = game.MainWindowHandle;
        uint thread = GetWindowThreadProcessId(window, out uint owner);
        if (thread == 0 || owner != (uint)pid) { log("輸入法插件：遊戲主窗口線程無效，跳過載入。"); return; }

        string ready = Path.Combine(Path.GetDirectoryName(dll)!, $"dnfime-{pid}.log");
        // 本進程裝入只為取得鉤子過程地址；DllMain 發現宿主不是
        // DNF.exe 時什麼也不做。
        IntPtr module = LoadLibraryW(dll);
        if (module == IntPtr.Zero)
            throw new InvalidOperationException($"LoadLibrary Win32={Marshal.GetLastWin32Error()}");
        IntPtr hook = IntPtr.Zero;
        try
        {
            IntPtr proc = GetProcAddress(module, HookExport);
            if (proc == IntPtr.Zero)
                throw new InvalidOperationException("DLL 缺少導出 " + HookExport);
            hook = SetWindowsHookExW(WhGetMessage, proc, module, thread);
            if (hook == IntPtr.Zero)
                throw new InvalidOperationException($"SetWindowsHookEx Win32={Marshal.GetLastWin32Error()}");
            clock.Restart();
            while (clock.Elapsed < TimeSpan.FromSeconds(10) && !File.Exists(ready))
            {
                PostMessageW(window, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero);
                Thread.Sleep(100);
            }
            log(File.Exists(ready)
                ? $"輸入法插件已載入（PID {pid}），繁體輸入法應可正常打字。"
                : "輸入法插件 10 秒內未確認載入，可重啟遊戲再試。");
        }
        finally
        {
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            FreeLibrary(module);
        }
    }

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookExW(int id, IntPtr proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr window, uint message, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr LoadLibraryW(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("kernel32.dll")] private static extern bool FreeLibrary(IntPtr module);
}
