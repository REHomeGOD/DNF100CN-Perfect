#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// etc/couplegrowthcapsule.etc. These limits are for the two marriage counters,
// not the bag stack limit of the account-bound consumable.
internal static class WeddingCapsuleCN
{
    internal const int Item=10002910, MaxOwn=10, MaxIncoming=10, Step=2, Full=10;
}

public sealed partial class CharStore
{
    internal sealed record WeddingCapsuleBook(int Energy,int Own,int Incoming,long Entry);

    internal static WeddingCapsuleBook? ReadWeddingCapsule(CharRow row)
    {
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (!root.TryGetPropertyValue("wedding_capsule",out var counter))
            return new(0,0,0,0);
        if (counter is not JsonArray { Count:4 } data ||
            data[0] is not JsonValue g || !g.TryGetValue<int>(out int energy) ||
            data[1] is not JsonValue a || !a.TryGetValue<int>(out int own) ||
            data[2] is not JsonValue b || !b.TryGetValue<int>(out int incoming) ||
            data[3] is not JsonValue t || !t.TryGetValue<long>(out long entry) ||
            energy is <0 or >WeddingCapsuleCN.Full || own is <0 or >WeddingCapsuleCN.MaxOwn ||
            incoming is <0 or >WeddingCapsuleCN.MaxIncoming || entry<0) return null;
        return new(energy,own,incoming,entry);
    }

    private static string WithWeddingCapsule(CharRow row,WeddingCapsuleBook book)
    {
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        root["wedding_capsule"]=new JsonArray(book.Energy,book.Own,book.Incoming,book.Entry);
        return root.ToJsonString();
    }

    internal CharRow? ChargeWeddingCapsule(CharRow row,long entry)
    {
        if (!WeddingMarried(row) || WeddingPartner(row)==null || entry<=0 ||
            ReadWeddingCapsule(row) is not {} book) return null;
        if (book.Entry>=entry) return row;
        // Mark even a capped clear so publishing it again cannot refill a spent gauge.
        var charged=book with {Entry=entry,Energy=Math.Min(WeddingCapsuleCN.Full,
            book.Energy+WeddingCapsuleCN.Step)};
        return CommitCharacterState(row,WithWeddingCapsule(row,charged));
    }

    internal CharRow? ProcessWeddingCapsule(CharRow row,ushort op,out string reason)
    {
        reason="请确认双方婚姻关系和爱情成长胶囊状态。";
        if (!WeddingMarried(row) || WeddingPartner(row) is not {} partner ||
            ReadWeddingCapsule(row) is not {} book) return null;
        const string conflict="爱情成长胶囊保存失败，请重新确认当前数量。";
        switch (op)
        {
            case 1046:
                if (book.Energy!=WeddingCapsuleCN.Full) { reason="请先通关推荐地下城，集满成长能量。"; return null; }
                if (book.Own>=WeddingCapsuleCN.MaxOwn) { reason="已持有 10 个胶囊，请先赠送。"; return null; }
                reason=conflict;
                return CommitCharacterState(row,WithWeddingCapsule(row,book with {Energy=0,Own=book.Own+1}));
            case 1047:
                if (book.Own==0) { reason="请先制作爱情成长胶囊。"; return null; }
                if (ReadWeddingCapsule(partner) is not {} target) return null;
                if (target.Incoming>=WeddingCapsuleCN.MaxIncoming)
                {
                    reason="配偶已有 10 个待领取的爱情成长胶囊，请先让配偶在婚房找云清领取。";
                    return null;
                }
                var sender=row with {StateJson=WithWeddingCapsule(row,book with {Own=book.Own-1})};
                var receiver=partner with {StateJson=WithWeddingCapsule(partner,target with {Incoming=target.Incoming+1})};
                reason=conflict;
                return SaveMiangParty([row,partner],[sender,receiver]) ? sender : null;
            case 1048:
                if (book.Incoming==0) { reason="没有待领取的爱情成长胶囊。"; return null; }
                var inv=GetInventory(row);
                reason="请检查背包空间和道具锁，待领取的胶囊已保留。";
                if (!PlaceInBag(row,inv,WeddingCapsuleCN.Item,1,out var grant) ||
                    !AllowedBagPosition(row,WeddingCapsuleCN.Item,grant.Slot) ||
                    LockedInBag(row,grant.Slot) || grant.Count>StackCapacity(WeddingCapsuleCN.Item)) return null;
                var state=WriteReceivedItems(row,WithWeddingCapsule(row,book with {Incoming=book.Incoming-1}),inv,newGrant:true);
                reason=conflict;
                return state==null ? null : CommitCharacterState(row,state);
            default:
                return null;
        }
    }
}

public sealed partial class GameServer
{
    private async Task SendWeddingCapsuleStateAsync(Stream stream,GameSession s)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row) return;
        var book=CharStore.WeddingMarried(row) && _store.WeddingPartner(row)!=null
            ? CharStore.ReadWeddingCapsule(row) : null;
        // N1006 also clears the previous character's values. No unsolicited gift popup.
        var data=new List<byte>(7);
        Wire.PutU32(data,(uint)(book?.Energy??0));
        data.Add((byte)(book?.Own??0));
        data.Add((byte)(book?.Incoming??0));
        data.Add(0);
        await SendAsync(stream,s,0,1006,data.ToArray(),"wedding-capsule-state1006");
    }

    private async Task RecordWeddingCapsuleEnergyAsync(Stream? stream,GameSession s)
    {
        if (s.Selected is not {} row || !s.SettlementPublished || s.DungeonEnteredAt==default ||
            !CharStore.WeddingMarried(row) || !ActivityRecommended(s,row,clear:true)) return;
        var saved=_store.ChargeWeddingCapsule(row,s.DungeonEnteredAt.UtcTicks);
        if (saved==null || saved==row) return;
        ApplyTicketRow(s,saved);
        if (stream!=null && CharStore.ReadWeddingCapsule(saved) is {} book && CharStore.ReadWeddingCapsule(row)?.Energy!=book.Energy)
            await SendAsync(stream,s,0,1007,BitConverter.GetBytes(book.Energy),"wedding-capsule-energy1007");
    }

    private async Task WeddingCapsuleAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        async Task Deny(string why)
        {
            // Each callback reads a signed result. Nonzero suppresses its success-only fields.
            await SendAsync(stream,s,1,op,new byte[]{1,255,255,255,255},"wedding-capsule-denied");
            if (why.Length>0 && CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,why);
        }
        if (body.Length!=0 || !WeddingAccess(s) || s.Selected is not {} row)
        {
            await Deny("请在完成婚礼后返回普通城镇操作。");
            return;
        }
        if (op==1048 && (s.Town!=WeddingCN.Home || s.Area!=0 || s.PartyId!=0 ||
            Math.Abs((long)s.X-954)>150 || Math.Abs((long)s.Y-303)>100 ||
            s.SpecialRunPartyId!=0 || IsAnyRaidChannel(s)))
        {
            await Deny("请进入自己的婚房，在云清处领取配偶赠送的胶囊。");
            return;
        }
        if (GoodsReplay(s,row.Id,op,body))
        {
            await Deny(string.Empty);
            return;
        }
        var saved=_store.ProcessWeddingCapsule(row,op,out string reason);
        if (saved==null)
        {
            await Deny(reason);
            return;
        }
        GoodsReplay(s,row.Id,op,body,true);
        ApplyTicketRow(s,saved);
        var book=CharStore.ReadWeddingCapsule(saved)!;
        var data=new List<byte>{1,0,0,0,0};
        if (op==1046) Wire.PutU32(data,(uint)book.Energy);
        data.Add((byte)(op==1048 ? book.Incoming : book.Own));
        await SendAsync(stream,s,1,op,data.ToArray(),"wedding-capsule");
        if (op==1048) await SendCraftChangesAsync(stream,s,row);
        await ActivityFeedbackAsync(stream,s,op switch
        {
            1046 => $"已制作 1 个爱情成长胶囊，持有 {book.Own}/10。",
            1047 => $"已赠送 1 个爱情成长胶囊，剩余 {book.Own}/10。请切换到配偶角色找云清领取。",
            _ => $"已领取 1 个爱情成长胶囊，待领 {book.Incoming}/10。可由 30 至 84 级角色使用。"
        });
    }
}
