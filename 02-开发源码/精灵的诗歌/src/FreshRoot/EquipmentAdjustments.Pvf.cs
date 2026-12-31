using System.Collections.Generic;
namespace FreshRoot;

// 固定工具导出的 CN100 stackable.lst 和 .stk。含启动器恢复索引的原版道具。
// 15 和 897 在原生调整窗口单独识别。未在实装登记的脚本不启用。
public static partial class EquipmentAdjustments
{
    internal static bool NoAssault(long item) => item is
        490023781 or 490023782 or 490024499 or 490025479 or 490025681 or 490025786 or 490708806 or 490708990 or
        490709225 or 490709316 or 490709317 or 490709386 or 490709387 or 490709388 or 490709514 or 490709676 or
        490710272 or 490710273 or 490710318 or 490710372 or 490710424 or 490710645 or 490710646 or 490710732 or
        490710735 or 490710938 or 490711025;
    internal static bool VillageOnly(long item) => item is
        10312630;

}
