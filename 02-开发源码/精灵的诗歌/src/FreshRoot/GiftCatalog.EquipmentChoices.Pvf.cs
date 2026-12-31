// FIX-0026 制作自选装备规则.py. Only verified CN100 equipment choices.
namespace FreshRoot;

public static partial class GiftCatalog
{
    internal static ChoiceRule EquipmentChoice(long source) => source switch
    {
        // 哈林、泰波尔斯五盒的每日 06:00 只收回未开的盒子。EQU 无期限，限制跟随新件。
        490703921 or 490703922 or 490705070 or 490705071 => ChoiceRule.NoDisassembly,
        490705072 => ChoiceRule.NoDisassembly | ChoiceRule.NoEpicExchange,
        // 整组、指定套装及单选共用逐格保存。领取后 30 天的装备在 ApplyNativeChoice 记录到期时间。
        490013849 or >=490014071 and <=490014073 or >=490704551 and <=490704553 =>
            ChoiceRule.NoDisassembly,
        490704550 => ChoiceRule.NoDisassembly | ChoiceRule.Attributes,
        490703923 => ChoiceRule.NoEpicExchange,
        490023478 or 490023637 or 490023667 or 490024385 or 490024892 or 490705251 or 490709782 =>
            ChoiceRule.NoEpicExchange,
        10314701 or 10314988 or 10314998 or 10314999 or 10315000 or 10315001 or 10315002 or 10315170 or
        10315292 or 10315302 or 10315303 or 10315304 or 10315305 or 10315306 or 10315495 or 10315905 or
        10315915 or 10315916 or 10315917 or 10315918 or 10315919 or 10316268 or 10316269 or 10316270 or
        10316271 or 10316272 or 10316392 or 10316402 or 10316403 or 10316404 or 10316405 or 10316406 or
        10316659 or 10317049 or 10317059 or 10317060 or 10317061 or 10317062 or 10317063 or 10317286 or
        10318012 or 10318022 or 10318023 or 10318024 or 10318025 or 10318026 or 10318667 or 10318677 or
        10318678 or 10318679 or 10318680 or 10318681 or 10318835 or 10318836 or 10318897 or 10318961 or
        10318962 or 10318963 or 10318964 or 10318965 or 10318968 or 10319511 or 10319542 or 10319552 or
        10319553 or 10319554 or 10319555 or 10319556 or 10319672 or 10319675 or 10319753 or 10319763 or
        10319764 or 10319765 or 10319766 or 10319767 or 10319809 or 10320018 or 10320019 or 10320020 or
        10320021 or 10320022 or 10320023 or 10320733 or 10320953 or 10320954 or 10320955 or 10320956 or
        10320957 or 10321173 or 10321174 or 10321175 or 10321176 or 10321177 or 10321178 or 10321197 or
        490011355 or 490011356 or 490013216 or 490013750 or 490014169 or 490014328 or 490015855 or 490016103 or
        490016507 or 490016889 or 490016891 or 490016892 or 490016893 or 490016894 or 490016895 or 490016953 or
        490017108 or 490017187 or 490017287 or 490017319 or 490017753 or 490018100 or 490018581 or 490018865 or
        490018866 or 490019011 or 490019012 or 490019013 or 490019014 or 490019015 or 490019016 or 490019071 or
        490019503 or 490019506 or 490019507 or 490019509 or 490019510 or 490019511 or 490019512 or 490019516 or
        490020066 or 490020069 or 490020070 or 490020072 or 490020073 or 490020074 or 490020075 or 490020079 or
        490020511 or 490020512 or 490020513 or 490020514 or 490020515 or 490020609 or 490020610 or 490020650 or
        490020651 or 490020653 or 490020654 or 490020655 or 490020843 or 490020844 or 490020867 or 490020868 or
        490020870 or 490020871 or 490020872 or 490021268 or 490021272 or 490021435 or 490021452 or 490021521 or
        490021522 or 490021532 or 490021533 or 490021534 or 490021535 or 490021536 or 490021566 or 490021898 or
        490021903 or 490021904 or 490021914 or 490021915 or 490021916 or 490021917 or 490021918 or 490022534 or
        490022537 or 490022538 or 490022540 or 490022541 or 490022542 or 490022543 or 490022547 or 490022583 or
        490022712 or 490023108 =>
            ChoiceRule.NoDisassembly,
        490016950 or 490018096 or 490018862 or 490019502 or 490020065 or 490020606 or 490020840 or 490021515 or
        490021897 or 490022533 or 490023107 =>
            ChoiceRule.NoDisassembly | ChoiceRule.Attributes,
        490023272 =>
            ChoiceRule.NoDisassembly | ChoiceRule.NoAssault,
        10318834 or 10319673 or 490011482 or 490011483 or 490011484 or 490011485 or 490011486 or 490011487 or
        490011488 or 490011489 or 490011490 or 490011491 or 490013720 or 490013721 or 490013722 or 490013723 or
        490014126 or 490016212 or 490016213 or 490016214 or 490016215 or 490016216 or 490016217 or 490016218 or
        490016219 or 490016220 or 490016221 or 490016222 or 490016223 or 490016224 or 490016354 or 490016504 or
        490016684 or 490019005 or 490019006 or 490019007 or 490020217 or 490020264 or 490021835 or 490022017 or
        490022018 or 490022584 or 490022704 or 490022758 or 490023320 or 490023685 or 490024813 or 490025073 or
        490025244 or 490025322 or 490025597 or 490025598 or 490026513 =>
            ChoiceRule.NoDisassembly | ChoiceRule.NoEpicExchange,
        490021601 =>
            ChoiceRule.NoDisassembly | ChoiceRule.NoEpicExchange | ChoiceRule.PerfectGrade,
        10314781 or 490013529 or 490014053 or 490014559 or 490017361 or 490018580 or 490019010 or 490020432 or
        490021840 or 490022585 or 490022968 or 490022985 or 490023368 =>
            ChoiceRule.NoDisassembly | ChoiceRule.NoEpicExchange | ChoiceRule.Attributes,
        10318941 or 490014239 or 490022692 =>
            ChoiceRule.NoDisassembly | ChoiceRule.NoEpicExchange | ChoiceRule.Attributes | ChoiceRule.PerfectGrade,
        490023273 or 490025657 =>
            ChoiceRule.NoDisassembly | ChoiceRule.NoEpicExchange | ChoiceRule.NoAssault,
        490023274 or 490024777 =>
            ChoiceRule.NoDisassembly | ChoiceRule.NoEpicExchange | ChoiceRule.NoAssault | ChoiceRule.Attributes,
        // 两版 STK 的分解、交换、装备品级和每页强化锻造，另核简中说明中的合成限制。
        10305828 or 10305829 => ChoiceRule.PerfectGrade,
        // 旧时限表已移除绝对截止。奖励按原 EQU、原选项和实例限制发放，冷却从来源 STK 读。
        10301538 or 10303201 or 490008545 or 490010554 or 490010741 or 490011408 or 490011512 or 490011513 or 490012144 or
        490012746 or 490012763 or 490012764 or 490012865 or 490012866 or 490013051 =>
            ChoiceRule.NoDisassembly,
        490011389 or 490012857 => ChoiceRule.NoDisassembly | ChoiceRule.Artifact,
        >=490011167 and <=490011175 or 490011179 or >=490011754 and <=490011762 or
        490011413 or 490011766 or 490011783 or >=490011888 and <=490011896 or 490012465 =>
            ChoiceRule.NoDisassembly | ChoiceRule.NoEpicExchange,
        >=490013511 and <=490013513 or 490014068 or 490014108 or 490014178 or 490014193 or 490705283 =>
            ChoiceRule.NoDisassembly | ChoiceRule.NoEpicExchange,
        490014769 or 490014770 => ChoiceRule.NoDisassembly | ChoiceRule.NoSynthesis,
        490015854 or 490016806 or 490016952 or 490017286 or 490018099 or 490018857 or 490020602 or
        >=490708226 and <=490708228 or >=490708331 and <=490708333 or >=490708750 and <=490708752 or
        >=490708888 and <=490708890 or >=490708929 and <=490708931 =>
            ChoiceRule.NoDisassembly | ChoiceRule.Artifact,
        >=490016205 and <=490016211 or 490016316 =>
            ChoiceRule.NoDisassembly | ChoiceRule.NoEpicExchange | ChoiceRule.Artifact,
        490016735 =>
            ChoiceRule.NoDisassembly | ChoiceRule.NoSynthesis | ChoiceRule.PerfectGrade | ChoiceRule.Attributes,
        490016737 or 490016738 =>
            ChoiceRule.NoDisassembly | ChoiceRule.NoSynthesis | ChoiceRule.PerfectGrade,
        490024775 or >=490709736 and <=490709738 or >=490709740 and <=490709742 or 490709746 or 490709758 or 490709771 =>
            ChoiceRule.NoDisassembly | ChoiceRule.NoSynthesis | ChoiceRule.NoAssault,
        490024776 or 490709745 or 490709757 or 490709770 =>
            ChoiceRule.NoDisassembly | ChoiceRule.NoSynthesis | ChoiceRule.NoAssault | ChoiceRule.NoEpicExchange,
        490024865 =>
            ChoiceRule.NoDisassembly | ChoiceRule.NoSynthesis | ChoiceRule.NoEpicExchange | ChoiceRule.Attributes,
        490709743 =>
            ChoiceRule.NoDisassembly | ChoiceRule.NoSynthesis | ChoiceRule.NoAssault | ChoiceRule.Attributes,
        490001321 or 490002312 => ChoiceRule.Artifact | ChoiceRule.Attributes | ChoiceRule.NoDisassembly,
        490015982 => ChoiceRule.Attributes | ChoiceRule.NoDisassembly | ChoiceRule.NoSynthesis,
        490708221 or 490708315 or 490708734 or 490708872 or 490708916 =>
            ChoiceRule.Attributes | ChoiceRule.NoDisassembly,
        490025188 => ChoiceRule.NoEpicExchange | ChoiceRule.NoAssault,
        490017206 => ChoiceRule.NoDisassembly | ChoiceRule.Attributes,
        490013832 => ChoiceRule.NoDisassembly | ChoiceRule.Artifact,
        10314580 => ChoiceRule.Attributes,
        // 同时核对每页的 [booster equipment grade]。5 是最上级区间，6 是固定满品。
        10318934 or 10318937 or 10320046 or 490020575 or >=490021598 and <=490021600 or
            490021605 or 490022002 or >=490022969 and <=490022971 =>
            ChoiceRule.NoDisassembly | ChoiceRule.NoEpicExchange | ChoiceRule.TopGrade,
        10318936 => ChoiceRule.NoDisassembly | ChoiceRule.NoEpicExchange | ChoiceRule.TopGrade | ChoiceRule.Attributes,
        490026512 => ChoiceRule.NoDisassembly | ChoiceRule.NoEpicExchange,
        >=10313965 and <=10313968 => ChoiceRule.NoDisassembly | ChoiceRule.Artifact,
        10314782 => ChoiceRule.NoDisassembly | ChoiceRule.Artifact | ChoiceRule.Attributes,
        >=10315832 and <=10315834 or 10317285 or 10319671 or 10319808 or 10320732 or
            490014101 or 490024982 => ChoiceRule.NoDisassembly,
        _ => ExtraEquipmentChoice(source)
    };

    private static string BlockedGearRule(long source) => source switch
    {
        490014457 or 490014458 or 490014459 or 490014460 =>
            "装备自身有效期",
        _ => null
    };

    // Intrinsic EQU [impossible contents], independent of the source box.
    internal static bool ChoiceNoTransportStone(long item) => item switch
    {
        100301034 or 100301035 or 100301036 or 100312744 or 100312745 or 100312746 or 100322623 or 100322624 => true,
        100322625 or 100344527 or 100345109 or 100345110 or 100345111 or 100352839 or 100353290 or 100353291 => true,
        100353292 or 100390011 or 100390249 or 100390250 or 100390251 or 101000805 or 101010950 or 101020754 => true,
        101030827 or 101040548 or 102000569 or 102010632 or 102020538 or 102030537 or 102040600 or 104000608 => true,
        104010592 or 104020586 or 104030592 or 104040606 or 106000555 or 106010584 or 106020629 or 106030659 => true,
        106040532 or 108000558 or 108010546 or 108020462 or 108030567 or 108040515 or 109000524 or 109010481 => true,
        109030453 or 109040355 or 114000284 or 114010266 or 114020175 or 114030175 or 116000187 or 116010161 => true,
        116020163 or 116030201 or 400300070 or 400300071 or 400310070 or 400310071 or 400320074 or 400320075 => true,
        _ => false
    };
}
