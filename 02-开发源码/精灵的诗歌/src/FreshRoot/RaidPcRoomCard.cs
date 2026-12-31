#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

// 网吧特权的额外奖励。1249（史诗）与 1250（传说）各有自己的发奖脚本。
// 攻坚表的 pcroom_card、dungeonspecialreward.etc 第 1 类。脚本和数量在通关时一起保存，
// 翻牌和断线补领都沿用同一份记录，不再抽取。
internal sealed partial record RaidPcRoomCard(uint Source,uint Count)
{
    // 资格必须由调用方确认。stage 只供黑鸦周常使用，difficulty 只供黑鸦日常使用。
    private static uint Script(uint dungeon,bool epic,uint stage=0,int difficulty=0) => dungeon switch
    {
        >=100000269 and <=100000271 or >=100000367 and <=100000369 => epic ? 490022767u : 490022770u,
        100000411 => epic ? 490022769u : 490022771u,
        100000471 => epic ? 490022768u : 490022771u,
        5003 => 490705074,
        291100397 => 490705075,
        // 漩涡的团队和引导各只有一行，不区分两档。
        291100339 or 291100364 => 10309047,
        5356 => 10306751,
        100000007 or 100002669 => epic ? 490018825u : 490022681u,
        400000389 => epic ? 490018826u : 490022682u,
        100000381 or 100002668 => epic ? 10317443u : 490022672u,
        100000386 => epic ? 10318320u : 490022673u,
        BlackCrowRun.Weekly or BlackCrowRun.Solo => stage switch
        {
            0 => epic ? 10319610u : 490022674u,
            1 => epic ? 10319617u : 490022675u,
            2 => epic ? 10319628u : 490022676u,
            3 or 4 => epic ? 10320240u : 490022677u,
            _ => 0
        },
        >=BlackCrowRun.DailyRuined and <=BlackCrowRun.DailyDespair =>
            !epic ? 490022680u : difficulty==2 ? 490020689u : 490020690u,
        BlackCrowRun.Guide => epic ? 10321187u : 490022678u,
        BlackCrowRun.Squad => epic ? 10321193u : 490022679u,
        _ => 0
    };

    private static uint Weekly(uint dungeon,int difficulty) => dungeon switch
    {
        100000002 when difficulty is 0 or 1 => 490014461,
        100000176 when difficulty is 1 or 2 => 490014462,
        100000177 when difficulty is 1 or 2 => 490014463,
        100000178 when difficulty is 2 or 3 => 490014464,
        >=100000179 and <=100000181 when difficulty is 2 or 3 => 490014465,
        _ => 0
    };

    internal uint Item => Source switch
    {
        >=490022767 and <=490022771 => 10316031,
        490705074 or 490705075 => 10308559,
        10309047 or 10306751 => 10306750,
        490014461 => 10313056,
        490014462 or 490014463 => 10313057,
        490014464 or 490014465 => 10313058,
        490018825 or 490018826 or 490022681 or 490022682 => 10313061,
        10317443 or 10318320 or 490022672 or 490022673 => 10317419,
        10319610 or 10319617 or 10319628 or 10320240 or 10321187 or 10321193 or
            490020689 or 490020690 or >=490022674 and <=490022680 => 10319615,
        _ => SpecialPools.TryGetValue(Source,out var pool) ? pool.Material : 0
    };

    internal string Name => Item switch
    {
        10316031 => "紫英花瓣", 10308559 => "永恒的黑瞳石", 10306750 => "反物质粒子",
        10313056 => "诺斯匹斯的文书", 10313057 => "魂灭结晶", 10313058 => "暗魂水晶",
        10313061 => "暴戾搜捕团的灵魂", 10317419 => "黑夜残息", 10319615 => "绝望矿石", _ => ""
    };

    // [booster info] 的权重和数量，按原顺序。
    private static (int Weight,uint Count)[] Amounts(uint source)
    {
        static (int,uint)[] Late(uint first) => [(1000,first),(3000,first+1),(3000,first+2),(3000,first+3)];
        static (int,uint)[] Even(uint first) => [(2000,first),(2000,first+1),(3000,first+2),(3000,first+3)];
        return source switch
        {
            490022767 => [(3500,2),(6500,3)],
            490022768 => [(3500,1),(6500,2)],
            490022769 => [(3500,2),(6500,1)],
            490022770 or 490705074 or 490014464 or 490014465 => [(1,2)],
            490022771 or 490705075 or 10306751 or 490022672 or 490022673 or 490022680 => [(1,1)],
            10309047 => [(4000,2),(6000,3)],
            490014461 => [(1,8)],
            490014462 or 490014463 or 490022682 => [(1,3)],
            490018825 => [(1,9)],
            490022681 => [(1,7)],
            490018826 => [(1,5)],
            10317443 => [(1300,1),(8700,2)],
            10318320 => [(8786,1),(1214,2)],
            490020690 => [(6500,1),(3500,2)],
            490020689 => [(3100,1),(6900,2)],
            10319610 => Late(28), 490022674 => Late(25),
            10319617 => Even(40), 490022675 => Late(37),
            10319628 => Even(43), 490022676 => Late(40),
            10320240 => Even(46), 490022677 => Late(43),
            10321187 => Late(16), 490022678 => Late(13),
            10321193 => Late(22), 490022679 => Late(19),
            _ => []
        };
    }

    internal bool Valid(uint dungeon)
    {
        if (ValidSpecial(dungeon)) return true;
        if (Item==0 || !Amounts(Source).Any(a=>a.Count==Count)) return false;
        foreach (bool epic in new[]{true,false})
            for (uint stage=0;stage<=4;stage++)
                foreach (int difficulty in new[]{0,2})
                    if (Script(dungeon,epic,stage,difficulty)==Source) return true;
        return false;
    }

    private static RaidPcRoomCard? Roll(uint source)
    {
        var amounts=Amounts(source);
        if (amounts.Length==0) return null;
        int roll=Random.Shared.Next(amounts.Sum(a=>a.Weight));
        foreach (var (weight,count) in amounts)
            if ((roll-=weight)<0) return new(source,count);
        return null;
    }

    internal static RaidPcRoomCard? Draw(uint dungeon,SoloPerks perks,uint stage=0,int difficulty=0) =>
        perks.HasRewardGrade ? Roll(Script(dungeon,perks.Epic,stage,difficulty)) : null;

    internal static RaidPcRoomCard? DrawWeekly(uint dungeon,int difficulty,SoloPerks perks) =>
        perks.HasRewardGrade ? Roll(Weekly(dungeon,difficulty)) : null;

    internal PrivilegeCard Notice => new((int)Item,(int)Count,Name);

    internal static void SelfTest()
    {
        static void Check(bool ok,string name)
        { if(!ok)throw new InvalidOperationException("perks-selftest FAIL pcroom-card "+name); }
        uint[] maps=[100000269,100000369,100000411,100000471,5003,291100397,291100339,291100364,5356,
            100000007,100002669,400000389,100000381,100002668,100000386,100000521,100002663,
            100000522,100000523,100000524,100000525,100000526,100000527];
        foreach (int tier in new[]{1,2})
        {
            var perks=new SoloPerks(tier,true);
            foreach (uint map in maps)
                for (uint stage=0;stage<=4;stage++)
                    foreach (int difficulty in new[]{0,2})
                    {
                        var card=Draw(map,perks,stage,difficulty);
                        Check(card!=null && card.Valid(map) && card.Name!="",$"{map}/{tier}/{stage}/{difficulty}");
                        var copy=System.Text.Json.JsonSerializer.Deserialize<RaidPcRoomCard>(
                            System.Text.Json.JsonSerializer.Serialize(card));
                        Check(copy==card,"saved-"+map);
                    }
            Check(DrawWeekly(100000002,0,perks) is {Item:10313056,Count:8},"gent");
            Check(DrawWeekly(100000176,1,perks) is {Item:10313057,Count:3},"mine");
            Check(DrawWeekly(100000177,2,perks) is {Item:10313057,Count:3},"memory");
            Check(DrawWeekly(100000178,2,perks) is {Item:10313058,Count:2},"crypt");
            Check(DrawWeekly(100000181,3,perks) is {Item:10313058,Count:2},"temple");
            Check(DrawWeekly(100000178,1,perks)==null,"crypt-easy");
        }
        // 奥兹玛没有这张牌，勇者网吧和无网吧也没有。
        Check(Draw(100000612,new SoloPerks(2,true))==null,"ozma-none");
        Check(Draw(100000007,new SoloPerks(3,true))==null && Draw(100000007,new SoloPerks(0,true))==null &&
            DrawWeekly(100000002,0,new SoloPerks(0,true))==null,"grade-none");
        Check(!new RaidPcRoomCard(490018825,8).Valid(100000007) &&
            !new RaidPcRoomCard(490018825,9).Valid(400000389),"reject-wrong");
        // Special 表按 (副本,難度,階段) 精確鍵：難度不符不發，存檔驗證同鍵。
        var epic=new SoloPerks(2,true); var legend=new SoloPerks(1,true);
        Check(DrawSpecial(100000007,4,epic) is {Source:490018825,Count:9,Item:10313061},"special-oculus");
        Check(DrawSpecial(100000007,2,epic)==null && DrawSpecial(100000213,4,epic)==null,"special-oculus-key");
        Check(DrawSpecial(100000381,4,legend) is {Source:490022672,Count:1},"special-exile");
        Check(DrawSpecial(100002668,4,epic) is {Source:10317443},"special-exile-solo");
        Check(DrawSpecial(100000521,2,epic,stage:2) is {Source:10319628} &&
              DrawSpecial(100000521,2,epic,stage:5)==null,"special-crow-stage");
        Check(DrawSpecial(100000522,0,legend) is {Source:490022680,Count:1} &&
              DrawSpecial(100000522,1,legend)==null,"special-crow-daily");
        Check(DrawSpecial(100000002,0,epic) is {Source:490014461,Count:8},"special-weekly");
        Check(new RaidPcRoomCard(490018825,9).Valid(100000007) &&
              !new RaidPcRoomCard(490018825,9).Valid(100000381),"special-valid");
    }
}

public sealed partial class CharStore
{
    internal static RaidPcRoomCard? PendingRaidPcRoom(CharRow row,string key) =>
        row.StateJson.Contains(RaidQueue,StringComparison.Ordinal)
            ? ReadRaidCard(JsonNode.Parse(row.StateJson)!.AsObject(),key)?.PcRoom : null;

    internal static IEnumerable<RaidPcRoomCard> RecoveredPcRoom(CharRow before,CharRow after)
    {
        var root=JsonNode.Parse(before.StateJson)!.AsObject();
        if (root[RaidQueue] is not JsonObject queue) yield break;
        var saved=JsonNode.Parse(after.StateJson)!.AsObject();
        foreach (var (key,_) in queue)
            if (saved[RaidQueue]?[key]==null && saved["dungeon_reward_receipts"]?[key]!=null &&
                ReadRaidCard(root,key)?.PcRoom is {} card) yield return card;
    }
}
