using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // FIX-0009，成长子奖励 .stk [upgradable legacy] 的 [int data]。
    // 每项权重 100、数量 1，固定强化 0，开罐费用 0。
    internal static bool IsGrowthJar(long id) => ElfRewards.SetJar(id) || PassItems.OutfitJar(id) || id is >=490025864 and <=490025868 or >=490025871 and <=490025875;

    internal (CharRow Row,int Slot,long Item) OpenGrowthJar(CharRow row,ushort slot,long source)
    {
        if(row==null || row.Level<1 || LockedInBag(row,slot) ||
            (ElfRewards.SetJar(source) || PassItems.OutfitJar(source)) && !AllowedBagPosition(row,source,slot))return default;
        long[] options=source switch
        {
            490025864 => [100100843,100322826,100345352],
            490025865 => [100110791,100322827,100345353],
            490025866 => [100120733,100322828,100345354],
            490025867 => [100140559,100322830,100345356],
            490025868 => [100130747,100322829,100345355],
            490025871 => [400150172,400250178,400200172,400300505,400350507],
            490025872 => [400160185,400260192,400210186,400300508,400350510],
            490025873 => [400170163,400270167,400220163,400300504,400350506],
            490025874 => [400180178,400280183,400230176,400300506,400350508],
            490025875 => [400190156,400290162,400240156,400300507,400350509],
            _ => ElfRewards.SetOptions(source)
        };
        bool outfit=PassItems.OutfitJar(source);
        if(!outfit && options.Length==0)return default;
        var root=PrepareBagRemoval(row,[(0u,slot,source,1L)],out var inv);
        if(root==null)return default;
        long reward=outfit ? PassItems.DrawOutfitBox(source,RandomNumberGenerator.GetInt32(10000)) :
            options[RandomNumberGenerator.GetInt32(options.Length)];
        if(outfit && !GiftCatalog.Contains(reward))return default;
        if(!PlaceInBag(row,inv,reward,1,out var added,gear:!outfit))return default;
        string state=WriteReceivedItems(row,root.ToJsonString(),inv,newGrant:true);
        if(state==null)return default;
        if(ElfRewards.SetJar(source))
        {
            // 490025664 sets the disassembly restriction on the selected set.
            var craft=GetCraftState(row with {StateJson=state});
            craft[added.Slot]=new CraftState(reward,NoDisassembly:true);
            state=WithCraftState(state,craft);
        }
        var saved=CommitCharacterState(row,state);
        return saved==null ? default : (saved,added.Slot,reward);
    }
}

public sealed partial class GameServer
{
    // 物品栏扩展券：成长加速 490025819、探险记 490710285、商城三阶段
    // 2660296/97/98。金库扩展券：探险记银质/黄金 490710286/87。
    // 全部共用 inventory_expansion_stage（上限 3），活动券与商城券同等可用。
    internal static bool InventoryExpansionTicket(long id) =>
        id is 490025819 or 490022725 or 490016592 or PassItems.Expansion or >=2660296 and <=2660298;
    internal static bool CargoExpansionTicket(long id) => id is 490710286 or 490710287;
    private static bool ExpansionTicket(long id) => InventoryExpansionTicket(id) ||
        CargoExpansionTicket(id) || CharStore.AvatarExpansionTarget(id)>0 ||
        id is 490700411 or 490703887;

    private static bool GrowthSupply(long id) => InventoryExpansionTicket(id) ||
        CargoExpansionTicket(id) ||
        PassItems.CargoStage(id)>0 || FatiguePotions.Handles(id) || CharStore.RestGuardMinutes(id)>0;

    // C422：客户端右键使用扩展券走的专用请求（2 字节），此前无处理、
    // unknown opcode 无回覆，活动给的物品栏扩展券因此不能用；商城购买
    // 是 op64 直接扩容，不经此路，所以商城的能用。body 优先按背包格
    // U16 解；解不到券时再按小值 itemspace type（noti66 的 11=物品栏、
    // 1=金库）到背包里找对应券。所有兜底都要求目标格确实放着扩展券。
    private async Task HandleExpansion422Async(Stream stream,GameSession s,byte[] body)
    {
        ushort value=body.Length==2 ? BitConverter.ToUInt16(body,0) : ushort.MaxValue;
        _log.Write($"DIAG expansion422 char={s.Selected?.Id} phase={s.Phase} body={Convert.ToHexString(body)} value={value}");
        (int Slot,long ItemId,long Count) target=default;
        if(CurrentPlayer(s) && s.Selected is {} row0 && body.Length==2)
        {
            var inv=CharStore.GetInventory(row0);
            target=inv.FirstOrDefault(i=>i.Slot==value && ExpansionTicket(i.ItemId));
            if(target.ItemId==0)
                target=inv.FirstOrDefault(i=>i.Slot==body[0] && body[1]<=16 && ExpansionTicket(i.ItemId));
            if(target.ItemId==0)
                target=inv.FirstOrDefault(i=>i.Slot==body[1] && body[0]<=16 && ExpansionTicket(i.ItemId));
            if(target.ItemId==0 && value<=16)
            {
                var cands=inv.Where(i=>ExpansionTicket(i.ItemId)).OrderBy(i=>i.Slot).ToList();
                target=value==1
                    ? cands.FirstOrDefault(i=>CargoExpansionTicket(i.ItemId))
                    : cands.FirstOrDefault(i=>InventoryExpansionTicket(i.ItemId));
                if(target.ItemId==0 && value!=1)target=cands.FirstOrDefault();
            }
        }
        CharRow saved=null;
        if(target.ItemId!=0 && CurrentPlayer(s) && s.Phase=="Town" &&
            s.SpecialRunKind==0 && s.SpecialRunPartyId==0)
        {
            if(CharStore.AvatarExpansionTarget(target.ItemId)>0)
                saved=_store.RedeemAvatarExpansion(s.Selected,(ushort)target.Slot,target.ItemId);
            else if(target.ItemId is 490700411 or 490703887)
                saved=_store.UnlockSkinSlot(s.Selected,target.Slot,
                    (ushort)(target.ItemId==490700411 ? 11 : 33));
            else
                saved=_store.ConsumeGrowthSupply(s.Selected,(ushort)target.Slot,target.ItemId);
        }
        if(saved==null)
        {
            await SendAsync(stream,s,1,422,Packets.Fail(20),"expansion422-rejected");
            if(target.ItemId!=0 && InventoryExpansionTicket(target.ItemId) &&
                s.Selected!=null && CharStore.GetExpansionStage(s.Selected)>=3)
                await ActivityFeedbackAsync(stream,s,"物品栏已扩展到上限（+24格），扩展券已保留。");
            else if(target.ItemId!=0)
                await ExplainCargoToolFailureAsync(stream,s,target.ItemId);
            return;
        }
        ApplyTicketRow(s,saved);
        _log.Write($"DIAG expansion422-ok char={saved.Id} slot={target.Slot} item={target.ItemId} stage={CharStore.GetExpansionStage(saved)} extraSlots={CharStore.GetExpansionExtraSlots(saved)}");
        await SendAsync(stream,s,1,422,new byte[]{1},"expansion422-ack");
        await SendGrowthSupplyAsync(stream,s,(ushort)target.Slot,target.ItemId);
        if(CharStore.AvatarExpansionTarget(target.ItemId)>0)
            await SendAvatarInventoryAsync(stream,s);
        else if(target.ItemId is 490700411 or 490703887)
        {
            await SendItemMain13Async(stream,s);
            await SendPetsAsync(stream,s);
            await SendAsync(stream,s,0,2,TownUserInfo549For(s),"expansion422-skin-state");
        }
    }

    private static bool SupplyAllowed(GameSession s,long item) =>
        (item is <490007908 or >490007911 || s.Perks.HasRoom) &&
        (s.Phase=="Town" || (s.Phase=="Dungeon" && CharStore.RestGuardMinutes(item)>0));

    private async Task<bool> HandleGrowthItemActionAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length!=19 || s.Selected==null)return false;
        ushort slot=BitConverter.ToUInt16(body,0);
        long source=CharStore.GetInventory(s.Selected).FirstOrDefault(i=>i.Slot==slot).ItemId;
        if(!GrowthSupply(source))return false;
        uint action=BitConverter.ToUInt32(body,7);
        bool valid=CurrentPlayer(s) && SupplyAllowed(s,source) && (ExpansionTicket(source) || !GiftCatalog.GrowthItem(source) || BladeSongOpen()) &&
            (source!=PassItems.Expansion || s.SpecialRunKind==0 && s.SpecialRunPartyId==0) && body[2]==0 && BitConverter.ToUInt32(body,3)==0 &&
            BitConverter.ToUInt32(body,11)==0 && BitConverter.ToUInt32(body,15)==0;
        var saved=valid ? _store.ConsumeGrowthSupply(s.Selected,slot,source) : null;
        if(saved==null)
        {
            await SendTicket507FailAsync(stream,s,slot,action);
            await ExplainCargoToolFailureAsync(stream,s,source);
            return true;
        }
        ApplyTicketRow(s,saved);
        var ack=new byte[8];
        ack[0]=1;
        BitConverter.GetBytes(slot).CopyTo(ack,1);
        BitConverter.GetBytes(action).CopyTo(ack,4);
        await SendAsync(stream,s,1,507,ack,"growth-action507");
        await SendGrowthSupplyAsync(stream,s,slot,source);
        return true;
    }

    private async Task<bool> HandleGrowthItemUseAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length<15 || s.Selected==null || body[2]!=0)return false;
        ushort slot=BitConverter.ToUInt16(body,0);
        long source=CharStore.GetInventory(s.Selected).FirstOrDefault(i=>i.Slot==slot).ItemId;
        if(CharStore.IsShopOwl(source))
        {
            // owl_unlimited and owl_new_unlimited use C44 for their native effect.
            // Both are permanent. Reuse the original slot, never run bag removal.
            var row=s.Selected;
            long now=Environment.TickCount64;
            bool place=s.Phase=="Town" && !SeriaItemRoom(s.Town,s.Area) || OwlDungeonRoom(s);
            if(!CurrentPlayer(s) || !place || row.Level<1 || body.Length!=15 ||
                !CharStore.AllowedBagPosition(row,source,slot) || CharStore.LockedInBag(row,slot) ||
                s.PotionReadyAt.TryGetValue(70,out long ready) && ready>now)
            {
                await SendAsync(stream,s,1,44,Packets.Fail(20),"permanent-owl-denied44");
                return true;
            }
            s.PotionReadyAt[70]=now+3000;
            GoodsReplay(s,row.Id,44,body,true);
            if (s.Phase=="Dungeon")
            {
                s.OwlCargo=(row.Id,s.DungeonId,s.DungeonEnteredAt,s.MapId,s.Room,source);
                // 先同步当前个人金库和容量，再让客户端按原 C44 启动召唤。
                await SendAsync(stream,s,0,13,Packets.PersonalCargo13(row),"owl-personal-cargo13");
            }
            await SendGrowthUseAckAsync(stream,s,slot,source,body);
            return true;
        }
        if(GiftCatalog.GrowthItem(source) && !ExpansionTicket(source) && !BladeSongOpen())
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"growth-disabled44");
            return true;
        }
        if(CharStore.IsGrowthJar(source))
        {
            await OpenGrowthJarAsync(stream,s,slot,source,body);
            return true;
        }
        if(!GrowthSupply(source))
        {
            // 普通恢复药剂仍由原有消耗流程处理。专用礼盒、材料及未接入场效果的
            // 普利昂药水不能作为普通消耗品直接扣除。
            if(!GiftCatalog.GrowthItem(source) || source==490025813)return false;
            await SendAsync(stream,s,1,44,Packets.Fail(20),"growth-nonconsumable44");
            return true;
        }
        var saved=CurrentPlayer(s) && SupplyAllowed(s,source) &&
            (source!=PassItems.Expansion || s.SpecialRunKind==0 && s.SpecialRunPartyId==0)
            ? _store.ConsumeGrowthSupply(s.Selected,slot,source) : null;
        if(saved==null)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"growth-rejected44");
            await ExplainCargoToolFailureAsync(stream,s,source);
            return true;
        }
        ApplyTicketRow(s,saved);
        await SendGrowthUseAckAsync(stream,s,slot,source,body);
        await SendGrowthSupplyAsync(stream,s,slot,source);
        return true;
    }

    private async Task SendGrowthUseAckAsync(Stream stream,GameSession s,ushort slot,long source,byte[] body)
    {
        var ack=new List<byte>{1};
        Wire.PutU16(ack,slot);
        ack.Add(0);
        Wire.PutU32(ack,BitConverter.ToUInt32(body,3));
        Wire.PutU32(ack,(uint)source);
        await SendAsync(stream,s,1,44,ack.ToArray(),"growth-use44");
    }

    private async Task SendGrowthSupplyAsync(Stream stream,GameSession s,ushort slot,long source)
    {
        var row=s.Selected;
        var next=CharStore.GetInventory(row).FirstOrDefault(i=>i.Slot==slot);
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,next.Count==0?uint.MaxValue:next.ItemId,next.Count),"growth-consumed14");
        if(InventoryExpansionTicket(source))
            await SendAsync(stream,s,0,66,Packets.InventoryExpanded66(CharStore.GetExpansionExtraSlots(row)),"growth-inventory66");
        else if(PassItems.CargoStage(source)>0 || CargoExpansionTicket(source))
        {
            await SendAsync(stream,s,0,66,Packets.CargoExpanded66(CharStore.GetCargoCapacity(row)),"growth-cargo66");
            await ActivityFeedbackAsync(stream,s,$"{row.Name} 的金库已扩展到 {CharStore.GetCargoCapacity(row)} 格。");
        }
        else if(FatiguePotions.Handles(source))
            await SendAsync(stream,s,0,36,FatiguePacketFor(s),"growth-fatigue36");
        else if(CharStore.RestGuardMinutes(source)>0)
        {
            RestFor(s,row).Reset(0,false);
            await SendAsync(stream,s,0,4,new byte[]{100},"pcroom-stamina4");
        }
    }

    private async Task OpenGrowthJarAsync(Stream stream,GameSession s,ushort slot,long source,byte[] useBody)
    {
        var result=CurrentPlayer(s) && s.Phase=="Town" && (!GiftCatalog.GrowthItem(source) || BladeSongOpen()) &&
            (!PassItems.OutfitJar(source) || s.SpecialRunKind==0 && s.SpecialRunPartyId==0)
            ? _store.OpenGrowthJar(s.Selected,slot,source) : default;
        if(result.Row==null)
        {
            await SendAsync(stream,s,1,(ushort)(useBody==null?27:44),Packets.Fail(20),"growth-jar-failed");
            return;
        }
        ApplyTicketRow(s,result.Row);
        var count=CharStore.GetInventory(result.Row).Single(i=>i.Slot==result.Slot && i.ItemId==result.Item).Count;
        var delta=Packets.UpdateItem14(result.Slot,result.Item,count,CharStore.GetUnsealed(result.Row),CharStore.GetDurability(result.Row));
        if(useBody==null)
        {
            var ack=new List<byte>{1};
            Wire.PutU16(ack,slot);
            ack.AddRange(delta.AsSpan(3).ToArray());
            Wire.PutU32(ack,0);
            await SendAsync(stream,s,1,27,ack.ToArray(),"growth-jar27");
        }
        else await SendGrowthUseAckAsync(stream,s,slot,source,useBody);
        await SendGrowthSupplyAsync(stream,s,slot,source);
        await SendAsync(stream,s,0,14,delta,"growth-jar-reward14");
    }
}
