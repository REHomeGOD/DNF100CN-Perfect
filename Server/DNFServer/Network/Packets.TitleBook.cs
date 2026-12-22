#nullable enable
using System;
using System.Collections.Generic;

namespace FreshRoot;

public static partial class Packets
{
	// are sent as five independent 344 packets.
	// Row (100CN build, verified by client row stride): slot:u16 (index inside
	// category), itemId:u32, qualitySeed:u32, upgradeAndAmp:u8, durability:u16,
	// sealFlag:u8, enchantCardId:u32, reserved:u8, reserved:u8, ampValue:u16,
	// extLen:u32 (0 or 4; 4 => titleTable:u16 + titleOption:u16), expireTime:u32.
	// No trailing flag byte in 100CN (110CN appends one extra U8, which shifted
	// the client's row stride and crashed on the 2nd+ title). Row is 30B without
	// the title-enchant extension, 34B with it.
	public readonly record struct TitleBookWireRow(
		ushort Slot,
		uint ItemId,
		uint QualitySeed = 0,
		byte UpgradeAndAmp = 0,
		ushort Durability = 0,
		byte SealFlag = 0,
		uint EnchantCardId = 0,
		ushort AmpValue = 0,
		ushort TitleTable = 0,
		ushort TitleOption = 0,
		uint ExpireTime = uint.MaxValue);

	public static byte[] TitleBook344(uint category, IReadOnlyList<TitleBookWireRow> rows, bool isOtherUser = false, ushort peerId = 0)
	{
		var list = new List<byte>();
		list.Add(isOtherUser ? (byte)1 : (byte)0);
		Wire.PutU16(list, peerId);
		Wire.PutU32(list, category);
		Wire.PutU32(list, (uint)rows.Count);
		foreach (var r in rows)
		{
			Wire.PutU16(list, r.Slot);
			Wire.PutU32(list, r.ItemId);
			Wire.PutU32(list, r.QualitySeed);
			list.Add(r.UpgradeAndAmp);
			Wire.PutU16(list, r.Durability);
			list.Add(r.SealFlag);
			Wire.PutU32(list, r.EnchantCardId);
			list.Add(0);
			list.Add(0);
			Wire.PutU16(list, r.AmpValue);
			if (r.TitleTable != 0 && r.TitleOption != 0)
			{
				Wire.PutU32(list, 4);
				Wire.PutU16(list, r.TitleTable);
				Wire.PutU16(list, r.TitleOption);
			}
			else
			{
				Wire.PutU32(list, 0);
			}
			Wire.PutU32(list, r.ExpireTime);
		}
		return list.ToArray();
	}
}
