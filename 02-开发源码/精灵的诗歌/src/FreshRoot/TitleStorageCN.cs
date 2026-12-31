#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// FIX-0011. The book is a separate equipment container. Completing book
// quests and depositing physical items are separate operations.
public sealed partial class CharStore
{
    private const string ShelfKey="title_book_items";
    private const int TitlePart=17;
    internal static int ShelfBase(int tab) => 327680 + tab*256;

    internal static Dictionary<int,uint>? ReadShelf(CharRow row)
    {
        var json=ReadState(row.StateJson);
        if (!json.RootElement.TryGetProperty(ShelfKey,out var table)) return new();
        if (table.ValueKind!=JsonValueKind.Object) return null;
        var result=new Dictionary<int,uint>();
        foreach (var entry in table.EnumerateObject())
        {
            if (!int.TryParse(entry.Name,out int key) || key<ShelfBase(0) || key>=ShelfBase(5) ||
                entry.Value.ValueKind!=JsonValueKind.Number || !entry.Value.TryGetUInt32(out uint item) ||
                item==0 || WornSlotForEquipment(item)!=TitlePart ||
                !TitleBook.FitsPage((key-ShelfBase(0))/256,key%256,item) || !result.TryAdd(key,item))
                return null;
            // 称号簿也按装备自身的截止时间读取，取下、存放均不重新起算。
            if (GrowthGearExpired(json.RootElement,key,item)) result.Remove(key);
        }
        return result;
    }

    internal CharRow? MoveTitle(CharRow row, bool deposit, int kind, ref int slot, uint item, int tab, int cell, out int returned)
    {
        returned=-1;
        if (kind is not (0 or 3) || tab is <0 or >4 || cell is <0 or >=256 ||
            item is 0 or uint.MaxValue || WornSlotForEquipment(item)!=TitlePart ||
            !TitleBook.FitsPage(tab,cell,item)) return null;
        var shelf=ReadShelf(row);
        if (shelf==null) return null;
        int key=ShelfBase(tab)+cell;
        uint stored=shelf.GetValueOrDefault(key);
        var started=DateTimeOffset.UtcNow;
        var bag=GetInventory(row);
        var worn=GetEquipment(row).ToList();
        var state=JsonNode.Parse(row.StateJson)!.AsObject();
        uint carried;
        int location;
        if (kind==0)
        {
            if (!deposit && slot==-1) slot=FreeEquipmentSlot(row);
            if (slot<3 || slot>40+GetExpansionExtraSlots(row)) return null;
            location=slot;
            var match=bag.Where(i=>i.Slot==location).ToList();
            if (match.Count>1 || match.Any(i=>i.Count!=1 || i.ItemId is <=0 or >=uint.MaxValue))
                return null;
            carried=(uint)match.FirstOrDefault().ItemId;
            bag.RemoveAll(i=>i.Slot==location);
            if (stored!=0) bag.Add((location,stored,1));
        }
        else
        {
            int actor=ActorSlotForEquipSlot(TitlePart);
            if (slot!=actor && slot!=TitlePart || worn.Count(i=>i.EquipSlot==TitlePart)>1) return null;
            slot=actor;
            location=65536+TitlePart;
            carried=worn.FirstOrDefault(i=>i.EquipSlot==TitlePart).ItemId;
            if (stored!=0 && (!CanPutOn(row,stored,TitlePart) || SecondMyth(worn,stored,TitlePart) ||
                (EquipmentMetadata.Rarity(stored)==5 && GetWornTalismans(row).Count>0))) return null;
            worn.RemoveAll(i=>i.EquipSlot==TitlePart);
            if (stored!=0) worn.Add((TitlePart,stored));
        }
        if ((deposit ? carried : stored)!=item || carried==stored ||
            carried!=0 && WornSlotForEquipment(carried)!=TitlePart ||
            LockedForCraft(state,location) || LockedForCraft(state,key)) return null;

        // A fixed cell accepts only its own title. On a direct wear request
        // put the displaced physical title and all its records in a free bag slot.
        // The character revision is committed only once, after both moves validate.
        bool needsBag=carried!=0 && !TitleBook.FitsPage(tab,cell,carried);
        if (needsBag && (deposit || kind!=3 || (returned=FreeEquipmentSlot(row))<0)) return null;
        if (!TransferEquipmentRecords(state,row,location,key,stored!=0)) return null;
        if (kind==3)
        {
            if (AmalgamationCN.NeedsBinding(stored) && !MarkWornBinding(state,location,stored)) return null;
            if (AmalgamationCN.NeedsBinding(carried) && !MarkWornBinding(state,key,carried)) return null;
        }
        if (needsBag)
        {
            if (!TransferEquipmentRecords(state,row,returned,key,true)) return null;
            bag.Add((returned,carried,1));
        }
        if (carried==0 || needsBag) shelf.Remove(key);
        else shelf[key]=carried;
        if (shelf.Count==0) state.Remove(ShelfKey);
        else state[ShelfKey]=JsonSerializer.SerializeToNode(shelf);
        var next=state.ToJsonString();
        if (kind==3) next=WithEquipment(next,worn);
        if (kind==0 || needsBag) next=WithInventory(next,bag);
        var planned=row with { StateJson=next };
        if ((kind==0 || needsBag) && CrossedBagExpiry(row,started,bag) ||
            !GetInventory(planned).OrderBy(i=>i.Slot).SequenceEqual(bag.OrderBy(i=>i.Slot)) ||
            !GetEquipment(planned).OrderBy(i=>i.EquipSlot).SequenceEqual(worn.OrderBy(i=>i.EquipSlot)) ||
            ReadShelf(planned) is not {} after || !after.OrderBy(i=>i.Key).SequenceEqual(shelf.OrderBy(i=>i.Key)))
            return null;
        return CommitCharacterState(row,next);
    }
}

public static partial class Packets
{
    // DNF.exe 03078B90, 03078CA0..03078D2B. Each slot transmits the
    // 22-byte prefix, a counted 4-byte title option and a 4-byte deadline.
    internal static byte[] TitleShelf344(CharRow? row,int tab) => new TitlePages(row).Page(tab);

    // 仅在本次发给同一角色的连续五页中复用，不把角色状态缓存到会话或下一次请求。
    internal sealed class TitlePages(CharRow? row)
    {
        private readonly Dictionary<int,uint>? shelf=row==null ? null : CharStore.ReadShelf(row);
        private Dictionary<int,(byte Count,byte[] Ids,byte[] W1,byte[] W2)>? allSeals;
        private Dictionary<int,int>? allWear;
        private Dictionary<int,CharStore.CraftState>? craft;
        private Dictionary<int,CharStore.ChangeAbilityState>? options;

        internal byte[] Page(int tab)
        {
            int start=CharStore.ShelfBase(tab);
            var items=shelf?.Where(p=>p.Key>=start && p.Key<start+256).OrderBy(p=>p.Key).ToArray();
            int count=items?.Length??0;
            // 11 字节页头，每项依次写入 22 + 4 + 4 + 4 字节。
            var data=new List<byte>(11 + count * 34){0,0,0};
            Wire.PutU32(data,(uint)tab);
            Wire.PutU32(data,(uint)count);
            if (row==null || items==null || items.Length==0) return data.ToArray();
            var seals=(allSeals??=CharStore.GetUnsealed(row)).Where(p=>p.Key>=start && p.Key<start+256).ToDictionary(p=>p.Key-start,p=>p.Value);
            var wear=(allWear??=CharStore.GetDurability(row)).Where(p=>p.Key>=start && p.Key<start+256).ToDictionary(p=>p.Key-start,p=>p.Value);
            craft??=CharStore.GetCraftState(row);
            options??=CharStore.GetChangeAbility(row);
            foreach (var pair in items)
            {
                var update=UpdateItem14(pair.Key-start,pair.Value,1,seals,wear);
                ApplyCraftAttributes(update,3,pair.Key,craft,options);
                var core=update.AsSpan(3);
                data.AddRange(core.Slice(0,22));
                Wire.PutU32(data,4);
                data.AddRange(core.Slice(97,4));
                data.AddRange(core.Slice(56,4));
            }
            return data.ToArray();
        }
    }
}

public sealed partial class GameServer
{
    // 连点时客户端可能重报同一次穿脱，或在 C404 后紧跟从原空格发出的 C405。
    // 仅在正常操作已拒绝时核对刚刚提交的结果，不把空 ID 解释成新的穿戴请求。
    private static bool CompletedTitleMove(GameSession s, CharRow row, ushort op, uint item, int tab, int cell)
    {
        if (s.LastWornTitleMove is not {} last || Environment.TickCount64-last.Tick>2000 ||
            !last.After.TryGetTarget(out var committed) || !ReferenceEquals(row,committed) ||
            last.Tab!=tab || last.Cell!=cell || (item!=0 && last.Item!=item) ||
            (op!=last.Op && !(last.Op==404 && op==405 && item==0))) return false;

        var shelf=CharStore.ReadShelf(row);
        if (shelf==null) return false;
        uint stored=shelf.GetValueOrDefault(CharStore.ShelfBase(tab)+cell);
        uint worn=CharStore.GetEquipment(row).FirstOrDefault(i=>i.EquipSlot==17).ItemId;
        return last.Op==404 ? stored==last.Item && worn==0 : worn==last.Item && stored==0;
    }

    private async Task SendWornTitleSlotAsync(Stream stream, GameSession s, CharRow row, int slot)
    {
        var title=CharStore.GetEquipment(row).FirstOrDefault(i=>i.EquipSlot==17);
        var update=Packets.WornUpdate14(slot,17,title.ItemId,CharStore.GetUnsealed(row),CharStore.GetDurability(row),row);
        if (title.ItemId!=0)
            Packets.ApplyCraftAttributes(update,3,65536+17,CharStore.GetCraftState(row),CharStore.GetChangeAbility(row));
        await SendAsync(stream,s,0,14,update,"title-book-wear");
    }

    private async Task MoveTitleAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        // 036BAFFB (bag) and 036B610A (worn) carry the expected source ID.
        // The client reads the four coordinates only on success.
        int kind=body.Length==20 ? BitConverter.ToInt32(body,0) : -1;
        int slot=body.Length==20 ? BitConverter.ToInt32(body,4) : -1;
        uint item=body.Length==20 ? BitConverter.ToUInt32(body,8) : 0;
        int tab=body.Length==20 ? BitConverter.ToInt32(body,12) : -1;
        int cell=body.Length==20 ? BitConverter.ToInt32(body,16) : -1;
        var before=s.Selected;
        int returned=-1;
        bool wornRequest=kind==3 && slot==13;
        bool eligible=before!=null && s.Phase=="Town" && CurrentPlayer(s);
        var after=eligible ? _store.MoveTitle(before!,op==404,kind,ref slot,item,tab,cell,out returned) : null;
        if (after==null)
        {
            // 03032920 的 2 号分支解除等待。重发成功会让客户端把称号再交换一次。
            bool repeated=eligible && wornRequest && CompletedTitleMove(s,before!,op,item,tab,cell);
            var failure=new List<byte>(Packets.Fail(repeated ? (byte)2 : (byte)20));
            Wire.PutU32(failure,kind==3 ? 3u : 0u);
            Wire.PutU32(failure,tab is >=0 and <5 ? (uint)tab : 0u);
            await SendAsync(stream,s,1,op,failure.ToArray(),repeated ? "title-book-repeat" : "title-book-denied");
            if (repeated)
            {
                await SendWornTitleSlotAsync(stream,s,before!,slot);
                await SendAsync(stream,s,0,344,Packets.TitleShelf344(before,tab),"title-book-page");
            }
            return;
        }
        ApplyTicketRow(s,after);
        s.LastWornTitleMove=wornRequest
            ? (new WeakReference<CharRow>(after),op,tab,cell,item,Environment.TickCount64) : null;
        var result=new List<byte>{1};
        foreach (int value in new[]{kind,slot,tab,cell}) Wire.PutU32(result,(uint)value);
        await SendAsync(stream,s,1,op,result.ToArray(),"title-book-move");
        if (kind==0 || returned>=0)
        {
            int bagSlot=kind==0 ? slot : returned;
            var held=CharStore.GetInventory(after).FirstOrDefault(i=>i.Slot==bagSlot);
            var update=Packets.UpdateItem14(bagSlot,held.ItemId==0 ? uint.MaxValue : held.ItemId,
                held.Count,CharStore.GetUnsealed(after),CharStore.GetDurability(after));
            if (held.ItemId!=0)
                Packets.ApplyCraftAttributes(update,3,bagSlot,CharStore.GetCraftState(after),CharStore.GetChangeAbility(after));
            await SendAsync(stream,s,0,14,update,"title-book-bag");
        }
        if (kind==3)
        {
            await SendWornTitleSlotAsync(stream,s,after,slot);
            await SendAsync(stream,s,0,2,UserInfo637For(s,2),"title-book-worn");
            await SendAsync(stream,s,0,2,TownUserInfo549For(s),"title-book-appearance");
        }
        await SendAsync(stream,s,0,344,Packets.TitleShelf344(after,tab),"title-book-page");
    }
}
