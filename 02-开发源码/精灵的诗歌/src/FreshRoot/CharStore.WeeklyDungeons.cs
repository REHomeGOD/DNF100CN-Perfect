#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // CN100 adventurersystem2018.etc [first weekly dungeon info config].
    private static readonly byte[] WeeklyDefaults = [27,26,19,22,24];
    private static Encoding WeeklyNameEncoding => Encoding.GetEncoding(54936);

    // The native display table has 28 indices. Five retired indices have no
    // display rule in this client. Empty positions use 0xff, not dungeon 0.
    private static bool WeeklyIndex(byte id) =>
        id is 0 or 1 or 4 or (>=6 and <=15) or 17 or (>=19 and <=27);

    private static bool ValidWeeklySelection(byte[] values)
    {
        if (values.Length!=5) return false;
        uint seen=0;
        foreach (byte id in values)
        {
            if (id==byte.MaxValue) continue;
            if (!WeeklyIndex(id)) return false;
            uint bit=1u<<id; // Valid column indices are all below 28.
            if ((seen & bit)!=0) return false;
            seen|=bit;
        }
        return true;
    }

    // 选角画面还没有当前角色。只读查询用同账号任一角色核对归属，不写任何资料。
    internal CharRow? WeeklyRosterOwner(string account)
    {
        if (PostgresUp || string.IsNullOrEmpty(account)) return null;
        lock (_gate)
            return _file.Characters.Where(c=>c.AccountId==account).OrderBy(c=>c.Slot).ThenBy(c=>c.Id).FirstOrDefault();
    }

    // C783 and N708 share the same five-byte layout. Never persist a read,
    // including the first visit to a character with no saved selection.
    internal byte[]? WeeklyDungeons(CharRow expected,byte[]? selection=null)
    {
        if (PostgresUp || (selection!=null && !ValidWeeklySelection(selection))) return null;
        lock (_gate)
        {
            if (IndexOfRosterRowLocked(expected.Id,expected.AccountId)<0) return null;
            var data=AdventureData(expected.AccountId);
            var saved=data.WeeklyDungeons;
            if (selection==null) return (saved!=null && ValidWeeklySelection(saved) ? saved : WeeklyDefaults).ToArray();
            if (saved==null || !saved.SequenceEqual(selection))
                SaveAdventureData(expected.AccountId,data with { WeeklyDungeons=selection.ToArray() });
            return selection.ToArray();
        }
    }

    // Caller holds _gate so the C782 roster and account counter can be read together.
    private CharRow[] WeeklyRosterLocked(CharRow expected)
    {
        if (PostgresUp) return [];
        var account=_file.Characters.Where(c=>c.AccountId==expected.AccountId)
            .OrderBy(c=>c.Slot).ThenBy(c=>c.Id).ToArray();
        return account.Any(c=>c.Id==expected.Id) ? account : [];
    }

    private static bool PutWeeklyName(List<byte> output,string name)
    {
        var raw=WeeklyNameEncoding.GetBytes(name);
        if (raw.Length is <1 or >=30 || name.Contains('\0')) return false;
        Wire.PutU32(output,(uint)raw.Length);
        output.AddRange(raw);
        return true;
    }

    // C781 requests the account's character list for the selected region.
    // N705 also feeds the name list. Its weekly tab filters to Lv95+ itself.
    internal byte[]? WeeklyCharacters(CharRow expected,byte region,bool current=true)
    {
        CharRow[] roster;
        lock (_gate) roster=WeeklyRosterLocked(expected);
        if (roster.Length is 0 or >byte.MaxValue) return null;
        var output=new List<byte>{region,(byte)roster.Length};
        foreach (var member in roster)
        {
            if (!PutWeeklyName(output,member.Name)) return null;
            output.Add(current && member.Id==expected.Id ? (byte)1 : (byte)0);
            Wire.PutU16(output,(ushort)Math.Clamp(member.Level,1,100));
            output.Add((byte)member.Job);
            output.Add((byte)AdventureRules.Branch(member));
            output.Add((byte)AdventureRules.Stage(member));
            output.Add(0);
        }
        return output.ToArray();
    }

    private const int WeeklyRecordSize = 252;

    // C782 has a region, a column (28 means initial fetch), up to fourteen
    // names and no account ID. Resolve only names from the current account.
    internal byte[]? WeeklyCounts(CharRow expected,byte[] body)
    {
        if (body.Length<3 || body[1]>28 || body[2] is 0 or >14) return null;
        CharRow[] roster;
        DateTimeOffset now;
        int day, revelationEntries;
        lock (_gate)
        {
            roster=WeeklyRosterLocked(expected);
            if (roster.Length==0) return null;
            now=DateTimeOffset.UtcNow;
            day=RevelationDay(now);
            // The ledger uses only Revelation fields, independent of capsule and shop resets.
            var account=_file.AdventureAccounts.GetValueOrDefault(expected.AccountId) ?? new AdventureAccount();
            revelationEntries=RevelationLedger(account,day).RevelationEntries;
        }
        // Reserve up to four length bytes, 29 name bytes and one record per member.
        var output=new List<byte>(2 + body[2] * (4 + 29 + WeeklyRecordSize)){body[0],body[2]};
        var selected=new HashSet<int>();
        int offset=3;
        for (int i=0;i<body[2];i++)
        {
            if (body.Length-offset<4) return null;
            int length=BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(offset));
            offset+=4;
            if (length is <1 or >=30 || body.Length-offset<length) return null;
            string name=WeeklyNameEncoding.GetString(body,offset,length);
            offset+=length;
            CharRow? member=null;
            foreach (var candidate in roster)
            {
                if (candidate.Name!=name) continue;
                member=candidate;
                break;
            }
            if (member==null || !selected.Add(member.Id) || !PutWeeklyName(output,member.Name)) return null;
            output.AddRange(WeeklyRecord(member,now,day,revelationEntries));
        }
        return offset==body.Length ? output.ToArray() : null;
    }

    // N706 has 28 used counts, 28 daily counts and 28 availability bytes.
    // The UI subtracts used counts from its own PVF caps. Daily-only special
    // rewards use the second array. Untracked content displays a dash. Using
    // -100 there would instead keep the native client requesting a refill.
    private byte[] WeeklyRecord(CharRow member,DateTimeOffset now,int day,int revelationEntries)
    {
        var record=new byte[WeeklyRecordSize];
        if (member.Level<95) return record;
        var root=JsonNode.Parse(member.StateJson)!.AsObject();
        // Never skip the original normalization and serialization on reset or migration.
        var counters=ReadDungeonCounts(root,now,out bool dungeonChanged,normalize: false);
        if (dungeonChanged) counters=GetDungeonCounts(member,now);
        void Set(int column,int weekly,int daily)
        {
            if (GmPanelRates.UnlimitedEntries && column is 9 or 17 or 19 or 21) weekly=daily=0;
            BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(4*column),Math.Max(0,weekly));
            BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(112+4*column),Math.Max(0,daily));
            record[224+column]=1;
        }
        Set(0,counters.PreyWeekly,counters.PreyDaily);
        Set(1,counters.CosmoFiendWeekly,counters.CosmoFiendDaily);
        // Native weekly tables 00BE6E10 and 0185CFE4. Hope counts admissions,
        // including abandonments, while the tower consumes a day only on a win.
        var hope = HopeUsage(root,now);
        Set(4,hope.Weekly,hope.Daily);
        var tower = DazzlementCN.ReadRecord(root).Current(day);
        Set(6,tower?.Depth ?? 0,tower?.LastDay == day ? 1 : 0);
        Set(7,counters.FiendWeekly,counters.FiendDaily);
        if(GuildAttempts(member,now) is {} used && used.Valid(now))
            Set(8,used.Weekly,used.Daily);
        Set(9,counters.OculusWeekly,counters.OculusDaily);
        // A single response must not mix service days or account weeks at 06:00.
        var specialDaily = WeeklyDailyCounts(member,day,root);
        ReadOnlySpan<int> specialColumns = [10,11,12,13,21,26];
        foreach (int column in specialColumns)
            Set(column, column == 21 ? revelationEntries : 0, specialDaily[column]);
        Set(14,0,counters.OculusAbyssRewardDaily);
        Set(15,counters.SiroccoRaidWeekly,counters.SiroccoRaidDaily);
        Set(17,counters.ExileWeekly,counters.ExileDaily);
        Set(19,counters.BlackCrowWeekly,counters.BlackCrowDaily);
        var challenge=ReadSiroccoChallengeState(root,now,out bool challengeChanged,normalize: false);
        if (challengeChanged) challenge=GetSiroccoChallengeState(member,now);
        Set(20,challenge.Weekly,challenge.Daily);
        Set(22,0,counters.BlackCrowDaily522);
        Set(23,0,counters.BlackCrowDaily523);
        Set(24,0,counters.BlackCrowDaily524);
        Set(25,0,counters.BlackCrowDaily525);
        Set(27,counters.OzmaWeekly,counters.OzmaDaily);
        return record;
    }
}
