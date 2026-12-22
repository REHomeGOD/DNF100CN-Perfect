using System;
using System.Collections.Generic;
using System.Text.Json;
namespace FreshRoot;
// 对齐 poemtry-of-elves DungeonFatigue：副本疲劳表 v34-fatigue.json [cost, minimum]。
// cost: 0=不扣；-1=每进入一个新房间扣 1 点；>0=入场固定消耗；<0(非-1)=每房按刃影规则。
public static class DungeonFatigue
{
    static readonly Lazy<Dictionary<uint,int[]>> Rules = new(() => {
        using var input=typeof(DungeonFatigue).Assembly.GetManifestResourceStream("FreshRoot.v34-fatigue.json")!;
        return JsonSerializer.Deserialize<Dictionary<uint,int[]>>(input)!;
    });
    // A 的 SpecialObjectives.Tower 未迁入 B，这里保留同一组试炼之塔 ID 判定。
    private static bool Tower(uint id) => id is >=7601 and <=7620 or >=7651 and <=7660 or >=7701 and <=7703;
    // A 的 Packets.TrainingRoomDungeon = 5000；B 未迁该辅助，保持同一常量。
    private static bool IsTrainingRoom(uint id) => id == 5000u;
    public static int Cost(uint id) => Rules.Value.TryGetValue(id,out var row) ? row[0] : SeasonCatalog.Find(id,0)?.Fatigue ?? (BladeSongDungeons.IsBladeSongDungeon(id)?-BladeSongDungeons.FatiguePerRoom(id):1);
    public static int Minimum(uint id) => Rules.Value.TryGetValue(id,out var row) ? row[1] : Cost(id)==0 ? 0 : 1;
    public static bool Standard(uint id) => !Tower(id) && !TutorialCatalog.IsTutorial(id) && !IsTrainingRoom(id) &&
        (SpecialDungeons.Find(id)==null || BlackCrowRun.IsDailyDungeon(id) || BladeSongDungeons.FatiguePerRoom(id)>0)
        && !ExileRun.IsExileDungeon(id) && !BlackCrowRun.IsChargedDungeon(id) && !AntonRaidCatalog.IsAntonRaidDungeon((int)id);
}
