using System;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
	public static long AccountCargoGoldLimit(int capacity) => capacity switch
	{
		<= 0 => 0,
		<= 1 => 10_000_000,
		<= 8 => 100_000_000,
		<= 16 => 150_000_000,
		<= 24 => 200_000_000,
		<= 32 => 250_000_000,
		<= 40 => 300_000_000,
		<= 48 => 350_000_000,
		_ => 400_000_000
	};

	// Source of truth: poemtry-of-elves CharStore.AccountCargoItems.MoveAccountCargoGold
	public (CharRow Row, long CargoGold) MoveAccountCargoGold(CharRow expected, bool deposit, uint amount)
	{
		if (expected == null || amount == 0 || amount > int.MaxValue) return (null, 0);
		var snapshot = AccountCargoSnapshot(expected.AccountId);
		int capacity = snapshot["Capacity"]?.GetValue<int>() ?? 0;
		long cargoGold = snapshot["Gold"]?.Deserialize<long>() ?? 0;
		long limit = AccountCargoGoldLimit(capacity);
		int playerGold = GetGold(expected);
		if (capacity <= 0 || limit <= 0) return (null, 0);
		long nextCargo, nextPlayer;
		if (deposit)
		{
			if (playerGold < amount || cargoGold + amount > limit) return (null, 0);
			nextCargo = cargoGold + amount; nextPlayer = playerGold - amount;
		}
		else
		{
			if (cargoGold < amount || playerGold + (long)amount > int.MaxValue) return (null, 0);
			nextCargo = cargoGold - amount; nextPlayer = playerGold + amount;
		}
		var next = (JsonObject)snapshot.DeepClone();
		next["Gold"] = nextCargo;
		string state = WithGold(expected.StateJson, (int)nextPlayer);
		var saved = CommitAccountCargoItems(expected, state, snapshot, next);
		return (saved, nextCargo);
	}
}
