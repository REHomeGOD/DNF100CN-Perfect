#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class GameServer
{
    // Native100 chat (matched 110cn LocalChatPackets/LocalChatModule):
    // C17/C416 body = U8 kind + U16 target + U32 slot + DSTR text
    //   [+ DSTR targetName + U8 server for whisper kinds]
    //   [+ U8 linkCount + count*206B item links for C416].
    // Kinds: 1/38/42/43/68 whisper, 2/9 party, 3 normal, 5 channel,
    // 6 guild, 8/48/49 area variants, 11/12/61/62/77 megaphone (horn path).
    // Echoes: area/party/channel N12, guild/whisper N65, linked N356/N357.
    // Previously plain chat fell into the unknown-opcode default with no
    // reply, so the sender never saw their own message in any tab.
    private static readonly Regex ChatItemLabel=new(@"\x7f\x7f\[[^\p{Cc}]+\]\x7f",RegexOptions.CultureInvariant);

    private static bool ChatTextValid(string text,byte linkCount)
    {
        if(string.IsNullOrWhiteSpace(text)||text.Length>=256)return false;
        if(linkCount==0||!text.Contains('\u007f'))return !text.Any(char.IsControl);
        int labels=0;
        var visible=ChatItemLabel.Replace(text,match=>{labels++;return match.Value[3..^2];});
        return labels==linkCount&&!visible.Any(char.IsControl);
    }

    private static byte[] ChatAreaPacket(byte kind,ushort sender,string text,byte[]? links)
    {
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        w.Write(kind);w.Write(sender);w.Write((byte)1);
        if(links!=null)w.Write(links);
        NativeSocialText.Write(w,text,1024,allowDel:links!=null);
        NativeSocialText.Write(w,"",16);
        return ms.ToArray();
    }

    private static byte[] ChatNamedPacket(byte kind,byte result,string speaker,string text,byte[]? links,string? peer=null)
    {
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        w.Write(kind);w.Write(result);
        if(kind==6){w.Write((byte)0);w.Write((byte)0);}
        NativeSocialText.Write(w,speaker,30);
        w.Write((byte)1);
        if(links!=null)w.Write(links);
        if(result==0)
        {
            NativeSocialText.Write(w,text,1024,allowDel:links!=null);
            NativeSocialText.Write(w,"",16);
            if(kind==38&&links==null)NativeSocialText.Write(w,peer??speaker,30);
        }
        return ms.ToArray();
    }

    private async Task<bool> TryChatAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if(body.Length<11||!CurrentPlayer(s)||s.Selected is not {} row)return false;
        byte kind=body[0];
        if(kind is 11 or 12 or 61 or 62 or 77)return false; // megaphone horn path
        bool whisper=kind is 1 or 38 or 42 or 43 or 68;
        int at=7;
        if(!NativeSocialText.Read(body,ref at,1024,out string text,allowDel:op==416))return false;
        string targetName="";byte server=0;
        if(whisper)
        {
            if(!NativeSocialText.Read(body,ref at,124,out targetName)||at>=body.Length)return false;
            server=body[at++];
        }
        byte[]? links=null;byte linkCount=0;
        if(op==416)
        {
            if(at>=body.Length)return false;
            linkCount=body[at];
            if(linkCount==0||at+1+linkCount*206!=body.Length)return false;
            links=body[at..];
        }
        else if(at!=body.Length)return false;

        Task Ack(bool ok)=>SendAsync(stream,s,1,op,ok?new byte[]{1}:new byte[]{0,0,0},"chat-ack"+op);
        if(!ChatTextValid(text,linkCount))
        {
            await Ack(false);
            await ActivityTextAsync(stream,s,"聊天内容为空、过长或包含无效字符。");
            return true;
        }
        var peers=_online.Values.Distinct()
            .Where(v=>v.Stream!=null&&CurrentPlayer(v)&&v.Selected!=null&&v.Phase is "Town" or "Dungeon")
            .ToArray();
        bool Blocked(GameSession v)=>v!=s&&_store.BlocksSpeaker(v.Selected!,row);

        if(kind==73)
        {
            // Guild small-group chat (dof100service): N1910 fixed
            // 313B to online group members; linked variant N1911 is
            // not captured, so links are refused like the reference.
            var groupIds=_store.GuildSmallGroupChatMembers(row).ToHashSet();
            if(links!=null||groupIds.Count==0)
            {
                await Ack(false);
                await ActivityTextAsync(stream,s,"当前尚未加入公会小组，无法发送小组聊天。");
                return true;
            }
            var packet=Packets.GuildSmallGroupChat(row.Id,row.Name,text);
            await Ack(true);
            foreach(var v in peers.Where(v=>groupIds.Contains(v.Selected!.Id)&&!Blocked(v)))
                await SendToSessionAsync(v,0,1910,packet,"chat-small-group");
            return true;
        }
        if(kind==6)
        {
            var view=_store.GuildFor(row,DateTimeOffset.UtcNow);
            if(view==null)
            {
                await Ack(false);
                await ActivityTextAsync(stream,s,"当前角色尚未加入公会，无法发送公会聊天。");
                return true;
            }
            var memberIds=view.Members.Select(m=>m.Item1.Id).ToHashSet();
            var packet=ChatNamedPacket(6,0,row.Name,text,links);
            await Ack(true);
            foreach(var v in peers.Where(v=>memberIds.Contains(v.Selected!.Id)&&!Blocked(v)))
                await SendToSessionAsync(v,0,(ushort)(links==null?65:357),packet,"chat-guild");
            return true;
        }
        if(whisper)
        {
            bool conversation=kind is 38 or 42;
            var target=peers.FirstOrDefault(v=>string.Equals(v.Selected!.Name,targetName,StringComparison.OrdinalIgnoreCase));
            if(server is not (0 or 1))target=null;
            await Ack(true);
            if(target==null)
            {
                var failure=ChatNamedPacket(conversation?(byte)38:(byte)1,1,targetName,"",null,conversation?targetName:null);
                await SendAsync(stream,s,0,65,failure,"chat-whisper-offline");
                return true;
            }
            var outgoing=ChatNamedPacket(conversation?(byte)38:(byte)7,0,conversation?row.Name:target.Selected!.Name,text,links,conversation?target.Selected!.Name:null);
            await SendAsync(stream,s,0,(ushort)(links==null?65:357),outgoing,"chat-whisper-out");
            if(target!=s&&!Blocked(target))
            {
                var incoming=ChatNamedPacket(conversation?(byte)38:(byte)1,0,row.Name,text,links,conversation?row.Name:null);
                await SendToSessionAsync(target,0,(ushort)(links==null?65:357),incoming,"chat-whisper-in");
            }
            return true;
        }
        if(kind is not (2 or 3 or 5 or 8 or 9 or 48 or 49))
        {
            await Ack(false);
            await ActivityTextAsync(stream,s,"当前尚不支持此聊天频道。");
            return true;
        }
        var area=ChatAreaPacket(kind,(ushort)row.Id,text,links);
        await Ack(true);
        foreach(var v in peers)
        {
            if(Blocked(v))continue;
            bool inScope=kind switch
            {
                2 or 9 => v==s||SameActiveParty(s,v),
                5 or 48 or 49 => v.GamePort==s.GamePort,
                _ => v==s||SharesTown(s,v)||SameActiveParty(s,v),
            };
            if(inScope)await SendToSessionAsync(v,0,(ushort)(links==null?12:356),area,"chat-area"+kind);
        }
        return true;
    }
}
