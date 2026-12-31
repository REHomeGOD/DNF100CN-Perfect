#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class CharStore
{
    // etc/guilddungeoncompound.etc 给出每份材料的升档系数。没有单独的档内权重，
    // 单机在本版有索引、允许合成的同档物品间等权抽取。8 个未登记旧勋章不入池。
    private static readonly ILookup<int,long> GuildGemPools=Enumerable.Range(90000,124)
        .Select(i=>(long)i).Where(i=>GuildCompoundTableCN.Grade(829,i)>=0)
        .ToLookup(i=>GuildCompoundTableCN.Grade(829,i));
    private static readonly ILookup<int,long> GuildMedalPools=Enumerable.Range(100380017,47)
        .Select(i=>(long)i).ToLookup(i=>GuildCompoundTableCN.Grade(858,i));

    // 职业勋章只认本次规则已授权的编号，同为传说档。放入任意一枚职业勋章时，
    // 结果从职业勋章中抽取。只放公会勋章时仍用原来的公会勋章池，两边概率互不影响。
    private static bool CareerMedal(long item)=>GuildCompoundTableCN.CareerMedal(item);
    private static readonly Lazy<long[]> CareerMedals=new(()=>
        ModCatalog.Data.Flags?.Keys.Where(CareerMedal).OrderBy(i=>i).ToArray()??[]);

    internal static long[] MedalResults(bool gem,int tier,bool career)=>
        career&&!gem&&tier==GuildCompoundTableCN.CareerGrade?CareerMedals.Value:
        (gem?GuildGemPools:GuildMedalPools)[tier].ToArray();

    internal CharRow? CompoundGuildGoods(CharRow row,ushort op,int count,int grade,int[] slots,
        out int product,out string error)
    {
        product=0;
        error="请先加入公会，在公会大厅操作。";
        if(PostgresUp||op is not (829 or 858))return null;
        lock(_gate)
        {
            if(GuildFor(row,DateTimeOffset.UtcNow)==null)return null;
            bool gem=op==829;
            var bag=GetMedals(row);
            error=gem?"请选同品级的普通守护珠，检查格号和数量。":
                "请选同品级、未强化且未镶嵌的普通勋章，每格一件。";
            if(!GuildCompoundTableCN.TryMaterials(op,grade,count,slots,bag,out var rule))return null;
            bool career=false;
            foreach(var group in slots.Where(i=>i>=0).GroupBy(i=>i))
            {
                var selected=bag.Single(m=>m.Slot==group.Key);
                bool mod=CareerMedal(selected.Item);
                if(!MedalDaphne.Dedicated(selected.Item)||ModCatalog.HiddenFlag(selected.Item)||
                    !mod&&ModCatalog.Flag(selected.Item)!=null)return null;
                career|=mod;
                bag.Remove(selected);
                int cost=group.Count();
                if(selected.Count>cost)bag.Add(selected with {Count=selected.Count-cost});
            }
            // 先检查每一种可能结果能否入包，避免满包时按空格情况改变抽取概率。
            bool Fits(long item)=>MedalSlot(bag,item)>=0||gem&&bag.Any(m=>m.Slot>=56&&m.Item==item&&
                m.Count is >0 and <MedalDaphne.GuildGemLimit&&m.Gems==""&&m.Upgrade==0);
            error=gem?"请给合成结果留一个守护珠格。":"请给合成结果留一个勋章格。";
            if(rule.Product<10000&&!MedalResults(gem,grade,career).All(Fits)||rule.Product>0&&!MedalResults(gem,rule.NextGrade,career).All(Fits))
                return null;
            int tier=RandomNumberGenerator.GetInt32(10000)<rule.Product?rule.NextGrade:grade;
            var pool=MedalResults(gem,tier,career);
            if(pool.Length==0)return null;
            long item=pool[RandomNumberGenerator.GetInt32(pool.Length)];
            if(!MedalDaphne.Dedicated(item)||ModCatalog.HiddenFlag(item)||
                CareerMedal(item)!=(career&&tier==GuildCompoundTableCN.CareerGrade))return null;
            if(gem)
            {
                if(!TryPlaceMedalGem(bag,item,1,out _,out _,out _))return null;
            }
            else
            {
                int slot=MedalSlot(bag,item);
                if(slot is <0 or >=56)return null;
                bag.Add(new(slot,item,1));
            }
            error="物品已变化，请重新打开合成窗口。";
            var state=WithMedals(row.StateJson,bag);
            if(!GetMedals(row with {StateJson=state}).SequenceEqual(bag))return null;
            var saved=CommitCharacterState(row,state);
            if(saved!=null)product=(int)item;
            return saved;
        }
    }
}

public sealed partial class GameServer
{
    // 01D68976 / 01D66049：前 13 字节后为数量、品级、四个列表 38 格号，空格填 -1。
    // 03007F60 / 03007D30：成功时结果窗只读一个 u32 产物编号，实际列表另发 N13。
    private async Task GuildCompoundAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        string error="请在公会大厅的守护精灵处重新选择材料。";
        if(CurrentPlayer(s)&&s.Selected is {} row&&GuildHall(s)&&s.SpecialRunKind==0&&
            s.SpecialRunPartyId==0&&!IsAnyRaidChannel(s)&&body.Length==37)
        {
            byte[] request=body[13..];
            if(GoodsReplay(s,row.Id,op,request))
            {
                await SendAsync(stream,s,1,op,Packets.Fail(1),"guild-compound-repeat");
                return;
            }
            int count=BitConverter.ToInt32(request),grade=BitConverter.ToInt32(request,4);
            var slots=new int[4];
            for(int i=0;i<4;i++)slots[i]=BitConverter.ToInt32(request,8+i*4);
            if(_store.CompoundGuildGoods(row,op,count,grade,slots,out int product,out error) is {} after)
            {
                GoodsReplay(s,row.Id,op,request,true);
                ApplyTicketRow(s,after);
                await SendAsync(stream,s,1,op,Packets.Ack(BitConverter.GetBytes(product)),"guild-compound");
                await SendAsync(stream,s,0,13,MedalInventory(after),"guild-compound-bag13");
                return;
            }
        }
        await SendAsync(stream,s,1,op,Packets.Fail(1),"guild-compound-rejected");
        if(CurrentPlayer(s))await ActivityFeedbackAsync(stream,s,error+"材料已保留。");
    }
}
