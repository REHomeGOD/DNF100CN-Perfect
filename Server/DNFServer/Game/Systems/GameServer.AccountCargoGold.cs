using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
	// Source of truth: poemtry-of-elves CharStore.AccountCargoItems.HandleAccountCargoGoldAsync
	private async Task HandleAccountCargoGoldAsync(Stream stream, GameSession s, ushort opcode, byte[] body)
	{
		bool deposit = opcode == 307;
		if (!CurrentPlayer(s) || s.Phase != "Town" || body.Length != 4)
		{
			await SendAsync(stream, s, 1, opcode, Packets.Fail(10), deposit ? "account-cargo-deposit307-bad" : "account-cargo-withdraw308-bad");
			return;
		}
		uint amount = BitConverter.ToUInt32(body, 0);
		var result = _store.MoveAccountCargoGold(s.Selected, deposit, amount);
		if (result.Row == null)
		{
			await SendAsync(stream, s, 1, opcode, Packets.Fail(20), deposit ? "account-cargo-deposit307-rejected" : "account-cargo-withdraw308-rejected");
			return;
		}
		ApplyTicketRow(s, result.Row);
		await SendAsync(stream, s, 1, opcode, Packets.AckU32(amount), deposit ? "account-cargo-deposit307" : "account-cargo-withdraw308");
		await SendItemMain13Async(stream, s);
		foreach (var viewer in _online.Values.Where(v => CurrentPlayer(v) && v.Account == s.Account && v.Phase == "Town").ToArray())
			await SendToSessionAsync(viewer, 0, 13, AccountCargo13(viewer), "account-cargo-gold13");
		_log.Write($"DIAG account-cargo-gold id={s.Selected.Id} deposit={deposit} amount={amount} playerGold={CharStore.GetGold(s.Selected)} cargoGold={result.CargoGold}");
	}
}
