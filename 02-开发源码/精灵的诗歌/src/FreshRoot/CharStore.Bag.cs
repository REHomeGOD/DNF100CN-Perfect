#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bag = System.Collections.Generic.List<(int Slot, long ItemId, long Count)>;

namespace FreshRoot;

public sealed partial class CharStore
{
    // CategoryRange describes the wire layout. Only part of each ordinary
    // tab is unlocked until the player buys its three eight-slot expansions.
    internal static (int Start,int End) BagRange(CharRow row, long item)
    {
        if (item == 1) return (1,1);
        var range = CategoryRange(item);
        return range.Start is 9 or 65 or 121 or 177 or 233
            ? (range.Start, Math.Min(range.End,range.Start + 31 + GetExpansionExtraSlots(row)))
            : range;
    }

    internal static bool SeparateCopies(long item) => item > 0 &&
        (CategoryRange(item).Start == 9 || RestoredNativeStacks.Find(item) is {Limit:1} || RestoredEquipmentCN.Charm(item) || item is HopeShops.GoldenBox or NeoDimensionCN.CareerBook ||
            SpecialSingle(item) || AeternaCN.OutfitBox(item) || ExpertJobs.IsTool(item) ||
            CompletionTickets.Single(item) || AdventureRules.Product(item) != null);

    internal static bool AllowedBagPosition(CharRow row, long item, int slot)
    {
        if (LegacyGoldCube(item,slot))
            return slot<=152+GetExpansionExtraSlots(row) &&
                GetInventory(row).Any(i=>i.Slot==slot && i.ItemId==item);
        var range = BagRange(row, item);
        if (slot is >= 3 and <= 8) return range.Start is 65 or 9;
        // 恢复原栏位前已领到消耗品栏的旧件仍可在原格使用、移动或合并。
        if (range.Start != 65 && slot is >= 65 and <= 120 && RestoredNativeStacks.Find(item) is {Tab: not 65} &&
            GetInventory(row).Any(i=>i.Slot==slot && i.ItemId==item)) return true;
        return slot >= range.Start && slot <= range.End;
    }

    internal static bool LockedInBag(CharRow row, int slot)
        => LockedForCraft(JsonNode.Parse(row.StateJson)!.AsObject(),slot);

    internal CharRow? CommitRepair(CharRow row, IEnumerable<(int Key,int Max)> targets, long cost, bool countPass = true)
    {
        if (cost < 0 || cost > GetGold(row)) return null;
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        var durability = root["durability"] ??= new JsonObject();
        if (durability is not JsonObject) return null;
        var seen = new HashSet<int>();
        foreach (var (key,maximum) in targets)
        {
            if (maximum <= 0 || !seen.Add(key)) return null;
            durability[key.ToString()] = maximum;
        }
        if (seen.Count==0)return null;
        if (cost > 0) root["gold"] = GetGold(row) - (int)cost;
        // A real repair can change durability even when its price is zero.
        // 回城自動免費修理不計戰令修理次數（countPass=false）。
        string state = root.ToJsonString();
        return countPass
            ? CommitWithPassFact(row,18,1,()=>CommitCharacterState(row,state))
            : CommitCharacterState(row,state);
    }

    internal CharRow? UseBagConsumable(CharRow row, ushort slot, long item, Dictionary<int,long> timers)
    {
        // Old purchases do not retain the sale id identifying a 7/30 day
        // name card. Never discard one via the generic potion fallback.
        if (NameTagCard(item) || AvatarExpansionTarget(item)>0 || AvatarDyes.IsMaterial(item)) return null;
        // 沒有對應伺服器效果的類型，保留道具，不當成普通藥水扣除。
        if (RewardGapsCN.Reserved(item)) return null;
        if (NativeGrowthCN.Reserved(item) || QuestTicketsCN.Find(item) != null) return null; // 有專用流程，不可被通用兜底吃掉。
        if (LevelUpTicketRange(item) != null) return null; // 升級券走專用路徑，通用兜底不吞。
        // These tools need a chosen avatar or two inputs before consumption.
        if (AvatarCraftCatalog.Tool(item) != null) return null;
        if (OzmaChange.RandomTool(item) || OzmaChange.ReservedTool(item) || EpicChoiceCN.ChoiceTool(item) || item is 490021213 or EpicChoiceCN.Reincarnation) return null;
        // C25 consumes a drawing and three fragments. Crystals pay only for the drawing.
        if (item is >=10092904 and <=10092912) return null;
        // 10093788: the nested pack and its 25 drawings are never ordinary potions.
        if (item is >=10014885 and <=10014910) return null;
        // Arena design papers require a base piece and multiple raw materials.
        // A bare use must not discard a paper without a C25 crafting transaction.
        if (item is >=10304545 and <=10304569 || ArenaWeavingCN.Find(item)!=null) return null;
        if (MonthlyCashItem(item) || PurgatoryOptions.Blessing(item)) return null;
        // A selection click must not consume a tool, pet orb ticket or weekly reward.
        if (MondayCashItem(item) || item==490710881) return null;
        if (PalaceGifts.Handles(item) || DaphneTool(item) || HopeShops.SpecialGoods(item) || GuidanceItems.IsBox(item) || CategoryRange(item).Start != 65 || EquipmentCraftCatalog.Data.Value.Tickets.ContainsKey(item) ||
            EquipmentCraftCatalog.Data.Value.Books.ContainsKey(item) ||
            EquipmentCraftCatalog.Data.Value.Purify.ContainsKey(item)) return null;
        // Expedition capsules, scrolls, boxes and combat items require their own action.
        // Keep the stack if no handler has applied its effect.
        if (AeternaCN.Supply(item)) return null;
        // [weaving] recipes require the STK inputs and a separate crafting result.
        if (item is >= 10313442 and <= 10313449 or >= 10315113 and <= 10315125 or >= 10319562 and <= 10319567) return null;
        // Portable talisman and rune combiners are spent only on a successful operation.
        if (item is 10317913 or 10317914 or 490022743 or 490022750) return null;
        // Quest 3212: the reusable throw is acknowledged without bag removal.
        if (item == GameServer.AlicePerfume) return null;
        // Night of Revelation: six enchant beads and the upgradable legacy jar
        // have dedicated actions. A generic potion click cannot apply them.
        if (item is 10318076 or 10318078 or 10318080 or 10318082 or 10318084 or 10318086 or 10318088)
            return null;
        // Native gifts are committed with their contents by the dedicated
        // opening paths (C160 / C510), never by the ordinary C44 fallback.
        // These need the original exchange, adjustment or transformation action.
        if (item is 490708180 or 490708240 or SewingMachine or SewingThread or 490708133 or 490708135 or 490711013 or 490711015) return null;
        if (Sanctuary.DelayedGift(item) || item==FestivalSupplies.SanctuaryRoar || FestivalSupplies.RequiresAction(item)) return null;
        if (PortableAmplifier(item) || ElfRewards.SpecialAction(item) || FestivalMaterials.Shared(item) || PassItems.Dedicated(item)) return null;
        if (ChallengeFrames.Limit(item) > 0 ||
            GiftCatalog.Contains(item) || ModCatalog.ReservedConsumable(item)) return null;
        if (SpecialSingle(item) || SpecialWeekly(item) || SpecialTicket(item) || ActivityResetCN.Box(item) ||
            item is 10317421 or 490705521) return null;
        if (RuneBook.Box(item)!=null || RuneGifts.Box(item)!=null || RepairTool(item) || item==KingContractBox || PremiumContracts.Rules.ContainsKey(item) || item is 2749134 or 2749505 or 2682205 or 2682206 or >=2681929 and <=2681934 or 2681927 or 2682006 or 10007846 ||
            NeedsRaidAction(item) || RegularPotions.RequiresSeparateAction(item) || CompletionTickets.Protect(item) ||
            WeddingJarCN.IsJar(item) || // Only the C27 wedding jar transaction can spend this item.
            ReinforcementTickets.Protect(item) || LegacyJars.Handles(item) || LegacyJars.IsBead(item) ||
            NeoDimensionCN.Jar(item) || NeoDimensionCN.Tickets.ContainsKey(item) ||
            ExpertJobs.CraftBeads.Contains(item) || FatiguePotions.Handles(item) || item is 10320043 or 10325843) return null;
        RegularPotions.Items.TryGetValue(item, out var potion);
        potion ??= ExpertSupplies.Rule(item);
        // 这批券由强化、增幅、锻造或装扮事务扣件，没有处理时原格保留。
        if (potion==null && RestoredNativeStacks.Dedicated(item)) return null;
        if (potion != null && (row.Level < potion.Level || !AllowedBagPosition(row,item,slot))) return null;
        return RemoveBagItems(row,[(0u,slot,item,1L)],potion,timers);
    }

    // 本版 STK 按 [action type] 复读，含无中文名称的旧券和已截止项目。
    // 不授予资格、不改期限，也不改变 C507 的分派。
    private static bool UnservedQuestTicket(long item) => item is
        // [achievement quest clear]
        10090489 or 10157748 or
        // [all quest clear]
        10319239 or
        // [any quest clear]
        10157473 or 10157747 or 10162216 or 10314766 or 10314767 or 10314768 or
        10315786 or 10318856 or 10318857 or 10318858 or 10319250 or 10319643 or
        10319644 or 10319645 or 10319646 or 10320947 or 10320948 or 10320949 or
        490011014 or 490016225 or
        // [assist quest clear]
        10148215 or
        // [epic quest clear]
        10162215 or 10301407 or 10301408 or 10301409 or
        // [first awaken clear]
        10101880 or 10150752 or 10150811 or 10151464 or 10303920 or
        // [quest clear]
        10090158 or 10149718 or
        // [second awaken clear]
        10150753 or 10150812 or 10151465 or 10314765 or 10318837 or 10320950;

    // Plans only. Callers discard the local list on failure and write the
    // entire transaction once, including the price, receipt or source box.
    internal static bool PlaceInBag(CharRow row, Bag inv, long item, long count,
        out (int Slot, long Count, bool IsNew) result, bool quickFirst = false,
        bool gear = false, bool emblem = false, long stoneEnd = 0)
    {
        result = (-1,0,false);
        if (item is <= 0 or >= uint.MaxValue || count <= 0 || count > StackCapacity(item) ||
            IsRune(item) || IsTalisman(item)) return false;
        var range = BagRange(row,item);
        if (range.Start==289) gear=false; // 发奖来源的装备标记不能覆盖实际徽章栏。
        if (RestoredEquipmentCN.Charm(item)) gear=false;
        if (gear) range = (9,40 + GetExpansionExtraSlots(row));
        if (emblem) range = (289,344);
        bool single = gear || SeparateCopies(item);
        if (item == 1)
        {
            long total = count;
            foreach (var other in inv.Where(i => i.ItemId == item))
            {
                if (other.Count > int.MaxValue - total) return false;
                total += other.Count;
            }
            inv.RemoveAll(i => i.ItemId == item);
            inv.Add((1,1,total));
            result = (1,total,false);
            return true;
        }
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        if (!single)
        {
            int at = inv.FindIndex(i => i.ItemId == item && i.Count <= StackCapacity(item) - count && !LockedForCraft(root,i.Slot) &&
                (!SharedStone(item) || StoneEnd(root,i.Slot)==stoneEnd) &&
                (i.Slot >= range.Start && i.Slot <= range.End ||
                 range.Start == 65 && i.Slot is >= 3 and <= 8));
            if (at >= 0)
            {
                var old = inv[at];
                inv[at] = (old.Slot,item,old.Count+count);
                result = (old.Slot,old.Count+count,false);
                return true;
            }
        }
        var used = inv.Select(i=>i.Slot).ToHashSet();
        if (used.Count != inv.Count) return false;
        for (int slot = range.Start; slot <= range.End; ++slot)
            if (LockedForCraft(root,slot)) used.Add(slot);
        bool quick = range.Start == 65;
        if (quick)
            for (int slot = 3; slot <= 8; ++slot)
                if (LockedForCraft(root,slot)) used.Add(slot);
        for (long i = 0; i < (single ? count : 1); ++i)
        {
            int slot = quick && quickFirst ? FirstFreeSlot(used,3,8) : -1;
            if (slot < 0) slot = FirstFreeSlot(used,range.Start,range.End);
            if (slot < 0 && quick && !quickFirst) slot = FirstFreeSlot(used,3,8);
            if (slot < 0) return false;
            used.Add(slot);
            long amount = single ? 1 : count;
            inv.Add((slot,item,amount));
            if (i == 0) result = (slot,amount,true);
        }
        return true;
    }

    // Legacy worn data may be at a bare slot number in old characters.
    // Rehome it only for an empty bag position, before filling that slot.
    private static bool ClearBagPosition(JsonObject root, CharRow row, int slot, bool wasEmpty)
    {
        string key = slot.ToString();
        foreach (string name in new[]{"unsealed","durability","equipment_craft","change_ability"})
        {
            if (root[name] == null) continue;
            if (root[name] is not JsonObject map) return false;
            if (map[key] == null) continue;
            var old = map[key];
            map.Remove(key);
            if (wasEmpty && (name is "unsealed" or "durability") &&
                map[(65536+slot).ToString()] == null && GetEquipment(row).Any(i=>i.EquipSlot==slot))
                map[(65536+slot).ToString()] = old;
        }
        return true;
    }

    internal static string? WriteReceivedItems(CharRow row, string state, Bag inv,bool newGrant=false,bool deferGiftWear=false)
    {
        var before = GetInventory(row);
        if (inv.Select(i=>i.Slot).Distinct().Count() != inv.Count) return null;
        var root = JsonNode.Parse(state)!.AsObject();
        foreach (var item in inv)
        {
            if (before.Any(old=>old.Slot==item.Slot && old.ItemId==item.ItemId)) continue;
            if (!ClearBagPosition(root,row,item.Slot,!before.Any(o=>o.Slot==item.Slot))) return null;
            // Old timed item may have just expired; a new copy starts unpinned.
            SetPositionPin(root,item.Slot,0);
            int maximum = RepairCatalog.MaxDurability((int)item.ItemId);
            if (maximum > 0)
                (root["durability"] ??= new JsonObject())[item.Slot.ToString()] = maximum;
            // All 111 CN100 rarity-7 entries have a custom mythology table.
            // Draw once, when a new copy enters the bag. Rearrangement, cargo,
            // inheritance and wearing transfer that copy's stored bytes.
            if (item.Slot is >=9 and <=64 && EquipmentMetadata.Rarity(item.ItemId)==7)
            {
                if (item.Count!=1 || item.ItemId is <=0 or >uint.MaxValue ||
                    MythConversion.Options((uint)item.ItemId) is not {} options) return null;
                var craft=root["equipment_craft"] ??= new JsonObject();
                if (craft is not JsonObject records) return null;
                records[item.Slot.ToString()]=System.Text.Json.JsonSerializer.SerializeToNode(
                    new CraftState(item.ItemId,Myth:options));
            }
            // 041: wear days / initial card only for a genuinely new grant
            // (newGrant:true at the call site). Moves of an existing copy
            // (trade, mail claim, cargo, auction return, transforms,
            // remaining stacks) must not restart the clock or gain a card.
            // Gift boxes defer to ApplyGiftWearProperties after
            // grade/upgrade/rental rules.
            int wearDays=!newGrant || deferGiftWear ? 0 :
                item.ItemId==400330062 ? 30 :
                item.Slot is >=9 and <=64 ? NativeWearDays.Days(item.ItemId) : 0;
            uint initialCard=newGrant && !deferGiftWear && item.Slot is >=9 and <=64 ? NativeInitialCards.Original(item.ItemId) : 0;
            if (wearDays>0 || initialCard!=0)
            {
                var craft=root["equipment_craft"] ??= new JsonObject();
                if (craft is not JsonObject records) return null;
                var prior=records[item.Slot.ToString()]?.Deserialize<CraftState>();
                if (prior!=null && prior.Item!=item.ItemId) return null;
                records[item.Slot.ToString()]=System.Text.Json.JsonSerializer.SerializeToNode(
                    (prior ?? new CraftState(item.ItemId)) with {
                        EnchantCard=prior is {EnchantCard:>0} ? prior.EnchantCard : initialCard,
                        NoDisassembly=(prior?.NoDisassembly ?? false) || item.ItemId==400330062,
                        GrowthUntil=prior is {GrowthUntil:>0} ? prior.GrowthUntil :
                            wearDays>0 ? DateTimeOffset.UtcNow.AddDays(wearDays).ToUnixTimeSeconds() : 0});
            }
        }
        var output = WithInventory(root.ToJsonString(),inv);
        return GetInventory(row with { StateJson=output }).OrderBy(i=>i.Slot)
            .SequenceEqual(inv.OrderBy(i=>i.Slot)) ? output : null;
    }

    internal CharRow? DeleteBagItems(CharRow row,
        IReadOnlyList<(uint Reason,int Slot,long TemplateId,long Count)> lines)
        => RemoveBagItems(row,lines,null,null);

    private static int FindUniqueBagSlot(Bag items, int slot)
    {
        int found = -1;
        for (int i = 0; i < items.Count; ++i)
        {
            if (items[i].Slot != slot) continue;
            if (found >= 0) return -1;
            found = i;
        }
        return found;
    }

    private static JsonObject? PrepareBagRemoval(CharRow row,
        IReadOnlyList<(uint Reason,int Slot,long TemplateId,long Count)> lines,out Bag inv)
    {
        inv = GetInventory(row);
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        var seen = new HashSet<int>();
        foreach (var (_,slot,item,count) in lines)
        {
            if (slot is < 3 or > ushort.MaxValue || count is <= 0 or > int.MaxValue ||
                !seen.Add(slot) || LockedForCraft(root,slot) || inv.Count(i=>i.Slot==slot)!=1 ||
                slot is >=9 and <=64 && root["equipment_craft"]?[slot.ToString()]?[nameof(CraftState.Fusion)]!=null) return null;
            int at = inv.FindIndex(i=>i.Slot==slot && i.ItemId==item && i.Count>=count);
            if (at < 0) return null;
            long remaining = inv[at].Count - count;
            if (remaining > 0) inv[at] = (slot,item,remaining);
            else
            {
                inv.RemoveAt(at);
                if (!ClearBagPosition(root,row,slot,false)) return null;
            }
        }
        if (lines.Count == 0) return null;
        return root;
    }

    // Only the consumption path supplies a potion. A discard, sale, hand-in
    // or recipe can remove the same item without advancing either title.
    private CharRow? RemoveBagItems(CharRow row,
        IReadOnlyList<(uint Reason,int Slot,long TemplateId,long Count)> lines,
        RegularPotions.Potion? potion, Dictionary<int,long>? timers)
    {
        var root=PrepareBagRemoval(row,lines,out var inv);
        if(root==null)return null;
        long next = 0;
        if (potion != null)
        {
            if (timers == null || lines.Count != 1 || lines[0].Count != 1) return null;
            if (potion.Keep)
            {
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if ((root["potion_cooldowns"] ??= new JsonObject()) is not JsonObject kept) return null;
                string key = potion.Key.ToString();
                if (kept[key] != null && (kept[key] is not JsonValue value ||
                    !value.TryGetValue<long>(out long until) || until > now)) return null;
                kept[key] = now + potion.Delay;
                // Do not infer a 3x reward from some other item sharing cooldown 99.
                if (lines[0].TemplateId==SummerFruit.Elixir) root[SummerFruit.ExperienceKey]=now+potion.Delay;
                if (lines[0].TemplateId==SummerFruit.EpicElixir)
                {
                    if (root[SummerFruit.EpicKey] is JsonValue previous &&
                        (!previous.TryGetValue<long>(out var activeUntil) || activeUntil>now)) return null;
                    root[SummerFruit.EpicKey]=now+potion.Delay;
                }
            }
            else
            {
                long now = Environment.TickCount64;
                if (timers.TryGetValue(potion.Key,out long until) && until > now) return null;
                next = now + potion.Delay;
            }
            if (potion.Title != 0) TitleBook.Advance(row,root,potion.Title);
            if (potion.Second != 0) TitleBook.Advance(row,root,potion.Second);
        }
        uint puppet=potion?.Key==100 && lines.Count==1 ? TitleBook.Puppet(lines[0].TemplateId) : 0;
        if(puppet!=0) TitleBook.Advance(row,root,puppet);
        var state=puppet==0 ? WithInventory(root.ToJsonString(),inv) : WriteReceivedItems(row,root.ToJsonString(),inv,newGrant:true);
        var saved = state==null ? null : CommitCharacterState(row,state);
        if (saved != null && potion is { Keep: false, Delay: > 0 }) timers![potion.Key] = next;
        return saved;
    }

    // Only share the read-only lock and expiry snapshot within a batch for the same row.
    private static bool PlaceInBagCore(CharRow row, Bag inv, long item, long count,
        out (int Slot, long Count, bool IsNew) result, ref JsonObject? snapshot,
        bool quickFirst = false, bool gear = false, bool emblem = false,
        long stoneEnd = 0, long stackLimit = long.MaxValue)
    {
        result = (-1,0,false);
        if (item is <= 0 or >= uint.MaxValue || count <= 0) return false;
        // A vendor may publish a lower [stack limit]. Exclude full stacks
        // before choosing the destination so a later stack or empty slot wins.
        long capacity = Math.Min(StackCapacity(item),stackLimit);
        if (count > capacity || IsRune(item) || IsTalisman(item)) return false;
        var range = BagRange(row,item);
        if (gear) range = (9,40 + GetExpansionExtraSlots(row));
        if (emblem) range = (289,344);
        bool single = gear || SeparateCopies(item);
        if (item == 1)
        {
            long total = count;
            foreach (var other in inv)
            {
                if (other.ItemId != item) continue;
                if (other.Count > int.MaxValue - total) return false;
                total += other.Count;
            }
            inv.RemoveAll(static i => i.ItemId == 1);
            inv.Add((1,1,total));
            result = (1,total,false);
            return true;
        }
        var root = snapshot ??= JsonNode.Parse(row.StateJson)!.AsObject();
        if (!single)
        {
            bool stone = SharedStone(item);
            for (int at = 0; at < inv.Count; ++at)
            {
                var old = inv[at];
                if (old.ItemId != item || old.Count > capacity - count || LockedForCraft(root,old.Slot) ||
                    (stone && StoneEnd(root,old.Slot) != stoneEnd)) continue;
                if (!(old.Slot >= range.Start && old.Slot <= range.End ||
                      range.Start == 65 && old.Slot is >= 3 and <= 8)) continue;
                inv[at] = (old.Slot,item,old.Count+count);
                result = (old.Slot,old.Count+count,false);
                return true;
            }
        }
        var used = new HashSet<int>(inv.Count);
        foreach (var existing in inv)
            if (!used.Add(existing.Slot)) return false;
        // Existing slots and locks stay fixed within this plan. Each disjoint
        // range advances past every issued slot, including separate copies.
        int NextFree(ref int cursor, int end)
        {
            while (cursor <= end)
            {
                int candidate = cursor++;
                if (!LockedForCraft(root,candidate) && !used.Contains(candidate)) return candidate;
            }
            return -1;
        }
        bool quick = range.Start == 65;
        int mainCursor = range.Start, quickCursor = 3;
        for (long i = 0; i < (single ? count : 1); ++i)
        {
            int slot = quick && quickFirst ? NextFree(ref quickCursor,8) : -1;
            if (slot < 0) slot = NextFree(ref mainCursor,range.End);
            if (slot < 0 && quick && !quickFirst) slot = NextFree(ref quickCursor,8);
            if (slot < 0) return false;
            long amount = single ? 1 : count;
            inv.Add((slot,item,amount));
            if (i == 0) result = (slot,amount,true);
        }
        return true;
    }
}
