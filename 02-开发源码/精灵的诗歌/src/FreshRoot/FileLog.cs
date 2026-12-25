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
	private readonly string _path;

	private readonly BlockingCollection<(string Text, bool Console)> _queue =
		new BlockingCollection<(string, bool)>(50000);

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

	public void Write(string message) => Enqueue(message, console: true);

	private void Enqueue(string message, bool console)
	{
		string text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}";
		if (!_queue.TryAdd((text, console)) && console)
		{
			// 佇列被 op 行塞滿時，重要行直接寫主控台，至少 journal 有跡。
			try { Console.WriteLine(text); } catch { }
		}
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
				stream.WriteLine(item.Text);
				if (item.Console)
				{
					try { Console.WriteLine(item.Text); } catch { }
				}
				// 一次排空當前批次再 flush，減少寫入次數。
				while (_queue.TryTake(out item))
				{
					stream.WriteLine(item.Text);
					if (item.Console)
					{
						try { Console.WriteLine(item.Text); } catch { }
					}
				}
				stream.Flush();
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

	// 等佇列排空（關機/自測用），最多等約2秒。
	public void Flush()
	{
		for (int i = 0; i < 200 && _queue.Count > 0; i++)
			Thread.Sleep(10);
	}

    // 进入单机房间时一次追加整批通知。保留原来的逐包记录格式。
    internal void LogDungeonProfile(System.Collections.Generic.List<(ushort Op, int Size, string Tag, ushort Seq)> entries)
    {
        var lines = new System.Text.StringBuilder();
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
}
