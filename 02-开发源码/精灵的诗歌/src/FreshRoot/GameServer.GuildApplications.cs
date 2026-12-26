#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

// Ported from hackno0/dnf100-cn-mysql (100CN snapshot 32f1b58) guild
// applications/invitations, adapted to the local file store and the
// 110cn guild window sequence already in GameServer.Guild.cs.

public sealed partial class GameServer
{
    private async Task PublishGuildPendingAsync(GameSession session)
    {
        if(!CurrentPlayer(session)||session.Selected is not {} row)return;
        await SendToSessionAsync(session,0,308,GuildApplicationPackets.Pending(_store.PendingGuildApplication(row,DateTimeOffset.UtcNow)),"guild-pending308");
    }
    private async Task PublishGuildApplicationsAsync(int owner)
    {
        if(!_online.TryGetValue(owner,out var session)||!CurrentPlayer(session)||session.Selected is not {} row)return;
        if(_store.GuildApplications(row) is {} applications)
            await SendToSessionAsync(session,1,352,GuildApplicationPackets.Applications(applications),"guild-applications352");
    }
    private async Task RefreshGuildViewsAsync(int guild,GameSession? except=null)
    {
        foreach(var session in _online.Values.Where(CurrentPlayer).ToArray()) {
            if(session!=except&&session.Stream!=null&&_store.GuildFor(session.Selected,DateTimeOffset.UtcNow) is {} view&&view.Group.Id==guild)
                await GuildShowAsync(session.Stream,session,view);
        }
    }
    private (byte Group,byte Channel)? GuildPresence(int actor)
    {
        if(!_online.TryGetValue(actor,out var session)||!CurrentPlayer(session)||session.Phase is not ("Town" or "Dungeon"))return null;
        // ChannelGroupId, not ChannelOp1For bytes: N1 is protobuf
        // varint, so fixed offsets 7/9 read tag bytes, and the
        // member row carried a wrong channel (channel-follow and
        // the status column read this byte).
        var channel=ChannelGroupId(session);return(channel.Group,channel.Id);
    }
    private async Task<bool> TryGuildDirectoryAsync(Stream stream,GameSession sender,ushort opcode,byte[] body)
    {
        if(!GuildApplicationPackets.Command(opcode))return false;
        async Task Reply(byte[] packet)=>await SendAsync(stream,sender,1,opcode,packet,"guild-directory");
        if(!CurrentPlayer(sender)||sender.Selected is not {} row||sender.Phase!="Town") {
            await Reply(Packets.Fail(23));return true;
        }
        var now=DateTimeOffset.UtcNow;
        switch(opcode) {
            case 1445:
                if(GuildApplicationPackets.ReadSearch(body) is not {} filter)break;
                var search=_store.SearchGuilds(filter.Mode,filter.Name,filter.Tags,filter.Page,now);
                await Reply(GuildApplicationPackets.SearchReply(search.Total,filter.Page,search.Rows));return true;
            case 347:case 737:
                if(!GuildApplicationPackets.Name(body,out var name)||_store.FindGuild(name,now) is not {} directory)break;
                await Reply(opcode==737?GuildApplicationPackets.Details(directory,_store.GuildRank(directory.Group.Id)):GuildApplicationPackets.Check(directory));return true;
            case 348:
                if(!GuildApplicationPackets.Application(body,out var guildName,out var message))break;
                var applied=_store.SubmitGuildApplication(row,guildName,message,ChannelOp1For(sender)[7],now);
                if(!applied.Ok||applied.Guild==null) {
                    await Reply(Packets.Fail(23));await ActivityFeedbackAsync(stream,sender,applied.Message);return true;
                }
                await Reply(GuildApplicationPackets.Applied(applied.Guild));
                if(applied.Joined) {
                    await GuildLoginAsync(stream,sender);
                    await RefreshGuildViewsAsync(applied.Guild.Group.Id,sender);
                }else await PublishGuildPendingAsync(sender);
                await PublishGuildApplicationsAsync(applied.Guild.Group.Leader);return true;
            case 349:
                if(body.Length<4||!GuildApplicationPackets.Padding(body,4)||
                    !_store.CancelGuildApplication(row,BitConverter.ToInt32(body)))break;
                await Reply(Packets.Ack());await PublishGuildPendingAsync(sender);return true;
            case 352:
                if(body.Length!=0||_store.GuildApplications(row) is not {} applications)break;
                await Reply(GuildApplicationPackets.Applications(applications));return true;
            case 365:
                if(body.Length!=0)break;
                await PublishGuildPendingAsync(sender);return true;
            case 350:case 351:
                bool approve=opcode==350;int width=approve?5:8;
                if(body.Length<width||!GuildApplicationPackets.Padding(body,width))break;
                int actor=BitConverter.ToInt32(body);uint group=approve?body[4]:BitConverter.ToUInt32(body,4);
                if(actor is <=0 or >ushort.MaxValue||group>byte.MaxValue||group!=ChannelOp1For(sender)[7])break;
                var decision=_store.DecideGuildApplication(row,actor,(byte)group,approve,now);
                if(!decision.Ok) {
                    await Reply(approve?[..Packets.Fail(23),..body.AsSpan(0,width)]:Packets.Fail(23));
                    await ActivityFeedbackAsync(stream,sender,decision.Message);return true;
                }
                await Reply([1,..body.AsSpan(0,width)]);
                await PublishGuildApplicationsAsync(row.Id);
                if(_online.TryGetValue(actor,out var member)&&CurrentPlayer(member)&&member.Selected?.AccountId==decision.Target?.AccountId) {
                    if(approve&&member.Stream!=null)await GuildLoginAsync(member.Stream,member);
                    else await PublishGuildPendingAsync(member);
                }
                if(decision.Guild!=null)await RefreshGuildViewsAsync(decision.Guild.Group.Id,sender);
                return true;
        }
        await Reply(Packets.Fail(23));return true;
    }

    // Self-test: directory packet parsing/layout, lifetime contribution,
    // and old-save compatibility (guild book without the new fields).
    internal static string GuildSelfTest()
    {
        void Check(bool ok,string name){if(!ok)throw new InvalidOperationException("guild-selftest FAIL "+name);}
        byte[] Dstr(string value,int max=240)
        {
            using var ms=new MemoryStream();using var w=new BinaryWriter(ms);
            Check(NativeSocialText.Write(w,value,max),"dstr");return ms.ToArray();
        }
        Check(GuildApplicationPackets.Command(348)&&GuildApplicationPackets.Command(1445)&&!GuildApplicationPackets.Command(67),"commands");
        Check(GuildApplicationPackets.Padding([1,0,0],1)&&!GuildApplicationPackets.Padding([1,2],1),"padding");
        var search=GuildApplicationPackets.ReadSearch([2,3,0,0,0,1,0,0]);
        Check(search is {Mode:2,Tags:3,Page:1},"search-tags");
        Check(GuildApplicationPackets.ReadSearch([0,..Dstr("测试公会",49)]) is {Mode:0,Name:"测试公会"},"search-name");
        Check(GuildApplicationPackets.Application([..Dstr("测试公会",49),..Dstr("想加入",240)],out var guildName,out var message)
            &&guildName=="测试公会"&&message=="想加入","application-parse");
        var leader=new CharRow(7,"acc",0,"会长",100,0,"{}");
        var entry=new GuildDirectoryEntry(new GuildGroup(3,"测试公会",7,123,Tier:5,Introduction:"简介",JoinMode:0,Tags:5),leader,2);
        Check(GuildApplicationPackets.SearchReply(1,0,[entry])[0]==1,"search-reply");
        Check(GuildApplicationPackets.Details(entry)[0]==1,"details");
        Check(GuildApplicationPackets.Check(entry)[0]==1,"check");
        Check(GuildApplicationPackets.Applied(entry)[0]==1,"applied");
        Check(GuildApplicationPackets.Pending(null).SequenceEqual(new byte[]{0}),"pending-empty");
        Check(GuildApplicationPackets.Pending(entry)[0]==1,"pending");
        var applicant=new CharRow(8,"acc2",0,"申请人",100,0,"{}");
        Check(GuildApplicationPackets.Applications([(applicant,new GuildApplication(3,8,"acc2","留言",1,456))])[0]==1,"applications");
        var view=new GuildView(7,entry.Group,new GuildMember(Guild:3),leader,[(leader,new GuildMember(Guild:3))],0);
        Check(GuildApplicationPackets.Invitation(view,"会长").Length>20,"invitation");
        Check(GuildApplicationPackets.InvitationResult(true,"申请人")[0]==1,"invitation-result");
        // N70 capture layout (dof100service console-v4.2): class*10+
        // level, 0x32 after member count, master flag after notice,
        // empty homepage STR, master name, online, promotion; empty
        // benefits, channel key/current, tags/join, created tail.
        var info=Packets.GuildInfo(view,online:1,group:1,channel:10);
        int at=0;
        string ReadDstr(){int n=BitConverter.ToInt32(info,at);at+=4;
            string v=System.Text.Encoding.GetEncoding(54936).GetString(info,at,n);at+=n;return v;}
        Check(ReadDstr()=="测试公会","info-name");
        Check(info[at]==41&&info[at+1]==0,"info-class-level");at+=2;
        Check(BitConverter.ToUInt16(info,at)==1&&info[at+2]==0x32,"info-members");at+=3;
        ReadDstr();
        Check(info[at]==1&&info[at+1]==0&&info[at+2]==0,"info-master-flag");at+=3+4+4;
        Check(ReadDstr()==""&&ReadDstr()=="会长","info-homepage-master");
        Check(BitConverter.ToUInt16(info,at)==1,"info-online");at+=2;
        Check(ReadDstr()=="简介","info-promotion-intro");
        Check(BitConverter.ToUInt32(info,at)==0x1FFFFE
            &&BitConverter.ToUInt32(info,at+28)==0x1FFFFE,"info-grade-permissions");
        at+=6*28;
        Check(info[at]==0,"info-benefits-empty");at+=1;
        at+=4+1+4+1;
        Check(BitConverter.ToUInt32(info,at)==1&&BitConverter.ToUInt32(info,at+4)==10,"info-channel-key");at+=8;
        at+=4+4+2+1+1;
        Check(BitConverter.ToUInt32(info,at)==5&&info[at+4]==0,"info-tags-join");at+=5;
        Check(BitConverter.ToInt32(info,at)==123
            &&BitConverter.ToUInt32(info,at+4)==4
            &&BitConverter.ToUInt32(info,at+8)==1,"info-created-class-level");
        // N283 actor label + ACK126 grade change layouts.
        var actor=Packets.GuildActor(7,3,"测试公会");
        Check(BitConverter.ToUInt16(actor,0)==7&&BitConverter.ToUInt32(actor,2)==3,"actor283");
        var gradeChanged=Packets.GuildGradeChanged(1,"申请人",2);
        Check(gradeChanged[0]==1&&gradeChanged[1]==0&&gradeChanged[2]==1&&gradeChanged[^1]==2,"grade126");
        Check(Packets.MemberGrade(entry.Group,8,new GuildMember(Guild:3,Grade:2))==2
            &&Packets.MemberGrade(entry.Group,7,new GuildMember(Guild:3,Grade:4))==1,"member-grade");
        // ACK737 detail tail (dof): 0/created/capacity/0/0/region0.
        var detail=GuildApplicationPackets.Details(entry,rank:7);
        Check(BitConverter.ToUInt32(detail,detail.Length-18)==0
            &&BitConverter.ToUInt32(detail,detail.Length-14)==123
            &&BitConverter.ToUInt32(detail,detail.Length-10)==(uint)GuildCN.MemberLimit
            &&detail[^2]==0&&detail[^1]==0,"detail-tail");
        // ACK1498 ranking: scores are F32 in packet order
        // members/weekly/dungeon, then adventure/duel/contribution.
        var ranking=Packets.GuildRanking(3,new CharStore.GuildRankingData(
            1,[5,4,300,12,900,60],2,[4,3,200,10,800,50],3));
        Check(ranking.Length==117&&ranking[0]==1
            &&BitConverter.ToUInt32(ranking,1)==3
            &&BitConverter.ToUInt32(ranking,5)==1
            &&BitConverter.ToSingle(ranking,9)==1281f
            &&BitConverter.ToUInt32(ranking,13)==2
            &&BitConverter.ToSingle(ranking,17)==1067f
            &&BitConverter.ToUInt32(ranking,21)==3
            &&BitConverter.ToSingle(ranking,29)==5f
            &&BitConverter.ToSingle(ranking,33)==4f
            &&BitConverter.ToSingle(ranking,37)==12f
            &&BitConverter.ToSingle(ranking,77)==900f
            &&BitConverter.ToSingle(ranking,81)==60f
            &&BitConverter.ToSingle(ranking,93)==300f,"ranking-offsets");
        var rankSearch=Packets.GuildRankingSearch(1,[(3u,1u,1281u,"测试公会","会长",5,(byte)4)]);
        Check(rankSearch.Length==6+80&&rankSearch[0]==1
            &&BitConverter.ToUInt32(rankSearch,6)==3
            &&BitConverter.ToSingle(rankSearch,14)==1281f,"ranking-search");
        // Member row region/key = actor server group (dof100service
        // db26f2a8): parse one online row and check the binding bytes.
        var members=Packets.GuildMembers(view,_=>(byte)10,false,group:1);
        int mAt=1+4; int gn=BitConverter.ToInt32(members,mAt); mAt+=4+gn+2+2;
        mAt+=4; int nn=BitConverter.ToInt32(members,mAt); mAt+=4+nn;
        int mn=BitConverter.ToInt32(members,mAt); mAt+=4+mn+2;
        Check(members[mAt+2]==1&&members[mAt+3]==1&&members[mAt+4]==10
            &&members[mAt+5]==0&&members[mAt+6]==0,"member-row-region-key");
        mAt+=2+2+1+2+1+4+4;
        Check(members[mAt]==0,"member-row-online-listable");
        int en=BitConverter.ToInt32(members,mAt+1);
        Check(en==0&&members[mAt+5]==0&&members[mAt+6]==0,"member-row-region0");
        // Hongbao (dof100service console-v4.2): packet shapes and
        // activity 2378 (the tab gate) always published.
        var hbList=Packets.GuildHongbaoList(new CharStore.HongbaoListReply(30,5000,1,
            [new CharStore.HongbaoRow(7,490003266,"会长",4,false,1893456000)]));
        Check(hbList.Length==15+44&&hbList[0]==1
            &&BitConverter.ToUInt16(hbList,1)==30
            &&BitConverter.ToInt32(hbList,3)==5000
            &&BitConverter.ToInt32(hbList,11)==1
            &&BitConverter.ToInt32(hbList,15)==7
            &&hbList[15+38]==4&&hbList[15+39]==0,"hongbao-list1294");
        Check(Packets.GuildHongbaoHistory([("成员",123)]).Length==5+36
            &&Packets.GuildHongbaoGiven(0,490003266,7).Length==13
            &&Packets.GuildHongbaoTaken(0,123).Length==13
            &&Packets.GuildHongbaoCount(2,1).Length==8
            &&Packets.GuildHongbaoFail().SequenceEqual(new byte[]{0,34,0,0,0,0,0})
            &&CharStore.IsHongbaoItem(490003263)&&!CharStore.IsHongbaoItem(490003267),
            "hongbao-packets");
        Check(ActivityControl.VisibleEventIds(new ActivityControl.Snapshot(1,true,[]))
            .Contains((ushort)2378),"hongbao-2378-visible");
        var hbOld=JsonSerializer.Deserialize<GuildGroup>(
            "{\"Id\":3,\"Name\":\"测试公会\",\"Leader\":7,\"Created\":123}");
        Check(hbOld is {Hongbaos:null,NextHongbaoId:1},"hongbao-old-save");
        var rolled=GuildCN.Roll(new GuildMember(Points:300,Monthly:500),DateTimeOffset.UtcNow);
        Check(rolled.Total>=500,"total-floor");
        Check(GuildCN.Earn(rolled,50).Total==rolled.Total+50,"total-earn");
        var old=JsonSerializer.Deserialize<GuildBook>("{\"Serial\":1,\"Groups\":{},\"People\":{}}");
        Check(old!=null&&old.Applications==null&&old.Copy().Applications!.Count==0,"old-book");
        var oldGroup=JsonSerializer.Deserialize<GuildGroup>(
            "{\"Id\":3,\"Name\":\"测试公会\",\"Leader\":7,\"Created\":123,\"Tier\":5}");
        Check(oldGroup is {Tier:5,Introduction:"",JoinMode:0,Tags:0},"old-group");
        // 新角色自動入會：無公會時建滿級會、首角為會長。
        var auto1=CharStore.AutoJoinDefaultGuild(null,[],11,1700000000);
        var autoGroup=auto1.Groups.Values.Single();
        Check(autoGroup is {Name:"阿拉德公会",Leader:11,Tier:5,Funds:10000000,Crystals:25000}
            &&GuildCN.Level(autoGroup)==50&&auto1.People[11].Guild==autoGroup.Id,"autojoin-create-max");
        // 清檔保留公會、會長已刪：下一位新角色接任，滿級保留。
        var wiped=new GuildBook(autoGroup.Id,new(){[autoGroup.Id]=autoGroup},[],[]);
        var auto2=CharStore.AutoJoinDefaultGuild(wiped,[],12,1700000100);
        Check(auto2.Groups[autoGroup.Id].Leader==12&&GuildCN.Level(auto2.Groups[autoGroup.Id])==50
            &&auto2.People[12].Guild==autoGroup.Id,"autojoin-leader-succeed");
        // 會長存在：新角色只加成員，會長不變；第二位同樣入會。
        var auto3=CharStore.AutoJoinDefaultGuild(auto2,[12],13,1700000200);
        Check(auto3.Groups[autoGroup.Id].Leader==12&&auto3.People[13].Guild==autoGroup.Id
            &&auto3.Groups.Count==1,"autojoin-member");
        // Hall facilities: saved levels/contracts project into N1819
        // rows, upgrade tiers follow the dof cost/gate table, old
        // saves without facility fields default to Lv1.
        var hallGroup=entry.Group with {Funds=10000000,Crystals=5000,
            FacilityLevels=[5,3,1,1,2,1,1,1],FacilityContracts=[0,0,0,0,1893456000,0,0,0]};
        var hall=Packets.GuildHall(hallGroup);
        Check(hall.Length==128
            &&BitConverter.ToUInt32(hall,0)==400001060&&BitConverter.ToUInt32(hall,4)==5
            &&BitConverter.ToUInt32(hall,16)==400001061&&BitConverter.ToUInt32(hall,20)==3
            &&BitConverter.ToUInt32(hall,64)==400001064&&BitConverter.ToUInt32(hall,68)==2
            &&BitConverter.ToUInt32(hall,76)==1893456000,"hall1819-rows");
        Check(Packets.GuildHall(entry.Group).Length==128
            &&BitConverter.ToUInt32(Packets.GuildHall(entry.Group),20)==1,"hall1819-default-lv1");
        var hallRow=Packets.GuildHallRow(hallGroup,1);
        Check(hallRow.Length==16&&BitConverter.ToUInt32(hallRow,0)==400001061
            &&BitConverter.ToUInt32(hallRow,4)==3,"hall1818-row");
        var hallAck=Packets.GuildHallAction(1,0);
        Check(hallAck.Length==9&&hallAck[0]==1&&BitConverter.ToUInt32(hallAck,1)==1
            &&BitConverter.ToUInt32(hallAck,5)==0,"hall1762-ack");
        Check(GuildCN.HallUpgrade(400001061,1) is {RequiredClass:1,RequiredLevel:1,Funds:100000,Crystals:1}
            &&GuildCN.HallUpgrade(400001061,4) is {Funds:500000,Crystals:50}
            &&GuildCN.HallUpgrade(400001061,5)==null
            &&GuildCN.HallUpgrade(400001064,3) is {RequiredClass:4,RequiredLevel:2,Funds:500000}
            &&GuildCN.HallUpgrade(400001064,4)==null
            &&GuildCN.HallUpgrade(123,1)==null,"hall-upgrade-tiers");
        // Small groups (dof100service console-v4.2): packet lengths
        // and departed cleanup (leader disbands, member leaves).
        var groupRow=new CharStore.GuildSmallGroupRow(1,true,"夜班","晚上见","会长",7);
        Check(Packets.GuildSmallGroupResult(1,0).Length==9
            &&Packets.GuildSmallGroupInfo(groupRow).Length==96
            &&Packets.GuildSmallGroupInfo(null).Length==96
            &&Packets.GuildSmallGroupNotice(1,groupRow).Length==136
            &&Packets.GuildSmallGroupMember(1,8,7,"申请人").Length==45
            &&Packets.GuildSmallGroupList([groupRow]).Length==1320
            &&Packets.GuildSmallGroupMembers([(1,7),(1,8)]).Length==12004
            &&Packets.GuildSmallGroupChat(7,"会长","集合").Length==313,"small-group-packets");
        var grouped=entry.Group with {SmallGroups=[
            new GuildSmallGroup(1,"夜班","","",7,[7,8]),
            new GuildSmallGroup(2,"白班","","",8,[8,9])],NextSmallGroupId=3};
        var departed=CharStore.SmallGroupDeparted(grouped,8);
        Check(departed.SmallGroups!.Length==1
            &&departed.SmallGroups[0].Members.SequenceEqual(new[]{7}),"small-group-departed");
        var oldSmall=JsonSerializer.Deserialize<GuildGroup>(
            "{\"Id\":3,\"Name\":\"测试公会\",\"Leader\":7,\"Created\":123}");
        Check(oldSmall is {SmallGroups:null,NextSmallGroupId:1},"small-group-old-save");
        // Create button permission: master full mask, every grade
        // carries bit14 so any member can create (private server).
        Check(Packets.GuildPermissions(1)==0x1FFFFE
            &&Packets.GuildPermissions(0)==0x1FFFFE
            &&(Packets.GuildPermissions(2)&(1U<<14))!=0
            &&(Packets.GuildPermissions(3)&(1U<<14))!=0
            &&(Packets.GuildPermissions(4)&(1U<<14))!=0,"small-group-create-permission");
        // Mode0 tail: +25 guild ID, +29 own small-group ID (0 = none);
        // the guild-name slot at 560.. is untouched here.
        var scene=new byte[637];scene[160]=14;scene[560]=0x5A;
        WriteSceneGuildIds(scene,3,0);
        bool sceneNone=BitConverter.ToUInt32(scene,536)==3&&BitConverter.ToUInt32(scene,540)==0;
        WriteSceneGuildIds(scene,3,2);
        Check(sceneNone&&BitConverter.ToUInt32(scene,536)==3&&BitConverter.ToUInt32(scene,540)==2
            &&scene[560]==0x5A,"small-group-mode0-ids");
        Check(!GuildSmallGroupSecret(1,0x00,"")&&!GuildSmallGroupSecret(1,0x09,"")
            &&GuildSmallGroupSecret(1,0x01,"")&&GuildSmallGroupSecret(1,0x09,"pw")
            &&GuildSmallGroupSecret(6,0x09,"")&&!GuildSmallGroupSecret(6,0x00,""),"small-group-privacy-byte");
        Check(GuildCN.HallContractOption(1,1) is {Days:7,Funds:21000}
            &&GuildCN.HallContractOption(4,2) is {Days:15,Funds:225000}
            &&GuildCN.HallContractOption(1,3)==null,"hall-contract-options");
        return "guild-selftest PASS";
    }
}
