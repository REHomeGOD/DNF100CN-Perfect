#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Seria.npc 的商店 15。三个礼盒先按需要材料换取，开盒时再按 booster info 产生两个实物。
    internal static long SeriaDanjinPrice(uint box) => box switch
    {
        490711078=>490708133,490711079=>490708134,490711080=>490708135,_=>0
    };

    internal static (uint Product,int Quantity) DanjinContents(long source) => source switch
    {
        490711013=>(490711015,1),_=>(0,0)
    };

    internal NpcBuyResult? ConvertDanjin(CharRow row,uint box,uint quantity)
    {
        long price=SeriaDanjinPrice(box);
        if(price==0 || quantity is 0 or >1000 || row.Level<1) return null;
        var edit=FestivalExchange(row,[(price,(int)quantity,null)],box,(int)quantity);
        if(edit==null || edit.FestivalCost!=null) return null;
        var bag=GetInventory(row);
        var gains=GetInventory(edit.After).Where(i=>i.ItemId==box && !bag.Contains(i)).ToArray();
        if(gains.Length!=1 || gains[0].Count>1000) return null;
        var next=CommitCharacterState(row,edit.After.StateJson);
        return next==null ? null : new(next,gains[0].Slot,box,gains[0].Count);
    }

    internal NpcBuyResult? UnpackDanjin(CharRow row,ushort slot,long source,int count=1,int? keySlot=null)
    {
        var (item,quantity)=DanjinContents(source);
        if(quantity<=0 || row.Level<1 || count is <1 or >100) return null;
        quantity*=count;
        var edit=FestivalExchange(row,[(source,count,slot),(490711014,count,keySlot)],item,quantity);
        if(edit==null || edit.FestivalCost!=null) return null;
        var bag=GetInventory(row);
        var gains=GetInventory(edit.After).Where(i=>i.ItemId==item && !bag.Contains(i)).ToArray();
        if(gains.Length!=1) return null;
        var next=CommitCharacterState(row,edit.After.StateJson);
        return next==null ? null : new(next,gains[0].Slot,item,gains[0].Count);
    }
}

public sealed partial class GameServer
{
    private bool CanUseDanjin(GameSession s) =>
        CurrentPlayer(s) && s.Phase=="Town" && s.Selected?.AccountId==s.Account &&
        s.Selected!=null && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 &&
        VisibleTogether(2636) && !_store.PostgresUp;

    private async Task OpenDanjinItemAsync(Stream stream,GameSession s,ushort slot,long source,byte[]? use)
    {
        var row=s.Selected;
        // 笔记本的 C27 与 C44 共用同一份普通城镇使用限制。
        var result=row!=null && CanUseDanjin(s) && SupplyAvailable(s,source)
            ? _store.UnpackDanjin(row,slot,source) : null;
        if(row==null || result==null)
        {
            await SendAsync(stream,s,1,(ushort)(use==null?27:44),Packets.Fail(20),"danjin-conversion-rejected");
            if (row!=null && CurrentPlayer(s))
                await ActivityFeedbackAsync(stream,s,!Activities.Enabled(DanjinClassic.Event)
                    ? "土罐活动当前未开启，材料已保留。"
                    : IsAnyRaidChannel(s) ? "土罐合成 · 请回到普通城镇再使用，笔记本和钥匙已保留。"
                    : "土罐合成未成功。请在城镇准备未锁定的笔记本和钥匙各1份，给消耗品栏留出位置。");
            return;
        }
        ApplyTicketRow(s,result.Row);
        if(use==null)
        {
            var ack=new List<byte>{1};
            Wire.PutU16(ack,slot);
            int received=CharStore.DanjinContents(source).Quantity;
            ack.AddRange(Packets.UpdateItem14(result.Slot,result.Item,received).AsSpan(3).ToArray());
            Wire.PutU32(ack,0);
            await SendAsync(stream,s,1,27,ack.ToArray(),"danjin-conversion27");
        }
        else await SendGrowthUseAckAsync(stream,s,slot,source,use);
        await SendQuestInventoryChangesAsync(stream,s,row,result.Row);
        await PublishBagReceiptAsync(stream,s,"土罐合成 · 笔记本和钥匙各用1份",row,result.Row,DanjinRewardName);
    }

    // 土罐的笔记本是 [randombox]：右键走 C1122 批量开盒（15B：
    // [U8 mode0][U16 sourceSlot][U32 sourceId][U16 keySlot][U32 keyId]
    // [U16 count]，2026-12-25 實測 unknown opcode 無回覆），單開亦可走
    // C208（[U8 mode0][U16 sourceSlot][U16 keySlot]，與縫紉機共用）。
    // 此前只有 C27/C44 入口，右鍵永遠無反應。ACK1122：
    // [1][0][0][U16 opened][U16 source][U16 key][U16 rewardCount]
    // [153B row][U16 0][U16 0]；ACK208 同縫紉機：
    // [1][0][0][U16 source][U16 key][U16 1][153B row]。
    internal static bool TryParseDanjinRandomBox1122(byte[] body,out ushort sourceSlot,
        out uint sourceId,out ushort keySlot,out uint keyId,out ushort count)
    {
        sourceSlot=0;sourceId=0;keySlot=0;keyId=0;count=0;
        if(body==null || body.Length!=15 || body[0]!=0) return false;
        sourceSlot=BitConverter.ToUInt16(body,1);
        sourceId=BitConverter.ToUInt32(body,3);
        keySlot=BitConverter.ToUInt16(body,7);
        keyId=BitConverter.ToUInt32(body,9);
        count=BitConverter.ToUInt16(body,13);
        return sourceSlot is not (0 or ushort.MaxValue) && keySlot is not (0 or ushort.MaxValue)
            && sourceSlot!=keySlot && sourceId==490711013 && keyId==490711014
            && count is >=1 and <=100;
    }

    internal static byte[] DanjinRandomBoxAck1122(ushort sourceSlot,ushort keySlot,ushort opened,
        int rewardSlot,long rewardItem,long rewardCount)
    {
        var ack=new List<byte>{1,0,0};
        Wire.PutU16(ack,opened);
        Wire.PutU16(ack,sourceSlot);
        Wire.PutU16(ack,keySlot);
        Wire.PutU16(ack,1);
        ack.AddRange(Packets.UpdateItem14(rewardSlot,rewardItem,rewardCount).AsSpan(3).ToArray());
        Wire.PutU16(ack,0);
        Wire.PutU16(ack,0);
        return ack.ToArray();
    }

    // 原生 RANDOMBOX 的雙材料確認（03428266、0342870E）按格發送，
    // 鑰匙和筆記本都必須在本次指定的格。不能誤交給同用 C208 的縫紉機。
    internal static bool DanjinNotebookSlots(byte[] body,
        List<(int Slot,long ItemId,long Count)> bag,out ushort source,out ushort key)
    {
        source=0;key=0;
        if (body.Length!=5 || body[0]!=0) return false;
        ushort a=BitConverter.ToUInt16(body,1), b=BitConverter.ToUInt16(body,3);
        if (!bag.Any(i=>i.Slot==a && i.ItemId==490711013))
        {
            if (!bag.Any(i=>i.Slot==b && i.ItemId==490711013)) return false;
            (a,b)=(b,a);
        }
        source=a;key=b;
        return true;
    }

    private async Task<bool> TryDanjinNotebookAsync(Stream stream,GameSession s,byte[] body)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row ||
            !DanjinNotebookSlots(body,CharStore.GetInventory(row),out ushort source,out ushort key))
            return false;
        await OpenDanjinRandomBoxAsync(stream,s,208,source,key,1,body);
        return true;
    }

    private async Task OpenDanjinRandomBoxAsync(Stream stream,GameSession s,ushort op,
        ushort sourceSlot,ushort keySlot,int count,byte[]? seal=null)
    {
        var row=s.Selected;
        var inv=row!=null && CurrentPlayer(s) ? CharStore.GetInventory(row) : null;
        bool slotsOk=inv!=null
            && inv.Count(i=>i.Slot==sourceSlot && i.ItemId==490711013 && i.Count>=count)==1
            && inv.Any(i=>i.Slot==keySlot && i.ItemId==490711014 && i.Count>0)
            && (seal==null || !GoodsReplay(s,row!.Id,208,seal));
        var result=slotsOk && CanUseDanjin(s) && SupplyAvailable(s,490711013)
            ? _store.UnpackDanjin(row!,sourceSlot,490711013,count,seal!=null ? keySlot : null) : null;
        if(row==null || result==null)
        {
            await SendAsync(stream,s,1,op,Packets.Fail(20),"danjin-randombox-rejected"+op);
            if(row!=null && CurrentPlayer(s))
                await ActivityFeedbackAsync(stream,s,!Activities.Enabled(DanjinClassic.Event)
                    ? "土罐活动当前未开启，材料已保留。"
                    : IsAnyRaidChannel(s) ? "土罐合成 · 请回到普通城镇再使用，笔记本和钥匙已保留。"
                    : $"土罐合成未成功。请在城镇准备未锁定的笔记本和钥匙各{count}份，给消耗品栏留出位置。");
            _log.Write($"DIAG danjin-randombox-rejected op={op} char={row?.Id} source={sourceSlot} key={keySlot} count={count} slotsOk={slotsOk}");
            return;
        }
        if (seal!=null) GoodsReplay(s,row.Id,208,seal,true);
        ApplyTicketRow(s,result.Row);
        if(op==1122)
            await SendAsync(stream,s,1,1122,
                DanjinRandomBoxAck1122(sourceSlot,keySlot,(ushort)count,result.Slot,result.Item,result.Count),
                "danjin-randombox1122");
        else
        {
            var ack=new List<byte>{1,0,0};
            // ACK 沿用客戶端送來的兩格順序（筆記本在第二格時亦然）。
            Wire.PutU16(ack,seal!=null ? BitConverter.ToUInt16(seal,1) : sourceSlot);
            Wire.PutU16(ack,seal!=null ? BitConverter.ToUInt16(seal,3) : keySlot);
            Wire.PutU16(ack,1);
            ack.AddRange(Packets.UpdateItem14(result.Slot,result.Item,result.Count).AsSpan(3).ToArray());
            await SendAsync(stream,s,1,208,ack.ToArray(),"danjin-randombox208");
        }
        // ACK 已扣材料；再下發絕對數量行校正源/鑰匙/獎勵格（同格時獎勵最後）。
        foreach(int slot in new[]{sourceSlot,keySlot,result.Slot}.Distinct()
            .OrderBy(slot=>slot==result.Slot ? 1 : 0))
        {
            var cell=CharStore.GetInventory(result.Row).FirstOrDefault(i=>i.Slot==slot);
            await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,
                cell.ItemId>0?cell.ItemId:uint.MaxValue,cell.Count,
                CharStore.GetUnsealed(result.Row),CharStore.GetDurability(result.Row)),
                "danjin-randombox-item14");
        }
        await SendQuestInventoryChangesAsync(stream,s,row,result.Row);
        await PublishBagReceiptAsync(stream,s,$"土罐合成 · 笔记本和钥匙各用{count}份",row,result.Row,DanjinRewardName);
        _log.Write($"DIAG danjin-randombox-ok op={op} char={row.Id} source={sourceSlot} key={keySlot} count={count} reward={result.Slot}:{result.Item}x{result.Count}");
    }

    private async Task HandleDanjinRandomBox1122Async(Stream stream,GameSession s,byte[] body)
    {
        if(!TryParseDanjinRandomBox1122(body,out ushort sourceSlot,out _,out ushort keySlot,out _,out ushort count))
        {
            await SendAsync(stream,s,1,1122,Packets.Fail(20),"danjin-randombox-invalid1122");
            if(CurrentPlayer(s))
                await ActivityFeedbackAsync(stream,s,"土罐合成 · 请重新选择土罐的笔记本和钥匙，材料已保留。");
            _log.Write($"DIAG danjin-randombox-invalid1122 char={s.Selected?.Id} body={body.Length}");
            return;
        }
        await OpenDanjinRandomBoxAsync(stream,s,1122,sourceSlot,keySlot,count);
    }

    internal static string ConsumableSelfTest()
    {
        var body=new byte[15];
        BitConverter.GetBytes((ushort)71).CopyTo(body,1);
        BitConverter.GetBytes(490711013u).CopyTo(body,3);
        BitConverter.GetBytes((ushort)130).CopyTo(body,7);
        BitConverter.GetBytes(490711014u).CopyTo(body,9);
        BitConverter.GetBytes((ushort)10).CopyTo(body,13);
        bool parse=TryParseDanjinRandomBox1122(body,out ushort src,out uint srcId,
            out ushort key,out uint keyId,out ushort count)
            && src==71 && srcId==490711013 && key==130 && keyId==490711014 && count==10;
        var forged=(byte[])body.Clone();
        BitConverter.GetBytes(490711015u).CopyTo(forged,3);
        bool forgeRejected=!TryParseDanjinRandomBox1122(forged,out _,out _,out _,out _,out _);
        var ack=DanjinRandomBoxAck1122(71,130,10,72,490711015,10);
        bool ackOk=ack.Length==15+153 && ack[0]==1
            && BitConverter.ToUInt16(ack,3)==10 && BitConverter.ToUInt16(ack,5)==71
            && BitConverter.ToUInt16(ack,7)==130 && BitConverter.ToUInt16(ack,9)==1
            && BitConverter.ToUInt16(ack,11)==72 && BitConverter.ToUInt32(ack,13)==490711015
            && BitConverter.ToUInt32(ack,17)==10;
        bool capsule=TryParseCapsuleAction193(
            CapsuleActionBody(65),out ushort capSlot) && capSlot==65;
        bool capsuleForge=!TryParseCapsuleAction193(
            CapsuleActionBody(65,action:139),out _);
        bool exp=CharStore.TotalExpForLevel(95)>CharStore.TotalExpForLevel(85)
            && CharStore.TotalExpForLevel(95)<CharStore.TotalExpForLevel(100);
        // 租賃裝備 Lv97 主套給 Lv95 穿（網吧 408000084、優享主套件），
        // 非租賃 Lv97 無契約仍拒、有 type22 契約放行，增益套 Lv95 放行。
        long privilegeMain=PrivilegeRentals.Find(0,0,false)![0].Item;
        long privilegeBuff=PrivilegeRentals.Find(0,0,true)![0].Item;
        bool rentalWear=CharStore.LevelAllowsWear(408000084,95,97,false)
            && CharStore.LevelAllowsWear(privilegeMain,95,97,false)
            && CharStore.LevelAllowsWear(privilegeBuff,95,95,false)
            && !CharStore.LevelAllowsWear(100180699,95,97,false)
            && CharStore.LevelAllowsWear(100180699,95,97,true)
            && !CharStore.LevelAllowsWear(100180699,80,97,true);
        // 背包契約物品使用：霸王 30 延長 type22 一天、成長 43 延長 type27。
        var extended=PremiumContracts.Extend(
            new Dictionary<byte,long>{{22,1000}},
            [new GiftCatalog.Reward(30,1,"premium"),new GiftCatalog.Reward(43,1,"premium")],2000);
        bool contractUse=extended[22]==2000+86400 && extended[27]==2000+86400
            && PremiumContracts.Extend(new Dictionary<byte,long>{{22,100000}},
                [new GiftCatalog.Reward(30,1,"premium")],2000)[22]==100000+86400
            && PremiumContracts.Rules.ContainsKey(44)
            && PremiumContracts.Rules.ContainsKey(2660703);
        // Lv券等級正確：Lv100 券需滿級，覺醒/槽位券等級不變。
        bool ticketLevels=CompletionTickets.Active[490025838].Level==100
            && CompletionTickets.Active[490025821].Level==50
            && CompletionTickets.Active[490025826].Level==75
            && CompletionTickets.Active[490025829].Level==90;
        // 租賃件 +56 投影剩餘秒（網咖鮮紅血紋件/優享件），非租賃限時
        // 裝維持 Unix；已過期租賃投影 0 不溢出。
        long until=1798236000;
        bool rentalExpiry=Packets.ExpiryProjection(400090157,
                new CharStore.CraftState(400090157,GrowthUntil:until),until-3600)==3600
            && Packets.ExpiryProjection(privilegeMain,
                new CharStore.CraftState(privilegeMain,GrowthUntil:until,PrivilegeLease:1),until-60)==60
            && Packets.ExpiryProjection(100180699,
                new CharStore.CraftState(100180699,GrowthUntil:until),until-3600)==until
            && Packets.ExpiryProjection(400090157,
                new CharStore.CraftState(400090157,GrowthUntil:until),until+10)==0;
        // C208 筆記本在第二格也要認出並交換來源/鑰匙格；無筆記本不攔縫紉機。
        var seal=new byte[5];
        BitConverter.GetBytes((ushort)70).CopyTo(seal,1);
        BitConverter.GetBytes((ushort)71).CopyTo(seal,3);
        bool notebookSwap=DanjinNotebookSlots(seal,
                [(70,490711014,1),(71,490711013,1)],out ushort nbSource,out ushort nbKey)
            && nbSource==71 && nbKey==70
            && !DanjinNotebookSlots(seal,[(70,490711014,1)],out _,out _);
        // ACK408：[1][目標欄][目標格 U16][獎勵數][格 U16,物品 U32,數量 U32]。
        var ack408=ExtractorAck408(0,42,[(121,3037,5)]);
        bool ack408Ok=ack408.Length==5+10 && ack408[0]==1 && ack408[1]==0
            && BitConverter.ToUInt16(ack408,2)==42 && ack408[4]==1
            && BitConverter.ToUInt16(ack408,5)==121
            && BitConverter.ToUInt32(ack408,7)==3037
            && BitConverter.ToUInt32(ack408,11)==5;
        bool ok=parse && forgeRejected && ackOk && capsule && capsuleForge && exp
            && rentalWear && contractUse && ticketLevels && rentalExpiry
            && notebookSwap && ack408Ok;
        return $"consumable-selftest {(ok?"PASS":"FAIL")} notebook1122-parse={parse} forge-rejected={forgeRejected} ack1122={ackOk} capsule193-parse={capsule} capsule-forge-rejected={capsuleForge} capsule-exp95={exp} rental-wear={rentalWear} contract-use={contractUse} ticket-levels={ticketLevels} rental-expiry={rentalExpiry} notebook208-swap={notebookSwap} ack408={ack408Ok}";
    }

    internal static byte[] CapsuleActionBody(ushort slot,uint action=193)
    {
        var body=new byte[19];
        BitConverter.GetBytes(slot).CopyTo(body,0);
        BitConverter.GetBytes(action).CopyTo(body,7);
        return body;
    }

    // 只在原生单开或十连得到确认后调用。跳过动画和重发结果均只读 LastClassic。
    private sealed record ClassicBatch(int Character,long Revision,LuckyResult[] Draws)
    {
        public ulong[] MailIds { get; init; }=[];
    }
    private sealed partial record Festival
    {
        public ClassicBatch? LastClassic { get; init; }
    }

    // Entry reminder only. No roll, inventory, state transition or new letter.
    private async Task RemindClassicMailAsync(Stream stream,GameSession s)
    {
        if (!CanUseDanjin(s) || s.Selected is not {} owner) return;
        var clock=Clock03(s,owner.Id);
        var state=await EnsureAuctionStateAsync();
        string message;
        await _auctionLock.WaitAsync();
        try
        {
            if (!CanUseDanjin(s) || s.Selected!=owner ||
                ReadFestival(state,owner.AccountId).LastClassic is not {} batch ||
                batch.Character!=owner.Id || batch.Revision<=clock.ClassicReminder ||
                batch.Draws is not { Length:1 or 10 } || batch.MailIds==null ||
                batch.MailIds.Length!=batch.Draws.Length*2) return;
            var ids=batch.MailIds.ToHashSet();
            if (ids.Count!=batch.MailIds.Length) return;
            long now=AuctionNow();
            int pending=state.Mails.Count(m=>ids.Contains(m.Id) &&
                IsRecipient(m,owner.Id,owner.AccountId,now) && !m.Claimed && m.Items.Any(i=>!i.Claimed));
            if (pending==0) return;
            clock.ClassicReminder=batch.Revision;
            message=$"土罐 · 上次开罐记录（第 {batch.Revision} 批）共 {batch.Draws.Length} 罐，已寄给「{owner.Name}」{ids.Count} 封信，还有 {pending} 封待领。";
        }
        finally { _auctionLock.Release(); }
        if (CanUseDanjin(s) && s.Selected?.Id==owner.Id)
            await ActivityTextAsync(stream,s,message);
    }

    // The native button stays disabled until the previous result arrives.
    // Do not deduplicate equal bodies. They are legitimate after that result.
    private static void MarkClassicReply(Stream stream,ActivityClock03 clock)
    {
        clock.ClassicQueuedBytes=0;
        if (stream is not System.Net.Sockets.NetworkStream link) return;
        try { clock.ClassicQueuedBytes=link.Socket.Available; }
        catch (System.Net.Sockets.SocketException) { }
        catch (ObjectDisposedException) { }
    }

    // C1956 has a 13-byte client prefix followed by mode, bag slot and
    // item. The native inventory view chooses the first slot and separately
    // checks the full stack total. Never accept the submitted item as a draw.
    private async Task HandleDanjinJarAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length!=20 || body[13]>1 || BitConverter.ToUInt32(body,16)!=DanjinClassic.Jar ||
            !CanUseDanjin(s) || s.Selected is not {} owner)
        {
            await SendAsync(stream,s,1,1956,Packets.Fail(20),"danjin-jar-invalid1956");
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,!Activities.Enabled(DanjinClassic.Event)
                ? "土罐活动当前未开启，袖珍罐已保留。"
                : "未能开罐。请在普通城镇重新选择土罐的袖珍罐。");
            return;
        }
        var clock=Clock03(s,owner.Id);
        if (clock.ClassicBeforeReply)
        {
            await SendAsync(stream,s,1,1956,Packets.Fail(20),"danjin-before-reply1956");
            await ActivityTextAsync(stream,s,"土罐 · 上一批结果发出前已收到这次请求，本次未再扣罐或寄信。");
            return;
        }
        byte mode=body[13];
        ushort slot=BitConverter.ToUInt16(body,14);
        int count=mode==0 ? 1 : 10;
        string reason="开罐未成功。请确认账号状态并重试。";
        long schedule=Activities.Read().Revision;
        ClassicBatch? batch=null;
        bool ok=await FestivalOperationAsync(stream,s,DanjinClassic.Event,(row,current,day)=>
        {
            long revision=current.LastClassic?.Revision??0;
            reason="请回到普通城镇，确认袖珍罐所在栏位和道具锁后重试。";
            if (revision is <0 or long.MaxValue || owner!=row || schedule!=Activities.Read().Revision ||
                !CanUseDanjin(s) || IsAnyRaidChannel(s) || CharStore.LockedInBag(row,slot) ||
                !CharStore.AllowedBagPosition(row,DanjinClassic.Jar,slot)) return null;
            var inventory=CharStore.GetInventory(row);
            if (inventory.Count(i=>i.Slot==slot)!=1 ||
                !inventory.Any(i=>i.Slot==slot && i.ItemId==DanjinClassic.Jar && i.Count>0)) return null;
            reason=$"需要{count}个可用的土罐袖珍罐，请核对数量和道具锁。";
            var edit=_store.FestivalExchange(row,[(DanjinClassic.Jar,count,(int?)slot)]);
            if (edit==null || edit.FestivalCost!=null) return null;
            reason="奖励未保存，请检查活动状态后重试。";
            var results=RollClassicJars(count);
            if (results.Length!=count) return null;
            var letters=new List<Letter>(count*2);
            foreach (var pair in results)
            {
                if (GradeCode(pair.Grade)==0) return null;
                foreach (var gift in new[]{pair.Goods,pair.Item})
                {
                    if (gift.Item<=0 || gift.Count<=0 ||
                        (DanjinClassic.Box(gift.Item) &&
                         !GiftCatalog.Contains(gift.Item))) return null;
                    letters.Add(new("土罐","土罐的袖珍罐","土罐的袖珍罐开启奖励已送达。",gift.Item,gift.Count));
                }
            }
            if (schedule!=Activities.Read().Revision || !CanUseDanjin(s)) return null;
            batch=new ClassicBatch(row.Id,revision+1,results);
            return new(current with {LastClassic=batch},edit,letters.ToArray());
        });
        if (!ok || batch==null)
        {
            await SendAsync(stream,s,1,1956,Packets.Fail(20),"danjin-jar-denied1956");
            if (s.Selected?.Id==owner.Id && CurrentPlayer(s))
                await ActivityFeedbackAsync(stream,s,"本次未消耗袖珍罐。"+reason);
            return;
        }
        // The display is built solely from the committed results, never
        // from a second run of the weighted pools. Ten rows even for single.
        var reply=new byte[176];
        reply[0]=1;
        reply[1]=mode;
        for (int i=0;i<batch.Draws.Length;i++)
        {
            var pair=batch.Draws[i];
            int pos=6+i*17;
            reply[pos]=GradeCode(pair.Grade);
            BitConverter.TryWriteBytes(reply.AsSpan(pos+1,4),checked((uint)pair.Goods.Item));
            BitConverter.TryWriteBytes(reply.AsSpan(pos+5,4),checked((uint)pair.Item.Item));
            BitConverter.TryWriteBytes(reply.AsSpan(pos+9,4),pair.Goods.Count);
            BitConverter.TryWriteBytes(reply.AsSpan(pos+13,4),pair.Item.Count);
        }
        clock.ClassicReminder=batch.Revision;
        MarkClassicReply(stream,clock);
        await SendAsync(stream,s,1,1956,reply,"danjin-jar1956");
    }

    private static byte GradeCode(string grade) => grade switch {"b"=>1,"a"=>2,"s"=>3,_=>0};
}
