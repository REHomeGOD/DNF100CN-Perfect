using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;
public sealed partial class CharStore
{
    internal static bool CanReceiveGmAvatar(CharRow recipient, long item) => AvatarWornSlot(item) < 0 ||
        AvatarOptionRules.CanWear(recipient, item, AvatarOptionRules.Default(item));
    internal static void CheckGmAttachment(long item, long count)
    {
        if (item is <= 0 or > uint.MaxValue || PcRoomRental.IsRental(item))
            throw new InvalidDataException("租赁装备、临时属性或无效编号不可发放。");
        int limit = (JadeInventory.IsJade(item) || JadeInventory.IsCompass(item) || AvatarWornSlot(item) >= 0)
            ? 1 : (int)Math.Min(StackCapacity(item), int.MaxValue);
        if (count < 1 || count > limit)
            throw new InvalidDataException($"物品 #{item} 每封可发 1 至 {limit} 件，请分开发送。");
    }
}

public sealed partial class GameServer
{
    internal string GmRoleToken(CharRow row, long? created = null) =>
        CharStore.GmToken(new { row.Id, row.AccountId, row.Name, row.Job, created = created ?? CharStore.GetCreated(row) });
    internal string CheckGmTarget(CharRow row, JsonElement payload)
    {
        if (payload.TryGetProperty("expectedRole", out var expected) && expected.GetString() != GmRoleToken(row))
            throw new InvalidDataException("角色身份已变化，请刷新后重新确认。");
        return row.AccountId;
    }
    private sealed record GmRecipient(int Id,string Account,string Name,long Created);
    private sealed record GmDelivery(string Batch,int Owner,long At,long Item,int Count,int Gold,string Title,
        int Level,int Attribute,GmRecipient[] Recipients,Dictionary<int,ulong> Sent);
    // 个人回执、整批回执和实际发放共用身份条件。已送达的邮件保留原回执。
    private bool CanReceivePendingGift(GmDelivery d,GmRecipient target)=>
        _store.FindCharacter(target.Id) is {} row && row.AccountId==target.Account &&
        row.Name==target.Name && CharStore.GetCreated(row)==target.Created &&
        CharStore.CanReceiveGmAvatar(row,d.Item);
    private object DeliveryView(GmDelivery d,int? filter=null,int unavailable=0)=>new{
        batch=d.Batch,at=d.At,itemId=d.Item,count=d.Count,gold=d.Gold,text=d.Title,level=d.Level,attribute=d.Attribute,remodel=RemodelCN.CanRemodel(d.Item),
        total=d.Recipients.Length,delivered=d.Sent.Count,unavailable,targets=d.Recipients.Where(x=>filter==null||x.Id==filter)
            .Select(x=>new{characterId=x.Id,name=x.Name,created=x.Created,suitable=d.Sent.ContainsKey(x.Id)||CanReceivePendingGift(d,x),mailId=d.Sent.GetValueOrDefault(x.Id).ToString()}).ToArray()};

    private static void CheckGmBatchItem(long item,int count,int level,int attribute)
    {
        CharStore.CheckGmAttachment(item,count);
        if(level is <0 or >31||attribute is <0 or >4||CharStore.EditableGear(item)&&count!=1||
           (level!=0||attribute!=0)&&!CharStore.EditableGear(item)||
           attribute!=0&&RemodelCN.CanRemodel(item))
            throw new InvalidDataException("装备属性无效。改造装备不能增幅，普通物品不能附加打造属性。");
    }

    // 批次、每个收件人和实际邮件在同一份邮箱文件中提交。删除、提取邮件后仍能补查。
    internal async Task<object> DeliveryAsync(string op,CharRow owner,JsonElement args)
    {
        var st=await EnsureAuctionStateAsync();
        var alarms=new List<int>();
        await _auctionLock.WaitAsync();
        try
        {
            if(args.TryGetProperty("expectedRole",out _))
                CheckGmTarget(_store.FindCharacter(owner.Id)??throw new InvalidDataException("原角色已不存在，请刷新。"),args);
            if(st.GmDeliveries==null)throw new InvalidDataException("批次清单无法读取。");
            if(op=="full-receipt"&&!args.TryGetProperty("batch",out _))
                return new{batches=st.GmDeliveries.Values.Where(d=>d.Owner==owner.Id&&d.Recipients.All(x=>x.Account==owner.AccountId))
                    .OrderByDescending(d=>d.At).ThenByDescending(d=>d.Batch).Select(d=>DeliveryView(d)).ToArray()};
            string batch=args.GetProperty("batch").GetString()??"";
            if(!Guid.TryParseExact(batch,"N",out _))throw new InvalidDataException("批次编号无效。");
            st.GmDeliveries.TryGetValue(batch,out var plan);
            if(op=="full-prepare")
            {
                int item=args.GetProperty("itemId").GetInt32(),count=args.GetProperty("count").GetInt32(),
                    gold=args.GetProperty("gold").GetInt32(),level=args.GetProperty("level").GetInt32(),
                    attr=args.GetProperty("attribute").GetInt32();
                var ids=args.GetProperty("targets").EnumerateArray().Select(x=>x.GetInt32()).Distinct().Order().ToArray();
                string title=(args.GetProperty("text").GetString()??"").Trim();
                if(title=="")title="GM发放";
                if(ids.Length is 0 or >128||title.Length>40||title.Any(char.IsControl)||gold<0)
                    throw new InvalidDataException("请检查收件人、标题和金币数量。");
                CheckGmBatchItem(item,count,level,attr);
                bool bound=args.TryGetProperty("expectedTargets",out var expected);
                var recipients=ids.Select(id=>{
                    if(_store.FindCharacter(id) is not {} c||c.AccountId!=owner.AccountId)
                        throw new InvalidDataException("收件人已变动或不属于当前账号。");
                    if(bound && (!expected.TryGetProperty(id.ToString(System.Globalization.CultureInfo.InvariantCulture),out var stamp) ||
                                 stamp.GetString()!=GmRoleToken(c)))
                        throw new InvalidDataException("收件人身份已变化，请刷新后重新确认清单。");
                    if(!CharStore.CanReceiveGmAvatar(c,item))
                        throw new InvalidDataException($"角色 {c.Name} 无法领取此职业的装扮，请调整清单。");
                    return new GmRecipient(id,c.AccountId,c.Name,CharStore.GetCreated(c));
                }).ToArray();
                var draft=new GmDelivery(batch,owner.Id,AuctionNow(),item,count,gold,title,level,attr,recipients,new());
                if(plan!=null)
                {
                    if(CharStore.GmToken(plan with{At=draft.At,Sent=new()})!=CharStore.GmToken(draft))
                        throw new InvalidDataException("批次内容不符，不会重复发送。");
                    return DeliveryView(plan);
                }
                st.GmDeliveries.Add(batch,draft);
                if(!SaveAuctionState(st)){st.GmDeliveries.Remove(batch);throw new IOException("未保存发放清单。");}
                return DeliveryView(draft);
            }
            if(plan==null||plan.Owner!=owner.Id||plan.Recipients.Any(x=>x.Account!=owner.AccountId))
                throw new InvalidDataException("该角色没有这份发放记录。");
            if(op=="receipt")
            {
                int recipient=args.GetProperty("target").GetInt32();
                if(!plan.Recipients.Any(r=>r.Id==recipient))throw new InvalidDataException("该收件人不在批次中。");
                return DeliveryView(plan,recipient);
            }
            if(op=="full-receipt")return DeliveryView(plan);
            if(op!="full-mail")throw new InvalidDataException("未知发放操作。");
            int? only=args.TryGetProperty("target",out var target)?target.GetInt32():null;
            if(only!=null&&!plan.Recipients.Any(r=>r.Id==only))throw new InvalidDataException("没有该收件人。");
            // 历史批次可继续查回执。只在确有未发送目标时重核附件，防止旧清单绕过领取上限。
            if(plan.Recipients.Any(r=>!plan.Sent.ContainsKey(r.Id)&&(only==null||r.Id==only)))
                CheckGmBatchItem(plan.Item,plan.Count,plan.Level,plan.Attribute);
            int unavailable=0;
            foreach(var recipient in plan.Recipients)
            {
                if(plan.Sent.ContainsKey(recipient.Id)||(only!=null&&recipient.Id!=only))continue;
                if(!CanReceivePendingGift(plan,recipient))
                {
                    unavailable++;
                    continue;
                }
                ulong next=st.NextId;
                int previous=st.Mails.Count;
                try
                {
                    var mail=QueueAuctionMail(st,recipient.Id,recipient.Account,"GM",plan.Title,$"GM 发放 #{plan.Item} × {plan.Count}。",plan.Gold,0,[(plan.Item,plan.Count)]);
                    if(plan.Attribute!=0||plan.Level!=0)mail.Items[0].GmGear=new(plan.Item,plan.Attribute,Upgrade:plan.Level);
                    plan.Sent.Add(recipient.Id,mail.Id);
                    if(!SaveAuctionState(st))
                        throw new IOException("本次写入失败，刷新回执后可补发未送达项。");
                }
                catch
                {
                    st.Mails.RemoveRange(previous,st.Mails.Count-previous);
                    st.NextId=next;
                    plan.Sent.Remove(recipient.Id);
                    throw;
                }
                alarms.Add(recipient.Id);
            }
            return DeliveryView(plan,unavailable:unavailable);
        }
        finally
        {
            _auctionLock.Release();
            foreach(var id in alarms)
            {
                try { await AlarmMailboxAsync(id); }
                catch(Exception ex) { _log.Write($"GM batch saved, alarm failed char={id} error={ex.GetType().Name}"); }
            }
        }
    }
}
