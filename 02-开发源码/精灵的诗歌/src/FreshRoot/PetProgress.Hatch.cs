#nullable enable
using System.Collections.Generic;

namespace FreshRoot;

internal static partial class PetProgress
{
    // 只在查原表属性、名望时使用。背包、通信和存档始终用原号。
    internal static uint NativeStatItem(uint id) => id switch
    {
        63223 => 2747521, 63225 => 2747523, 63227 => 2747525, _ => id
    };

    // Only resolve conflicts recorded in the CN100 creature/equipment tables.
    // Keep the generated table intact. A future corrected pair takes precedence.
    private static void ResolveNativeEggs(Dictionary<uint, Form> forms)
    {
        void Pair(uint egg, int originalKind, uint item, int kind)
        {
            if (!forms.TryGetValue(egg, out var source) ||
                source is not { Egg:true, Max:>0, Output:0 } || source.Kind != originalKind ||
                !forms.TryGetValue(item, out var target) ||
                target is not { Egg:false, Max:>0 } || target.Kind != kind) return;
            forms[egg] = source with { Kind = kind, Output = item };
        }

        // FIX-0026 同版联动旧盒。克隆同一物种的原形态，保留老蛋和老成宠的物品号。
        void LegacyPair(uint egg,uint originalEgg,int species)
        {
            if (forms.ContainsKey(egg) || forms.ContainsKey(egg+1) ||
                !forms.TryGetValue(originalEgg,out var source) || !source.Egg ||
                source.Kind!=species || source.Output!=originalEgg+1 ||
                !forms.TryGetValue(source.Output,out var grown) || grown.Egg || grown.Kind!=species ||
                source.Max==0 || source.Max!=grown.Max)
                throw new System.IO.InvalidDataException("旧礼包宠物与同版孵化表不一致。");
            forms.Add(egg,source with { Output=egg+1 });
            forms.Add(egg+1,grown);
        }
        LegacyPair(63222,2747520,182);
        LegacyPair(63224,2747522,180);
        LegacyPair(63226,2747524,181);

        Pair(63157, 122, 63158, 122);           // egg_woodendoll_period.equ 的明确孵化目标
        Pair(2681358, 87, 2681359, 88);         // 黑炭头, not the brown variant
        Pair(2747354, 218, 63291, 219);         // explicit output, stats and period all agree
        Pair(100330807, 20001, 100330806, 20000); // 巫女桔梗, second species tag
        Pair(100980071, 565, 100990088, 565);   // egg_navy -> navy, same species and stats
    }
}
