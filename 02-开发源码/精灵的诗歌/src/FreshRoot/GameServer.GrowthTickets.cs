using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private static bool TicketNeedsStreet(GameSession s,long ticket) =>
        s.Phase=="Town" && (CompletionTickets.VillageOnly(ticket) || NativeCouponsCN.Find(ticket) is {Page:0,Street:true}) &&
        SeriaItemRoom(s.Town,s.Area);
    private bool TicketInAssault(GameSession s,long ticket) =>
        (ticket is >=490705636 and <=490705638 || NativeCouponsCN.Find(ticket) is {Page:0,NoRaid:true}) &&
        (s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0 || IsAnyRaidChannel(s));
    private const string TicketStreetHint="请走出赛丽亚房间，在城镇使用任务完成券。道具已保留。";

    // C44 is the PVF use-item route for slot tickets. Older handlers also send
    // C507 action 130. Both must commit the same native quests exactly once.
    private async Task<bool> UseGrowthTicketAsync(Stream stream, GameSession s, CharRow row,
        ushort slot, long ticket, ushort command, uint instance)
    {
        // 10005434 names 29 pre-rework quests. None exist in this build's quest.lst.
        if (ticket==10005434) {
            if(command==507) await SendTicket507FailAsync(stream,s,slot,130);
            else await SendAsync(stream,s,1,44,Packets.Fail(20),"old-zelba-ticket44");
            await ActivityFeedbackAsync(stream,s,"这张旧版克罗诺斯岛入场券对应的任务已移除。请按当前主线进入，道具已保留。");
            return true;
        }
        if (!CompletionTickets.Active.TryGetValue(ticket,out var rule)) return false;
        if (TicketNeedsStreet(s,ticket))
        {
            if (command==507) await SendTicket507FailAsync(stream,s,slot,130);
            else await SendAsync(stream,s,1,44,Packets.Fail(20),"completion-ticket-room44");
            await ActivityFeedbackAsync(stream,s,TicketStreetHint);
            return true;
        }
        if (command == 44 && AdventureRules.Product(ticket) != null) return false;
        if (TicketInAssault(s,ticket))
        {
            if (command==507) await SendTicket507FailAsync(stream,s,slot,130);
            else await SendAsync(stream,s,1,44,Packets.Fail(20),"completion-ticket-assault44");
            await ActivityFeedbackAsync(stream,s,"请在普通频道的城镇中使用该券。道具已保留。");
            return true;
        }
        var quests = rule.Quests;
        int minLevel = rule.Level, bit = rule.SlotBit;
        // Awakening requires action 119, 122 or 241. Never spend those tickets via C44.
        if (quests.Length > 0 && CurrentPlayer(s) && s.Phase == "Town" && s.Selected?.Id == row.Id
            && s.Account == row.AccountId && row.Level >= minLevel && !CharStore.LockedInBag(row,slot) &&
            (DateTimeOffset.UtcNow - s.LastTicketUse).TotalMilliseconds >= 1000 &&
            (CharStore.GetEquipSlotStat(row) & bit) == 0 &&
            !CharStore.GetCompletedQuests(row).Contains(quests[^1]))
        {
            var change = _store.CommitCompletionTicket(row, slot, ticket, quests, bit, null);
            if (change.Row != null)
            {
                ApplyTicketRow(s, change.Row);
                s.LastTicketUse = DateTimeOffset.UtcNow;
                var ack = new List<byte> { 1 };
                Wire.PutU16(ack, slot);
                ack.Add(0);
                Wire.PutU32(ack, command == 44 ? instance : 130u);
                if (command == 44) Wire.PutU32(ack, (uint)ticket);
                await SendAsync(stream, s, 1, command, ack.ToArray(), "growth-ticket");
                await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot,
                    change.Remaining > 0 ? ticket : uint.MaxValue, change.Remaining), "growth-ticket14");
                await ProjectCompletionTicketsAsync(stream, s, quests);
                return true;
            }
        }
        if (command == 507) await SendTicket507FailAsync(stream, s, slot, 130);
        else await SendAsync(stream, s, 1, 44, Packets.Fail(20), "growth-ticket-rejected44");
        // Lv50/60/65/75/90 券是覺醒/裝備欄完成券、Lv100 券需滿級；
        // 已完成或等級不足時明說原因，不扣券，避免玩家以為物品壞了。
        if (CurrentPlayer(s) && s.Selected?.Id == row.Id)
            await ActivityFeedbackAsync(stream,s,row.Level < minLevel
                ? $"Lv{minLevel}券 · 需要 {minLevel} 级，当前 {row.Level} 级，券已保留。"
                : (bit != 0 && (CharStore.GetEquipSlotStat(row) & bit) != 0) ||
                  (quests.Length > 0 && CharStore.GetCompletedQuests(row).Contains(quests[^1]))
                ? $"Lv{minLevel}券 · 对应觉醒/装备栏已开启，无需重复使用，券已保留。"
                : s.Phase != "Town"
                ? $"Lv{minLevel}券 · 请回到城镇使用，券已保留。"
                : $"Lv{minLevel}券 · 暂时无法使用，请检查道具锁，券已保留。");
        return true;
    }
}
