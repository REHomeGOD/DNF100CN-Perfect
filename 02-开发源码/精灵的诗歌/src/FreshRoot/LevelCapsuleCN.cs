#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal static class LevelCapsuleCN
{
    internal sealed record Rule(int Min,int Max,int Target,uint Jobs=0,int Branch=0);
    // [levelUpByTable] from the silver and eight golden 100CN capsules.
    // Need-material and daily-purchase rows are shop costs, never costs of consumption.
    internal static Rule? RuleFor(long item) => item switch {
        490704508 => new(1,17,85),
        490704541 => new(85,94,95),
        490707237 or 490709666 => new(1,20,95),
        490705505 or 490705633 or 490710140 or 490710655 or 490711253 => new(1,85,95),
        // 其餘批次。說明文字比 [levelUpByTable] 嚴格時，按說明的等級範圍。
        490702738 => new(1,10,85),
        490703677 => new(1,10,95),
        490704662 => new(1,20,95),
        490703678 => new(80,90,95),
        10314785 => new(1,94,95),
        490703949 => new(70,94,95,1u<<0|1u<<3,5),            // 劍影、小魔女
        490017807 or 490020132 or 490022571 or 490023260 => new(80,95,96),
        490708220 => new(50,95,96,1u<<5),                    // 女槍手，含協戰師
        490708329 => new(50,95,96,1u<<12),
        490708748 => new(50,95,96,1u<<13),
        490708886 => new(50,95,96,1u<<15),
        490708927 => new(50,95,96,1u<<9|1u<<10),
        490016725 or 490017380 or 490017834 or 490018009 or 490021617 => new(1,85,100),
        490024763 => new(80,99,100),
        _=>null
    };
    // 10303200 依目前等級決定目標等級。
    internal static Rule? RuleFor(long item,int level) => item!=10303200 ? RuleFor(item) : level switch {
        <=28 => new(1,28,80), <=49 => new(29,49,81), <=55 => new(50,55,82), <=60 => new(56,60,83),
        <=64 => new(61,64,84), <=72 => new(65,72,85), <=85 => new(73,85,86), <=87 => new(86,87,88),
        _ => new(88,89,90)
    };
}

public sealed partial class CharStore
{
    internal CharRow? UseLevelCapsule(CharRow row,ushort slot,long item,uint branch,bool eventOpen)
    {
        var started=DateTimeOffset.UtcNow;
        string month=CashShopMonth(started);
        if (LevelCapsuleCN.RuleFor(item,row.Level) is not {} rule || row.Level<rule.Min || row.Level>rule.Max ||
            !CompletionTickets.JobAllowed(rule.Jobs,row.Job) || rule.Branch>0 && (GetGrowType(row)&15)!=rule.Branch ||
            !AllowedBagPosition(row,item,slot) || LockedInBag(row,slot) || branch>5 ||
            item==490710140 && !MonthlyMachineCurrent(row)) return null;
        byte grow=GetGrowType(row);
        bool choose=grow==0 && row.Job is not (9 or 10);
        if(choose && (branch==0 || ImperialKnight.Is(row.Job,(int)branch) || !SkillBranches.HasBranch(row.Job,(int)branch)) ||
           !choose && branch!=0) return null;
        ulong exp=TotalExpForLevel(rule.Target);
        if (GetExp(row)>=exp) return null;
        var root=PrepareBagRemoval(row,[(0u,slot,item,1L)],out var inv);
        if (root==null) return null;
        if (choose) {
            root["grow_type"]=(byte)branch;
            GrantGrowthSkills(root,row.Job,0,row.Level,(byte)branch,row.Level);
            if (eventOpen && GetBladeSong(row.AccountId,row.Id).CharId==row.Id)
                root[GrowthJobMail]=(int)branch;
        }
        // Branch, level and the single consumed unit are one character transaction.
        if (WriteDebitedInventory(row,root,inv,started) is not {} debited) return null;
        string state=WithExpAndLevel(debited,exp,rule.Target);
        if (item==490710140 && CashShopMonth(DateTimeOffset.UtcNow)!=month) return null;
        return CommitCharacterState(row,state,rule.Target);
    }
}

public sealed partial class GameServer
{
    // 035B2CE7 registers action 193. 035BD447 exempts the two single-career jobs.
    // 035BD557 sends 0 for an existing career. 01B5494D/01DD2744 send the chosen branch.
    private async Task UseLevelCapsuleAsync(Stream stream,GameSession s,ushort slot,long item,ushort op,
        uint instance,uint branch,bool valid)
    {
        var before=s.Selected;
        bool place=s.Phase=="Town" && s.Town==38 && s.Area==1 && s.SpecialRunKind==0 &&
            s.SpecialRunPartyId==0 && !IsAnyRaidChannel(s);
        var rule=LevelCapsuleCN.RuleFor(item,before?.Level ?? 0);
        var next=valid && place && rule!=null && before!=null && CurrentPlayer(s)
            ? _store.UseLevelCapsule(before,slot,item,branch,BladeSongOpen()) : null;
        if (next==null || before==null || rule==null)
        {
            if (op==507) await SendTicket507FailAsync(stream,s,slot,193);
            else await SendAsync(stream,s,1,44,Packets.Fail(20),"capsule-denied44");
            if(rule!=null && before!=null && CurrentPlayer(s))
                await ActivityFeedbackAsync(stream,s,!place ? "请在普通频道的赛丽亚房间使用，未消耗胶囊。" :
                    before.Level<rule.Min || before.Level>rule.Max ? $"这枚胶囊限 {rule.Min} 至 {rule.Max} 级使用，未消耗胶囊。" :
                    !CompletionTickets.JobAllowed(rule.Jobs,before.Job) || rule.Branch>0 && (CharStore.GetGrowType(before)&15)!=rule.Branch ?
                    "当前职业不能使用这枚胶囊，未消耗胶囊。" :
                    CharStore.GetGrowType(before)==0 && before.Job is not (9 or 10) ?
                    "请先选择转职方向，未消耗胶囊。" : "请检查物品锁定、期限和背包格，未消耗胶囊。");
            return;
        }
        ApplyTicketRow(s,next);
        var ack=new List<byte>{1};
        Wire.PutU16(ack,slot);ack.Add(0);
        Wire.PutU32(ack,op==44?instance:193u);
        if(op==44)Wire.PutU32(ack,(uint)item);
        await SendAsync(stream,s,1,op,ack.ToArray(),"level-capsule");
        await SendQuestInventoryChangesAsync(stream,s,before,next);
        // SendAdventureLevelAsync already publishes the new level, both skill trees and quests.
        await SendAsync(stream,s,0,2,UserInfo637For(s,2),"capsule-class2");
        await SendAsync(stream,s,0,2,TownUserInfo549For(s),"capsule-actor2");
        await SendAdventureLevelAsync(stream,s);
        await UpdateAdventureProgressAsync(stream,s);
        if (branch>0 && CharStore.PendingGrowthJobMail(next) && CurrentPlayer(s) && BladeSongOpen())
            await DeliverGrowthJobMailAsync(stream,s,_store.GetBladeSong(next.AccountId,next.Id));
    }
}
