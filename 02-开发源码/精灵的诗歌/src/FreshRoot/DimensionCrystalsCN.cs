#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // An explicit drag can bank a loose physical stack. Never mint a second
    // stack, consume an unrelated item in the destination or scan on login.
    internal CharRow? BankDimensionCrystals(CharRow row,ushort source,byte list,ushort destination,
        uint requested,uint destinationItem)
    {
        const int id=490710480;
        int extra=GetExpansionExtraSlots(row);
        if (!(source is >=3 and <=8 || source>=65 && source<=96+extra ||
            source>=121 && source<=152+extra)) return null;
        var started=DateTimeOffset.UtcNow;
        var inventory=GetInventory(row);
        if (list==0)
        {
            if (destination<121 || destination>152+extra || destination==source ||
                destinationItem is not (0 or uint.MaxValue) || LockedInBag(row,destination) ||
                inventory.Any(i=>i.Slot==destination)) return null;
        }
        else if (list!=44 || destination!=Array.IndexOf(AradMaterials.DisplayIds,id) ||
            destinationItem is not (0 or uint.MaxValue or id)) return null;
        var held=inventory.FirstOrDefault(i=>i.Slot==source && i.ItemId==id);
        long quantity=requested==0 ? held.Count : requested;
        if (quantity is <=0 or >int.MaxValue || quantity>held.Count) return null;
        var root=PrepareBagRemoval(row,[(0u,source,id,quantity)],out var next);
        if (root==null || WriteReceivedItems(row,root.ToJsonString(),next) is not {} state ||
            CrossedBagExpiry(row,started,next)) return null;
        return CommitAdventureRewards(row,state,[(id,quantity)]);
    }
}

public sealed partial class GameServer
{
    private async Task MoveDimensionCrystalsAsync(Stream stream,GameSession s,byte[] body,
        ushort source,byte list,ushort destination,uint requested,uint destinationItem)
    {
        if (!CurrentPlayer(s) || s.Phase!="Town" || s.Selected is not {} row || row.AccountId!=s.Account ||
            GoodsReplay(s,row.Id,19,body) ||
            _store.BankDimensionCrystals(row,source,list,destination,requested,destinationItem) is not {} saved)
        {
            await SendAsync(stream,s,1,19,Packets.MoveItemspaceFail(2,0,list,490710480),"dimension-crystal-rejected");
            return;
        }
        GoodsReplay(s,row.Id,19,body,true);
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,19,Packets.MoveItemspaceAck(0,source,requested,list,destination),"dimension-crystal-bank");
        await SendItemMain13Async(stream,s);
        await RefreshMailMaterialsAsync(stream,s);
    }

    private async Task RefreshMailMaterialsAsync(Stream stream,GameSession s)
    {
        if (s.Selected is not {} row || s.Account!=row.AccountId) return;
        if (s.AdventureOwner==row.Id) await UpdateAdventureProgressAsync(stream,s);
        else await SendAsync(stream,s,0,13,Packets.AradInventory(_store.AdventureMaterials(row.AccountId)),
            "account-materials44");
    }
}
