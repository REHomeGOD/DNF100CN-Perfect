using System;
using System.Collections.Generic;

namespace FreshRoot;

public static partial class Packets
{
	private static void ExpansionPutVarint(List<byte> buf, uint value)
	{
		while (value >= 0x80)
		{
			buf.Add((byte)(value | 0x80));
			value >>= 7;
		}
		buf.Add((byte)value);
	}

	public static byte[] SkillInfoTrees(IReadOnlyList<SkillTreeSnapshot> trees)
	{
		var root = new List<byte>();
		root.Add(8); ExpansionPutVarint(root, 19);
		foreach (var tree in trees)
		{
			var block = new List<byte>();
			block.Add(8); ExpansionPutVarint(block, (uint)Math.Max(0, tree.Sp));
			block.Add(16); ExpansionPutVarint(block, (uint)Math.Max(0, tree.Tp));
			foreach (var (slot, skill, level) in tree.Skills)
			{
				var row = new List<byte>();
				row.Add(8); ExpansionPutVarint(row, (uint)slot);
				row.Add(16); ExpansionPutVarint(row, (uint)skill);
				row.Add(24); ExpansionPutVarint(row, (uint)Math.Max(0, level));
				block.Add(26); ExpansionPutVarint(block, (uint)row.Count); block.AddRange(row);
			}
			root.Add(18); ExpansionPutVarint(root, (uint)block.Count); root.AddRange(block);
		}
		var result = new List<byte>();
		Wire.PutU32(result, (uint)root.Count); result.AddRange(root);
		return result.ToArray();
	}

	public static byte[] AvatarExpanded66(ushort extraSlots)
	{
		List<byte> list = new List<byte>();
		Wire.PutU16(list, 14);
		Wire.PutU16(list, extraSlots);
		return list.ToArray();
	}
}
