#if CN100_SHORTCUTS
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 換房時隊友會自己跟來：每間新房只補不在場的人，場上永遠最多一組。
    private static string? CompanionFollowTest()
    {
        var plan=new CompanionDeployment(1,"",3,0,1,false,
            [new(1,1,0,0,0),new(2,1,0,0,0),new(3,1,0,0,0)],[],null!);
        ushort next=65531;
        int placed=0;
        CompanionRoom Enter(byte x,bool load=true)
        {
            var joined=plan.MissingSlots().ToDictionary(_=>next--,slot=>plan.Members[slot]);
            var room=plan.Carry((58549,x,0),x,joined);
            if (load) { plan.Arrived(room); placed+=joined.Count; }
            return room;
        }
        // 未載入的房間重發時仍要完整布置，載入後不再加人。
        if (Enter(0,false).Actors.Count!=3 || Enter(0).Actors.Count!=3) return "follow-first";
        for (byte x=1;x<8;x++)
            if (Enter(x).Actors.Count!=3 || placed!=3) return "follow-room"+x;
        // 倒下一人：本房剩兩人，下一間只補他。
        ushort fallen=plan.Following.First(pair=>pair.Value==2).Key;
        plan.Following.Remove(fallen);
        if (plan.Carry((58549,8,0),8).Actors.Count!=2) return "follow-fallen";
        var back=Enter(9);
        return back.Actors.Count==3 && placed==4 && back.Actors.Values.Distinct().Count()==3 &&
            !back.Actors.ContainsKey(fallen) ? null : "follow-return";
    }

    // 逐一核對主人 1～100 級的全部隊友：等級加 5、最高裝備檔、模板存在，且能實際組出角色。
    // 需要 mod-manifest.json 的作品清單。使用暫存資料夾，不碰正式 state。
    internal static string CompanionSelfTest()
    {
        if (!ModCatalog.CompanionRooms) return "companion-selftest FAIL mod-manifest";
        int[] gates=[1,15,30,45,60,75,90,100,100];
        var failed=new List<string>();
        int built=0;
        string dir=Path.Combine(Path.GetTempPath(),"companion-selftest-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store=new CharStore(new AppConfig(),new FileLog(dir),dir);
            store.CreateAccount("selftest","selftest");
            var row=store.CreateCharacter("selftest","selftest",0,0)!;
            row=store.FindCharacter(row.Id)!;
            for (int level=1;level<=100;level++)
            {
                var owner=row with {Level=level};
                // 舊存檔裡落後的等級和很短的戰鬥時間都不能拖累出場狀態。
                var book=new CompanionBook(1,1,true,[1],[new(1,1,0,0,0)],Guid.Empty);
                var team=CompanionView(book,level);
                foreach (var p in team.Roster)
                {
                    uint template=CompanionTemplates.Resolve(p);
                    var actor=CompanionRoster.Build(store,owner,p,0,60000,new CompanionSituation(1,0,false,0,false),team);
                    int weapon=actor==null ? 0 : EquipmentForClient(actor.Role).Count(e=>e.Item1==11);
                    bool ok=p.Level==Math.Min(100,level+5) && CompanionGear.Tier(p)==gates.Count(g=>p.Level>=g) &&
                        template!=0 && ModCatalog.HasCompanionTemplate(template) &&
                        actor!=null && actor.Role.Level==p.Level && weapon==1;
                    if (ok) built++;
                    else if (failed.Count<8) failed.Add($"{level}:{p.Id}");
                }
            }
        }
        finally { Directory.Delete(dir,true); }
        if (CompanionFollowTest() is {} follow) failed.Add(follow);
        return failed.Count==0 ? $"companion-selftest PASS actors={built}" : "companion-selftest FAIL "+string.Join(",",failed);
    }
}
#endif
