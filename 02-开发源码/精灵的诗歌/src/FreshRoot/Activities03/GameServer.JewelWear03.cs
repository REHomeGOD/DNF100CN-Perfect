#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Only the ordinary equipment slots can host a temporary card or amplification.
    // A missing durability key means full. A zero on an indestructible item is not a break.
    private static int BrokenWearMask03(CharRow row)
    {
        var life=CharStore.GetDurability(row);
        int mask=0;
        foreach (var (part,item) in CharStore.GetEquipment(row))
            if (part is >=11 and <=23 && item is >0 and <=int.MaxValue &&
                life.TryGetValue(65536+part,out int left) && left<=0 && RepairCatalog.MaxDurability((int)item)>0)
                mask|=1<<part;
        return mask;
    }

    // Run after the C48 acknowledgement and any automatic repair. Never send a
    // pre-decrement N14 or roll durability again for a hit, a death or a room change.
    private async Task RefreshRepairedLayers03Async(Stream stream,GameSession s,CharRow before)
    {
        if (s.Phase!="Dungeon" || s.PlayerDead || s.Selected is not {} row ||
            row.Id!=before.Id || row.AccountId!=before.AccountId || !CurrentPlayer(s) ||
            !_clocks03.TryGetValue(s,out var clock) || clock.Character!=row.Id ||
            (clock.BattleJewel==null && s.ElfRing==null && s.BlackCrow is not {FollowerBuffs:1})) return;
        int changed=BrokenWearMask03(before)^BrokenWearMask03(row);
        if (changed==0 || s.DungeonEnteredAt==default || s.DungeonId==0) return;
        // If the last carrier broke, the following repair can make the first one usable again.
        clock.BattleJewel??=new(s.DungeonEnteredAt.UtcTicks,0);
        await RefreshJewelBattle03Async(stream,s,clock,changed);
    }

    // BattleJewel describes N2. WornJewel records which positions we have also
    // synchronized to the owner's worn list. A peer profile never updates that list.
    private async Task SyncJewelWorn03Async(Stream stream,GameSession s,int alreadySent=0)
    {
        if (s.Selected is not {} row || !CurrentPlayer(s) ||
            !_clocks03.TryGetValue(s,out var clock) || clock.Character!=row.Id ||
            s.Phase is not ("Town" or "DungeonSelect" or "Dungeon")) return;
        var old=clock.WornJewel;
        var next=s.Phase=="Town" ? null : clock.BattleJewel;
        if (next!=null && next.Entry!=s.DungeonEnteredAt.UtcTicks || old==next) return;

        static int Position(JewelLayer03? layer) =>
            layer!=null && layer.Key-65536 is >=11 and <=23 ? 1<<(layer.Key-65536) : 0;
        bool reset=old?.Entry!=next?.Entry || old?.Set!=next?.Set;
        int prior=old?.Boosts??0, current=next?.Boosts??0;
        int mask=reset ? prior|current : prior^current;
        if (reset || old?.Layer!=next?.Layer)
            mask|=Position(old?.Layer)|Position(next?.Layer);
        if (reset || old?.Follower!=next?.Follower)
            mask|=Position(old?.Follower)|Position(next?.Follower);
        mask&=~alreadySent;
        if (mask!=0)
        {
            // Rebuild from the current item, even for a removed layer. ProjectCraftPacket
            // applies the current temporary attributes once. Never reuse the former item.
            int[] slots=Enumerable.Range(11,13).Where(p=>(mask & (1<<p))!=0)
                .Select(CharStore.ActorSlotForEquipSlot).OrderBy(a=>a).ToArray();
            await SendAsync(stream,s,0,14,Packets.WornPositions14(row,slots),"jewel-worn-positions14");
        }
        if (s.Selected==row && CurrentPlayer(s)) clock.WornJewel=next;
    }
}