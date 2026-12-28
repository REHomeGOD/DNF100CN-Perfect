#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// 裝扮鑲嵌欄。孔位取自 100CN PVF 每件裝扮的 [avatar type select] 永久款（第四列）。
// 普通／高級永久款出廠就帶空孔；稀有款（grade 3）要先用鑲孔生成器開啟。
internal static class AvatarSocketsCN
{
    internal sealed record Layout(bool Rare,ushort[] Sockets,int[] Steps);
    internal sealed record File(Layout[] Layouts,int[][] Emblems,int[] Drills);
    internal sealed record Catalog(Dictionary<long,Layout> Items,Dictionary<long,(ushort Mask,int Grade)> Emblems,HashSet<long> Drills);
    internal const int MaxSockets=5;

    internal static readonly Lazy<Catalog> Data=new(()=>
    {
        using var raw=typeof(AvatarSocketsCN).Assembly.GetManifestResourceStream("FreshRoot.avatar-sockets-cn.json.gz")!;
        using var zip=new GZipStream(raw,CompressionMode.Decompress);
        var file=JsonSerializer.Deserialize<File>(zip)!;
        var items=new Dictionary<long,Layout>();
        foreach (var layout in file.Layouts)
        {
            long id=0;
            foreach (int step in layout.Steps) items[id+=step]=layout;
        }
        return new(items,file.Emblems.ToDictionary(e=>(long)e[0],e=>((ushort)e[1],e[2])),
            file.Drills.Select(i=>(long)i).ToHashSet());
    });

    internal static ushort Bit(string color)=>color switch
    {
        "[A socket]"=>1,"[B socket]"=>2,"[C socket]"=>4,"[D socket]"=>8,"[S socket]"=>16,"[M socket]"=>0xFFEF,_=>0
    };

    // 內嵌表沒有的徽章（模組新增的白金徽章）沿用裝備鑲嵌的顏色表。
    internal static ushort Mask(long emblem)
    {
        if (Data.Value.Emblems.TryGetValue(emblem,out var known)) return known.Mask;
        if (!MedalDaphne.Data.Value.Emblems.TryGetValue(emblem,out var colors)) return 0;
        ushort mask=0;
        foreach (string color in colors) mask|=Bit(color);
        return mask;
    }

    // etc/avatardisjointinfo_chn.etc [emblem grade point]
    internal static int DisjointPoints(IEnumerable<uint> emblems)=>emblems.Sum(e=>
        Data.Value.Emblems.TryGetValue(e,out var known) ? known.Grade switch {1=>1,2=>5,3=>25,4=>50,7=>30,_=>0} : 0);

    // C201：U8 欄位表、U16 格、U32 裝扮編號、U8 件數，每件 U16 徽章格、U32 徽章編號、U8 孔位。
    // 客戶端 144645100 與裝備版 C907 共用這段，只多了最前面的欄位表。
    internal static bool ReadInlay(ReadOnlySpan<byte> body,out byte list,out ushort slot,out uint item,
        out (ushort Slot,uint Item,byte Socket)[] rows)
    {
        list=0; slot=0; item=0; rows=[];
        if (body.Length<8 || body[0] is not (1 or 3) || body[7] is <1 or >MaxSockets) return false;
        int end=8+7*body[7];
        if (body.Length<end || body.Length>end+15 || body[end..].ContainsAnyExcept((byte)0)) return false;
        list=body[0];
        slot=BinaryPrimitives.ReadUInt16LittleEndian(body[1..]);
        item=BinaryPrimitives.ReadUInt32LittleEndian(body[3..]);
        rows=new (ushort,uint,byte)[body[7]];
        for (int i=0;i<rows.Length;i++)
        {
            var row=body.Slice(8+7*i,7);
            rows[i]=(BinaryPrimitives.ReadUInt16LittleEndian(row),BinaryPrimitives.ReadUInt32LittleEndian(row[2..]),row[6]);
        }
        return true;
    }
}

public sealed partial class CharStore
{
    // 鍵與染色相同：裝扮欄格號，穿戴中為 WornTint+部位。只在開過孔或鑲過徽章後才寫入存檔。
    internal const string AvatarSocketKey="avatar_emblems";
    internal sealed record AvatarSocket(long Item,int Period,long Started,ushort[] Types,uint[] Emblems)
    {
        internal bool Valid=>Types is {Length:>0 and <=AvatarSocketsCN.MaxSockets} && Emblems?.Length==Types.Length;
        internal bool Filled=>Valid && Emblems.Any(e=>e is >0 and <uint.MaxValue);
        internal IEnumerable<uint> Inlaid=>Emblems.Where(e=>e is >0 and <uint.MaxValue);
        internal bool Owns(long item,int period,long started)=>Valid && Item==item && Period==period && Started==started;

        // 客戶端 1435F9F50／1436827C0：五組 U16 孔色＋U32 徽章，共 30 位元組；空孔為 -1。
        internal byte[] Wire()
        {
            var data=new byte[30];
            for (int i=0;i<Types.Length;i++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i*6),Types[i]);
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(i*6+2),Emblems[i]==0 ? uint.MaxValue : Emblems[i]);
            }
            return data;
        }
    }

    internal static Dictionary<int,AvatarSocket> AvatarSocketRows(CharRow row)
    {
        var json=ReadState(row.StateJson);
        if (json.RootElement.ValueKind!=JsonValueKind.Object ||
            !json.RootElement.TryGetProperty(AvatarSocketKey,out var data)) return new();
        try { return data.Deserialize<Dictionary<int,AvatarSocket>>() ?? new(); }
        catch (JsonException) { return new(); }
    }

    private static string WriteSockets(string state,Dictionary<int,AvatarSocket> sockets)
    {
        var root=JsonNode.Parse(state)!.AsObject();
        if (sockets.Count==0) root.Remove(AvatarSocketKey);
        else root[AvatarSocketKey]=JsonSerializer.SerializeToNode(sockets);
        return root.ToJsonString();
    }

    private static string ExchangeSockets(string state,CharRow row,int incoming,int outgoing,int returned)
    {
        var sockets=AvatarSocketRows(row);
        if (sockets.Count==0) return state;
        sockets.Remove(incoming,out var a);
        sockets.Remove(outgoing,out var b);
        sockets.Remove(returned);
        if (a!=null) sockets[outgoing]=a;
        if (b!=null) sockets[returned]=b;
        return WriteSockets(state,sockets);
    }

    // 已存的記錄必須屬於這一件（款式、期限、取得時間都相同），否則回到出廠孔位。
    internal static AvatarSocket? SocketOf(Dictionary<int,AvatarSocket> saved,int key,long item,int period,long started)
    {
        if (saved.TryGetValue(key,out var own) && own!=null && own.Owns(item,period,started)) return own;
        if (period!=3 || !AvatarSocketsCN.Data.Value.Items.TryGetValue(item,out var layout) || layout.Rare) return null;
        return new(item,period,started,layout.Sockets,Enumerable.Repeat(uint.MaxValue,layout.Sockets.Length).ToArray());
    }

    private static bool AvatarPart(long item)=>GiftCatalog.AvatarSlot(item) is >=0 and <=7;

    // 全部裝扮欄與穿戴中的孔位。封包只需讀一次存檔。
    internal static Dictionary<int,AvatarSocket> VisibleSockets(CharRow row)
    {
        var saved=AvatarSocketRows(row);
        var result=new Dictionary<int,AvatarSocket>();
        foreach (var a in GetAvatarInventory(row))
            if (a.Count==1 && AvatarPart(a.ItemId) && SocketOf(saved,a.Slot,a.ItemId,a.Period,a.PurchasedAt) is {} bag)
                result[a.Slot]=bag;
        foreach (var a in GetWornAvatars(row))
            if (AvatarPart(a.ItemId) && SocketOf(saved,WornTint+a.Slot,a.ItemId,a.Period,a.PurchasedAt) is {} worn)
                result[WornTint+a.Slot]=worn;
        return result;
    }

    internal sealed record AvatarInlay(CharRow Row,int Slot,bool Worn,long Item,int Period,long Started,int Ability);

    // C206：U16 裝扮格、U32 裝扮編號、U16 生成器格。只給永久稀有裝扮開原廠孔位。
    internal AvatarInlay? DrillAvatar(CharRow row,ushort slot,uint item,ushort source,out string error)
    {
        error="请从装扮栏重新选择未穿戴的装扮，并确认镶孔生成器仍在原位置。";
        var avatars=GetAvatarInventory(row);
        if (avatars.Count(a=>a.Slot==slot)!=1) return null;
        var target=avatars.First(a=>a.Slot==slot);
        long tool=GetInventory(row).FirstOrDefault(i=>i.Slot==source).ItemId;
        if (target.ItemId!=item || target.Count!=1 || !AvatarSocketsCN.Data.Value.Drills.Contains(tool) ||
            !AllowedBagPosition(row,tool,source)) return null;
        error="镶孔生成器只能用于永久的稀有装扮。";
        if (target.Period!=3 || !AvatarPart(item) || !AvatarSocketsCN.Data.Value.Items.TryGetValue(item,out var layout)) return null;
        error="这件装扮已经有镶嵌栏。";
        var saved=AvatarSocketRows(row);
        if (!layout.Rare || SocketOf(saved,slot,item,target.Period,target.PurchasedAt)!=null) return null;
        error="镶孔生成器或装扮已锁定，或物品已变化。";
        var root=PrepareBagRemoval(row,[(0u,source,tool,1L)],out var bag);
        if (root==null || AvatarCraftLocked(root,slot)) return null;
        saved[slot]=new(item,target.Period,target.PurchasedAt,layout.Sockets,
            Enumerable.Repeat(uint.MaxValue,layout.Sockets.Length).ToArray());
        var next=CommitCharacterState(row,WriteSockets(WithInventory(root.ToJsonString(),bag),saved));
        return next==null ? null : new(next,slot,false,item,target.Period,target.PurchasedAt,target.Ability);
    }

    internal AvatarInlay? InlayAvatar(CharRow row,byte list,ushort slot,uint item,
        (ushort Slot,uint Item,byte Socket)[] entries,out string error)
    {
        error="请确认装扮和徽章仍在原位置。";
        bool worn=list==3;
        int key;
        AvatarInlay target;
        if (worn)
        {
            if (slot>7) return null;
            int part=InternalSlotForActorSlot(slot);
            var fitted=GetWornAvatars(row).Where(a=>a.Slot==part).ToArray();
            if (fitted.Length!=1 || fitted[0].ItemId!=item ||
                !GetEquipment(row).Any(e=>e.EquipSlot==part && e.ItemId==item)) return null;
            key=WornTint+part;
            target=new(row,slot,true,item,fitted[0].Period,fitted[0].PurchasedAt,fitted[0].Ability);
        }
        else
        {
            var stored=GetAvatarInventory(row).Where(a=>a.Slot==slot).ToArray();
            if (stored.Length!=1 || stored[0].ItemId!=item || stored[0].Count!=1) return null;
            key=slot;
            target=new(row,slot,false,item,stored[0].Period,stored[0].PurchasedAt,stored[0].Ability);
        }
        error="装扮期限已过，无法镶嵌。";
        if (Packets.AvatarExpiry(target.Period,target.Started,DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AvatarValue==uint.MaxValue)
            return null;
        error="这件装扮没有镶嵌栏。稀有装扮请先使用镶孔生成器。";
        var saved=AvatarSocketRows(row);
        if (!AvatarPart(item) || SocketOf(saved,key,item,target.Period,target.Started) is not {} current) return null;
        error="请检查孔位、徽章颜色和是否重复镶嵌。";
        if (entries.Length is <1 or >AvatarSocketsCN.MaxSockets ||
            entries.Select(e=>e.Socket).Distinct().Count()!=entries.Length) return null;
        var values=current.Emblems.ToArray();
        foreach (var e in entries)
        {
            if (e.Socket>=values.Length || values[e.Socket]==e.Item || (AvatarSocketsCN.Mask(e.Item)&current.Types[e.Socket])==0 ||
                !(e.Slot is >=289 and <=344 or >=3 and <=8 || e.Slot>=65 && e.Slot<=96+GetExpansionExtraSlots(row))) return null;
            values[e.Socket]=e.Item;
        }
        error="徽章数量不足，或徽章、装扮已锁定。";
        var costs=entries.GroupBy(e=>(e.Slot,e.Item)).Select(g=>(0u,(int)g.Key.Slot,(long)g.Key.Item,g.LongCount())).ToArray();
        var root=PrepareBagRemoval(row,costs,out var bag);
        if (root==null || !worn && AvatarCraftLocked(root,slot)) return null;
        saved[key]=current with {Emblems=values};
        var next=CommitCharacterState(row,WriteSockets(WithInventory(root.ToJsonString(),bag),saved));
        return next==null ? null : target with {Row=next};
    }
}

public sealed partial class GameServer
{
    // 先原地更新裝扮，再回覆：成功視窗會讀同一件裝扮的孔位，而 ACK 又會在本機扣來源。
    private async Task SendAvatarSocketsAsync(Stream stream,GameSession s,CharStore.AvatarInlay change)
    {
        byte[] data=Packets.UpdateAvatar14(change.Slot,change.Item,change.Period,change.Started,change.Ability,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        if (change.Worn)
        {
            data[0]=3;
            data=AvatarTintRows.Worn(data,change.Row,CharStore.InternalSlotForActorSlot(change.Slot));
        }
        else data=AvatarTintRows.Bag(data,change.Row);
        await SendAsync(stream,s,0,14,data,change.Worn ? "avatar-sockets-worn14" : "avatar-sockets14");
    }

    private async Task HandleAvatarDrillAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        string error="请在城镇使用镶孔生成器。";
        CharStore.AvatarInlay? change=null;
        if (before!=null && CurrentPlayer(s) && s.Phase=="Town" && body.Length is >=8 and <=16 &&
            !body.AsSpan(8).ContainsAnyExcept((byte)0) && SupplySlotAvailable(s,BitConverter.ToUInt16(body,6)))
            change=_store.DrillAvatar(before,BitConverter.ToUInt16(body,0),BitConverter.ToUInt32(body,2),
                BitConverter.ToUInt16(body,6),out error);
        if (change==null)
        {
            await SendAsync(stream,s,1,206,Packets.Fail(1),"avatar-drill-rejected206");
            if (before!=null && CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,error+" 未扣除道具。");
            return;
        }
        ApplyTicketRow(s,change.Row);
        await SendAvatarSocketsAsync(stream,s,change);
        var ack=new List<byte>{1};
        Wire.PutU16(ack,BitConverter.ToUInt16(body,0));
        Wire.PutU16(ack,BitConverter.ToUInt16(body,6));
        await SendAsync(stream,s,1,206,ack.ToArray(),"avatar-drill206");
        await SendCraftChangesAsync(stream,s,before!);
        await ActivityFeedbackAsync(stream,s,"已为装扮开启镶嵌栏，消耗镶孔生成器 ×1。");
    }

    private async Task HandleAvatarInlayAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        string error="请在城镇镶嵌徽章。";
        CharStore.AvatarInlay? change=null;
        (ushort Slot,uint Item,byte Socket)[] rows=[];
        if (before!=null && CurrentPlayer(s) && s.Phase=="Town" &&
            AvatarSocketsCN.ReadInlay(body,out byte list,out ushort slot,out uint item,out rows) &&
            rows.All(e=>SupplyAvailable(s,e.Item)))
            change=_store.InlayAvatar(before,list,slot,item,rows,out error);
        if (change==null)
        {
            await SendAsync(stream,s,1,201,Packets.Fail(1),"avatar-inlay-rejected201");
            if (before!=null && CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,error+" 未扣除徽章。");
            return;
        }
        ApplyTicketRow(s,change.Row);
        await SendAvatarSocketsAsync(stream,s,change);
        var bag=CharStore.GetInventory(change.Row);
        var sources=rows.Select(r=>r.Slot).Distinct().OrderBy(v=>v).ToArray();
        var ack=new List<byte>{1,(byte)sources.Length};
        foreach (ushort source in sources)
        {
            Wire.PutU16(ack,source);
            Wire.PutU32(ack,(uint)bag.FirstOrDefault(b=>b.Slot==source).Count);
        }
        await SendAsync(stream,s,1,201,ack.ToArray(),"avatar-inlay201");
        await SendCraftChangesAsync(stream,s,before!);
        await ActivityFeedbackAsync(stream,s,$"装扮已镶嵌 {rows.Length} 枚徽章。");
    }
}
