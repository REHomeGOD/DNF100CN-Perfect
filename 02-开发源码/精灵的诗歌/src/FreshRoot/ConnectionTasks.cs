using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

// One instance per listener. Only its accept loop touches the list.
internal sealed class ConnectionTasks(FileLog log, string service, CancellationToken shutdown)
{
	private List<Task>? _active;

	// 监听出错时先通知其他监听停止。另一个端口上的连接可能正持有角色命令锁。
	public static async Task ListenAsync(TcpListener listener, FileLog logger, string name,
		CancellationToken ct, Func<TcpClient, CancellationToken, Task> handler, Action? cancelHost)
	{
		using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
		using var blocked = new CancellationTokenSource();
		var connections = new ConnectionTasks(logger, name, stop.Token);
		try
		{
			while (!stop.IsCancellationRequested)
			{
				var client = await listener.AcceptTcpClientAsync(stop.Token);
				connections.Track(ServeAsync(client));
			}
		}
		catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
		catch (ObjectDisposedException) when (stop.IsCancellationRequested) { }
		catch
		{
			cancelHost?.Invoke();
			throw;
		}
		finally
		{
			try { stop.Cancel(); }
			finally
			{
				var drain = connections.DrainAsync();
				// 个别旧写包没有取消令牌。只在停止时解除阻塞，仍要等到角色保存结束。
				if (!drain.IsCompleted) blocked.CancelAfter(TimeSpan.FromSeconds(3));
				await drain.ConfigureAwait(false);
			}
		}

		async Task ServeAsync(TcpClient client)
		{
			using (client)
			using (blocked.Token.Register(static state =>
			{
				try { ((TcpClient)state!).Dispose(); }
				catch (SocketException) { }
				catch (ObjectDisposedException) { }
			}, client))
			{
				if (!stop.IsCancellationRequested)
					await handler(client, stop.Token).ConfigureAwait(false);
			}
		}
	}

	public void Track(Task connection)
	{
		_active?.RemoveAll(static task => task.IsCompletedSuccessfully);
		if (connection.IsCompletedSuccessfully) return;

		// 未使用的监听端口不建表。取消和故障仍由 ObserveAsync 处理。
		Task observed = ObserveAsync(connection);
		if (!observed.IsCompletedSuccessfully)
			(_active ??= new List<Task>(1)).Add(observed);
	}

	public Task DrainAsync() => _active is { Count: > 0 } ? Task.WhenAll(_active) : Task.CompletedTask;

	private async Task ObserveAsync(Task connection)
	{
		try
		{
			await connection.ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
		{
			// Normal shutdown cancels pending client I/O.
		}
		catch (Exception ex)
		{
			// Includes failures while opening the stream or cleaning up a session.
			log.Write($"DIAG {service} connection error: {ex}");
		}
	}
}
