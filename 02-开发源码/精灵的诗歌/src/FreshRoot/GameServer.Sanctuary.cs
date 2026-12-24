#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// 0526_Pre_Sanctus_Bellum, map/common/(r)gate_seria and world map 330.
// The three dummy level 1..99 notices use event 9999, not this event.
internal static partial class Sanctuary
{
    internal const ushort Event=2646;
    internal const uint Town=155, Bhan=400001420, Shop=400000239, Mark=490026303;
    internal static readonly uint[] Quests=[17000,17001,17002,17003,17004];
    internal static bool Quest(uint id) => id is >=17000 and <=17004;
    internal static bool ScenarioQuest(uint id) => id is >=17001 and <=17003;
    internal static int Flag(uint id) => Quest(id) ? 1<<(int)(id-17000) : 0;
    internal static bool Unlocked(uint id,int week) =>
        week is >=0 and <3 && Quest(id) && (!ScenarioQuest(id) || id-17001<=week);
    internal static bool DelayedGift(long item) =>
        item is 490026346 or 490026350 or 490026351 or 490026539 or 490026540;
    // 490026346/350/351 open into the Lv105 weapons listed in the nested
    // boxes' own pools. 490026539/540 have no definition in the frozen
    // extraction at all, so they stay blocked before paying and opening
    // rather than granting invented contents.
    internal static bool MissingRewards(long item) =>
        item is 490026539 or 490026540;
    // Lv105 weapon-box chat command disabled 2026-12-24 at the owner's
    // request: this 100-cap build lacks the Lv105 weapon definitions, so
    // opening the nested box crashes the client. Always -1 (not a
    // command) so the words fall through as normal chat.
    internal static long WeaponBoxChoice(string text) => -1;

    // Bhan stands in Seria's inn (38/1), a single small room. The old
    // (118,226)+-180/100 anchor rejected the real click spot (426,281),
    // so quest 17000's meet (C33), the 17000..17004 hand-ins (C34) and
    // the sanctuary shop all silently failed. Gate on the room only,
    // like DestinyCN.AtInn; level/activity/requirements still apply.
    internal static bool AtBhan(GameSession s) =>
        s.Phase=="Town" && s.Town==38 && s.Area==1;

    // Meet (C33) and the shop happen at Bhan in the inn, but a hand-in
    // (C34) is opened from the quest dialog wherever the player stands
    // in town: clearing a sanctuary story dungeon exits to town 155,
    // and gating the hand-in on the inn silently rejected 17001 there
    // (quest-session-rejected34) even at 1/1. Like other recorded
    // conversations, a town hand-in is allowed; level, activity week
    // and requirements still apply in SanctuaryConversation.
    internal static bool ConversationPlace(GameSession s,bool handIn) =>
        handIn ? s.Phase=="Town" : AtBhan(s);

    // Bhan himself is a resident [NPC] anchor in the client PVF town
    // map (map/common/(r)gate_seria.map, Seria's inn) with no
    // condition fields, next to the other event NPCs, and the server
    // never sends a town-NPC spawn packet: closing event 2646 only
    // drops it from the packet-108 visibility list ([show quest on
    // event]), it cannot hide the body without a PVF edit. What the
    // server owns is every entry behind him -- quest offer/accept/
    // meet/hand-in, the shop and dungeon entry all stay gated on
    // the event week, so a click after close gets the standard fail
    // reply plus this notice instead of silence or a stale reason.
    internal const string ClosedNotice="圣域降临活动已关闭，巴恩的任务与商店入口已停用。";
    internal static bool Closed(ActivityControl activities) =>
        activities.MayWeek(Event,DateTimeOffset.UtcNow)<0;
}

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public Dictionary<uint,ShopCount> SanctuaryPurchases { get; init; }=new();
    }

    private bool SanctuaryConversation(GameSession s,uint quest,bool handIn=false) =>
        !_store.PostgresUp && CurrentPlayer(s) && s.Selected is { Level: >=100 } row &&
        Sanctuary.ConversationPlace(s,handIn) && Sanctuary.Unlocked(quest,Activities.MayWeek(Sanctuary.Event,DateTimeOffset.UtcNow)) &&
        QuestCatalog.RequirementsMet(row,quest);

    private bool SanctuaryAccess(GameSession s) =>
        !_store.PostgresUp && CurrentPlayer(s) && s.Selected is { Level: >=100 } row &&
        s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && !IsAnyRaidChannel(s) &&
        TryMayPeriod(Sanctuary.Event,DateTimeOffset.UtcNow,out _,out _) &&
        CharStore.GetCompletedQuests(row).Contains(17000u);

    private async Task BuySanctuaryAsync(Stream stream,GameSession s,byte[] body)
    {
        // NPC 400001420 has one shop, and only these three prices are valid.
        uint item=BitConverter.ToUInt32(body,0), qty=BitConverter.ToUInt32(body,4);
        int price=item switch {490026352=>3,490026420=>120,490026540=>600,_=>0};
        bool weekly=item is 490026420 or 490026540;
        string reason=Sanctuary.Closed(Activities) ? "圣域降临活动已关闭" :
            Sanctuary.MissingRewards(item) ? "本版缺少对应的 Lv105 装备，无法兑换此盒" :
            weekly && qty!=1 ? "该商品每周限兑一件" : "请在活动商店重新选择商品";
        int slot=-1;
        long count=0;
        var before=s.Selected;
        bool ok=BitConverter.ToUInt32(body,8)==Sanctuary.Shop && BitConverter.ToUInt32(body,12)==Sanctuary.Bhan &&
            price>0 && !Sanctuary.MissingRewards(item) && qty>0 && qty<=int.MaxValue/price && (!weekly || qty==1) &&
            await FestivalOperationAsync(stream,s,Sanctuary.Event,(row,old,day)=>
            {
                if (row!=before || row.Level<1 || !Sanctuary.AtBhan(s) ||
                    !TryMayPeriod(Sanctuary.Event,DateTimeOffset.UtcNow,out _,out _)) return null;
                int week=(day-3)/7;
                var last=old.SanctuaryPurchases.GetValueOrDefault(item);
                if (weekly && last!=null && last.Period>=week)
                {
                    reason="该商品本周已经兑换";
                    return null;
                }
                reason=$"请检查圣域之痕是否足够（需要 {price*(int)qty}）和背包空间";
                var edit=_store.FestivalExchange(row,[(Sanctuary.Mark,price*(int)qty,null)],item,(int)qty);
                if (edit==null) return null;
                var prior=CharStore.GetInventory(row);
                var goods=CharStore.GetInventory(edit.After).Where(i=>i.ItemId==item && !prior.Contains(i)).ToArray();
                if (goods.Length!=1) return null;
                slot=goods[0].Slot;
                count=goods[0].Count;
                var next=weekly ? old with
                {
                    SanctuaryPurchases=new(old.SanctuaryPurchases){[item]=new(week,1)}
                } : old;
                return new(next,edit,[]);
            });
        if (!ok || s.Selected is not {} after)
        {
            await SendAsync(stream,s,1,21,new byte[]{0,4,0},"sanctuary-rejected21");
            if (CurrentPlayer(s) && s.Selected?.Id==before?.Id)
                await ActivityFeedbackAsync(stream,s,$"圣域商店 · {reason}，未扣圣域之痕");
            return;
        }
        var ack=new List<byte>{1};
        Wire.PutU32(ack,(uint)CharStore.GetGold(after));
        Wire.PutU32(ack,0);
        Wire.PutU32(ack,0);
        Wire.PutU32(ack,(uint)CharStore.GetCera(after));
        ack.AddRange(Packets.UpdateItem14(slot,item,count,CharStore.GetUnsealed(after),
            CharStore.GetDurability(after)).AsSpan(3).ToArray());
        ack.Add(0);
        await SendAsync(stream,s,1,21,ack.ToArray(),"sanctuary-shop21");
        if (CurrentPlayer(s) && s.Selected?.Id==before?.Id)
            await ActivityFeedbackAsync(stream,s,$"圣域商店 · {FestivalName(item)} ×{qty} 已放入背包");
    }

    // Lv105史詩武器自選禮盒 (490026346) is [etc] in the client PVF, so
    // right-clicking pops no frame and sends nothing. Open it from town
    // chat instead: 「開105武器盒」 explains, adding 勝負/本源 spends one
    // outer box for that nested box through the normal gift transaction
    // (failure keeps the outer box). The nested boxes are real
    // [booster selection] items, so they open by right-click as usual.
    private async Task<bool> TrySanctuaryWeaponBoxChatAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length<17 || body[0] is not (2 or 3) || s.Phase!="Town" ||
            !CurrentPlayer(s) || DuelChannel(s) || s.Selected is not {} selected) return false;
        int at=7;
        if(!NativeSocialText.Read(body,ref at,24,out string text) || at!=body.Length)
            return false;
        long choice=Sanctuary.WeaponBoxChoice(text);
        if(choice<0) return false;
        var held=CharStore.GetInventory(selected)
            .Where(i=>i.ItemId==490026346 && i.Count>0).ToArray();
        if(choice==0)
        {
            await ActivityFeedbackAsync(stream,s,held.Length==0
                ? "聖域降臨 · 背包沒有Lv105史詩武器自選禮盒。"
                : $"聖域降臨 · 外盒右鍵不會彈框，請城鎮聊天輸入「開105武器盒勝負」換勝負之役子盒，或「開105武器盒本源」換本源武器子盒（持有外盒×{held.Sum(i=>i.Count)}，一次開一個，子盒到手後右鍵選武器）。");
            return true;
        }
        var source=held.OrderBy(i=>i.Slot).FirstOrDefault();
        if(source.ItemId!=490026346)
        {
            await ActivityFeedbackAsync(stream,s,"聖域降臨 · 背包沒有Lv105史詩武器自選禮盒，未消耗任何物品。");
            return true;
        }
        _log.Write($"DIAG sanctuary-weapon-box-chat char={selected.Id} slot={source.Slot} choice={choice}");
        await OpenGiftAsync(stream,s,
            GiftCatalog.SanctuaryOuterBody((ushort)source.Slot,choice),160,chatCommand:true);
        return true;
    }
}
