#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// 只用于客户端的通行标志。任务原号、已接、完成、奖励与普通地下城准入均保持原状。
// 本版任务、追加目录、城镇和地图均无 29101..29131。首次到达的等级来自 levelacceleration.etc。
// 048B2810 查实际门口，035E2790 查城镇区域。门口的窄条只能读一个条件，须同时保留原有路权。
public static partial class QuestCatalog
{
    private static readonly (int Original,int Road,int Level,bool Mirror)[] Travel =
    [
        (3155,29101,17,true), (3156,29102,17,true), (3159,29103,17,false), (3161,29104,17,false),
        (3194,29105,24,false), (3223,29106,30,true), (3248,29107,36,false), (3280,29108,40,true),
        (3332,29109,46,false), (3428,29110,50,true), (3449,29111,54,false), (3478,29112,58,false),
        // 码头总开关和西海岸共用 3427。独立于另一处同号目的地与相位条件。
        (3427,29113,63,true), (3515,29114,63,true), (3554,29115,71,false),
        (3616,29116,75,true), (3622,29117,75,true), (3697,29118,81,true),
        (3757,29119,85,false), (3779,29120,86,true), (3757,29130,86,false),
        (3779,29131,87,false), (3944,29121,88,true), (4840,29122,88,true),
        (5936,29123,90,true), (6038,29124,94,false), (12102,29125,95,true),
        (3515,29129,95,false), (12124,29126,97,true), (12125,29127,97,true),
        (12126,29128,97,false)
    ];

    internal static int RoadStage(int level) => level is >=17 and <100 ? Travel.Count(t=>level>=t.Level) : 0;

    // 对照内置 .twn 的每个 [area]。同号任务下的其他街区不继承临时资格。
    private static int RoadFor(uint town,uint area) => (town,area) switch
    {
        (38,3)=>29101, (38,5 or 6)=>29108, (39,0 or 2 or 3) or (40,0 or 1)=>29102,
        (39,5)=>29109, (40,3)=>29103, (40,4)=>29105, (40,7)=>29104,
        (41,<=3)=>29106, (41,4) or (42,0 or 3)=>29107, (43,<=2)=>29108,
        (46,0 or 3 or 6)=>29110, (46,2 or 5)=>29111, (46,1 or 4)=>29112,
        (6,0 or 1 or 3)=>29114, (6,4) or (9,0 or 1)=>29115,
        (11,0 or 1)=>29116, (12,0)=>29117, (14,<=2)=>29118,
        (20,1 or 2)=>29119, (14,4)=>29130, (22,1 or 2 or 3)=>29120,
        (22,4)=>29131, (30,1 or 2)=>29121, (31,1 or 2 or 3)=>29122,
        (54,1 or 2 or 3)=>29123, (35,2)=>29124, (6,5)=>29125, (6,2)=>29129,
        (80,0)=>29126, (80,1)=>29128, _=>0
    };

    internal static bool HasRoad(int stage,uint town,uint area,uint original)
    {
        if (stage<=0) return false;
        int road=RoadFor(town,area);
        int index=Array.FindIndex(Travel,x=>x.Road==road && x.Original==original);
        return index>=0 && index<stage;
    }

    // 本版 N342 只增不减。旧角色、过期活动和已满级的位图都不能代替本次校验。
    internal static bool RoadAllowed(CharRow row,int stage,uint town,uint area,bool dock=false)
    {
        int road=RoadFor(town,area);
        if(road==0) return true;
        var done=EffectiveCompleted(row);
        bool Open(int id)
        {
            int index=Array.FindIndex(Travel,x=>x.Road==id);
            return index>=0 && (index<stage || done.Contains((uint)Travel[index].Original));
        }
        if (!Open(road)) return false;
        if (!dock) return true;
        return Open(29113) && (town!=80 || Open(29127));
    }

    // N342 的本地位图是一次性发包缓冲。只修改它，不把通行位加入任何业务任务列表。
    private static void AddTravelFlags(byte[] bytes,int stage)
    {
        for(int i=0;i<Travel.Length;i++)
        {
            var gate=Travel[i];
            if (ById.Value.ContainsKey((uint)gate.Road)) continue;
            bytes[4+gate.Road]=(byte)(i<stage || gate.Mirror && bytes[4+gate.Original]==1 ? 1 : 0);

            // 地图的 [world] 只保留一个 [quest] 条件。已有镜像且剧情相同的图标直接使用通行位。
            // 其余显示位只传给地图。选图 4、5、42 的图标条件与街区任务不同，
            // 必须用原图标任务或本角色的成长阶段，不能把图标资格反写成道路、剧情或奖励。
            var (mapQuest,icon)=gate.Road switch
            {
                29103=>(3159,29132),
                29105=>(3193,29133),
                29107=>(3254,29134),
                29109=>(3332,29135),
                29111=>(3449,29136),
                29112=>(3478,29137),
                29115=>(3554,29138),
                29119=>(3757,29139),
                29131=>(3883,29140),
                29124=>(6038,29141),
                29128=>(12126,29142),
                _=>(0,0)
            };
            if(icon!=0 && !ById.Value.ContainsKey((uint)icon))
                bytes[4+icon]=(byte)(i<stage || bytes[4+mapQuest]==1 ? 1 : 0);
        }
    }
}

public sealed partial class GameServer
{
    private const uint ElvenSign = 153;
    // 选角初发在进入 Town 以前，退图首发在清空战斗状态以前。按实际收包角色判定。
    // 持有通行条件不会让普通地图、队伍和不符合等级的加速图通过进图校验。
    private int AccelerationRoadStage(GameSession s,CharRow? row)
    {
        if (row is not { Level: >=17 and <100 } || s.Selected?.Id!=row.Id ||
            row.AccountId!=s.Account || LoginChannelType(s)!=22 || BladeSongRestricted(s)) return 0;
        return AccelerationParticipant(s)?.HasAcceleration(row.Id)==true ? QuestCatalog.RoadStage(row.Level) : 0;
    }

    private bool DenyRoad(GameSession s,byte[] body)
    {
        uint town=BitConverter.ToUInt32(body,0);
        if (town==ElvenSign) return true;
        uint area=body[4];
        if(s.Selected is not {} row || LoginChannelType(s)!=22 || s.SpecialRunKind!=0 ||
            (town,area)==(s.Town,s.Area)) return false;
        bool dock=body.Length>=9 && (town,area,BitConverter.ToUInt16(body,5),BitConverter.ToUInt16(body,7)) is
            (40,4,460,250) or (6,3,1668,213) or (6,0,2782,230) or (11,1,315,215) or
            (22,3,77,256) or (31,1,2508,220) or (54,1,201,570) or (80,0,1816,230);
        return !QuestCatalog.RoadAllowed(row,AccelerationRoadStage(s,row),town,area,dock);
    }

    private async Task RefreshAccelerationRoadsAsync(Stream stream,GameSession s)
    {
        if (s.Selected is not {} row) return;
        int stage=AccelerationRoadStage(s,row);
        if (stage==0 || s.AccelerationTrip==(row.Id,stage)) return;
        await SendAsync(stream,s,0,342,QuestCatalog.Completed(row,stage),"level-acc-road342",compressed:true);
        s.AccelerationTrip=(row.Id,stage);
    }

    private Task AccelerationDoorHintAsync(Stream stream,GameSession s)
    {
        if (s.Selected is not {} row) return Task.CompletedTask;
        if (row.Level>=63)
        {
            string next=row.Level switch
            {
                <71=>"从西海岸码头去根特，经根特主街到安特贝鲁峡谷。",
                <75=>"从根特主街去鲁夫特悬空海港，前往海上列车。",
                <81=>"从码头去素喃，经武道场前往时空之门。",
                <85=>"从根特经鲁夫特悬空海港去斯曼工业基地，前往能源中心。",
                85=>"从斯曼工业基地上街区登舰，前往安徒恩。",
                86=>"从码头去克洛诺斯岛，前往寂静城。",
                87 or 89=>"从克洛诺斯岛码头街区前往卢克入口。",
                88=>"从克洛诺斯岛的升降梯前往地轨中心。",
                <94=>"从码头去哈林，前往哈林地下城入口。",
                94=>"从哈林黑市前往泰波尔斯入口。",
                <97=>"从码头去根特，经过皇宫进入根特皇宫入口。",
                _=>"从码头去德洛斯矿山，经切斯特小镇进入地下城。"
            };
            return ActivityTextAsync(stream,s,"成长加速 · "+next);
        }
        string? direction=(s.Town,s.Area) switch
        {
            (38,2) => "从右侧蓝门回到艾尔文主街，沿中间偏右的下方路口去赫顿玛尔。",
            (38,1) => "按住↓走出赛丽亚房间，再点顶部的天空之城。",
            (38,0) => "从艾尔文主街中间偏右的下方路口出发，经过连接道去赫顿玛尔。",
            (38,3) => "走到右下方路口，进入赫顿玛尔。",
            (39,0) => "沿赫顿玛尔主街一直向右，走到西海岸。",
            (40,0) => "走西海岸主街右半段的下方路口，进入通往天空之城的街道。",
            (40,3) => "沿街一直向右，进入天空之城入口。",
            (40,7) => "向右走到选图门，选择当前等级的成长加速地下城。",
            _ => null
        };
        return direction==null ? Task.CompletedTask : ActivityTextAsync(stream,s,"成长加速 · "+direction);
    }
}
