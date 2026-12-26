using System;
using System.Collections.Generic;
using System.Text.Json;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Wire 24 is the Vagabond light saber. Internal 24 already represents avatar wire 11.
    public const int OffHandSlot = 25;
    private static readonly Lazy<HashSet<long>> VagabondLightsabers = new(() =>
    {
        using var input = typeof(CharStore).Assembly.GetManifestResourceStream("FreshRoot.vagabond-lightsabers.json")!;
        return JsonSerializer.Deserialize<HashSet<long>>(input)!;
    });

    internal static bool FitsOffHand(CharRow row, long item)
        => row.Job == 11 && (GetGrowType(row) & 15) == 4
           && VagabondLightsabers.Value.Contains(item);

    public static bool CanUseOffHand(CharRow row, long item)
        => FitsOffHand(row,item) && EquipmentMetadata.Level(item) <= row.Level;

    // 本版光剑 [required job skill]。只决定初次发包顺序，不赋技能，不代替换装检查。
    internal static bool WearsLearnedLightSword(CharRow row)
    {
        int skill=(row.Job,GetGrowType(row)&15) switch { (0,1) or (9,0)=>33, (11,4)=>95, _=>0 };
        if(skill==0 || !GetSkills(row).TryGetValue(skill,out var learned) || learned.Level<=0)return false;
        foreach(var (slot,id) in GetEquipment(row))
        {
            if(slot!=11 && (slot!=OffHandSlot || row.Job==9))continue;
            if(!VagabondLightsabers.Value.Contains(id))continue;
            // 黑暗武士另有无技能要求的专用光剑，保持这些武器的原发包顺序。
            if(row.Job!=9 || WeaponRules.RequiresWeaponSkill(row.Job,id))return true;
        }
        return false;
    }
}

internal static partial class WeaponRules
{
    // 只读现有武器规则。穿戴资格与技能学习仍由原入口处理。
    internal static bool RequiresWeaponSkill(int job,uint item)
    {
        var data=Entries;
        int left=0, right=data.Length/5-1;
        while(left<=right)
        {
            int mid=left+(right-left)/2;
            var rule=data.Slice(mid*5,5);
            if(item<rule[0]) { right=mid-1; continue; }
            if(item>rule[1]) { left=mid+1; continue; }
            return rule[3]!=0 && AllowsJob(job,rule[2]);
        }
        return false;
    }
}
