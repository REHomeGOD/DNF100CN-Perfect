#nullable enable

namespace FreshRoot;

// 同版 38 张 MAP 的 [hellparty] 与 etc/hellparty.etc。保留原行、重复成员和原相对权重。
// 每组成员是原代码和 N29 类型。普通怪物用 0，敌方 APC 用 5。
internal sealed partial class ManualHellPillar
{
    private static readonly Group G4 = new(20,[(205,5),(61814,0),(203,5),(204,5)]);
    private static readonly Group G6 = new(20,[(10620,5),(15603,5),(10618,5),(25617,5)]);
    private static readonly Group G14 = new(20,[(15606,5),(15606,5),(15606,5),(15606,5),(15606,5),(15606,5)]);
    private static readonly Group G31 = new(20,[(1506,5),(1506,5),(1506,5),(1506,5),(1506,5)]);
    private static readonly Group G32 = new(20,[(30004,5),(30004,5),(30004,5),(30004,5),(30004,5)]);
    private static readonly Group G33 = new(20,[(10626,5),(10626,5),(10626,5),(10626,5),(10626,5)]);
    private static readonly Group G34 = new(20,[(10626,5),(10626,5),(10626,5)]);
    private static readonly Group G35 = new(20,[(30003,5),(30003,5),(30003,5),(30003,5),(30003,5)]);
    private static readonly Group G36 = new(20,[(30003,5),(30003,5),(30003,5)]);
    private static readonly Group G37 = new(20,[(1510,5),(5411,5),(10629,5),(15412,5)]);
    private static readonly Group G38 = new(20,[(20420,5),(20421,5),(20422,5)]);
    private static readonly Group G39 = new(20,[(20423,5),(20421,5),(20422,5)]);
    private static readonly Group G40 = new(20,[(20423,5),(20420,5),(20422,5)]);
    private static readonly Group G41 = new(20,[(20423,5),(20420,5),(20421,5)]);
    private static readonly Group G42 = new(20,[(30004,5),(30004,5),(30004,5),(1506,5),(1506,5),(1506,5),(1506,5)]);
    private static readonly Group G43 = new(20,[(20423,5),(20420,5),(20421,5),(20422,5)]);
    private static readonly Group G44 = new(20,[(10627,5),(10627,5),(10627,5),(10627,5),(10627,5),(56717,0)]);
    private static readonly Group G91 = new(20,[(5609,5),(10624,5),(15608,5),(20610,5)]);
    private static readonly Group G96 = new(20,[(5607,5),(10623,5),(15605,5),(616,5)]);
    private static readonly Group G100 = new(20,[(5607,5),(10623,5),(620,5),(5606,5)]);
    private static readonly Group G108 = new(20,[(436,5),(437,5)]);
    private static readonly Group G109 = new(20,[(436,5)]);
    private static readonly Group G110 = new(20,[(439,5),(441,5)]);
    private static readonly Group G111 = new(20,[(440,5),(441,5)]);
    private static readonly Group G112 = new(20,[(437,5)]);
    private static readonly Group G113 = new(20,[(438,5),(441,5)]);
    private static readonly Group G114 = new(20,[(439,5),(441,5)]);
    private static readonly Group G115 = new(20,[(440,5),(441,5)]);
    private static readonly Group G116 = new(20,[(437,5),(441,5),(441,5)]);
    private static readonly Group G117 = new(20,[(438,5),(440,5),(441,5)]);
    private static readonly Group G118 = new(20,[(439,5),(440,5),(441,5)]);
    private static readonly Group G119 = new(20,[(439,5),(438,5),(441,5)]);
    private static readonly Group G120 = new(20,[(436,5),(441,5),(441,5)]);
    private static readonly Group G125 = new(25,[(1050,0)]);
    private static readonly Group G126 = new(25,[(1051,0)]);
    private static readonly Group G127 = new(25,[(1052,0)]);
    private static readonly Group G128 = new(25,[(1053,0)]);
    private static readonly Group G135 = new(20,[(442,5)]);
    private static readonly Group G136 = new(20,[(20444,5),(20445,5)]);
    private static readonly Group G137 = new(20,[(5418,5)]);
    private static readonly Group G138 = new(20,[(15418,5)]);
    private static readonly Group G139 = new(20,[(40402,5)]);
    private static readonly Group G140 = new(20,[(30409,5)]);
    private static readonly Group G151 = new(20,[(25405,5),(25406,5),(25407,5)]);
    private static readonly Group G152 = new(20,[(30410,5),(30410,5)]);
    private static readonly Group G153 = new(20,[(25405,5),(25406,5),(30410,5)]);
    private static readonly Group G154 = new(20,[(30410,5),(25407,5),(25408,5)]);
    private static readonly Group G155 = new(20,[(20438,5),(36404,5)]);
    private static readonly Group G156 = new(20,[(443,5),(25409,5)]);
    private static readonly Group G157 = new(20,[(10414,5),(25409,5)]);
    private static readonly Group G158 = new(20,[(443,5),(10414,5)]);
    private static readonly Group G159 = new(20,[(30410,5),(30410,5),(30410,5)]);
    private static readonly Group G161 = new(20,[(25409,5),(25407,5),(25408,5)]);
    private static readonly Group G162 = new(20,[(40401,5)]);
    private static readonly Group G163 = new(20,[(25405,5),(25406,5),(25407,5),(25408,5)]);
    private static readonly Group G164 = new(20,[(25405,5),(25407,5),(25408,5)]);
    private static readonly Group G165 = new(20,[(10414,5),(25406,5)]);
    private static readonly Group G166 = new(40,[(25415,5),(1522,5),(10631,5)]);
    private static readonly Group G167 = new(30,[(25415,5),(1522,5)]);
    private static readonly Group G168 = new(30,[(1522,5),(10631,5)]);
    private static readonly Group G169 = new(40,[(25625,5),(25626,5),(10510,5)]);
    private static readonly Group G170 = new(30,[(25625,5),(10510,5)]);
    private static readonly Group G171 = new(30,[(25625,5),(25626,5)]);
    private static readonly Group G172 = new(40,[(55015,5),(36454,5),(20450,5),(1010,5)]);
    private static readonly Group G173 = new(30,[(55015,5),(36454,5),(20450,5)]);
    private static readonly Group G174 = new(30,[(55015,5),(20450,5),(1010,5)]);
    private static readonly Group G175 = new(40,[(21113,5),(206,5),(55501,5)]);
    private static readonly Group G176 = new(30,[(21113,5),(55501,5)]);
    private static readonly Group G177 = new(30,[(206,5),(55501,5)]);
    private static readonly Group G187 = new(20,[(65002,5),(25409,5)]);
    private static readonly Group G188 = new(20,[(65003,5),(25409,5)]);
    private static readonly Group G189 = new(20,[(65002,5),(65003,5)]);
    private static readonly Group G211 = new(20,[(65745,0),(65746,0),(65747,0)]);
    private static readonly Group G212 = new(20,[(65749,0),(65750,0),(65751,0)]);
    private static readonly Group G213 = new(20,[(65745,0),(65746,0),(65749,0),(65750,0)]);
    private static readonly Group G214 = new(20,[(65745,0),(65747,0),(65749,0),(65751,0)]);
    private static readonly Group G215 = new(20,[(65746,0),(65747,0),(65750,0),(65751,0)]);
    private static readonly Group G216 = new(30,[(107010514,0),(107010515,0),(107010516,0)]);
    private static readonly Group G217 = new(30,[(107010517,0),(107010518,0),(107010519,0)]);
    private static readonly Group G218 = new(40,[(107000273,0),(107000274,0),(107000275,0)]);
    private static readonly Group G219 = new(16,[(107010514,0),(107010515,0),(107010516,0),(107000276,0)]);
    private static readonly Group G220 = new(16,[(107010517,0),(107010518,0),(107010519,0),(107000276,0)]);
    private static readonly Group G221 = new(16,[(107000273,0),(107000274,0),(107000275,0),(107000276,0)]);
    private static readonly Group G222 = new(16,[(107010514,0),(107010515,0),(107010516,0),(107000277,0)]);
    private static readonly Group G223 = new(16,[(107010517,0),(107010518,0),(107010519,0),(107000277,0)]);
    private static readonly Group G224 = new(20,[(107000273,0),(107000274,0),(107000275,0),(107000277,0)]);

    // 依次为 A 第一段、A 第二段、B 第一段。没有 B 的门只接受 A。
    private static readonly Pools Ghent = new(
        [G125,G126,G127,G128],
        [G33,G35,G42],
        [G31,G32,G34,G36,G37]);
    private static readonly Pools Train = new(
        [G125,G126,G127,G128],
        [G33,G35,G42,G43,G44],
        [G31,G32,G34,G36,G37,G38,G39,G40,G41]);
    private static readonly Pools Haze = new(
        [G125,G126,G127,G128],
        [G14,G33,G35,G42,G43,G44,G91],
        [G31,G32,G34,G36,G37,G38,G39,G40,G41,G96,G100]);
    private static readonly Pools TimeGate = new(
        [G135,G136,G137,G138,G139,G140,G162],
        [G4,G6,G33,G35,G108,G109,G110,G111,G112,G113,G114,G115],
        [G116,G117,G118,G119,G120]);
    private static readonly Pools PowerStation = new(
        [G125,G126,G127,G128],
        [G155,G156,G157,G158,G159,G163,G187,G188,G189],
        [G151,G152,G153,G154,G165,G161,G164]);
    private static readonly Pools Castle = new(
        [G125,G126,G127,G128],
        [G166,G169,G172,G175],
        [G176,G177,G167,G168,G170,G171,G173,G174]);
    private static readonly Pools Furnace = new(
        [G125,G125,G126,G126,G127,G127,G128,G128],
        [G166,G166,G169,G169,G172,G172,G175,G175],
        [G176,G176,G177,G177,G167,G167,G168,G168,G170,G170,G171,G171,G173,G173,G174,G174]);
    private static readonly Pools Metro = new(
        [G125,G125,G126,G126,G127,G127,G128,G128],
        [G211,G212,G213,G214,G215],
        []);
    private static readonly Pools Harlem = new(
        [G125,G125,G126,G126,G127,G127,G128,G128],
        [G216,G217,G218],
        []);
    private static readonly Pools HarlemStar = new(
        Harlem.First,
        [G219,G220,G221,G222,G223,G224],
        []);

    // 旧 11 门沿用原号段。新 21 门分开三段，每格按 8 个席位留号。
    private static readonly Gate Gate21451 = new(8960,30528,Ghent); // 追击歼灭战
    private static readonly Gate Gate60050 = new(9088,30519,Train); // 列车上的海贼
    private static readonly Gate Gate60051 = new(9216,30528,Train); // 夺回西部线
    private static readonly Gate Gate60056 = new(9344,30519,Haze); // 雾都赫伊斯
    private static readonly Gate Gate60057 = new(9472,30519,Haze); // 阿登高地
    private static readonly Gate Gate60066 = new(9600,16012,TimeGate); // 格兰之火
    private static readonly Gate Gate23312 = new(9728,16012,TimeGate); // 瘟疫之源
    private static readonly Gate Gate23333 = new(9856,16012,TimeGate); // 卡勒特之初
    private static readonly Gate Gate23373 = new(9984,16012,TimeGate); // 绝密区域
    private static readonly Gate Gate23392 = new(10112,16012,TimeGate); // 昔日悲鸣
    private static readonly Gate Gate60065 = new(10240,16012,TimeGate); // 凛冬
    private static readonly Gate Gate60064 = new(10368,16012,TimeGate); // 谜之觉悟
    private static readonly Gate Gate60067 = new(10496,30528,PowerStation); // 克雷发电站
    private static readonly Gate Gate60068 = new(10624,30528,PowerStation); // 普鲁兹发电站
    private static readonly Gate Gate60069 = new(10752,30528,PowerStation); // 特伦斯发电站
    private static readonly Gate Gate60070 = new(10880,30528,PowerStation); // 格兰迪发电站
    private static readonly Gate Gate60078 = new(11008,30528,Castle); // 倒悬的瞭望台
    private static readonly Gate Gate60079 = new(11136,30528,Castle); // 卢克的聚光镜
    private static readonly Gate Gate60080 = new(11264,30528,Castle); // 钢铁之臂
    private static readonly Gate Gate60081 = new(11392,30528,Furnace); // 能源熔炉
    private static readonly Gate Gate60082 = new(11520,30528,Castle); // 光之舞会
    private static readonly Gate Gate60083 = new(8192,30528,Metro); // 时间广场
    private static readonly Gate Gate60084 = new(8256,30528,Metro); // 兽人峡谷
    private static readonly Gate Gate60085 = new(8320,30528,Metro); // 恐怖的栖息地
    private static readonly Gate Gate60086 = new(8384,30528,Metro); // 疾风地带
    private static readonly Gate Gate60087 = new(8448,30528,Metro); // 红色魔女之森
    private static readonly Gate Gate313161 = new(8512,30528,Harlem); // 亡命杀镇
    private static readonly Gate Gate313162 = new(8576,30528,Harlem); // 全蚀市场
    private static readonly Gate Gate313163 = new(8640,30528,Harlem); // 黑暗都市
    private static readonly Gate Gate313164 = new(8704,30528,Harlem); // 第九隔离区
    private static readonly Gate Gate313165 = new(8768,30528,Harlem); // 皇家娱乐
    private static readonly Gate Gate313166 = new(8832,30528,Harlem); // 搏击俱乐部

    private static readonly Gate Gate313167 = new(11648,30528,HarlemStar);
    private static readonly Gate Gate313168 = new(11712,30528,HarlemStar);
    private static readonly Gate Gate313169 = new(11776,30528,HarlemStar);
    private static readonly Gate Gate313170 = new(11840,30528,HarlemStar);
    private static readonly Gate Gate313171 = new(11904,30528,HarlemStar);
    private static readonly Gate Gate313172 = new(11968,30528,HarlemStar);

    private static Gate? Lookup(uint map) => map switch
    {
        21451 => Gate21451,
        60050 => Gate60050,
        60051 => Gate60051,
        60056 => Gate60056,
        60057 => Gate60057,
        60066 => Gate60066,
        23312 => Gate23312,
        23333 => Gate23333,
        23373 => Gate23373,
        23392 => Gate23392,
        60065 => Gate60065,
        60064 => Gate60064,
        60067 => Gate60067,
        60068 => Gate60068,
        60069 => Gate60069,
        60070 => Gate60070,
        60078 => Gate60078,
        60079 => Gate60079,
        60080 => Gate60080,
        60081 => Gate60081,
        60082 => Gate60082,
        60083 => Gate60083,
        60084 => Gate60084,
        60085 => Gate60085,
        60086 => Gate60086,
        60087 => Gate60087,
        313161 => Gate313161,
        313162 => Gate313162,
        313163 => Gate313163,
        313164 => Gate313164,
        313165 => Gate313165,
        313166 => Gate313166,
        313167 => Gate313167,
        313168 => Gate313168,
        313169 => Gate313169,
        313170 => Gate313170,
        313171 => Gate313171,
        313172 => Gate313172,
        _ => null
    };
}
