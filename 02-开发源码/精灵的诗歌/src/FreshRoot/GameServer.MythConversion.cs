#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Both rows are checked against the same before-image. Neither the
    // opening click nor a rejected conversion is allowed to consume a ticket.
    internal CharRow? ConvertFestivalMyth(CharRow row,int slot,uint input,int payment,long ticket)
    {
        var started=DateTimeOffset.UtcNow;
        if (PostgresUp || slot==payment || row.Level<1 || !MythConversion.Supports(ticket) ||
            !AllowedBagPosition(row,input,slot) ||
            !AllowedBagPosition(row,ticket,payment) || LockedInBag(row,payment) || LockedInBag(row,slot) ||
            !EquipmentAdjustments.Data.Value.Myth.ContainsKey(input) ||
            PcRoomRental.IsRental(input) || PrivilegeRentals.Contains(input) ||
            !GetInventory(row).Any(i=>i.Slot==slot && i.ItemId==input && i.Count==1))
            return null;
        if (GetCraftState(row).TryGetValue(slot,out var old) &&
            (old.Item!=input || old.GrowthUntil!=0 || old.NoEpicExchange || old.Fusion!=null ||
             old.PrivilegeLease!=0 || old.PurifiedSoul || old.NoDisassembly)) return null;
        // Refuse any active binding unable to survive a replacement. The
        // two inventory rows, original affixes and durability change together.
        var root=PrepareBagRemoval(row,[(0u,slot,input,1L),(0u,payment,ticket,1L)],out var bag);
        if (root==null) return null;
        uint output=MythConversion.Draw(input);
        if (output==0 || output==input || !AllowedBagPosition(row,output,slot) ||
            EquipmentMetadata.Rarity(output)!=7) return null;
        bag.Add((slot,output,1L));
        // The same receipt path as a drop creates the new item's options.
        var clean=WriteReceivedItems(row,root.ToJsonString(),bag);
        if (clean==null || CrossedBagExpiry(row,started,bag)) return null;
        var staged=row with {StateJson=clean};
        if (!GetInventory(staged).OrderBy(i=>i.Slot).SequenceEqual(bag.OrderBy(i=>i.Slot)) ||
            !GetCraftState(staged).TryGetValue(slot,out var next) || next.Item!=output ||
            next.Myth.Length!=10 || next!=new CraftState(output,Myth:next.Myth) ||
            GetChangeAbility(staged).ContainsKey(slot)) return null;
        return CommitCharacterState(row,clean);
    }
}

public sealed partial class GameServer
{
    // The native slot and material are distinct. Only inventory list 0
    // belongs to the ordinary equipment bag. Selection is not payment.
    private async Task ConvertMythAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length!=9 || body[0]!=0 || !PurgatoryTown(s) ||
            s.Selected is not {} before || GoodsReplay(s,before.Id,1908,body))
        {
            await SendAsync(stream,s,1,1908,Packets.Fail(19),"myth-invalid1908");
            return;
        }
        ushort slot=BitConverter.ToUInt16(body,1), pay=BitConverter.ToUInt16(body,7);
        uint input=BitConverter.ToUInt32(body,3);
        // 确认只提供材料格。各凭证的输出表相同，开关和扣除按该格实物判断。
        long ticket=CharStore.GetInventory(before).FirstOrDefault(i=>i.Slot==pay && i.Count>0).ItemId;
        var saved=MythConversion.Supports(ticket) && SupplySlotAvailable(s,pay)
            ? _store.ConvertFestivalMyth(before,slot,input,pay,ticket) : null;
        if (saved==null)
        {
            await SendAsync(stream,s,1,1908,Packets.Fail(19),"myth-unavailable1908");
            await ActivityFeedbackAsync(stream,s,"神话变换 · 请核对活动、凭证和可变换的未锁定装备，未扣凭证");
            return;
        }
        GoodsReplay(s,before.Id,1908,body,true);
        ApplyTicketRow(s,saved);
        // The result window looks up the item in this location immediately.
        await SendCraftChangesAsync(stream,s,before);
        // 03029622 reads list:u8, 0302962C reads slot:u16 immediately
        // after it. C1937 has a separate i32 status, C1908 does not.
        byte[] reply=[1,0,..BitConverter.GetBytes(slot)];
        await SendAsync(stream,s,1,1908,reply,"myth-replaced1908");
    }
}
