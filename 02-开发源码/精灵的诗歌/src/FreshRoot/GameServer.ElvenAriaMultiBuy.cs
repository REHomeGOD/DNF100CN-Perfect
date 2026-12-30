#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// 精灵咏叹调礼包：永久开放的账号累计购买多买多送。
// 只由真实点券商城 C64 购买（商品 106188/108753/108754 -> 490710857）触发。
// GM 发信、活动许愿发放、别人交易来的礼包都不计购买次数。
public sealed partial class GameServer
{
    internal const long ElvenAriaPackItem = 490710857;
    internal const long ElvenAriaMysteryBox = 490710867;

    private sealed partial record Festival
    {
        // Persisted with the rest of this account's event state in auction.json.
        public int ElvenAriaPurchased { get; init; }
        public int ElvenAriaRewarded { get; init; }
        public int ElvenAriaRewardCharId { get; init; }
    }

    internal static long ElvenAriaRewardBox(int serial) => serial switch
    {
        1 => 490710915, // 2022年耕耘礼包首购惊喜礼盒
        2 => 490710916, // 2件惊喜礼盒
        3 => 490710917, // 3件惊喜礼盒
        4 => 490710918, // 4件惊喜礼盒
        5 => 490710919, // 5件惊喜礼盒
        6 => 490710920, // 6件惊喜礼盒
        >= 7 => ElvenAriaMysteryBox, // 第7套起每套1个宝物神秘礼盒
        _ => 0
    };

    // One reward per account purchase ordinal. A cart that buys several packs
    // in one C64 request crosses every newly reached tier in that same call.
    private static List<(int Serial,long Item)> PlanElvenAriaMultiBuy(int rewardedThrough,int purchasedAfter)
    {
        var plan=new List<(int Serial,long Item)>();
        int first=Math.Max(0,rewardedThrough)+1;
        for(int serial=first;serial<=purchasedAfter;serial++)
        {
            long item=ElvenAriaRewardBox(serial);
            if(item==0)throw new InvalidDataException("多买多送档位不合法。");
            plan.Add((serial,item));
        }
        return plan;
    }

    // Caller holds _auctionLock and has already committed the actual cash-shop
    // deduction and pack delivery. Advance count + Rewarded and queue all owed
    // tier letters in one atomic auction.json save. Returns true if a mailbox
    // alarm is needed after releasing the lock.
    private bool ApplyElvenAriaMultiBuyLocked(AuctionState st,int charId,string accountId,int purchasedCopies)
    {
        var old=ReadFestival(st,accountId);
        int before=Math.Max(0,old.ElvenAriaPurchased);
        int rewarded=Math.Clamp(old.ElvenAriaRewarded,0,before);
        if(purchasedCopies<0 || before>int.MaxValue-purchasedCopies)throw new InvalidDataException("多买多送购买次数超出范围。");
        int after=before+purchasedCopies;
        int rewardThrough=Math.Max(after,rewarded);
        var rewards=PlanElvenAriaMultiBuy(rewarded,rewardThrough);
        if(rewards.Count==0 && after==before && rewarded==old.ElvenAriaRewarded && old.ElvenAriaRewardCharId==charId)return false;
        bool existed=st.Festivals.ContainsKey(accountId);
        ulong oldNext=st.NextId; int oldMailCount=st.Mails.Count;
        try
        {
            var now=AuctionNow();
            foreach(var reward in rewards)
            {
                string title=reward.Serial<=6
                    ? $"精灵咏叹调·多买多送（累计第{reward.Serial}套）"
                    : "精灵咏叹调·多买多送（7套以上）";
                string body=reward.Serial<=6
                    ? $"账号累计购买精灵咏叹调礼包达到{reward.Serial}套，赠送本档惊喜礼盒。请领取后打开；奖励仅按实际点券商城购买次数计算。"
                    : $"账号累计购买精灵咏叹调礼包达到{reward.Serial}套，第7套起每套赠送1个精灵咏叹调宝物神秘礼盒。";
                var mail=QueueAuctionMail(st,charId,accountId,"精灵咏叹调活动",title,body,0,0,
                    new List<(long,long)>{ (reward.Item,1L) });
                mail.ExpiresAt=now+365L*86400L;
            }
            st.Festivals[accountId]=old with{
                ElvenAriaPurchased=after,ElvenAriaRewarded=Math.Max(rewarded,after),ElvenAriaRewardCharId=charId};
            if(!SaveAuctionState(st))throw new IOException("多买多送保存失败");
            _log.Write($"DIAG elven-aria-multibuy char={charId} before={before} added={purchasedCopies} after={after} rewards=[{string.Join(",",rewards.Select(r=>$"{r.Serial}:{r.Item}"))}] saved=True");
            return rewards.Count>0;
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or OverflowException)
        {
            st.NextId=oldNext;
            if(st.Mails.Count>oldMailCount)st.Mails.RemoveRange(oldMailCount,st.Mails.Count-oldMailCount);
            if(existed)st.Festivals[accountId]=old;else st.Festivals.Remove(accountId);
            _log.Write($"DIAG elven-aria-multibuy-failed before={before} added={purchasedCopies} err={ex.Message}");
            return false;
        }
    }

    private async Task GrantElvenAriaMultiBuyAsync(int charId,string accountId,int purchasedCopies)
    {
        if(purchasedCopies<=0 || charId<=0 || string.IsNullOrEmpty(accountId))return;
        AuctionState st;
        try { st=await EnsureAuctionStateAsync(); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            _log.Write($"DIAG elven-aria-multibuy-state-unavailable count={purchasedCopies} err={ex.Message}");
            return;
        }
        bool notify;
        await _auctionLock.WaitAsync();
        try { notify=ApplyElvenAriaMultiBuyLocked(st,charId,accountId,purchasedCopies); }
        finally { _auctionLock.Release(); }
        if(notify)await AlarmMailboxAsync(charId);
    }

    internal static string ElvenAriaMultiBuySelfTest()
    {
        var checks=new List<(string Name,bool Ok)>();
        void Check(string name,bool ok)=>checks.Add((name,ok));
        Check("tier1-box",ElvenAriaRewardBox(1)==490710915);
        Check("tier6-box",ElvenAriaRewardBox(6)==490710920);
        Check("tier7-mystery",ElvenAriaRewardBox(7)==ElvenAriaMysteryBox);
        Check("tier20-mystery",ElvenAriaRewardBox(20)==ElvenAriaMysteryBox);
        Check("tier0-none",ElvenAriaRewardBox(0)==0);
        var plan=PlanElvenAriaMultiBuy(0,3);
        Check("cart-crosses-tiers",plan.Count==3 && plan[0].Serial==1 && plan[2].Item==490710917);
        Check("already-rewarded-empty",PlanElvenAriaMultiBuy(3,3).Count==0);
        var late=PlanElvenAriaMultiBuy(6,8);
        Check("late-tiers-mystery",late.Count==2 && late.All(r=>r.Item==ElvenAriaMysteryBox));
        int failed=checks.Count(c=>!c.Ok);
        return $"elven-aria-multibuy-selftest {(failed==0?"PASS":"FAIL")} "+
            string.Join(" ",checks.Select(c=>$"{c.Name}={(c.Ok?1:0)}"));
    }

    // Startup reconciliation: covers a crash between the cash-shop commit and
    // the promotion-letter commit, and the one verified legacy purchase made
    // before the permanent ledger existed. Idempotent because Rewarded advances
    // in the same save as the letters.
    internal async Task<int> ReconcileElvenAriaMultiBuyAsync()
    {
        AuctionState st;
        try { st=await EnsureAuctionStateAsync(); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            _log.Write($"DIAG elven-aria-multibuy-reconcile-unavailable err={ex.Message}");
            return 0;
        }
        var notify=new List<int>();
        await _auctionLock.WaitAsync();
        try
        {
            foreach(var pair in st.Festivals.Where(p=>p.Value.ElvenAriaRewarded<Math.Max(0,p.Value.ElvenAriaPurchased)).ToArray())
            {
                int charId=pair.Value.ElvenAriaRewardCharId;
                var row=_store.FindCharacter(charId);
                if(row==null || row.AccountId!=pair.Key)
                    row=_store.ListCharacters(pair.Key).FirstOrDefault();
                if(row==null)
                {
                    _log.Write($"DIAG elven-aria-multibuy-reconcile-nochar");
                    continue;
                }
                if(ApplyElvenAriaMultiBuyLocked(st,row.Id,pair.Key,0))notify.Add(row.Id);
            }
        }
        finally { _auctionLock.Release(); }
        foreach(int charId in notify)await AlarmMailboxAsync(charId);
        return notify.Count;
    }
}
