#nullable enable
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

internal sealed partial record TownResume
{
    // FIX-0026. Only ordinary town areas with an actual minimap teleport rect.
    // This is separate from registration for login/respawn or paid privilege travel.
    private static Region? PublicAuraRegion(uint town,uint area) => (town,area) switch
    {
        (6,0 or 1 or 2 or 3 or 4 or 5) or
        (9,0 or 1) or
        (11,0 or 1 or 2) or
        (14,0 or 1 or 2 or 4) or
        (17,1 or 2 or 3 or 4) or
        (20,1 or 2) or
        (22,1 or 2 or 3 or 4) or
        (30,1 or 2) or
        (31,1 or 2 or 3) or
        (35,0 or 1 or 2) or
        (38,0 or 1 or 2 or 3 or 5 or 6) or
        (39,0 or 1 or 2 or 3 or 4 or 5) or
        (40,0 or 1 or 2 or 3 or 4 or 7) or
        (41,0 or 1 or 2 or 3 or 4) or
        (42,0 or 1 or 2 or 3) or
        (43,0 or 1 or 2) or
        (46,0 or 1 or 2 or 3 or 4 or 5 or 6) or
        (54,1 or 2 or 3 or 4) or
        (60,1 or 2 or 3) or
        (70,1 or 2 or 3 or 4) or
        (80,0 or 1 or 2 or 3) or
        (92,0 or 1 or 2) =>
            Regions.GetValueOrDefault((town,area)) ?? PrivilegeOnly.GetValueOrDefault((town,area)),
        // Time Gate, Shonan, Elting Memorial and Lemidia have no public return entry.
        // TWN [permission] and MAP [virtual movable area], including storm phases.
        (12,0) => new(75,3622,
            [new(12,206,845,148),new(613,178,100,29)]),
        (18,0) => new(84,0,
            [new(241,272,890,200),new(242,242,200,230)]),
        (18,2) => new(84,0,
            [new(27,140,810,160)]),
        (18,3) => new(84,0,
            [new(19,204,1100,160),new(194,157,100,30),new(143,175,200,50)]),
        (68,1) => new(94,6335,
            [new(127,190,1175,200),new(151,358,50,50),new(187,368,50,50),new(221,378,50,50),new(203,359,950,95),new(229,388,50,50),new(79,302,50,50),new(91,317,50,50),new(102,332,50,50),new(117,348,50,50),new(127,143,155,50),new(577,147,165,50),new(1147,386,50,50),new(1175,377,50,50),new(1220,355,50,50),new(1261,350,50,50),new(1140,275,400,180)]),
        (68,2) => new(94,6338,
            [new(11,190,1100,175)]),
        (89,0) => new(17,3156,
            [new(239,240,650,250),new(205,254,50,250),new(169,275,50,250),new(109,360,75,150),new(871,254,50,250),new(900,275,50,250),new(938,360,75,150)]),
        (89,1) => new(17,3156,
            [new(782,260,800,135),new(470,285,330,110),new(270,188,425,120),new(370,137,225,110)]),
        (89,2) => new(17,3156,
            [new(-13,256,800,140),new(667,281,450,120),new(881,192,425,130),new(970,141,300,100)]),
        _ => null
    };

    // The NPC icon can be above the walkable floor. Match only a visible,
    // unblocked minimap anchor for this area. Do not clamp arbitrary coordinates.
    private bool KnownAuraAnchor() => (Town,Area) switch
    {
        (6,0) => (X,Y) is (181,180) or (480,180) or (1800,180) or (2100,180),
        (6,2) => (X,Y) is (190,220) or (200,260) or (449,190) or (740,220) or (758,190) or (758,260),
        (6,3) => (X,Y) is (300,215) or (374,215) or (670,175) or (845,180) or (955,175) or (1400,175) or (2118,175),
        (9,0) => (X,Y) is (1285,194),
        (9,1) => (X,Y) is (398,113) or (810,113),
        (11,0) => (X,Y) is (387,140) or (1190,140),
        (11,1) => (X,Y) is (218,136) or (1233,136),
        (11,2) => (X,Y) is (600,200),
        (12,0) => (X,Y) is (300,170),
        (14,0) => (X,Y) is (90,175) or (1185,175),
        (14,1) => (X,Y) is (956,180) or (1397,180) or (1774,180),
        (14,2) => (X,Y) is (395,162) or (495,162),
        (17,1) => (X,Y) is (918,107) or (1116,107) or (1516,107),
        (17,2) => (X,Y) is (915,145),
        (17,4) => (X,Y) is (868,142),
        (18,0) => (X,Y) is (800,155),
        (18,3) => (X,Y) is (560,160) or (870,160),
        (20,1) => (X,Y) is (1048,100) or (1325,100),
        (20,2) => (X,Y) is (531,150) or (600,150) or (880,150) or (1228,150),
        (22,1) => (X,Y) is (395,247) or (681,247) or (1260,247) or (1625,247) or (1971,247),
        (22,2) => (X,Y) is (596,210),
        (22,3) => (X,Y) is (494,224) or (747,224) or (1369,224),
        (22,4) => (X,Y) is (196,224) or (429,224) or (657,224) or (911,224),
        (30,1) => (X,Y) is (340,203) or (500,203) or (1005,203) or (1220,203) or (1470,203),
        (30,2) => (X,Y) is (510,203),
        (31,1) => (X,Y) is (395,180) or (1265,180) or (1620,180) or (2255,180),
        (31,2) => (X,Y) is (657,180),
        (31,3) => (X,Y) is (873,150),
        (35,0) => (X,Y) is (730,175) or (898,180),
        (35,2) => (X,Y) is (725,173),
        (38,5) => (X,Y) is (189,118) or (356,118) or (556,118),
        (39,0) => (X,Y) is (856,145) or (1125,145) or (1402,145) or (1669,145) or (2165,150) or (2755,145) or (3055,145) or (3344,145),
        (39,1) => (X,Y) is (451,133) or (665,133),
        (39,2) => (X,Y) is (309,195) or (788,195) or (1032,195),
        (39,3) => (X,Y) is (122,175) or (459,175) or (783,175) or (1110,175),
        (39,4) => (X,Y) is (111,101) or (421,101) or (762,101) or (1103,101),
        (39,5) => (X,Y) is (336,171),
        (40,2) => (X,Y) is (308,203) or (571,203),
        (40,3) => (X,Y) is (340,120) or (600,150),
        (41,0) => (X,Y) is (328,100) or (542,100),
        (41,4) => (X,Y) is (122,150),
        (42,0) => (X,Y) is (374,130) or (669,130) or (1250,130),
        (42,2) => (X,Y) is (284,140) or (459,140),
        (42,3) => (X,Y) is (363,70),
        (43,0) => (X,Y) is (473,310) or (559,720) or (761,310) or (821,720) or (1552,610) or (2022,610),
        (43,1) => (X,Y) is (658,220),
        (46,0) => (X,Y) is (932,2) or (1124,2),
        (46,1) => (X,Y) is (293,170) or (740,170) or (970,170) or (1200,170) or (1450,170),
        (46,2) => (X,Y) is (120,180) or (325,180) or (550,180) or (811,180),
        (46,3) => (X,Y) is (336,5) or (671,5) or (925,5),
        (46,4) => (X,Y) is (307,190),
        (46,5) => (X,Y) is (777,180),
        (46,6) => (X,Y) is (741,175),
        (54,1) => (X,Y) is (237,370) or (277,70) or (580,70) or (682,370) or (864,70) or (1100,70),
        (54,2) => (X,Y) is (941,85),
        (54,3) => (X,Y) is (573,88) or (900,45),
        (54,4) => (X,Y) is (508,50),
        (60,1) => (X,Y) is (400,60) or (570,60) or (730,60) or (930,60) or (1140,60) or (1532,60) or (1830,60) or (2050,60),
        (60,2) => (X,Y) is (500,90),
        (68,1) => (X,Y) is (460,60) or (870,60) or (1060,60) or (1270,60),
        (68,2) => (X,Y) is (850,15),
        (70,1) => (X,Y) is (918,107) or (1116,107) or (1516,107),
        (70,2) => (X,Y) is (915,145),
        (70,4) => (X,Y) is (868,142),
        (80,0) => (X,Y) is (170,120) or (350,120) or (500,120) or (530,120) or (600,40) or (700,120) or (1000,120) or (1400,120) or (1450,120) or (1600,120) or (1900,120),
        (80,1) => (X,Y) is (290,130),
        (80,3) => (X,Y) is (450,115),
        (89,0) => (X,Y) is (200,45) or (500,45) or (800,45),
        (89,1) => (X,Y) is (300,90),
        (89,2) => (X,Y) is (1240,90),
        (92,0) => (X,Y) is (290,60) or (560,60) or (1000,60) or (1220,60) or (1420,60),
        (92,1) => (X,Y) is (750,115),
        _ => false
    };

    internal TownResume? PublicAuraLanding(CharRow row,int stage,out string reason,uint npc,bool byPlayer)
    {
        reason="当前目的地不可用，请重新选择。";
        var rule=PublicAuraRegion(Town,Area);
        if(rule==null || X<=0 || X>short.MaxValue || Dir>7) return null;
        // 035DDD10 already checks the walkable rectangles for a map click.
        // Raw zero/negative icon Y belongs only to the named NPC request
        // (034B884A, Y + 30) and must pass its full tuple check below.
        if(npc==uint.MaxValue && (Y<=0 || Y>short.MaxValue)) return null;
        if(row.Level<rule.Level)
        {
            reason=$"达到 {rule.Level} 级后才能传送到这里。";
            return null;
        }
        var done=QuestCatalog.EffectiveCompleted(row);
        // Quest flags for acceleration are temporary and area-specific.
        // Saint Horn, Ashy Graveyard, Chest Town and Chantri also have negative
        // or alternative requirements which a single quest field cannot express.
        if((rule.Quest!=0 && !done.Contains(rule.Quest) &&
            !QuestCatalog.HasRoad(stage,Town,Area,rule.Quest)) ||
           (Town==17 && done.Contains(6359u)) ||
           (Town==60 && !done.Contains(6201u) && !done.Contains(6212u)) ||
           (Town==80 && Area==3 && !done.Contains(12385u) && !done.Contains(12395u)) ||
           (Town==92 && !done.Contains(12353u) && !done.Contains(12363u)))
        {
            reason="请先满足目的地的剧情和通行条件。";
            return null;
        }

        if(npc!=uint.MaxValue)
        {
            reason="该 NPC 不在所选传送位置，请重新选择。";
            return byPlayer ? null : AuraNpcLanding(rule,npc);
        }
        if(rule.Walkable.Any(b=>X>=b.X && X<b.X+b.Width && Y>=b.Y && Y<b.Y+b.Height))
            return this;
        reason="该位置不可站立，请重新选择小地图上的传送位置。";
        if(byPlayer || !KnownAuraAnchor()) return null;
        return rule.Walkable.Where(b=>X>=b.X && X<b.X+b.Width && b.Y>Y)
            .OrderBy(b=>b.Y).Select(b=>this with {Y=b.Y}).FirstOrDefault();
    }
}
