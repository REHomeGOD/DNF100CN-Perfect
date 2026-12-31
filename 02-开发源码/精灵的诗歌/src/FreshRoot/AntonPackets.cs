using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FreshRoot;

// Anton raid wire formats. Behavior mirrors S100's AntonPackets
// (serve100-decompile, protocol-behavior reference only); re-implemented
// in FreshRoot style on top of Wire. Strings are U32 length + GBK bytes
// (the game's raid-packet reader), NOT Wire.PutStr (U16 + UTF-8).
// Op numbers: S2C noti 569-588, C2S cmd 650-662.
public static class AntonPackets
{
    static AntonPackets()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static readonly Encoding Gbk = Encoding.GetEncoding(54936);

    public static void PutStr(List<byte> w, string s, int maxBytes = 80)
    {
        byte[] bytes = Gbk.GetBytes(s ?? "");
        if (bytes.Length > maxBytes) bytes = bytes.Take(maxBytes).ToArray();
        Wire.PutU32(w, (uint)bytes.Length);
        w.AddRange(bytes);
    }

    private static void Z(List<byte> w, int n)
    {
        for (int i = 0; i < n; i++) w.Add(0);
    }

    // 38.9.12.0, 02A4E2C0。通关次数、三种刻印、当前理智与上限。只有奥兹玛提供。
    internal sealed record SeatState(byte Clears, byte[] Imprints, uint Current, uint Maximum);

    // One raid member (used by the directory Object and the Modify create body).
    private static void Member(List<byte> w, CharRow row, uint raidId, byte squad = 0, byte slot = 0, SeatState? state = null)
    {
        Wire.PutU16(w, (ushort)row.Id);
        w.Add(1);
        PutStr(w, row.Name, 30);
        w.Add((byte)row.Job);
        w.Add((byte)CharStore.GetGrowType(row));
        // 與 dof100service WriteSeat 相同位置：小隊編號、隊內槽位。
        w.Add(squad);
        w.Add(slot);
        Wire.PutU32(w, (uint)row.Id);
        w.Add((byte)(raidId >> 16));
        w.Add((byte)(raidId >> 24));
        w.Add(state?.Clears ?? (byte)row.Level);
        Wire.PutU32(w, 0);
        Wire.PutU16(w, 0);
        Wire.PutU32(w, 0);
        w.Add(0);
        PutStr(w, "", 30);
        w.Add(0);
        Wire.PutU16(w, 0);
        Wire.PutU32(w, 0);
        Wire.PutU32(w, 0);
        w.Add(0);
        w.Add(0);
        Wire.PutU32(w, 0);
        w.Add(0);
        Wire.PutU16(w, 0);
        w.Add(0);
        Wire.PutU32(w, 0);
        for (int i = 0; i < 3; i++) w.Add(state?.Imprints[i] ?? 0);
        Wire.PutU32(w, state?.Current ?? 0);
        Wire.PutU32(w, state?.Maximum ?? 0);
        w.Add(0);
    }

    // One raid object (directory entry + create body).
    private static void Object(List<byte> w, AntonRaid raid, CharRow row)
    {
        Wire.PutU32(w, raid.Id);
        PutStr(w, raid.Title, 80);
        w.Add(raid.RaidType);
        w.Add((byte)raid.State);
        w.Add((byte)raid.Phase);
        Wire.PutU32(w, 0);
        Z(w, 8);
        w.Add(7);
        Z(w, 2);
        Member(w, row, raid.Id, raid.Squads.TryGetValue(row.Id, out byte sq) ? sq : (byte)0, 0, raid.SeatInfo?.Invoke(row));
    }

    // 本版 02A4E7E0，名单跟在详情之后或单独返回。两个入口共用相同的成员布局。
    private static void Members(List<byte> w, AntonRaid raid, IReadOnlyList<CharRow> members)
    {
        w.Add(checked((byte)members.Count));
        var slots = new Dictionary<byte, byte>();
        foreach (var member in members)
        {
            byte squad = raid.Squads.TryGetValue(member.Id, out byte sq) ? sq : (byte)0;
            byte slot = squad == 0 ? (byte)0 : slots.TryGetValue(squad, out byte n) ? n : (byte)0;
            if (squad != 0) slots[squad] = (byte)(slot + 1);
            Member(w, member, raid.Id, squad, slot, raid.SeatInfo?.Invoke(member));
        }
    }

    // 38.9.12.0, C1353, 02FF0D20. 0 = 团资料，1 = 名单，2 = 两者。
    // 拒绝回调在错误码之后也会读取查询类型和团号。
    public static byte[] Info(uint id, byte part, AntonRaid raid, CharRow leader, IReadOnlyList<CharRow> members)
    {
        bool found = id != 0 && part <= 2 && raid?.Id == id && leader != null &&
            leader.Id == raid.CharacterId && members is { Count: > 0 and <= 255 } && members[0].Id == leader.Id;
        var w = new List<byte>(found ? Packets.Ack() : Packets.Fail(21));
        w.Add(part);
        Wire.PutU32(w, id);
        if (!found) return w.ToArray();
        if (part is 0 or 2) Object(w, raid, leader);
        if (part is 1 or 2) Members(w, raid, members);
        return w.ToArray();
    }

    // noti 577 RAID_LIST (directory): U32(count) + [Object + U8(1)] per raid.
    public static byte[] Directory(IEnumerable<(AntonRaid Raid, CharRow Row)> raids)
    {
        List<byte> w = new();
        var list = raids.ToArray();
        Wire.PutU32(w, (uint)list.Length);
        foreach (var (raid, row) in list)
        {
            Object(w, raid, row);
            w.Add(1);
        }
        return w.ToArray();
    }

    // noti 578 RAID_MODIFY, kind 0 = create (Object + members), 2 = object only.
    public static byte[] Modify(AntonRaid raid, CharRow row, int kind, IReadOnlyList<CharRow>? members=null)
    {
        List<byte> w = new();
        Wire.PutU32(w, raid.Id);
        Wire.PutU32(w, (uint)kind);
        if (kind == 0)
        {
            Object(w, raid, row);
            Members(w, raid, members ?? new[] { row });
        }
        else if (kind == 2)
        {
            Object(w, raid, row);
        }
        else if (kind == 3)
        {
            // dof100service Members：只更新成員表（小隊編成變化走這條）。
            Members(w, raid, members ?? new[] { row });
        }
        return w.ToArray();
    }

    // noti 578 RAID_MODIFY, kind 1 = remove.
    public static byte[] ModifyRemove(uint raidId)
    {
        List<byte> w = new();
        Wire.PutU32(w, raidId);
        Wire.PutU32(w, 1u);
        return w.ToArray();
    }

    // noti 574 RAID_STATE: [state, phase].
    public static byte[] State(AntonRaid raid)
        => new byte[] { (byte)raid.State, (byte)raid.Phase };

    // noti 570 RAID_SET_SYMBOL: U8 count + (U32 key, U32 value)*.
    // DNF.exe handler 0x2a56c90 dispatches every entry with no dedup, so
    // callers send only changed symbols plus pulse entries in order.
    public static byte[] Symbols(AntonRaid raid)
        => Symbols(raid.Symbols.OrderBy(kv => kv.Key).ToArray());

    public static byte[] Symbols(IReadOnlyList<KeyValuePair<int, int>> entries)
    {
        List<byte> w = new(1 + entries.Count * 8) { checked((byte)entries.Count) };
        foreach (var kv in entries)
        {
            Wire.PutU32(w, unchecked((uint)kv.Key));
            Wire.PutU32(w, unchecked((uint)kv.Value));
        }
        return w.ToArray();
    }

    // noti 572 RAID_DUNGEON_STATE: U8(0) + U8 count +
    // (U32 dungeon, U8 state)* + U32 infected hatchery. DNF.exe handler
    // 0x2a51d70 stores the trailing U32 and sets symbol 8 to it (symbol 7=1
    // when nonzero). SetDungeonState has no dedup, so incremental sends
    // carry only changed rows; a full send is used on (re)connect.
    public static byte[] Dungeons(AntonRaid raid)
        => Dungeons(raid.DungeonStates.OrderBy(kv => kv.Key).ToArray(),
            raid.GetSymbol(7) > 0 ? raid.GetSymbol(8) : 0);

    public static byte[] Dungeons(IReadOnlyList<KeyValuePair<int, int>> entries, int infected)
    {
        List<byte> w = new(6 + entries.Count * 5) { 0, checked((byte)entries.Count) };
        foreach (var kv in entries)
        {
            Wire.PutU32(w, (uint)kv.Key);
            w.Add(checked((byte)kv.Value));
        }
        Wire.PutU32(w, (uint)Math.Max(0, infected));
        return w.ToArray();
    }

    // noti 573 RAID_SET_DUNGEON_STATE: U32 dungeon + U8(0) + U8 state
    // (DNF.exe handler 0x2a50dd0).
    public static byte[] DungeonState(int dungeon, int state)
    {
        List<byte> w = new(6);
        Wire.PutU32(w, (uint)dungeon);
        w.Add(0);
        w.Add(checked((byte)state));
        return w.ToArray();
    }

    // noti 571 RAID_DUNGEON_PARTICIPATION_INFO (DNF.exe 0x2a510d0):
    // U8 groups + (U32 dungeon, U8 action, U8 count, U16 actor*)*.
    // action: 0 = remove, 1 = enter, 2 = silent enter, 3 = retreat, 4 = cleared.
    public static byte[] Participation(int dungeon, bool entered, int charId)
        => Participation(dungeon, (byte)(entered ? 1 : 0), new[] { charId });

    public static byte[] Participation(int dungeon, byte action, IReadOnlyList<int> charIds)
    {
        List<byte> w = new(8 + charIds.Count * 2) { 1 };
        Wire.PutU32(w, (uint)dungeon);
        w.Add(action);
        w.Add(checked((byte)charIds.Count));
        foreach (int charId in charIds) Wire.PutU16(w, checked((ushort)charId));
        return w.ToArray();
    }

    // noti 585 RAID_ENTRY_COST_INFO: U32(1) U16 charId U8 ready U16 ticket count.
    public static byte[] EntryCost(int charId, bool ready, int ticketCount)
    {
        List<byte> w = new();
        Wire.PutU32(w, 1u);
        Wire.PutU16(w, (ushort)charId);
        w.Add((byte)(ready ? 1 : 0));
        Wire.PutU16(w, (ushort)ticketCount);
        return w.ToArray();
    }

    // noti 583 RAID_SET_TIMER: U8 kind + U32 dungeon + U32 due + U32 remaining.
    public static byte[] Timer(AntonTimer timer, long now)
    {
        List<byte> w = new();
        w.Add((byte)timer.Kind);
        Wire.PutU32(w, (uint)timer.Dungeon);
        Wire.PutU32(w, (uint)timer.Due);
        Wire.PutU32(w, (uint)Math.Max(0, timer.Due - now));
        return w.ToArray();
    }

    // noti 584 RAID_REMAIN_TIME: U8 kind + U32 seconds.
    public static byte[] Remaining(int kind, int seconds)
    {
        List<byte> w = new();
        w.Add((byte)kind);
        Wire.PutU32(w, (uint)Math.Max(0, seconds));
        return w.ToArray();
    }

    // noti 588 RAID_RESULT: U8(0) U8 phase U32 clearSeconds U16 deaths
    // U8(rank+2) U8(0).
    public static byte[] Result(AntonRaid raid)
    {
        List<byte> w = new();
        w.Add(0);
        w.Add((byte)raid.Phase);
        Wire.PutU32(w, (uint)raid.ClearSeconds);
        Wire.PutU16(w, (ushort)raid.Deaths);
        w.Add((byte)(AntonRaidCatalog.ResolveRank(raid.Deaths) + 2));
        w.Add(0);
        return w.ToArray();
    }

    // noti 587 RAID_REWARD_LIST: U8 type(0/1/3) U8 rowcount(0/1) +
    // [U16 charId U8 card Str name U8 job U8 itemcount(0/1) +
    //  (U8 flags U32 itemId U16 count U8(0) U32(0) U32(0))].
    public static byte[] Reward(int type, CharRow row, AntonLoot loot, int card)
    {
        List<byte> w = new();
        w.Add((byte)type);
        card = Math.Clamp(card, 0, 3);
        w.Add(1);
        Wire.PutU16(w, (ushort)row.Id);
        w.Add((byte)card);
        PutStr(w, row.Name, 30);
        w.Add((byte)row.Job);
        bool hasItem = loot.ItemId != 0 && loot.Count > 0;
        w.Add((byte)(hasItem ? 1 : 0));
        if (hasItem)
        {
            w.Add((byte)loot.Flags);
            Wire.PutU32(w, (uint)loot.ItemId);
            Wire.PutU16(w, (ushort)loot.Count);
            w.Add(0);
            Wire.PutU32(w, 0);
            Wire.PutU32(w, 0);
        }
        return w.ToArray();
    }

    // 02A56454 回到 02A56040，每件按 1+4+2+1+4+4 读取。外层按角色循环。
    // 一次领取对应的物品已在 C46 后冻结，单个数量超出 U16 时分行展示。
    public static byte[] RaidItems(CharRow actor,byte card,(uint Item,uint Count)[] items) =>
        RaidItems(actor,card,items,1);

    internal static byte[] RaidItems(CharRow actor,byte card,(uint Item,uint Count)[] items,byte type)
    {
        var data=new List<byte>{type,1};
        Wire.PutU16(data,(ushort)actor.Id);
        data.Add(card);
        PutStr(data,actor.Name,30);
        data.Add((byte)actor.Job);
        int pos=data.Count;
        data.Add(0);
        foreach(var (item,count) in items)
        {
            if(item==0)continue;
            uint left=count;
            while(left>0 && data[pos]<byte.MaxValue)
            {
                ushort part=(ushort)Math.Min(left,ushort.MaxValue);
                data.Add(0);
                Wire.PutU32(data,item);
                Wire.PutU16(data,part);
                data.Add(0);
                Wire.PutU32(data,0);
                Wire.PutU32(data,0);
                left-=part;
                data[pos]++;
            }
        }
        return data.ToArray();
    }

    // noti 743 RAID_SEARCH_RESULT (C825)：U32 總數 + U32 offset + I32 本頁數，
    // 每行 Object + U8 成員數 + 5*成員數 個零（dof100service SearchResults）。
    public static byte[] SearchResults(uint total, uint offset, IReadOnlyList<(AntonRaid Raid, CharRow Leader, int Count)> page)
    {
        List<byte> w = new();
        Wire.PutU32(w, total);
        Wire.PutU32(w, offset);
        Wire.PutU32(w, (uint)page.Count);
        foreach (var (raid, leader, count) in page)
        {
            Object(w, raid, leader);
            w.Add((byte)Math.Clamp(count, 1, 20));
            Z(w, 5 * Math.Clamp(count, 1, 20));
        }
        return w.ToArray();
    }

    // noti 745 RAID_APPLICANT (C814)：固定 78B。actor@0、channel@4、group@5、
    // coins@6、level@16、job@18、growth@19、name@20(29B)、removed@51。
    public static byte[] Applicant(CharRow row, byte group, byte channel, uint coins, bool removed = false)
    {
        var body = new byte[78];
        BitConverter.GetBytes((ushort)row.Id).CopyTo(body, 0);
        body[4] = channel;
        body[5] = group;
        BitConverter.GetBytes(coins).CopyTo(body, 6);
        body[16] = (byte)row.Level;
        body[18] = (byte)row.Job;
        body[19] = (byte)CharStore.GetGrowType(row);
        byte[] name = Gbk.GetBytes(row.Name ?? "");
        if (name.Length <= 29) name.CopyTo(body, 20);
        else
        {
            int len = 29;
            while (len > 0 && (name[len - 1] & 0x80) != 0 && (len == 1 || (name[len - 2] & 0x80) == 0)) len--;
            Array.Copy(name, 0, body, 20, len);
        }
        if (removed) body[51] = 1;
        return body;
    }

    // noti 571 RAID_DUNGEON_PARTICIPATION_INFO（看板版）：U8 組數 +
    // 每組 U32 dungeon + U8 operation(0撤下/1加入/2整組/4通關) + U8 人數 + U16 actor*。
    public static byte[] BoardParticipation(IReadOnlyList<(uint Dungeon, byte Operation, int[] Actors)> changes)
    {
        List<byte> w = new() { checked((byte)changes.Count) };
        foreach (var (dungeon, operation, actors) in changes)
        {
            Wire.PutU32(w, dungeon);
            w.Add(operation);
            w.Add(checked((byte)actors.Length));
            foreach (int actor in actors) Wire.PutU16(w, (ushort)actor);
        }
        return w.ToArray();
    }

    // noti 621 RAID_SQUAD_STATUS：U8 小隊數 + 每隊 U16 squad + U8 人數 +
    // U16 actor* + U32 coins + U32 0 + U8 0。
    public static byte[] SquadStatus(IReadOnlyList<(byte Squad, uint Dungeon, int[] Actors)> rooms)
    {
        var rows = rooms.Where(r => r.Squad != 0).ToArray();
        List<byte> w = new() { checked((byte)rows.Length) };
        foreach (var (squad, _, actors) in rows)
        {
            Wire.PutU16(w, squad);
            w.Add(checked((byte)actors.Length));
            foreach (int actor in actors) Wire.PutU16(w, (ushort)actor);
            Wire.PutU32(w, 0);
            Wire.PutU32(w, 0);
            w.Add(0);
        }
        return w.ToArray();
    }

    // noti 575 RAID_MESSAGE style failure: U8(0) U16 code (used by
    // AntonProject for out-of-band failures like "raid state changed").
    public static byte[] Failure(int code)
    {
        List<byte> w = new();
        w.Add(0);
        Wire.PutU16(w, (ushort)code);
        return w.ToArray();
    }
}
