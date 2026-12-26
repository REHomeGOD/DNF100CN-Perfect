#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public static partial class Packets
{
    // 手动选择普通深渊。WDM 的区域与前置、DGN 迷宫 0 和门图的 [monster] 逐项对应。
    // 普通图和任务迷宫不替换房间。Grid 是 [greed] 每格首字母，给现有双向门检查使用。
    private sealed record HellGate(uint Dungeon, uint Area, uint Quest, int Level, int Basis,
        int Fixed, uint Ordinary, uint Door, uint Boss, string[] Grid, uint[]? Monsters=null)
    {
        // 024F96B1、04CC9DF0。正数为固定票数，同版普通选图的 N27 折扣为 0。
        internal int Tickets => Fixed>0 ? Fixed : 10+(Basis-45)*40/100;
    }

    private static readonly HellGate[] ManualGates =
    [
        // antberr.wdm still names 2613. Never infer this flag from 6880 or a gate visit.
        new(85,12,2613,70,73,0,21420,21451,21428,["AAAAJFMA","BFFFPFPE","AAAADFGA"],[61174,61174,61175,61174,61005,61005,61801]),
        new(86,15,6880,71,74,0,20304,60050,20314,["BFFFFFFFE"],[61191,61191,61187,61187,61191,61191]),
        new(87,15,6880,72,75,0,20327,60051,20329,["BFFFFFFFE"],[61187,61187,56137,61187]),
        new(92,15,6880,73,76,0,95155,60056,95164,["AAJE","BFHM","ABNG","AJHM","ACAC"]),
        new(93,15,6880,74,77,0,95169,60057,95177,["BNEA","ADNE","AJGA","BHNE","AACA"]),
        new(70,17,4391,75,80,0,95182,60066,95191,["AIAAA","ILNEA","LGLNE","CACDE"]),
        new(71,17,4391,76,79,0,95195,23312,95206,["BMABM","ALNNG","JGKDE","CACAA"]),
        new(72,17,4391,77,80,0,95210,23333,95220,["BMAIA","ADFPE","ABNHM","ABGAC"]),
        new(74,17,4391,78,81,0,95238,23373,95248,["BMIJE","JHPHM","DECAC"]),
        new(75,17,4391,79,82,0,23386,23392,23391,["ABNFE","AALEA","BFHFE"]),
        new(76,17,4391,80,83,0,95252,60065,95260,["AJEA","JGAA","LNMA","DHPE","AACA"]),
        new(77,17,4391,80,83,0,15306,60064,15269,["JMAAI","CLFNG","JHFOI","CAADG"],[61286,61287,61286,59035,61287,61286]),
        new(101,19,4539,81,82,0,42106,60067,42111,["BFNMA","AJPGA","ADHFE"],[59038,61635,64019,61635,64019,61635,64019,61635,64019,59038]),
        new(102,19,4539,81,82,0,42158,60068,42165,["BFMAA","JNOAA","DHHFE"]),
        new(103,19,4539,82,83,0,42054,60069,42060,["BFFM","AJNG","ADGA"]),
        new(104,19,4539,83,84,24,42005,60070,42009,["BFMA","AJOI","ADHG"],[64016,64016,64016,64016,64016,64016,64016,64016]),
        new(190,32,2002,85,88,0,58485,60078,38136,["AAIAAA","AIDFMA","BPNNPM","ACDGDG"]),
        new(191,32,2002,85,88,0,58500,60079,38154,["AAABM","ABNFO","ABOIC","BFHGA"],[69721,69723,69722,69722,69721,69721,69723]),
        new(192,32,2002,85,88,0,38163,60080,38167,["BFMA","JNGA","LPFE","DGAA"],[70041,70041,70041,70041]),
        new(193,32,2002,86,89,0,58527,60081,38183,["IJMIA","LGLPE","DEDGA"]),
        new(194,32,2002,86,89,0,58512,60082,38200,["AJFE","JPEA","DPMA","BHPE","ABGA"],[70314,70314,70314,70314,70316,70316,70316,70316]),
        new(310,39,2900,87,90,28,36760,60083,36765,["BNFMAA","ALFPEA","ALNHFE","ADGAAA"],[71008,71008,71008,71010,71010,71010]),
        new(311,39,2900,87,90,28,44006,60084,44015,["AAAAI","JFFNO","DNNGK","ACDFG"]),
        new(312,39,2900,88,91,28,44058,60085,44052,["IAAAI","LEBNO","DFFHG"]),
        new(313,39,2900,88,91,28,33747,60086,33753,["AAAAI","JFFNG","DMAKA","ADFGA"],[65710,65710,65710,65710,65710,65712,65712]),
        new(314,39,2900,89,92,28,58474,60087,58482,["AAIAJE","BFPMLE","ABHHGA"],[63783,63783,63783,63784,63784,63791,63791]),
        new(291100268,49,6080,90,93,30,292103107,313161,292104858,["IJNMA","DOKDM","ACDFG"]),
        new(291100293,49,6080,90,93,30,292104891,313162,292104896,["BMJMI","ALOLG","ACDHE"]),
        new(291100308,49,6080,91,94,30,300012,313163,300018,["AAAAAI","AIAJNG","ALNGCA","BGCAAA"]),
        new(291100309,49,6080,91,94,30,300204,313164,300205,["AIAAA","ALFNE","BGIKA","AADOA","AAACA"]),
        new(291100317,49,6080,91,95,30,292104863,313165,292105277,["AJNNFE","ADPHEA","BFGAAA"]),
        new(291100319,49,6080,91,95,30,292104883,313166,292104885,["BFFFFFE"])
    ];

    private static void LoadHarlemHellRooms()
    {
        foreach (var gate in ManualGates)
        {
            var source=StartMapRooms[gate.Ordinary];
            // 仅 12 张门图需要独立名单。均为相对等级 1 的固定普通怪，实例号从本图最后一只后分配。
            if (gate.Monsters is {} codes)
            {
                int last=DungeonRooms(gate.Dungeon).SelectMany(map=>StartMapRooms[map].Monsters).Max(m=>(int)m.Actor);
                source.Monsters=codes.Select((code,i)=>
                    (checked((ushort)(last+1+i)),code,checked((byte)gate.Basis),(byte)0,(byte)0,byte.MaxValue)).ToArray();
            }
            StartMapRooms.Add(gate.Door,source);
        }
    }

    internal static string[]? ManualHellGrid(SirocoQuestChain.Layout layout)
    {
        if (layout.Quest!=0 || layout.Maze!=0) return null;
        var gate=ManualGates.FirstOrDefault(g=>g.Dungeon==layout.Dungeon);
        return gate!=null && layout.Rooms.Any(r=>r.Id==gate.Door) ? gate.Grid : null;
    }

    // 0492D1D1 / 024F95FF 普通入场模式 1。0492D3CC 另写星空选择。
    internal static bool TryHarlemHell(GameSession s,uint dungeon,byte[] selection,
        out EpicQuests.Entry? entry,out string reason)
    {
        entry=null;
        reason="";
        if (selection.Length<8 || selection[7]!=1 ||
            ManualGates.FirstOrDefault(g=>g.Dungeon==dungeon) is not {} gate) return true;
        if (selection.Length!=25 || selection[20]!=0 || s.Selected is not {} row ||
            s.Phase!="Town" || s.SpecialRunKind!=0 || StoryEntry.At(s.Town,s.Area)?.Id!=gate.Area ||
            row.Level<gate.Level) {
            reason="请从对应地区的入口选择普通深渊派对。";
            return false;
        }
        // counterattack_r.dgn mazes 1..5 are [escape hell]. Keep their
        // active story selection and let the normal entry checks run.
        if (dungeon==85 && SirocoQuestChain.ForDungeon(dungeon,s.AcceptedQuests,row)
            is { Quest: >=3549 and <=3553 }) return true;
        if (!QuestCatalog.EffectiveCompleted(row).Contains(gate.Quest)) {
            // 追击歼灭战只认 Ep3。选中深渊时不回落到扣疲劳的普通路线。
            reason=dungeon==85
                ? "请先到雷米迪亚大圣堂找歌兰蒂斯，依次完成深渊派对任务至 Ep3，再选择根特深渊。"
                : "请先完成本地区的深渊派对任务。";
            return false;
        }

        // 使用普通图实际选用的首房、领主和复用坐标。77 的两处 15310 要按坐标保留。
        uint first=DungeonFirstRoom(dungeon);
        var rooms=new List<SirocoQuestChain.Room>();
        for (byte y=0;y<gate.Grid.Length;y++)
            for (byte x=0;x<gate.Grid[y].Length;x++)
            {
                if (gate.Grid[y][x]=='A') continue;
                uint id=RoomAt(dungeon,x,y).MapId;
                if (id==0) return false;
                var room=new SirocoQuestChain.Room(id==gate.Ordinary?gate.Door:id,x,y,false);
                if (id==first) rooms.Insert(0,room);
                else rooms.Add(room);
            }
        if (rooms.Count(r=>r.Id==gate.Door)!=1 || rooms[0].Id!=first ||
            !rooms.Any(r=>r.Id==gate.Boss) || !IsBossRoom(gate.Boss)) return false;
        // 费用和普通首房疲劳在 PrepareQuestDungeon 的同一笔提交中扣除。
        entry=new EpicQuests.Entry(dungeon,gate.Level,-1,1,[3330,gate.Tickets],
            [new SirocoQuestChain.Layout(0,dungeon,first,gate.Boss,0,rooms.ToArray(),Maze:0)]);
        return true;
    }

    internal static void ApplyHarlemHell(byte[] info,EpicQuests.Entry entry)
    {
        var gate=ManualGates.Single(g=>g.Dungeon==entry.Dungeon);
        var door=entry.Mazes[0].Rooms.Single(r=>r.Id==gate.Door);
        info[10]=door.X;
        info[11]=door.Y;
    }
}
