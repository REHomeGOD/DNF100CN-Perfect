#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace FreshRoot;

// 黑钻售货机（普通 NPC 80、高级 NPC 112、徽章 NPC 81）。DNF.exe 0x43bdb90 投币时发 C215：
// NPC 與機台編號寫死在客戶端 0x372ca2e：80→1、81/88→2、112→3。
// 9051→4（寵物蛋）、9052→5（寵物寶珠）、9053→6（下架禮包）由登入器外掛 DnfVending 補上；沒有外掛時送出的編號無效，不扣幣。
// [U32 机台编号][U32 次数，固定 1][U16 硬币所在格]，编号对应 etc/vendingmachine.lst。
// ACK215（0x302f2c0）：[1][U16 硬币格][U32 剩余硬币][U32 奖品][U32 数量]
// [U32 0][U32 0][U16 行数]{[U8 容器][153B row]}，寵物蛋的容器是 7。各行数量是绝对值，客户端动画
// 结束后才显示获得提示，因此紧接着发送 N14 校正背包不会重复入账。
internal static partial class BlackDiamondVending
{
    internal sealed record Prize(uint Item,int Weight,int Count,int Days=0,int Tier=0,int Jobs=0);
    internal sealed record Machine(string Name,uint Coin,int Cost,Prize[] Prizes)
    {
        // 禮包機只抽目前職業能用的；各級別總機率固定，不受該職業有幾種禮包影響。
        internal Machine For(int job)
        {
            if(Prizes[0].Jobs==0) return this;
            var fit=Prizes.Where(p=>(p.Jobs>>job&1)!=0).ToArray();
            var count=fit.GroupBy(p=>p.Tier).ToDictionary(g=>g.Key,g=>g.Count());
            return this with { Prizes=fit.Select(p=>p with { Weight=GiftTierWeights[p.Tier]/count[p.Tier] }).ToArray() };
        }
    }
    // 普通 70%、稀有 25%、神器 5%。
    internal static readonly int[] GiftTierWeights=[70_000_000,25_000_000,5_000_000];

    internal static readonly Dictionary<uint,Machine> Machines;
    private static readonly HashSet<uint> PlatinumSet;
    internal static readonly Dictionary<long,CN100.Mods.ModRules.Bead> Beads;

    // 獎池資料在另一個 partial 檔，欄位初始化順序不保證，統一等到靜態建構時組合。
    static BlackDiamondVending()
    {
      PlatinumSet=[..PlatinumEmblems];
      Beads=BeadRows.Chunk(5).ToDictionary(b=>(long)b[0],b=>new CN100.Mods.ModRules.Bead((uint)b[1],b[2],0,b[3]));
      Machines=new()
      {
        [1]=new("黑钻售货机",490985050,1,
            GateMaterials.SelectMany(i=>new[]{5,10,20}.Select(n=>new Prize(i,1000,n))).ToArray()),
        [2]=new("徽章黑钻售货机",490985050,2,
            Emblems(EmblemFirst,EmblemDualFirst-1,75_000_000)
                .Concat(Emblems(EmblemDualFirst,EmblemLast,20_000_000))
                .Concat(PlatinumEmblems.Select(i=>new Prize(i,5_000_000/PlatinumEmblems.Length,1))).ToArray()),
        [3]=new("高级黑钻售货机",490985050,2,
            AmplifyTickets.Select(t=>new Prize(t.Item,t.Weight,1))
                .Concat(BeadRows.Chunk(5).Select(b=>new Prize((uint)b[0],BeadWeights[b[4]],1))).ToArray()),
        [4]=new("宠物蛋黑钻售货机",490985050,2,Weighted(PetEggRows)),
        [5]=new("宠物宝珠黑钻售货机",490985050,2,Weighted(PetBeadRows)),
        [6]=new("典藏礼包黑钻售货机",490985050,100,
            GiftRows.Chunk(3).Select(r=>new Prize((uint)r[0],1,1,0,r[1],r[2])).ToArray()),
      };
    }

    private static Prize[] Weighted(int[] rows)=>
        rows.Chunk(2).Select(r=>new Prize((uint)r[0],r[1],1)).ToArray();

    private static IEnumerable<Prize> Emblems(uint first,uint last,int share)
    {
        int n=(int)(last-first)+1;
        for(uint i=first;i<=last;i++) yield return new(i,share/n,1);
    }

    internal static bool IsEmblem(long item)=>item is >=EmblemFirst and <=EmblemLast ||
        item is >0 and <=uint.MaxValue && PlatinumSet.Contains((uint)item);

    // 獎品的背包分欄，取自各 STK 的 [stackable type]；其他物品回傳 null。
    internal static (int Start,int End)? BagTab(long item)
    {
        if(IsEmblem(item)) return (289,344);
        if(Beads.ContainsKey(item) || PetBeads.Rules.Value.ContainsKey(item)) return (65,120);
        if(item is <=0 or >uint.MaxValue || Array.IndexOf(GateMaterials,(uint)item)<0) return null;
        return QuestGates.Contains((uint)item) ? (177,232) : (121,176);
    }

    internal static bool TryParse(byte[] body,out uint machine,out ushort slot)
    {
        machine=0;slot=0;
        if(body==null || body.Length!=10 || BitConverter.ToUInt32(body,4)!=1) return false;
        machine=BitConverter.ToUInt32(body,0);
        slot=BitConverter.ToUInt16(body,8);
        return true;
    }

    internal static Prize Pick(Machine machine,long roll)
    {
        foreach(var prize in machine.Prizes)
        {
            if(roll<prize.Weight) return prize;
            roll-=prize.Weight;
        }
        throw new ArgumentOutOfRangeException(nameof(roll));
    }

    internal static int TotalWeight(Machine machine) => machine.Prizes.Sum(p=>p.Weight);

    internal static byte[] Ack(ushort coinSlot,long left,Prize prize,int slot,long total,PetItem? pet=null)
    {
        var ack=new List<byte>{1};
        Wire.PutU16(ack,coinSlot);
        Wire.PutU32(ack,checked((uint)left));
        Wire.PutU32(ack,prize.Item);
        Wire.PutU32(ack,(uint)prize.Count);
        Wire.PutU32(ack,0);
        Wire.PutU32(ack,0);
        Wire.PutU16(ack,1);
        ack.Add(pet==null ? (byte)0 : (byte)7);
        ack.AddRange(pet==null ? Packets.UpdateItem14(slot,prize.Item,total).AsSpan(3).ToArray() : PetInventory.Core(pet));
        return ack.ToArray();
    }
}

public sealed partial class CharStore
{
    internal sealed record VendingResult(CharRow Row,int Slot,long Total,long CoinLeft,PetItem? Pet=null);

    // 扣硬币和放入奖品在同一次存档完成，任何一步失败都不扣币。
    internal VendingResult? DrawVending(CharRow row,BlackDiamondVending.Machine machine,ushort coinSlot,
        BlackDiamondVending.Prize prize,DateTimeOffset now)
    {
        if(PostgresUp || row.Level<1) return null;
        int need=machine.Cost;
        var lines=new List<(uint,int,long,long)>();
        // 先用客户端投入的那一格，不足时再从其他未锁定的格子补足。
        foreach(var coin in GetInventory(row).Where(i=>i.ItemId==machine.Coin && i.Count>0)
            .OrderBy(i=>i.Slot==coinSlot ? 0 : 1).ThenBy(i=>i.Slot))
        {
            if(need==0) break;
            if(LockedInBag(row,coin.Slot)) continue;
            long take=Math.Min(need,coin.Count);
            lines.Add((0,coin.Slot,coin.ItemId,take));
            need-=(int)take;
        }
        if(need!=0) return null;
        var root=PrepareBagRemoval(row,lines,out var bag);
        if(root==null) return null;
        if(IsPetTabItem(prize.Item))
        {
            // 寵物蛋放進寵物欄，寵物欄滿了就整筆取消。
            var planned=PlanPetTabItem(root.ToJsonString(),row,prize.Item,prize.Count,out var egg);
            var paid=planned==null ? null : WriteReceivedItems(row,planned,bag,newGrant:true);
            var saved=paid==null ? null : CommitCharacterState(row,paid);
            return saved==null ? null : new(saved,egg.Slot,egg.Count,CoinIn(saved),
                PetInventory.Read(saved).Single(p=>p.Slot==egg.Slot));
        }
        bool gear=EquipmentMetadata.WornSlot(prize.Item)>=0;
        if(!PlaceInBag(row,bag,prize.Item,prize.Count,out var placed,gear:gear,
            emblem:BlackDiamondVending.IsEmblem(prize.Item))) return null;
        var state=WriteReceivedItems(row,root.ToJsonString(),bag,newGrant:true);
        if(state==null) return null;
        if(gear && prize.Days>0)
        {
            var craft=GetCraftState(row with { StateJson=state });
            craft[placed.Slot]=new CraftState(prize.Item,GrowthUntil:now.AddDays(prize.Days).ToUnixTimeSeconds());
            state=WithCraftState(state,craft);
        }
        var next=CommitCharacterState(row,state);
        return next==null ? null : new(next,placed.Slot,placed.Count,CoinIn(next));

        long CoinIn(CharRow saved)=>
            GetInventory(saved).Where(i=>i.Slot==coinSlot && i.ItemId==machine.Coin).Sum(i=>i.Count);
    }
}

public sealed partial class GameServer
{
    private async Task HandleBlackDiamondVendingAsync(Stream stream,GameSession s,byte[] body)
    {
        var row=s.Selected;
        BlackDiamondVending.Machine? machine=null;
        bool ready=BlackDiamondVending.TryParse(body,out uint number,out ushort coinSlot) &&
            BlackDiamondVending.Machines.TryGetValue(number,out machine) &&
            row!=null && CurrentPlayer(s) && s.Phase=="Town" &&
            !GoodsReplay(s,row.Id,215,body);
        BlackDiamondVending.Prize? prize=null;
        CharStore.VendingResult? result=null;
        if(ready) machine=machine!.For(row!.Job);
        if(ready && machine!.Prizes.Length>0)
        {
            prize=BlackDiamondVending.Pick(machine!,RandomNumberGenerator.GetInt32(BlackDiamondVending.TotalWeight(machine!)));
            result=_store.DrawVending(row!,machine!,coinSlot,prize,DateTimeOffset.UtcNow);
        }
        if(result==null)
        {
            await SendAsync(stream,s,1,215,Packets.Fail(20),"vending-rejected215");
            if(row!=null && CurrentPlayer(s))
                await ActivityFeedbackAsync(stream,s,machine==null ? "这台售货机目前没有开放，硬币已保留。"
                    : $"{machine.Name} · 请在城镇准备{machine.Cost}枚未锁定的典藏兑换币，并给背包或宠物栏留出空位，硬币已保留。");
            _log.Write($"DIAG vending-rejected char={row?.Id} machine={number} slot={coinSlot} body={Convert.ToHexString(body)}");
            return;
        }
        GoodsReplay(s,result.Row.Id,215,body,true);
        ApplyTicketRow(s,result.Row);
        await SendAsync(stream,s,1,215,
            BlackDiamondVending.Ack(coinSlot,result.CoinLeft,prize!,result.Slot,result.Total,result.Pet),"vending215");
        await SendQuestInventoryChangesAsync(stream,s,row!,result.Row);
        if(result.Pet!=null) await SendPetsAsync(stream,s);
        _log.Write($"DIAG vending-ok char={row!.Id} machine={number} coin={coinSlot} left={result.CoinLeft} reward={result.Slot}:{prize!.Item}x{prize.Count}");
    }
}
