using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Dnf100Launcher;

// 整理客戶端每次執行留下的檔案，只保留最近一次：
//   DnfDebug\、100Plugins\ 該層的 .log，以及整個 runtime\，
//   移到 launcher-last-log\（每次先清空再放入，所以不會累積），供閃退時查原因。
// 執行時機：登入器開啟時，以及按下「啟動遊戲」、遊戲啟動之前。
// 沒有新的日誌時保留原本那一份；遊戲仍在執行（多開）時完全不動。
// 移動或刪除失敗一律忽略，不影響啟動。
internal static class ClientCleaner
{
    internal const string KeepFolder = "launcher-last-log";
    private static readonly string[] LogFolders = { "DnfDebug", "100Plugins" };

    internal static void Clean(string? clientDir) => Clean(clientDir, GameRunning());

    internal static void Clean(string? clientDir, bool gameRunning)
    {
        try
        {
            // 必須是真正的客戶端資料夾，避免設定錯誤時動到別的 runtime。
            if (gameRunning || string.IsNullOrWhiteSpace(clientDir) || !File.Exists(Path.Combine(clientDir, "DNF.exe"))) return;
            var logs = LogFolders.SelectMany(name => Logs(clientDir, name)).ToList();
            var runtime = new DirectoryInfo(Path.Combine(clientDir, "runtime"));
            bool hasRuntime = runtime.Exists && ((runtime.Attributes & FileAttributes.ReparsePoint) != 0
                || runtime.EnumerateFiles("*", SearchOption.AllDirectories).Any());
            if (logs.Count == 0 && !hasRuntime)
            {
                // 只剩空的 Logs、State 等資料夾：直接移除，不影響已保留的那一份。
                DeleteTree(runtime);
                return;
            }

            string keep = Path.Combine(clientDir, KeepFolder);
            DeleteTree(new DirectoryInfo(keep));
            foreach (var (name, file) in logs) MoveFile(file, Path.Combine(keep, name));
            if (runtime.Exists) MoveTree(runtime, Path.Combine(keep, "runtime"));
        }
        catch { }
    }

    private static List<(string Name, string File)> Logs(string clientDir, string name)
    {
        try
        {
            string folder = Path.Combine(clientDir, name);
            if (!Directory.Exists(folder)) return new();
            return Directory.GetFiles(folder)
                .Where(f => Path.GetExtension(f).Equals(".log", StringComparison.OrdinalIgnoreCase))
                .Select(f => (name, f)).ToList();
        }
        catch { return new(); }
    }

    // 逐檔移動：單一檔案被占用時，其餘檔案仍會處理。連結只移除連結本身，不進入目標。
    private static void MoveTree(DirectoryInfo dir, string target)
    {
        try
        {
            if ((dir.Attributes & FileAttributes.ReparsePoint) == 0)
            {
                foreach (var file in dir.GetFiles()) MoveFile(file.FullName, target);
                foreach (var sub in dir.GetDirectories()) MoveTree(sub, Path.Combine(target, sub.Name));
            }
            dir.Attributes &= ~FileAttributes.ReadOnly;
            dir.Delete(false);
        }
        catch { }
    }

    private static void MoveFile(string path, string targetFolder)
    {
        try
        {
            Directory.CreateDirectory(targetFolder);
            File.Move(path, Path.Combine(targetFolder, Path.GetFileName(path)), true);
        }
        catch { }
    }

    private static void DeleteTree(DirectoryInfo dir)
    {
        try
        {
            if (!dir.Exists) return;
            if ((dir.Attributes & FileAttributes.ReparsePoint) == 0)
            {
                foreach (var file in dir.GetFiles())
                {
                    try { file.IsReadOnly = false; file.Delete(); } catch { }
                }
                foreach (var sub in dir.GetDirectories()) DeleteTree(sub);
            }
            dir.Attributes &= ~FileAttributes.ReadOnly;
            dir.Delete(false);
        }
        catch { }
    }

    // 無法判斷時當作仍在執行，寧可不動。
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
