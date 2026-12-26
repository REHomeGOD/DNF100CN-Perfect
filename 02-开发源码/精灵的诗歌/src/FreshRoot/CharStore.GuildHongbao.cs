#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace FreshRoot;

// Guild hongbao, ported from dof100service console-v4.2
// (LocalGuildHongbao + LocalGuildModule.Hongbao): buy the item in
// the cash shop (products 103938-103941), give 5-30 shares to the
// guild, members claim random cera shares. Rules from PVF
// etc/chn_hongbao/chn_hongbao.etc: per-character daily purchase
// cap 50000 cera, per-account daily 5 takes, 24h lifetime plus
// 24h history. Purchase spend is recorded on the character state
// (hongbao_buy day/spent) by PurchaseItem.
public sealed partial class CharStore
{
    internal static readonly Dictionary<int,(int Cera,int Percent)> HongbaoItems=new()
    {
        [490003263]=(50000,100),[490003264]=(20000,95),
        [490003265]=(10000,90),[490003266]=(5000,80)
    };
    internal const int HongbaoDailyCera=50000,HongbaoDailyTakes=5;
    private const long HongbaoLifetime=86400,HongbaoHistoryKeep=86400;

    internal static bool IsHongbaoItem(long item)=>HongbaoItems.ContainsKey((int)item);
    internal static int HongbaoSpentToday(CharRow row,DateTimeOffset now)
    {
        try
        {
            var root=JsonNode.Parse(row.StateJson)!.AsObject();
            if(root["hongbao_buy"] is JsonObject buy
                &&buy["day"]?.GetValue<int>()==GuildCN.Period(now).Day)
                return Math.Clamp(buy["spent"]?.GetValue<int>()??0,0,HongbaoDailyCera);
        }
        catch { }
        return 0;
    }
    // Called from PurchaseItem before commit: stamps today's spend
    // into the planned state, or null when the daily cap breaks.
    internal static string? HongbaoPurchaseState(CharRow row,string state,long cera,DateTimeOffset now)
    {
        int spent=HongbaoSpentToday(row,now);
        if(cera<=0||spent+cera>HongbaoDailyCera)return null;
        var root=JsonNode.Parse(state)!.AsObject();
        root["hongbao_buy"]=new JsonObject
        {
            ["day"]=GuildCN.Period(now).Day,["spent"]=spent+(int)cera
        };
        return root.ToJsonString();
    }

    internal sealed record HongbaoRow(int Id,int Item,string Sender,int Remaining,bool Finished,long ExpiresAt);
    internal sealed record HongbaoListReply(int Members,int Spent,int TakenToday,HongbaoRow[] Rows);
    internal sealed record HongbaoGiveReply(uint Error,int Id,CharRow? Row,(int Character,string Account)[] Members);
    internal sealed record HongbaoTakeReply(uint Result,int Amount,CharRow? Row);

    private static bool HongbaoLive(GuildHongbao h,long now)=>
        h.Shares-h.Takers.Length>0&&h.ExpiresAt>now;
    private static bool HongbaoClaimable(GuildHongbao h,string account,long now)=>
        HongbaoLive(h,now)&&h.Takers.All(t=>t.Account!=account);
    private int HongbaoTakenTodayLocked(string account,DateTimeOffset now)
    {
        // CN service day start (06:00 +08), matching GuildCN.Period.
        long dayStart=new DateTimeOffset(now.ToOffset(TimeSpan.FromHours(8)).Date
            .AddHours(6),TimeSpan.FromHours(8)).ToUnixTimeSeconds();
        if(now.ToUnixTimeSeconds()<dayStart)dayStart-=86400;
        return (_file.Guilds?.Groups.Values??Enumerable.Empty<GuildGroup>())
            .SelectMany(g=>g.Hongbaos??[]).SelectMany(h=>h.Takers)
            .Count(t=>t.Account==account&&t.At>=dayStart);
    }
    private (GuildBook Book,GuildGroup Group,int GuildId)? HongbaoGuildLocked(CharRow row)
    {
        if(_file.Guilds is not {} b)return null;
        int guildId=b.People.GetValueOrDefault(row.Id)?.Guild??0;
        if(guildId<=0||!b.Groups.TryGetValue(guildId,out var g))return null;
        return (b,g,guildId);
    }

    internal HongbaoListReply? GuildHongbaoList(CharRow row,DateTimeOffset now)
    {
        lock(_gate)
        {
            if(HongbaoGuildLocked(row) is not {} ctx)return null;
            long unix=now.ToUnixTimeSeconds();
            int members=ctx.Book.People.Count(p=>p.Value.Guild==ctx.GuildId);
            var rows=(ctx.Group.Hongbaos??[]).OrderByDescending(h=>h.Id)
                .Select(h=>new HongbaoRow(h.Id,h.Item,h.Sender,
                    Math.Max(0,h.Shares-h.Takers.Length),
                    !HongbaoClaimable(h,row.AccountId,unix),h.ExpiresAt)).ToArray();
            // Client blocks buying below 30 members; private-server
            // convenience reports at least 30 so small guilds can give.
            return new(Math.Max(30,members),HongbaoSpentToday(row,now),
                HongbaoTakenTodayLocked(row.AccountId,now),rows);
        }
    }
    internal (string Name,int Amount)[]? GuildHongbaoHistory(CharRow row,int id)
    {
        lock(_gate)
        {
            if(HongbaoGuildLocked(row) is not {} ctx)return null;
            var h=(ctx.Group.Hongbaos??[]).FirstOrDefault(x=>x.Id==id);
            return h?.Takers.Select(t=>(t.Name,t.Amount)).ToArray();
        }
    }
    // N1256 count for one member: claimable here, taken today.
    internal (int Claimable,int TakenToday) GuildHongbaoCount(CharRow row,DateTimeOffset now)
    {
        lock(_gate)
        {
            if(HongbaoGuildLocked(row) is not {} ctx)return (0,0);
            long unix=now.ToUnixTimeSeconds();
            return ((ctx.Group.Hongbaos??[]).Count(h=>HongbaoClaimable(h,row.AccountId,unix)),
                HongbaoTakenTodayLocked(row.AccountId,now));
        }
    }

    internal HongbaoGiveReply GuildHongbaoGive(CharRow expected,int item,int shares,DateTimeOffset now)
    {
        lock(_gate)
        {
            HongbaoGiveReply No(uint error)=>
                new(error,0,null,[]);
            int index=_file.Characters.FindIndex(c=>c.Id==expected.Id&&c.AccountId==expected.AccountId);
            if(index<0)return No(34);
            var row=_file.Characters[index];
            if(HongbaoGuildLocked(row) is not {} ctx)return No(34);
            if(!HongbaoItems.TryGetValue(item,out var tier)||shares is <5 or >30)return No(34);
            long unix=now.ToUnixTimeSeconds();
            var kept=(ctx.Group.Hongbaos??[])
                .Where(h=>h.ExpiresAt+HongbaoHistoryKeep>unix).ToList();
            if(kept.Count(h=>HongbaoLive(h,unix))>=500)return No(4);
            while(kept.Count>=500)kept.Remove(kept.First(h=>!HongbaoLive(h,unix)));
            // Consume one hongbao item from the bag in the same save.
            var slot=GetInventory(row).FirstOrDefault(i=>i.ItemId==item&&i.Count>=1);
            if(slot.ItemId!=item)return No(34);
            var root=PrepareBagRemoval(row,[(0u,slot.Slot,(long)item,1L)],out var inv);
            if(root==null)return No(34);
            string state=WithInventory(root.ToJsonString(),inv);
            var given=new GuildHongbao(Math.Max(1,ctx.Group.NextHongbaoId),item,row.Name,
                shares,tier.Cera*tier.Percent/100,unix+HongbaoLifetime,[]);
            kept.Add(given);
            var book=ctx.Book.Copy();
            book.Groups[ctx.GuildId]=ctx.Group with
            {
                Hongbaos=kept.ToArray(),NextHongbaoId=given.Id+1
            };
            var next=_file.StageRoster();
            next.Guilds=book;
            next.Characters[index]=WithGmSnapshot(row,row with{StateJson=state});
            SaveFile(next);
            var members=book.People.Where(p=>p.Value.Guild==ctx.GuildId)
                .Select(p=>(p.Key,_file.Characters.FirstOrDefault(c=>c.Id==p.Key)?.AccountId??""))
                .Where(m=>m.Item2.Length>0).ToArray();
            return new(0,given.Id,_file.Characters[index],members);
        }
    }

    internal HongbaoTakeReply GuildHongbaoTake(CharRow expected,int id,DateTimeOffset now)
    {
        lock(_gate)
        {
            int index=_file.Characters.FindIndex(c=>c.Id==expected.Id&&c.AccountId==expected.AccountId);
            if(index<0)return new(34,0,null);
            var row=_file.Characters[index];
            if(HongbaoGuildLocked(row) is not {} ctx)return new(34,0,null);
            var list=(ctx.Group.Hongbaos??[]).ToList();
            int at=list.FindIndex(h=>h.Id==id);
            if(at<0)return new(34,0,null);
            var h=list[at];
            long unix=now.ToUnixTimeSeconds();
            if(h.Takers.Any(t=>t.Account==row.AccountId)
                ||HongbaoTakenTodayLocked(row.AccountId,now)>=HongbaoDailyTakes)
                return new(34,0,null);
            if(!HongbaoLive(h,unix))return new(1,0,null);
            int left=h.Total-h.Takers.Sum(t=>t.Amount);
            int remaining=h.Shares-h.Takers.Length;
            int amount=remaining==1?left
                :RandomNumberGenerator.GetInt32(1,Math.Max(2,2*left/remaining));
            amount=Math.Clamp(amount,1,left-(remaining-1));
            list[at]=h with{Takers=[..h.Takers,
                new GuildHongbaoTaker(row.AccountId,row.Name,amount,unix)]};
            // Record the take and credit cera in the same save:
            // a crash can only lose the credit, never double-pay.
            string state=WithCera(row.StateJson,checked(GetCera(row)+amount));
            var book=ctx.Book.Copy();
            book.Groups[ctx.GuildId]=ctx.Group with{Hongbaos=list.ToArray()};
            var next=_file.StageRoster();
            next.Guilds=book;
            next.Characters[index]=WithGmSnapshot(row,row with{StateJson=state});
            SaveFile(next);
            return new(0,amount,_file.Characters[index]);
        }
    }
}
