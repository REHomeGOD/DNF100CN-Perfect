#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// 活動 115 燃燒疲勞。勾選後普通地下城入場扣兩倍疲勞，擊殺經驗兩倍。預設關閉。
internal static class BurningFatigue
{
    internal const ushort Event=115;
    internal const string Key="burning_fatigue";

    internal static bool Chosen(CharRow row)
    {
        if (!row.StateJson.Contains("\""+Key+"\"",StringComparison.Ordinal)) return false;
        using var doc=JsonDocument.Parse(row.StateJson);
        return doc.RootElement.TryGetProperty(Key,out var value) && value.ValueKind==JsonValueKind.True;
    }

    // etc/burningfatiguebanarea.etc [burning event off dungeon]
    internal static bool Allowed(uint dungeon) => dungeon is not (>=100000531 and <=100000539);

    internal static bool Active(GameSession s) =>
        s.BurningEntry!=default && s.BurningEntry==s.DungeonEnteredAt;

    // N476（030D5850）只讀 U16 與後面一個 U8：0 關、1 開。
    internal static byte[] Status(bool on)
    {
        var body=new byte[16];
        body[2]=on ? (byte)1 : (byte)0;
        return body;
    }
}

public sealed partial class CharStore
{
    internal CharRow? SetBurningFatigue(CharRow row,bool on)
    {
        if (BurningFatigue.Chosen(row)==on) return row;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (on) root[BurningFatigue.Key]=true;
        else root.Remove(BurningFatigue.Key);
        return CommitCharacterState(row,root.ToJsonString());
    }

    internal static string BurningFatigueSelfTest()
    {
        int checks=0;
        var failed=new System.Collections.Generic.List<string>();
        void Check(bool ok,string name) { checks++; if(!ok) failed.Add(name); }
        string dir=Path.Combine(Path.GetTempPath(),"burning-selftest-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store=new CharStore(new AppConfig(),new FileLog(dir),dir);
            store.CreateAccount("one","p");
            var row=store.CreateCharacter("one","burn",0,0)!;
            Check(!store.ActivitySwitches.Enabled(BurningFatigue.Event),"closed-by-default");
            var plan=store.ActivitySwitches.Read();
            store.ActivitySwitches.Update(plan.Revision,true,[plan.Events.First(e=>e.Id==BurningFatigue.Event) with {Enabled=true}]);
            Check(store.ActivitySwitches.Enabled(BurningFatigue.Event) &&
                store.ActivitySwitches.VisibleEventIds().Contains(BurningFatigue.Event),"visible-when-open");
            Check(!BurningFatigue.Chosen(row) && store.SetBurningFatigue(row,false)==row,"off");
            var on=store.SetBurningFatigue(row,true);
            Check(on!=null && BurningFatigue.Chosen(on) && store.SetBurningFatigue(on,true)==on,"on");
            var off=store.SetBurningFatigue(on!,false);
            Check(off!=null && !off.StateJson.Contains(BurningFatigue.Key),"off-again");
            Check(!BurningFatigue.Allowed(100000531) && !BurningFatigue.Allowed(100000539) && BurningFatigue.Allowed(53),"ban-list");
            Check(BurningFatigue.Status(true) is {Length:16} status && status[2]==1 && BurningFatigue.Status(false)[2]==0,"wire");
            var now=DateTimeOffset.UtcNow;
            var s=new GameSession {DungeonEnteredAt=now,BurningEntry=now};
            Check(BurningFatigue.Active(s),"active");
            s.DungeonEnteredAt=now.AddSeconds(1);
            Check(!BurningFatigue.Active(s),"next-entry");
            Check(!BurningFatigue.Active(new GameSession()),"no-entry");
        }
        finally { Directory.Delete(dir,true); }
        return failed.Count==0 ? $"burning-selftest PASS checks={checks}" : "burning-selftest FAIL "+string.Join(",",failed);
    }
}

public sealed partial class GameServer
{
    // 疲勞不夠付兩倍時照普通規則進圖，不給兩倍經驗。
    private bool BurningReady(GameSession s,int cost) =>
        s.Selected is {} row && s.SpecialRunKind==0 && !DuelChannel(s) && BurningFatigue.Allowed(s.DungeonId) &&
        Activities.Enabled(BurningFatigue.Event) && BurningFatigue.Chosen(row) &&
        CharStore.GetFatigue(row)>=GmPanelRates.Cost(2*cost);

    private async Task SendBurningFatigueAsync(Stream stream,GameSession s,string label)
    {
        if (s.Selected is not {} row) return;
        await SendAsync(stream,s,0,476,BurningFatigue.Status(
            Activities.Enabled(BurningFatigue.Event) && BurningFatigue.Chosen(row)),label);
    }

    private async Task HandleBurningFatigueAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        CharRow? saved=null;
        if (before!=null && CurrentPlayer(s) && s.Phase is "Town" or "DungeonSelect" && body.Length>=1 && body[0]<=1 &&
            body.AsSpan(1).IndexOfAnyExcept((byte)0)<0 && Activities.Enabled(BurningFatigue.Event))
            saved=_store.SetBurningFatigue(before!,body[0]==1);
        if (saved!=null && saved!=before) ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,554,saved==null ? Packets.Fail(20) : new byte[]{1,0,0,0,0,0,0,0},
            saved==null ? "burning-denied554" : "burning-saved554");
        await SendBurningFatigueAsync(stream,s,"burning-state476");
    }
}
