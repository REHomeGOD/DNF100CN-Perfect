#nullable enable
using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

internal static partial class RewardGapsCN
{
    // [起, 迄, 起, 迄…]。這些 [stackable type]／[action type] 需要伺服器效果。
    // 有專用流程的編號會先被 GameServer 攔走，走到通用扣除代表沒有處理。
    private static readonly Lazy<long[]> Ranges=new(()=>
    {
        using var stream=typeof(RewardGapsCN).Assembly.GetManifestResourceStream("FreshRoot.reserved-use.json.gz")!;
        using var plain=new GZipStream(stream,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<long[]>(plain)!;
    });

    internal static bool Reserved(long item)
    {
        if (RegularPotions.Items.ContainsKey(item) || ExpertSupplies.Rule(item)!=null) return false;
        var values=Ranges.Value;
        int at=Array.BinarySearch(values,item);
        return at>=0 || (~at&1)==1;
    }
}

public sealed partial class CharStore
{
    // [equipment purify] 不帶參數：清除異界氣息，不顯出屬性。
    internal static bool AuraRemovalScroll(long item) => item is 490025101 or 490703100 or 10000704;

    // 禮盒的 [set disjoint / epic exchange / ban transport stone] 是對領取裝備的限制，
    // 不是拒開條件。只標記這次新放進裝備欄的實體，原有同名裝備不受影響。
    private static string? ApplyInstanceLocks(CharRow expected,GiftCatalog.Plan plan,string state)
    {
        var rule=GiftCatalog.InstanceLocks(plan.Source);
        if (rule==GiftCatalog.ChoiceRule.None && !GiftCatalog.BansTransport(plan.Source)) return state;
        var before=GetInventory(expected);
        var items=plan.Rewards.Where(r=>r.Kind=="equipment").ToArray();
        if (items.Length==0) return state;
        var ids=items.Select(r=>r.Item).ToHashSet();
        var fresh=plan.Inventory.Where(p=>ids.Contains(p.ItemId) && !before.Any(o=>o.Slot==p.Slot && o.ItemId==p.ItemId)).ToArray();
        if (fresh.Length!=items.Sum(r=>r.Count) || fresh.Any(p=>p.Count!=1 || p.Slot is <9 or >64)) return null;
        var craft=GetCraftState(expected with {StateJson=state});
        foreach (var (slot,item,_) in fresh)
        {
            if (!craft.TryGetValue(slot,out var mark) || mark.Item!=item) mark=new CraftState(item);
            craft[slot]=mark with
            {
                NoDisassembly=mark.NoDisassembly || rule.HasFlag(GiftCatalog.ChoiceRule.NoDisassembly),
                NoEpicExchange=mark.NoEpicExchange || rule.HasFlag(GiftCatalog.ChoiceRule.NoEpicExchange),
                PurifiedSoul=mark.PurifiedSoul || GiftCatalog.BansTransport(plan.Source)
            };
        }
        return WithCraftState(state,craft);
    }
}

public static partial class GiftCatalog
{
    private static bool HasPolicy(long source,string policy) =>
        Definitions.Value.TryGetValue(source,out var text) &&
        System.Text.RegularExpressions.Regex.IsMatch(text,@"(?m)^\["+policy+@"\]");

    // 原本就有專用標記流程的禮盒不在這裡處理。
    private static bool OwnLocks(long source) => RestrictedChoiceBox(source) || GrowthBoundGear(source) ||
        BlockEpicExchange(source) || SanctuaryWeaponBox(source) || GrowingRelic.Box(source) || PcRoomRental.Box(source) ||
        AssaultExchange.BoundGift(source) || source==ElfRewards.SetBox || RuneGifts.Box(source)!=null;

    internal static ChoiceRule InstanceLocks(long source)
    {
        if (OwnLocks(source)) return ChoiceRule.None;
        var rule=ChoiceRule.None;
        if (HasPolicy(source,"set disjoint instance type")) rule|=ChoiceRule.NoDisassembly;
        if (HasPolicy(source,"set epic exchange instance type")) rule|=ChoiceRule.NoEpicExchange;
        return rule;
    }

    internal static bool BansTransport(long source) => !OwnLocks(source) && HasPolicy(source,"set ban transport stone");
}
