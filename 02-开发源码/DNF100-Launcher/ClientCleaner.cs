using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Dnf100Launcher;

// 清理客戶端每次執行留下的檔案：
//   DnfDebug\、100Plugins\ ：只刪該層的 .log，其他檔案與子資料夾不動。
//   runtime\               ：整個資料夾連同內容刪除（遊戲下次執行會自動重建）。
// 執行時機：登入器開啟時，以及按下「啟動遊戲」、遊戲啟動之前。
// 遊戲仍在執行（多開）時保留 runtime 與使用中的日誌；刪除失敗一律忽略，不影響啟動。
internal static class ClientCleaner
{
    private static readonly string[] LogFolders = { "DnfDebug", "100Plugins" };

    internal static void Clean(string? clientDir) => Clean(clientDir, GameRunning());

    internal static void Clean(string? clientDir, bool gameRunning)
    {
        try
        {
            // 必須是真正的客戶端資料夾，避免設定錯誤時刪到別的 runtime。
            if (string.IsNullOrWhiteSpace(clientDir) || !File.Exists(Path.Combine(clientDir, "DNF.exe"))) return;
            foreach (var name in LogFolders) ClearLogs(Path.Combine(clientDir, name), gameRunning);
            if (!gameRunning) DeleteTree(new DirectoryInfo(Path.Combine(clientDir, "runtime")));
        }
        catch { }
    }

    internal static void ClearLogs(string folder, bool gameRunning)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var file in Directory.GetFiles(folder))
            {
                if (!Path.GetExtension(file).Equals(".log", StringComparison.OrdinalIgnoreCase)) continue;
                if (gameRunning && !BelongsToEndedProcess(file)) continue;
                DeleteFile(file);
            }
        }
        catch { }
    }

    // 逐檔刪除：單一檔案被占用時，其餘檔案仍會刪掉。連結只移除連結本身，不進入目標。
    private static void DeleteTree(DirectoryInfo dir)
    {
        try
        {
            if (!dir.Exists) return;
            if ((dir.Attributes & FileAttributes.ReparsePoint) == 0)
            {
                foreach (var file in dir.GetFiles()) DeleteFile(file.FullName);
                foreach (var sub in dir.GetDirectories()) DeleteTree(sub);
            }
            dir.Attributes &= ~FileAttributes.ReadOnly;
            dir.Delete(false);
        }
        catch { }
    }

    private static void DeleteFile(string path)
    {
        try
        {
            var attr = File.GetAttributes(path);
            if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
            File.Delete(path);
        }
        catch { }
    }

    // 日誌檔名為 <插件>-<pid>.log 且該程序已結束。
    private static bool BelongsToEndedProcess(string file)
    {
        string stem = Path.GetFileNameWithoutExtension(file);
        string digits = stem[(stem.LastIndexOf('-') + 1)..];
        if (digits.Length == stem.Length || digits.Length == 0 || !digits.All(char.IsAsciiDigit)) return false;
        if (!int.TryParse(digits, out int pid) || pid <= 0) return false;
        try { using var p = Process.GetProcessById(pid); return p.HasExited; }
        catch (ArgumentException) { return true; }
        catch { return false; }
    }

    // 無法判斷時當作仍在執行，寧可少刪。
    private static bool GameRunning()
    {
        try
        {
            var list = Process.GetProcessesByName("DNF");
            foreach (var p in list) p.Dispose();
            return list.Length > 0;
        }
        catch { return true; }
    }
}
