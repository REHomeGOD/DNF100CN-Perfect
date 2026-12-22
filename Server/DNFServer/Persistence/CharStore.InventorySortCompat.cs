using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
	// Legacy helper kept for other B modules that still sort via attribute mapping.
	private static bool MoveSortedAttributes(CharRow row, JsonObject root, IReadOnlyDictionary<int, int> mapping)
	{
		foreach (int target in mapping.Values)
			if (!mapping.ContainsKey(target) && !ClearBagPosition(root, row, target, true)) return false;
		foreach (string key in new[] { "unsealed", "durability", "equipment_craft", "change_ability" })
		{
			if (root[key] == null) continue;
			if (root[key] is not JsonObject attrs) return false;
			var original = mapping.Keys.ToDictionary(slot => slot, slot => attrs[slot.ToString()]);
			foreach (int slot in mapping.Keys) attrs.Remove(slot.ToString());
			foreach (var pair in mapping)
				if (original[pair.Key] != null) attrs[pair.Value.ToString()] = original[pair.Key];
		}
		return true;
	}

	// Source of truth: poemtry-of-elves CharStore.AccountCargoItems.SortAccountCargo.
	public CharRow SortAccountCargo(CharRow expected, uint order)
	{
		if (expected == null || order != 0) return null;
		var snapshot = AccountCargoSnapshot(expected.AccountId);
		int capacity = snapshot["Capacity"]?.GetValue<int>() ?? 0;
		if (capacity <= 0) return null;
		var list = (snapshot["Items"] as JsonArray)?.OfType<JsonArray>().Select(n => (Slot: n[0]!.GetValue<int>(), Item: n[1]!.GetValue<long>(), Count: n[2]!.GetValue<long>())).ToList() ?? new();
		if (list.Count > capacity || list.Any(x => x.Slot < 0 || x.Slot >= capacity) || list.Select(x => x.Slot).Distinct().Count() != list.Count) return null;
		var attrs = snapshot["Attributes"] as JsonObject ?? new JsonObject();
		var locked = new HashSet<int>();
		if (attrs["sort_lock"] is JsonObject lockMap)
		{
			var present = list.Select(x => x.Slot).ToHashSet();
			foreach (var pair in lockMap)
			{
				if (int.TryParse(pair.Key, out int k) && k >= 131072 && k < 196608)
				{
					bool on = pair.Value is JsonValue jv && ((jv.TryGetValue<int>(out int n) && n != 0) || (jv.TryGetValue<bool>(out bool b) && b));
					if (on && present.Contains(k - 131072)) locked.Add(k - 131072);
				}
			}
		}
		var occupied = list.Where(x => locked.Contains(x.Slot)).Select(x => x.Slot).ToHashSet();
		var mapping = new Dictionary<int, int>(); int slot = 0;
		foreach (var item in list.Where(x => !locked.Contains(x.Slot)).OrderBy(x => x.Item).ThenBy(x => x.Slot))
		{
			while (occupied.Contains(slot)) slot++;
			if (item.Slot != slot) mapping[item.Slot] = slot;
			slot++;
		}
		if (mapping.Count == 0) return expected;
		var ordered = list.Select(x => mapping.TryGetValue(x.Slot, out int to) ? (Slot: to, x.Item, x.Count) : x).OrderBy(x => x.Slot).ToArray();
		var next = (JsonObject)snapshot.DeepClone();
		next["Items"] = new JsonArray(ordered.Select(x => (JsonNode)new JsonArray(x.Slot, x.Item, x.Count)).ToArray());
		var nextAttrs = new JsonObject();
		foreach (string key in CargoAttributes)
		{
			var map = new JsonObject();
			if (attrs[key] is JsonObject old) foreach (var pair in old)
			{
				if (int.TryParse(pair.Key, out int k) && k >= 131072 && k < 196608)
				{
					int from = k - 131072; int to = mapping.GetValueOrDefault(from, from);
					map[(131072 + to).ToString()] = pair.Value?.DeepClone();
				}
				else map[pair.Key] = pair.Value?.DeepClone();
			}
			nextAttrs[key] = map;
		}
		next["Attributes"] = nextAttrs;
		if (!CommitAccountCargoSnapshot(expected, snapshot, next)) return null;
		return expected;
	}
}
