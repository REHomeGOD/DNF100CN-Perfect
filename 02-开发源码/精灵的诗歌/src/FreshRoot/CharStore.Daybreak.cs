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

    private static string? SpendAssaultEntry(string state, DateTimeOffset now)
    {
        var root = JsonNode.Parse(state)!.AsObject();
        var (spent,extra) = HarlemUsage(root,"assault",now);
        if (spent >= AssaultBase + (long)extra) return null;
        root["assault_day"] = DungeonCountsDay(now);
        root["assault_spent"] = spent + 1;
        root["assault_extra"] = extra;
        return root.ToJsonString();
    }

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
    // the same ticket family. 490013703 expired on 2020-01-14 06:00.
    private static readonly int[] DaybreakPasses = [10306648,490703078,490704555,490013878];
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
    // N537 入場次數：黎明裂縫 530 + 每張強襲圖各一包（共用剩餘），
    // 每日重置、無每週上限（255）。不下發客戶端就鎖定/顯示 0/0。
    private async Task PublishHarlemEntriesAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s) || s.Selected is not { Level:>=95 } row ||
           s.Account!=row.AccountId || s.SpecialRunKind!=0)return;
        var left=CharStore.HarlemRemaining(row,DateTimeOffset.UtcNow);
        async Task Publish(uint dungeon,byte daily)
        {
            byte[] body=[..BitConverter.GetBytes(dungeon),daily,byte.MaxValue];
            await SendAsync(stream,s,0,537,body,"harlem-remaining537");
        }
        await Publish(530,left.Daybreak);
        foreach(uint dungeon in CharStore.AssaultDungeons) await Publish(dungeon,left.Assault);
    }
}
