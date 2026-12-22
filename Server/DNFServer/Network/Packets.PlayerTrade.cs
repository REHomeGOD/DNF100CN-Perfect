using System;
using System.Collections.Generic;

namespace FreshRoot;

public static partial class Packets
{
	// Player trade N15 preview cores are the raw 153-byte item row (no 3-byte
	// bag-list prefix); bytes [0:2] carry the trade slot instead of the bag slot.
	public static byte[] TradePreview153(CharRow row, int sourceSlot, long itemId, long count, ushort tradeSlot)
	{
		byte[] full = InventoryRow156(sourceSlot, itemId, count, CharStore.GetUnsealed(row), CharStore.GetDurability(row), CharStore.GetItemEnchant(row));
		byte[] core = new byte[153];
		Array.Copy(full, 3, core, 0, 153);
		BitConverter.GetBytes(tradeSlot).CopyTo(core, 0);
		BitConverter.GetBytes((uint)Math.Clamp(count, 0L, uint.MaxValue)).CopyTo(core, 6);
		return core;
	}

	public static byte[] TradeGold153(uint amount)
	{
		byte[] core = new byte[153];
		BitConverter.GetBytes(amount).CopyTo(core, 6);
		return core;
	}

	public static byte[] TradeRemove153(ushort tradeSlot)
	{
		byte[] core = new byte[153];
		BitConverter.GetBytes(tradeSlot).CopyTo(core, 0);
		BitConverter.GetBytes(uint.MaxValue).CopyTo(core, 2);
		return core;
	}

	public static byte[] TradeComplete18(IReadOnlyList<(ushort TradeSlot, ushort DestSlot)> rows)
	{
		var list = new List<byte>();
		Wire.PutU16(list, checked((ushort)rows.Count));
		foreach (var row in rows) { Wire.PutU16(list, row.TradeSlot); Wire.PutU16(list, row.DestSlot); }
		return list.ToArray();
	}
}
