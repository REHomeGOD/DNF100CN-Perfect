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
    // TEMPORARY sentinel build (2026-12-25): left panel still on
    // abcdefghi/000/999/GUILDBIRTH after 9f16bbc although login+open
    // logs prove ACK737/ACK1498/N127/N70/N1819 all sent in order and
    // every layout matches 95JP/110cn native100. Each candidate
    // source now carries a distinct recognizable wire-only value
    // (save untouched) so one screenshot identifies which packet the
    // sidebar actually reads: N70 S70NAME/711/712, ACK737
    // S737NAME/737/732, ACK1498 ranks 741/742/743, N58 S58NAME,
    // ACK140 S140NAME, actor SACTOR, directory S1446NAME/746.
    // Remove by flipping this flag once identified.
    internal static readonly bool GuildSentinel=true;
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
    internal static byte GuildGrade(GuildView view)=>(byte)(view.Character==view.Group.Leader?1:4);
    private static uint GuildPermissions(byte grade)=>grade switch
    {
        1=>(1U<<1)|(1U<<5)|(1U<<17)|(1U<<7)|(1U<<8)|(1U<<10)|(1U<<11)|(1U<<12)|(1U<<15)|(1U<<18),
        2=>(1U<<1)|(1U<<7)|(1U<<8)|(1U<<10)|(1U<<15),
        3 or 4=>1U<<15,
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
        w.Write(g.Id);w.Write(row.Id);GuildText(w,GuildSentinel?"S58NAME":g.Name,30);GuildText(w,row.Name,30);
    });
    // ACK153 seceded: U8(1), kind (1 leave / 2 expel), guild, U8(1), target.
    internal static byte[] GuildExit(string guild,string target,bool removed)=>GuildPayload(w=>{
        w.Write((byte)1);w.Write((byte)(removed?2:1));GuildText(w,guild,49);
        w.Write((byte)1);GuildText(w,target,49);
    });
    // N70, 110cn LocalGuildPackets.Info native100 layout. The U32 after
    // tags/recruitment carries the creation time (GUILDBIRTH slot).
    internal static byte[] GuildInfo(GuildView view,int online=0)=>GuildPayload(w=>{
        var g=view.Group;
        byte grade=GuildGrade(view);
        GuildText(w,GuildSentinel?"S70NAME":g.Name,49);
        w.Write((byte)(grade==1?1:0));w.Write((byte)0);
        w.Write((ushort)(GuildSentinel?711:view.Members.Length));w.Write((byte)0);
        GuildText(w,GuildSentinel?"S70NOTICE":GuildTrim(g.Notice,255),255);
        var (cls0,level0)=GuildReform(g);
        // 95JP GuildPackets.Information semantics for the legacy slots
        // 110cn writes empty: level byte, mark, experience, master name
        // twice, online count U16, then the promotion/introduction.
        // Writing the introduction into the first master slot and 0
        // online left the sidebar on abcdefghi / online-000.
        string intro=g.Introduction.Length!=0?g.Introduction:
            g.Notice.Length!=0?g.Notice:"欢迎加入"+g.Name;
        w.Write(GuildSentinel?(byte)7:level0);w.Write((byte)0);w.Write((byte)0);
        w.Write(GuildSentinel?13:1); // guild mark; the 1.1 save has no mark, 1 is the native default slot value
        w.Write(GuildSentinel?710001:Math.Max(0,g.Xp)); // legacy experience slot (95JP), not funds
        GuildText(w,GuildSentinel?"S70M1":GuildTrim(view.Leader.Name,1023),1023);
        GuildText(w,GuildSentinel?"S70M2":GuildTrim(view.Leader.Name,16),16);
        w.Write((ushort)(GuildSentinel?712:Math.Clamp(online,0,ushort.MaxValue)));
        GuildText(w,GuildSentinel?"S70INTRO":GuildTrim(intro,255),255); // promotion
        string[] names=["","会长","副会长","高级会员","普通会员","新进会员"];
        for(int n=0;n<names.Length;n++)
        {
            w.Write(GuildPermissions((byte)n));
            var label=new byte[24];Encoding.GetEncoding(54936).GetBytes(names[n]).CopyTo(label,0);
            w.Write(label);
        }
        w.Write((byte)0); // purchased contents; none in the 1.1 save
        // Native100 fixed 28-byte block.
        w.Write(0);w.Write((byte)0);w.Write(0);w.Write((byte)0);
        w.Write(0);w.Write(0);w.Write(0);w.Write(0);w.Write((ushort)0);
        w.Write((byte)0);w.Write((byte)0);
        w.Write(g.Tags); // recruitment tags
        w.Write(g.JoinMode); // recruitment mode
        w.Write(GuildSentinel?2000000000:g.Created);
        var (cls,level)=GuildSentinel?((byte)3,(byte)7):(cls0,level0);
        w.Write((uint)cls);w.Write((uint)level);w.Write(GuildSentinel?710004000L:(long)Math.Max(0,g.Xp));
        w.Write(GuildSentinel?710005:0); // today's guild experience
        w.Write(GuildSentinel?710002:Math.Max(0,g.Funds));w.Write(GuildSentinel?710003:Math.Max(0,g.Crystals));w.Write((byte)0);
    });
    // N1819 guild hall snapshot: fixed 128 bytes, eight NPC rows
    // (id/level/upgrade-ends/contract-ends). Only the guardian stone
    // (first row) levels with the guild tier; the rest stay Lv1.
    internal static byte[] GuildHall(GuildGroup g)=>GuildPayload(w=>{
        for(uint i=0;i<8;i++)
        {
            w.Write(400001060u+i);
            w.Write(i==0?(uint)Math.Clamp(g.Tier,1,5):1u);
            w.Write(i==0?(uint)Math.Clamp(g.Promotion,0,int.MaxValue):0u);
            w.Write(0u);
        }
    });
    // ACK1498 joined-guild ranking: U8(1) + 116-byte struct. 95JP
    // GuildRankingPackets.Summary (probe-verified): dispatcher eats
    // the success byte, then current/official/previous rank sit at
    // struct offsets 4/12/20 (body 5/13/21), each followed by its
    // total factor float. Writing rank at body 1/5 left the left
    // panel ranking figures on the 000/999 placeholders.
    internal static byte[] GuildRanking(uint rank)=>GuildPayload(w=>{
        var body=new byte[117];body[0]=1;
        if(GuildSentinel)
        {
            foreach(var (at,value) in new[]{(5,741u),(13,742u),(21,743u)})
            {
                BitConverter.GetBytes(value).CopyTo(body,at);
                BitConverter.GetBytes((float)value).CopyTo(body,at+4);
            }
        }
        else foreach(int at in new[]{5,13,21})
            BitConverter.GetBytes(rank).CopyTo(body,at);
        w.Write(body);
    });
    // ACK1294 guild hongbao list, empty: 15 bytes.
    internal static byte[] GuildHongbaoEmpty()=>GuildPayload(w=>{
        w.Write((byte)1);w.Write((ushort)5);w.Write(0);w.Write(0);w.Write(0);
    });
    internal static byte[] GuildEmptyMembers()=>GuildPayload(w=>{
        w.Write((byte)1);w.Write(0);GuildText(w,"",30);
        w.Write((ushort)0);w.Write((ushort)0);w.Write(0);
    });
    // ACK67/ACK140 member list, 110cn LocalGuildPackets.Members layout:
    // level is the U16 after the memo, grade sits after the channel.
    internal static byte[] GuildMembers(GuildView v,Func<int,byte> channel,bool all)=>GuildPayload(w=>{
        w.Write((byte)1);w.Write(v.Group.Id);
        GuildText(w,GuildSentinel?"S140NAME":v.Group.Name,30);
        w.Write((ushort)v.Members.Length);w.Write((ushort)v.Members.Length);
        foreach(var (r,person) in v.Members)
        {
            w.Write(r.Id);GuildText(w,r.Name,30);GuildText(w,GuildTrim(person.Memo,20),20);
            w.Write((ushort)Math.Clamp(r.Level,0,65535));
            w.Write((byte)r.Job);w.Write(CharStore.GetGrowType(r));
            w.Write((byte)1);w.Write((byte)0);w.Write(channel(r.Id));
            w.Write((byte)1);w.Write((byte)0);
            w.Write((byte)(r.Id==v.Group.Leader?1:4));
            w.Write(Math.Max(0,person.Points));w.Write(r.Id);w.Write((byte)1);
            GuildText(w,"",30);
            w.Write((byte)1);w.Write((byte)1);w.Write((byte)0);w.Write((byte)0);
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
                    w.Write((byte)1);GuildText(w,r.Name,49);
                    w.Write((byte)(r.Id==v.Group.Leader?1:4));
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
            w.Write((ushort)(GuildSentinel?746:Math.Min(ushort.MaxValue,row.Members)));w.Write(1); // mark
            GuildText(w,GuildSentinel?"S1446NAME":g.Name,255);GuildText(w,GuildSentinel?"S1446LEAD":row.Leader,255);
            GuildText(w,GuildSentinel?"S1446INTRO":GuildTrim(g.Notice,255),255);
            w.Write(0);
            var (cls,level)=GuildReform(g);
            w.Write(cls);w.Write(level);
        }
        if(accountMembers!=null)
        {
            w.Write((byte)Math.Min(255,accountMembers.Count));
            foreach(var member in accountMembers.Take(255))
            {
                w.Write(member.Guild);w.Write((byte)1);GuildText(w,member.Character,255);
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
    // ACK348 application accepted / joined.
    internal static byte[] GuildApplied(GuildDirectoryRow row)=>GuildPayload(w=>{
        w.Write((byte)1);w.Write(row.Group.Id);
        GuildText(w,row.Group.Name,511);GuildText(w,row.Leader,511);
        w.Write(row.Members);w.Write((byte)0);
    });
}
