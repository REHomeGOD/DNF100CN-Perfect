using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
	private static int NpcMedalFreeSlot(List<MedalItem> bag, int start, int end)
	{
		var used = bag.Where(b => b.Slot >= start && b.Slot <= end).Select(b => b.Slot).ToHashSet();
		for (int i = start; i <= end; i++) if (!used.Contains(i)) return i;
		return -1;
	}

	// Source of truth: poemtry-of-elves CharStore.MedalDaphne.TryAddMedals
	public static bool TryAddMedals(List<MedalItem> bag, IEnumerable<(long Item, long Count)> grants)
	{
		if (!UniqueMedalSlots(bag)) return false;
		foreach (var (item, count) in grants)
		{
			if (count <= 0) continue;
			if (MedalDaphne.IsMedal(item))
			{
				for (long n = 0; n < count; n++)
				{
					int slot = NpcMedalFreeSlot(bag, 0, 55);
					if (slot < 0) return false;
					bag.Add(new MedalItem(slot, item, 1));
				}
			}
			else if (MedalDaphne.IsGuardianGem(item))
			{
				long left = count;
				foreach (var existing in bag.Where(b => b.Item == item && b.Slot >= MedalDaphne.GemFirstSlot && b.Slot <= MedalDaphne.GemLastSlot)
							 .OrderBy(b => b.Slot).ToArray())
				{
					if (left <= 0) break;
					long room = MedalDaphne.GemStackLimit - existing.Count;
					if (room <= 0) continue;
					long add = System.Math.Min(left, room);
					int at = bag.IndexOf(existing);
					bag[at] = existing with { Count = existing.Count + add };
					left -= add;
				}
				while (left > 0)
				{
					int slot = NpcMedalFreeSlot(bag, MedalDaphne.GemFirstSlot, MedalDaphne.GemLastSlot);
					if (slot < 0) return false;
					long add = System.Math.Min(left, MedalDaphne.GemStackLimit);
					bag.Add(new MedalItem(slot, item, add));
					left -= add;
				}
			}
			else return false;
		}
		return true;
	}
}
