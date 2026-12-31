using System;

namespace FreshRoot;

internal static partial class WeaponRules
{
    private static bool AllowsJob(int job, int mask) =>
        mask == 0 || (uint)job < 16 && (mask & (1 << job)) != 0;

    // Only actual EQU use conditions. An animation job or a recommended set is
    // not a restriction. Check the same actor in C19, buff gear and AI previews.
    internal static bool NonWeaponAllowed(CharRow row,long item) => Matches(row,item,false);
    internal static bool AllowedWithoutExpert(CharRow row,long item) => Matches(row,item,true);

    private static bool Matches(CharRow row,long item,bool leavingExpert)
    {
        if(ImperialKnight.IsAnchor(item))return false;
        var data=NonWeaponEntries;
        int left=0, right=data.Length/6-1;
        while(left<=right)
        {
            int mid=left+(right-left)/2;
            var r=data.Slice(mid*6,6);
            if(item<r[0]) { right=mid-1; continue; }
            if(item>r[1]) { left=mid+1; continue; }
            // 只限圣骑士等职业的装备是给守护者的，帝国骑士不能穿。
            if(ImperialKnight.Role(row) && r[2] is not (0 or 65535))return false;
            if(!AllowsJob(row.Job,r[2]) || r[3]>=0 && RuneBook.Branch(row)!=r[3])return false;
            if(r[4]==0)return true;
            if(leavingExpert)return false;
            var expert=ExpertJobs.State(row);
            return expert?["id"]?.GetValue<int>()==r[4] && expert?["level"]?.GetValue<int>()>=r[5];
        }
        return true;
    }

    internal static bool HasWeaponSkill(CharRow row)
    {
        int skill = row.Job switch { 0 or 9 => 33, 11 => 95, _ => 0 };
        return skill > 0 && CharStore.GetSkills(row).TryGetValue(skill, out var learned) && learned.Level > 0;
    }

    // [usable job] uses QuestCatalog's exact 16 job IDs. Several professions
    // share a weapon family. Only check a skill if this particular .equ lists it.
    internal static bool CanWear(CharRow row, long item, int slot, out int minimum)
    {
        if (ImperialKnight.IsAnchor(item) || slot is 11 or 25 && ImperialKnight.Role(row))
        {
            // 船锚只归帝国骑士，帝国骑士也只能拿船锚，没有副手武器。
            minimum = ImperialKnight.Find(item)?.Level ?? 1;
            return slot==11 && ImperialKnight.IsAnchor(item) && ImperialKnight.Role(row) && ImperialKnight.Enabled;
        }
        minimum = EquipmentMetadata.Level(item);
        int bit = slot switch { 18 => 1, 19 => 2, 20 => 16, _ => 0 };
        if (bit != 0 && (CharStore.GetEquipSlotStat(row) & bit) == 0) return false;
        if (slot != 11 && slot != CharStore.OffHandSlot) return NonWeaponAllowed(row,item);
        if (RestoredEquipmentCN.Find(item) is { Slot:11 } original)
        {
            if (!AllowsJob(row.Job,original.Jobs)) return false;
            if (original.Skill<0) return HasWeaponSkill(row);
            return original.Skill==0 || CharStore.GetSkills(row).TryGetValue(original.Skill,out var learned) && learned.Level>0;
        }

        var data = Entries;
        int left = 0, right = data.Length / 5 - 1;
        while (left <= right)
        {
            int mid = left + (right - left) / 2;
            var rule = data.Slice(mid * 5, 5);
            if (item < rule[0]) { right = mid - 1; continue; }
            if (item > rule[1]) { left = mid + 1; continue; }
            if (rule[4] != 0) minimum = rule[4];
            return AllowsJob(row.Job, rule[2]) && (rule[3] == 0 || HasWeaponSkill(row));
        }
        return true;
    }
}

public sealed partial class CharStore
{

    internal static bool WearingExpertGear(CharRow row)
    {
        foreach(var gear in GetEquipment(row))
            if(gear.ItemId>0 && gear.EquipSlot is 18 or 22 && WeaponRules.NonWeaponAllowed(row,gear.ItemId)
                && !WeaponRules.AllowedWithoutExpert(row,gear.ItemId))return true;
        return false;
    }

    // 網吧/優享租賃裝備是 Lv97 主套、Lv95 增益套，發給 Lv95 角色穿的；
    // 2026-12-25 20:22 實證 Lv95 奶神整套 op19 被等級門檻拒（帳號無
    // type22 契約）。租賃件免等級門檻，職業/技能/槽位門檻照舊；
    // Buff 換裝登記走同一個 CanPutOn，一併放行。
    internal static bool RentalLevelExempt(long item) =>
        PcRoomRental.IsRental(item) || PrivilegeRentals.Contains(item);
    internal static bool LevelAllowsWear(long item,int level,int minimum,bool contractActive) =>
        RentalLevelExempt(item) || minimum <= level ||
        minimum <= level + 10 && contractActive;

    internal bool CanPutOn(CharRow row, long item, int slot)
    {
        if (!WeaponRules.CanWear(row, item, slot, out int minimum)) return false;
        // CN100 stackable 30 / premium type 22 extends the minimum by ten levels.
        bool contract=PremiumExpirations(row.AccountId).TryGetValue(22, out long until) &&
            until > DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!LevelAllowsWear(item,row.Level,minimum,contract)) return false;
        return slot != OffHandSlot || FitsOffHand(row, item);
    }
}
