#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// FIX-0026 008、017。只列原表在现有路线缺少 [item] 摆放的槽位。
// 规则为单机适配。每局每槽至多判一次，物件先取，未收到击破事件的槽在真领主身上落地。
// 原来有 [item] 的摆放继续由 SceneMaterials 逐件处理，不共用或覆盖其次数。
internal static class RegionalSalvage
{
    internal sealed record Slot(int Item,int Rate,int Quantity,uint Object,uint[] Rooms)
    {
        internal int Roll(Random rng)
        {
            int roll=rng.Next(10000);
            // 黄金矿洞槽 0 是同一抽的铜、银、金，权重 9500 / 480 / 20。
            if(Item==10000911)return roll<9500 ? 10000911 : roll<9980 ? 10000912 : 10000913;
            return roll<Rate ? Item : 0;
        }
    }

    // 仅选本版 MAP 中存在且能打碎的物件。48358 的动作会在 10% 血量时自毁。
    // 157～160、164 未写对应遗物槽，沿用同区 156、161 的 20%。其余权重取各自 DGN。
    // 艾肯的旧宝箱房不在可玩路线，每局限一箱等值，两槽独立，保留原物件数量列 5 / 4。
    internal static readonly Dictionary<uint,Slot[]> ByDungeon=new()
    {
        [82]=[new(3217,1000,1,10145,[92236,92238,92239,92247,92248,92251,92255,92257,92258,92259,92261,92262,95116,95119,95120,95122,95125])],
        [84]=[new(3266,10000,1,8956,[21354,21363,92383,92395,92413,92418,92424]),
            new(3270,9000,1,8963,[21356,21357,21360,92385,92388,92391,92394,92396,92401,92402,92410,92415,92420,92423,92425]),
            new(3271,9000,1,8960,[21359,21360,92386,92388,92398,92404,92406,92414,92415,92421,92425])],
        [86]=[new(3296,2000,1,9329,[20301,20306,20309,20310,20314,400181,400269])],
        [87]=[new(3298,2000,1,10230,[20321,57843,57848,57849,57852,57861,57873])],
        [144]=[new(10088621,2000,1,18036,[53547,53548,53549,53550,53551,53552,53553,53554,53555,53556,53557,53558,53559,53560,53561,53562,53563,53564,53565,53566,53567,53568,53569,53570,53571,53572,53573,58925,58926,58927,58928,58929,58930,58931,58932,58933,58935,58936])],
        [145]=[new(10088621,2000,1,15232,[53574,53575,53576,53577,53578,53581,53582,53583,53585,53586,53587,53588,53590,53591,53593,53594,53595,53597,53598,53599,53600,58937,58938,58939,58940,58941,58942,58943,58944,58945,58946,58947,58948,58949,58950,58951])],
        [146]=[new(10088621,2000,1,15241,[53601,53602,53603,53604,53605,53606,53607,53608,53609,53610,53611,53612,53613,53614,53615,53616,53617,53618,53619,53620,53621,53622,53623,53624,53626,53627,53655,58955,58956,58957,58958,58959,58960,58961,58962,58963,58964,58965,58966,58967])],
        [150]=[new(10088625,2000,1,37000,[58740,58746,58748,58750,58752,91362,91363,91364,91365,91366,91373,91374,91375,91376,91383,91384,91385])],
        [151]=[new(10088625,2000,1,15221,[58757,58758,58759,58762,58764,58765,58766,58767,58768,58771,58773,58774,58775,58776,58777,58780,58782,58783,58784,58785,58786,58789,58791,58792,58793,58794,58795,58798,58800,58801,58802,58803,58804,58807,58809,58810,58811,58812,58813,58816,58818,58819,91391,91392,91393,91394,91395,91397,91398,91401,91402,91403,91404,91405,91406,91407,91411,91412,91413,91414,91415,91416,91417,655649,655650,655651,655652])],
        [152]=[new(10088625,2000,1,48338,[14085])],
        [153]=[new(10000911,10000,1,48358,[58853,58856,58859,58861,58862]),
            new(10088625,2000,1,48352,[58855,70099,70102,70110])],
        [154]=[new(10088625,2000,1,48332,[70121])],
        [156]=[new(10088623,2000,1,52800,[58982,58983,58984,58985,58987,58988,58990,58992,70193,70196,70197,70198,70203,70204,70205,70207,70208,70210])],
        [157]=[new(10088623,2000,1,18568,[58998,70222,70224,70226,70228,70229,70231,70235,95003,95007])],
        [158]=[new(10088623,2000,1,52850,[70239,70240,70242,70244,70248,70249,70250,70252,70253,70254,70255,70258,70259,70260,70261,70262,70263,70267,70269,70270,70271,70272,70273,95011,95012,95013,95014,95015,95016,95017,95018,95019,95021,95022,95023,400226,400227,400246])],
        [159]=[new(10088623,2000,1,52812,[70275,70278,70283,70284,70287,70289,70290,70291,70292,70298,70299,70301,70310,70311,95025,95031,95032,95033,70352])],
        [160]=[new(10088623,2000,1,52825,[70321,70322,70323,70324,70325,70326,70328,70329,70330,70331,70332,70333,70334,70335,70337,70338,70339,70340,70341,70342,70343,70344,70345,70346,70347,70348,70349,95038,95039,95041,95042,95043,95045,95046,95047,400248,70353])],
        [162]=[new(10088627,2000,1,18115,[95069,95070,95072,95073,95075,95076,95078])],
        [163]=[new(10088627,2000,1,11391,[91581,91582,91584,91585,91586,91587,91588,91591,91594,91596,91598,91599,91601,91604,91605,91606,91607,91608,95080,95081,95082,95083,95084,95085,95086,95088,95089,95091,95092,95095,400230,400231,400232,400254,400255,400256])],
        [164]=[new(10088627,2000,1,9914,[91612,91613,91614,91615,91616,91618,91619,91622,91627,91628,91631,91636,91637,91641,91642,91643,95096,95097,95098,95099,95100,95101,95102,95103,95104,95105,95106,95107,95109,95112,95113,400259])],
        [316]=[new(3276,5000,1,0,[])],
        [7539]=[new(10158700,10000,1,0,[])],
        [5097]=[new(10161612,8000,5,0,[]),new(10161538,5000,4,0,[])],
        [5098]=[new(10161612,8000,5,0,[]),new(10161538,5000,4,0,[])]
    };

    internal static bool Material(long item) => item is 3217 or 3266 or 3270 or 3271 or 3298 or
        10000911 or 10000912 or 10000913 or 10088623 or 10088625 or 10161612 or 10161538;

    internal static bool CanMail(GameSession s,DungeonGroundDrop drop) =>
        ByDungeon.TryGetValue(s.DungeonId,out var slots) &&
        slots.Any(r=>r.Quantity==drop.Count && (r.Item==drop.Item ||
            r.Item==10000911 && drop.Item is 10000912 or 10000913) &&
            s.RegionalHarvest.GetValueOrDefault(r.Item)==-drop.Item);

    // 正数是等候保存的已抽物品，0 表示已领或未命中，负数是已生成的地面物。
    internal static int Draw(GameSession s,Slot slot,Random rng)
    {
        if(!s.RegionalHarvest.TryGetValue(slot.Item,out int item))
            s.RegionalHarvest[slot.Item]=item=slot.Roll(rng);
        return item;
    }
}

public sealed partial class GameServer
{
    private bool CanHarvestRegion(GameSession s) =>
        s.Phase=="Dungeon" && s.DungeonEnteredAt!=default && !s.PlayerDead &&
        !s.SettlementStarted && !s.SettlementPublished && s.PendingRoom==null &&
        s.SpecialRunKind==0 && s.MiangRun==null && s.SiroccoChallenge==null &&
        CurrentPlayer(s) && (s.PartyId==0 || SoloGuideParty(s)) &&
        (s.ActiveDungeonRoute is not {} route ||
            route.Dungeon==s.DungeonId && SirocoQuestChain.CurrentRoom(route,s)!=null);

    private async Task<bool> HandleRegionalObjectAsync(Stream stream,GameSession s,uint code)
    {
        if(code==0 || !RegionalSalvage.ByDungeon.TryGetValue(s.DungeonId,out var slots) ||
            Array.Find(slots,r=>r.Object==code && Array.IndexOf(r.Rooms,s.MapId)>=0) is not {} slot ||
            !CanHarvestRegion(s) || s.Selected is not {} before) return false;
        bool handled=QuestObjects.Find(s.DungeonId,s.MapId,code)==null;
        int item=RegionalSalvage.Draw(s,slot,Random.Shared);
        if(item<=0)return handled;
        string receipt=$"regional-object:{s.DungeonEnteredAt.UtcTicks}:{slot.Item}";
        var saved=_store.SaveSceneMaterial(before,receipt,item,slot.Quantity,out bool mailed);
        if(saved==null)
        {
            await ActivityFeedbackAsync(stream,s,"场景材料暂未保存，请重试。");
            return handled;
        }
        s.RegionalHarvest[slot.Item]=0;
        if(ReferenceEquals(saved,before))return handled;
        ApplyTicketRow(s,saved);
        if(mailed)
        {
            await FlushAdventureQueueAsync(s,CharStore.WeeklyMailQueue);
            await ActivityFeedbackAsync(stream,s,"材料栏无法放入，已转交邮件系统，请留意收件箱。");
        }
        else await SendQuestInventoryChangesAsync(stream,s,before,saved);
        _log.Write($"DIAG regional-object dungeon={s.DungeonId} map={s.MapId} code={code} item={item} count={slot.Quantity} mail={mailed}");
        return handled;
    }

    private void AppendRegionalSubstituteLoot(GameSession s,ushort actor,uint monster,byte type,
        List<(long Item,long Count)> loot,Random rng)
    {
        if(!RegionalSalvage.ByDungeon.TryGetValue(s.DungeonId,out var slots) ||
            !Packets.RoomBossPlacement(s.MapId,actor,monster,type) || !AtMaterialBoss(s) ||
            !CanHarvestRegion(s) || ManualHellPillar.Phase(s.MapId,actor)!=0) return;
        bool allowed=s.DungeonId switch
        {
            316=>MetroRiftCN.OnRoute(s) && Packets.IsRoomBossActor(s.MapId,actor),
            7539=>TimeRifts.OnRoute(s) && s.RiftVisit is {} visit && visit.PillarComplete(s) &&
                Packets.BaseRoomMonsters(s.MapId).Any(m=>m.Item1==actor && m.Item2==monster && m.Item4==3),
            5097 or 5098=>Ekern.OnRoute(s) && s.EkernEntry!=Guid.Empty && (s.DungeonId,s.MapId,monster) is
                (5097,74195,107001723) or (5097,74203,107001724) or (5098,300002,107001865),
            _=>true
        };
        if(!allowed)return;
        foreach(var slot in slots)
        {
            if(loot.Count>=byte.MaxValue)break;
            int item=RegionalSalvage.Draw(s,slot,rng);
            if(item<=0)continue;
            loot.Add((item,slot.Quantity));
            s.RegionalHarvest[slot.Item]=-item;
        }
    }
}
