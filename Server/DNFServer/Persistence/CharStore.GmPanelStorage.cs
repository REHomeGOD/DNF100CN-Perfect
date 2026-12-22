#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class CharStore
{
    private object PanelVaultStamp(CharRow row)=>AccountCargoSnapshot(row.AccountId);
    private object PanelInventory(CharRow row,bool cargo)
    {
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var vault=cargo?AccountCargoSnapshot(row.AccountId):new JsonObject();
        var craft=GetCraftState(row);
        object[] Items(IEnumerable<(int Slot,long ItemId,long Count)> items,bool bag)=>items.OrderBy(i=>i.Slot).Select(x=>
        {
            var gear=craft.GetValueOrDefault(x.Slot);
            bool protect=bag&&(x.Slot<3||LockedForCraft(root,x.Slot)||gear is {GrowthUntil:>0} or {PrivilegeLease:>0}||
                PcRoomRental.IsRental(x.ItemId)||PrivilegeRentals.Contains(x.ItemId));
            return (object)new{x.Slot,item=x.ItemId,x.Count,protect,canDelete=bag&&!protect&&gear?.Fusion==null,
                level=bag?gear?.Upgrade:null};
        }).ToArray();
        return new{bag=Items(GetInventory(row),true),worn=GetEquipment(row).Where(x=>x.ItemId>0).Select(x=>new{slot=x.EquipSlot,item=x.ItemId}),
            personal=cargo?Items(GetPersonalCargo(row),false):[],size=GetCargoCapacity(row),
            shared=cargo?Items(GetPersonalCargo(AccountCargoVirtual(row,vault)),false):[],
            capacity=vault["Capacity"],gold=GetGold(row),saved=vault["Gold"]};
    }

    private object PanelInventoryWrite(CharRow row,JsonElement edit,bool cargo)
    {
        string action=edit.ActionName();
        int N(string k,int max=int.MaxValue)=>edit.Number(k,1,max);
        if(!cargo)
        {
            if(action!="delete")throw new InvalidDataException("非法背包操作。");
            int slot=edit.Number("slot",3,65535),id=N("item"),n=N("count");
            if(GetCraftState(row).GetValueOrDefault(slot) is {GrowthUntil:>0} or {PrivilegeLease:>0}||
                PcRoomRental.IsRental(id)||PrivilegeRentals.Contains(id)||
                DeleteBagItems(row,[(0u,slot,(long)id,n)])==null)
                throw new InvalidDataException("物品有保护、已变化或数量不符，未删除。");
            return new{message=$"已删除格位 {slot} 的 #{id} × {n}。"};
        }
        bool shared=edit.GetProperty("shared").GetBoolean();
        var before=AccountCargoSnapshot(row.AccountId);
        var after=before.DeepClone().AsObject();
        int size=shared?before["Capacity"]!.GetValue<int>():GetCargoCapacity(row);
        if(action=="expand")
        {
            int target=N("size",264);
            var next=_file.StageRoster();
            if(target<=size)throw new InvalidDataException("只能扩大容量。");
            if(shared)
            {
                if(target!=1&&(target%8!=0||target>240))throw new InvalidDataException("金库容量请选择 1 或 8 的倍数，上限 240。");
                next.AccountCargoCapacity=new(_file.AccountCargoCapacity){[row.AccountId]=target};
                after["Capacity"]=target;
                next.AccountCargoItems=new(_file.AccountCargoItems){[row.AccountId]=after.ToJsonString()};
                SaveFile(next);
                return new{message=$"金库容量已扩至 {target} 格。"};
            }
            if((target-8)%16!=0)throw new InvalidDataException("个人仓库每次增加 16 格。");
            return SaveGm(row,JsonNode.Parse(WithCargoStage(row.StateJson,(target-8)/16))!.AsObject(),$"仓库已扩到 {target} 格。");
        }
        if(size<=0)throw new InvalidDataException("请先扩容开通账号金库。");
        if(action=="gold"&&shared)
        {
            long amount=N("count")*(edit.GetProperty("deposit").GetBoolean()?1L:-1L);
            long wallet=GetGold(row)-amount,bank=before["Gold"]!.Deserialize<long>()+amount;
            if(wallet is <0 or >int.MaxValue||bank is <0 or >int.MaxValue)throw new InvalidDataException("余额不足或会超过上限。");
            after["Gold"]=bank;
            if(CommitAccountCargoItems(row,WithGold(row.StateJson,(int)wallet),before,after)==null)
                throw new InvalidDataException("余额已变化，未存取。");
            return new{message=$"钱包 {wallet} 金币，金库 {bank} 金币。"};
        }
        if(action=="move")
        {
            int source=edit.Number("slot",0,65535);
            bool deposit=edit.GetProperty("deposit").GetBoolean();
            uint count=(uint)N("count");
            int id=N("item");
            if(deposit&&(GetCraftState(row).GetValueOrDefault(source) is {PrivilegeLease:>0}||PcRoomRental.IsRental(id)||PrivilegeRentals.Contains(id)))
                throw new InvalidDataException("不能转移租赁物品。");
            var result=shared?MoveAccountCargo(row,deposit,source,ushort.MaxValue,count,id):
                MovePersonalCargo(row,deposit,source,ushort.MaxValue,count,id);
            if(result.Row==null)throw new InvalidDataException("物品锁定、不可转移、数量不符或目标空间不足。");
            return new{message=$"已转移 #{id} × {count}，目标格 {result.Slot}。"};
        }
        if(action!="sort")throw new InvalidDataException("不支持的仓库操作。");
        var current=shared?AccountCargoVirtual(row,before):row;
        var root=JsonNode.Parse(current.StateJson)!.AsObject();
        var items=GetPersonalCargo(current).OrderBy(x=>x.ItemId).ThenBy(x=>x.Slot).ToArray();
        if(items.Length==0||items.Any(x=>x.Slot<0||x.Slot>=size)||items.Select(x=>x.Slot).Distinct().Count()!=items.Length)
            throw new InvalidDataException("没有可整理的物品。");
        var fixedSlots=items.Where(i=>LockedForCraft(root,131072+i.Slot)).Select(i=>i.Slot).ToHashSet();
        var available=new Queue<int>(Enumerable.Range(0,size).Where(i=>!fixedSlots.Contains(i)));
        var mapping=items.ToDictionary(i=>131072+i.Slot,i=>131072+(fixedSlots.Contains(i.Slot)?i.Slot:available.Dequeue()));
        root["personal_cargo_items"]=new JsonArray(items.Select(i=>(JsonNode)new JsonArray(mapping[131072+i.Slot]-131072,i.ItemId,i.Count)).ToArray());
        if(!MoveSortedAttributes(current,root,mapping))throw new InvalidDataException("装备属性无法同步整理。");
        string state=MoveAdventureTimes(current,root.ToJsonString(),mapping);
        var saved=shared?FinishAccountCargoPlan(row,before,(state,0)).Row:CommitCharacterState(row,state);
        if(saved==null)throw new InvalidDataException("整理失败，格位有变更。");
        return new{message=$"已整理 {items.Length} 件物品。"};
    }

    private object? PanelGuildStamp(CharRow row)=>_file.GuildRegistry;
    private object PanelGuild(CharRow row)
    {
        var registry=_file.GuildRegistry;
        var own=registry.Guilds.FirstOrDefault(g=>g.Members.ContainsKey(row.Id));
        return new{own=own?.Id??0,groups=registry.Guilds.Select(g=>new{
            g.Id,g.Name,xp=g.Experience,funds=g.Funds,crystals=g.GuildCrystal,
            guardian=(int)g.GuardianLevel,points=g.GuildPoints,publicFunds=g.PublicFunds,
            capacity=g.CargoCapacity,master=g.Master,level=CharStore.GuildLevelOf(g),classId=CharStore.GuildClassOf(g),
            members=g.Members.Select(m=>new{
                id=m.Key,name=m.Value.Name,grade=g.GradeOf(m.Key),contribution=m.Value.Contribution,memo=m.Value.Memo
            })
        }).ToArray()};
    }
    private object PanelGuildWrite(CharRow row,JsonElement edit)
    {
        var registry=JsonSerializer.Deserialize<GuildBook>(JsonSerializer.Serialize(_file.GuildRegistry))??new GuildBook();
        int id=edit.Number("id",1,int.MaxValue);
        var g=registry.Guilds.FirstOrDefault(x=>x.Id==id)??throw new InvalidDataException("公会已变化。");
        switch(edit.ActionName())
        {
            case "update":
                g.Experience=(ulong)Math.Max(0,edit.Number("xp",0,int.MaxValue));
                g.Funds=edit.Number("funds",0,int.MaxValue);
                g.GuildCrystal=(uint)edit.Number("crystals",0,int.MaxValue);
                if(edit.TryGetProperty("points",out _))
                {
                    int member=edit.Number("member",0,int.MaxValue);
                    if(g.Members.TryGetValue(member,out var m))
                        g.Members[member]=m with{Contribution=edit.Number("points",0,int.MaxValue)};
                }
                if(edit.TryGetProperty("guildPoints",out _))
                    g.GuildPoints=edit.Number("guildPoints",0,int.MaxValue);
                break;
            case "finish":
                if(g.GuardianLevel<5)g.GuardianLevel++;
                g.GuardianUpgradeEndsAt=0;
                break;
            default: throw new InvalidDataException("当前没有进行中的守护石升级。");
        }
        var next=_file.StageRoster();next.GuildRegistry=registry;SaveFile(next);
        return new{message="已更新公会记录。"};
    }
}
