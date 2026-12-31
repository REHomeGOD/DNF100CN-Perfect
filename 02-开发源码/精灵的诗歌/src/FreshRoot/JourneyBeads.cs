#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static class DirectBeads
{
    // World Tree's Whisper. The original 65 scripts restrict use to the
    // two trade variants of the same title, not every item in slot 17.
    private static uint ForestCard(long id)=>id switch
    {
        >=490710745 and <=490710807 => (uint)(490706080+id-490710745),
        490710840 or 490710841 => (uint)id+2,
        _ => 0
    };
    internal static bool TargetAllowed(long id,long gear) =>
        // These New Year cards exclude chronicle (code 5). Epic is 4,
        // legendary is 6, mythology is 7, so a numeric floor is insufficient.
        id is 490710442 or 490710443 or 490710444 or 490710446 or 490710447 or 490708033 or 490708037
            ? EquipmentMetadata.Rarity(gear) is 4 or 6 or 7
        : id is >=490015891 and <=490015894
            ? gear is >0 and <=uint.MaxValue && LevelShops.PalaceProduct(100000304,(uint)gear) is { Gear:true }
            : (ForestCard(id)==0 && TitleBeadsCN.Table(id)==0) || TitleBeadsCN.Target(gear);

    // CN100 Lindsay / Dorothy boxes 490023400..405. Each bead's STK names
    // its card. All twelve have a 10 second cooldown and no rarity floor.
    private static uint PalaceCard(long bead) => bead switch
    {
        490023375 => 490023374, 490023379 => 490023376, 490023380 => 490023377,
        490023381 => 490023378, 490023383 => 490023382, 490023385 => 490023384,
        490023387 => 490023386, 490023389 => 490023388, 490023391 => 490023390,
        490023393 => 490023392, 490023397 => 490023396, 490023399 => 490023398,
        _ => 0
    };

    internal static bool Active(long id) => ArenaShopCN.BeadCard(id)!=0 || id is >=490015891 and <=490015894 ||
        PalaceCard(id)!=0 || JourneySupplies.Beads.ContainsKey(id) ||
        ForestCard(id)!=0 || TitleBeadsCN.Table(id)!=0 || DirectBeadsCN.Fixed.ContainsKey(id) ||
        GiftBeadsCN.Fixed.ContainsKey(id) || RewardGapsCN.Beads.ContainsKey(id) || CashBeadsCN.Fixed.ContainsKey(id) || NeoDimensionCN.Beads.ContainsKey(id) || ModCatalog.Data.Beads.ContainsKey(id) ||
        BlackDiamondVending.Beads.ContainsKey(id);

    internal static CN100.Mods.ModRules.Bead? Find(long id)
    {
        // These four older beads share the 37 [bead limited usable item]
        // weapons on Dorothy's weapon tab. They specify no cooldown.
        if (id is >=490015891 and <=490015894)
            return new(id switch {490015891=>3600u,490015892=>3722u,490015893=>3604u,_=>3774u},1<<11,0,0);
        uint arena=ArenaShopCN.BeadCard(id);
        // The ten STK scripts have no cooldown or rarity restrictions.
        if (arena!=0) return new(arena,1<<11,0,0);
        uint palace=PalaceCard(id);
        // 490023374 is weapon-only and has no enchanter recipe.
        if (palace==490023374) return new(palace,1<<11,0,10000);
        if (palace!=0 && EnchantCards.Items.TryGetValue(palace,out var fromShop))
            return new(palace,fromShop.Slots,0,10000);
        if (DirectBeadsCN.Fixed.TryGetValue(id,out var fixedBead)) return fixedBead;
        if (GiftBeadsCN.Fixed.TryGetValue(id,out var giftBead)) return giftBead;
        if (RewardGapsCN.Beads.TryGetValue(id,out var rewardBead)) return rewardBead;
        if (CashBeadsCN.Fixed.TryGetValue(id,out var cashBead)) return cashBead;
        // Random title beads select a table and sequence, never a card ID.
        if (TitleBeadsCN.Table(id)!=0) return new(0,1<<17,0,0);
        uint card=ForestCard(id);
        if (card!=0) return new(card,1<<17,0,0);
        if (NeoDimensionCN.Beads.TryGetValue(id,out uint key) &&
            EnchantCards.Items.TryGetValue(key,out var spec) && spec.Slots!=0)
            return new(key,spec.Slots,0,0);
        if(JourneySupplies.Beads.TryGetValue(id,out var native))
            return new(native.Card,native.Parts,0,10000);
        // 高級售貨機會抽到的一般怪物寶珠，沒有其他專用表時使用。
        if(!ModCatalog.Data.Beads.ContainsKey(id) && BlackDiamondVending.Beads.TryGetValue(id,out var vended)) return vended;
        return ModCatalog.Data.Beads.TryGetValue(id,out var added) && added.Card!=0 &&
            added.Parts!=0 && added.CoolTime is >=0 and <=86400000 &&
            added.MinRarity is >=0 and <=7 && ModCatalog.ShowCard(added.Card) ? added : null;
    }
}

public sealed partial class CharStore
{
    // Use the same slot mapping, craft metadata and receipt as other
    // equipment actions. A direct bead has no enchanter profession costs.
    internal CharRow? ApplyJourneyBead(CharRow row,ushort source,long item,byte list,ushort target)
    {
        if (row.Level<1 || list is not (0 or 3) ||
            DirectBeads.Find(item) is not {} bead) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var bag=GetInventory(row);
        if (!CraftBagRow(row,root,bag,source,item)) return null;
        int key=target;
        int part;
        long equipment;
        if (list==3)
        {
            part=InternalSlotForActorSlot(target);
            if (part is <11 or >23 || ActorSlotForEquipSlot(part)!=target) return null;
            key=65536+part;
            var worn=GetEquipment(row).Where(x=>x.EquipSlot==part).ToArray();
            if (worn.Length!=1 || LockedForCraft(root,key)) return null;
            equipment=worn[0].ItemId;
            if (EquipmentMetadata.WornSlot(equipment)!=part) return null;
        }
        else
        {
            if (target==source || target<9 || target>40+GetExpansionExtraSlots(row)) return null;
            var gear=bag.FirstOrDefault(x=>x.Slot==target);
            if (gear.Count!=1 || !CraftBagRow(row,root,bag,target,gear.ItemId)) return null;
            equipment=gear.ItemId;
            part=EquipmentMetadata.WornSlot(equipment);
        }
        if (!DirectBeads.TargetAllowed(item,equipment) || !EnchantCards.AllowedRarity(bead.Card,equipment) ||
            part is <11 or >23 || (bead.Parts & (1<<part))==0 ||
            (bead.MinRarity>0 && EquipmentMetadata.Rarity(equipment)<bead.MinRarity)) return null;
        var prev=GetCraftState(row).GetValueOrDefault(key)??new CraftState(equipment);
        int table=TitleBeadsCN.Table(item);
        if (!WeaponCraftCN.AllowEnchant(equipment) || prev.Item!=equipment || prev.GrowthUntil!=0 || prev.Type>=128 ||
            table==0 && prev.EnchantCard==bead.Card || !ConsumeCraft(bag,source,item,1)) return null;
        if (!bag.Any(x=>x.Slot==source) && !ClearBagPosition(root,row,source,false)) return null;
        if ((root["equipment_craft"]??=new JsonObject()) is not JsonObject records) return null;
        // Repeated draws remain possible and use the full original weight table.
        // The two native enchantment formats replace one another atomically.
        uint title=table==0?0u:TitleBeadsCN.Roll(table,row);
        if (records[key.ToString()] is JsonObject old)
        {
            old[nameof(CraftState.EnchantCard)]=bead.Card;
            old[nameof(CraftState.EnchantStage)]=0;
            if (title!=0) old[nameof(CraftState.TitleEnchant)]=title;
            else old.Remove(nameof(CraftState.TitleEnchant));
        }
        else records[key.ToString()]=JsonSerializer.SerializeToNode(prev with {EnchantCard=bead.Card,EnchantStage=0,TitleEnchant=title});
        string? state=WriteReceivedItems(row,root.ToJsonString(),bag);
        if (state==null) return null;
        var next=row with {StateJson=state};
        var planned=GetCraftState(next).GetValueOrDefault(key);
        if (planned==null || planned.Item!=equipment || planned.EnchantCard!=bead.Card || planned.EnchantStage!=0 ||
            planned.TitleEnchant!=title || (title!=0 && !TitleBeadsCN.Valid(equipment,title)))
            return null;
        return CommitCharacterState(row,state);
    }
}

public sealed partial class GameServer
{
    // [seria room] checks the map, not the visibility of Dana or another NPC.
    // 30 areas import Gate_Seria.map. Five take their own room with NPCs 2/32/22.
    internal static bool SeriaItemRoom(uint town,uint area) => (town,area) is
        (1 or 2 or 3 or 4 or 5 or 17 or 19 or 20 or 21 or 22 or 30 or 31,0) or
        (32 or 47 or 57 or 59 or 60 or 65 or 67 or 68 or 70 or 81 or 83 or 85,0) or
        (93 or 94 or 98 or 117 or 126 or 129 or 138,0) or
        (18 or 38 or 123,1) or (14,3);

    private async Task<bool> TryJourneyBeadAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length!=10 || body[0]!=0 || s.Selected is not {} row) return false;
        ushort source=BitConverter.ToUInt16(body,1),target=BitConverter.ToUInt16(body,4);
        long item=CharStore.GetInventory(row).FirstOrDefault(x=>x.Slot==source).ItemId;
        if (DirectBeads.Find(item) is not {} bead) return false;
        // Random title beads permit multiple rolls from one stack. Match only
        // a committed frame, never two intentional clicks with different sequences.
        bool randomTitle=TitleBeadsCN.Table(item)!=0;
        int timer=checked(-(int)item);
        long tick=Environment.TickCount64;
        if (!CurrentPlayer(s) || s.Phase!="Town" ||
            BitConverter.ToUInt32(body,6)!=0 || !SupplySlotAvailable(s,source) ||
            (s.PotionReadyAt.TryGetValue(timer,out long ready) && ready>tick) ||
            (randomTitle && GoodsReplay(s,row.Id,272,body)) ||
            _store.ApplyJourneyBead(row,source,item,body[3],target) is not {} saved)
        {
            await SendAsync(stream,s,1,272,Packets.Fail(20),"journey-bead-denied272");
            return true;
        }
        if (randomTitle) GoodsReplay(s,row.Id,272,body,true);
        s.PotionReadyAt[timer]=tick+bead.CoolTime;
        ApplyTicketRow(s,saved);
        await SendCraftChangesAsync(stream,s,row);
        if (body[3]==3)
        {
            int part=CharStore.InternalSlotForActorSlot(target);
            var equip=CharStore.GetEquipment(saved).Single(x=>x.EquipSlot==part);
            await SendAsync(stream,s,0,14,Packets.WornUpdate14(target,part,equip.ItemId,
                CharStore.GetUnsealed(saved),CharStore.GetDurability(saved)),"journey-bead-worn14");
        }
        await SendAsync(stream,s,1,272,new byte[]{1,body[3],body[4],body[5]},"journey-bead272");
        if (body[3]==3) await SendAsync(stream,s,0,2,TownUserInfo549For(s),"journey-bead-worn2");
        return true;
    }
}
