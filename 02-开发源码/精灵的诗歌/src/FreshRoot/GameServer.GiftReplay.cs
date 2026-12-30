#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class GameServer
{
    private const string GiftReplayMessage="本次开盒请求已经处理。";

    // C160/C510 are inbound client frames. The sanctuary town-chat box path
    // synthesizes its request server-side (chatCommand=true), so it has no
    // inbound sequence to match and is deliberately outside the receipt scope.
    private static bool GiftReplay(GameSession s,int owner,ushort opcode,byte[] body,bool chatCommand) =>
        !chatCommand && GoodsReplay(s,owner,opcode,body);

    private static void RememberGift(GameSession s,int owner,ushort opcode,byte[] body,bool chatCommand)
    {
        if(!chatCommand) GoodsReplay(s,owner,opcode,body,true);
    }

    internal static string GiftReplaySelfTest()
    {
        var checks=new List<(string Name,bool Ok)>();
        void Check(string name,bool ok)=>checks.Add((name,ok));
        var inbound=new GameSession{GoodsSequence=0x160,GoodsFrame=20};
        var body160=new byte[]{9,0,1,0};
        Check("chat-query-does-not-hit-or-record",!GiftReplay(inbound,101,160,body160,true) &&
            inbound.GoodsReceipts.Count==0);
        RememberGift(inbound,101,160,body160,true);
        Check("chat-success-does-not-record",inbound.GoodsReceipts.Count==0);
        Check("query-does-not-record",!GiftReplay(inbound,101,160,body160,false) &&
            inbound.GoodsReceipts.Count==0);
        RememberGift(inbound,101,160,body160,false);
        Check("inbound-success-records",inbound.GoodsReceipts.Count==1);
        inbound.GoodsFrame++;
        Check("same-inbound-frame-is-replay",GiftReplay(inbound,101,160,body160,false));
        Check("chat-never-consults-or-mutates-receipt",
            !GiftReplay(inbound,101,160,body160,true) && inbound.GoodsReceipts.Count==1);
        RememberGift(inbound,101,160,body160,true);
        Check("chat-after-receipt-still-does-not-record",inbound.GoodsReceipts.Count==1);
        Check("different-slot-is-new",!GiftReplay(inbound,101,160,new byte[]{10,0,1,0},false));
        Check("different-opcode-is-new",!GiftReplay(inbound,101,510,body160,false));

        var op510=new GameSession{GoodsSequence=0x510,GoodsFrame=30};
        var body510=new byte[]{11,0,2,0,0,0};
        Check("op510-first-is-new",!GiftReplay(op510,101,510,body510,false));
        RememberGift(op510,101,510,body510,false);
        op510.GoodsFrame++;
        Check("op510-same-frame-is-replay",GiftReplay(op510,101,510,body510,false));
        Check("op510-different-body-is-new",!GiftReplay(op510,101,510,new byte[]{12,0,2,0,0,0},false));

        int failed=checks.Count(c=>!c.Ok);
        return $"gift-replay-selftest {(failed==0?"PASS":"FAIL")} "+
            string.Join(" ",checks.Select(c=>$"{c.Name}={(c.Ok?1:0)}"));
    }
}
