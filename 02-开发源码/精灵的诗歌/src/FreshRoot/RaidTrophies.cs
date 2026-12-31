#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// 攻堅戰利品商店。raid.etc 終局 [CLEAR REWARD ITEM] 的 trophy_shop 與翻牌、小隊獎勵是分開的獎池，
// 抽中的是「可以用不渝之詠購買一次」的商品，週四六點換週後作廢。
internal static class RaidTrophies
{
    internal sealed record Offer(int Price,uint Item,int Count);

    // 商品 .stk 的 [need material] 都是 10308807；[instantly open] 的商品直接給 [booster info] 內容。
    internal static readonly IReadOnlyDictionary<uint,Offer> Offers=new Dictionary<uint,Offer>
    {
        [10316048]=new(500,10316048,1), // 智慧的引导史诗/神话袖珍罐
        [10316253]=new(100,10305821,45),[10316254]=new(100,10305821,50),[10316255]=new(100,10305821,55),
        [10316256]=new(100,3330,450),[10316257]=new(100,3330,500),[10316258]=new(100,3330,550),
        [10316259]=new(100,10305821,50),[10316260]=new(100,10305821,60),[10316261]=new(100,10305821,70),
        [10316262]=new(100,3330,500),[10316263]=new(100,3330,600),[10316264]=new(100,3330,700),
        [10316265]=new(100,10312874,60),[10316266]=new(100,10312874,70),[10316267]=new(100,10312874,80),
        [490018248]=new(100,10312874,80),[490018249]=new(100,10312874,90),[490018250]=new(100,10312874,100),
        [490018474]=new(300,490018252,6),[490018475]=new(300,490018252,7),[490018476]=new(300,490018252,8),
        [490021449]=new(100,10312874,70),[490021450]=new(100,10312874,85),[490021451]=new(100,10312874,100)
    };

    // 權重照原表；商品 0 是原表的 -1（沒有抽中）。
    private static readonly (int Weight,uint Sku)[] Prey=[(8000,0),(333,10316259),(333,10316260),(333,10316261),
        (333,10316262),(333,10316263),(333,10316264)];
    private static readonly (int Weight,uint Sku)[] War=[(8000,0),(333,10316253),(333,10316254),(333,10316255),
        (333,10316256),(333,10316257),(333,10316258)];
    private static readonly (int Weight,uint Sku)[] Sirocco=[(7900,0),(100,10316048),(667,10316265),(667,10316266),(667,10316267)];
    private static readonly (int Weight,uint Sku)[] SiroccoHard=[(6900,0),(100,10316048),(667,490018248),(667,490018249),
        (667,490018250),(400,490018474),(400,490018475),(200,490018476)];
    private static readonly (int Weight,uint Sku)[] Ozma=[(7900,0),(100,10316048),(667,490021449),(667,490021450),(667,490021451)];

    internal static (int Weight,uint Sku)[]? Pool(uint dungeon) => dungeon switch
    {
        5003 => Prey,
        291100339 or 291100364 => War,
        >=100000269 and <=100000271 => Sirocco,
        >=100000367 and <=100000369 => SiroccoHard,
        _ when OzmaRun.Phase2Throne.Contains(dungeon) => Ozma,
        _ => null
    };

    internal static uint Pick((int Weight,uint Sku)[] pool,int roll)
    {
        foreach (var (weight,sku) in pool)
        {
            if (roll<weight) return sku;
            roll-=weight;
        }
        throw new ArgumentOutOfRangeException(nameof(roll));
    }

    internal static uint Draw(uint dungeon) => Pool(dungeon) is {} pool
        ? Pick(pool,RandomNumberGenerator.GetInt32(pool.Sum(p=>p.Weight))) : 0;
}

public sealed partial class CharStore
{
    private const string TrophyKey="raid_trophies";
    private const int TrophyRows=256;

    private static List<uint> TrophyList(JsonObject root,string week)
    {
        if (root[TrophyKey] is not JsonObject saved || saved["week"]?.GetValue<string>()!=week ||
            saved["items"] is not JsonArray items) return [];
        return items.Select(i=>i!.GetValue<uint>()).ToList();
    }

    private static void SaveTrophies(JsonObject root,string week,List<uint> items)
    {
        if (items.Count==0) { root.Remove(TrophyKey); return; }
        root[TrophyKey]=new JsonObject
        {
            ["week"]=week,
            ["items"]=new JsonArray(items.Select(i=>(JsonNode)JsonValue.Create(i)).ToArray())
        };
    }

    // 只由終局翻牌的同一次存檔呼叫。重送、斷線補存都在更早回傳，不會重抽。
    private static void AddRaidTrophy(JsonObject root,uint dungeon,DateTimeOffset now,uint? chosen=null)
    {
        uint sku=chosen ?? RaidTrophies.Draw(dungeon);
        if (sku==0) return;
        string week=DungeonCountsWeek(now);
        var items=TrophyList(root,week);
        if (items.Count>=TrophyRows) return;
        items.Add(sku);
        SaveTrophies(root,week,items);
    }

    internal static uint[] RaidTrophyList(CharRow row,DateTimeOffset now) =>
        !row.StateJson.Contains(TrophyKey,StringComparison.Ordinal) ? [] :
            TrophyList(JsonNode.Parse(row.StateJson)!.AsObject(),DungeonCountsWeek(now)).ToArray();

    // 先扣帳號共用的不渝之詠，不足再扣背包舊道具。扣款、發貨、移除商品同一次存檔。
    internal CharRow? BuyRaidTrophy(CharRow row,int index,uint sku,DateTimeOffset now,out byte error)
    {
        error=3;
        if (PostgresUp || !RaidTrophies.Offers.TryGetValue(sku,out var offer)) return null;
        lock (_gate)
        {
            if (!_file.Characters.Contains(row)) return null;
            string week=DungeonCountsWeek(now);
            var list=TrophyList(JsonNode.Parse(row.StateJson)!.AsObject(),week);
            if (index<0 || index>=list.Count || list[index]!=sku) return null;
            var account=AdventureData(row.AccountId);
            int wallet=Math.Min(Math.Max(0,account.Materials.Undying),offer.Price);
            var lines=new List<(uint Reason,int Slot,long TemplateId,long Count)>();
            if (wallet<offer.Price && !PlanLandMaterial(row,(int)SongId,offer.Price-wallet,lines))
            {
                error=0x11;
                return null;
            }
            JsonObject? root;
            List<(int Slot,long ItemId,long Count)> bag;
            if (lines.Count!=0) root=PrepareBagRemoval(row,lines,out bag);
            else { bag=GetInventory(row); root=JsonNode.Parse(row.StateJson)!.AsObject(); }
            if (root==null || !PlaceGrant(row,ref root,bag,offer.Item,offer.Count,out var gain) || LockedInBag(row,gain.Slot))
            {
                error=4;
                return null;
            }
            list.RemoveAt(index);
            SaveTrophies(root,week,list);
            if (WriteReceivedItems(row,root.ToJsonString(),bag,newGrant:true) is not {} state) return null;
            return CommitTeamAndCharacter(row,account with
                {Materials=account.Materials with {Undying=account.Materials.Undying-wallet}},state,row.Level);
        }
    }

    internal static string RaidTrophySelfTest()
    {
        int checks=0;
        var failed=new List<string>();
        void Check(bool ok,string name) { checks++; if(!ok) failed.Add(name); }
        foreach (uint dungeon in new uint[]{5003,291100339,291100364,100000269,100000367,OzmaRun.Phase2Throne.First()})
        {
            var pool=RaidTrophies.Pool(dungeon)!;
            Check(pool.Skip(1).All(p=>RaidTrophies.Offers.ContainsKey(p.Sku)) && pool[0].Sku==0,$"pool-{dungeon}");
            int total=pool.Sum(p=>p.Weight);
            Check(total is 9998 or 10001,$"weight-{dungeon}-{total}");
            Check(RaidTrophies.Pick(pool,0)==0 && RaidTrophies.Pick(pool,total-1)==pool[^1].Sku &&
                RaidTrophies.Pick(pool,pool[0].Weight)==pool[1].Sku,$"edges-{dungeon}");
        }
        Check(RaidTrophies.Pool(100000001)==null && RaidTrophies.Draw(100000001)==0,"other-dungeon");
        // 原表是週四刪除。背包的週戳記為多種道具共用，列入會連玩家原有的罐子一起清掉，所以不列。
        Check(LegacyJars.Handles(10316048) && !SpecialWeekly(10316048),"jar");
        string dir=Path.Combine(Path.GetTempPath(),"raid-trophy-selftest-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store=new CharStore(new AppConfig(),new FileLog(dir),dir);
            store.CreateAccount("one","p");
            var row=store.CreateCharacter("one","trophy",0,0)!;
            var now=DateTimeOffset.UtcNow;
            CharRow Put(params uint[] skus)
            {
                var root=JsonNode.Parse(row.StateJson)!.AsObject();
                root.Remove(TrophyKey);
                foreach (uint sku in skus) AddRaidTrophy(root,5003,now,sku);
                return row=store.CommitCharacterState(row,root.ToJsonString())!;
            }
            void Wallet(int songs)
            {
                var data=store.AdventureData("one");
                store._file.AdventureAccounts["one"]=data with {Materials=data.Materials with {Undying=songs}};
            }
            int Songs()=>store.AdventureData("one").Materials.Undying;
            Put(10316253,10316256);
            Check(RaidTrophyList(row,now).SequenceEqual(new uint[]{10316253,10316256}),"list");
            Check(RaidTrophyList(row,now.AddDays(7)).Length==0,"next-week");
            Wallet(99);
            Check(store.BuyRaidTrophy(row,0,10316253,now,out byte poor)==null && poor==0x11 && Songs()==99,"poor");
            Wallet(250);
            Check(store.BuyRaidTrophy(row,0,10316256,now,out _)==null && Songs()==250,"wrong-row");
            Check(store.BuyRaidTrophy(row,2,10316253,now,out _)==null,"wrong-index");
            var bought=store.BuyRaidTrophy(row,0,10316253,now,out _);
            Check(bought!=null && Songs()==150 && RaidTrophyList(bought,now).SequenceEqual(new uint[]{10316256}) &&
                GetInventory(bought).Where(i=>i.ItemId==10305821).Sum(i=>i.Count)==45,"buy");
            Check(store.BuyRaidTrophy(row,0,10316253,now,out _)==null && Songs()==150,"stale-row");
            if (bought!=null) row=bought;
            // 帳號 150，背包 400：罐子 500，先扣完帳號再扣背包 350。
            int slot=CategoryRange(SongId).Start;
            var with=GetInventory(row);
            with.RemoveAll(i=>i.Slot==slot);
            with.Add((slot,SongId,400));
            row=store.CommitCharacterState(row,WithInventory(row.StateJson,with))!;
            Put(10316048);
            var jar=store.BuyRaidTrophy(row,0,10316048,now,out _);
            Check(jar!=null && Songs()==0 && GetInventory(jar).Where(i=>i.ItemId==SongId).Sum(i=>i.Count)==50 &&
                GetInventory(jar).Count(i=>i.ItemId==10316048)==1 && RaidTrophyList(jar,now).Length==0,"mixed-payment");
            // 每一項商品都實際買一次。
            int bad=0;
            foreach (var (sku,offer) in RaidTrophies.Offers)
            {
                row=store.CommitCharacterState(row=store.ListCharacters("one").First(c=>c.Id==row.Id),
                    WithInventory(row.StateJson,[]))!;
                Put(sku);
                Wallet(offer.Price);
                var got=store.BuyRaidTrophy(row,0,sku,now,out _);
                if (got==null || Songs()!=0 || GetInventory(got).Where(i=>i.ItemId==offer.Item).Sum(i=>i.Count)!=offer.Count) bad++;
                else row=got;
            }
            Check(bad==0,$"every-offer-bad{bad}");
            // 袖珍罐：抽到的都要是可用的 100 級裝備。
            int empty=0;
            for (int i=0;i<200;i++)
                if (LegacyJars.Draw(10316048,100) is var (item,kind,_) && (item<=0 || kind!=0 || EquipmentMetadata.WornSlot(item)<0)) empty++;
            Check(empty==0,$"jar-draw-bad{empty}");

            // 強化碎裝返還史詩碎片。
            uint epic=450004, piece=EpicPieceCN.Material(epic);
            row=store.ListCharacters("one").First(c=>c.Id==row.Id);
            long before=store.EpicPieceBalance("one",piece);
            var broken=store.CommitBrokenEpic(row,row.StateJson.Insert(1,"\"trophy_test\":1,"),epic);
            long gained=store.EpicPieceBalance("one",piece)-before;
            Check(piece!=0 && broken!=null && gained is >=90 and <=110,$"broken-epic-{gained}");
            Check(store.CommitBrokenEpic(row,row.StateJson,epic)==null && store.EpicPieceBalance("one",piece)==before+gained,"broken-stale");
        }
        finally { Directory.Delete(dir,true); }
        return failed.Count==0 ? $"raid-trophy-selftest PASS checks={checks}" : "raid-trophy-selftest FAIL "+string.Join(",",failed);
    }

    // disjoint.etc [epicpiece disjoint result]：和分解相同，每件 90～110 片，和碎裝同一次存檔。
    private CharRow? CommitBrokenEpic(CharRow row,string state,long equipment)
    {
        uint material=EpicPieceCN.Material(equipment);
        if (PostgresUp || material==0) return CommitCharacterState(row,state);
        lock (_gate)
        {
            var data=AdventureData(row.AccountId);
            var next=new Dictionary<uint,long>(data.EpicPieces ?? new());
            long held=next.GetValueOrDefault(material);
            int added=Random.Shared.Next(90,111);
            if (held<0 || held>long.MaxValue-added) return CommitCharacterState(row,state);
            next[material]=held+added;
            return CommitTeamAndCharacter(row,data with {EpicPieces=next},state,row.Level);
        }
    }
}

public sealed partial class GameServer
{
    // N1787（021DCC70）：U16 數量，後面每項 U32 商品號。空清單用來清掉換週前的舊畫面。
    private async Task SendRaidTrophiesAsync(Stream stream,GameSession s,bool force=false)
    {
        if (_store.PostgresUp || s.Selected is not {} row) return;
        var list=CharStore.RaidTrophyList(row,DateTimeOffset.UtcNow);
        if (list.Length==0 && !s.TrophiesShown && !force) return;
        s.TrophiesShown=list.Length!=0;
        var body=new List<byte>(2+4*list.Length);
        Wire.PutU16(body,(ushort)list.Length);
        foreach (uint sku in list) Wire.PutU32(body,sku);
        await SendAsync(stream,s,0,1787,body.ToArray(),"raid-trophies1787");
    }

    // C1737（0447B88A）：U16 清單位置、U32 商品號。
    private async Task BuyRaidTrophyAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        byte error=3;
        CharRow? bought=null;
        if (before!=null && CurrentPlayer(s) && s.Phase=="Town" && body.Length>=6 &&
            body.AsSpan(6).IndexOfAnyExcept((byte)0)<0 && !GoodsReplay(s,before.Id,1737,body))
            bought=_store.BuyRaidTrophy(before,BitConverter.ToUInt16(body,0),BitConverter.ToUInt32(body,2),
                DateTimeOffset.UtcNow,out error);
        if (bought==null)
        {
            await SendAsync(stream,s,1,1737,Packets.Fail(error),"raid-trophy-denied1737");
            await SendRaidTrophiesAsync(stream,s,true);
            return;
        }
        GoodsReplay(s,before!.Id,1737,body,true);
        ApplyTicketRow(s,bought);
        await SendCraftChangesAsync(stream,s,before);
        await SyncRaidSongsAsync(stream,s);
        await SendRaidTrophiesAsync(stream,s,true);
        await SendAsync(stream,s,1,1737,Packets.Ack(),"raid-trophy-bought1737");
    }
}
