#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// P5 兼容层：保留 B（S9A4）原有的 Guild.Solo 策略与老协议所需常量/判定。
// 公会数据模型与业务逻辑已切换为 poemtry-of-elves 的权威实现（Guilds.cs / CharStore.GuildClient.cs / GameServer.Guild.cs）。
internal sealed record GuildOffer(int Item, int Currency, int Cost, int Limit = 0, int Output = 0, int Amount = 0);

internal static partial class GuildCN
{
    internal const int Cost = 300000, Coin = 490011648, Potion = 10153528, Shop = 241, Merchant = 400001061;
    internal const int MonthlyGoal = 1100;
    // Guild.Solo (MOD-0008) 策略值：10 级即可建会、无名望门槛、单人推荐图额外 5 点。
    internal static readonly int Minimum = 10;
    internal static readonly int Fame = 0;
    internal static readonly int SoloBonus = 5;
    internal static bool Solo => SoloBonus > 0;

    internal static readonly string[] Tiers = ["", "初级", "中级", "高级", "守护之翼", "征服之翼"];
    // etc/guildreform.etc [guild level exp], 10 levels per class.
    internal static readonly int[] Goals =
    [
        150000,305250,465934,632241,804370,982523,1166911,1357753,1555274,1759709,
        2394478,3051465,3731446,4435226,5163638,5917545,6697839,7505443,8341313,9206439,
        11892654,14672886,17550427,20528681,23611175,26801556,30103600,33521215,37058447,40719483,
        49139864,57854958,66875081,76210908,85873489,95874260,106225059,116938135,128026169,139502284,
        159298583,179787752,200994042,222942552,245659260,269171053,293505758,318692178,344760123,371740446
    ];
    internal static readonly int[] FundsCap = [0, 2000000, 3000000, 5000000, 7000000, 10000000];
    internal static readonly int[] CoinCap = [0, 10000, 12000, 15000, 20000, 25000];
    internal static readonly int[] UpgradeCost = [0, 100000, 200000, 300000, 500000];
    internal static readonly int[] CrystalCost = [0, 1, 15, 30, 50];
    internal static readonly int[] UpgradeMinutes = [0, 5, 7, 10, 15];

    internal static bool Eligible(CharRow row) => row.Level >= Minimum && (Fame == 0 || AradRoster.GrowthFame(row) >= Fame);
    internal static bool Box(long item) => item is 490011953 or 490015906 or 490015907 or 490015908 or >=490011722 and <=490011726 or 490011833;
    internal static bool Timed(long item) => item is 490015906 or 490015907 or 490015908 or 490016162 or 490016163;
    internal static int Coins(CharRow row) => (int)Math.Clamp(CharStore.GetInventory(row).Where(i => i.ItemId == Coin).Sum(i => i.Count), 0, int.MaxValue);
    internal static int Weekly(int points) => points switch
    {
        <= 0 => 0, <= 1000 => 300, <= 3000 => 500, <= 5000 => 700, <= 8000 => 1000, <= 10000 => 1500, <= 15000 => 2000, _ => 2500
    };
    internal static GuildOffer? Offer(int id) => id switch
    {
        490011953 => new(id, Coin, 500, 3),
        490015906 => new(id, Coin, 400, 4, 10312874, 25),
        490015907 => new(id, Coin, 200, 4, 3326, 100),
        490001533 => new(id, Coin, 60), 490001534 => new(id, Coin, 90),
        490016163 => new(id, Coin, 20, 50), 490016162 => new(id, Coin, 10, 50),
        >= 10161078 and <= 10161083 => new(id, Coin, 30, -1),
        >= 100380051 and <= 100380063 => new(id, Coin, 1000),
        490015908 => new(id, Coin, 800),
        >= 90002 and <= 90122 when id % 10 == 2 => new(id, Coin, 200),
        490011722 => new(id, 10154439, 100, 0, Coin, 50),
        490011723 => new(id, 10154439, 10, 0, Coin, 5),
        490011724 => new(id, 10160848, 10, 0, Coin, 10),
        490011725 => new(id, 10160847, 10, 0, Coin, 5),
        490011833 => new(id, 490003262, 100, 0, Coin, 500),
        490011726 => new(id, 490003262, 10, 0, Coin, 50),
        _ => null
    };
}
