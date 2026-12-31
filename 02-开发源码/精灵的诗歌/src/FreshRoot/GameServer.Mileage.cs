using System;using System.Collections.Generic;using System.IO;using System.Linq;using System.Threading.Tasks;
namespace FreshRoot;

// 商城積分（活動 2602，預設關閉）。協定依我方 DNF.exe 核對：
// C1911 正文 17B，前 13B 未初始化，末尾 U32 只有 0/1/2 三種呼叫值、
// 不帶任務/里程碑編號，所以伺服器端一次領全部可領（任務點數＋里程碑積分），
// 領取位與積分同一次存檔，重送不會重複領。S1/1911 成功只送 U8 1，
// 失敗送 U8 0＋U32 錯誤碼（0x3e2990）。
// N2091 548B：U32 累計任務點數＋4×U8 里程碑已領＋10×12 任務＋35×12 成就（0x3e0370）。
// N2092：U32 任務行數＋12B/行＋U32 成就行數＋12B/行（0x3e0510）。
// N413：U8 0＋U32 餘額＋U32 累計獲得＋U32 當日獲得（0x3067030）。
// N524：U8 10＋U32 變動前＋U32 變動後＋U32 累計獲得＋U32 當日獲得（0x307b450，
// U8=10 才顯示積分增減訊息）。
// 成就區：PVF 沒有成就目標/獎勵定義（只有字串），先送全 0、不發獎，見 040 結果。
public sealed partial class GameServer
{
    private bool MileageOpen() => Activities.Enabled(MileageCN.Event);
    private static DateTimeOffset TaipeiNow() => DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
    private static int TaipeiDay() { var n=TaipeiNow(); return n.Year*10000+n.Month*100+n.Day; }
    // 任務每週四 06:00 初始化（字串 chn_mileage_mission_guide_00）。
    private static long MileageWeekKey(DateTimeOffset taipei)
    {
        var anchor=taipei.Date.AddHours(6);
        if (taipei<anchor) anchor=anchor.AddDays(-1);
        int back=((int)anchor.DayOfWeek-(int)DayOfWeek.Thursday+7)%7;
        return new DateTimeOffset(anchor.AddDays(-back),taipei.Offset).ToUnixTimeSeconds();
    }
    private static void MileageRefresh(CharStore.MileageState st)
    {
        long week=MileageWeekKey(TaipeiNow());
        if (st.WeekKey!=week)
        {
            if (st.WeekKey!=-1) { st.Progress=new int[10]; st.ClaimedMask=0; st.StageMask=0; }
            st.WeekKey=week;
        }
        int day=TaipeiDay();
        if (st.DailyDay!=day) { st.DailyDay=day; st.DailyEarned=0; }
        if (st.LastLoginDay!=day)
        {
            st.LastLoginDay=day;
            st.Progress[0]=Math.Min(MileageCN.Missions[0].Goal,st.Progress[0]+1);
        }
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (st.OnlineAnchorUnix>0 && now>st.OnlineAnchorUnix)
            st.Progress[3]=(int)Math.Min(MileageCN.Missions[3].Goal,
                st.Progress[3]+Math.Min(now-st.OnlineAnchorUnix,86400));
        st.OnlineAnchorUnix=now;
    }
    private static void MileageEarn(CharStore.MileageState st,long amount)
    {
        if (amount<=0) return;
        st.Balance=(int)Math.Min(int.MaxValue,(long)st.Balance+amount);
        st.TotalEarned+=amount;
        st.DailyEarned=(int)Math.Min(int.MaxValue,(long)st.DailyEarned+amount);
    }
    private static byte[] MileageWallet413(CharStore.MileageState st)
    {
        var w=new List<byte>{0};
        Wire.PutU32(w,(uint)Math.Max(0,st.Balance));
        Wire.PutU32(w,(uint)Math.Clamp(st.TotalEarned,0,int.MaxValue));
        Wire.PutU32(w,(uint)Math.Max(0,st.DailyEarned));
        return w.ToArray();
    }
    private static byte[] MileageChange524(int before,CharStore.MileageState st)
    {
        var w=new List<byte>{10};
        Wire.PutU32(w,(uint)Math.Max(0,before));
        Wire.PutU32(w,(uint)Math.Max(0,st.Balance));
        Wire.PutU32(w,(uint)Math.Clamp(st.TotalEarned,0,int.MaxValue));
        Wire.PutU32(w,(uint)Math.Max(0,st.DailyEarned));
        return w.ToArray();
    }
    private static byte[] MileageState2091(CharStore.MileageState st)
    {
        var w=new List<byte>();
        Wire.PutU32(w,(uint)st.Points);
        for (int i=0;i<4;i++) w.Add((byte)((st.StageMask>>i&1)!=0?1:0));
        for (int i=0;i<10;i++)
        {
            Wire.PutU32(w,(uint)MileageCN.Missions[i].Id);
            Wire.PutU32(w,(uint)Math.Max(0,st.Progress[i]));
            w.Add((byte)((st.ClaimedMask>>i&1)!=0?1:0)); w.Add(0); w.Add(0); w.Add(0);
        }
        for (int i=0;i<35;i++) { Wire.PutU32(w,0); Wire.PutU32(w,0); Wire.PutU32(w,0); }
        return w.ToArray();
    }
    private static byte[] MileageRows2092(CharStore.MileageState st)
    {
        var w=new List<byte>();
        Wire.PutU32(w,10);
        for (int i=0;i<10;i++)
        {
            Wire.PutU32(w,(uint)MileageCN.Missions[i].Id);
            Wire.PutU32(w,(uint)Math.Max(0,st.Progress[i]));
            w.Add((byte)((st.ClaimedMask>>i&1)!=0?1:0)); w.Add(0); w.Add(0); w.Add(0);
        }
        Wire.PutU32(w,0);
        return w.ToArray();
    }
    private async Task SendMileageStateAsync(Stream stream,GameSession s,CharStore.MileageState st)
    {
        await SendAsync(stream,s,0,413,MileageWallet413(st),"mileage-wallet413");
        await SendAsync(stream,s,0,2091,MileageState2091(st),"mileage-state2091");
    }
    private async Task PublishMileageAsync(Stream stream,GameSession s)
    {
        if (!MileageOpen() || !CurrentPlayer(s) || s.Selected==null) return;
        var st=_store.GetMileage(s.Account);
        MileageRefresh(st);
        var saved=_store.SaveMileage(s.Selected,st);
        if (saved!=null) ApplyTicketRow(s,saved);
        await SendMileageStateAsync(stream,s,st);
    }
    // C1911：領全部可領（任務完成先入點數，再依累計點數領里程碑積分）。
    private async Task HandleMileageClaimAsync(Stream stream,GameSession s,byte[] body)
    {
        async Task Fail(uint code)
        {
            var w=new List<byte>{0}; Wire.PutU32(w,code);
            await SendAsync(stream,s,1,1911,w.ToArray(),"mileage-claim1911-fail");
        }
        if (!CurrentPlayer(s) || s.Selected==null || body.Length<17) { await Fail(1); return; }
        if (!MileageOpen()) { await Fail(1); return; }
        var before=s.Selected;
        var st=_store.GetMileage(s.Account);
        MileageRefresh(st);
        int balanceBefore=st.Balance;
        for (int i=0;i<10;i++)
            if ((st.ClaimedMask>>i&1)==0 && st.Progress[i]>=MileageCN.Missions[i].Goal)
                st.ClaimedMask|=1<<i;
        for (int i=0;i<4;i++)
            if ((st.StageMask>>i&1)==0 && st.Points>=MileageCN.Stages[i].Points)
            { st.StageMask|=1<<i; MileageEarn(st,MileageCN.Stages[i].Mileage); }
        var saved=_store.SaveMileage(before,st);
        if (saved==null) { await Fail(1); return; }
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,1911,new byte[]{1},"mileage-claim1911");
        if (st.Balance!=balanceBefore)
            await SendAsync(stream,s,0,524,MileageChange524(balanceBefore,st),"mileage-change524");
        await SendMileageStateAsync(stream,s,st);
    }
    // 進度累積（活動開著才記）：index 為 Missions 序號。
    private async Task MileageProgressAsync(Stream stream,GameSession s,int index,long amount)
    {
        if (!MileageOpen() || !CurrentPlayer(s) || s.Selected==null || amount<=0) return;
        var st=_store.GetMileage(s.Account);
        MileageRefresh(st);
        int goal=MileageCN.Missions[index].Goal;
        if (st.Progress[index]>=goal) return;
        st.Progress[index]=(int)Math.Min(goal,st.Progress[index]+amount);
        var saved=_store.SaveMileage(s.Selected,st);
        if (saved==null) return;
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,0,2092,MileageRows2092(st),"mileage-rows2092");
    }
    // 點券消費返還：op64 後依實際扣掉的點券計算，不改既有扣款結果。
    private async Task MileageRebateAsync(Stream stream,GameSession s,CharRow before,byte[] body)
    {
        if (!MileageOpen() || before==null || s.Selected?.Id!=before.Id || !CurrentPlayer(s)) return;
        long spent=(long)CharStore.GetCera(before)-CharStore.GetCera(s.Selected);
        if (spent<=0) return;
        uint sku=body is {Length:>=11} ? BitConverter.ToUInt32(body,7) : 0;
        if (MileageCN.Offers.ContainsKey(sku)) return; // 積分商店購買不返還
        long rebate=Math.Min(MileageCN.Rebate(sku,spent),MileageCN.CashMileageCap);
        if (rebate<=0) return;
        var st=_store.GetMileage(s.Account);
        MileageRefresh(st);
        int balanceBefore=st.Balance;
        MileageEarn(st,rebate);
        var saved=_store.SaveMileage(s.Selected,st);
        if (saved==null) return;
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,0,524,MileageChange524(balanceBefore,st),"mileage-rebate524");
        await SendAsync(stream,s,0,413,MileageWallet413(st),"mileage-wallet413");
    }
    // 積分商店購買（C64 商品編號落在 mileageshop_chn.etc 時攔截）。
    // 回傳 true 表示已處理；活動關閉時不攔截，維持既有商城流程。
    private async Task<bool> BuyMileageBasketAsync(Stream stream,GameSession s,byte[] body)
    {
        if (!MileageOpen() || body.Length<4 || body[1]!=0 || body[3]!=0 ||
            body[2]<1 || body[2]>32 || body.Length!=4+15*body[2]) return false;
        var skus=new List<uint>();
        for (int i=0;i<body[2];i++) skus.Add(BitConverter.ToUInt32(body,7+15*i));
        if (!skus.All(k=>MileageCN.Offers.ContainsKey(k))) return false;
        async Task Reject(ushort error)
        {
            await SendAsync(stream,s,1,64,Packets.CashShopRejected(error,skus[0]),"mileage-buy64-rejected");
            var cur=_store.GetMileage(s.Account);
            await SendAsync(stream,s,0,413,MileageWallet413(cur),"mileage-wallet413");
        }
        if (!CurrentPlayer(s) || s.Selected==null || s.Phase!="Town") { await Reject(20); return true; }
        var st=_store.GetMileage(s.Account);
        MileageRefresh(st);
        long price=skus.Sum(k=>(long)MileageCN.Offers[k].Price);
        foreach (var group in skus.GroupBy(k=>k))
            if (MileageCN.PurchaseLimits.TryGetValue(group.Key,out int limit) &&
                st.Purchases.GetValueOrDefault(group.Key)+group.Count()>limit)
            { await Reject(20); return true; }
        if (st.Balance<price) { await Reject(20); return true; }
        int balanceBefore=st.Balance;
        st.Balance-=(int)price;
        foreach (var group in skus.GroupBy(k=>k))
            st.Purchases[group.Key]=st.Purchases.GetValueOrDefault(group.Key)+group.Count();
        // 任務 9：在積分商城購買 3 次 [每日]積分禮袋（商品 1000289）。
        int dailyBags=skus.Count(k=>k==1000289);
        if (dailyBags>0)
            st.Progress[8]=Math.Min(MileageCN.Missions[8].Goal,st.Progress[8]+dailyBags);
        var grants=skus.GroupBy(k=>MileageCN.Offers[k].Item)
            .Select(g=>(g.Key,g.Sum(k=>MileageCN.Offers[k].Count))).ToList();
        var saved=_store.SaveMileage(s.Selected,st,grants);
        if (saved==null) { await Reject(20); return true; }
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,64,Packets.CashShopPurchased(skus[0],skus.Count,skus.Count),"mileage-buy64");
        if (st.Balance!=balanceBefore)
            await SendAsync(stream,s,0,524,MileageChange524(balanceBefore,st),"mileage-change524");
        else
            await SendAsync(stream,s,0,413,MileageWallet413(st),"mileage-wallet413");
        await SendItemMain13Async(stream,s);
        return true;
    }
    // 積分袋使用（C507 action 72）。回傳 true 表示已處理。
    private async Task<bool> UseMileageBagAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length!=19 || BitConverter.ToUInt32(body,7)!=72) return false;
        if (!MileageOpen() || !CurrentPlayer(s) || s.Selected==null) return false;
        ushort slot=BitConverter.ToUInt16(body,0);
        if (body[2]!=0 || BitConverter.ToUInt32(body,3)!=0 ||
            BitConverter.ToUInt32(body,11)!=0 || BitConverter.ToUInt32(body,15)!=0) return false;
        var item=CharStore.GetInventory(s.Selected).FirstOrDefault(i=>i.Slot==slot);
        if (!MileageCN.Bags.TryGetValue((int)item.ItemId,out int amount)) return false;
        async Task Fail()
        {
            await SendTicket507FailAsync(stream,s,slot,72);
        }
        if (s.Phase!="Town") { await Fail(); return true; }
        var st=_store.GetMileage(s.Account);
        MileageRefresh(st);
        int balanceBefore=st.Balance;
        MileageEarn(st,amount);
        var saved=_store.SaveMileage(s.Selected,st,null,slot,(int)item.ItemId);
        if (saved==null) { await Fail(); return true; }
        ApplyTicketRow(s,saved);
        var ack=new byte[8];ack[0]=1;BitConverter.GetBytes(slot).CopyTo(ack,1);BitConverter.GetBytes(72u).CopyTo(ack,4);
        await SendAsync(stream,s,1,507,ack,"mileage-bag507");
        await SendItemMain13Async(stream,s);
        await SendAsync(stream,s,0,524,MileageChange524(balanceBefore,st),"mileage-change524");
        await SendAsync(stream,s,0,413,MileageWallet413(st),"mileage-wallet413");
        return true;
    }
    internal static string MileageSelfTest()
    {
        var st=new CharStore.MileageState{AccountId="selftest",WeekKey=MileageWeekKey(TaipeiNow())};
        st.Progress[0]=3; st.Progress[1]=2; st.Progress[2]=15; // 100+150+120=370 點
        for (int i=0;i<10;i++)
            if (st.Progress[i]>=MileageCN.Missions[i].Goal) st.ClaimedMask|=1<<i;
        int earned=0;
        for (int i=0;i<4;i++)
            if ((st.StageMask>>i&1)==0 && st.Points>=MileageCN.Stages[i].Points)
            { st.StageMask|=1<<i; earned+=MileageCN.Stages[i].Mileage; }
        bool claimOk=st.Points==370 && earned==50 && st.StageMask==1;
        // 重送：再跑一次領取不應再發。
        int earned2=0;
        for (int i=0;i<4;i++)
            if ((st.StageMask>>i&1)==0 && st.Points>=MileageCN.Stages[i].Points)
            { st.StageMask|=1<<i; earned2+=MileageCN.Stages[i].Mileage; }
        bool idempotent=earned2==0;
        bool packets=MileageState2091(st).Length==548 &&
            MileageWallet413(st).Length==13 && MileageChange524(0,st).Length==17 &&
            MileageRows2092(st).Length==4+120+4;
        bool rebate=MileageCN.Rebate(999999,10000)==300 &&
            MileageCN.Rebate(102930,10000)==232 && MileageCN.Rebate(103938,10000)==0;
        bool catalog=MileageCN.Offers[1000289].Price==0 && MileageCN.Bags[490710932]==20 &&
            MileageCN.Stages[3]==(800,200);
        bool ok=claimOk&&idempotent&&packets&&rebate&&catalog;
        return $"mileage-selftest {(ok?"PASS":"FAIL")} points={st.Points} earned={earned} " +
               $"2091={MileageState2091(st).Length} rebate3pct={MileageCN.Rebate(999999,10000)}";
    }
}
