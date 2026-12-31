using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// 移植自 dof100service 的 LocalItemProtection（C267/268/705/706）與應急晶塊商店（C21 商店 280）。
// 存檔沿用本服原有的 equipment_lock / sort_lock 欄位：格號 -> 上鎖時的物品編號。
// 出售、分解、整理、移動等流程本來就讀這兩個欄位，不需另外改動。
public sealed partial class CharStore
{
    private static readonly string[] ItemLockFields = { "equipment_lock", "sort_lock" };

    internal static bool HasItemLocks(string state) =>
        state.Contains("\"equipment_lock\"", StringComparison.Ordinal) ||
        state.Contains("\"sort_lock\"", StringComparison.Ordinal);

    internal static List<int> ItemLocks(CharRow row, bool position)
    {
        var slots = new List<int>();
        if (!HasItemLocks(row.StateJson)) return slots;
        if (JsonNode.Parse(row.StateJson)?[position ? "sort_lock" : "equipment_lock"] is not JsonObject map) return slots;
        var held = GetInventory(row).Where(i => i.ItemId > 0).Select(i => i.Slot).ToHashSet();
        foreach (var pair in map)
            if (int.TryParse(pair.Key, out int slot) && held.Contains(slot)) slots.Add(slot);
        slots.Sort();
        return slots;
    }

    // 鎖定的物品已被用完、到期清除或換成別的物品時，順手清掉舊鎖，避免空格一直被佔住。
    private static string DropStaleItemLocks(CharRow expected, string state)
    {
        if (!HasItemLocks(state)) return state;
        var root = JsonNode.Parse(state)!.AsObject();
        var held = new Dictionary<int, long>();
        foreach (var item in GetInventory(expected with { StateJson = state }))
            if (item.ItemId > 0) held[item.Slot] = item.ItemId;
        bool changed = false;
        foreach (string name in ItemLockFields)
        {
            if (root[name] is not JsonObject map) continue;
            foreach (string key in map.Select(p => p.Key).ToArray())
            {
                if (!int.TryParse(key, out int slot)) continue;
                long marked = map[key] is JsonValue value && value.TryGetValue<long>(out long item) ? item : 0;
                if (held.TryGetValue(slot, out long now) && (marked <= 1 || marked == now)) continue;
                map.Remove(key);
                changed = true;
            }
            if (map.Count == 0) { root.Remove(name); changed = true; }
        }
        return changed ? root.ToJsonString() : state;
    }

    internal CharRow? SetItemLock(CharRow row, int slot, bool position, bool locked)
    {
        var at = GetInventory(row).Where(i => i.Slot == slot && i.ItemId > 0).ToArray();
        if (slot < 3 || at.Length != 1 || FixedCubeSlot(at[0].ItemId) >= 0) return null;
        if (!position && CategoryRange(at[0].ItemId).Start != 9) return null;
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        string name = position ? "sort_lock" : "equipment_lock", key = slot.ToString();
        if (root[name] != null && root[name] is not JsonObject) return null;
        var map = root[name] as JsonObject;
        if ((map?.ContainsKey(key) ?? false) == locked) return row;
        if (locked)
        {
            if (map == null) root[name] = map = new JsonObject();
            map[key] = at[0].ItemId;
        }
        else
        {
            map!.Remove(key);
            if (map.Count == 0) root.Remove(name);
        }
        return CommitCharacterState(row, root.ToJsonString());
    }

    // serverparameter_chn.etc [emergency consumable shop]：無色 1000，其餘四色 2000 金幣。
    internal static long EmergencyCubePrice(uint item) => item switch
    {
        3037 => 1000L,
        >= 3033 and <= 3036 => 2000L,
        _ => 0L
    };

    internal NpcBuyResult? BuyEmergencyCube(CharRow row, uint item, uint quantity, out string reason)
    {
        reason = "应急晶块商店 · 该商品不可购买，未扣金币。";
        long price = EmergencyCubePrice(item);
        if (price == 0 || quantity is 0 or > 1000) return null;
        long total = price * quantity, gold = GetGold(row);
        reason = $"应急晶块商店 · 需要 {total} 金币，当前金币不足。";
        if (gold < total) return null;
        reason = "应急晶块商店 · 购买失败，请稍后再试，未扣金币。";
        var bag = GetInventory(row);
        if (!PlaceInBag(row, bag, item, quantity, out var gain) || gain.Slot != FixedCubeSlot(item)) return null;
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        root["gold"] = (int)(gold - total);
        var state = WriteReceivedItems(row, root.ToJsonString(), bag,newGrant:true);
        if (state == null || CommitCharacterState(row, state) is not { } saved) return null;
        long held = GetInventory(saved).FirstOrDefault(i => i.Slot == gain.Slot).Count;
        return new(saved, gain.Slot, item, held);
    }
}

public sealed partial class GameServer
{
    private const uint EmergencyCubeShop = 280;

    private static bool IsEmergencyCubeOrder(byte[] body) =>
        body.Length == 17 && body[16] == 0 && BitConverter.ToUInt32(body, 8) == EmergencyCubeShop &&
        BitConverter.ToUInt32(body, 12) == 0;

    private bool InPlayableRoom(GameSession s) =>
        CurrentPlayer(s) && s.Phase == "Dungeon" && s.DungeonId != 0 && s.MapId != 0 && !s.PlayerDead;

    private async Task BuyEmergencyCubeAsync(Stream stream, GameSession s, byte[] body)
    {
        var before = s.Selected;
        CharStore.NpcBuyResult? result = null;
        string reason = "应急晶块商店只能在副本房间内、角色存活时使用。";
        uint item = BitConverter.ToUInt32(body, 0), quantity = BitConverter.ToUInt32(body, 4);
        if (InPlayableRoom(s) && before != null)
        {
            if (GoodsReplay(s, before.Id, 21, body)) reason = "该笔购买已处理，未重复扣款。";
            else result = _store.BuyEmergencyCube(before, item, quantity, out reason);
        }
        if (result == null)
        {
            await SendAsync(stream, s, 1, 21, new byte[] { 0, 4, 0 }, "emergency-cube-denied21");
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream, s, reason);
            return;
        }
        GoodsReplay(s, before!.Id, 21, body, true);
        ApplyTicketRow(s, result.Row);
        var ack = new List<byte> { 1 };
        Wire.PutU32(ack, (uint)CharStore.GetGold(result.Row));
        Wire.PutU32(ack, 0);
        Wire.PutU32(ack, 0);
        Wire.PutU32(ack, (uint)CharStore.GetCera(result.Row));
        ack.AddRange(Packets.UpdateItem14(result.Slot, result.Item, result.Count,
            CharStore.GetUnsealed(result.Row), CharStore.GetDurability(result.Row)).AsSpan(3).ToArray());
        ack.Add(0);
        await SendAsync(stream, s, 1, 21, ack.ToArray(), "emergency-cube21");
        await SendCraftChangesAsync(stream, s, before);
        await SendAsync(stream, s, 0, 14, Packets.GoldWallet14((uint)CharStore.GetGold(result.Row)), "emergency-cube-gold14");
    }

    // 成功回覆：1、列表 U8、格號 U16、U32 零。
    private static byte[] ItemLockAck(int slot)
    {
        var body = new List<byte> { 1, 0 };
        Wire.PutU16(body, (ushort)slot);
        Wire.PutU32(body, 0);
        return body.ToArray();
    }

    // N251：U16 數量，每列為列表 U8、格號 U16、狀態 U8；尾端補零到 8 的倍數。
    private static byte[] ItemLockStates(IReadOnlyCollection<int> slots, byte state)
    {
        var body = new List<byte>();
        Wire.PutU16(body, (ushort)slots.Count);
        foreach (int slot in slots)
        {
            body.Add(0);
            Wire.PutU16(body, (ushort)slot);
            body.Add(state);
        }
        while (body.Count % 8 != 0) body.Add(0);
        return body.ToArray();
    }

    private async Task HandleItemLockAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        if (body.Length != (op == 268 ? 16 : 8) || body.AsSpan(3).IndexOfAnyExcept((byte)0) >= 0)
        {
            _log.Write($"DIAG item-lock op={op} unexpected body={Convert.ToHexString(body)}");
            return;
        }
        bool position = op is 705 or 706;
        int slot = BitConverter.ToUInt16(body, 1);
        var row = s.Selected;
        if (!CurrentPlayer(s) || row == null || !(s.Phase == "Town" || InPlayableRoom(s))) return;
        if (body[0] != 0)
        {
            await ActivityFeedbackAsync(stream, s, "目前只能锁定背包内的装备或道具，请先卸下再锁定。");
            return;
        }
        // C267 在已上鎖時代表解鎖；C268 與 C706 只解鎖。
        bool locked = op == 705 || op == 267 && !CharStore.ItemLocks(row, false).Contains(slot);
        var saved = _store.SetItemLock(row, slot, position, locked);
        if (saved == null)
        {
            await ActivityFeedbackAsync(stream, s, "这个格子无法锁定，请选择背包内的装备或道具。");
            return;
        }
        ApplyTicketRow(s, saved);
        ushort reply = position ? (locked ? (ushort)705 : (ushort)706) : (locked ? (ushort)267 : (ushort)268);
        await SendAsync(stream, s, 1, reply, ItemLockAck(slot), "item-lock" + reply);
        if (!position)
            await SendAsync(stream, s, 0, 251, ItemLockStates(new[] { slot }, (byte)(locked ? 1 : 0)), "item-lock251");
    }

    // N13 會重建客戶端背包物件，鎖定圖示要在本次請求結束前補回。
    private async Task RestoreItemLocksAsync(Stream stream, GameSession s)
    {
        s.ItemLockRestorePending = false;
        if (s.Selected is not { } row) return;
        var gear = CharStore.ItemLocks(row, false);
        if (gear.Count != 0) await SendAsync(stream, s, 0, 251, ItemLockStates(gear, 1), "item-lock-restore251");
        foreach (int slot in CharStore.ItemLocks(row, true))
            await SendAsync(stream, s, 1, 705, ItemLockAck(slot), "item-lock-restore705");
        // ALT 鎖位（inventory_position_pins）：N13/N14 row 無此欄位，
        // 逐格重送 ACK705 成功格式 [1,list,slotU16] 補回圖示。
        foreach (var (list,slot) in _store.SavedPositionPins(row))
        {
            byte[] ack=[1,list,(byte)slot,(byte)(slot>>8)];
            await SendAsync(stream, s, 1, 705, ack, "position-pin-restore705");
        }
    }
}
