#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // The mailbox and the character live in different stores. Record each
    // attachment on the character together with its contents so a mailbox
    // write interrupted after this commit can be retried without another grant.
    internal CharRow? ReceiveMail(CharRow row, ulong mail, long created, long expires, long now,
        IEnumerable<(int Index,long Item,long Count,byte[]? Raw)> attachments, long gold, long cera,
        out (long Item,int Tab,string Reason) issue, CraftState? mailGear=null)
    {
        issue=(0,0,"邮件状态有变化，请重新打开邮箱");
        if (mail == 0 || expires <= now || gold < 0 || cera < 0) return null;
        string prefix = $"{mail}/{created}/";
        var state = row.StateJson;
        var stored=JsonNode.Parse(state)?["mail_receipts"];
        if(stored!=null && stored is not JsonObject)return null;
        var receipts=stored as JsonObject ?? new JsonObject();
        foreach (var entry in receipts.ToArray())
            if (entry.Value is JsonValue value && value.TryGetValue<long>(out var until) && until <= now)
                receipts.Remove(entry.Key);
        var inv = GetInventory(row);
        int gearSlot=-1;
        bool bagChanged = false;
        List<TalismanItem>? stones=null;
        var adventure = new List<(long Item, long Count)>();
        foreach (var (index,item,count,raw) in attachments)
        {
            issue=(item,0,"请核对附件资料或数量");
            if (index < 0 || count is <= 0 or > int.MaxValue) return null;
            string key = prefix + index;
            // Live receipts were reconciled before selecting attachments.
            // An unreadable existing key cannot prove a second grant is due.
            if (receipts.ContainsKey(key))
            {
                issue=(item,0,"到账记录需要核对，未重复入账");
                return null;
            }
            if (AdventureRules.Currency(item) != TeamCurrency.None)
                adventure.Add((item, count));
            else if (JadeInventory.IsJade(item) || JadeInventory.IsCompass(item))
            {
                if (count != 1) return null;
                bool jade = JadeInventory.IsJade(item);
                var pending = row with { StateJson = state };
                int slot = jade ? JadeInventory.FreeSlot(pending) : JadeInventory.FreeCompassSlot(pending);
                if (slot<0) { issue=(item,0,jade ? "辟邪玉栏已满" : "司南栏已满"); return null; }
                try
                {
                    state = jade ? JadeInventory.Add(state,slot,item,raw ?? JadeInventory.Create(item,15))
                        : JadeInventory.AddCompass(state,slot,item,raw ?? JadeInventory.CreateCompass(item));
                }
                catch (InvalidDataException) { return null; }
            }
            else if (IsRune(item) || IsTalisman(item))
            {
                bool rune=IsRune(item);
                if(count>(rune?240:80))return null;
                stones??=GetTalismanItems(row);
                if(stones.Select(p=>p.Slot).Distinct().Count()!=stones.Count)return null;
                for(long n=0;n<count;n++)
                {
                    var copy=NewStone(stones,checked((uint)item),rune);
                    if (copy==null) { issue=(item,0,rune ? "符文栏没有足够空位" : "护石栏没有足够空位"); return null; }
                    if(raw!=null)
                    {
                        if(count!=1 || raw.Length!=153 || BitConverter.ToUInt32(raw,2)!=item)return null;
                        if(!rune)
                        {
                            byte[] camps=raw[114..117];
                            if(camps.Distinct().Count()!=3 || camps.Any(c=>c is <1 or >5))return null;
                            copy=copy with { Sockets=camps };
                        }
                    }
                    stones.Add(copy);
                }
            }
            else if (AvatarWornSlot(item)>=0)
            {
                if(mailGear!=null || count!=1 || PanelPutAvatar(row with{StateJson=state},item,now) is not {} updated)
                { issue=(item,0,"请检查装扮栏空位及职业要求");return null; }
                state=updated;
            }
            else if (MedalDaphne.Dedicated(item))
            {
                var plan = PlanMedal(row with { StateJson = state },item,count);
                if (plan.State==null) { issue=(item,0,"请检查勋章或守护珠栏的空位与叠加上限"); return null; }
                state = plan.State;
            }
            else if (IsPetTabItem(item))
            {
                if (mailGear!=null) return null;
                var planned = PlanPetTabItem(state,row,item,count,out _);
                if (planned==null) { issue=(item,0,"请检查宠物栏空位与叠加上限"); return null; }
                state = planned;
            }
            else
            {
                if(mailGear!=null&&(mailGear.Item!=item||!EditableGear(item)||count!=1||gearSlot!=-1))return null;
                if (!PlaceReturnedItems(row,inv,item,count,out var placed,gear:mailGear!=null))
                {
                    int tab=BagRange(row,item).Start;
                    issue=(item,tab,tab==65 ? "请检查该栏和快捷栏的空位、锁定格及叠加上限"
                        : "请检查该栏空位、锁定格及叠加上限");
                    return null;
                }
                if(mailGear!=null)
                {
                    if(!placed.IsNew)return null;
                    gearSlot=placed.Slot;
                }
                bagChanged = true;
            }
            receipts[key] = expires;
        }
        issue=(0,0,"背包变动未能保存，请稍后重试");
        if (bagChanged)
        {
            var next = WriteReceivedItems(row,state,inv);
            if (next == null) return null;
            state = next;
        }
        if (gold > 0 || cera > 0)
        {
            if(receipts.ContainsKey(prefix+"wallet"))
            {
                issue=(0,0,"余额到账记录需要核对，未重复入账");
                return null;
            }
            if (gold>int.MaxValue-GetGold(row)) { issue=(0,0,"领取后金币余额会超过上限"); return null; }
            if (cera>int.MaxValue-GetCera(row)) { issue=(0,0,"领取后点券余额会超过上限"); return null; }
            if (gold > 0) state = WithGold(state,GetGold(row)+(int)gold);
            if (cera > 0) state = WithCera(state,GetCera(row)+(int)cera);
            receipts[prefix+"wallet"] = expires;
        }
        var root = JsonNode.Parse(state)!.AsObject();
        if(mailGear!=null&&gearSlot>=0)
        {
            var craft=(root["equipment_craft"]??=new JsonObject()).AsObject();
            craft[gearSlot.ToString()]=JsonSerializer.SerializeToNode(mailGear);
        }
        root["mail_receipts"] = receipts.DeepClone();
        if(stones!=null)root["talisman_inventory"]=JsonSerializer.SerializeToNode(stones);
        if (adventure.Count!=0)
        {
            issue=(adventure[0].Item,0,"冒险团入账未完成，请检查余额上限后重试");
            return CommitAdventureRewards(row,root.ToJsonString(),adventure);
        }
        issue=(0,0,"到账记录未能保存，请重新打开邮箱后重试");
        return CommitCharacterState(row,root.ToJsonString());
    }

    // 玩家郵件、退拍直入和滿包轉寄復用相同的原表容量。整行可以分堆，放不全則
    // 丟棄本次計劃（呼叫者的 inv 都是本地計劃，失敗整筆不寫）。有打造、獨立
    // 實例、期限或專欄的物品保留原來的入包規則。搬移舊物，不傳 newGrant。
    private static bool PlaceReturnedItems(CharRow row,List<(int Slot,long ItemId,long Count)> bag,
        long item,long count,out (int Slot,long Count,bool IsNew) grant,bool gear=false)
    {
        if (!gear && !SeparateCopies(item) && StackCapacity(item) is >1 and var cap &&
            BagRange(row,item).Start is 65 or 121 or 177 or 233)
            return PlaceShopStacks(row,bag,item,count,out grant,out _,quickFirst:true,stackLimit:cap);
        return PlaceInBag(row,bag,item,count,out grant,quickFirst:true,gear:gear);
    }

    internal sealed record PurchasedItem(CharRow Row, int Slot, long Count, bool IsNew, long Timestamp,
        bool RefreshBag = false);
    internal static bool ShopPetEgg(long item) => item is 63022 or 100330837;

    // Pet-tab items live in pet_inventory, not the main bag: consumables
    // (food 24, rename card 25, 26) stack in food slots 216-271 with the
    // serial field as stack count, artifacts take slots 160-215 and
    // creatures/eggs slots 0-159. The generic bag path used to drop shop
    // purchases of pet food into the quickbar instead.
    // Unified classification: every creature (growth-table Known or
    // equipment-kinds [creature] only), egg, artifact and pet consumable
    // belongs to pet_inventory. The old Known-only test let kinds-only
    // creatures fall into the main bag on paths that did check.
    internal static bool IsPetTabItem(long item) =>
        GiftCatalog.IsCreatureConsumable(item) || GiftCatalog.IsCreatureArtifact(item) ||
        GiftCatalog.IsCreature(item);

    // Generic grant shared by quest rewards, dungeon loot and NPC/exchange
    // shops: pet-tab items plan into pet_inventory (threading the working
    // state), everything else into the main bag list. False means the
    // destination tab cannot hold it; callers abort the whole transaction
    // so nothing is charged, consumed or lost.
    internal static bool PlaceGrant(CharRow row, ref string state,
        List<(int Slot,long ItemId,long Count)> inv, long item, long count,
        out (int Slot,long Count,bool IsNew) grant, bool gear = false, bool quickFirst = false)
    {
        if (IsPetTabItem(item))
        {
            var planned = PlanPetTabItem(state,row,item,count,out grant);
            if (planned == null) return false;
            state = planned;
            return true;
        }
        return PlaceInBag(row,inv,item,count,out grant,quickFirst:quickFirst,gear:gear);
    }

    internal static bool PlaceGrant(CharRow row, ref JsonObject root,
        List<(int Slot,long ItemId,long Count)> inv, long item, long count,
        out (int Slot,long Count,bool IsNew) grant, bool gear = false, bool quickFirst = false)
    {
        string state = root.ToJsonString();
        if (!PlaceGrant(row,ref state,inv,item,count,out grant,gear,quickFirst)) return false;
        root = JsonNode.Parse(state)!.AsObject();
        return true;
    }

    // Plans only against the supplied state; returns the updated state or
    // null when the item is not a pet-tab item or the tab cannot hold it.
    internal static string? PlanPetTabItem(string state, CharRow row, long item, long count,
        out (int Slot,long Count,bool IsNew) grant)
    {
        grant = (-1,0,false);
        if (count is <= 0 or > int.MaxValue || item is <= 0 or > uint.MaxValue) return null;
        var pets = PetInventory.Read(row with { StateJson = state });
        if (pets.Select(p=>p.Slot).Distinct().Count() != pets.Count) return null;
        if (GiftCatalog.IsCreatureConsumable(item))
        {
            int at = pets.FindIndex(p=>PetInventory.IsFoodSlot(p.Slot) && p.Item==(uint)item);
            if (at >= 0)
            {
                long total = (long)pets[at].Serial + count;
                if (total > int.MaxValue) return null;
                grant = (pets[at].Slot,total,false);
                pets[at] = pets[at] with { Serial = (uint)total };
            }
            else
            {
                int slot = FirstFreeSlot(pets.Select(p=>p.Slot).ToHashSet(),216,271);
                if (slot < 0) return null;
                grant = (slot,count,true);
                pets.Add(new PetItem(slot,(uint)item,(uint)count));
            }
        }
        // IsCreatureArtifact excludes creatures, so pets/eggs below
        // can never land in artifact slots 160-215.
        else if (GiftCatalog.IsCreatureArtifact(item))
        {
            var used = pets.Select(p=>p.Slot).ToHashSet();
            for (long i = 0; i < count; i++)
            {
                int slot = FirstFreeSlot(used,160,215);
                if (slot < 0) return null;
                used.Add(slot);
                pets.Add(new PetItem(slot,(uint)item,1u));
                if (i == 0) grant = (slot,1,true);
            }
        }
        else if (GiftCatalog.IsCreature(item))
        {
            var used = pets.Select(p=>p.Slot).ToHashSet();
            uint serial = pets.Where(p=>PetInventory.IsCreatureSlot(p.Slot))
                .Select(p=>p.Serial).DefaultIfEmpty(0u).Max();
            for (long i = 0; i < count; i++)
            {
                int slot = FirstFreeSlot(used,0,159);
                if (slot < 0 || serial == uint.MaxValue) return null;
                used.Add(slot);
                pets.Add(PetProgress.New(slot,(uint)item,++serial));
                if (i == 0) grant = (slot,1,true);
            }
        }
        else return null;
        try { return PetInventory.Write(state,pets); }
        catch (InvalidDataException) { return null; }
    }
    // Plan one cash-shop line (inventory, currency, per-character stamps) without
    // saving, so a basket of several lines can be committed as one order.
    // A single C64 line can contain several packs. Keep the usual one-slot
    // receipt whenever it fits. Otherwise, plan the whole order in the local
    // bag and ask the caller to refresh all changed slots. No partial commit.
    private static bool PlaceShopStacks(CharRow row, List<(int Slot,long ItemId,long Count)> bag,
        long item, long count, out (int Slot,long Count,bool IsNew) grant, out bool refreshBag,
        bool quickFirst=false, long stackLimit=long.MaxValue)
    {
        refreshBag=false;
        JsonObject? snapshot=null;
        if (PlaceInBagCore(row,bag,item,count,out grant,ref snapshot,quickFirst:quickFirst,
                stackLimit:stackLimit)) return true;

        // Separate copies can already have a partial plan on failure. Never
        // retry those or combine timed, dedicated or fixed-slot items here.
        long capacity=Math.Min(StackCapacity(item),stackLimit);
        var range=BagRange(row,item);
        if (item is <=1 or >=uint.MaxValue || count<=1 || capacity<=0 ||
            range.Start is not (65 or 121 or 177 or 233) || SeparateCopies(item) ||
            SharedStone(item) || VoucherDays(item)>0 || IsRune(item) || IsTalisman(item)) return false;
        snapshot??=JsonNode.Parse(row.StateJson)!.AsObject();
        refreshBag=true;
        for (int i=0; i<bag.Count && count>0; ++i)
        {
            var old=bag[i];
            if (old.ItemId!=item || old.Count<=0 || old.Count>=capacity ||
                !AllowedBagPosition(row,item,old.Slot) || LockedForCraft(snapshot,old.Slot)) continue;
            long add=Math.Min(count,capacity-old.Count);
            bag[i]=(old.Slot,item,old.Count+add);
            if (grant.Slot<0) grant=(old.Slot,old.Count+add,false);
            count-=add;
        }
        while (count>0)
        {
            long part=Math.Min(count,capacity);
            if (!PlaceInBagCore(row,bag,item,part,out var placed,ref snapshot,quickFirst:quickFirst,
                    stackLimit:stackLimit)) return false;
            if (grant.Slot<0) grant=placed;
            count-=part;
        }
        return true;
    }

    private PurchasedItem? PlanCashLine(CharRow row, CashShopCatalog.Offer offer, int quantity,
        int expansion, int cargo, bool avatar, int period, int ability, long now, out string reason)
    {
        reason="购买未完成，请核对商品和角色状态。";
        if (quantity is < 1 or > 32 || offer.Cera <= 0 || offer.Cera > GetCera(row)/quantity) return null;
        if (offer.Item==WardrobeWindowTicket && AvatarWindowLimit(row,quantity) is {} full) { reason=full; return null; }
        if (avatar && ImperialKnight.RejectAvatar(row,offer.Item)) { reason=ImperialKnight.WrongAvatar; return null; }
        string state = row.StateJson;
        (int Slot,long Count,bool IsNew) grant = (-1,0,false);
        bool refreshBag = false;
        if (expansion >= 0)
        {
            if (quantity != 1 || expansion >= 3 || GetExpansionStage(row) != expansion) return null;
            state = WithExpansionStage(state, expansion+1);
        }
        else if (cargo >= 0)
        {
            if (quantity != 1 || cargo >= 16 || GetCargoStage(row) != cargo) return null;
            state = WithCargoStage(state,cargo+1);
        }
        else if (avatar)
        {
            // Store choices and purchase dates per copy, including identical styles.
            var items = GetAvatarInventory(row);
            var used = items.Select(i=>i.Slot).ToHashSet();
            if (used.Count != items.Count) return null;
            int last = LastAvatarSlot(row);
            for (int i = 0; i < quantity; i++)
            {
                int slot = FirstFreeSlot(used,0,last);
                if (slot < 0) { reason="装扮栏空位不足。"; return null; }
                used.Add(slot);
                items.Add((slot,offer.Item,period,now,1,ability));
                if (i == 0) grant = (slot,1,true);
            }
            state = WithAvatarInventory(state,items);
            if (!GetAvatarInventory(row with {StateJson=state}).OrderBy(p=>p.Slot)
                    .SequenceEqual(items.OrderBy(p=>p.Slot))) return null;
        }
        else if (IsPetTabItem(offer.Item))
        {
            // Eggs, artifacts and pet consumables (food, rename cards) belong
            // to pet_inventory; HatchPet and feeding resolve them there only.
            if (offer.Count <= 0 || offer.Count > int.MaxValue/quantity) return null;
            if (ShopPetEgg(offer.Item) &&
                (offer.Count!=1 || PetProgress.Definition((uint)offer.Item) is not {Egg:true,Output:>0}))
                return null;
            var planned = PlanPetTabItem(state,row,offer.Item,offer.Count*quantity,out grant);
            if (planned == null) { reason="宠物栏空位不足。"; return null; }
            state = planned;
        }
        else
        {
            if (offer.Count <= 0 || offer.Count > int.MaxValue/quantity) return null;
            long count = offer.Count * quantity;
            if (MedalDaphne.Dedicated(offer.Item))
            {
                var medal = PlanMedal(row,offer.Item,count);
                if (medal.State == null) return null;
                grant = (medal.Slot,medal.NewCount,medal.IsNew);
                state = medal.State;
            }
            else
            {
                var inv = GetInventory(row);
                if (!PlaceShopStacks(row,inv,offer.Item,count,out grant,out refreshBag,quickFirst:true))
                {
                    reason=BagRange(row,offer.Item).Start switch
                    {
                        9 => "请检查装备栏空位。",
                        65 => "请检查消耗品栏和快捷栏的空位、叠放上限和锁定状态。",
                        121 => "请检查材料栏的空位、叠放上限和锁定状态。",
                        _ => "请检查对应物品栏的空位、叠放上限和锁定状态。"
                    };
                    return null;
                }
                if (FatiguePotions.CashShop(offer.Item))
                {
                    reason="该疲劳药每角色每天限购 1 瓶，请检查购买次数。";
                    // Record the purchase on this character even after the vial is consumed.
                    if (quantity!=1 || count!=1) return null;
                    var root=JsonNode.Parse(state)!.AsObject();
                    if ((root["cash_fatigue_buy"] ??= new JsonObject()) is not JsonObject buys) return null;
                    string key=offer.Item.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    string day=FatigueDay(DateTimeOffset.FromUnixTimeSeconds(now));
                    if (buys[key]!=null && (buys[key] is not JsonValue stamp ||
                        !stamp.TryGetValue<string>(out var last) || string.CompareOrdinal(last,day)>=0))
                        return null;
                    buys[key]=day;
                    state=root.ToJsonString();
                }
                var next = WriteReceivedItems(row,state,inv,newGrant:true);
                if (next == null) return null;
                state = next;
            }
        }
        if (FatiguePotions.CashShop(offer.Item) &&
            FatigueDay(DateTimeOffset.FromUnixTimeSeconds(now))!=FatigueDay(DateTimeOffset.UtcNow))return null;
        if (IsHongbaoItem(offer.Item))
        {
            // Guild hongbao daily purchase cap (PVF chn_hongbao).
            var stamped = HongbaoPurchaseState(row,state,offer.Cera*quantity,
                DateTimeOffset.FromUnixTimeSeconds(now));
            if (stamped == null) return null;
            state = stamped;
        }
        if (state == row.StateJson) return null;
        int balance = GetCera(row) - (int)(offer.Cera*quantity);
        var paid = WithCera(state,balance);
        if (GetCera(row with {StateJson=paid}) != balance) return null;
        return new PurchasedItem(row with {StateJson=paid},grant.Slot,grant.Count,grant.IsNew,now,refreshBag);
    }

    internal PurchasedItem? PurchaseItem(CharRow row, CashShopCatalog.Offer offer, int quantity,
        int expansion, int cargo, bool avatar, int period, int ability, long now, out string reason)
    {
        var plan=PlanCashLine(row,offer,quantity,expansion,cargo,avatar,period,ability,now,out reason);
        if (plan==null) return null;
        reason="订单未保存，请检查限购条件后重试。";
        var saved = WeeklyCashBag(offer.Item)
            ? CommitWeeklyCashBag(row,offer,quantity,now,plan.Row.StateJson)
            : MonthlyCashProduct(offer.Item)!=0
            ? CommitMonthlyCashBag(row,offer,quantity,now,plan.Row.StateJson)
            : CommitCharacterState(row,plan.Row.StateJson);
        return saved == null ? null : plan with {Row=saved};
    }

}
