#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Player trade (dof100service Docs/Protocols/Trade.md, same 100
    // client): C10 kind1 invite (no ACK10 on success), C11 kind1
    // answer, C19 list4 offer moves, C24 ready/confirm/cancel,
    // N7/N8/N15/N16/N17/N18/N642 window packets. Offers are virtual
    // registrations; items stay in the bag until CharStore.TradeSwap
    // settles both sides atomically, so cancel/disconnect is safe.
    //
    // Guild right-click trade must not require the same screen: the
    // client greys the trade entry and silently drops the invite
    // popup while the other actor is missing from its local user
    // table, so opening the menu / inviting first registers the other
    // actor with a Mode0 projection. Server-side eligibility is
    // same channel + both in town (any area), not same scene.
    private sealed class TradeSide
    {
        internal required GameSession Session;
        internal Dictionary<ushort,CharStore.TradeLine> Offer=new();
        internal long Gold;
        internal bool Ready;
        internal bool Confirmed;
    }
    private sealed class TradeState
    {
        internal required TradeSide A;
        internal required TradeSide B;
        internal TradeSide Other(TradeSide side)=>ReferenceEquals(side,A)?B:A;
        internal TradeSide? SideOf(GameSession s)=>
            ReferenceEquals(A.Session,s)?A:ReferenceEquals(B.Session,s)?B:null;
    }
    private readonly object _tradeGate=new();
    private readonly Dictionary<int,TradeState> _trades=new();
    private readonly Dictionary<(int Inviter,int Target),(uint Cookie,long At)> _tradeInvites=new();

    private bool InTrade(GameSession s)
    {
        if(s.Selected==null)return false;
        lock(_tradeGate)return _trades.ContainsKey(s.Selected.Id);
    }

    private async Task RegisterActorForMenuAsync(GameSession viewer,GameSession target)
    {
        if(SharesTown(viewer,target))return;
        try{await SendToSessionAsync(viewer,0,2,UserInfo637For(target,2),"trade-actor-register");}
        catch(Exception e) when(e is IOException or SocketException or ObjectDisposedException){}
    }

    // C10 kind1, 11B: U16 target, U8 1, U32 cookie, U32 reserved.
    private async Task HandleTradeInviteAsync(Stream stream,GameSession s,byte[] body)
    {
        async Task Fail(ushort error)
        {
            var fail=new List<byte>{0};
            Wire.PutU16(fail,error);fail.Add(1);
            await SendAsync(stream,s,1,10,fail.ToArray(),"trade-invite-fail10");
        }
        if(s.Selected==null||body.Length<11){await Fail(0x13);return;}
        int targetId=BitConverter.ToUInt16(body,0);
        uint cookie=BitConverter.ToUInt32(body,3);
        if(targetId==s.Selected.Id||s.Phase!="Town"){await Fail(0x13);return;}
        if(!_online.TryGetValue(targetId,out var target)||target.Selected==null)
        {await Fail(3);return;}
        if(target.GamePort!=s.GamePort||target.Phase!="Town"||
            _store.BlocksSpeaker(target.Selected,s.Selected)||
            _store.BlocksSpeaker(s.Selected,target.Selected))
        {await Fail(0x13);return;}
        bool busy;
        lock(_tradeGate)
        {
            busy=_trades.ContainsKey(s.Selected.Id)||_trades.ContainsKey(targetId);
            if(!busy)_tradeInvites[(s.Selected.Id,targetId)]=(cookie,Environment.TickCount64);
        }
        if(busy){await Fail(0x12);return;}
        await RegisterActorForMenuAsync(target,s);
        var invite=new List<byte>();
        Wire.PutU16(invite,(ushort)s.Selected.Id);invite.Add(1);
        Wire.PutU32(invite,cookie);
        Wire.PutU32(invite,(uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        await SendToSessionAsync(target,0,7,invite.ToArray(),"trade-invite7");
        _log.Write($"trade invite from={s.Selected.Id} to={targetId}");
    }

    // C11 kind1: U16 inviter, U8 1, U32 cookie; reject adds U16 code.
    private async Task<bool> HandleTradeReplyAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length<7||body[2]!=1)return false;
        if(s.Selected==null)return true;
        int inviterId=BitConverter.ToUInt16(body,0);
        uint cookie=BitConverter.ToUInt32(body,3);
        bool reject=body.Length>=9;
        (uint Cookie,long At) invite;
        lock(_tradeGate)
        {
            if(!_tradeInvites.Remove((inviterId,s.Selected.Id),out invite))return true;
        }
        if(!_online.TryGetValue(inviterId,out var inviter)||inviter.Selected==null)return true;
        if(reject||invite.Cookie!=cookie||Environment.TickCount64-invite.At>120_000||
            s.Phase!="Town"||inviter.Phase!="Town")
        {
            var fail=new List<byte>{0};
            Wire.PutU16(fail,0x85);fail.Add(1);
            await SendToSessionAsync(inviter,1,11,fail.ToArray(),"trade-reject11");
            return true;
        }
        lock(_tradeGate)
        {
            if(_trades.ContainsKey(inviterId)||_trades.ContainsKey(s.Selected.Id))
                return true;
            var state=new TradeState{A=new(){Session=inviter},B=new(){Session=s}};
            _trades[inviterId]=state;_trades[s.Selected.Id]=state;
        }
        var notice=new List<byte>();
        Wire.PutU16(notice,(ushort)s.Selected.Id);notice.Add(1);
        Wire.PutU32(notice,cookie);notice.Add(1);
        Wire.PutU32(notice,(uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        await SendToSessionAsync(inviter,0,8,notice.ToArray(),"trade-accept8");
        var ack=new List<byte>{1};
        Wire.PutU16(ack,(ushort)inviterId);ack.Add(1);ack.Add(1);
        await SendAsync(stream,s,1,11,ack.ToArray(),"trade-accept11");
        _log.Write($"trade open a={inviterId} b={s.Selected.Id}");
        return true;
    }

    private static byte[] TradeRowPacket(ushort tradeSlot,long item,long count)
    {
        var row=new byte[157];
        BitConverter.GetBytes(tradeSlot).CopyTo(row,0);
        BitConverter.GetBytes(item<0?uint.MaxValue:(uint)item).CopyTo(row,2);
        BitConverter.GetBytes((uint)Math.Clamp(count,0,uint.MaxValue)).CopyTo(row,6);
        return row;
    }

    // C19 with list4 on either side. Returns true when handled.
    private async Task<bool> HandleTradeMoveAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length<13||s.Selected==null)return false;
        byte srcList=body[0];ushort srcSlot=BitConverter.ToUInt16(body,1);
        uint count=BitConverter.ToUInt32(body,7);
        byte dstList=body[11];ushort dstSlot=BitConverter.ToUInt16(body,12);
        if(srcList!=4&&dstList!=4)
        {
            if(InTrade(s))
            {
                await SendAsync(stream,s,1,19,
                    Packets.MoveItemspaceFail(4,srcList,dstList,0),"trade-bag-locked19");
                return true;
            }
            return false;
        }
        TradeState? state;TradeSide? side;
        lock(_tradeGate){_trades.TryGetValue(s.Selected.Id,out state);side=state?.SideOf(s);}
        async Task Fail()
        {
            await SendAsync(stream,s,1,19,
                Packets.MoveItemspaceFail(4,srcList,dstList,0),"trade-move-fail19");
        }
        if(state==null||side==null||s.Phase!="Town"){await Fail();return true;}
        var other=state.Other(side);
        ushort tradeSlot;long item;long amount;
        lock(_tradeGate)
        {
            if(srcList==0&&dstList==4&&srcSlot==0)
            {
                // Gold offer: total amount in the count field.
                if(count>CharStore.GetGold(s.Selected)){tradeSlot=0;item=-2;amount=0;}
                else{side.Gold=count;tradeSlot=0;item=0;amount=count;}
            }
            else if(srcList==0&&dstList==4)
            {
                var held=CharStore.GetInventory(s.Selected).FirstOrDefault(i=>i.Slot==srcSlot);
                var line=new CharStore.TradeLine(srcSlot,held.ItemId,
                    count==0?held.Count:count);
                if(held.ItemId<=0||side.Offer.Values.Any(o=>o.Slot==srcSlot)||
                    side.Offer.Count>=24||!CharStore.TradeEligible(s.Selected,line,out _))
                {tradeSlot=0;item=-2;amount=0;}
                else
                {
                    tradeSlot=3;
                    while(side.Offer.ContainsKey(tradeSlot))tradeSlot++;
                    side.Offer[tradeSlot]=line;item=line.Item;amount=line.Count;
                }
            }
            else if(srcList==4&&dstList==0&&srcSlot==0)
            {side.Gold=0;tradeSlot=0;item=0;amount=0;}
            else if(srcList==4&&dstList==0&&side.Offer.Remove(srcSlot,out var removed))
            {tradeSlot=srcSlot;item=-1;amount=removed.Count;}
            else{tradeSlot=0;item=-2;amount=0;}
            if(item!=-2)
            {
                side.Ready=side.Confirmed=false;
                other.Ready=other.Confirmed=false;
            }
        }
        if(item==-2){await Fail();return true;}
        await SendAsync(stream,s,1,19,
            Packets.MoveItemspaceAck(srcList,srcSlot,(uint)amount,dstList,
                dstList==4?tradeSlot:dstSlot),"trade-move19");
        await SendToSessionAsync(other.Session,0,15,
            TradeRowPacket(tradeSlot,item==-1?-1:item,amount),"trade-offer15");
        await BroadcastTradeStateAsync(state,0);
        return true;
    }

    private async Task BroadcastTradeStateAsync(TradeState state,byte value)
    {
        foreach(var side in new[]{state.A,state.B})
        {
            var body=new List<byte>();
            Wire.PutU16(body,(ushort)side.Session.Selected!.Id);body.Add(value);
            await SendToSessionAsync(state.A.Session,0,17,body.ToArray(),"trade-state17");
            await SendToSessionAsync(state.B.Session,0,17,body.ToArray(),"trade-state17");
        }
    }

    private async Task CloseTradeAsync(TradeState state,bool settled)
    {
        lock(_tradeGate)
        {
            _trades.Remove(state.A.Session.Selected!.Id);
            _trades.Remove(state.B.Session.Selected!.Id);
        }
        foreach(var side in new[]{state.A,state.B})
        {
            var session=side.Session;
            if(session.Selected==null)continue;
            try
            {
                await SendToSessionAsync(session,0,(ushort)(settled?18:16),
                    new byte[]{0,0},"trade-close");
                await SendToSessionAsync(session,0,13,
                    Packets.ItemMain13((uint)CharStore.GetGold(session.Selected),
                        CharStore.GetInventory(session.Selected),
                        (ushort)CharStore.GetExpansionExtraSlots(session.Selected)),
                    "trade-bag13");
            }
            catch(Exception e) when(e is IOException or SocketException or ObjectDisposedException){}
        }
    }

    private void CancelTradeOnDisconnect(GameSession s)
    {
        if(s.Selected==null)return;
        TradeState? state;
        lock(_tradeGate)
        {
            _trades.TryGetValue(s.Selected.Id,out state);
            foreach(var key in _tradeInvites.Keys
                .Where(k=>k.Inviter==s.Selected.Id||k.Target==s.Selected.Id).ToArray())
                _tradeInvites.Remove(key);
        }
        if(state!=null)_=CloseTradeAsync(state,false);
    }

    // C24: U8 state (5 ready, 1/3 confirm, 2 cancel, 0/4 unlock).
    private async Task HandleTradeStateAsync(Stream stream,GameSession s,byte[] body)
    {
        async Task Fail(ushort error)
        {
            var fail=new List<byte>{0};Wire.PutU16(fail,error);
            await SendAsync(stream,s,1,24,fail.ToArray(),"trade-state-fail24");
        }
        if(body.Length<1||s.Selected==null){await Fail(1);return;}
        byte value=body[0];
        TradeState? state;TradeSide? side;
        lock(_tradeGate){_trades.TryGetValue(s.Selected.Id,out state);side=state?.SideOf(s);}
        if(state==null||side==null){await Fail(0x11);return;}
        var other=state.Other(side);
        if(value==2)
        {
            await SendAsync(stream,s,1,24,new byte[]{1},"trade-cancel24");
            await CloseTradeAsync(state,false);
            return;
        }
        bool bothReady=false,bothConfirmed=false;
        lock(_tradeGate)
        {
            switch(value)
            {
                case 5:side.Ready=true;break;
                case 1:case 3:
                    if(!side.Ready||!other.Ready){value=0xFF;break;}
                    side.Confirmed=true;break;
                case 0:case 4:
                    side.Ready=side.Confirmed=false;
                    other.Ready=other.Confirmed=false;break;
                default:value=0xFF;break;
            }
            bothReady=state.A.Ready&&state.B.Ready;
            bothConfirmed=state.A.Confirmed&&state.B.Confirmed;
        }
        if(value==0xFF){await Fail(7);return;}
        await SendAsync(stream,s,1,24,new byte[]{1},"trade-state24");
        await BroadcastTradeStateAsync(state,value is 1 or 3?(byte)1:value);
        if(bothReady&&value==5)
        {
            await SendToSessionAsync(state.A.Session,0,642,[],"trade-reveal642");
            await SendToSessionAsync(state.B.Session,0,642,[],"trade-reveal642");
        }
        if(!bothConfirmed)return;
        var a=state.A;var b=state.B;
        var (rowA,rowB,error)=_store.TradeSwap(
            a.Session.Selected!,a.Offer.Values.ToArray(),a.Gold,
            b.Session.Selected!,b.Offer.Values.ToArray(),b.Gold);
        if(rowA==null||rowB==null)
        {
            _log.Write($"trade settle failed: {error}");
            await CloseTradeAsync(state,false);
            return;
        }
        ApplyTicketRow(a.Session,rowA);
        ApplyTicketRow(b.Session,rowB);
        _log.Write($"trade settled a={rowA.Id} b={rowB.Id}");
        await CloseTradeAsync(state,true);
    }

    internal static string TradeSelfTest()
    {
        var checks=new List<(string Name,bool Ok)>();
        void Check(string name,bool ok)=>checks.Add((name,ok));
        var row=TradeRowPacket(3,10020,1);
        Check("row157",row.Length==157&&BitConverter.ToUInt16(row,0)==3&&
            BitConverter.ToUInt32(row,2)==10020);
        var clear=TradeRowPacket(3,-1,0);
        Check("clear-row",BitConverter.ToUInt32(clear,2)==uint.MaxValue);
        Check("tradable-sealed",AccountCargoPolicy.Tradable(10020,false));
        Check("tradable-unsealed-rejected",!AccountCargoPolicy.Tradable(10020,true));
        Check("tradable-account-bound-rejected",!AccountCargoPolicy.Tradable(490026346,false));
        int failed=checks.Count(c=>!c.Ok);
        return $"trade-selftest {(failed==0?"PASS":"FAIL")} "+
            string.Join(" ",checks.Select(c=>$"{c.Name}={(c.Ok?1:0)}"));
    }
}
