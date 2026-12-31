#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static class WeddingJarCN
{
    internal const int GoldJar=10002912;
    internal static bool IsJar(long item) => item is GoldJar or >=10002916 and <=10002919;
    internal sealed record Grant(CharRow Row,int GearSlot,int Gear,int Gold);

    // [int data] has three columns: item id, weight, quantity or gold.
    // Counts and duplicate entries are significant. These are not title/double jars.
    internal static (int Item,int Count) Draw(int source)
    {
        var entries=WeddingJarTableCN.Entries(source);
        int total=0;
        foreach (var entry in entries)
        {
            if (entry.Weight<=0 || entry.Weight>100000-total ||
                (source==GoldJar ? entry.Item!=0 || entry.Count is <=0 or >100000
                    : entry.Item<=0 || entry.Count!=1)) return default;
            total+=entry.Weight;
        }
        if (total!=100000) return default;
        int roll=RandomNumberGenerator.GetInt32(total);
        foreach (var entry in entries)
        {
            if (roll<entry.Weight) return (entry.Item,entry.Count);
            roll-=entry.Weight;
        }
        return default;
    }
}

public sealed partial class CharStore
{
    internal WeddingJarCN.Grant? OpenWeddingJar(CharRow row,ushort slot,long source,out string reason)
    {
        reason="请核对婚礼谢礼罐的格子和道具锁，未扣罐子。";
        if (!WeddingJarCN.IsJar(source) || row.Level<1 || !AllowedBagPosition(row,source,slot))
            return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var bag=GetInventory(row);
        if (LockedForCraft(root,slot) || bag.Count(i=>i.Slot==slot)!=1 ||
            !ConsumeCraft(bag,slot,source,1)) return null;
        if (!bag.Any(i=>i.Slot==slot) && !ClearBagPosition(root,row,slot,false)) return null;

        // No [lottery use cost] on these five STKs. A previous wedding gift is
        // not an opening fee. Do not grant a separate title or account benefit.
        reason="谢礼罐的奖励资料不完整，未扣罐子。";
        var (item,count)=WeddingJarCN.Draw((int)source);
        if (count<=0) return null;
        int prior=GetGold(row),gold=0,gearSlot=-1;
        if (source==WeddingJarCN.GoldJar)
        {
            if (item!=0) return null;
            reason="领取后金币会超过上限，未扣罐子。";
            if (count>int.MaxValue-prior) return null;
            gold=count;
            root["gold"]=prior+gold;
        }
        else
        {
            if (item<=0 || count!=1 || EquipmentMetadata.WornSlot(item)<0 ||
                EquipmentMetadata.Rarity(item)<0 || CategoryRange(item).Start!=9) return null;
            reason="请在装备栏留一个未锁定的空格，未扣罐子。";
            if (!PlaceInBag(row,bag,item,1,out var placed,gear:true) || !placed.IsNew ||
                placed.Count!=1 || placed.Slot is <9 or >64 ||
                !AllowedBagPosition(row,item,placed.Slot)) return null;
            gearSlot=placed.Slot;
        }

        reason="婚礼谢礼罐未能保存，未扣罐子。";
        // Normal receipt processing removes stale seal data and sets durability
        // for the new gear. No unseal operation and no second character write.
        if (WriteReceivedItems(row,root.ToJsonString(),bag,newGrant:true) is not {} next) return null;
        next=DropMissingSwitchItems(row,next);
        if (GetGold(row with {StateJson=next})!=prior+gold) return null;
        var saved=CommitCharacterState(row,next);
        return saved==null ? null : new(saved,gearSlot,item,gold);
    }
}

public sealed partial class GameServer
{
    private async Task OpenWeddingJarAsync(Stream stream,GameSession s,ushort slot,long source,byte[] body)
    {
        const ushort op=27;
        string reason="请在城镇选择普通开启，每次开启一个婚礼谢礼罐。";
        if (CurrentPlayer(s) && s.Phase=="Town" && s.Selected is {} before &&
            body.Length==4 && BitConverter.ToUInt16(body,0)==0 && BitConverter.ToUInt16(body,2)==slot &&
            WeddingJarCN.IsJar(source) && SupplyAvailable(s,source))
        {
            int key=-(int)source;
            if (GoodsReplay(s,before.Id,op,body)) reason="这次开罐已处理，请检查背包和金币。";
            else if (s.PotionReadyAt.TryGetValue(key,out long until) && Environment.TickCount64<until)
                reason="请等待婚礼谢礼罐的一秒冷却结束。";
            else if (_store.OpenWeddingJar(before,slot,source,out reason) is {} grant)
            {
                GoodsReplay(s,before.Id,op,body,true);
                s.PotionReadyAt[key]=Environment.TickCount64+1000;
                ApplyTicketRow(s,grant.Row);
                bool money=grant.Gold>0;
                var update=money ? Packets.GoldWallet14((uint)CharStore.GetGold(grant.Row))
                    : Packets.UpdateItem14(grant.GearSlot,grant.Gear,1,
                        CharStore.GetUnsealed(grant.Row),CharStore.GetDurability(grant.Row));
                var ack=new List<byte>(160){1};
                Wire.PutU16(ack,slot);
                // 0302DA07 reads 153B. When item and count are both zero,
                // 0302DD17 and 0302E07A use the trailing amount (not the wallet).
                if (money) ack.AddRange(new byte[153]);
                else ack.AddRange(update.AsSpan(3).ToArray());
                Wire.PutU32(ack,(uint)grant.Gold);
                await SendAsync(stream,s,1,op,ack.ToArray(),"wedding-jar27");
                await SendGrowthSupplyAsync(stream,s,slot,source);
                await SendAsync(stream,s,0,14,update,"wedding-jar-prize14");
                await ActivityFeedbackAsync(stream,s,money
                    ? $"婚礼谢礼罐 · 获得 {grant.Gold} 金币。"
                    : "金主专属谢礼罐 · 获得一件装备，已放入装备栏。");
                return;
            }
        }
        await SendAsync(stream,s,1,op,Packets.Fail(1),"wedding-jar-denied27");
        if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,reason);
    }
}
