#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// 裝扮預設。規則依 1.3：每個角色 2～6 個櫥窗，擴展券每張加一個，套用時整套對調。
// C1585 改名、C1586 套用、C1587 對調順序；N1585 全部清單、N1587 目前穿戴的一套。
public sealed partial class CharStore
{
    internal const long WardrobeWindowTicket = 490704493;
    private const string WindowKey = "avatar_presets";
    private const int MaxWindows = 6;

    // 以款式、期限、取得時間、屬性認定同一件。染色與孔位只在有多件相同時用來挑選，
    // 之後再染色或鑲嵌不會讓預設失效。
    private sealed record PieceRef(int Part,uint Item,int Period,long Started,int Ability,ushort Tint,string Sockets)
    {
        internal bool Same(PieceRef o)=>Part==o.Part && Item==o.Item && Period==o.Period &&
            Started==o.Started && Ability==o.Ability;
    }
    private sealed record Window(byte Id,string Name,PieceRef[] Items);
    private sealed record Wardrobe(byte Active,Window[] Order,long LastExpand);
    internal sealed record AppliedWindow(CharRow Row,int[] Actors,bool Switched);

    private static Wardrobe BaseWindows()=>new(0,[new(0,"",[]),new(1,"",[])],0);

    private static bool WindowName(string? name)=>name is {Length:<=8} &&
        !name.Any(c=>char.IsControl(c) || char.IsSurrogate(c) || c is '\u2028' or '\u2029');

    private static Wardrobe? ReadWindows(CharRow row)
    {
        try
        {
            if (!ReadState(row.StateJson).RootElement.TryGetProperty(WindowKey,out var data)) return BaseWindows();
            var w=data.Deserialize<Wardrobe>();
            if (w?.Order is not {Length:>=2 and <=MaxWindows} list || w.Active>=list.Length ||
                list.Any(v=>v==null || v.Id>=list.Length || !WindowName(v.Name) || v.Items is not {Length:<=12} ||
                    v.Items.Any(x=>x==null || x.Item is 0 or uint.MaxValue || ActorSlotForEquipSlot(x.Part) is <0 or >11 ||
                        AvatarWornSlot(x.Item)!=x.Part && !(x.Part==24 && AvatarWornSlot(x.Item)==9)) ||
                    v.Items.Select(i=>i.Part).Distinct().Count()!=v.Items.Length) ||
                list.Select(v=>v.Id).Distinct().Count()!=list.Length) return null;
            return w;
        }
        catch (JsonException) { return null; }
    }

    private static string PutWindows(string state,Wardrobe w)
    {
        var root=JsonNode.Parse(state)!.AsObject();
        root[WindowKey]=JsonSerializer.SerializeToNode(w);
        return root.ToJsonString();
    }

    // 已開的櫥窗加上背包裡還沒用的券，不能超過 6 個。
    internal static string? AvatarWindowLimit(CharRow row,int requested)
    {
        if (ReadWindows(row) is not {} w) return "无法读取装扮预设，未扣点券。";
        long room=MaxWindows-w.Order.Length-GetInventory(row).Where(i=>i.ItemId==WardrobeWindowTicket).Sum(i=>i.Count);
        return requested>=1 && requested<=room ? null : "每个角色最多拥有6个装扮预设橱窗，请先检查已开橱窗和背包里的扩展券。";
    }

    internal CharRow? ExpandAvatarWindow(CharRow row,ushort slot,out string reason)
    {
        reason="请检查装扮预设橱窗扩展券的栏位和锁定状态。";
        if (ReadWindows(row) is not {} w || !AllowedBagPosition(row,WardrobeWindowTicket,slot) || LockedInBag(row,slot)) return null;
        var now=DateTimeOffset.UtcNow;
        reason="装扮预设橱窗已达到6个。";
        if (w.Order.Length>=MaxWindows) return null;
        reason="装扮预设橱窗扩展券每5秒可使用一次。";
        if (now.ToUnixTimeMilliseconds()-w.LastExpand is >=0 and <5000) return null;
        reason="装扮预设橱窗没有保存成功。";
        var root=PrepareBagRemoval(row,[(0u,slot,WardrobeWindowTicket,1L)],out var bag);
        if (root==null || WriteDebitedInventory(row,root,bag,now) is not {} state) return null;
        return CommitCharacterState(row,PutWindows(state,w with {
            Order=[..w.Order,new((byte)w.Order.Length,"",[])],LastExpand=now.ToUnixTimeMilliseconds()}));
    }

    internal CharRow? RenameAvatarWindow(CharRow row,byte id,string name)
    {
        if (ReadWindows(row) is not {} w || id>=w.Order.Length || !WindowName(name)) return null;
        int at=Array.FindIndex(w.Order,x=>x.Id==id);
        w.Order[at]=w.Order[at] with {Name=name};
        return CommitCharacterState(row,PutWindows(row.StateJson,w));
    }

    internal CharRow? SwapAvatarWindows(CharRow row,byte first,byte second)
    {
        if (ReadWindows(row) is not {} w || first>=w.Order.Length || second>=w.Order.Length || first==second) return null;
        (w.Order[first],w.Order[second])=(w.Order[second],w.Order[first]);
        return CommitCharacterState(row,PutWindows(row.StateJson,w));
    }

    private static string SocketText(Dictionary<int,AvatarSocket> sockets,int key,long item)=>
        sockets.TryGetValue(key,out var own) && own.Item==item ? Convert.ToHexString(own.Wire()) : "";

    private static PieceRef[] Wearing(CharRow row)
    {
        var worn=GetWornAvatars(row);
        var tints=AvatarTints(row);
        var sockets=VisibleSockets(row);
        return GetEquipment(row).Where(e=>e.ItemId!=0 && ActorSlotForEquipSlot(e.EquipSlot) is >=0 and <=11).Select(e=>
        {
            var d=worn.FirstOrDefault(i=>i.Slot==e.EquipSlot && i.ItemId==e.ItemId);
            var tint=tints.GetValueOrDefault(WornTint+e.EquipSlot);
            return new PieceRef(e.EquipSlot,e.ItemId,d.ItemId==0 ? 3 : d.Period,d.PurchasedAt,d.Ability,
                tint?.Item==e.ItemId ? tint.Color : (ushort)0,SocketText(sockets,WornTint+e.EquipSlot,e.ItemId));
        }).ToArray();
    }

    private static bool Live(PieceRef p,long now)=>
        Packets.AvatarExpiry(p.Period,p.Started,now).AvatarValue!=uint.MaxValue;

    // 裝扮欄裡的同一件（取目前的染色與孔位）；有多件相同時優先選外觀也相同的。
    private static (int Slot,PieceRef Piece)? InBag(CharRow row,PieceRef piece)
    {
        var tints=AvatarTints(row);
        var sockets=VisibleSockets(row);
        return GetAvatarInventory(row).Where(i=>i.Count==1 && i.Slot is >=0 and <=511 && i.ItemId==piece.Item &&
                i.Period==piece.Period && i.PurchasedAt==piece.Started && i.Ability==piece.Ability)
            .Select(i=>(i.Slot,Piece:piece with {
                Tint=tints.GetValueOrDefault(i.Slot) is {} t && t.Item==i.ItemId ? t.Color : (ushort)0,
                Sockets=SocketText(sockets,i.Slot,i.ItemId)}))
            .OrderByDescending(x=>x.Piece==piece).ThenBy(x=>x.Slot)
            .Select(x=>((int,PieceRef)?)x).FirstOrDefault();
    }

    private static PieceRef? Find(CharRow row,PieceRef[] wearing,PieceRef piece,long now)=>
        !Live(piece,now) ? null : wearing.FirstOrDefault(piece.Same) ?? InBag(row,piece)?.Piece;

    private static IEnumerable<(long,int,long,int,long)> WardrobeTotals(CharRow row)=>
        GetAvatarInventory(row).Select(x=>(x.ItemId,x.Period,x.PurchasedAt,x.Ability,x.Count))
            .Concat(Wearing(row).Select(x=>((long)x.Item,x.Period,x.Started,x.Ability,1L)))
            .GroupBy(x=>(x.Item1,x.Item2,x.Item2==3 ? 0 : x.Item3,x.Item4))
            .OrderBy(g=>g.Key).Select(g=>(g.Key.Item1,g.Key.Item2,g.Key.Item3,g.Key.Item4,g.Sum(x=>x.Item5)));

    internal AppliedWindow? ApplyAvatarWindow(CharRow row,byte id,out string reason)
    {
        reason="请重新选择一个已开启的装扮预设。";
        if (ReadWindows(row) is not {} w || id>=w.Order.Length || w.Active==id) return null;
        int from=Array.FindIndex(w.Order,v=>v.Id==w.Active),to=Array.FindIndex(w.Order,v=>v.Id==id);
        var original=Wearing(row);
        var items=w.Order[to].Items;
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        reason="请检查装扮的期限和穿戴状态。";
        if (original.Any(x=>!Live(x,now)) || original.Select(x=>x.Part).Distinct().Count()!=original.Length ||
            !AvatarRowsIntact(row,"avatar_inventory",GetAvatarInventory(row).Count,6) ||
            !AvatarRowsIntact(row,"worn_avatars",GetWornAvatars(row).Count,5)) return null;

        // 已賣出、分解或到期的部位先從預設移除，讓玩家看過預覽再套用。
        var present=items.Where(x=>Find(row,original,x,now)!=null).ToArray();
        if (present.Length!=items.Length)
        {
            w.Order[to]=w.Order[to] with {Items=present};
            reason="预设里的部分装扮已变更或到期，已更新预览。请确认后再应用。";
            return CommitCharacterState(row,PutWindows(row.StateJson,w)) is {} trimmed ? new(trimmed,[],false) : null;
        }

        reason="请检查装扮背包空位、物品锁和穿戴条件，当前装扮已保留。";
        var actors=new List<int>();
        var stored=original.ToArray();
        var next=row;
        foreach (int part in items.Concat(original).Select(i=>i.Part).Distinct())
        {
            var incoming=items.FirstOrDefault(x=>x.Part==part);
            var outgoing=original.FirstOrDefault(x=>x.Part==part);
            if (incoming!=null && outgoing!=null && incoming.Same(outgoing)) continue;
            ushort actor=(ushort)ActorSlotForEquipSlot(part);
            var root=JsonNode.Parse(next.StateJson)!.AsObject();
            AvatarMove? move;
            if (incoming!=null)
            {
                if (InBag(next,incoming) is not {} source || AvatarCraftLocked(root,source.Slot)) return null;
                move=PlanAvatarMove(next,1,(ushort)source.Slot,incoming.Item,3,actor,outgoing?.Item ?? 0,1);
            }
            else move=PlanAvatarMove(next,3,actor,outgoing!.Item,1,ushort.MaxValue,0,1);
            if (move==null || move.Changed.Any(n=>AvatarCraftLocked(root,n))) return null;
            next=move.Row;
            // 舊角色沒有取得時間，脫下時才補上，預設要記同一個時間。
            if (outgoing is {Started:0})
            {
                var put=GetAvatarInventory(next).FirstOrDefault(x=>move.Changed.Contains(x.Slot) && x.ItemId==outgoing.Item);
                if (put.ItemId!=outgoing.Item) return null;
                stored[Array.IndexOf(original,outgoing)]=outgoing with {Started=put.PurchasedAt};
            }
            actors.Add(actor);
        }
        w.Order[from]=w.Order[from] with {Items=stored};
        w.Order[to]=w.Order[to] with {Items=[]};
        next=next with {StateJson=PutWindows(next.StateJson,w with {Active=id})};

        // 套用只能搬動裝扮，不能增減，也不能換成別件。
        var wearing=Wearing(next);
        if (wearing.Length!=items.Length || !WardrobeTotals(row).SequenceEqual(WardrobeTotals(next)) ||
            stored.Any(x=>Find(next,wearing,x,now)==null) || items.Any(x=>!wearing.Any(x.Same)) ||
            ReadWindows(next)?.Active!=id) return null;
        return CommitCharacterState(row,next.StateJson) is {} saved ? new(saved,actors.ToArray(),true) : null;
    }

    // 客戶端 1412B0DE0／1412B13F0：每件 U8 部位、U32 款式、U32 外觀來源、U16 顏色、U16、U32、30 位元組孔位。
    private static void WriteWindow(List<byte> data,Window window,CharRow? row,PieceRef[] wearing,long now,bool current)
    {
        data.Add(window.Id);
        byte[] name=Encoding.GetEncoding(54936).GetBytes(window.Name);
        Wire.PutI32(data,name.Length);
        data.AddRange(name);
        int count=data.Count;
        data.Add(0);
        if (row==null) return;
        foreach (var saved in current ? wearing : window.Items)
        {
            if (Find(row,wearing,saved,now) is not {} piece) continue;
            int actor=ActorSlotForEquipSlot(piece.Part);
            data[count]++;
            data.Add((byte)actor);
            Wire.PutU32(data,piece.Item);
            Wire.PutU32(data,0);
            Wire.PutU16(data,actor>7 ? (ushort)0 : piece.Tint!=0 ? piece.Tint : FixedPackageAvatars.HairColor(piece.Item));
            Wire.PutU16(data,0);
            Wire.PutU32(data,0);
            data.AddRange(piece.Sockets.Length==60 ? Convert.FromHexString(piece.Sockets) : new byte[30]);
        }
    }

    internal static byte[] AvatarWindows1585(CharRow? row)
    {
        var w=row==null ? BaseWindows() : ReadWindows(row) ?? BaseWindows();
        var wearing=row==null ? [] : Wearing(row);
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var data=new List<byte>{w.Active,(byte)w.Order.Length};
        foreach (var window in w.Order) WriteWindow(data,window,row,wearing,now,window.Id==w.Active);
        return data.ToArray();
    }

    internal static byte[] ActiveWindow1587(CharRow row)
    {
        var w=ReadWindows(row) ?? BaseWindows();
        var data=new List<byte>();
        WriteWindow(data,w.Order.Single(x=>x.Id==w.Active),row,Wearing(row),DateTimeOffset.UtcNow.ToUnixTimeSeconds(),true);
        return data.ToArray();
    }

    // C1585：U8 櫥窗、U32 位元組數、GB18030 名稱。
    internal static string? DecodeWindowName(byte[] body)
    {
        if (body.Length is <5 or >37 || BitConverter.ToInt32(body,1)!=body.Length-5) return null;
        try
        {
            var gb=Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
            string text=gb.GetString(body,5,body.Length-5);
            return WindowName(text) && gb.GetBytes(text).AsSpan().SequenceEqual(body.AsSpan(5)) ? text : null;
        }
        catch (DecoderFallbackException) { return null; }
        catch (EncoderFallbackException) { return null; }
    }
}

public sealed partial class GameServer
{
    // 客戶端右鍵使用走 C507 動作 220，不會用 C44。
    private async Task RefuseWardrobeTicketAsync(Stream stream,GameSession s,ushort slot,byte[] body)
    {
        _log.Write($"DIAG wardrobe-ticket op=44 char={s.Selected?.Id} slot={slot} body={Convert.ToHexString(body)}");
        await SendAsync(stream,s,1,44,Packets.Fail(20),"wardrobe-ticket-unavailable44");
        await ActivityFeedbackAsync(stream,s,"请在城镇的背包里右键使用装扮预设橱窗扩展券。扩展券已保留。");
    }

    private async Task<bool> ExpandAvatarWindowAsync(Stream stream,GameSession s,byte[] body)
    {
        const uint action=220;
        if (body.Length!=19 || BitConverter.ToUInt32(body,7)!=action || s.Selected is not {} before) return false;
        ushort slot=BitConverter.ToUInt16(body,0);
        string reason="请在城镇使用装扮预设橱窗扩展券。";
        CharRow? result=null;
        if (CurrentPlayer(s) && s.Phase=="Town" && body[2]==0 && BitConverter.ToUInt32(body,3)==0 &&
            BitConverter.ToUInt64(body,11)==0 && !GoodsReplay(s,before.Id,507,body))
            result=_store.ExpandAvatarWindow(before,slot,out reason);
        if (result==null)
        {
            await SendTicket507FailAsync(stream,s,slot,action);
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,reason+" 扩展券已保留。");
            return true;
        }
        GoodsReplay(s,result.Id,507,body,true);
        ApplyTicketRow(s,result);
        await SendAsync(stream,s,0,1585,CharStore.AvatarWindows1585(result),"expanded-windows1585");
        await SendAsync(stream,s,1,507,[1,body[0],body[1],0,(byte)action,0,0,0],"window-ticket507");
        await SendQuestInventoryChangesAsync(stream,s,before,result);
        return true;
    }

    private async Task HandleAvatarWindowAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        string reason="请在城镇选择已开启的装扮预设。";
        CharRow? result=null;
        CharStore.AppliedWindow? applied=null;
        if (s.Phase=="Town" && CurrentPlayer(s) && s.Selected is {} row && !GoodsReplay(s,row.Id,op,body))
        {
            if (op==1585 && CharStore.DecodeWindowName(body) is {} name)
                result=_store.RenameAvatarWindow(row,body[0],name);
            else if (op==1587 && body.Length==2)
                result=_store.SwapAvatarWindows(row,body[0],body[1]);
            else if (op==1586 && body.Length==1)
            {
                applied=_store.ApplyAvatarWindow(row,body[0],out reason);
                result=applied?.Row;
            }
        }
        if (result!=null)
        {
            GoodsReplay(s,result.Id,op,body,true);
            ApplyTicketRow(s,result);
        }
        if (result==null || applied is {Switched:false})
        {
            await SendAsync(stream,s,1,op,Packets.Fail(3),"window-rejected");
            if (!CurrentPlayer(s)) return;
            await SendAsync(stream,s,0,1585,CharStore.AvatarWindows1585(s.Selected),"window-restored1585");
            if (op==1586) await ActivityFeedbackAsync(stream,s,reason);
            return;
        }
        await SendAsync(stream,s,1,op,[1,..body],"window-updated");
        if (applied==null) return;
        if (applied.Actors.Length>0)
        {
            DiscardChangedBeast(s);
            await SendAvatarInventoryAsync(stream,s);
            await SendAsync(stream,s,0,2,UserInfo637For(s,2),"window-appearance2");
            await SendAsync(stream,s,0,2,TownUserInfo549For(s),"window-stats2");
            foreach (int actor in applied.Actors)
                await SendAsync(stream,s,0,14,WornAvatar14(result,actor),"window-worn14");
            if (applied.Actors.Contains(10))
            {
                // 與單件穿脫相同：武器裝扮變動後重送武器，避免客戶端丟失武器實體。
                var weapon=CharStore.GetEquipment(result).FirstOrDefault(e=>e.EquipSlot==11);
                await SendAsync(stream,s,0,14,Packets.WornUpdate14(12,11,weapon.ItemId,
                    CharStore.GetUnsealed(result),CharStore.GetDurability(result)),"window-weapon14");
            }
            await NotifyBeastPeersAsync(s);
        }
        await SendAsync(stream,s,0,1585,CharStore.AvatarWindows1585(result),"window-applied1585");
    }

    private static byte[] WornAvatar14(CharRow row,int actor)
    {
        int part=CharStore.InternalSlotForActorSlot(actor);
        uint item=CharStore.GetEquipment(row).FirstOrDefault(e=>e.EquipSlot==part).ItemId;
        if (item==0) return Packets.WornUpdate14(actor,part,0,null);
        var d=CharStore.GetWornAvatars(row).FirstOrDefault(a=>a.Slot==part && a.ItemId==item);
        return AvatarTintRows.Worn(Packets.WornUpdate14(actor,part,item,null,null,
            d.ItemId>0 ? (d.Period,d.PurchasedAt,d.Ability) : null),row,part);
    }

    private static bool HoldsWardrobeTicket(GameSession s,byte[] body)=>
        body.Length<=64 && s.Phase=="Town" && s.Selected!=null &&
        CharStore.GetInventory(s.Selected).Any(i=>i.ItemId==CharStore.WardrobeWindowTicket);
}
