#if CN100_SHORTCUTS
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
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
        return failed.Count==0 ? $"companion-selftest PASS actors={built}" : "companion-selftest FAIL "+string.Join(",",failed);
    }
}
#endif
