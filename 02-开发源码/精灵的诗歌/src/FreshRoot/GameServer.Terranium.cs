#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// tradingsystem.etc [item list] and [shop item], 10158700/10158964.stk.
// The CN client truncates each unit price (6666 * 1.25f) before multiplying by quantity.
internal static class TerraniumCN
{
    internal const int Stone=10158700, Refined=10158964, Ore=10312876;
    internal const int BuyGold=8332, SellGold=6666, DailyBuy=2800, DailySell=80;
    internal readonly record struct Used(int Bought,int Sold);
}

public sealed partial class CharStore
{
    private const string TerraniumDay="earring_trade_day", TerraniumBought="earring_trade_count",
        TerraniumSold="terranium_sale_count";

    private static TerraniumCN.Used ReadTerranium(JsonObject state,string day)
        => state[TerraniumDay]?.GetValue<string>()==day
            ? new(Math.Clamp(state[TerraniumBought]?.GetValue<int>()??0,0,TerraniumCN.DailyBuy),
                  Math.Clamp(state[TerraniumSold]?.GetValue<int>()??0,0,TerraniumCN.DailySell))
            : default;

    private TerraniumCN.Used AccountTerranium(CharRow row,string day)
    {
        int bought=0, sold=0;
        foreach(var chr in _file.Characters)
        {
            if(chr.AccountId!=row.AccountId ||
                !chr.StateJson.Contains("\"earring_trade_day\"",StringComparison.Ordinal)) continue;
            var count=ReadTerranium(JsonNode.Parse(chr.StateJson)!.AsObject(),day);
            bought+=count.Bought;
            sold+=count.Sold;
        }
        return new(bought,sold);
    }

    internal TerraniumCN.Used TerraniumUsage(CharRow row)
    {
        lock(_gate) return AccountTerranium(row,FatigueDay(DateTimeOffset.UtcNow));
    }

    // Called under _gate. The caller commits the tentative counters with bag and wallet.
    private bool ReserveTerranium(CharRow row,JsonObject state,int buy,int sell)
    {
        if(buy is <0 or >TerraniumCN.DailyBuy || sell is <0 or >TerraniumCN.DailySell) return false;
        var day=FatigueDay(DateTimeOffset.UtcNow);
        var account=AccountTerranium(row,day);
        if(account.Bought+buy>TerraniumCN.DailyBuy || account.Sold+sell>TerraniumCN.DailySell) return false;
        var own=ReadTerranium(state,day);
        state[TerraniumDay]=day;
        state[TerraniumBought]=own.Bought+buy;
        state[TerraniumSold]=own.Sold+sell;
        return true;
    }

    private bool CurrentTerraniumRow(CharRow row)
        => !PostgresUp && _file.Characters.Any(c=>c.Id==row.Id && c.AccountId==row.AccountId &&
            c.StateJson==row.StateJson);

    internal NpcBuyResult? ExchangeTerranium(CharRow row,uint item,uint qty,byte mode)
    {
        bool raw=item==TerraniumCN.Stone;
        if(qty==0 || (raw ? mode is not (1 or 2) || qty>TerraniumCN.DailyBuy
                         : item!=TerraniumCN.Refined || mode!=0 || qty>int.MaxValue/10)) return null;
        int n=(int)qty;
        int input=raw ? mode==1 ? 0 : TerraniumCN.Ore : TerraniumCN.Stone;
        int units=raw ? mode==1 ? TerraniumCN.BuyGold : 1 : 10;
        lock(_gate)
        {
            if(!CurrentTerraniumRow(row))return null;
            var state=JsonNode.Parse(row.StateJson)!.AsObject();
            var inv=GetInventory(row);
            if(inv.Any(i=>i.Count<=0) || inv.Select(i=>i.Slot).Distinct().Count()!=inv.Count ||
                inv.Any(i=>(i.ItemId==item || i.ItemId==input) &&
                    (!AllowedBagPosition(row,i.ItemId,i.Slot) || LockedForCraft(state,i.Slot))))return null;
            if(raw && !ReserveTerranium(row,state,n,0))return null;
            int gold=GetGold(row);
            if(!ConsumeQuestItems(row,inv,[input,n*units],ref gold))return null;
            foreach(var prior in GetInventory(row))
                if(!inv.Any(i=>i.Slot==prior.Slot) && !ClearBagPosition(state,row,prior.Slot,false))return null;
            if(!PlaceInBag(row,inv,item,n,out var added) || LockedForCraft(state,added.Slot))return null;
            state["gold"]=gold;
            var json=WriteReceivedItems(row,state.ToJsonString(),inv,newGrant:true);
            if(json==null || CommitCharacterState(row,json) is not {} saved)return null;
            return new(saved,added.Slot,item,added.Count);
        }
    }

    internal CharRow? SellTerranium(CharRow row,IReadOnlyList<(byte List,ushort Slot,uint Count)> lines)
    {
        lock(_gate)
        {
            if(!CurrentTerraniumRow(row) || lines.Count==0)return null;
            int qty=0, gold=GetGold(row);
            var inv=GetInventory(row);
            var state=JsonNode.Parse(row.StateJson)!.AsObject();
            var seen=new HashSet<ushort>();
            foreach(var (list,slot,count) in lines)
            {
                if(list!=0 || !seen.Add(slot) || count==0 || count>TerraniumCN.DailySell-qty ||
                    inv.Count(i=>i.Slot==slot)!=1 || LockedForCraft(state,slot) ||
                    !AllowedBagPosition(row,TerraniumCN.Stone,slot))return null;
                int index=inv.FindIndex(i=>i.Slot==slot);
                var entry=inv[index];
                if(entry.ItemId!=TerraniumCN.Stone || entry.Count<count)return null;
                qty+=(int)count;
                if(entry.Count>count) inv[index]=(slot,entry.ItemId,entry.Count-count);
                else
                {
                    inv.RemoveAt(index);
                    if(!ClearBagPosition(state,row,slot,false))return null;
                }
            }
            int credit=qty*TerraniumCN.SellGold;
            if(gold>int.MaxValue-credit || !ReserveTerranium(row,state,0,qty))return null;
            state["gold"]=gold+credit;
            var json=WriteReceivedItems(row,state.ToJsonString(),inv);
            return json==null ? null : CommitCharacterState(row,json);
        }
    }
}


public sealed partial class GameServer
{
    private sealed record TerraniumWindow(int Character,string Account,uint Npc,string Day);
    private readonly ConditionalWeakTable<GameSession,TerraniumWindow> _terraniumWindows=new();

    private bool AtTerranium(GameSession s,uint npc)
    {
        if(s.Phase!="Town" || s.SpecialRunKind!=0 || !CurrentPlayer(s) || s.Selected is not {} row ||
           s.Account!=row.AccountId)return false;
        bool Near(int x,int y,int extraY=0)=>Math.Abs((long)s.X-x)<=180 && Math.Abs((long)s.Y-y)<=100+extraY;
        bool Done(uint id)=>CharStore.GetCompletedQuests(row).Contains(id);
        // Each town MAP [NPC] entry begins with its NPC number, then facing, X, Y, Z.
        return npc switch
        {
            609=>s.Town==54 && s.Area<=1 && row.Level>=90 && Done(5936) && Near(863,82,30),
            476=>s.Town==31 && s.Area==3 && row.Level>=87 && Done(4840) && Near(873,200,30),
            100000270=>s.Town==60 && s.Area==1 && row.Level>=93 && (Done(6201)||Done(6212)) && Near(1030,190),
            _=>false
        };
    }

    private bool HasTerraniumWindow(GameSession s,uint npc,uint shop)
        => shop==uint.MaxValue && AtTerranium(s,npc) && s.Selected is {} row &&
            _terraniumWindows.TryGetValue(s,out var win) && win.Npc==npc && win.Character==row.Id &&
            win.Account==row.AccountId && win.Day==CharStore.FatigueDay(DateTimeOffset.UtcNow);

    private static byte[] TerraniumLimits(TerraniumCN.Used used)
    {
        var b=new List<byte>{1};
        // C707: character buys, character sales, account buys, account sales.
        foreach(int count in new[]{0,0,used.Bought,used.Sold})
        {
            Wire.PutU32(b,count>0 ? 1u : 0u);
            if(count>0){ Wire.PutU32(b,TerraniumCN.Stone); Wire.PutU32(b,(uint)count); }
        }
        return b.ToArray();
    }

    // C707 是通用 NPC 商店限購查詢（body=U32 NPC id），不是時空石專屬：
    // 客戶端點 NPC 先發 C707 等 ACK 才開選單/商店。此前非時空石 NPC 一律
    // 落 unknown 無回覆，緹娜（2514 可見後）及熊貓/袖珍罐/像素/飛空艇/
    // 騎士/巴恩/探險迷妹/長老等有限購商店的 NPC 點了都沒選單。
    // ACK707 四組：角色買/角色賣/帳號買/帳號賣，每組 U32 筆數+(物品,已購)。
    // 本服限購皆帳號級（Festival），故只填第三組；購買端仍各自驗上限。
    internal static byte[] NpcShopCounts707(IReadOnlyList<(uint Item,int Quantity)> rows)
    {
        var b=new List<byte>{1};
        Wire.PutU32(b,0); Wire.PutU32(b,0);
        var sorted=rows.Where(r=>r.Item!=0 && r.Quantity>0).OrderBy(r=>r.Item).ToArray();
        Wire.PutU32(b,(uint)sorted.Length);
        foreach(var (item,quantity) in sorted){ Wire.PutU32(b,item); Wire.PutU32(b,(uint)quantity); }
        Wire.PutU32(b,0);
        return b.ToArray();
    }

    private static byte[] ShopLimitCounts707(Festival festival,int day)
    {
        // Period 三種值域互不重疊：活動期=0、日=FestivalDay、週=(day-3)/7。
        int week=(day-3)/7;
        var counts=new Dictionary<uint,int>();
        void Add(Dictionary<uint,ShopCount> source)
        {
            foreach(var (item,count) in source)
                if(count.Quantity>0 && (count.Period==0 || count.Period==day || count.Period==week))
                    counts[item]=Math.Max(counts.GetValueOrDefault(item),count.Quantity);
        }
        Add(festival.MayPurchases03);
        Add(festival.SidePurchases03);
        Add(festival.SanctuaryPurchases);
        Add(festival.Elder);
        Add(festival.DustCN.Shop);
        return NpcShopCounts707(counts.Select(kv=>(kv.Key,kv.Value)).ToArray());
    }

    private static byte[] TerraniumRates(uint npc)
    {
        // C885: no rotating additions. Fixed stock comes from [shop item].
        // The 64-byte table contains a count and three parallel arrays of five DWORDs.
        var b=new List<byte>{1};
        Wire.PutU32(b,npc);
        b.AddRange(new byte[124]);
        Wire.PutU32(b,1);
        foreach(uint value in new uint[]{TerraniumCN.Stone,TerraniumCN.BuyGold,TerraniumCN.SellGold})
        {
            Wire.PutU32(b,value); b.AddRange(new byte[16]);
        }
        return b.ToArray();
    }

    private async Task<bool> TryTerraniumAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if(op is 707 or 885)
        {
            uint npc=body.Length==4 ? BitConverter.ToUInt32(body) : 0;
            _terraniumWindows.Remove(s);
            if(op==707 && npc is 326u or 328u && IsAntonChannel(s) && s.Phase=="Town" && s.Town==19 && CurrentPlayer(s))
            {
                await SendAsync(stream,s,1,op,TerraniumLimits(default),"anton-shop-limits707");
                return true;
            }
            if(npc is not (609 or 476 or 100000270))
            {
                // C885 是 tradingsystem 價格表，只有時空石 NPC 會發；其餘不冒充。
                if(op==885 || body.Length!=4) return false;
                _log.Write($"DIAG npc-shop707 npc={npc} town={s.Town}/{s.Area} phase={s.Phase} char={s.Selected?.Id}");
                if(!CurrentPlayer(s) || s.Selected is not {} shopRow || s.Phase!="Town" ||
                    shopRow.AccountId!=s.Account || _store.PostgresUp)
                {
                    await SendAsync(stream,s,1,707,Packets.Fail(4),"npc-shop707-location");
                    return true;
                }
                var state=await EnsureAuctionStateAsync();
                Festival festival;
                await _auctionLock.WaitAsync();
                try { festival=ReadFestival(state,shopRow.AccountId); }
                finally { _auctionLock.Release(); }
                // 商店「持有材料（大区）」讀帳號共用容器45（不是44活動收藏）；進城下發後
                // 切城鎮/場景重建會清掉它（世界樹之葉錢包有219、伽拉德
                // 商店顯示0）。開商店查詢時先重發絕對餘額再回限購。
                await SendAsync(stream,s,0,13,
                    Packets.CommonInventory45(_store.AdventureMaterials(shopRow.AccountId)),
                    "npc-shop-materials45-13");
                await SendAsync(stream,s,1,707,
                    ShopLimitCounts707(festival,FestivalDay(DateTimeOffset.UtcNow)),"npc-shop-limits707");
                return true;
            }
            if(!AtTerranium(s,npc) || s.Selected is not {} row)
            {
                await SendAsync(stream,s,1,op,Packets.Fail(4),"terranium-location");
                return true;
            }
            // CN opens with C707 every time. Its per-NPC daily price cache may skip C885.
            _terraniumWindows.Add(s,new(row.Id,row.AccountId,npc,CharStore.FatigueDay(DateTimeOffset.UtcNow)));
            if(op==707)
                await SendAsync(stream,s,1,op,TerraniumLimits(_store.TerraniumUsage(row)),"terranium-limits707");
            else
                await SendAsync(stream,s,1,op,TerraniumRates(npc),"terranium-rates885");
            return true;
        }
        if(body.Length<4 || BitConverter.ToUInt32(body) is not (TerraniumCN.Stone or TerraniumCN.Refined))
            return false;
        var before=s.Selected;
        var result=before!=null && body.Length==17 &&
            HasTerraniumWindow(s,BitConverter.ToUInt32(body,12),BitConverter.ToUInt32(body,8))
            ? _store.ExchangeTerranium(before,BitConverter.ToUInt32(body),BitConverter.ToUInt32(body,4),body[16])
            : null;
        if(result==null)
        {
            await SendAsync(stream,s,1,21,Packets.Fail(4),"terranium-rejected21");
            if(CurrentPlayer(s))await ActivityFeedbackAsync(stream,s,
                "时空石交易未扣款。请在对应交易窗口检查余额、材料、道具锁、材料栏和账号当日限购。");
            return true;
        }
        ApplyTicketRow(s,result.Row);
        var ack=new List<byte>{1};
        Wire.PutU32(ack,(uint)CharStore.GetGold(result.Row)); Wire.PutU32(ack,0); Wire.PutU32(ack,0);
        Wire.PutU32(ack,(uint)CharStore.GetCera(result.Row));
        ack.AddRange(Packets.UpdateItem14(result.Slot,result.Item,result.Count,
            CharStore.GetUnsealed(result.Row),CharStore.GetDurability(result.Row)).AsSpan(3).ToArray());
        ack.Add(0);
        await SendAsync(stream,s,1,21,ack.ToArray(),"terranium-buy21");
        await SendCraftChangesAsync(stream,s,before!);
        return true;
    }

    // HandleSellAsync has checked length, checksums and duplicate slots. Generic sale and
    // shortcut paths reject all stones, including mixed orders, even with another shop ID.
    private async Task<bool> TrySellTerraniumAsync(Stream stream,GameSession s,byte[] body,CharRow row,
        IReadOnlyList<(byte List,ushort Slot,uint Count)> items)
    {
        if(!CharStore.GetInventory(row).Any(i=>i.ItemId==TerraniumCN.Stone && items.Any(a=>a.Slot==i.Slot)))
            return false;
        if(!HasTerraniumWindow(s,BitConverter.ToUInt32(body),BitConverter.ToUInt32(body,4)) ||
           _store.SellTerranium(row,items) is not {} saved)
        {
            await SendAsync(stream,s,1,22,Packets.Fail(20),"terranium-rejected22");
            await ActivityFeedbackAsync(stream,s,"时空石未售出。请在交易窗口单独出售，检查道具锁和每日 80 个的账号额度。");
            return true;
        }
        // 存檔成功才登記，重送的 C22 由賣出入口擋下。
        GoodsReplay(s,row.Id,22,body,true);
        ApplyTicketRow(s,saved);
        var ack=new List<byte>{1};
        Wire.PutU32(ack,(uint)CharStore.GetGold(saved));
        Wire.PutU32(ack,(uint)items.Count);
        foreach(var (list,slot,count) in items)
        {
            ack.Add(list); Wire.PutU16(ack,slot); Wire.PutU32(ack,count);
        }
        await SendAsync(stream,s,1,22,ack.ToArray(),"terranium-sold22");
        await SendItemMain13Async(stream,s);
        return true;
    }
}

