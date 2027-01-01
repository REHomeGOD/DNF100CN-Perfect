#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Dnf100Launcher;

// 讓「協戰師」「藍拳使者」正常顯示名稱並能使用技能。
// 兩職業的畫面與戰鬥表現在 100Plugins\us100_careers.dll 內，它每隔不到一秒會從本機管道
// 詢問目前角色的狀態，4.5 秒得不到許可就停用。伺服器在遠端時沒有這條管道，由登入器代答：
//   建角畫面：回覆 status=careers，開放帝國騎士；DLL 是舊版或角色已在線時只顯示名稱。
//   進入遊戲後：拿登入時取得的查詢憑證向伺服器問這個帳號的角色狀態，原樣轉給 DLL。
// 憑證只能讀取自己帳號在線角色的職業狀態，不含密碼，也不能修改任何資料。
// 管道名稱寫在 100Plugins\us100_pipe.txt（DNF100-GM- 加 24 個大寫十六進位字元，無 BOM、無換行）。
// 封包格式：4 位元組小端長度 + UTF-8 JSON。其他操作一律回覆失敗。
// 登入器關閉後即停止回答，重新開啟登入器會自動接續仍在執行的遊戲。
internal static class CareerCaptions
{
    private const int MaxRequest = 65536;
    private const int MaxReply = 700;      // DLL 的接收緩衝為 768 位元組
    private const int Listeners = 8;
    private const string CareerReply = "{\"success\":true,\"data\":{\"status\":\"changed\",\"v\":1,\"captions\":3,\"knight5\":1},\"error\":null}";
    // 建角畫面：1.6 版 DLL 只在 status=careers 時讀取 knight5，「帝国骑士」按鈕才會出現。
    private const string CreationReply = "{\"success\":true,\"data\":{\"status\":\"careers\",\"v\":1,\"cid\":0,\"gunner5\":1,\"priest5\":1,\"knight5\":1,\"trial\":1,\"solo\":1},\"error\":null}";
    private const string BusyReply = "{\"success\":true,\"data\":{\"status\":\"busy\",\"v\":1},\"error\":null}";
    private const string OtherReply = "{\"success\":false,\"data\":null,\"error\":\"unsupported\"}";

    private sealed class Game
    {
        internal string Key = "";
        internal int Cid;            // 最近一次由伺服器確認的角色
        internal long Seen;          // 確認時間
        internal bool Told;
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<int, Game> Games = new();
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromMilliseconds(1500)
    }) { Timeout = TimeSpan.FromMilliseconds(1800) };

    private static CancellationTokenSource? running;
    private static string runningName = "";
    private static string address = "";
    private static int answered;
    private static int refused;
    private static long lastFailure = long.MinValue / 2;

    internal static string RecordFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DNF100-Launcher", "games");

    // us100_shortcuts.dll 一旦得知角色編號，就會在系統選單亮出「典藏內輔」「典藏AI」，並接管智能隊友，
    // 使伺服器的「ai on」失效。它的功能要靠單機工作台，連線遊玩用不到，所以改名停用（不刪檔）。
    // 想恢復時，把 us100_shortcuts.dll.off 改回原名即可，但下次由登入器啟動會再次停用。
    private static void DisableShortcuts(string clientDir, string plugins)
    {
        string file = Path.Combine(plugins, "us100_shortcuts.dll");
        try
        {
            if (!File.Exists(file)) return;
            File.Move(file, file + ".off", true);
            Log(clientDir, "已停用 us100_shortcuts.dll（改名為 us100_shortcuts.dll.off）");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log(clientDir, "無法停用 us100_shortcuts.dll，請先關閉所有遊戲再啟動：" + ex.Message);
        }
    }

    // 每次啟動遊戲前呼叫；失敗不影響遊戲，只是名稱仍會顯示「未定」、技能沒有效果。
    internal static void Start(string clientDir, string server)
    {
        try
        {
            string plugins = Path.Combine(clientDir, "100Plugins");
            DisableShortcuts(clientDir, plugins);
            if (!File.Exists(Path.Combine(plugins, "us100_careers.dll"))) return;
            string name = PipeName(clientDir);
            lock (Gate)
            {
                address = server;
                if (running == null || runningName != name)
                {
                    running?.Cancel();
                    running = new CancellationTokenSource();
                    runningName = name;
                    answered = 0;
                    var token = running.Token;
                    for (int i = 0; i < Listeners; i++) _ = Task.Run(() => ListenAsync(name, clientDir, token));
                }
            }
            WriteName(Path.Combine(plugins, "us100_pipe.txt"), name);
            Log(clientDir, "已準備職業狀態回覆");
        }
        catch (Exception ex) { Log(clientDir, "無法準備職業狀態回覆：" + ex.Message); }
    }

    // 遊戲啟動後記下它使用的憑證。多開時依程序編號分辨是哪個帳號。
    internal static void Register(Process game, string key)
    {
        if (!ValidKey(key)) return;
        try
        {
            lock (Gate) Games[game.Id] = new Game { Key = key };
            Directory.CreateDirectory(RecordFolder);
            foreach (string old in Directory.GetFiles(RecordFolder, "*.txt"))
                if (!Alive(old, out _)) File.Delete(old);
            File.WriteAllText(RecordPath(game), key);
        }
        catch { }
    }

    // 登入器重新開啟時接續仍在執行的遊戲。
    internal static void Resume(string clientDir, string server)
    {
        try
        {
            if (Directory.Exists(RecordFolder) && Directory.GetFiles(RecordFolder, "*.txt").Any(f => Alive(f, out _)))
                Start(clientDir, server);
        }
        catch { }
    }

    // 是否有正在使用這兩個職業的遊戲，關閉登入器前提醒用。
    internal static bool InUse()
    {
        lock (Gate)
            return Games.Any(g => g.Value.Told && Environment.TickCount64 - g.Value.Seen < 15000);
    }

    private static string RecordPath(Process p) =>
        Path.Combine(RecordFolder, p.Id + "-" + p.StartTime.ToUniversalTime().Ticks + ".txt");

    private static bool Alive(string file, out int id)
    {
        id = 0;
        string[] part = Path.GetFileNameWithoutExtension(file).Split('-');
        if (part.Length != 2 || !int.TryParse(part[0], out id) || !long.TryParse(part[1], out long started)) return false;
        try
        {
            using var p = Process.GetProcessById(id);
            return !p.HasExited && p.StartTime.ToUniversalTime().Ticks == started;
        }
        catch { return false; }
    }

    private static bool ValidKey(string key) => key.Length == 32 && key.All(Uri.IsHexDigit);

    private static Game? Find(int pid)
    {
        lock (Gate)
        {
            if (pid > 0 && Games.TryGetValue(pid, out var known)) return known;
            try
            {
                if (pid > 0 && Directory.Exists(RecordFolder))
                    foreach (string file in Directory.GetFiles(RecordFolder, pid + "-*.txt"))
                        if (Alive(file, out _) && File.ReadAllText(file).Trim() is var key && ValidKey(key))
                            return Games[pid] = new Game { Key = key };
            }
            catch { }
            // 認不出程序時，只有一個帳號才可直接沿用，否則寧可不回答，以免用到別的角色。
            return Games.Values.Select(g => g.Key).Distinct().Count() == 1 ? Games.Values.First() : null;
        }
    }

    // 同一個客戶端資料夾固定同名，多開或開兩個登入器時可以共同回答。
    internal static string PipeName(string clientDir)
    {
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(clientDir)).ToUpperInvariant();
        return "DNF100-GM-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("launcher|" + path)))[..24];
    }

    private static void WriteName(string file, string name)
    {
        byte[] data = Encoding.ASCII.GetBytes(name);
        if (File.Exists(file) && File.ReadAllBytes(file).AsSpan().SequenceEqual(data)) return;
        string temp = file + ".tmp";
        File.WriteAllBytes(temp, data);
        File.Move(temp, file, true);
    }

    private static async Task ListenAsync(string name, string clientDir, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
                limit.CancelAfter(TimeSpan.FromSeconds(4));
                await AnswerAsync(pipe, clientDir, limit.Token);
            }
            catch (OperationCanceledException) { }
            catch
            {
                try { await Task.Delay(500, stop); } catch { }
            }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint pid);

    private static int ClientProcess(NamedPipeServerStream pipe)
    {
        try { return OperatingSystem.IsWindows() && GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out uint pid) ? (int)pid : 0; }
        catch { return 0; }
    }

    private static async Task AnswerAsync(NamedPipeServerStream pipe, string clientDir, CancellationToken limit)
    {
        var head = new byte[4];
        await pipe.ReadExactlyAsync(head, limit);
        int length = BinaryPrimitives.ReadInt32LittleEndian(head);
        if (length <= 0 || length > MaxRequest) return;
        var body = new byte[length];
        await pipe.ReadExactlyAsync(body, limit);

        var (operation, cid) = Request(body);
        string text = operation switch
        {
            "career-state" when cid == 0 => await CreationAsync(Find(ClientProcess(pipe)), clientDir, limit),
            "career-state" => await StateAsync(Find(ClientProcess(pipe)), cid, clientDir, limit),
            "client-current" => await CurrentAsync(Find(ClientProcess(pipe)), clientDir, limit),
            _ => OtherReply
        };
        byte[] reply = Encoding.UTF8.GetBytes(text);
        var frame = new byte[4 + reply.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, reply.Length);
        reply.CopyTo(frame, 4);
        await pipe.WriteAsync(frame, limit);
        if (operation == "career-state" && Interlocked.Exchange(ref answered, 1) == 0) Log(clientDir, "已回覆職業狀態查詢");
        // 等對方讀完並關閉，再釋放管道。
        try { await pipe.ReadAsync(head.AsMemory(0, 1), limit); } catch (IOException) { }
    }

    // 還在選角或建角時開放帝國騎士；角色已在線、查不到帳號或 DLL 是舊版時，維持只顯示名稱。
    private static async Task<string> CreationAsync(Game? game, string clientDir, CancellationToken limit)
    {
        if (game == null || !KnightDll(clientDir)) return CareerReply;
        var (reached, data) = await AskAsync(game.Key, "client-current", 0, clientDir, limit);
        if (!reached || data is not { } d || !d.TryGetProperty("cid", out var c) || !c.TryGetInt32(out int cid) || cid != 0) return CareerReply;
        if (Interlocked.Exchange(ref creation, 1) == 0) Log(clientDir, "建角畫面已開放帝國騎士");
        return CreationReply;
    }

    private static int creation;
    private static string knightFile = "";
    private static bool knightDll;

    private static bool KnightDll(string clientDir)
    {
        try
        {
            string file = Path.Combine(clientDir, "100Plugins", "us100_careers.dll");
            string stamp = file + "|" + File.GetLastWriteTimeUtc(file).Ticks;
            lock (Gate)
            {
                if (knightFile != stamp)
                {
                    knightDll = File.ReadAllBytes(file).AsSpan().IndexOf(Encoding.ASCII.GetBytes("\"knight5\":")) >= 0;
                    knightFile = stamp;
                }
                return knightDll;
            }
        }
        catch { return false; }
    }

    private static string Current(int cid) => "{\"success\":true,\"data\":{\"cid\":" + cid + "},\"error\":null}";

    private static async Task<string> CurrentAsync(Game? game, string clientDir, CancellationToken limit)
    {
        if (game == null) return Current(0);
        var (reached, data) = await AskAsync(game.Key, "client-current", 0, clientDir, limit);
        // 網路短暫中斷時沿用剛才的角色，不要讓 DLL 誤以為已回到建角畫面。
        if (!reached) return Current(Environment.TickCount64 - game.Seen < 10000 ? game.Cid : 0);
        int cid = data is { } d && d.TryGetProperty("cid", out var c) && c.TryGetInt32(out int n) && n > 0 ? n : 0;
        game.Cid = cid;
        game.Seen = Environment.TickCount64;
        return Current(cid);
    }

    private static async Task<string> StateAsync(Game? game, int cid, string clientDir, CancellationToken limit)
    {
        if (game == null) return CareerReply;
        var (reached, data) = await AskAsync(game.Key, "career-state", cid, clientDir, limit);
        // busy 表示稍後再問；超過 4.5 秒 DLL 會自行停用。
        if (!reached) return BusyReply;
        if (data is not { } d) return CareerReply;
        string reply = "{\"success\":true,\"data\":" + d.GetRawText() + ",\"error\":null}";
        if (reply.Length > MaxReply) return CareerReply;
        bool active = d.TryGetProperty("selection", out var s) && s.TryGetInt64(out long serial) && serial > 0;
        if (active && !game.Told) Log(clientDir, "協戰師／藍拳使者技能支援已啟用");
        if (active) game.Told = true;
        return reply;
    }

    // Reached=false 代表連不上伺服器；Reached=true 但沒有資料代表伺服器不接受這次查詢。
    private static async Task<(bool Reached, JsonElement? Data)> AskAsync(string key, string ask, int cid, string clientDir, CancellationToken limit)
    {
        string server;
        lock (Gate) server = address;
        try
        {
            // 欄位名稱必須用字串寫明：專屬版會混淆程式，匿名型別的屬性名稱會被改掉。
            using var content = new StringContent(JsonSerializer.Serialize(
                new Dictionary<string, object> { ["key"] = key, ["ask"] = ask, ["cid"] = cid }), Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(server + "/auth/career", content, limit);
            if ((int)resp.StatusCode >= 500) return (false, null);
            if (!resp.IsSuccessStatusCode && Interlocked.Exchange(ref refused, 1) == 0)
                Log(clientDir, "伺服器不接受職業狀態查詢（" + (int)resp.StatusCode + "），請重新按「啟動遊戲」登入");
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(limit));
            return resp.IsSuccessStatusCode && doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
                ? (true, data.Clone()) : (true, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or JsonException)
        {
            long now = Environment.TickCount64;
            if (now - Interlocked.Read(ref lastFailure) > 60000)
            {
                Interlocked.Exchange(ref lastFailure, now);
                Log(clientDir, "暫時查不到職業狀態（" + ex.GetType().Name + "）");
            }
            return (false, null);
        }
    }

    private static (string Operation, int Cid) Request(byte[] body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("operation", out var op) || op.ValueKind != JsonValueKind.String)
                return ("", 0);
            int cid = 0;
            if (root.TryGetProperty("payload", out var payload) && payload.ValueKind == JsonValueKind.Object &&
                payload.TryGetProperty("cid", out var c) && (c.ValueKind != JsonValueKind.Number || !c.TryGetInt32(out cid) || cid < 0))
                return ("", 0);
            return (op.GetString() ?? "", cid);
        }
        catch (JsonException) { return ("", 0); }
    }

    // 只記狀態變化，不記帳號、憑證或伺服器位址。
    private static void Log(string clientDir, string text)
    {
        try
        {
            string folder = Path.Combine(clientDir, "DnfDebug");
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "launcher-career.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {text}\r\n", Encoding.UTF8);
        }
        catch { }
    }
}
