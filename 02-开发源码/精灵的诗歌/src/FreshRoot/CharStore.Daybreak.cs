#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // etc/crackofdaybreak.etc and the independent actions of 10306646/48.
    // Count admission, not successful clears. A ticket can replace materials
    // without increasing the daily limit. The box contains two distinct items.
    private const uint DaybreakDungeon = 530;
    private const int DaybreakBase = 2;
    private const long DaybreakExtra = 10306646;

    private static bool HarlemDaily(long item) =>
        item is >=10306646 and <=10306648 or 490703078 or 490704555 or 490704554;

    private static bool HarlemPass(long item) =>
        item is 10306648 or 490703078 or 490704555 or 490013703 or 490013878 or 490704554 or 490013877;

    // Work on an uncommitted state. If route, fatigue or inventory checks
    // reject the request, the caller discards the counter together with costs.
    private static string? SpendDaybreakEntry(string state, DateTimeOffset now)
    {
        var root = JsonNode.Parse(state)!.AsObject();
        var day = DungeonCountsDay(now);
        bool same = root["daybreak_day"]?.GetValue<string>() == day;
        int spent = same ? ReadCount(root,"daybreak_spent") : 0;
        int extra = same ? ReadCount(root,"daybreak_extra") : 0;
        if (spent == int.MaxValue || spent >= DaybreakBase + (long)extra) return null;
        root["daybreak_day"] = day;
        root["daybreak_spent"] = spent + 1;
        root["daybreak_extra"] = extra;
        return root.ToJsonString();
    }

    private CharRow? AddDaybreakEntry(CharRow row, ushort slot, DateTimeOffset now)
        => AddHarlemEntry(row,slot,now,DaybreakExtra,"daybreak");

    // 哈林強襲：7 張強襲圖共用每日 3 次（10306647 加 1 次），與黎明裂縫
    // 每日 2 次（10306646 加 1 次）同模型。客戶端靠 N537 顯示/解鎖，
    // 此前從未下發，強襲鎖「今日無法入場」、黎明顯示 0/0。
    internal static readonly uint[] AssaultDungeons = [7320,7321,7323,7324,7325,7326,7327];
    private const int AssaultBase = 3;
    internal const long AssaultExtra = 10306647;
    internal static bool IsAssault(uint dungeon) => AssaultDungeons.Contains(dungeon);

    private static (int Spent,int Extra) HarlemUsage(JsonObject root,string prefix,DateTimeOffset now)
        => root[prefix+"_day"]?.GetValue<string>() == DungeonCountsDay(now)
            ? (ReadCount(root,prefix+"_spent"),ReadCount(root,prefix+"_extra")) : (0,0);

    internal static (byte Daybreak,byte Assault) HarlemRemaining(CharRow row,DateTimeOffset now)
    {
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        var d = HarlemUsage(root,"daybreak",now);
        var a = HarlemUsage(root,"assault",now);
        return ((byte)Math.Clamp(DaybreakBase+d.Extra-d.Spent,0,127),
                (byte)Math.Clamp(AssaultBase+a.Extra-a.Spent,0,127));
    }

    private static string? SpendAssaultEntry(string state, DateTimeOffset now, bool hidden=false)
    {
        var root = JsonNode.Parse(state)!.AsObject();
        var (spent,extra) = HarlemUsage(root,"assault",now);
        int hiddenSpent = HarlemHiddenSpent(root,now);
        // 隱藏關每日1次獨立計數（普通3次打滿後開放），不佔普通次數。
        if (hidden ? hiddenSpent >= 1 : spent >= AssaultBase + (long)extra) return null;
        root["assault_day"] = DungeonCountsDay(now);
        root["assault_spent"] = spent + (hidden ? 0 : 1);
        root["assault_extra"] = extra;
        root["assault_hidden_spent"] = hiddenSpent + (hidden ? 1 : 0);
        return root.ToJsonString();
    }

    private static int HarlemHiddenSpent(JsonObject root,DateTimeOffset now) =>
        root["assault_day"]?.GetValue<string>() == DungeonCountsDay(now)
            ? ReadCount(root,"assault_hidden_spent") : 0;

    // N1524 強襲每日信息計數與 N1533 黎明總額/已用投影用。
    internal static (int AssaultSpent,int AssaultExtra,int HiddenSpent,int DaybreakSpent,int DaybreakExtra)
        HarlemUsageAll(CharRow row,DateTimeOffset now)
    {
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        var a = HarlemUsage(root,"assault",now);
        var d = HarlemUsage(root,"daybreak",now);
        return (a.Spent,a.Extra,HarlemHiddenSpent(root,now),d.Spent,d.Extra);
    }

    // 強襲任務圖（100 PVF 入場表 7320-7326，7327 為隱藏槽位）與
    // 每日隱藏輪換（95JP assaultmodedungeoninfo，週日=0）。
    internal static readonly uint[] AssaultMissions = [7320,7321,7323,7324,7325,7326];
    internal static readonly uint[] AssaultHiddenByDay = [7326,7320,7321,7323,7324,7325,7326];
    internal static int AssaultDayIndex(DateTimeOffset now) =>
        (int)now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).DayOfWeek;

    private CharRow? AddHarlemEntry(CharRow row, ushort slot, DateTimeOffset now,long item,string prefix)
    {
        // [minimum level] 1, [cool time] 10000, [add dungeon enter count] 1.
        if (row.Level < 1) return null;
        var root = PrepareBagRemoval(row,[(0u,slot,item,1L)],out var remaining);
        if (root == null || (root[prefix+"_ticket_after"]?.GetValue<long>() ?? 0) >
                now.ToUnixTimeMilliseconds()) return null;
        var (spent,extra) = HarlemUsage(root,prefix,now);
        if (extra >= int.MaxValue - AssaultBase) return null;
        root[prefix+"_spent"] = spent;
        root[prefix+"_day"] = DungeonCountsDay(now);
        root[prefix+"_extra"] = extra + 1;
        root[prefix+"_ticket_after"] = now.AddMilliseconds(10000).ToUnixTimeMilliseconds();
        return CommitCharacterState(row,WithInventory(root.ToJsonString(),remaining));
    }

    // etc/freepassitem.etc, WDM 49. Keep the script ordering within
    // the same ticket family. Calendar repair keeps the original one-per-entry charge.
    private static readonly int[] DaybreakPasses = [10306648,490703078,490704555,490013703,490013878];
    private static readonly int[] AssaultPasses = [490704554,490013877];

    private static int[] HarlemEntryCost(CharRow row, uint dungeon,
        List<(int Slot,long ItemId,long Count)> inventory, int[] regular)
    {
        int[] passes = dungeon switch
        {
            DaybreakDungeon => DaybreakPasses,
            7320 or 7321 or >= 7323 and <= 7327 => AssaultPasses,
            _ => Array.Empty<int>()
        };
        foreach (int pass in passes)
            if (inventory.Any(v => v.ItemId == pass && v.Count > 0 && !LockedInBag(row,v.Slot)))
                return [pass,1];
        return regular;
    }
}

public sealed partial class GameServer
{
    // 強襲/黎明解鎖靠專用包，不只 N537（95JP #233 實證，100 包號以
    // EMOTICON/皮膚錨點偏移 -12 定：強襲每日 N1524、黎明信息 N1533；
    // 選強襲 CMD 以皮膚/表情 CMD 偏移 -8 定為 C1539）。
    // N1524: [普通已用,隱藏已用,今日索引,0,0]，缺包客戶端以 0xFF
    // 判定「今天無法入場」整排鎖死。N1533: 總額度 u32 + 0x104 +
    // 保留 u32 + (副本,已用) 映射，黎明顯示/解鎖讀它。
    private async Task PublishHarlemEntriesAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s) || s.Selected is not { Level:>=95 } row ||
           s.Account!=row.AccountId || s.SpecialRunKind!=0)return;
        var now=DateTimeOffset.UtcNow;
        var left=CharStore.HarlemRemaining(row,now);
        var use=CharStore.HarlemUsageAll(row,now);
        await SendAsync(stream,s,0,1524,new byte[]{
            (byte)Math.Clamp(use.AssaultSpent,0,3),
            (byte)Math.Clamp(use.HiddenSpent,0,1),
            (byte)CharStore.AssaultDayIndex(now),0,0},"assault-daily1524");
        var crack=new byte[8+0x104];
        BitConverter.GetBytes((uint)(2+use.DaybreakExtra)).CopyTo(crack,0);
        BitConverter.GetBytes(0x104u).CopyTo(crack,4);
        BitConverter.GetBytes(530u).CopyTo(crack,12);
        BitConverter.GetBytes((uint)Math.Clamp(use.DaybreakSpent,0,2+use.DaybreakExtra)).CopyTo(crack,16);
        await SendAsync(stream,s,0,1533,crack,"daybreak-info1533");
        async Task Publish(uint dungeon,byte daily)
        {
            byte[] body=[..BitConverter.GetBytes(dungeon),daily,0];
            await SendAsync(stream,s,0,537,body,"harlem-remaining537");
        }
        await Publish(530,left.Daybreak);
        foreach(uint dungeon in CharStore.AssaultDungeons) await Publish(dungeon,left.Assault);
    }

    // C1539 SELECT_ASSAULT_MODE_DUNGEON: body=u32 主副本（7300 普通/
    // 7327 隱藏），ACK=[1,任務圖 u32,0 u32]，客戶端隨後自行 C15/C16
    // 進任務圖；材料/次數在 C16 入場時扣（PrepareQuestDungeon）。
    private async Task SelectAssaultAsync(Stream stream,GameSession s,byte[] body)
    {
        async Task Reject(string why)
        {
            _log.Write($"DIAG assault-select1539 char={s.Selected?.Id} reject={why}");
            await SendAsync(stream,s,1,1539,new byte[]{0,1,0},"assault-select-denied1539");
            await PublishHarlemEntriesAsync(stream,s);
        }
        if(body.Length!=4 || !CurrentPlayer(s) || s.Selected is not { Level:>=95 } row ||
           s.Account!=row.AccountId || s.SpecialRunKind!=0 || s.Phase!="Town")
        { await Reject("state"); return; }
        uint parent=BitConverter.ToUInt32(body,0);
        var now=DateTimeOffset.UtcNow;
        var use=CharStore.HarlemUsageAll(row,now);
        uint mission; bool hidden;
        if(parent==7300)
        {
            if(use.AssaultSpent>=3+use.AssaultExtra){ await Reject("daily-limit"); return; }
            mission=CharStore.AssaultMissions[Random.Shared.Next(CharStore.AssaultMissions.Length)];
            hidden=false;
        }
        else if(parent==7327)
        {
            if(use.AssaultSpent<3 || use.HiddenSpent>=1){ await Reject("hidden-locked"); return; }
            mission=CharStore.AssaultHiddenByDay[CharStore.AssaultDayIndex(now)];
            hidden=true;
        }
        else { await Reject("parent="+parent); return; }
        s.AssaultPick=(mission,hidden);
        _log.Write($"DIAG assault-select1539 char={row.Id} parent={parent} mission={mission} hidden={hidden}");
        var ack=new byte[9]; ack[0]=1;
        BitConverter.GetBytes(mission).CopyTo(ack,1);
        await SendAsync(stream,s,1,1539,ack,"assault-select1539");
    }
}
