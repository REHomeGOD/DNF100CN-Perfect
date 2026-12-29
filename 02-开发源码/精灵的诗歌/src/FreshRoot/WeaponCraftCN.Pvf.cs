#nullable enable
using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Text.Json;

namespace FreshRoot;

// [grade], then three [limit upgradable level] entries; -1 means
// [impossible contents]. Last two columns mark enchant and special rules.
// Source: Script_CN100 equipment.lst, weapon rows. No fallback grade for
// a custom weapon. Only apply the existing-item prohibitions to matched IDs.
internal static class WeaponCraftCN
{
    // 固定鍛造券：階段、成功率（%）、限定武器。內容取自同版 PVF。
    internal sealed record ForgeRule(byte Stage,int Chance,HashSet<uint>? Targets=null)
    {
        internal bool Allows(uint weapon,byte current) => current<Stage && (Targets==null || Targets.Contains(weapon));
    }
    private static readonly Dictionary<long,ForgeRule> FixedForge=new()
    {
        [10003913L] = new ForgeRule(3, 10),
        [10003914L] = new ForgeRule(3, 30),
        [10003915L] = new ForgeRule(5, 10),
        [10003916L] = new ForgeRule(5, 30),
        [10005283L] = new ForgeRule(5, 100, new HashSet<uint>
        {
            401000005u, 401000006u, 401010005u, 401010006u, 401020005u, 401020006u, 401030005u, 401030006u, 401040005u, 401040006u,
            402000005u, 402000006u, 402010005u, 402010006u, 402020005u, 402020006u, 402030005u, 402030006u, 402040005u, 402040006u,
            404000012u, 404000013u, 404010013u, 404010014u, 404020012u, 404020013u, 404030013u, 404030014u, 404040013u, 404040014u,
            406000005u, 406000006u, 406010005u, 406010006u, 406020005u, 406020006u, 406030005u, 406030006u, 406040005u, 406040006u,
            408000007u, 408000008u, 408010007u, 408010008u, 408020008u, 408020009u, 408030007u, 408030008u, 408040007u, 408040008u,
            409000005u, 409000006u, 409010005u, 409010006u, 409020005u, 409020006u, 409040025u, 409040026u, 414000040u, 414010040u
        }),
        [490006985L] = new ForgeRule(5, 100, new HashSet<uint>
        {
            401000005u, 401000006u, 401010005u, 401010006u, 401020005u, 401020006u, 401030005u, 401030006u, 401040005u, 401040006u,
            402000005u, 402000006u, 402010005u, 402010006u, 402020005u, 402020006u, 402030005u, 402030006u, 402040005u, 402040006u,
            404000012u, 404000013u, 404010013u, 404010014u, 404020012u, 404020013u, 404030013u, 404030014u, 404040013u, 404040014u,
            406000005u, 406000006u, 406010005u, 406010006u, 406020005u, 406020006u, 406030005u, 406030006u, 406040005u, 406040006u,
            408000007u, 408000008u, 408010007u, 408010008u, 408020008u, 408020009u, 408030007u, 408030008u, 408040007u, 408040008u,
            409000005u, 409000006u, 409010005u, 409010006u, 409020005u, 409020006u, 409040025u, 409040026u, 414000040u, 414010040u,
            414020026u, 414020034u, 414030014u, 416000013u, 416010012u, 416020012u, 416030012u
        }),
        [490012295L] = new ForgeRule(5, 100, new HashSet<uint>
        {
            101000789u, 101010933u, 101020742u, 101030809u, 101040532u, 102000555u, 102010618u, 102020524u, 102030523u, 102040590u,
            104000594u, 104010578u, 104020574u, 104030578u, 104040594u, 106000541u, 106010572u, 106020615u, 106030645u, 106040513u,
            108000544u, 108010532u, 108020450u, 108030553u, 108040501u, 109000512u, 109010469u, 109030361u, 109040343u, 114000270u,
            114010252u, 114020163u, 114030163u, 116000175u, 116010149u, 116020151u, 116030189u
        }),
        [490015889L] = new ForgeRule(5, 100, new HashSet<uint>
        {
            101000858u, 101011023u, 101020804u, 101030888u, 101040585u, 102000624u, 102010679u, 102020581u, 102030573u, 102040636u,
            104000654u, 104010637u, 104020624u, 104030637u, 104040648u, 106000604u, 106010629u, 106020673u, 106030705u, 106040577u,
            108000597u, 108010586u, 108020496u, 108030610u, 108040560u, 109000563u, 109010515u, 109030490u, 109040371u, 114000302u,
            114010283u, 114020185u, 114030185u, 116000204u, 116010178u, 116020180u, 116030218u
        }),
        [490701307L] = new ForgeRule(7, 100),
        [490707022L] = new ForgeRule(5, 100),
        [490710889L] = new ForgeRule(8, 100)
    };
    static WeaponCraftCN()=>RestoredNativeStacks.AddForging(FixedForge);
    internal static ForgeRule? ForgeTicket(long item) => FixedForge.GetValueOrDefault(item);
    private static readonly Lazy<Dictionary<long,int[]>> Data=new(()=>
    {
        using var raw=typeof(WeaponCraftCN).Assembly.GetManifestResourceStream(
            "FreshRoot.weapon-craft-cn.json.gz")!;
        using var gzip=new GZipStream(raw,CompressionMode.Decompress);
        return RestoredEquipmentCN.AddCraft(JsonSerializer.Deserialize<Dictionary<long,int[]>>(gzip)!,weapons:true);
    });

    // The other eleven upgradeable slots have no explicit per-action
    // level table in this version. Bits 0/1/2 are the separate ordinary,
    // amplification and enchanting prohibitions from their EQU scripts.
    private static readonly Lazy<Dictionary<long,int[]>> Armor=new(()=>
    {
        using var raw=typeof(WeaponCraftCN).Assembly.GetManifestResourceStream(
            "FreshRoot.armor-craft-cn.json.gz")!;
        using var gzip=new GZipStream(raw,CompressionMode.Decompress);
        return RestoredEquipmentCN.AddCraft(JsonSerializer.Deserialize<Dictionary<long,int[]>>(gzip)!,weapons:false);
    });

    // Item-intrinsic prohibition only (no character-level gate), for the
    // GM gear tools: remodel gear and items whose EQU script forbids the
    // action can never be reinforced/amplified, whatever the character.
    internal static bool ItemAllows(long item,int rule)
    {
        if (RemodelCN.Group(item)!=0) return false;
        if (EquipmentMetadata.WornSlot(item)!=11)
            return !Armor.Value.TryGetValue(item,out var other) || (other[1]&(1<<(rule-2)))==0;
        return !Data.Value.TryGetValue(item,out var meta) || meta[rule]>=0;
    }
    private static bool Allowed(CharRow row,long item,int rule)
    {
        if (!ItemAllows(item,rule)) return false;
        if (EquipmentMetadata.WornSlot(item)!=11) return true;
        return !Data.Value.TryGetValue(item,out var meta) || row.Level>=meta[rule];
    }
    internal static bool AllowUpgrade(CharRow row,long item) => Allowed(row,item,2);
    internal static bool AllowAmp(CharRow row,long item) => Allowed(row,item,3);
    internal static bool CanReinforceItem(long item) => ItemAllows(item,2);
    internal static bool CanAmplifyItem(long item) => ItemAllows(item,3);
    internal static bool AllowEnchant(long item) =>
        (!Data.Value.TryGetValue(item,out var meta) || meta[4]==0) &&
        (!Armor.Value.TryGetValue(item,out var other) || (other[1]&4)==0);

    // A paid action needs the actual grade even when the item has no
    // durability (accessories and special equipment have no repair row).
    internal static int UpgradeGrade(long item)
    {
        if (Data.Value.TryGetValue(item,out var meta)) return meta[5]==0 ? meta[0] : -1;
        return Armor.Value.TryGetValue(item,out var other) ? other[0] : -1;
    }

    internal const long Energy=3326;
    internal static bool Furnace(long item) => item is 490021327 or 490022563 or 490023513 or 490025668 or 490025777 or
        490026229 or 490026299 or 490710295 or 490710908 or
        490009757 or 490014380 or 490016590 or 490022742;

    // CN100 etc/upgrade_separate.etc [table], third and fourth fields.
    internal static readonly int[] Success=[10000,5000,5000,3000,3000,1500,1500,750];
    private static readonly float[] StepWeight=[1f,1.11f,1.21f,1.32f,1.42f,1.53f,1.63f,1.74f];
    private static readonly float[] RarityWeight=[.4f,.7f,1f,1.25f,1.4f,1.1f,1.3f,1.4f];
    private static readonly float[] HighRarityWeight=[.4f,.7f,1f,1.4f,1.4f,1.1f,1.4f,1.4f];

    internal static int Cost(CharRow row,long item,byte forge,bool portable)
    {
        if (forge>=Success.Length || RemodelCN.Group(item)!=0 || EquipmentMetadata.WornSlot(item)!=11 ||
            !Data.Value.TryGetValue(item,out var info) || info[1]<0 ||
            row.Level<info[1] || info[5]!=0 || PcRoomRental.IsRental(item) || PrivilegeRentals.Contains(item)) return 0;
        int level=EquipmentMetadata.Level(item), rarity=EquipmentMetadata.Rarity(item);
        if (level is <1 or >100 || (uint)rarity>=RarityWeight.Length) return 0;
        // A portable furnace is the sole input. Never remove item 3326 as well.
        if (portable) return 1;
        bool high=level>=96;
        if (!high && info[0] is <1 or >101) return 0;
        // [item weights by grade 100lv] uses 51 throughout 96..100.
        // For the ordinary table the row at grade n is (n,3326,ceil(n/2)).
        int units=high ? 51 : (info[0]+1)/2;
        var rates=high ? HighRarityWeight : RarityWeight;
        float factor=rates[rarity]*StepWeight[forge]+1e-7f;
        return Math.Max(1,(int)(units*factor));
    }
}
