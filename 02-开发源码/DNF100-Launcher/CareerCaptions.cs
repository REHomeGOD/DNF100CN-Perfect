#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Dnf100Launcher;

// 補上建角畫面「協戰師」「藍拳使者」的職業名稱與各階段覺醒名（否則顯示「未定」）。
// 名稱在 100Plugins\us100_careers.dll 內，但它要先從本機管道得到許可才會顯示；
// 伺服器在遠端時沒有這條管道，所以由登入器在本機回答。
//   管道名稱寫在 100Plugins\us100_pipe.txt（DNF100-GM- 加 24 個大寫十六進位字元，無 BOM、無換行）。
//   封包格式：4 位元組小端長度 + UTF-8 JSON。
// 固定回覆 status=changed、captions=3：只允許顯示名稱，不啟用試玩或戰鬥功能。
// 其他操作一律回覆失敗，不含任何帳號或伺服器資料。登入器關閉後即停止回答。
internal static class CareerCaptions
{
    private const int MaxRequest = 65536;
    private const int Listeners = 3;
    private const string CareerReply = "{\"success\":true,\"data\":{\"status\":\"changed\",\"v\":1,\"captions\":3},\"error\":null}";
    private const string CurrentReply = "{\"success\":true,\"data\":{\"cid\":0},\"error\":null}";
    private const string OtherReply = "{\"success\":false,\"data\":null,\"error\":\"unsupported\"}";
    private static readonly object Gate = new();
    private static CancellationTokenSource? running;
    private static string runningName = "";
    private static int answered;

    // 每次啟動遊戲前呼叫；失敗不影響遊戲，只是名稱仍會顯示「未定」。
    internal static void Start(string clientDir)
    {
        try
        {
            string plugins = Path.Combine(clientDir, "100Plugins");
            if (!File.Exists(Path.Combine(plugins, "us100_careers.dll"))) return;
            string name = PipeName(clientDir);
            lock (Gate)
            {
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
            Log(clientDir, "已準備職業名稱回覆");
        }
        catch (Exception ex) { Log(clientDir, "無法準備職業名稱回覆：" + ex.Message); }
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
                limit.CancelAfter(TimeSpan.FromSeconds(3));
                await AnswerAsync(pipe, clientDir, limit.Token);
            }
            catch (OperationCanceledException) { }
            catch
            {
                try { await Task.Delay(500, stop); } catch { }
            }
        }
    }

    private static async Task AnswerAsync(Stream pipe, string clientDir, CancellationToken limit)
    {
        var head = new byte[4];
        await pipe.ReadExactlyAsync(head, limit);
        int length = BinaryPrimitives.ReadInt32LittleEndian(head);
        if (length <= 0 || length > MaxRequest) return;
        var body = new byte[length];
        await pipe.ReadExactlyAsync(body, limit);

        string operation = Operation(body);
        byte[] reply = Encoding.UTF8.GetBytes(operation switch
        {
            "career-state" => CareerReply,
            "client-current" => CurrentReply,
            _ => OtherReply
        });
        var frame = new byte[4 + reply.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, reply.Length);
        reply.CopyTo(frame, 4);
        await pipe.WriteAsync(frame, limit);
        if (operation == "career-state" && Interlocked.Exchange(ref answered, 1) == 0) Log(clientDir, "已回覆職業名稱查詢");
        // 等對方讀完並關閉，再釋放管道。
        try { await pipe.ReadAsync(head.AsMemory(0, 1), limit); } catch (IOException) { }
    }

    private static string Operation(byte[] body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("operation", out var op)
                && op.ValueKind == JsonValueKind.String ? op.GetString() ?? "" : "";
        }
        catch (JsonException) { return ""; }
    }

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
