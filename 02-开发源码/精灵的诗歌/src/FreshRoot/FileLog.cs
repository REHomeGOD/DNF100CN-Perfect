using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;

namespace FreshRoot;

// 非同步緩衝日誌：逐包 op 日誌原本在封包路徑上同步 AppendAllText
// （開檔/寫/關）再 Console.WriteLine 進 journal，journal 或磁碟偶爾
// 卡頓就直接拖住接任/完成回包。現在 Write 只入列，背景執行緒批次
// 落檔；op 行不再重複進 journal（檔案保留完整記錄），其餘行照舊
// 同步到主控台。佇列滿時丟 op 行保重要行，絕不反壓封包路徑。
public sealed class FileLog
{
	// 副本日誌緩衝：逐封包 op 與一般 DIAG 先留在記憶體，
	// Boss 結算/回城/斷線/容量上限才整批入列落檔；錯誤行即時寫。
	// 環形上限以行數+字元數雙限，達上限 flush 後繼續緩衝，
	// 不丟行也不讓單場副本無上限吃記憶體。
	internal sealed class DungeonLogBuffer
	{
		internal readonly object Gate = new();
		internal readonly System.Collections.Generic.Queue<string> Lines = new();
		internal long Chars;
		internal bool Active = true;
		internal readonly int MaxLines;
		internal readonly long MaxChars;
		internal DungeonLogBuffer(int maxLines = 20000, long maxChars = 4 * 1024 * 1024)
		{ MaxLines = maxLines; MaxChars = maxChars; }
	}

	private readonly string _path;
	private readonly AsyncLocal<DungeonLogBuffer?> _dungeon = new();

	private readonly BlockingCollection<(string? Text, bool Console, ManualResetEventSlim? Done)> _queue =
		new BlockingCollection<(string?, bool, ManualResetEventSlim?)>(50000);

	public string Path => _path;

	public FileLog(string root)
	{
		string text = System.IO.Path.Combine(root, "log");
		Directory.CreateDirectory(text);
		_path = System.IO.Path.Combine(text, "server.log");
		// 啟動時輪替過大日誌，避免無上限增長拖慢 append 與磁碟。
		try
		{
			if (File.Exists(_path) && new FileInfo(_path).Length > 32 * 1024 * 1024)
				File.Move(_path, _path + ".1", overwrite: true);
		}
		catch
		{
		}
		var writer = new Thread(WriteLoop) { IsBackground = true, Name = "file-log" };
		writer.Start();
		AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush();
	}

	public void Write(string message)
	{
		string text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}";
		if (!IsImmediate(message) && TryBuffer(text)) return;
		EnqueueRaw(text, console: true);
	}

	private static bool IsImmediate(string message) =>
		message.Contains("error", StringComparison.OrdinalIgnoreCase) ||
		message.Contains("exception", StringComparison.OrdinalIgnoreCase) ||
		message.Contains(" FAIL", StringComparison.Ordinal) ||
		message.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
		message.Contains("session closed", StringComparison.OrdinalIgnoreCase) ||
		message.Contains("freshroot ready", StringComparison.Ordinal);

	private bool TryBuffer(string text)
	{
		var buffer = _dungeon.Value;
		if (buffer == null) return false;
		bool flush;
		lock (buffer.Gate)
		{
			if (!buffer.Active) return false;
			buffer.Lines.Enqueue(text);
			buffer.Chars += text.Length + 1;
			flush = buffer.Lines.Count >= buffer.MaxLines || buffer.Chars >= buffer.MaxChars;
		}
		if (flush) FlushDungeon(buffer, "cap");
		return true;
	}

	// 進入副本：建立/啟用該 session 的緩衝並綁到目前 async context。
	internal DungeonLogBuffer BeginDungeon(DungeonLogBuffer? existing)
	{
		var buffer = existing is { Active: true } ? existing : new DungeonLogBuffer();
		_dungeon.Value = buffer;
		return buffer;
	}

	internal void UseDungeon(DungeonLogBuffer? buffer) => _dungeon.Value = buffer;
	// 切房載入期 Phase=DungeonSelect 仍在副本內，緩衝不可 flush。
	internal static bool IsDungeonLogPhase(string phase) =>
		phase is "Dungeon" or "DungeonSelect";

	// 整批入列落檔；keep=true 時緩衝繼續（Boss 結算後仍在副本）。
	internal void FlushDungeon(DungeonLogBuffer? buffer, string reason, bool keep = true)
	{
		if (buffer == null) return;
		string[] lines;
		lock (buffer.Gate)
		{
			lines = buffer.Lines.ToArray();
			buffer.Lines.Clear();
			buffer.Chars = 0;
			if (!keep) buffer.Active = false;
		}
		if (lines.Length == 0) return;
		string marker = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} DIAG dungeon-log-flush reason={reason} lines={lines.Length}";
		EnqueueRaw(marker + "\n" + string.Join("\n", lines), console: false);
	}

	internal void EndDungeon(DungeonLogBuffer? buffer, string reason)
	{
		FlushDungeon(buffer, reason, keep: false);
		if (_dungeon.Value == buffer) _dungeon.Value = null;
	}

	private void EnqueueRaw(string text, bool console)
	{
		if (!_queue.TryAdd((text, console, null)) && console)
		{
			// 佇列被 op 行塞滿時，重要行直接寫主控台，至少 journal 有跡。
			try { Console.WriteLine(text); } catch { }
		}
	}

	private void Enqueue(string message, bool console)
	{
		string text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}";
		if (!console && TryBuffer(text)) return;
		EnqueueRaw(text, console);
	}

	private void WriteLoop()
	{
		StreamWriter stream = null;
		try
		{
			stream = new StreamWriter(
				new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.Read),
				System.Text.Encoding.UTF8) { AutoFlush = false };
			while (true)
			{
				if (!_queue.TryTake(out var item, 200))
				{
					stream.Flush();
					continue;
				}
				var done = new System.Collections.Generic.List<ManualResetEventSlim>();
				do
				{
					if (item.Text != null)
					{
						stream.WriteLine(item.Text);
						if (item.Console)
						{
							try { Console.WriteLine(item.Text); } catch { }
						}
					}
					if (item.Done != null) done.Add(item.Done);
				} while (_queue.TryTake(out item));
				stream.Flush();
				foreach (var e in done) e.Set();
			}
		}
		catch
		{
			// 日誌執行緒故障不能拖垮遊戲服；後續 Write 只入列/丟棄。
		}
		finally
		{
			try { stream?.Flush(); } catch { }
		}
	}

	// 等佇列排空且批次已落檔（關機/自測用），最多等約2秒。
	public void Flush()
	{
		using var done = new ManualResetEventSlim();
		if (_queue.TryAdd((null, false, done))) done.Wait(2000);
	}

    // 进入单机房间时一次追加整批通知。保留原来的逐包记录格式。
    internal void LogDungeonProfile(System.Collections.Generic.List<(ushort Op, int Size, string Tag, ushort Seq)> entries)
    {
        var lines = new System.Text.StringBuilder(Math.Min(entries.Count, 40) * 64);
        string time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        foreach (var row in entries)
        {
            if (lines.Length != 0) lines.Append('\n').Append(time).Append(' ');
            lines.Append($"op S2C game opcode={row.Op} body={row.Size} {row.Tag} seq={row.Seq}");
        }
        if (lines.Length != 0) Enqueue(lines.ToString(), console: false);
    }

	public void LogOp(string direction, string where, ushort opcode, int bodyLen, string detail = "")
	{
		Enqueue($"op {direction} {where} opcode={opcode} body={bodyLen} {detail}".TrimEnd(),
			console: false);
	}

	internal static string SelfTest()
	{
		string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dungeon-log-selftest-" + Guid.NewGuid().ToString("N"));
		var log = new FileLog(root);
		var buffer = new DungeonLogBuffer(maxLines: 3, maxChars: 1024 * 1024);
		log.UseDungeon(buffer);
		log.LogOp("C2S", "game", 39, 88, "buffered-op");
		log.Write("DIAG buffered-diag");
		log.Flush();
		string before = File.Exists(log.Path) ? File.ReadAllText(log.Path) : "";
		bool held = !before.Contains("buffered-op") && !before.Contains("buffered-diag");
		log.Write("DIAG handler error immediate-error");
		log.Flush();
		string afterError = File.ReadAllText(log.Path);
		bool immediate = afterError.Contains("immediate-error") && !afterError.Contains("buffered-op");
		// 第三行達上限自動 flush（cap），不需手動。
		log.LogOp("S2C", "game", 38, 9, "cap-third");
		log.Flush();
		string afterCap = File.ReadAllText(log.Path);
		bool cap = afterCap.Contains("reason=cap") && afterCap.Contains("buffered-op") &&
			afterCap.Contains("buffered-diag") && afterCap.Contains("cap-third");
		log.LogOp("C2S", "game", 45, 2, "boss-held");
		log.FlushDungeon(buffer, "boss");
		log.LogOp("C2S", "game", 42, 1, "town-held");
		log.EndDungeon(buffer, "town");
		log.LogOp("C2S", "game", 1, 0, "after-end-direct");
		log.Flush();
		string final = File.ReadAllText(log.Path);
		bool bossTown = final.Contains("reason=boss") && final.Contains("boss-held") &&
			final.Contains("reason=town") && final.Contains("town-held") &&
			final.Contains("after-end-direct");
		bool phase = IsDungeonLogPhase("Dungeon") && IsDungeonLogPhase("DungeonSelect") &&
			!IsDungeonLogPhase("Town") && !IsDungeonLogPhase("CharacterList");
		bool ok = held && immediate && cap && bossTown && phase;
		return $"dungeon-log-selftest {(ok ? "PASS" : "FAIL")} held={held} error-immediate={immediate} cap-flush={cap} boss-town-flush={bossTown} room-change-held={phase}";
	}
}
