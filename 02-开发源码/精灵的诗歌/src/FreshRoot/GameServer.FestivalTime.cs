#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public PlayTime ExploreTime { get; init; } = new();
        public PlayTime WelfareTime { get; init; } = new();
    }

    private sealed record PlayTime(long Through=0,long TotalMs=0,int Day=-1,long TodayMs=0)
    {
        // 只取同一账号尚未入账的区间。不从上次离线时间补算，不把开启活动的时长记给角色。
        internal PlayTime Add(long start,DateTimeOffset now)
        {
            int day=FestivalDay(now);
            long end=now.ToUnixTimeMilliseconds();
            long from=Math.Max(start,Through);
            if (end<=from || day<Day) return this;
            var china=now.ToOffset(TimeSpan.FromHours(8));
            long boundary=new DateTimeOffset(china.AddHours(-6).Date.AddHours(6),china.Offset).ToUnixTimeMilliseconds();
            return new(end,checked(TotalMs+end-from),day,checked((Day==day ? TodayMs : 0)+end-Math.Max(from,boundary)));
        }
    }

    internal sealed record FestivalSample(string Account,int Character,long Tick,long At,long Revision,
        bool Explore,bool Fruit,bool Honey)
    {
        internal ActivityControl.OnlineChanges Changes { get; init; }
    }

    private async Task RecordFestivalTimeAsync(GameSession s,bool leaving=false,bool flush=false)
    {
        var prior=s.FestivalSample;
        if (_store.PostgresUp || s.Selected is not {} row || !CurrentPlayer(s) || s.Account!=row.AccountId ||
            s.Phase is not ("Town" or "Dungeon" or "DungeonSelect"))
        {
            s.FestivalSample=null;
            return;
        }
        var (settings,changes,now,tick)=Activities.ReadOnlineSettings();
        var ids=ActivityControl.VisibleEventIds(settings);
        bool explore=ids.Contains((ushort)389), fruit=ids.Contains((ushort)322);
        bool honey=ids.Contains(HoneyTimeCN.Id);
        if (!explore && !fruit && !honey) { s.FestivalSample=null; return; }
        var next=new FestivalSample(row.AccountId,row.Id,tick,now.ToUnixTimeMilliseconds(),
            settings.Revision,explore,fruit,honey) { Changes=changes };
        if (prior==null || prior.Account!=next.Account || prior.Character!=next.Character ||
            tick<prior.Tick || next.At<prior.At)
        {
            s.FestivalSample=leaving ? null : next;
            return;
        }
        // 只结算全程开启的项目。修改其他活动不截断本项目，关后重开不补停开时间。
        bool addJourney=explore && prior.Explore && prior.Changes.Journey==changes.Journey;
        bool addFruit=fruit && prior.Fruit && prior.Changes.Fruit==changes.Fruit;
        bool addHoney=honey && prior.Honey && prior.Changes.Honey==changes.Honey;
        if (!addJourney && !addFruit && !addHoney)
        {
            s.FestivalSample=leaving ? null : next;
            return;
        }
        if (tick==prior.Tick || next.At==prior.At ||
            !leaving && !flush && tick-prior.Tick<60_000 && prior.Revision==next.Revision)
        {
            if (leaving) s.FestivalSample=null;
            return;
        }
        long from=Math.Max(prior.At,next.At-(tick-prior.Tick));
        var state=await EnsureAuctionStateAsync();
        string[] fruitBoxes=[];
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected?.Id!=row.Id || s.FestivalSample!=prior) return;
            var old=ReadFestival(state,row.AccountId);
            // 等锁和拟信期间如有一项被关闭，只撤下该项。每次重算至少去掉一项，未提交的信件不会发布。
            var current=Activities.OnlineMarkers();
            while (true)
            {
                addJourney &= current.Journey==changes.Journey;
                addFruit &= current.Fruit==changes.Fruit;
                addHoney &= current.Honey==changes.Honey;
                if (!addJourney && !addFruit && !addHoney)
                {
                    s.FestivalSample=leaving ? null : next;
                    return;
                }
                var change=BeginAuctionChange(state);
                var updated=old with
                {
                    ExploreTime=addJourney ? old.ExploreTime.Add(from,now) : old.ExploreTime,
                    WelfareTime=addFruit ? old.WelfareTime.Add(from,now) : old.WelfareTime,
                    HoneyTime=addHoney ? old.HoneyTime.Credit(from,now) : old.HoneyTime
                };
                change.Added.Festivals[row.AccountId]=updated;
                bool sent=addFruit && DeliverJuiceMaterials03(change.Added,row,old.WelfareTime,from,now,settings);
                current=Activities.OnlineMarkers();
                if (addJourney && current.Journey!=changes.Journey ||
                    addFruit && current.Fruit!=changes.Fruit ||
                    addHoney && current.Honey!=changes.Honey) continue;
                if (!CommitAuctionChange(state,change)) return;
                s.FestivalSample=leaving ? null : next;
                if (leaving) return;
                if (addJourney && old.Journey.Taken is {Length:12} taken && taken[6] is >=0 and <9)
                {
                    int goal=DanjinJourneyTable.Tasks[6].Goals[taken[6]];
                    if (JourneyValue(old,6)<goal && JourneyValue(updated,6)>=goal) MarkJourneyChange(s,row.Id);
                }
                if (sent)
                {
                    var after=change.Added.Festivals[row.AccountId].FruitTime03;
                    fruitBoxes=OnlineWelfare03.Arrived(old.FruitTime03.Day,old.FruitTime03.Sent,after.Day,after.Sent);
                }
                break;
            }
        }
        finally { _auctionLock.Release(); }
        if (fruitBoxes.Length==0) return;
        await AlarmMailboxAsync(row.Id);
        s.FruitReminder=(Environment.TickCount64+3_000,row.Id);
        _log.Write($"DIAG fruit-mail char={row.Id} phase={s.Phase} boxes={fruitBoxes.Length}");
        // 决斗场景收到活动文字会弹英文断言，只留邮箱提醒。
        if (s.Stream is {} stream && CurrentPlayer(s) && s.Selected?.Id==row.Id && !DuelChannel(s))
            await ActivityFeedbackAsync(stream,s,"在线福利 · "+string.Join("、",fruitBoxes)+" 已寄到邮箱，请点右下角邮件图标收取。");
    }

    // 玩家反映水果信单独寄到时右下角没有图标，再来一封信才显示。
    // 下一次心跳补发一次相同的未读数，已读完则不发。
    private async Task RepeatFruitReminderAsync(GameSession s)
    {
        var (tick,character)=s.FruitReminder;
        if (tick==0 || Environment.TickCount64<tick) return;
        s.FruitReminder=default;
        if (s.Selected?.Id!=character || !CurrentPlayer(s)) return;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        bool unread;
        try { unread=UnreadMailCount(state,character,s.Account??"",AuctionNow())>0; }
        finally { _auctionLock.Release(); }
        if (unread) await AlarmMailboxAsync(character);
    }
}
