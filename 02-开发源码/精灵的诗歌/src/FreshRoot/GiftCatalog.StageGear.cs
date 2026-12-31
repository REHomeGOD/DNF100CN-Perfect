#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace FreshRoot;

public static partial class GiftCatalog
{
    // 仅这批 CN100 的原生 STK。0 表示没有 COS 组，-1 表示本规则不处理。
    // [booster result period restrict item] 是限制组号，不是装备租期。
    private static int StageGroup(long source) => source switch
    {
        490016073 or 490017763 or 490018961 or 490018962 or 490018992 or 490018995 or 490019004 or
        490019489 or 490019495 or 490019496 or 490019500 or 490020052 or 490020058 or 490020059 or
        490020063 or 490022520 or 490022526 or 490022527 or 490022531 or 490023083 or 490023090 or
        490023091 or 490023098 or 490709724 or 490709726 or 490709733 or
        490019940 or 490024724 or 490025384 or 490025592 => 0,
        >=490022755 and <=490022757 or >=490022959 and <=490022967 => 1,
        >=490022849 and <=490022887 when (source-490022849)%10<9 => 2+(int)(source-490022849)/10,
        >=490022889 and <=490022923 when (source-490022889)%12<11 => 6+(int)(source-490022889)/12,
        490025135 or 490025136 => 13,
        >=490024987 and <=490025031 => 13+(int)(source-490024987)/9,
        >=490025032 and <=490025064 => 18+(int)(source-490025032)/11,
        // 15 个地下城每个 9 档，第十项为单独的攻坚奖励，不属于这组。
        >=490022160 and <=490022308 when (source-490022160)%10<9 => 13+(int)(source-490022160)%10,
        _ => -1
    };

    internal static bool RestrictedGearPool(long source) =>
        StageGroup(source)>=0 && !ModCatalog.Data.Gifts.ContainsKey(source);

    internal static bool StageExchangeLimit(long source) => StageGroup(source)==21;
    internal static bool SupportSynthesisLimit(long source) => source is 490709724 or 490709726 or 490709733;

    private static void CheckStageScript(long source,string text,long now)
    {
        int group=StageGroup(source);
        // periodrestrictitemproperties.cos 的两批临时规则分别到 2021-09-14、2022-03-24 的 06:00。
        // 不能把已结束的临时分解产物补给玩家。STK 单列的实例限制仍随本次装备保存。
        bool roomPool=source is >=490022160 and <=490022308;
        if(group<0 || (group>0 && now<(group<=8 ? 1631570400L : 1648072800L)) ||
            !roomPool && !RestoredNativeStacks.Calendar(source) ||
            !text.Contains("[set disjoint instance type]",StringComparison.Ordinal) ||
            text.Contains("[set epic exchange instance type]",StringComparison.Ordinal)!=(group==21) ||
            Section(text,"booster result period restrict item")!=(group==0 ? "" : group.ToString()) ||
            !Section(text,"stackable type").StartsWith("`[booster]`",StringComparison.Ordinal))
            throw new InvalidDataException(MissingPool);
    }

    private static void CheckStageDelivery(CharRow row,long source,List<Reward> rewards)
    {
        long aura=source switch
        {
            490019940=>401590082,490024724=>401590146,490025384=>401590157,490025592=>401590159,
            _=>0
        };
        if(aura!=0)
        {
            // 这四件永久光环均为原版光环栏，不可分解、合成。
            if(rewards.Count!=1 || rewards[0] is not {Kind:"avatar",Count:1,Ability:0} ||
                rewards[0].Item!=aura || AvatarSlot(aura)!=9 || AvatarServices.DisjointGrade(row,aura,0)!=0 ||
                AvatarServices.Material(row.Job,aura)!=null)
                throw new InvalidDataException(MissingPool);
            return;
        }
        bool set=source is 490018961 or 490019489 or 490020052 or 490022520 or 490023083;
        bool title=source is 490016073 or 490017763 or 490018962;
        if(rewards.Count!=(set?3:1))throw new InvalidDataException(MissingPool);
        int slots=0;
        foreach(var item in rewards)
        {
            int part=EquipmentMetadata.WornSlot(item.Item);
            if(item is not {Kind:"equipment",Count:1,Upgrade:0,Forge:0} ||
                part is <11 or >23 || (part==17)!=title ||
                title && NativeWearDays.Days(item.Item,source)!=30)
                throw new InvalidDataException(MissingPool);
            slots|=1<<part;
        }
        if(set && slots!=((1<<21)|(1<<22)|(1<<23)))throw new InvalidDataException(MissingPool);
    }
}

