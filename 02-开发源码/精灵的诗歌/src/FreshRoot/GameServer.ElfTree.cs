#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed record ShopCount(int Period, int Quantity);
    private sealed partial record Festival
    {
        public Dictionary<uint,ShopCount> Elder { get; init; } = new();
    }

    private sealed partial record TreeFacts
    {
        internal int Count(FestivalRules.Mission rule,Festival account) =>
            (rule.Group,rule.Kind) switch
            {
                ("daily","proper dungeon clear") => ProperToday,
                ("daily","defense play") => SongToday,
                ("daily","30 sec dungeon reward") => ForestToday,
                ("daily","jewel craft play") => CraftToday,
                ("weekly","login") => LoginWeek,
                ("weekly","defense last stage") => Round30Week,
                ("weekly","30 sec dungeon reward") => ForestWeek,
                ("weekly","jewel craft play") => CraftWeek,
                ("challenge","login") => LoginAll,
                ("challenge","proper dungeon clear") => ProperAll,
                ("challenge","raid clear") => RaidAll,
                ("challenge","defense play") => SongDays,
                ("challenge","defense boss") => Bosses,
                ("challenge","defense last stage") => Round30All,
                ("challenge","jewel craft play") => CraftAll,
                // 仅统计世界树开放期间发现、同时存在于本账号图鉴的组合。
                ("challenge","jewel craft recipe") => BitOperations.PopCount(JewelAlbum(Sets & account.FoundSets)),
                ("challenge","30 sec dungeon reward") => ForestAll,
                ("challenge","30 sec dungeon stage") => FinalStage ? 20 :
                    Math.Min(19,BitOperations.PopCount(account.Forest.Cleared)),
                _ => 0
            };
    }

    // 活动按攻坚终局计数，保留独立的剧情难度限制。引导和小队也要完成同一路线的两个阶段。
    private static bool FestivalOzmaCleared(GameSession s) =>
        s.SpecialRunKind==8 && 
        s.DungeonId is 100000610 or 100000611 or 100000612 or 400001555 or 400001560 &&
        s.Ozma?.CompletedAt(s.DungeonId)==true;

    internal static bool FestivalRaidCleared(GameSession s, CharRow row)
    {
        if (s.SpecialRunKind == 12 && CosmoFiendWarRun.IsClassicRaid(s.DungeonId) &&
            s.CosmoFiend?.CompletedAt(s.DungeonId)==true && s.CosmoFiend.Credited(s.DungeonId,(uint)row.Id)) return true;
        if (s.SpecialRunKind == 9 && s.DungeonId is 5003 or 291100397 &&
            s.Prey is { Finished:true, Failed:false, RaidComplete:true } bird &&
            bird.Credited(s.DungeonId,(uint)row.Id)) return true;
        return FestivalOzmaCleared(s) || EpicQuests.RaidResult.From(s).Raid==6;
    }

    private bool EligibleElfRing(GameSession s,FestivalRules.Effect effect)
    {
        if (s.Selected is not {} row) return false;
        if (effect.Target=="raid") return JewelRaidLeaderId(s,effect)!=0;
        if (s.PartyId==0) return true;
        var party=_parties.Members(s.PartyId);
        if (effect.Id is 14 or 21 or 31) return party.Count==1 && party[0].Item2==row.Id;
        return effect.Target!="party" ||
            party.Count>0 && party[0].Item2==row.Id;
    }

    private async Task RecordTreeFactAsync(GameSession s, bool login,bool properBooked=false)
    {
        if (_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not {} row ||
            (!login && (!s.SettlementPublished || s.DungeonEnteredAt==default || s.ForestRun != null))) return;
        if (!VisibleTogether(4182) && (login || !VisibleTogether(4181))) return;
        bool proper = !login && !properBooked && ActivityRecommended(s,row,clear:true);
        if (!login && !proper && !VisibleTogether(4181)) return;
        var state = await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected?.Id!=row.Id) return;
            var ids=Activities.VisibleEventIds();
            var old = ReadFestival(state,row.AccountId);
            var now=DateTimeOffset.UtcNow;
            int day = FestivalDay(now);
            if (!login && old.LastClearChar==row.Id && old.LastClearEntry==s.DungeonEnteredAt.UtcTicks) return;
            var amended=old;
            if (ids.Contains((ushort)4182) && day>=old.Tree.Day)
            {
                var p = old.Tree.At(day);
                if (login && p.LastLogin<day)
                    p = p with { LastLogin=day, LoginAll=p.LoginAll+1, LoginWeek=p.LoginWeek+1 };
                if (proper) p=p with { ProperToday=p.ProperToday+1, ProperAll=p.ProperAll+1 };
                amended=amended with {Tree=p};
            }
            if (!login && ids.Contains((ushort)4181) && JewelChannel(s) && old.ActiveRing is {} ring &&
                ring.Active(now.ToUnixTimeSeconds()) && ReadyJewelRecipe03(row,ring) && EligibleElfRing(s,ring.Effect) &&
                (ring.Set is not (21 or 31) || AppliedWatcherBonus(s,ring)) &&
                (ring.Set is not (32 or 40) || AppliedPartyBenefit(s,ring)) &&
                (ring.Set!=30 || AppliedCrowJewel(s,ring)))
            {
                int raidId=ring.Effect.Kind=="raid_clear" ? ClearedJewelRaidId(s,ring) : 0;
                amended=amended with {ActiveRing=ring.Advance(s.DungeonId,raidId)};
            }
            if (amended==old) return;
            if (!login) amended=amended with {LastClearChar=row.Id, LastClearEntry=s.DungeonEnteredAt.UtcTicks};
            var change=BeginAuctionChange(state);
            change.Added.Festivals[row.AccountId]=amended;
            if (!CommitAuctionChange(state,change))
                _log.Write($"world-tree-progress-save-failed character={row.Id}");
            else if (!login && old.ActiveRing!=amended.ActiveRing)
                RememberRing(s,row.AccountId,amended.ActiveRing);
        }
        finally { _auctionLock.Release(); }
    }

    // 4181 图鉴与 4182 挑战有独立开关。只提示图鉴已公开、挑战仍缺的组合，未见过的配方继续留给玩家发现。
    private static string? MissingTreeRecipe03(Festival account)
    {
        ulong missing=JewelAlbum(account.FoundSets & ~account.Tree.Sets);
        if (missing==0) return null;
        int index=BitOperations.TrailingZeroCount(missing);
        var set=FestivalRules.Sets[index];
        var names=FestivalRules.Gems.Where(g=>set.Key.Contains(g.Name,StringComparison.Ordinal))
            .Select(g=>FestivalName(g.Item));
        return string.Join("、",names);
    }

    // Use the same rule and progress as N2163. In the source table challenge 4/5
    // refer to text keys 05/04, so describe the verified kind, never the string suffix.
    private static string TreeProgressHint03(FestivalRules.Mission rule,int progress,TreeFacts tree,Festival account)
    {
        if (rule.Kind=="raid clear" && tree.RaidWeek>=2)
            return $"累计进度 {progress}/{rule.Goal}，本周已计入 2 次攻坚战。周四早上 6 点后可继续累计。";
        if (rule.Group=="challenge" && rule.Kind=="defense play" && tree.SongToday>0)
            return $"累计进度 {progress}/{rule.Goal}，今天已计入精灵战歌参与次数。下次早上 6 点重置后可继续累计。";
        if (rule.Kind=="jewel craft recipe" && MissingTreeRecipe03(account) is {} names)
            return $"累计进度 {progress}/{rule.Goal}，图鉴中有搭配尚未计入世界树。可找佩雅诺重新镶嵌{names}。";
        int left=rule.Goal-progress;
        string period=rule.Group=="daily"?"今天":rule.Group=="weekly"?"本周":"累计";
        string action=rule.Kind switch
        {
            "login"=>$"登录 {left} 天，每天只计一次",
            "proper dungeon clear"=>$"通关推荐地下城 {left} 次",
            "raid clear"=>$"通关攻坚战 {left} 次，每周最多计入两次",
            "defense play" when rule.Group=="challenge"=>$"参与精灵战歌 {left} 天，每天只计一次",
            "defense play"=>$"参与精灵战歌 {left} 次",
            "defense last stage"=>$"通关精灵战歌第 30 关 {left} 次",
            "defense boss"=>$"消灭精灵战歌领主 {left} 次",
            "jewel craft play"=>$"镶嵌精灵宝戒 {left} 次",
            "jewel craft recipe"=>$"发现 {left} 种新宝石组合",
            "30 sec dungeon reward"=>$"获得精灵之森奖励 {left} 次",
            "30 sec dungeon stage"=>$"通关精灵之森第 {rule.Goal} 关",
            _=>$"完成 {left} 次任务目标"
        };
        return $"{period}进度 {progress}/{rule.Goal}，还需{action}。";
    }

    // 参数只标识客户端点击的任务或积分档，门槛、物品、积分和领奖位全部取本版表。
    private Task<bool> ClaimTreeAsync(Stream stream,GameSession s,string group,int index,int shownDay,Action<string>? reason=null) =>
        FestivalOperationAsync(stream,s,4182,(_,current,day)=>
        {
            if (shownDay != day || current.Tree.Day > day || index is <0 or >=32) { reason?.Invoke("任务时间或编号已变化，请重新打开世界树。"); return null; }
            uint bit=1u<<index;
            var p=current.Tree.At(day);
            long item;
            int count;
            if (group=="point")
            {
                if (index>=FestivalRules.TreePoints.Length || (p.PointMask & bit)!=0) return null;
                var award=FestivalRules.TreePoints[index];
                if (p.Points<award.Threshold) return null;
                p=p with {PointMask=p.PointMask|bit};
                item=award.Item;
                count=award.Count;
            }
            else
            {
                var rule=FestivalRules.TreeMissions.SingleOrDefault(m=>m.Group==group && m.Id==index);
                if (rule==null) { reason?.Invoke("未找到这项任务，请重新打开世界树。"); return null; }
                var mask=group switch { "daily"=>p.DailyMask,"weekly"=>p.WeeklyMask,
                    "challenge"=>p.ChallengeMask,_=>uint.MaxValue };
                if ((mask & bit)!=0)
                {
                    reason?.Invoke("这项奖励已领取，请查看领取角色的邮箱。");
                    return null;
                }
                int progress=p.Count(rule,current);
                if (progress<rule.Goal)
                {
                    reason?.Invoke(TreeProgressHint03(rule,progress,p,current));
                    return null;
                }
                p=group switch {
                    "daily"=>p with {DailyMask=mask|bit},
                    "weekly"=>p with {WeeklyMask=mask|bit},
                    _=>p with {ChallengeMask=mask|bit}
                };
                p=p with {Points=checked(p.Points+rule.Points)};
                item=rule.Item;
                count=rule.Count;
            }
            var letters=new System.Collections.Generic.List<Letter>
            {
                new("伽拉德","精灵传说·世界树","[精灵传说·世界树]活动奖励已送达。",item,count)
            };
            // 4182 原窗只有普通和挑战两个领取组。随本次获得的点数跨档发信。
            // 进度、任务邮件和所有本次达标的奖励一起落盘，旧档不补发。
            if (group!="point" && p.Points>current.Tree.Points)
            {
                for (int k=0;k<FestivalRules.TreePoints.Length;k++)
                {
                    var reward=FestivalRules.TreePoints[k];
                    uint taken=1u<<k;
                    if (reward.Threshold<=current.Tree.Points || reward.Threshold>p.Points ||
                        (p.PointMask&taken)!=0) continue;
                    p=p with {PointMask=p.PointMask|taken};
                    letters.Add(new("伽拉德","精灵传说·世界树","[精灵传说·世界树]活动奖励已送达。",
                        reward.Item,reward.Count));
                }
            }
            return new(current with {Tree=p},null,letters.ToArray());
        });

    // 既有 C21 解析了 npc / shop / item / qty。限购与叶子、货物共用一次提交。
    private async Task<CharStore.NpcBuyResult?> BuyElderAsync(GameSession s,uint item,uint qty)
    {
        if (s.Selected is not {} row || qty==0 || !CurrentPlayer(s) || !InElfTown(s) ||
            !WorldTreeStory.Near(s,WorldTreeStory.Elder) || _store.PostgresUp) return null;
        var offer=FestivalRules.ElderShop.SingleOrDefault(o=>o.Item==item);
        if (offer==null || offer.Price<=0 || qty>int.MaxValue/offer.Price || row.Level<offer.MinLevel) return null;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if (s.Selected!=row || !CurrentPlayer(s) || !InElfTown(s) ||
                !WorldTreeStory.Near(s,WorldTreeStory.Elder) ||
                !VisibleTogether(WorldTreeStory.PortalEvent)) return null;
            var old=ReadFestival(state,row.AccountId);
            int day=FestivalDay(DateTimeOffset.UtcNow);
            int period=offer.Period switch { "daily"=>day,"weekly"=>(day-3)/7,_=>0 };
            var previous=old.Elder.GetValueOrDefault(item);
            if (previous!=null && previous.Period>period) return null;
            int used=previous!=null && previous.Period==period ? previous.Quantity : 0;
            if (offer.Cap>0 && qty>offer.Cap-used) return null;
            var edit=_store.FestivalExchange(row,[(WorldTreeStory.Reward,offer.Price*(int)qty,null)],item,(int)qty);
            if (edit==null) return null;
            var bag=CharStore.GetInventory(row);
            var gained=CharStore.GetInventory(edit.After).Where(i=>i.ItemId==item && !bag.Contains(i)).ToArray();
            if (gained.Length!=1) return null;
            var change=BeginAuctionChange(state);
            if (offer.Cap>0)
                change.Added.Festivals[row.AccountId]=old with {Elder=new(old.Elder){[item]=new(period,used+(int)qty)}};
            if (!CommitAuctionChange(state,change,edit)) return null;
            return new(edit.After,gained[0].Slot,item,gained[0].Count);
        }
        finally { _auctionLock.Release(); }
    }
}
