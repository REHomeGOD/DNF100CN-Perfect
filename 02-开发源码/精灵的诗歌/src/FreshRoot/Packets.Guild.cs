#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
namespace FreshRoot;

public static partial class Packets
{
    // Some recommended routes (including 100000002) have no entry in
    // DungeonBasisLevel. Their players still earn guild XP on a real clear.
    internal static uint GuildBasis(int level)=>ClearExpByLevel[Math.Clamp(level,1,100)-1];

    // Guild wire layout ported from 110cn native100 (Serve100.Protocol
    // LocalGuildPackets / LocalGuildDirectoryPackets / membership and
    // services packets), adapted to the 1.1 GuildGroup/GuildMember save.
    // The previous 1.1 layout shifted field semantics (member level slot
    // carried the character id, grade rows started at the leader, the
    // reform block carried crystals/tier/coins), so the client left the
    // guild window on its abcdefghi/000/999/2999 placeholders.
    private static byte[] GuildPayload(Action<BinaryWriter> write)
    {
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        write(w);
        return ms.ToArray();
    }
    private static void GuildText(BinaryWriter w,string value,int max=255)
    {
        if(!NativeSocialText.Write(w,value,max))throw new InvalidDataException("公会字段长度异常");
    }
    // Memo/notice text saved under the old wider limits must still fit the
    // native reader capacities; trim on a character boundary.
    private static string GuildTrim(string value,int maxBytes)
    {
        var codec=Encoding.GetEncoding(54936);
        while(value.Length>0&&codec.GetByteCount(value)>maxBytes)value=value[..^1];
        return value;
    }
    internal static byte GuildGrade(GuildView view)=>MemberGrade(view.Group,view.Character,view.Self);
    internal static byte MemberGrade(GuildGroup g,int character,GuildMember member)=>
        (byte)(character==g.Leader?1:member.Grade is >=2 and <=4?member.Grade:4);
    // Permission bits aligned to dof100service console-v4.2
    // LocalGuildRules.Permissions, plus bit0: the branch master
    // mask 0x1FFFFE omits bit0 (dof main full mask 0x3FFFF has
    // it), and the member right-click "adjust grade" item stayed
    // hidden for the master online and offline (2026-12-26);
    // expel showed, so the master grade itself was recognised.
    // The 110cn-derived table lacked bit14, so the client greyed
    // the small-group create button even for the guild master.
    // Private-server convenience: bit14 (small-group create) is
    // granted to every grade so any member can create a group;
    // the server-side create rule is relaxed to match. Row 0 also
    // carries the full mask: with row 1 already full the master
    // create button stayed grey in game (2026-12-26), so the client
    // permission lookup is not reading row 1 for the master (grade
    // cache 0 / grade-1 indexing); row 0 is otherwise unused.
    internal static uint GuildPermissions(byte grade)=>grade switch
    {
        0=>0x1FFFFE,
        1=>0x1FFFFE,
        2=>(1U<<14)|(1U<<10)|(1U<<4)|(1U<<1)|(1U<<7)|(1U<<15)|(1U<<18),
        3=>(1U<<1)|(1U<<14)|(1U<<15),
        4=>(1U<<14)|(1U<<15),
        5=>1U<<14,
        _=>0
    };
    // Reform class is 0-based (Tier 1..5 -> class 0..4), level is the
    // class-local 1..10, matching 110cn LocalGuildModule.Decorate.
    internal static (byte Class,byte Level) GuildReform(GuildGroup g) // shared with directory packets
    {
        int tier=Math.Clamp(g.Tier,1,5);
        int level=Math.Clamp(GuildCN.Level(g)-(tier-1)*10,1,10);
        return ((byte)(tier-1),(byte)level);
    }
    internal static byte[] GuildLine(string text)=>GuildPayload(w=>GuildText(w,GuildTrim(text,255),255));
    internal static byte[] GuildMemo(string name,string memo)=>GuildPayload(w=>{
        GuildText(w,name,30);GuildText(w,GuildTrim(memo,20),20);});
    internal static byte[] GuildCreated(GuildGroup g)=>GuildPayload(w=>{w.Write(g.Id);GuildText(w,g.Name,49);});
    internal static byte[] GuildEntered(GuildGroup g,CharRow row)=>GuildPayload(w=>{
        w.Write(g.Id);w.Write(row.Id);GuildText(w,g.Name,30);GuildText(w,row.Name,30);
    });
    // ACK153 seceded: U8(1), kind (1 leave / 2 expel), guild, U8(1), target.
    internal static byte[] GuildExit(string guild,string target,bool removed)=>GuildPayload(w=>{
        w.Write((byte)1);w.Write((byte)(removed?2:1));GuildText(w,guild,49);
        w.Write((byte)0);GuildText(w,target,49); // region = ticket server group 0
    });
    // N70, 110cn LocalGuildPackets.Info native100 layout. The U32 after
    // tags/recruitment carries the creation time (GUILDBIRTH slot).
    // N70 layout aligned to dof100service console-v4.2 capture-corrected
    // ManagementState (成品服实抓): first U8 is class*10+level, member
    // count is followed by 0x32, the master flag sits after the notice,
    // then an empty homepage STR(0x400), master name(0x11), online count
    // and promotion. Benefits block is empty; the guild channel button
    // needs the channel-directory group key + current channel, then
    // tags/join mode and the created/class/level/xp/funds/crystal tail.
    // The previous 110cn/95JP hybrid (master flag first, mark+xp slots,
    // type-6 benefit row) shifted these fields.
    internal static byte[] GuildInfo(GuildView view,int online=0,byte group=1,byte channel=0)=>GuildPayload(w=>{
        var g=view.Group;
        var (cls,level)=GuildReform(g);
        string intro=g.Introduction.Length!=0?g.Introduction:
            g.Notice.Length!=0?g.Notice:"欢迎加入"+g.Name;
        GuildText(w,g.Name,49);
        w.Write((byte)(cls*10+level));w.Write((byte)0);
        w.Write((ushort)view.Members.Length);w.Write((byte)0x32);
        GuildText(w,GuildTrim(g.Notice,255),255);
        w.Write((byte)(GuildGrade(view)==1?1:0));w.Write((byte)0);w.Write((byte)0);
        w.Write(0);w.Write(0);
        GuildText(w,"",1023);
        GuildText(w,GuildTrim(view.Leader.Name,16),16);
        w.Write((ushort)Math.Clamp(online,0,ushort.MaxValue));
        GuildText(w,GuildTrim(intro,255),255);
        string[] names=["","会长","副会长","高级会员","普通会员","新进会员"];
        for(int n=0;n<names.Length;n++)
        {
            w.Write(GuildPermissions((byte)n));
            var label=new byte[24];Encoding.GetEncoding(54936).GetBytes(names[n]).CopyTo(label,0);
            w.Write(label);
        }
        w.Write((byte)0); // benefits empty (capture form)
        w.Write(Math.Max(0,view.Coins));w.Write((byte)0);w.Write(0);w.Write((byte)1);
        w.Write((uint)group);w.Write((uint)channel);w.Write(0);w.Write(0);
        w.Write((ushort)0);w.Write((byte)0);w.Write((byte)0);
        w.Write(g.Tags);w.Write(g.JoinMode);
        w.Write(g.Created);w.Write((uint)cls);w.Write((uint)level);
        w.Write((long)Math.Max(0,g.Xp));w.Write(0);
        w.Write(Math.Max(0,g.Funds));w.Write(Math.Max(0,g.Crystals));w.Write((byte)0);
    });
    // N283 actor guild label (dof100service main+branch): U16 actor,
    // U32 guild id, STR guild name; writes actor+0x3F0 guild id that
    // the member-list ACK validates. Id 0 clears the label.
    internal static byte[] GuildActor(int actor,int guildId,string guildName)=>GuildPayload(w=>{
        w.Write((ushort)actor);w.Write((uint)guildId);GuildText(w,guildName,49);
    });
    // ACK126 grade change (dof100service): U8(1), U8(0), U8 region,
    // STR name, U8 grade.
    internal static byte[] GuildGradeChanged(byte region,string name,byte grade)=>GuildPayload(w=>{
        w.Write((byte)1);w.Write((byte)0);w.Write(region);GuildText(w,name,49);w.Write(grade);
    });
    // N1819 guild hall snapshot: fixed 128 bytes, eight NPC rows
    // (id/level/upgrade-ends/contract-ends). The guardian stone
    // (first row) levels with the guild tier; the other facilities
    // carry their saved levels and contract expiry (C1762 hall
    // actions). Upgrades complete immediately, so upgrade-ends is
    // only the guardian stone promotion timer.
    internal static byte[] GuildHall(GuildGroup g)=>GuildPayload(w=>{
        for(int i=0;i<8;i++)WriteGuildHallRow(w,g,i);
    });
    // N1818 single facility row, same 16-byte layout as one N1819 row.
    internal static byte[] GuildHallRow(GuildGroup g,int index)=>GuildPayload(w=>WriteGuildHallRow(w,g,index));
    private static void WriteGuildHallRow(BinaryWriter w,GuildGroup g,int i)
    {
        w.Write(GuildCN.FacilityIds[i]);
        w.Write((uint)GuildCN.FacilityLevel(g,i));
        w.Write(i==0?(uint)Math.Clamp(g.Promotion,0,int.MaxValue):0u);
        w.Write((uint)Math.Clamp(GuildCN.FacilityContract(g,i),0,uint.MaxValue));
    }
    // ACK1762 hall action: U8(1) + U32 action + U32 error
    // (0 ok, 14 invalid/maxed, 95 contract cap, 183 requirement/funds).
    internal static byte[] GuildHallAction(uint action,uint error)=>GuildPayload(w=>{
        w.Write((byte)1);w.Write(action);w.Write(error);
    });
    // ACK1498 guild ranking page (dof100service console-v4.2
    // LocalGuildPackets.GuildRanking, capture layout): U8(1) +
    // guildId + current/last/previous (rank I32 + total F32), then
    // current and last score rows. Scores are F32; writing integers
    // renders as 0, which was the reported empty ranking page (the
    // old packet carried only the rank). Row order in the packet is
    // members/weekly/dungeon + 12B, then adventure/duel + 8B +
    // contribution.
    internal static byte[] GuildRanking(int guildId,CharStore.GuildRankingData data)=>GuildPayload(w=>{
        void F(uint v)=>w.Write((float)v);
        w.Write((byte)1);w.Write((uint)guildId);
        w.Write(data.Rank);F((uint)data.Scores.Sum(v=>(long)v));
        w.Write(data.LastRank);F((uint)data.LastScores.Sum(v=>(long)v));
        w.Write(data.PrevRank);F(0);
        foreach(var row in new[]{data.Scores,data.LastScores})
        {F(row[0]);F(row[1]);F(row[3]);w.Write(new byte[12]);}
        foreach(var row in new[]{data.Scores,data.LastScores})
        {F(row[4]);F(row[5]);w.Write(new byte[8]);F(row[2]);}
    });
    private static void FixedGuildText(BinaryWriter w,string value,int length)
    {
        var raw=Encoding.GetEncoding(54936).GetBytes(GuildTrim(value,length));
        var field=new byte[length];
        raw.AsSpan(0,Math.Min(raw.Length,length)).CopyTo(field);
        w.Write(field);
    }
    // ACK1499 ranking search: U8(1), queryMode, U16 totalPages,
    // U16 count, 80B rows (guildId, rank, score F32, 1, 0, name23,
    // master30, 0, members U16, class, 3B).
    internal static byte[] GuildRankingSearch(byte queryMode,
        (uint GuildId,uint Rank,uint Score,string Name,string Master,ushort Members,byte Class)[] rows)=>
        GuildPayload(w=>{
            w.Write((byte)1);w.Write(queryMode);
            w.Write((ushort)1);w.Write((ushort)rows.Length);
            foreach(var row in rows)
            {
                w.Write(row.GuildId);w.Write(row.Rank);w.Write((float)row.Score);
                w.Write(1);w.Write(0);
                FixedGuildText(w,row.Name,23);FixedGuildText(w,row.Master,30);
                w.Write((byte)0);w.Write(row.Members);w.Write(row.Class);
                w.Write(new byte[3]);
            }
        });
    // Guild hongbao (dof100service console-v4.2 LocalGuildPackets):
    // ACK1294 U8(1)+U16 members+U32 spent today+U32 taken today
    // +U32 rows, row 44B id/item/name[30]/remaining/finished/expires.
    internal static byte[] GuildHongbaoList(CharStore.HongbaoListReply reply)=>GuildPayload(w=>{
        w.Write((byte)1);w.Write((ushort)Math.Clamp(reply.Members,0,ushort.MaxValue));
        w.Write(reply.Spent);w.Write(reply.TakenToday);w.Write(reply.Rows.Length);
        foreach(var row in reply.Rows)
        {
            w.Write(row.Id);w.Write(row.Item);FixedGuildText(w,row.Sender,30);
            w.Write((byte)row.Remaining);w.Write((byte)(row.Finished?1:0));
            w.Write((uint)Math.Clamp(row.ExpiresAt,0,uint.MaxValue));
        }
    });
    // ACK1296 U8(1)+U32 rows, row 36B seq/name[30]/amount/U8.
    internal static byte[] GuildHongbaoHistory((string Name,int Amount)[] rows)=>GuildPayload(w=>{
        w.Write((byte)1);w.Write(rows.Length);
        for(int i=0;i<rows.Length;i++)
        {
            w.Write((byte)(i+1));FixedGuildText(w,rows[i].Name,30);
            w.Write(rows[i].Amount);w.Write((byte)0);
        }
    });
    // ACK1297 result/item/id; ACK1298 result/0/amount.
    internal static byte[] GuildHongbaoGiven(uint result,int item,int id)=>GuildPayload(w=>{
        w.Write((byte)1);w.Write(result);w.Write(item);w.Write(id);});
    internal static byte[] GuildHongbaoTaken(uint result,int amount)=>GuildPayload(w=>{
        w.Write((byte)1);w.Write(result);w.Write(0);w.Write(amount);});
    // N1256 claimable/taken-today counts for the chat hint.
    internal static byte[] GuildHongbaoCount(int claimable,int taken)=>GuildPayload(w=>{
        w.Write(claimable);w.Write(taken);});
    internal static byte[] GuildHongbaoFail()=>GuildPayload(w=>{
        w.Write((byte)0);w.Write((ushort)34);w.Write(0);});
    internal static byte[] GuildEmptyMembers()=>GuildPayload(w=>{
        w.Write((byte)1);w.Write(0);GuildText(w,"",30);
        w.Write((ushort)0);w.Write((ushort)0);w.Write(0);
    });
    // ACK67/ACK140 member list, 110cn LocalGuildPackets.Members layout:
    // level is the U16 after the memo, grade sits after the channel.
    // Member row tail region must equal the actor server group: the
    // client binds a member row to the scene actor by region+name,
    // and a mismatch leaves the guild window left panel on its
    // abcdefghi/000/999 placeholder (dof100service db26f2a8, client
    // 0x3FC97D0->0x3FAE070 compares actor+0x4EC). The actor group is
    // the launcher-ticket server number 0, NOT the channel-directory
    // group (1 here): dof keeps every region field at ServerGroup=0
    // while its channels also live under group 0, so copying their
    // channel group into the tail was the mismatch. key1 stays the
    // channel-directory group for the channel-name lookup, key2=1.
    // The U32 after grade is offline seconds (0 while online), not
    // contribution points.
    internal static byte[] GuildMembers(GuildView v,Func<int,byte> channel,bool all,byte group=1)=>GuildPayload(w=>{
        w.Write((byte)1);w.Write(v.Group.Id);
        GuildText(w,v.Group.Name,30);
        w.Write((ushort)v.Members.Length);w.Write((ushort)v.Members.Length);
        foreach(var (r,person) in v.Members)
        {
            w.Write(r.Id);GuildText(w,r.Name,30);GuildText(w,GuildTrim(person.Memo,20),20);
            w.Write((ushort)Math.Clamp(r.Level,0,65535));
            w.Write((byte)r.Job);w.Write(CharStore.GetGrowType(r));
            byte ch=channel(r.Id);
            byte listable=ch==255?(byte)1:(byte)0;
            w.Write(group);w.Write((byte)1);w.Write(ch);
            w.Write((byte)0);w.Write((byte)0);
            w.Write(MemberGrade(v.Group,r.Id,person));
            w.Write(ch==255?1:0);w.Write(r.Id);w.Write(listable);
            GuildText(w,"",30);
            w.Write(listable);w.Write((byte)0);w.Write((byte)0);w.Write((byte)0);
            w.Write(0);w.Write(0);w.Write(0);w.Write((byte)0);w.Write((byte)0);
        }
        if(all)w.Write(0);
    });
    // ACK1447/ACK1448 grade pages, 128 rows per page. Row: U8(1), name,
    // grade, two zero bytes.
    internal static List<(ushort Opcode,byte[] Body)> GuildGradePages(GuildView v)
    {
        var pages=new List<(ushort,byte[])>();
        const int rowsPerPage=128;
        for(int offset=0;offset<Math.Max(1,v.Members.Length);offset+=rowsPerPage)
        {
            int count=Math.Min(rowsPerPage,Math.Max(0,v.Members.Length-offset));
            int at=offset;
            pages.Add(((ushort)(offset==0?1447:1448),GuildPayload(w=>{
                w.Write((byte)1);w.Write(v.Group.Id);
                if(at==0)w.Write((ushort)v.Members.Length);
                w.Write((ushort)count);
                for(int i=at;i<at+count;i++)
                {
                    var r=v.Members[i].Row;
                    w.Write((byte)0);GuildText(w,r.Name,49); // region 0
                    w.Write(MemberGrade(v.Group,r.Id,v.Members[i].Member));
                    w.Write((byte)0);w.Write((byte)0);
                }
            })));
            if(v.Members.Length==0)break;
        }
        return pages;
    }
    internal sealed record GuildDirectoryRow(GuildGroup Group,string Leader,int Members);
    // ACK1445 directory / ACK1446 account directory. The trailing U32 in
    // each row is present in both variants; omitting it in 1446 shifts
    // the class/level and account-member sections.
    internal static byte[] GuildDirectory(IReadOnlyList<GuildDirectoryRow> rows,uint total,byte page,
        IReadOnlyList<(int Guild,string Character)>? accountMembers)=>GuildPayload(w=>{
        w.Write((byte)1);
        if(accountMembers==null){w.Write(total);w.Write(page);}
        w.Write((byte)Math.Min(255,rows.Count));
        foreach(var row in rows.Take(255))
        {
            var g=row.Group;
            w.Write(g.Id);w.Write((byte)0);w.Write(0);
            w.Write((ushort)Math.Min(ushort.MaxValue,row.Members));w.Write(1); // mark
            GuildText(w,g.Name,255);GuildText(w,row.Leader,255);
            GuildText(w,GuildTrim(g.Notice,255),255);
            w.Write(0);
            var (cls,level)=GuildReform(g);
            w.Write(cls);w.Write(level);
        }
        if(accountMembers!=null)
        {
            w.Write((byte)Math.Min(255,accountMembers.Count));
            foreach(var member in accountMembers.Take(255))
            {
                w.Write(member.Guild);w.Write((byte)0);GuildText(w,member.Character,255);
            }
        }
    });
    // ACK737 directory detail, including the creation time.
    internal static byte[] GuildDirectoryDetail(GuildDirectoryRow row)=>GuildPayload(w=>{
        var g=row.Group;
        w.Write((byte)1);w.Write(g.Id);
        GuildText(w,g.Name,255);
        w.Write((ushort)Math.Min(ushort.MaxValue,row.Members));
        GuildText(w,row.Leader,255);
        w.Write(0);
        w.Write((byte)0); // tag list
        GuildText(w,GuildTrim(g.Notice,255),255);
        w.Write((byte)0);w.Write(0);w.Write(0);
        w.Write(g.Created);
        w.Write(1000); // member capacity
        w.Write(0);
        var (cls,level)=GuildReform(g);
        w.Write(cls);w.Write(level);
    });
    // Guild small groups (dof100service console-v4.2
    // LocalGuildPackets): ACK1774 U8(1)+U32 action+U32 error;
    // 132B group row; N1908 action+row, N1909 member event 45B,
    // N1912 fixed 10 rows, N1914 count + fixed 1000 member rows.
    // Region bytes are the actor server group 0.
    internal static byte[] GuildSmallGroupResult(uint action,uint error)=>GuildPayload(w=>{
        w.Write((byte)1);w.Write(action);w.Write(error);});
    private static void WriteSmallGroupRow(BinaryWriter w,CharStore.GuildSmallGroupRow row)
    {
        w.Write((uint)row.Id);w.Write(0);w.Write((byte)0);w.Write((byte)0);
        w.Write((byte)Math.Min(255,GuildCN.MemberLimit));
        w.Write((byte)(row.Private?1:0));
        FixedGuildText(w,row.Name,30);FixedGuildText(w,row.Text,51);
        FixedGuildText(w,row.LeaderName,31);
        w.Write((uint)row.Leader);w.Write((byte)0);w.Write(new byte[3]);
    }
    internal static byte[] GuildSmallGroupInfo(CharStore.GuildSmallGroupRow? row)=>GuildPayload(w=>{
        w.Write((byte)1);
        if(row==null){w.Write(1);w.Write(new byte[91]);return;}
        w.Write(0);w.Write((uint)row.Id);w.Write((byte)(row.Private?1:0));
        FixedGuildText(w,row.Name,30);FixedGuildText(w,row.Text,51);
        w.Write((uint)row.Leader);w.Write((byte)0);
    });
    internal static byte[] GuildSmallGroupNotice(uint action,CharStore.GuildSmallGroupRow row)=>GuildPayload(w=>{
        w.Write(action);WriteSmallGroupRow(w,row);});
    internal static byte[] GuildSmallGroupMember(int group,int character,uint action,string name)=>GuildPayload(w=>{
        w.Write((uint)group);w.Write((ushort)0);w.Write((uint)character);
        w.Write((byte)0);w.Write(action);FixedGuildText(w,name,30);});
    internal static byte[] GuildSmallGroupList(CharStore.GuildSmallGroupRow[] rows)=>GuildPayload(w=>{
        foreach(var row in rows.Take(10))WriteSmallGroupRow(w,row);
        w.Write(new byte[(10-Math.Min(10,rows.Length))*132]);
    });
    internal static byte[] GuildSmallGroupMembers((int Group,int Character)[] rows)=>GuildPayload(w=>{
        w.Write((uint)rows.Length);
        foreach(var row in rows.Take(1000))
        {w.Write((uint)row.Group);w.Write((uint)row.Character);w.Write((byte)0);w.Write(new byte[3]);}
        w.Write(new byte[(1000-Math.Min(1000,rows.Length))*12]);
    });
    // N1910 small-group chat: fixed 313B, actor U16 at 4, region at
    // 9, name fixed 29 at 10, text fixed 255 at 57 (dof capture).
    internal static byte[] GuildSmallGroupChat(int actor,string name,string text)
    {
        var body=new byte[313];
        BitConverter.GetBytes((ushort)actor).CopyTo(body,4);
        var codec=Encoding.GetEncoding(54936);
        codec.GetBytes(GuildTrim(name,29)).CopyTo(body,10);
        codec.GetBytes(GuildTrim(text,255)).CopyTo(body,57);
        return body;
    }
    // ACK348 application accepted / joined.
    internal static byte[] GuildApplied(GuildDirectoryRow row)=>GuildPayload(w=>{
        w.Write((byte)1);w.Write(row.Group.Id);
        GuildText(w,row.Group.Name,511);GuildText(w,row.Leader,511);
        w.Write(row.Members);w.Write((byte)0);
    });
}
