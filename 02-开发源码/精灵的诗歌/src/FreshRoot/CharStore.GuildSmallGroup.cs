#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// Guild small groups, ported from dof100service console-v4.2
// (LocalGuildSmallGroup + LocalGuildModule.SmallGroup): C1774 actions
// 1 create, 2 disband, 3 appoint leader, 4 rename, 5 describe,
// 6 protect, 7 join, 8 leave, 9 invite, 10 kick, 11 list; C1775 info.
// Private-server convenience: any guild member may create and lead
// a group (client create button unlocked via permission bit14 in
// Packets.GuildPermissions); at most 10 groups per guild. Error codes are the ACK1774 client prompt branch:
// 1 rejected, 3 words, 4 already joined, 6 full, 7 password.
public sealed partial class CharStore
{
    internal sealed record GuildSmallGroupRow(int Id,bool Private,string Name,string Text,string LeaderName,int Leader);
    internal sealed record GuildSmallGroupReply(uint Error,int GuildId,
        GuildSmallGroupRow[] Rows,(int Group,int Character)[] Members,
        GuildSmallGroupRow? Changed=null,string TargetName="");

    private static GuildSmallGroupRow[] SmallGroupRows(FileDb file,GuildGroup g)=>
        (g.SmallGroups??[]).Select(x=>new GuildSmallGroupRow(x.Id,x.Password.Length!=0,x.Name,x.Text,
            file.Characters.FirstOrDefault(c=>c.Id==x.Leader)?.Name??"",x.Leader)).ToArray();
    private static (int,int)[] SmallGroupMembers(GuildGroup g)=>
        (g.SmallGroups??[]).SelectMany(x=>x.Members.Select(m=>(x.Id,m))).ToArray();

    internal (GuildSmallGroupRow[] Rows,(int,int)[] Members) GuildSmallGroupsFor(int guildId)
    {
        lock(_gate)
        {
            if(_file.Guilds is not {} b||!b.Groups.TryGetValue(guildId,out var g))return ([],[]);
            return (SmallGroupRows(_file,g),SmallGroupMembers(g));
        }
    }
    internal GuildSmallGroupRow? GuildSmallGroupInfo(CharRow row,int groupId)
    {
        lock(_gate)
        {
            if(_file.Guilds is not {} b)return null;
            int guildId=b.People.GetValueOrDefault(row.Id)?.Guild??0;
            if(guildId<=0||!b.Groups.TryGetValue(guildId,out var g))return null;
            return SmallGroupRows(_file,g).FirstOrDefault(r=>r.Id==groupId);
        }
    }
    // Own small-group ID for the Mode0 tail (+29); 0 when not grouped.
    internal int GuildSmallGroupIdOf(CharRow row)
    {
        lock(_gate)
        {
            if(_file.Guilds is not {} b)return 0;
            int guildId=b.People.GetValueOrDefault(row.Id)?.Guild??0;
            if(guildId<=0||!b.Groups.TryGetValue(guildId,out var g))return 0;
            return (g.SmallGroups??[]).FirstOrDefault(x=>x.Members.Contains(row.Id))?.Id??0;
        }
    }

    // Small-group chat (kind 73) recipients: the sender's group members.
    internal int[] GuildSmallGroupChatMembers(CharRow row)
    {
        lock(_gate)
        {
            if(_file.Guilds is not {} b)return [];
            int guildId=b.People.GetValueOrDefault(row.Id)?.Guild??0;
            if(guildId<=0||!b.Groups.TryGetValue(guildId,out var g))return [];
            return (g.SmallGroups??[]).FirstOrDefault(x=>x.Members.Contains(row.Id))?.Members??[];
        }
    }

    // Member left/expelled or lost manage grade: leave the group,
    // disbanding it when they led it (dof Departed/Released).
    internal static GuildGroup SmallGroupDeparted(GuildGroup g,int character)
    {
        if(g.SmallGroups is not {Length:>0} groups)return g;
        var kept=groups.Where(x=>x.Leader!=character)
            .Select(x=>x.Members.Contains(character)
                ?x with {Members=x.Members.Where(m=>m!=character).ToArray()}:x).ToArray();
        return kept.Length==groups.Length&&kept.SequenceEqual(groups)?g:g with {SmallGroups=kept};
    }

    internal GuildSmallGroupReply GuildSmallGroupDo(CharRow expected,uint action,int id,bool secret,
        string name,string text,string password,int target)
    {
        lock(_gate)
        {
            GuildSmallGroupReply No(uint error,int guildId=0,GuildGroup? g=null)=>new(error,guildId,
                g==null?[]:SmallGroupRows(_file,g),g==null?[]:SmallGroupMembers(g));
            int who=expected.Id;
            int index=_file.Characters.FindIndex(c=>c.Id==who&&c.AccountId==expected.AccountId);
            if(index<0||_file.Guilds is not {} current)return No(1);
            int guildId=current.People.GetValueOrDefault(who)?.Guild??0;
            if(guildId<=0||!current.Groups.TryGetValue(guildId,out var stored))
                return No(1);
            var b=current.Copy();
            var g=stored;
            var groups=(g.SmallGroups??[]).ToList();
            var people=b.People.Where(p=>p.Value.Guild==guildId).Select(p=>p.Key).ToHashSet();
            GuildSmallGroup? Of(int character)=>groups.FirstOrDefault(x=>x.Members.Contains(character));
            GuildSmallGroup? Managed(int groupId)=>groups.FirstOrDefault(x=>
                x.Id==groupId&&(x.Leader==who||g.Leader==who));
            bool ValidName(string value)=>value.Length>0&&!value.Any(char.IsWhiteSpace)&&ValidText(value);
            bool ValidText(string value)=>!value.Any(char.IsControl)&&!value.Contains('\uFFFD');
            bool ValidPassword(string value)=>value.Length is >=1 and <=4&&value.All(char.IsAsciiLetterOrDigit);

            if(action==11)return No(0,guildId,g);

            uint error=0;
            GuildSmallGroup? changed=null;
            string targetName="";
            switch(action)
            {
                case 1: // create
                    if(groups.Count>=10)error=1;
                    else if(Of(who)!=null)error=4;
                    else if(!ValidName(name)||!ValidText(text))error=3;
                    else if(secret&&!ValidPassword(password))error=7;
                    else
                    {
                        changed=new(Math.Max(1,g.NextSmallGroupId),name,text,secret?password:"",who,[who]);
                        groups.Add(changed);
                        g=g with {NextSmallGroupId=changed.Id+1};
                    }
                    break;
                case 2: // disband
                    if(Managed(id) is not {} disband)error=1;
                    else {changed=disband;groups.Remove(disband);}
                    break;
                case 3: // appoint leader (any member may lead)
                    if(Managed(id) is not {} appoint||!appoint.Members.Contains(target))error=1;
                    else changed=Replace(appoint with {Leader=target});
                    break;
                case 4: // rename
                    if(Managed(id) is not {} rename)error=1;
                    else if(!ValidName(name))error=3;
                    else changed=Replace(rename with {Name=name});
                    break;
                case 5: // describe
                    if(Managed(id) is not {} describe)error=1;
                    else if(!ValidText(text))error=3;
                    else changed=Replace(describe with {Text=text});
                    break;
                case 6: // protect
                    if(Managed(id) is not {} protect)error=1;
                    else if(secret&&!ValidPassword(password))error=7;
                    else changed=Replace(protect with {Password=secret?password:""});
                    break;
                case 7: // join
                    if(groups.FirstOrDefault(x=>x.Id==id) is not {} join)error=1;
                    else if(join.Password.Length!=0&&join.Password!=password)error=7;
                    else error=Enter(join,who,out changed);
                    break;
                case 8: // leave; a lone leader leaving disbands the group,
                        // otherwise the leader must appoint or disband first
                        // (dof100service ac8a6ef).
                    if(Of(who) is not {} leave||leave.Id!=id)error=1;
                    else if(leave.Leader==who)
                    {
                        if(leave.Members.Length==1){changed=leave;groups.Remove(leave);}
                        else error=1;
                    }
                    else changed=Replace(leave with {Members=leave.Members.Where(m=>m!=who).ToArray()});
                    break;
                case 9: // invite
                    if(Managed(id) is not {} invite||!people.Contains(target))error=1;
                    else
                    {
                        error=Enter(invite,target,out changed);
                        targetName=_file.Characters.FirstOrDefault(c=>c.Id==target)?.Name??"";
                    }
                    break;
                case 10: // kick
                    if(Managed(id) is not {} kick||kick.Leader==target||!kick.Members.Contains(target))error=1;
                    else
                    {
                        changed=Replace(kick with {Members=kick.Members.Where(m=>m!=target).ToArray()});
                        targetName=_file.Characters.FirstOrDefault(c=>c.Id==target)?.Name??"";
                    }
                    break;
                default:error=1;break;
            }
            GuildSmallGroup Replace(GuildSmallGroup next)
            {
                groups[groups.FindIndex(x=>x.Id==next.Id)]=next;
                return next;
            }
            uint Enter(GuildSmallGroup group,int character,out GuildSmallGroup? result)
            {
                result=null;
                if(Of(character)!=null)return 4;
                if(group.Members.Length>=GuildCN.MemberLimit)return 6;
                result=Replace(group with {Members=[..group.Members,character]});
                return 0;
            }
            if(error!=0)return No(error,guildId,g);
            g=g with {SmallGroups=groups.ToArray()};
            b.Groups[guildId]=g;
            var next=_file.StageRoster();
            next.Guilds=b;
            SaveFile(next);
            var rows=SmallGroupRows(_file,g);
            return new(0,guildId,rows,SmallGroupMembers(g),
                changed==null?null:rows.FirstOrDefault(r=>r.Id==changed.Id)
                    ??new GuildSmallGroupRow(changed.Id,changed.Password.Length!=0,changed.Name,changed.Text,
                        _file.Characters.FirstOrDefault(c=>c.Id==changed.Leader)?.Name??"",changed.Leader),
                targetName);
        }
    }
}
