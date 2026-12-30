using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer
{
    private sealed record Invitation(GameSession From,GameSession To,DateTime Expires,bool Application,uint PartyId);
    private readonly Dictionary<(int,int),Invitation> _invitations=new();
    private byte[] PartyRealtimePacket(uint partyId){var members=_parties.Members(partyId);var rows=new List<(uint,byte,byte)>();for(int i=0;i<members.Count;i++){byte stamina=100;if(_online.TryGetValue((int)members[i].Item2,out var ms)&&ms.Selected!=null)stamina=TownStamina(RestLeft(ms));rows.Add((members[i].Item2,stamina,(byte)i));}return Packets.PartyRealtime(rows);}
    // 95JP PartyProjection: every membership change refreshes 153 realtime -> 11 endpoints -> 9 roster -> 26 host.
    // We previously sent only N9 on kick/transfer/leave/disconnect, leaving the UDP host binding on the old leader.
    private async Task RefreshPartyRosterAsync(List<(string,uint)> members,string what){var sessions=members.Select(m=>_online.TryGetValue((int)m.Item2,out var s)&&s.PartyId!=0?s:null).Where(s=>s!=null).Cast<GameSession>().ToList();if(sessions.Count==0)return;bool inDungeon=sessions.Any(s=>s.Phase=="Dungeon");if(!inDungeon){var packet=PartyRealtimePacket(sessions[0].PartyId);foreach(var s in sessions)await SendToSessionAsync(s,0,153,packet,what+"-realtime153");await RefreshPartyEndpointsAsync(sessions[0],includeHosts:false);}foreach(var s in sessions)await SendToSessionAsync(s,0,9,NativePartyInfo(s),what+"9");foreach(var s in sessions){s.LastUdpHostSlot=byte.MaxValue;await SendPartyHostAsync(s,members);}}
    private readonly SemaphoreSlim _partyGate=new(1,1);
    private bool CurrentPlayer(GameSession s)=>s.Authed&&s.Selected!=null&&s.Account==s.Selected.AccountId&&_online.TryGetValue(s.Selected.Id,out var live)&&live==s;
    // 110cn party eligibility: same channel + both town-ready. Same town/area
    // is only for scene visibility and the kind15 nearby menu, not invites.
    private static bool PartyEligible(GameSession a,GameSession b)
        =>a.GamePort==b.GamePort&&a.Phase=="Town"&&b.Phase=="Town";
    // C10 context varies in native requests (captured 12, 13 and 18).
    // Context/fatigue are presentation data; membership is authorized from live sessions.
    // 110cn LocalPartyPeerPackets.ReadInvite: 13B, target U16/kind0/peer U32/raw7 U16/raw9 U32.
    // raw fields are presentation data, never authority; do not reject on them.
    public static bool IsPartyInvitePayload(byte[] body) => body.Length == 13 && body[2] == 0;
    private async Task HandlePartyInviteAsync(GameSession from,byte[] body)
    {
        Task Deny()=>RefusePlayerMenuAsync(from.Stream,from,body);
        await _partyGate.WaitAsync();try{
        if(!IsPartyInvitePayload(body)||!CurrentPlayer(from)||!_online.TryGetValue(BitConverter.ToUInt16(body,0),out var to)||
            !CurrentPlayer(to)||from==to||from.Account==to.Account||!PartyEligible(from,to)){await Deny();return;}
        if(from.PartyId!=0&&from.PartyId==to.PartyId){await SendAsync(from.Stream,from,1,10,Packets.Ack(),"party-invite-same-party10");return;}
        if(_store.BlocksSpeaker(from.Selected,to.Selected)||_store.BlocksSpeaker(to.Selected,from.Selected)){await Deny();return;}
        bool application=from.PartyId==0&&to.PartyId!=0;
        if(application)
        {
            var head=_parties.Members(to.PartyId).FirstOrDefault();
            if(!_online.TryGetValue((int)head.Item2,out var leader)||!CurrentPlayer(leader)||
               leader.PartyId!=to.PartyId||!PartyEligible(from,leader)){await Deny();return;}
            to=leader;
        }
        else if(to.PartyId!=0){await Deny();return;}
        if(BladeSongRestricted(from)||BladeSongRestricted(to))
        {
            await Deny();
            await ActivityFeedbackAsync(from.Stream,from,"当前活动角色尚未解除组队限制。");
            return;
        }
        var owner=application?to:from;
        if(owner.PartyId!=0&&(owner.SpecialRunPartyId==owner.PartyId||
            _parties.Members(owner.PartyId).FirstOrDefault().Item2!=(uint)owner.Selected.Id||
            _parties.Members(owner.PartyId).Count>=_parties.Capacity(owner.PartyId))){await Deny();return;}
        foreach(var id in _invitations.Where(x=>x.Value.Expires<=DateTime.UtcNow).Select(x=>x.Key).ToArray())_invitations.Remove(id);
        // 95JP keys invitations by (inviter,invitee): several inviters may pend on one target,
        // and re-inviting the same peer is idempotent instead of re-sending N7.
        if(_invitations.TryGetValue((from.Selected.Id,to.Selected.Id),out var old)&&old.Expires>DateTime.UtcNow)
        {await SendAsync(from.Stream,from,1,10,Packets.Ack(),"party-invite-duplicate10");return;}
        _invitations[(from.Selected.Id,to.Selected.Id)]=new(from,to,DateTime.UtcNow.AddSeconds(60),application,owner.PartyId);
        if(!to.KnownTownActors.ContainsKey(from.Selected.Id))await SendTownPeerInfoAsync(to,from);
        // 110cn N7 Invite (17B): inviter U16/kind0/peer U32/U16(0)/condition U16/U16(0)/partyId U32.
        var packet=new List<byte>();Wire.PutU16(packet,(ushort)from.Selected.Id);packet.Add(0);Wire.PutU32(packet,BitConverter.ToUInt32(body,3));Wire.PutU16(packet,0);Wire.PutU16(packet,0);Wire.PutU16(packet,0);Wire.PutU32(packet,owner.PartyId);
        _log.Write($"DIAG party-request from={from.Selected.Id} to={to.Selected.Id} application={application} party={owner.PartyId} context={BitConverter.ToUInt32(body,3)}");
        await SendToSessionAsync(to,0,7,packet.ToArray(),$"party-invite7 from={from.Selected.Id}");
        await SendAsync(from.Stream,from,1,10,Packets.Ack(),"party-invite-sent10");
        }finally{_partyGate.Release();}
    }
    private async Task HandlePartyReplyAsync(Stream stream,GameSession to,byte[] body)
    {
        if(body.Length>=3 && body[2]==10){await HandleRaidReplyAsync(stream,to,body);return;}
        byte kind=body.Length>=3 ? body[2] : (byte)0;
        Task Deny()=>SendAsync(stream,to,1,11,[..Packets.Fail(21),kind],"party-expired11");
        await _partyGate.WaitAsync();try{
        if(kind!=0||!IsPartyAnswerPayload(body)||
            !CurrentPlayer(to)||!_invitations.TryGetValue((BitConverter.ToUInt16(body,0),to.Selected.Id),out var invite)||invite.To!=to){await Deny();return;}
        _invitations.Remove((BitConverter.ToUInt16(body,0),to.Selected.Id));
        var from=invite.From;
        if(invite.Expires<=DateTime.UtcNow||!CurrentPlayer(from)||!PartyEligible(from,to)){await Deny();return;}
        // 110cn ReadAnswer: 7B value0/1 = accept (1 is auto-accept);
        // 9B value0 + U16(0x85) = decline. The U32 is not a boolean.
        uint choice=InvitationDecision(body);
        if(IsPartyDeclinePayload(body))
        {
            await SendAsync(stream,to,1,11,Packets.Ack(body[0],body[1],0),"party-declined11");
            var response=new List<byte>();
            Wire.PutU16(response,(ushort)to.Selected.Id);response.Add(0);Wire.PutU32(response,choice);
            await SendToSessionAsync(from,0,8,response.ToArray(),"party-declined8");
            return;
        }
        if(_store.BlocksSpeaker(from.Selected,to.Selected)||_store.BlocksSpeaker(to.Selected,from.Selected)){await Deny();return;}
        if(BladeSongRestricted(from)||BladeSongRestricted(to))
        {
            await Deny();
            await ActivityFeedbackAsync(stream,to,"当前活动角色尚未解除组队限制。");
            return;
        }
        var leader=invite.Application?to:from;var applicant=invite.Application?from:to;
        if(applicant.PartyId!=0||leader.PartyId!=invite.PartyId||leader.Account==applicant.Account||
            leader.PartyId!=0&&(leader.SpecialRunPartyId==leader.PartyId||
            _parties.Members(leader.PartyId).FirstOrDefault().Item2!=(uint)leader.Selected.Id||
            _parties.Members(leader.PartyId).Count>=_parties.Capacity(leader.PartyId))){await Deny();return;}
        #if CN100_SHORTCUTS
        await DismissCompanionGroupAsync(leader);
        await DismissCompanionGroupAsync(applicant);
#endif
        var formed=_parties.Join(leader.PartyId,leader.Account,(uint)leader.Selected.Id);leader.PartyId=formed.PartyId;var joined=_parties.Join(leader.PartyId,applicant.Account,(uint)applicant.Selected.Id);applicant.PartyId=joined.PartyId;applicant.SpecialPartyMode=leader.SpecialPartyMode;
        var ack=new List<byte>{1};Wire.PutU16(ack,(ushort)from.Selected.Id);ack.Add(0);await SendAsync(stream,to,1,11,ack.ToArray(),"party-accept11");
        // Membership changes may introduce a character from another area.
        // Cache only new member identities before N9; do not reset known peers.
        foreach(var member in joined.Members)if(_online.TryGetValue((int)member.Item2,out var viewer))
            foreach(var peerMember in joined.Members)if(peerMember.Item2!=member.Item2&&_online.TryGetValue((int)peerMember.Item2,out var peer)&&!viewer.KnownTownActors.ContainsKey(peer.Selected.Id))
                await SendTownPeerInfoAsync(viewer,peer);
        // N11 installs actor+44. Native43432FC copies that value into the
        // connection at N9 initialization; a later N11 cannot repair its cached
        // zero destination. Prime endpoints before membership starts networking.
        foreach(var key in _invitations.Where(x=>x.Value.From==applicant||x.Value.To==applicant).Select(x=>x.Key).ToArray())_invitations.Remove(key);
        await RefreshPartyRosterAsync(joined.Members,"party-members");
        await SyncRecruitingRaidPartyAsync(leader);
        }finally{_partyGate.Release();}
    }
    // Canonical C11 is 7B accept / 9B decline; clients may append zero
    // padding (encryption block tail). Accept a zero tail up to 64B total,
    // reject any non-zero tail byte. Raid replies (kind 10) never reach here.
    private static bool ZeroTail(byte[] body,int from)
        => body.Length<=64&&body.AsSpan(from).IndexOfAnyExcept((byte)0)<0;
    public static bool IsPartyDeclinePayload(byte[] body)
        => body.Length>=9&&BitConverter.ToUInt32(body,3)==0&&
           BitConverter.ToUInt16(body,7)==0x85&&ZeroTail(body,9);
    public static bool IsPartyAnswerPayload(byte[] body)
    {
        if(body.Length<7)return false;
        if(IsPartyDeclinePayload(body))return true;
        return BitConverter.ToUInt32(body,3)<=1&&ZeroTail(body,7);
    }
    private static uint InvitationDecision(byte[] body)
        => body.Length>=9 ? BitConverter.ToUInt16(body,7) : 0u; // 團本回覆也用這裡，非零一律算拒絕

    // C14 kick / C121 transfer-leader: exactly one stable party slot byte (110cn).
    private async Task HandlePartyKickAsync(Stream stream,GameSession s,byte[] body)
    {
        await _partyGate.WaitAsync();try{
        var members=s.PartyId==0?new List<(string,uint)>():_parties.Members(s.PartyId);
        bool valid=body.Length==1&&CurrentPlayer(s)&&s.Phase=="Town"&&members.Count>1&&
            members[0].Item2==(uint)s.Selected.Id&&body[0]>0&&body[0]<members.Count&&
            s.SpecialRunPartyId!=s.PartyId;
        if(!valid){await SendAsync(stream,s,1,14,Packets.Fail(20),"party-kick-rejected14");return;}
        var kicked=members[body[0]];
        var remaining=_parties.Leave(s.PartyId,kicked.Item1);
        await SendAsync(stream,s,1,14,Packets.Ack(),"party-kick14");
        if(_online.TryGetValue((int)kicked.Item2,out var target)&&target.PartyId==s.PartyId)
        {
            uint old=target.PartyId;target.PartyId=0;
            // N10 kick notice [slot,0] must precede the N9 roster removal:
            // the client resolves the old party slot for the kick dialog
            // before N9 deletes the roster (0307C240: slot, reason 0 = kicked).
            await SendToSessionAsync(target,0,10,new byte[]{body[0],0},"party-kicked10");
            await SendToSessionAsync(target,0,9,NativePartyRemoval(target,old),"party-kicked9");
        }
        await RefreshPartyRosterAsync(remaining,"party-after-kick");
        _log.Write($"DIAG party-kick leader={s.Selected.Id} kicked={kicked.Item2} party={s.PartyId}");
        }finally{_partyGate.Release();}
    }
    private async Task HandlePartyTransferLeaderAsync(Stream stream,GameSession s,byte[] body)
    {
        await _partyGate.WaitAsync();try{
        var members=s.PartyId==0?new List<(string,uint)>():_parties.Members(s.PartyId);
        bool valid=body.Length==1&&CurrentPlayer(s)&&s.Phase=="Town"&&members.Count>1&&
            members[0].Item2==(uint)s.Selected.Id&&body[0]>0&&body[0]<members.Count&&
            s.SpecialRunPartyId!=s.PartyId;
        if(!valid)return; // 110cn: transfer has no ACK body
        var reordered=_parties.MakeLeader(s.PartyId,body[0]);
        await RefreshPartyRosterAsync(reordered,"party-leader");
        _log.Write($"DIAG party-transfer-leader from={s.Selected.Id} slot={body[0]} party={s.PartyId}");
        }finally{_partyGate.Release();}
    }
    public static string PartySelfTest()
    {
        bool invite=IsPartyInvitePayload(new byte[]{5,0,0,9,0,0,0,1,0,7,0,0,0});
        bool accept0=IsPartyAnswerPayload(new byte[]{5,0,0,0,0,0,0});
        bool accept1=IsPartyAnswerPayload(new byte[]{5,0,0,1,0,0,0});
        bool decline=IsPartyAnswerPayload(new byte[]{5,0,0,0,0,0,0,0x85,0});
        bool badDecline=!IsPartyAnswerPayload(new byte[]{5,0,0,1,0,0,0,0x85,0});
        bool padAccept=IsPartyAnswerPayload(new byte[]{5,0,0,1,0,0,0,0,0,0,0,0,0,0,0,0});
        bool padDecline=IsPartyAnswerPayload(new byte[]{5,0,0,0,0,0,0,0x85,0,0,0,0,0,0,0})
            &&IsPartyDeclinePayload(new byte[]{5,0,0,0,0,0,0,0x85,0,0,0});
        bool badPad=!IsPartyAnswerPayload(new byte[]{5,0,0,1,0,0,0,0,0,1})
            &&!IsPartyAnswerPayload(new byte[]{5,0,0,0,0,0,0,0x85,0,0,1});
        bool padLeave=IsPartyLeavePayload(new byte[]{0,0,0,0,0,0,0,0,0,0,0,0})
            &&!IsPartyLeavePayload(new byte[]{0,0,0,0,0,1})&&!IsPartyLeavePayload(new byte[]{0,0,0});
        bool choices=InvitationDecision(new byte[]{5,0,0,1,0,0,0,0,0,0})==0&&InvitationDecision(new byte[]{5,0,10,1,0,0,0,2,0})==2;
        var hub=new PartyHub();
        var a=hub.Join(0,"a",11);var b=hub.Join(a.PartyId,"b",22);var c=hub.Join(a.PartyId,"c",33);
        var reordered=hub.MakeLeader(a.PartyId,2);
        bool leader=reordered.Count==3&&reordered[0].Item2==33;
        var remaining=hub.Leave(a.PartyId,"b");
        bool kick=remaining.Count==2&&remaining.All(m=>m.Item2!=22);
        var realtime=Packets.PartyRealtime(new[]{(11u,(byte)80,(byte)0),(33u,(byte)55,(byte)1)});
        bool rt=realtime.Length==13&&realtime[0]==2&&BitConverter.ToUInt16(realtime,1)==11&&realtime[3]==80&&realtime[5]==0&&BitConverter.ToUInt16(realtime,7)==33&&realtime[9]==55&&realtime[11]==1;
        bool ok=invite&&accept0&&accept1&&decline&&badDecline&&padAccept&&padDecline&&badPad&&padLeave&&choices&&leader&&kick&&rt;
        return $"party-selftest {(ok?"PASS":"FAIL")} invite={invite} accept0={accept0} accept1={accept1} decline={decline} padAccept={padAccept} padDecline={padDecline} badPad={badPad} padLeave={padLeave} leader={leader} kick={kick} realtime={rt}";
    }

    private async Task HandlePartyCreateAsync(Stream stream,GameSession s,byte[] body)
    {
        // DIAG blade-song-party: 限制中的活动角色不能建队（含特殊频道建队路径）。
        if(BladeSongRestricted(s)){_log.Write($"DIAG blade-song-party-rejected create char={s.Selected.Id}");await SendAsync(stream,s,1,12,Packets.Fail(20),"blade-song-party-create-rejected");return;}
        if(await HandleOculusCreateAsync(stream,s,body))return;
        // Native preset ordinary party; never reinterpret an untrusted U32 as a join permission.
        await _partyGate.WaitAsync();try{
        // 110cn LocalPartyCreatePackets: kind/style, style0 carries DSTR title,
        // then capacity U8 + 12B tail (dungeon/difficulty/.../options).
        int capOffset=2;bool valid=CurrentPlayer(s)&&s.Phase=="Town"&&body.Length>=15&&body[0]<=1&&body[1]<=7;
        if(valid&&body[1]==0){uint titleLen=body.Length>=6?BitConverter.ToUInt32(body,2):uint.MaxValue;valid=titleLen<=63&&body.Length==6+titleLen+13;capOffset=6+(int)titleLen;}
        else if(valid)valid=body.Length==15;
        byte capacity=valid?body[capOffset]:(byte)0;
        if(!valid||capacity is <1 or >4||body[capOffset+12]>7){await SendAsync(stream,s,1,12,Packets.Fail(20),"party-create-rejected");return;}
        if(s.PartyId!=0&&_parties.Members(s.PartyId).FirstOrDefault().Item2!=(uint)s.Selected.Id)
        {await SendAsync(stream,s,1,12,Packets.Fail(20),"party-create-rejected");return;}
        // 95JP SetInformation guards: capacity never below the live roster, and
        // settings do not change while a member is out of town.
        if(s.PartyId!=0){var roster=_parties.Members(s.PartyId);
            if(capacity<roster.Count||roster.Any(m=>_online.TryGetValue((int)m.Item2,out var ms)&&ms.Phase!="Town"))
            {await SendAsync(stream,s,1,12,Packets.Fail(20),"party-settings-rejected");return;}}
        if(s.PartyId==0){
#if CN100_SHORTCUTS
        await DismissCompanionGroupAsync(s);
#endif
        s.PartyId=_parties.Join(0,s.Account,(uint)s.Selected.Id).PartyId;}
        _parties.SetCapacity(s.PartyId,capacity);_log.Write($"DIAG party-capacity char={s.Selected?.Id} party={s.PartyId} capacity={capacity}");
        await SendAsync(stream,s,1,12,new byte[]{1},"party-created12");await SendAsync(stream,s,0,9,NativePartyInfo(s),"party-created9");
        }finally{_partyGate.Release();}
    }
    // Canonical C13 is 4B; accept a zero-padded tail (<=64B total).
    public static bool IsPartyLeavePayload(byte[] body)
        => body.Length>=4&&body.Length<=64&&body.AsSpan(4).IndexOfAnyExcept((byte)0)<0;
    private async Task HandlePartyLeaveAsync(Stream stream,GameSession s,byte[] body)
    {
        if(!IsPartyLeavePayload(body)||!CurrentPlayer(s))
        {
            await SendAsync(stream,s,1,13,Packets.Fail(20),"party-leave-rejected13");
            return;
        }
        // C13 always removes the authenticated sender only; never use its raw word as a target UID.
        _log.Write($"DIAG party-self-leave char={s.Selected.Id} raw={BitConverter.ToUInt32(body,0)} party={s.PartyId}");
        await _partyGate.WaitAsync();
        try
        {
            uint oldParty=s.PartyId;
            // 02A649E6 先退团，02A64A61 紧接着退队。前一步若已清队，不能再发编号 0 的移除通知。
            if (oldParty==0)
            {
                await SendAsync(stream,s,1,13,Packets.Ack(),"party-already-left13");
                return;
            }
            // 若退团被拒，第二个命令不能拆掉结算仍需的攻坚小队。
            if (s.SpecialRunKind is 8 or 9 or 10 or 12 ||
                IsModernRaidChannel(s) && s.Anton?.State==AntonState.Fighting)
            {
                await SendAsync(stream,s,1,13,Packets.Fail(20),"raid-still-active13");
                return;
            }
            var remaining=_parties.Leave(oldParty,s.Account);
            s.PartyId=0;
            await SendAsync(stream,s,1,13,Packets.Ack(),"party-leave13");
            await SendAsync(stream,s,0,9,NativePartyRemoval(s,oldParty),"party-removed9");
            await RefreshPartyRosterAsync(remaining,"party-remaining");
            var anchor=remaining.Select(m=>_online.TryGetValue((int)m.Item2,out var a)?a:null).FirstOrDefault(a=>a!=null);
            await PartyDoorMemberGoneLockedAsync(s,anchor);
        }
        finally{_partyGate.Release();}
    }
    private async Task ClearPartyOnDisconnectAsync(GameSession s)
    {
        await _partyGate.WaitAsync();try{SaveWeeklyRetry(s);foreach(var key in _invitations.Where(x=>x.Value.From==s||x.Value.To==s).Select(x=>x.Key).ToArray())_invitations.Remove(key);
        // 95JP Detach compares session identity: if this account already relogged and
        // rejoined, the roster entry is the new session's, not this dead one's.
        if(s.Selected!=null&&_online.TryGetValue(s.Selected.Id,out var live)&&live!=s&&live.PartyId!=0){s.PartyId=0;return;}
        var left=_parties.Leave(s.PartyId,s.Account??"");s.PartyId=0;await RefreshPartyRosterAsync(left,"party-disconnect");var anchor=left.Select(m=>_online.TryGetValue((int)m.Item2,out var a)?a:null).FirstOrDefault(a=>a!=null);await PartyDoorMemberGoneLockedAsync(s,anchor);}finally{_partyGate.Release();}
    }
    private static byte[] NativePartyHeader(byte[] channel, ushort rosterId, ushort partyId, byte action)
    {
        var header = new byte[11];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(header, 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), rosterId);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), partyId);
        header[6] = channel[7];
        header[7] = channel[9];
        header[9] = action;
        return header;
    }
    private byte[] NativePartyRemoval(GameSession s,uint partyId)
    {var channel=ChannelGroupId(s);var b=new List<byte>();Wire.PutU16(b,1);Wire.PutU16(b,9999);Wire.PutU16(b,(ushort)partyId);b.Add(channel.Group);b.Add(channel.Id);b.Add(0);b.Add(3);Wire.PutU16(b,0);return b.ToArray();}
    private byte[] NativePartyInfo(GameSession s, bool refresh = false)
    {
#if CN100_SHORTCUTS
        if (ActiveCompanionRoster(s) is {} group)
            return CompanionSoloView(s) ? NativePartyRemoval(s,0)
                : CompanionNativeInfo(s,group,refresh || s.Phase=="DungeonSelect");
#endif
        if(s.PartyId==0)return NativePartyRemoval(s,0);
        return ComposePartyInfo(s,s.PartyId,_parties.Members(s.PartyId),
            (byte)Math.Clamp(_parties.Capacity(s.PartyId),1,4),SpecialPartyKind(s),refresh,false);
    }
    private byte[] ComposePartyInfo(GameSession s,uint partyId,List<(string,uint)> members,
        byte capacity,byte kind,bool refresh,bool local)
    {
        var channel=ChannelGroupId(s);var b=new List<byte>();Wire.PutU16(b,1);Wire.PutU16(b,(ushort)partyId);Wire.PutU16(b,(ushort)partyId);b.Add(channel.Group);b.Add(channel.Id);b.Add(0);b.Add(refresh?(byte)1:(byte)0);b.Add(0);
        // Black Purgatory (kind 11) start dialog (DNF.exe 0x0087A43D) hard-requires
        // currentMembers >= party+0x5C (wire[14]). Keep wire[14]=capacity in area 1
        // so leaders can recruit up to 4 members, and shrink wire[14] to members.Count
        // in area 2 (歌兰蒂斯 start room) when the actual roster is ready.
        byte clientMax=(kind==11&&s.Town==85&&s.Area==2&&s.SpecialPartyMode==0&&members.Count is >=1 and <=4)?(byte)members.Count:capacity;
        byte minimum=(byte)(kind is not (0 or 5 or 6 or 7 or 11) && s.SpecialPartyMode is not (2 or 5 or 6)
            ? Math.Min(2,(int)capacity) : 1);
        // Same-channel native3068570: detail0/titleStyle1, no title string.
        b.Add(0);b.Add(1);b.Add(minimum);b.Add(clientMax);Wire.PutU32(b,0);b.Add(0);Wire.PutU16(b,0);b.Add(0);b.Add(0);Wire.PutU16(b,0);b.AddRange(new byte[4]);Wire.PutU32(b,0);b.AddRange(new byte[5]);
        int rosterStart=-1;
        if(!refresh){
            b.Add((byte)members.Count);int slot=0;
            foreach(var m in members){b.Add((byte)slot++);Wire.PutU16(b,(ushort)m.Item2);b.AddRange(new byte[6]);Wire.PutU32(b,0);}
            // Current-client roster tail (11B): 0, minimum,
            // leaderSlot=0, Z(5), kind@+8, mode@+9..10. The old tail (U32(0)+0) sat where S100 puts
            // U32(count)+fatigue rows, so the client read no fatigue and no Fiend War counts.
            rosterStart=b.Count;
            b.Add(0);b.Add(minimum);b.AddRange(new byte[9]);
        }
        // Fatigue rows: U32(count) then U16(used)+U16(max) per member (used = limit - remaining).
        // ContentKind: 5 = Fiend War (U32 daily + U32 weekly per member), 14 = Exile (U16/U16/U32/U32).
        var now=DateTimeOffset.UtcNow;
        var statuses=new List<(ushort Used,ushort Max,int Daily,int Weekly)>();
        foreach(var m in members){
            CharRow row=null;
            if(!local && _online.TryGetValue((int)m.Item2,out var ms)&&ms.Selected!=null)row=ms.Selected;
            else if(!local) row=_store.FindCharacter((int)m.Item2);
            int limit=156,remaining=156,daily=0,weekly=0;
            if(row!=null){
                limit=Math.Clamp(CharStore.GetFatigueLimit(row),1,ushort.MaxValue);
                remaining=Math.Clamp(CharStore.GetFatigue(row),0,limit);
                var c=CharStore.GetDungeonCounts(row,now);
                if(kind==5){daily=c.FiendDaily;weekly=c.FiendWeekly;}
                else if(kind==7 && !GmPanelRates.UnlimitedEntries){daily=c.ExileDaily;weekly=c.ExileWeekly;}
            }
            statuses.Add(((ushort)(limit-remaining),(ushort)limit,daily,weekly));
        }
        Wire.PutU32(b,(uint)members.Count);
        foreach(var st in statuses){Wire.PutU16(b,st.Used);Wire.PutU16(b,st.Max);}
        byte contentKind=kind==5?(byte)5:kind==7?(byte)14:(byte)0;
        b.Add(contentKind);
        if(kind==5){
            Wire.PutU32(b,(uint)members.Count);
            foreach(var st in statuses){Wire.PutU16(b,st.Used);Wire.PutU16(b,st.Max);Wire.PutU32(b,(uint)Math.Max(0,st.Daily));Wire.PutU32(b,(uint)Math.Max(0,st.Weekly));}
        }else if(kind==7){
            Wire.PutU32(b,(uint)members.Count);
            foreach(var st in statuses){Wire.PutU16(b,st.Used);Wire.PutU16(b,st.Max);Wire.PutU32(b,(uint)Math.Max(0,st.Daily));Wire.PutU32(b,(uint)Math.Max(0,st.Weekly));}
        }
        var packet=b.ToArray();
        // Client 0x03A8C3E0 checks word [party+0x92] in {5=Evildom, 6=Oculus, 7=Exile, 8=BlackCrow}.
        // FreshRoot uses internal SpecialPartyKind=11 for BlackCrow, so map 11 -> 8 on the wire.
        byte wireKind=kind==11?(byte)8:kind;
        if(wireKind!=0){packet[23]=wireKind;BitConverter.GetBytes(s.SpecialPartyMode).CopyTo(packet,24);if(rosterStart>=0){packet[rosterStart+8]=wireKind;BitConverter.GetBytes(s.SpecialPartyMode).CopyTo(packet,rosterStart+9);}}
        _log.Write($"DIAG party-op9 char={s.Selected?.Id} party={s.PartyId} refresh={(refresh?1:0)} capacity={capacity} clientMaxMembers={packet[14]} minMembers={minimum} members={members.Count} kind={kind} wireKind={wireKind} contentKind={contentKind}");
        return packet;
    }
}
