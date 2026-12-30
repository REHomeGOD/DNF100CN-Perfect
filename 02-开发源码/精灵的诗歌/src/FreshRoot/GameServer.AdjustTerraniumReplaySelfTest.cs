#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class GameServer
{
    internal static string AdjustTerraniumReplaySelfTest()
    {
        var checks=new List<(string Name,bool Ok)>();
        void Check(string name,bool ok)=>checks.Add((name,ok));

        // Each adjustment opcode has its own successful receipt. A first query
        // never enrolls a request; only the post-commit call does.
        foreach(ushort op in new ushort[]{81,1538,1733,1826})
        {
            var session=new GameSession{GoodsSequence=op,GoodsFrame=100};
            byte[] body=op switch
            {
                81=>new byte[]{1,0,2,0,3,0,4,0,0,0},
                1538=>new byte[]{1,0,2,3,4,0,0},
                1733=>new byte[]{1,0,2,0},
                _=>new byte[]{1,0,2,0,3},
            };
            Check($"adjust-{op}-first-is-new",!GoodsReplay(session,301,op,body));
            Check($"adjust-{op}-query-does-not-record",session.GoodsReceipts.Count==0);
            GoodsReplay(session,301,op,body,true);
            Check($"adjust-{op}-success-recorded",session.GoodsReceipts.Count==1);
            session.GoodsFrame++;
            Check($"adjust-{op}-same-frame-is-replay",GoodsReplay(session,301,op,body));
            Check($"adjust-{op}-other-opcode-is-new",!GoodsReplay(session,301,(ushort)(op==1826?81:op+1),body));
        }

        var different=new GameSession{GoodsSequence=0x81,GoodsFrame=10};
        byte[] first=new byte[]{1,0,2,0,3,0,4,0,0,0};
        GoodsReplay(different,301,81,first,true);
        different.GoodsFrame++;
        Check("adjust-same-frame-different-body-is-new",!GoodsReplay(different,301,81,new byte[]{9,0,2,0,3,0,4,0,0,0}));
        Check("adjust-same-frame-other-character-is-new",!GoodsReplay(different,302,81,first));

        // Dedicated op21 receipt for a confirmed 17-byte terranium purchase.
        byte[] stone=new byte[17];
        BitConverter.GetBytes((uint)TerraniumCN.Stone).CopyTo(stone,0);
        BitConverter.GetBytes(1u).CopyTo(stone,4);
        BitConverter.GetBytes(609u).CopyTo(stone,8);
        BitConverter.GetBytes(476u).CopyTo(stone,12);
        stone[16]=0;
        var terranium=new GameSession{GoodsSequence=0x21,GoodsFrame=70};
        Check("terranium-op21-first-is-new",!GoodsReplay(terranium,401,21,stone) &&
            terranium.GoodsReceipts.Count==0);
        GoodsReplay(terranium,401,21,stone,true);
        terranium.GoodsFrame++;
        Check("terranium-op21-same-frame-is-replay",GoodsReplay(terranium,401,21,stone));
        byte[] otherShop=new byte[17];
        BitConverter.GetBytes(8332u).CopyTo(otherShop,0);
        Check("op21-different-payload-is-new",!GoodsReplay(terranium,401,21,otherShop));
        Check("op21-other-payload-keeps-terranium-receipt",terranium.GoodsReceipts.Count==1 &&
            GoodsReplay(terranium,401,21,stone));
        Check("terranium-sell-op22-does-not-hit-buy-receipt",!GoodsReplay(terranium,401,22,stone));
        Check("terranium-receipt-does-not-hit-adjustment-op81",!GoodsReplay(terranium,401,81,stone));

        // C22 generic/terranium sells share one receipt: the first success records
        // the raw body; the retransmission is caught before either sell branch.
        byte[] sellBody=new byte[]{1,0,0,0,2,0,0,0,1,0,4,0,2,0,0,0,12,0,0,0};
        var sell=new GameSession{GoodsSequence=0x22,GoodsFrame=90};
        Check("sell-op22-first-is-new",!GoodsReplay(sell,501,22,sellBody) && sell.GoodsReceipts.Count==0);
        GoodsReplay(sell,501,22,sellBody,true);
        sell.GoodsFrame++;
        Check("sell-op22-same-frame-is-replay",GoodsReplay(sell,501,22,sellBody));
        Check("sell-op22-replay-keeps-one-receipt",sell.GoodsReceipts.Count==1);
        byte[] otherSell=(byte[])sellBody.Clone(); otherSell[^2]^=1;
        Check("sell-op22-new-body-is-new",!GoodsReplay(sell,501,22,otherSell));
        Check("sell-op22-other-character-is-new",!GoodsReplay(sell,502,22,sellBody));
        Check("sell-op22-does-not-shadow-terranium-buy",!GoodsReplay(sell,501,21,stone));

        int failed=checks.Count(c=>!c.Ok);
        return $"adjust-terranium-replay-selftest {(failed==0?"PASS":"FAIL")} "+
            string.Join(" ",checks.Select(c=>$"{c.Name}={(c.Ok?1:0)}"));
    }
}
