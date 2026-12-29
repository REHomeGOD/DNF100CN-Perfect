using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

// Miang Odd (辟邪玉 & 玉荣): native list47, bag 0..199, worn 200 (辟邪玉) & 201..208 (玉荣 x8), raw153.
// Miang Compass (司南): native list48, bag 0..99, raw153.
public sealed record JadeItem(int Slot, long ItemId, byte[] Raw);

public static class JadeInventory
{
    public static bool IsJade(long id) => MiangCatalog.Current.IsOdd(id);
    public static bool IsCompass(long id) => MiangCatalog.Current.IsCompass(id);

    public static byte[] Create(long id, int floor = 15) => MiangCatalog.Current.CreateOddRaw(id, floor);
    public static byte[] CreateCompass(long id) => MiangCatalog.Current.CreateCompassRaw(id);

    public static byte[] Validate(long id, byte[] raw)
    {
        if (!IsJade(id) || raw == null || raw.Length != 153 || BitConverter.ToUInt32(raw, 2) != (uint)id)
            throw new InvalidDataException("Invalid jade/odd instance");
        return raw;
    }

    public static byte[] ValidateCompass(long id, byte[] raw)
    {
        if (!IsCompass(id) || raw == null || raw.Length != 153 || BitConverter.ToUInt32(raw, 2) != (uint)id)
            throw new InvalidDataException("Invalid compass instance");
        return raw;
    }

    public static List<JadeItem> Read(CharRow row) => ReadState(row.StateJson);
    public static List<JadeItem> ReadState(string state)
    {
        var node = JsonNode.Parse(state)!;
        return node["jade_inventory"]?.Deserialize<List<JadeItem>>() ?? new();
    }

    public static string WriteState(string state, List<JadeItem> items)
    {
        var node = JsonNode.Parse(state)!;
        node["jade_inventory"] = JsonSerializer.SerializeToNode(items);
        return node.ToJsonString();
    }

    public static List<JadeItem> ReadCompasses(CharRow row) => ReadCompassState(row.StateJson);
    public static List<JadeItem> ReadCompassState(string state)
    {
        var node = JsonNode.Parse(state)!;
        return node["miang_compasses"]?.Deserialize<List<JadeItem>>() ?? new();
    }

    public static string WriteCompassState(string state, List<JadeItem> items)
    {
        var node = JsonNode.Parse(state)!;
        node["miang_compasses"] = JsonSerializer.SerializeToNode(items);
        return node.ToJsonString();
    }

    public static int FreeSlot(CharRow row) => FreeSlot(Read(row));
    public static int FreeSlot(List<JadeItem> items)
    {
        var used = items.Select(i => i.Slot).ToHashSet();
        return Enumerable.Range(0, 200).FirstOrDefault(i => !used.Contains(i), -1);
    }

    public static int FreeCompassSlot(CharRow row) => FreeCompassSlot(ReadCompasses(row));
    public static int FreeCompassSlot(List<JadeItem> items)
    {
        var used = items.Select(i => i.Slot).ToHashSet();
        return Enumerable.Range(0, 100).FirstOrDefault(i => !used.Contains(i), -1);
    }

    public static string Add(string state, int slot, long id, byte[] raw)
    {
        var items = ReadState(state);
        if (slot < 0 || slot >= 200 || items.Any(i => i.Slot == slot))
            throw new InvalidDataException("Jade bag slot unavailable");
        var copy = (byte[])Validate(id, raw).Clone();
        BitConverter.GetBytes((ushort)slot).CopyTo(copy, 0);
        items.Add(new(slot, id, copy));
        return WriteState(state, items);
    }

    public static string AddCompass(string state, int slot, long id, byte[] raw)
    {
        var items = ReadCompassState(state);
        if (slot < 0 || slot >= 100 || items.Any(i => i.Slot == slot))
            throw new InvalidDataException("Compass bag slot unavailable");
        var copy = (byte[])ValidateCompass(id, raw).Clone();
        BitConverter.GetBytes((ushort)slot).CopyTo(copy, 0);
        BitConverter.GetBytes(1u).CopyTo(copy, 6);
        items.Add(new(slot, id, copy));
        return WriteCompassState(state, items);
    }

    // The four client mounting ranges start at 200, 201, 204 and 207.
    // Dual-color jades may occupy either of their declared [mounting slot] types.
    internal static bool CanWearOdd(MiangCatalog.OddDef odd, int slot)
    {
        if (odd.Real) return slot == 200;
        string mount = slot switch
        {
            >= 201 and <= 203 => "virtual_red",
            >= 204 and <= 206 => "virtual_blue",
            >= 207 and <= 208 => "virtual_green",
            _ => ""
        };
        return mount.Length != 0 && Array.IndexOf(odd.Mounts, mount) >= 0;
    }

    public static int WornVirtualPower(CharRow row)
    {
        int total=0;
        foreach(var cell in Read(row).Where(p=>p.Slot is >=201 and <=208).GroupBy(p=>p.Slot))
        {
            if(cell.Count()!=1)continue;
            var item=cell.First();
            if(item.Raw is {Length:153} && item.Raw[13]==0 && BitConverter.ToUInt32(item.Raw,2)==item.ItemId &&
               MiangCatalog.Current.FindOdd(item.ItemId) is {} odd && CanWearOdd(odd,item.Slot))
                total+=MiangCatalog.Current.VirtualOddPower(item.Raw);
        }
        return total;
    }

    public static byte[] Bag(CharRow row)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        var items = Read(row);
        w.Write((byte)47);
        w.Write((ushort)items.Count);
        foreach (var i in items.OrderBy(i => i.Slot))
        {
            var raw = (byte[])Validate(i.ItemId, i.Raw).Clone();
            BitConverter.GetBytes((ushort)i.Slot).CopyTo(raw, 0);
            w.Write(raw);
        }
        return ms.ToArray();
    }

    internal static byte[] ClientRow(long item, byte[] raw)
    {
        var copy = (byte[])raw.Clone();
        if (copy.Length != 153 || BitConverter.ToUInt32(copy, 2) != item) return copy;
        return copy;
    }

    // N2 mode 1 (03369019 -> 030504FB) clears the actor's entire odd map,
    // even when N13/47 just populated the local inventory. 0305050F..0599
    // then reads [count:u8][slot:u8, item:u32, odd:16] after the runes.
    // Insert before pet/talisman/appearance expansion. The rune writer
    // moves this whole block along with the name tag and skills.
    internal static byte[] Actor(byte[] packet, CharRow row, int skillCount)
    {
        var rows = ActorRows(row);
        if (rows[0] == 0 || packet.Length < 134 || packet[0] != 1) return packet;

        int tail = 134;
        for (int i = 0; i < packet[133]; i++)
        {
            int size = Packets.Mode1BaseRowLength(packet.AsSpan(tail));
            if (size == 0) return packet;
            tail += size;
        }
        if (skillCount is < 0 or > 255 || packet.Length != tail + 26 + 1 + 3 * skillCount + 22 ||
            packet[tail + 26] != skillCount || packet[tail + 4] != 0 || packet[tail + 5] != 0)
            return packet;
        int at = tail + 5;
        var result = new byte[packet.Length + rows.Length - 1];
        packet.AsSpan(0, at).CopyTo(result);
        rows.CopyTo(result, at);
        packet.AsSpan(at + 1).CopyTo(result.AsSpan(at + rows.Length));
        return result;
    }

    // N1382 (035C4D16) uses the same equipment reader as N2. Only include
    // the projected character's own worn cells, never the party owner's bag.
    internal static byte[] ActorRows(CharRow row)
    {
        if (!row.StateJson.Contains("\"jade_inventory\"", StringComparison.Ordinal)) return [0];
        const int stride = 1 + 4 + 16;
        Span<byte> entries = stackalloc byte[1 + 9 * stride];
        int count = 0;
        var catalog = MiangCatalog.Current;
        var worn = Read(row).Where(x => x.Slot is >= 200 and <= 208)
            .GroupBy(x => x.Slot).Where(g => g.Count() == 1).Select(g => g.First())
            .OrderBy(x => x.Slot);
        foreach (var item in worn)
        {
            if (item.Raw is not { Length: 153 } raw || raw[13] != 0 ||
                BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(2)) != item.ItemId ||
                catalog.FindOdd(item.ItemId) is not {} odd || !CanWearOdd(odd, item.Slot) ||
                !catalog.CompleteOdd(raw)) continue;
            // The same signed rolls and shared client types as N13/47. The client
            // recalculates after restoring each entry. Never add them to base stats.
            var wire = ClientRow(item.ItemId, raw);
            var entry = entries.Slice(1 + count++ * stride, stride);
            entry[0] = (byte)item.Slot;
            wire.AsSpan(2, 4).CopyTo(entry[1..]);
            wire.AsSpan(128, 16).CopyTo(entry[5..]);
        }
        entries[0] = (byte)count;
        return entries[..(1 + count * stride)].ToArray();
    }

    public static byte[] CompassBag(CharRow row)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        var items = ReadCompasses(row);
        w.Write((byte)48);
        w.Write((ushort)items.Count);
        foreach (var i in items.OrderBy(i => i.Slot))
        {
            var raw = (byte[])ValidateCompass(i.ItemId, i.Raw).Clone();
            BitConverter.GetBytes((ushort)i.Slot).CopyTo(raw, 0);
            BitConverter.GetBytes(1u).CopyTo(raw, 6);
            w.Write(raw);
        }
        return ms.ToArray();
    }

    public static void AuctionFields(byte[] record, byte[] raw, int itemOffset=0x19)
    {
        // Native record item begins at itemOffset; its odd block is item+0x7a (12 bytes).
        raw.AsSpan(128, 12).CopyTo(record.AsSpan(itemOffset + 0x7a));
        record[itemOffset + 6] = raw[10];
        raw.AsSpan(11, 2).CopyTo(record.AsSpan(itemOffset + 0xb));
    }
}

public sealed partial class CharStore
{
    public CharRow? AddJadeItem(string account, int id, long item, byte[] raw)
    {
        var row = FindCharacter(id);
        if (row == null || row.AccountId != account) return null;
        int slot = JadeInventory.FreeSlot(row);
        if (slot < 0) return null;
        return MutateState(account, id, state => JadeInventory.Add(state, slot, item, raw));
    }

    public CharRow? AddCompassItem(string account, int id, long item, byte[] raw)
    {
        var row = FindCharacter(id);
        if (row == null || row.AccountId != account) return null;
        int slot = JadeInventory.FreeCompassSlot(row);
        if (slot < 0) return null;
        return MutateState(account, id, state => JadeInventory.AddCompass(state, slot, item, raw));
    }

    public (CharRow? Row, ushort DstSlot, long ItemId) MoveOddItem(CharRow expected, ushort source, ushort target)
    {
        var items = JadeInventory.Read(expected);
        var src = items.FirstOrDefault(i => i.Slot == source);
        if(source>208 || src==null || !ValidJadeItem(src) ||
           items.Select(p=>p.Slot).Distinct().Count()!=items.Count)return (null,0,0);
        var odd = MiangCatalog.Current.FindOdd(src.ItemId);
        if (odd == null) return (null, 0, 0);

        int dst = target;
        if (target == ushort.MaxValue)
        {
            if (source < 200)
            {
                if (odd.Real) dst = 200;
                else
                {
                    var used = items.Select(i => i.Slot).ToHashSet();
                    var matching = Enumerable.Range(201, 8).Where(s => JadeInventory.CanWearOdd(odd, s)).ToArray();
                    if (matching.Length == 0) return (null, 0, 0);
                    dst = matching.FirstOrDefault(s => !used.Contains(s), matching[0]);
                }
            }
            else
            {
                dst = JadeInventory.FreeSlot(items);
                if (dst < 0) return (null, 0, 0);
            }
        }

        if (dst == source) return (null, 0, 0);
        if (dst >= 200)
        {
            if (!MiangCatalog.Current.CompleteOdd(src.Raw)) return (null,0,0);
            if (!JadeInventory.CanWearOdd(odd, dst)) return (null, 0, 0);
        }
        else if (dst < 0 || dst >= 200) return (null, 0, 0);

        var existing = items.FirstOrDefault(i => i.Slot == dst);
        if (existing != null)
        {
            if(!ValidJadeItem(existing))return (null,0,0);
            // Validate swap compatibility when moving into worn slot
            if (source >= 200)
            {
                var exOdd = MiangCatalog.Current.FindOdd(existing.ItemId);
                if (exOdd == null || !MiangCatalog.Current.CompleteOdd(existing.Raw)) return (null, 0, 0);
                if (!JadeInventory.CanWearOdd(exOdd, source)) return (null, 0, 0);
            }
            items.Remove(existing);
            var exRaw = (byte[])existing.Raw.Clone();
            BitConverter.GetBytes(source).CopyTo(exRaw, 0);
            if (source >= 200 && exRaw[13] == 1) exRaw[13] = 0; // unseal on equip
            items.Add(existing with { Slot = source, Raw = exRaw });
        }

        items.Remove(src);
        var srcRaw = (byte[])src.Raw.Clone();
        BitConverter.GetBytes((ushort)dst).CopyTo(srcRaw, 0);
        if (dst >= 200 && srcRaw[13] == 1) srcRaw[13] = 0; // unseal on equip
        items.Add(src with { Slot = dst, Raw = srcRaw });

        var saved = CommitCharacterState(expected, JadeInventory.WriteState(expected.StateJson, items));
        return (saved, (ushort)dst, src.ItemId);
    }

    public (CharRow? Row, ushort DstSlot, long ItemId) MoveCompassItem(CharRow expected, ushort source, ushort target)
    {
        if (source >= 100 || (target >= 100 && target != ushort.MaxValue)) return (null, 0, 0);
        var items = JadeInventory.ReadCompasses(expected);
        var src = items.FirstOrDefault(i => i.Slot == source);
        if(src==null || !ValidCompass(src) || items.Select(p=>p.Slot).Distinct().Count()!=items.Count)
            return (null,0,0);
        int dst = target == ushort.MaxValue ? JadeInventory.FreeCompassSlot(items) : target;
        if (dst < 0 || dst >= 100 || dst == source) return (null, 0, 0);

        var existing = items.FirstOrDefault(i => i.Slot == dst);
        if (existing != null)
        {
            if(!ValidCompass(existing))return (null,0,0);
            items.Remove(existing);
            var exRaw = (byte[])existing.Raw.Clone();
            BitConverter.GetBytes(source).CopyTo(exRaw, 0);
            items.Add(existing with { Slot = source, Raw = exRaw });
        }
        items.Remove(src);
        var srcRaw = (byte[])src.Raw.Clone();
        BitConverter.GetBytes((ushort)dst).CopyTo(srcRaw, 0);
        items.Add(src with { Slot = dst, Raw = srcRaw });

        var saved = CommitCharacterState(expected, JadeInventory.WriteCompassState(expected.StateJson, items));
        return (saved, (ushort)dst, src.ItemId);
    }
}

public sealed partial class GameServer
{
    private async System.Threading.Tasks.Task SendJadesAsync(Stream stream, GameSession session)
    {
        if (session.Selected != null)
            await SendAsync(stream, session, 0, 13, JadeInventory.Bag(session.Selected), "jade-list47");
    }

    private async System.Threading.Tasks.Task SendCompassesAsync(Stream stream, GameSession session)
    {
        if (session.Selected != null)
            await SendAsync(stream, session, 0, 13, JadeInventory.CompassBag(session.Selected), "compass-list48");
    }

}
