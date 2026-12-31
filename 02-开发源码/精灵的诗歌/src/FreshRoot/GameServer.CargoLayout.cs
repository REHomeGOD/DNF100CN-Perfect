using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // ALT 固定的是整理时的位置。它不属于装备安全锁，不限制主动穿戴、消耗或移动。
    // 账号金库用 AccountCargoVirtual 和 FinishAccountCargoPlan 隔开同格个人金库。
    private const string PositionPins = "inventory_position_pins";
    private const int CargoBase = 131072;

    internal static JsonObject? ReadPositionPins(CharRow owner) =>
        owner.StateJson.Contains(PositionPins,StringComparison.Ordinal)
            ? JsonNode.Parse(owner.StateJson)?[PositionPins] as JsonObject : null;

    internal static bool PositionPinned(JsonObject? pins,int slot,long item) =>
        item>0 && pins?[slot.ToString()] is JsonValue value &&
        value.TryGetValue<long>(out long pinned) && pinned==item;

    // 041: N13/N14 的 153-byte row 沒有鎖位欄位（handler 0x3063230/
    // 0x3079580 全文不寫 item+0x583），重登只能在 N13 後逐格重送
    // ACK705 [1,list,slotU16]（handler 0x2ff0c60 寫 item+0x583=1）。
    // 只回報物品仍在原格且編號相符的鎖位。
    internal List<(byte List,int Slot)> SavedPositionPins(CharRow row)
    {
        var result=new List<(byte,int)>();
        var pins=ReadPositionPins(row);
        if (pins!=null)
        {
            var bag=GetInventory(row).Where(i=>i.ItemId>0&&i.Count>0)
                .ToDictionary(i=>i.Slot,i=>i.ItemId);
            var cargo=GetPersonalCargo(row).Where(i=>i.ItemId>0&&i.Count>0)
                .ToDictionary(i=>i.Slot,i=>i.ItemId);
            foreach (var pair in pins)
            {
                if (!int.TryParse(pair.Key,out int key)) continue;
                if (key is >=9 and <=360 && bag.TryGetValue(key,out long item) &&
                    PositionPinned(pins,key,item)) result.Add((0,key));
                else if (key>=CargoBase && key<CargoBase+65536 &&
                    cargo.TryGetValue(key-CargoBase,out long held) &&
                    PositionPinned(pins,key,held)) result.Add((2,key-CargoBase));
            }
        }
        var snapshot=AccountCargoSnapshot(row.AccountId);
        var shared=AccountCargoVirtual(row,snapshot);
        var sharedPins=ReadPositionPins(shared);
        if (sharedPins!=null)
        {
            var cargo=GetPersonalCargo(shared).Where(i=>i.ItemId>0&&i.Count>0)
                .ToDictionary(i=>i.Slot,i=>i.ItemId);
            foreach (var pair in sharedPins)
                if (int.TryParse(pair.Key,out int key) && key>=CargoBase &&
                    key<CargoBase+65536 &&
                    cargo.TryGetValue(key-CargoBase,out long held) &&
                    PositionPinned(sharedPins,key,held))
                    result.Add((12,key-CargoBase));
        }
        return result.Distinct().OrderBy(p=>p.Item1).ThenBy(p=>p.Item2).ToList();
    }

    private static void SetPositionPin(JsonObject root,int slot,long item)
    {
        if (item>0 && slot is >=9 and <=360 or >=CargoBase and <196608)
            (root[PositionPins] ??= new JsonObject())[slot.ToString()]=item;
        else if (root[PositionPins] is JsonObject pins)
        {
            pins.Remove(slot.ToString());
            if (pins.Count==0) root.Remove(PositionPins);
        }
    }

    // 所有背包/仓库重写都清理移除、用尽和换成另一件物品的格。新入格不继承旧图标。
    private static void TrimPositionPins(JsonObject root,IEnumerable<(int Slot,long ItemId,long Count)> items,int offset)
    {
        if (root[PositionPins] is not JsonObject pins || pins.Count==0) return;
        var remove=pins.Select(p=>p.Key).Where(k=>int.TryParse(k,out int n) && n>=offset && n<offset+65536).ToHashSet();
        if (remove.Count==0) return;
        foreach (var item in items)
            if (item.Count>0 && PositionPinned(pins,offset+item.Slot,item.ItemId))
                remove.Remove((offset+item.Slot).ToString());
        foreach (var key in remove) pins.Remove(key);
        if (pins.Count==0) root.Remove(PositionPins);
    }

    // C19 手动换位时标记跟随实物。拆分保留原堆标记，整堆并入保留任一堆的标记。
    // 本版 03016FF8/0301701B 将放到快捷栏的标记清零。
    private static void MovePositionPins(JsonObject before,JsonObject after,int from,long item,
        int to,long other,bool merge,bool remaining)
    {
        if (before[PositionPins] is not JsonObject pins || pins.Count==0) return;
        bool moving=PositionPinned(pins,from,item), target=PositionPinned(pins,to,other);
        // 目标格原有的同编号限期物品可能已到期，不能把它的状态带给这次移入的新实物。
        if (!moving && !target)
        {
            SetPositionPin(after,from,0);
            SetPositionPin(after,to,0);
            return;
        }
        if (merge)
        {
            SetPositionPin(after,from,remaining && moving ? item : 0);
            SetPositionPin(after,to,target || moving && !remaining ? item : 0);
        }
        else
        {
            SetPositionPin(after,from,target ? other : 0);
            SetPositionPin(after,to,moving ? item : 0);
        }
    }

    // 026 adaptation: 1.4 base helpers (InventoryRepackCN) do not exist here;
    // equivalent checks against our per-slot attribute maps.
    private static bool RepackSlot(JsonObject root,int key) =>
        !new[]{"unsealed","durability","equipment_craft","change_ability",AdventureExpiry}
            .Any(name=>root[name] is JsonObject attrs && attrs.ContainsKey(key.ToString()));
    private static long MoveStackCapacity(long item) => StackCapacity(item);
    private static uint BagMergeCount(CharRow owner,long item,int from,long have,int to,long held)
    {
        long room=MoveStackCapacity(item)-held;
        return room<=0 ? 0 : (uint)Math.Min(have,room);
    }
    private static bool SetCargoRows(JsonObject root,IEnumerable<(int Slot,long ItemId,long Count)> items)
    {
        root["personal_cargo_items"]=new JsonArray(items
            .Select(i=>(JsonNode)new JsonArray(i.Slot,i.ItemId,i.Count)).ToArray());
        return true;
    }

    internal CharRow? PinInventoryPosition(CharRow expected,byte list,int slot,bool enabled)
    {
        if (list is not (0 or 2 or 12)) return null;
        var snapshot=list==12 ? AccountCargoSnapshot(expected.AccountId) : null;
        var owner=snapshot==null ? expected : AccountCargoVirtual(expected,snapshot);
        if (list==0 ? slot is <9 or >360 :
            slot<0 || slot>=(snapshot==null ? GetCargoCapacity(owner) : snapshot["Capacity"]?.GetValue<int>()??0))
            return null;
        var items=list==0 ? GetInventory(owner) : GetPersonalCargo(owner);
        int i=FindUniqueBagSlot(items,slot);
        if (i<0 || items[i].ItemId<=0 || items[i].Count<=0 ||
            list==0 && enabled && !AllowedBagPosition(owner,items[i].ItemId,slot)) return null;
        var root=JsonNode.Parse(owner.StateJson)!.AsObject();
        if (root[PositionPins] is not (null or JsonObject)) return null;
        int key=list==0 ? slot : CargoBase+slot;
        // 原生换格后可能补发一次 C705。它是设置值，不是翻转。
        SetPositionPin(root,key,enabled ? items[i].ItemId : 0);
        var state=root.ToJsonString();
        return snapshot==null ? CommitCharacterState(expected,state) :
            FinishAccountCargoPlan(expected,snapshot,(state,slot)).Row;
    }

    internal CharRow? ArrangeCargo(CharRow expected,bool account,int source,uint sourceItem,
        int target,uint targetItem,uint count,out uint moved)
    {
        moved=0;
        // 同倉 C19 整格交換也會先寫放下的空格，再寫原物品格。
        // 只在數量為零時調整計劃方向。後面仍要確認空格、物品實例和兩端的鎖，回執沿用原順序。
        if (sourceItem==0 && count==0 && targetItem is >0 and <uint.MaxValue)
        {
            (source,target)=(target,source);
            (sourceItem,targetItem)=(targetItem,sourceItem);
        }
        if (source==target || source<0 || target<0 || sourceItem is 0 or uint.MaxValue) return null;
        var started=DateTimeOffset.UtcNow;
        var snapshot=account ? AccountCargoSnapshot(expected.AccountId) : null;
        int capacity=snapshot==null ? GetCargoCapacity(expected) : snapshot["Capacity"]?.GetValue<int>()??0;
        if (source>=capacity || target>=capacity) return null;
        var owner=snapshot==null ? expected : AccountCargoVirtual(expected,snapshot);
        var root=JsonNode.Parse(owner.StateJson)!.AsObject();
        var items=ReadPersonalCargo(root);
        if (items.Select(i=>i.Slot).Distinct().Count()!=items.Count) return null;
        var a=items.FirstOrDefault(i=>i.Slot==source);
        var b=items.FirstOrDefault(i=>i.Slot==target);
        int from=CargoBase+source,to=CargoBase+target;
        if (a.ItemId!=sourceItem || a.Count<=0 || count>a.Count ||
            b.ItemId!=(targetItem==uint.MaxValue ? 0 : targetItem) ||
            items.Any(i=>i.Slot==target && (i.ItemId<=0 || i.Count<=0)) ||
            LockedForCraft(root,from) || LockedForCraft(root,to)) return null;
        bool single=SeparateCopies(a.ItemId) || RankedCard(owner,from,a.ItemId);
        bool otherSingle=b.ItemId!=0 && (SeparateCopies(b.ItemId) || RankedCard(owner,to,b.ItemId));
        if ((single && a.Count!=1) || (otherSingle && b.Count!=1)) return null;
        bool same=a.ItemId==b.ItemId;
        // 同号装备、已升级卡片按单件换位，绝不把两份打造并成一份。
        bool merge=same && !single && !otherSingle;
        bool split=count>0 && count<a.Count;
        if (split && b.ItemId!=0 && !merge) return null;
        var mapping=new Dictionary<int,int>();
        var result=items.Where(i=>i.Slot!=source && i.Slot!=target).ToList();
        bool remains=false;
        if (merge || split)
        {
            if (VoucherDays(a.ItemId)>0 || !SharedStone(a.ItemId) &&
                (!RepackSlot(root,from) || !RepackSlot(root,to))) return null;
            if (merge && count==0) count=BagMergeCount(owner,a.ItemId,from,a.Count,to,b.Count);
            if (count==0 || count>a.Count || b.Count>MoveStackCapacity(a.ItemId)-count) return null;
            remains=count<a.Count;
            if (remains) result.Add((source,a.ItemId,a.Count-count));
            result.Add((target,a.ItemId,b.Count+count));
            moved=count;
        }
        else
        {
            result.Add((target,a.ItemId,a.Count));
            mapping.Add(from,to);
            if (b.ItemId>0)
            {
                result.Add((source,b.ItemId,b.Count));
                mapping.Add(to,from);
            }
            moved=b.ItemId>0 ? 0 : count;
        }
        var before=JsonNode.Parse(owner.StateJson)!.AsObject();
        if (!SetCargoRows(root,result.OrderBy(i=>i.Slot)) ||
            mapping.Count>0 && !MoveSortedAttributes(owner,root,mapping)) return null;
        MovePositionPins(before,root,from,a.ItemId,to,b.ItemId,merge || split,remains);
        string? state=root.ToJsonString();
        if (mapping.Count>0) state=MoveAdventureTimes(owner,state,mapping);
        else if (SharedStone(a.ItemId)) state=MoveStoneCount(owner,state,from,to,remains,b.ItemId>0,a.ItemId);
        if (state==null || CrossedInventoryReset(started,DateTimeOffset.UtcNow,result) ||
            !GetPersonalCargo(owner with{StateJson=state}).OrderBy(i=>i.Slot).SequenceEqual(result.OrderBy(i=>i.Slot)))
            return null;
        return snapshot==null ? CommitCharacterState(expected,state) :
            FinishAccountCargoPlan(expected,snapshot,(state,target)).Row;
    }
}

public sealed partial class GameServer
{
    // 本版 0437F1DD 取栏和格，0437F224/0437F20D 构造 705/706。
    // 02FF0C60/02FF0CC0 成功只读 u8 栏、u16 格，失败只读 u8 原因。
    private async Task HandlePositionPinAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        byte list=body.Length==3 ? body[0] : byte.MaxValue;
        bool allowed=CurrentPlayer(s) && (list switch
        {
            0 => s.Phase is "Town" or "Dungeon",
            2 => PersonalCargoAvailable(s),
            12 => s.Phase=="Town",
            _ => false
        });
        if (!allowed || GoodsReplay(s,s.Selected.Id,op,body) ||
            _store.PinInventoryPosition(s.Selected,list,BitConverter.ToUInt16(body,1),op==705) is not {} row)
        {
            await SendAsync(stream,s,1,op,[0,2],"position-pin-rejected");
            return;
        }
        GoodsReplay(s,row.Id,op,body,true);
        ApplyTicketRow(s,row);
        byte[] reply=[1,..body];
        await SendAsync(stream,s,1,op,reply,"position-pin");
        if (list==12) await RefreshAccountLayoutAsync(stream,s,false);
    }

    private async Task RefreshAccountLayoutAsync(Stream stream,GameSession s,bool includeSelf)
    {
        if (includeSelf) await SendAsync(stream,s,0,13,AccountCargo13(s),"account-layout13");
        foreach (var other in _online.Values.Where(v=>v!=s && CurrentPlayer(v) &&
                     v.Account==s.Account && v.Phase=="Town").ToArray())
            await SendToSessionAsync(other,0,13,AccountCargo13(other),"account-layout-shared13");
    }

    // 036BAF60 → 036BB16E 的同仓拖动会带两格的编号，036C5E1B 也可带合并数量。
    private async Task RefreshDeniedCargoAsync(Stream stream,GameSession s,bool personal)
    {
        if (s.Selected==null) return;
        if (personal) await SendAsync(stream,s,0,13,Packets.PersonalCargo13(s.Selected),"cargo-denied13");
        else await SendAsync(stream,s,0,13,AccountCargo13(s),"account-cargo-denied13");
    }

    private async Task HandleCargoLayoutAsync(Stream stream,GameSession s,byte[] body)
    {
        bool account=body[0]==12;
        int source=BitConverter.ToUInt16(body,1),target=BitConverter.ToUInt16(body,12);
        uint item=BitConverter.ToUInt32(body,3),count=BitConverter.ToUInt32(body,7);
        if (!CurrentPlayer(s) || !(account ? s.Phase=="Town" : PersonalCargoAvailable(s)) ||
            GoodsReplay(s,s.Selected.Id,19,body) ||
            _store.ArrangeCargo(s.Selected,account,source,item,target,BitConverter.ToUInt32(body,14),
                count,out uint moved) is not {} row)
        {
            await SendAsync(stream,s,1,19,Packets.MoveItemspaceFail(2,body[0],body[11],item),"cargo-layout-rejected19");
            await RefreshDeniedCargoAsync(stream,s,!account);
            return;
        }
        GoodsReplay(s,row.Id,19,body,true);
        ApplyTicketRow(s,row);
        await SendAsync(stream,s,1,19,CargoMoveReceipt(body,moved,target),"cargo-layout19");
        if (account) await RefreshAccountLayoutAsync(stream,s,true);
        else await SendAsync(stream,s,0,13,Packets.PersonalCargo13(row),"cargo-layout13");
    }
}
