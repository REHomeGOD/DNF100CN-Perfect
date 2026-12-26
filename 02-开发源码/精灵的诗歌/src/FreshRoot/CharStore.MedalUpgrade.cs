#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace FreshRoot;

public sealed partial class CharStore
{
    // etc/upgrade.etc 的 flag_upgrade_table，每档 24 列，按当前强化值查第 9/10 列。
    // 第 11 至 14 列的失败结果两组相同。该表到 +20 为止，不套用普通装备规则。
    private static readonly int[] MedalFailure =
    [
        0,15000,28000,39000,48000,56000,62000,68000,73000,77000,
        80000,83000,86000,88000,90000,91000,93000,94000,95000,95000
    ];

    // flag_upgrade_table 第 15、16 列为公会硬币和基础数量。模式 24 只收材料。
    // 同版界面以单精度乘 [cost weights by guild flag rarity] 后截去小数。
    private static readonly float[] MedalCoinWeight = [1f,2.2f,5.5f,10.5f,20f,15f,18.4f,20f];

    internal CraftOutcome? UpgradeGuildMedal(CharRow row,ushort slot,uint item,int toolSlot,long tool)
    {
        bool paid=tool==GuildCN.Coin;
        // 500380000.equ 在 [impossible contents] 单列 upgrade，活动道具也不例外。
        if (PostgresUp || row.Level<1 || toolSlot<3 || slot>=56 || item==500380000 ||
            !AllowedBagPosition(row,tool,toolSlot) || !MedalDaphne.Data.Value.Flags.ContainsKey(item) ||
            (paid ? GuildFor(row,DateTimeOffset.UtcNow)==null || ModCatalog.Flag(item)!=null || ModCatalog.HiddenFlag(item)
                  : tool is not (490026233 or 490026250) || !ActivitySwitches.Enabled(2637))) return null;
        var medals=GetMedals(row);
        var target=medals.FirstOrDefault(m=>m.Slot==slot);
        if (target==null || target.Item!=item || target.Count!=1 || target.Upgrade is <0 or >20 ||
            medals.Count(m=>m.Slot==slot)!=1 || !MedalDaphne.ValidSockets(target.Gems)) return null;
        int level=target.Upgrade;
        bool fixedLevel=tool==490026233;
        if (fixedLevel ? level==10 : level>=MedalFailure.Length) return null;
        var payment=new List<(uint,int,long,long)>();
        if (paid)
        {
            int rarity=EquipmentMetadata.Rarity(item);
            if ((uint)rarity>=MedalCoinWeight.Length) return null;
            int need=(int)((level+1)*MedalCoinWeight[rarity]);
            // 按客户端指定的硬币格先扣。其他堆仅可补足余额，不能替代失效或锁定的指定格。
            foreach (var part in GetInventory(row).Where(i=>i.ItemId==tool && i.Count>0)
                     .OrderBy(i=>i.Slot==toolSlot?0:1).ThenBy(i=>i.Slot))
            {
                if (payment.Count==0 && part.Slot!=toolSlot) return null;
                if (!AllowedBagPosition(row,tool,part.Slot) || LockedInBag(row,part.Slot)) continue;
                int take=(int)Math.Min(part.Count,need);
                payment.Add((0u,part.Slot,tool,take));
                need-=take;
                if (need==0) break;
            }
            if (need!=0) return null;
        }
        else payment.Add((0u,toolSlot,tool,1L));
        var root=PrepareBagRemoval(row,payment,out var bag);
        if (root==null) return null;
        // 固定券直接覆盖。强化器消耗自身，不扣公会硬币、金币或普通装备强化材料。
        bool success=fixedLevel || RandomNumberGenerator.GetInt32(100000)>=MedalFailure[level];
        byte result=success ? (byte)0 : level<7 ? (byte)1 : level<10 ? (byte)2 : (byte)3;
        int next=result switch {0=>fixedLevel?10:level+1,1=>level,2=>level-3,_=>0};
        medals.Remove(target);
        if (result!=3) medals.Add(target with {Upgrade=next});
        string? state=WriteReceivedItems(row,root.ToJsonString(),bag);
        if (state==null || !paid && !ActivitySwitches.Enabled(2637)) return null;
        var saved=CommitCharacterState(row,WithMedals(state,medals));
        if (saved==null) return null;
        long left=bag.FirstOrDefault(v=>v.Slot==toolSlot && v.ItemId==tool).Count;
        return new(saved,toolSlot,left,slot,new CraftState(item,Upgrade:next,Gems:target.Gems),
            (byte)level,result,new());
    }

    internal CraftOutcome? UsePandaMedalTool(CharRow row,ushort slot,uint item,int toolSlot,long tool)
    {
        if (PostgresUp || row.Level<1 || !ActivitySwitches.Enabled(2637) ||
            tool is not (490026233 or 490026250) || toolSlot<3 || slot>=56 ||
            !AllowedBagPosition(row,tool,toolSlot) || !MedalDaphne.Data.Value.Flags.ContainsKey(item)) return null;
        var medals=GetMedals(row);
        var target=medals.FirstOrDefault(m=>m.Slot==slot);
        if (target==null || target.Item!=item || target.Count!=1 || target.Upgrade is <0 or >20 ||
            medals.Count(m=>m.Slot==slot)!=1 || !MedalDaphne.ValidSockets(target.Gems)) return null;
        int level=target.Upgrade;
        bool fixedLevel=tool==490026233;
        if (fixedLevel ? level==10 : level>=MedalFailure.Length) return null;
        var root=PrepareBagRemoval(row,[(0u,toolSlot,tool,1L)],out var bag);
        if (root==null) return null;
        // 固定券直接覆盖。强化器消耗自身，不扣公会硬币、金币或普通装备强化材料。
        bool success=fixedLevel || RandomNumberGenerator.GetInt32(100000)>=MedalFailure[level];
        byte result=success ? (byte)0 : level<7 ? (byte)1 : level<10 ? (byte)2 : (byte)3;
        int next=result switch {0=>fixedLevel?10:level+1,1=>level,2=>level-3,_=>0};
        medals.Remove(target);
        if (result!=3) medals.Add(target with {Upgrade=next});
        string? state=WriteReceivedItems(row,root.ToJsonString(),bag);
        if (state==null || !ActivitySwitches.Enabled(2637)) return null;
        var saved=CommitCharacterState(row,WithMedals(state,medals));
        if (saved==null) return null;
        long left=bag.FirstOrDefault(v=>v.Slot==toolSlot && v.ItemId==tool).Count;
        return new(saved,toolSlot,left,slot,new CraftState(item,Upgrade:next,Gems:target.Gems),
            (byte)level,result,new());
    }
}
