#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

// 工作台「一鍵畢業附魔」：只處理穿戴中的裝備，部位、稀有度、可附魔判定都沿用寶珠本身的規則。
public sealed partial class CharStore
{
    // 1 物理百分比 2 魔法百分比 3 物理固傷 4 魔法固傷，只影響上衣與下裝。
    private static readonly long[] GraduationArmor=[0,10325758,10316082,10325754,10325755];
    private static readonly long[] GraduationBeads=
    [
        490705764,            // 武器：全屬強、三攻
        490710446, 490709573, // 頭肩
        490709572, 490710443, // 腰帶
        490709571, 490710444, // 鞋
        490710445,            // 稱號
        490710447,            // 輔助裝備
        490021750,            // 魔法石
        490710452,            // 耳環
        10320041              // 項鍊、手鐲、戒指
    ];

    internal static ((int Slot,long Item,uint Card)[] Changed,int Already,long[] Skipped) PlanGraduation(CharRow row,int mode)
    {
        var records=GetCraftState(row);
        var changed=new List<(int,long,uint)>();
        var skipped=new List<long>();
        int already=0;
        foreach (var (slot,item) in GearAllTargets(row).Where(x=>x.Slot>=65536+11 && x.Slot<=65536+23))
        {
            int part=slot-65536;
            var state=records.GetValueOrDefault(slot);
            var bead=!WeaponCraftCN.AllowEnchant(item) || state?.Type>=128 || EquipmentMetadata.WornSlot(item)!=part ? null :
                GraduationBeads.Append(GraduationArmor[mode]).Select(id=>(Id:id,Bead:DirectBeads.Find(id)))
                    .Where(x=>x.Bead is {} b && (b.Parts&(1<<part))!=0 && DirectBeads.TargetAllowed(x.Id,item) &&
                        EnchantCards.AllowedRarity(b.Card,item) && (b.MinRarity<=0 || EquipmentMetadata.Rarity(item)>=b.MinRarity))
                    .Select(x=>x.Bead).FirstOrDefault();
            if (bead==null) { skipped.Add(item); continue; }
            if (state?.EnchantCard==bead.Card && state.TitleEnchant==0) { already++; continue; }
            changed.Add((slot,item,bead.Card));
        }
        return (changed.ToArray(),already,skipped.ToArray());
    }

    internal object GraduationEnchant(CharRow row,JsonElement args)
    {
        int mode=args.TryGetProperty("mode",out var m) && m.TryGetInt32(out int value) ? value : 0;
        if (mode is <1 or >4) throw new InvalidDataException("請先選擇傷害類型。");
        var (changed,already,skipped)=PlanGraduation(row,mode);
        string rest=(already>0?$"，已是畢業附魔 {already} 件":"")+(skipped.Length>0?$"，無法附魔跳過 {skipped.Length} 件（{string.Join("、",skipped)}）":"");
        if (changed.Length==0) throw new InvalidDataException("沒有需要調整的穿戴裝備"+rest+"。");
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var records=(root["equipment_craft"]??=new JsonObject()).AsObject();
        foreach (var (slot,item,card) in changed)
        {
            string key=slot.ToString();
            if (records[key] is JsonObject old)
            {
                old[nameof(CraftState.EnchantCard)]=card;
                old[nameof(CraftState.EnchantStage)]=0;
                old.Remove(nameof(CraftState.TitleEnchant));
            }
            else if (records.ContainsKey(key)) throw new InvalidDataException("裝備記錄格式異常，請刷新後重試。");
            else records[key]=JsonSerializer.SerializeToNode(new CraftState(item,EnchantCard:card));
        }
        return SaveGm(row,root,$"一鍵畢業附魔完成（調整 {changed.Length} 件{rest}）。");
    }

    internal static string GraduationSelfTest()
    {
        int fail=0,parts=0;
        for (int part=11;part<=23;part++)
        {
            for (int mode=1;mode<=4;mode++)
                if (!GraduationBeads.Append(GraduationArmor[mode]).Any(id=>DirectBeads.Find(id) is {} b && (b.Parts&(1<<part))!=0 && b.Card!=0))
                { fail++; Console.WriteLine($"graduation-missing part={part} mode={mode}"); }
            parts++;
        }
        const long weapon=101011020;
        var row=new CharRow(1,"selftest",0,"selftest",100,0,
            "{\"equipment\":[[11,"+weapon+"]],\"inventory\":[[9,100060745,1]],\"equipment_craft\":{\"65547\":{\"Item\":"+weapon+",\"Type\":2,\"Upgrade\":10}}}");
        var plan=PlanGraduation(row,1);
        bool only=plan.Changed.Length+plan.Already+plan.Skipped.Length==1 && plan.Changed.All(x=>x.Slot==65547);
        if (!only) fail++;
        return $"graduation-selftest {(fail==0?"PASS":"FAIL")} parts={parts} weapon={plan.Changed.FirstOrDefault().Card} fail={fail}";
    }
}
