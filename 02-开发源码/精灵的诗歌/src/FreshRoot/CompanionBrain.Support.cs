#if CN100_SHORTCUTS
namespace FreshRoot;

internal static partial class CompanionBrain
{
    // 同版 skill/*.skl 的队友效果。branch 仅为 grow 低四位，觉醒、等级和已学技能由调用方判定。
    // 只描述技能具备的能力。条件触发、蓄气、目标、冷却和是否施放均由原生战斗处理。
    private static Aid SupportKind(int job, int branch, int id) => (job, branch, id) switch
    {
        // 男鬼剑士。鬼泣的卡赞改为自身被动，剑影无此技能。
        (0, 0 or 1 or 3 or 4, 25) => Aid.Buff,             // 刀魂之卡赞
        (0, 4, 52) => Aid.Buff | Aid.Attack,                // 杀意波动

        // 气功师。男、女龙虎啸的作用对象不同。
        (1, 1, 25) => Aid.Heal | Aid.Attack,                // 奇袭幻影，接触爆炸
        (1, 1, 30 or 36) => Aid.Buff,                       // 光之兵刃、烈日气息
        (1 or 7, 1, 42) => Aid.Guard,                       // 念气罩
        (1, 1, 79) => Aid.Guard | Aid.Buff,                 // 念兽：龙虎啸，进图自动生效
        (1, 1, 100) => Aid.Cleanse | Aid.Buff | Aid.Attack, // 狂狮怒吼
        (2 or 5, 3, 43) => Aid.Guard | Aid.Buff,            // 机械师，伪装

        // 女魔法师。替身草人要受击或倒地且队员拾取，鞭挞仅召唤师有友军效果。
        (3, >= 0 and <= 5, 3) => Aid.Buff,                 // 替身草人
        (3, 1, 56) => Aid.Guard | Aid.Attack,              // 冰墙
        (3, 2, 20) => Aid.Buff | Aid.Attack,               // 鞭挞
        (3, 2, 22) => Aid.Heal | Aid.Attack,               // 冰奈斯，周期治疗
        (3, 2, 313) => Aid.Buff,                           // 融合精灵海伊伦
        (3, 5, 330) => Aid.Guard | Aid.Buff,               // 小魔女的偏爱
        (3, 5, 332 or 337) => Aid.Buff | Aid.Attack,       // 火热的爱意、死命召唤
        (3, 5, 335) => Aid.Buff,                           // 禁忌诅咒
        (3, 5, 339 or 367) => Aid.Heal | Aid.Cleanse,      // 爱之急救、细心缝补
        (3, 5, 341) => Aid.Guard | Aid.Attack,             // 林中小屋，需进入
        (3, 5, 343 or 404) => Aid.Buff | Aid.Attack,       // 开幕、终幕人偶剧场
        (3, 5, 345) => Aid.Revive,                         // 永恒的占据
        (3, 5, 349) => Aid.Buff | Aid.Attack,              // 咆哮吧！疯疯熊，延长诅咒和偏爱

        // 男圣职者。圣骑士按未学习圣灵之槌的辅助形态标注。
        (4, >= 0 and <= 4, 51) => Aid.Heal,                // 缓慢愈合
        (4, >= 0 and <= 4, 52) => Aid.Cleanse,             // 净化
        (4, 1, 19 or 45 or 84) => Aid.Buff,                // 天籁之音、荣誉祝福、天启之珠
        (4, 1, 20) => Aid.Guard | Aid.Buff,                // 守护徽章
        (4, 1, 21) => Aid.Heal | Aid.Guard | Aid.Buff,     // 生命源泉，给生者预施
        (4, 1, 22) => Aid.Guard,                           // 圣光守护
        (4, 1, 23 or 107) => Aid.Buff | Aid.Attack,        // 光之复仇、圣光十字
        (4, 1, 26) => Aid.Heal | Aid.Guard,                // 圣愈之风
        (4, 1, 27) => Aid.Guard | Aid.Attack,              // 圣光沁盾
        (4, 1, 239) => Aid.Heal | Aid.Cleanse | Aid.Attack, // 圣佑结界
        (4, 1, 240) => Aid.Guard | Aid.Buff | Aid.Attack,  // 神圣之光
        (4, 1, 288 or 289) => Aid.Buff | Aid.Attack,       // 神罚之锤：天怒、生命礼赞：神威
        (4, 3, 69) => Aid.Buff,                            // 式神：玄武
        (4, 3, 70) => Aid.Buff | Aid.Attack,               // 式神：白虎

        (6, >= 0 and <= 4, 22) => Aid.Guard | Aid.Buff | Aid.Attack, // 骨盾
        (11, 2, 69) => Aid.Guard | Aid.Attack,             // 魔镜幻影阵
        (12, 1, 35) => Aid.Guard | Aid.Attack,             // 铁壁推进
        (12, 3, 122) => Aid.Guard | Aid.Heal,              // 神光庇护，治疗需注入天使光翼
        (12, 3, 152) => Aid.Heal | Aid.Attack,             // 神圣意志：大天使降临

        // 女圣职者。未转职和其余转职的治愈祈祷只治疗自身。
        (14, >= 0 and <= 4, 6) => Aid.Cleanse,             // 净化
        (14, 1, 3) => Aid.Heal,                            // 治愈祈祷
        (14, 1, 14 or 28) => Aid.Buff,                     // 勇气祝福、神之教诲
        (14, 1, 21) => Aid.Guard | Aid.Buff,               // 守护祝福
        (14, 1, 23 or 91) => Aid.Guard | Aid.Buff | Aid.Attack, // 圣光守护、圣佑之阵
        (14, 1, 24 or 31 or 36) => Aid.Buff | Aid.Attack,  // 勇气圣歌、神光十字、圣洁之翼
        (14, 1, 30) => Aid.Revive,                         // 复苏之光
        (14, 1, 32) => Aid.Heal | Aid.Cleanse,             // 新生圣歌
        (14, 1, 33 or 121) => Aid.Buff | Aid.Attack,       // 圣光天启、祈愿·天使赞歌
        (14, 1, 92) => Aid.Heal | Aid.Attack,              // 圣光普照
        (14, 1, 120) => Aid.Buff | Aid.Attack,             // 圣言十字，强化圣歌和圣佑之阵
        (14, 3, 64) => Aid.Buff | Aid.Attack,              // 神谕：神龙雷雨祭，技能 Lv3 起

        (15, >= 0 and <= 4, 54) => Aid.Guard | Aid.Attack, // 源能护盾
        (15, 1, 62) => Aid.Buff,                           // 战术指示
        _ => Aid.None
    };
}
#endif
