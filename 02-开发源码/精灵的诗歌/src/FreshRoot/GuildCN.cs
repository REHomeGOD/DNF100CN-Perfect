#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
namespace FreshRoot;

// All times are CN service days. Keep the personal ledger on the character
// through a leave or a change of guild, so a daily/weekly receipt cannot reset.
internal sealed record GuildMember(int Guild=0, int Left=-1, int Login=-1, int Speech=-1,
    int Week=-1, int Points=0, int Month=0, int Monthly=0, int ClaimedMonth=0,
    int Due=0, long LastClear=0, bool SoloGoal=false, string Memo="",
    Dictionary<int,int>? Bought=null, int ScrollDay=-1, int[]? Scrolls=null,
    long ElixirUntil=0, long ElixirNext=0, int HallDay=-1, Dictionary<int,GuildExpiry>? Timed=null, long Total=0, int Grade=0,
    int FestDay=-1, int FestDance=0, int FestWeek=-1, int FestDanceWeek=0,
    int FestRps=0, int FestRpsWins=0, int FestQuestDay=-1, GuildEntryLedger? Entries=null, Dictionary<int,long>? ItemReadyAt=null);
internal sealed record GuildExpiry(int Week,int Count);
internal sealed record GuildGroup(int Id, string Name, int Leader, int Created, string Notice="",
    int Xp=0, int Funds=0, int Crystals=0, int Tier=1, long Promotion=0, int Wins=0,
    string Introduction="", byte JoinMode=0, uint Tags=0,
    int[]? FacilityLevels=null, long[]? FacilityContracts=null,
    int RankMonth=0, int[]? RankLast=null, int RankPrev=0, int RankClears=0,
    GuildSmallGroup[]? SmallGroups=null, int NextSmallGroupId=1,
    GuildHongbao[]? Hongbaos=null, int NextHongbaoId=1, GuildPurification? Purity=null,
    GuildCrystalOrder? CrystalOrder=null);
internal sealed record GuildCrystalOrder(int Benefit,int Amount,long Until);
// Guild small group (dof100service console-v4.2 LocalGuildSmallGroup):
// leader is also in Members; private groups carry a 1-4 char password.
// Optional save fields, old guilds load with no groups.
internal sealed record GuildSmallGroup(int Id,string Name,string Text,string Password,int Leader,int[] Members);
// Guild hongbao (dof100service console-v4.2 LocalGuildHongbao):
// item tiers/prices/percent from PVF etc/chn_hongbao; takers are
// per account. Optional save fields, old guilds load empty.
internal sealed record GuildHongbao(int Id,int Item,string Sender,int Shares,int Total,long ExpiresAt,GuildHongbaoTaker[] Takers);
internal sealed record GuildHongbaoTaker(string Account,string Name,int Amount,long At);
// Guild applications/directory ported from hackno0/dnf100-cn-mysql
// (100CN snapshot 32f1b58), adapted to the local file store. New save
// fields are optional with defaults, so existing guilds load unchanged:
// JoinMode 0 = leader approval, 1 = instant join.
internal sealed record GuildApplication(int Guild,int Character,string Account,string Message,byte Group,long Created);
internal sealed record GuildDirectoryEntry(GuildGroup Group,CharRow Leader,int Members);
internal sealed record GuildApplicationReply(bool Ok,string Message,GuildDirectoryEntry? Guild=null,bool Joined=false,CharRow? Target=null);
internal sealed record GuildBook(int Serial,Dictionary<int,GuildGroup> Groups,Dictionary<int,GuildMember> People,
    Dictionary<string,GuildApplication>? Applications=null)
{
    internal static GuildBook Empty()=>new(0,[],[],[]);
    internal GuildBook Copy()=>new(Serial,new(Groups),new(People),Applications==null?[]:new(Applications));
}
internal sealed record GuildView(int Character,GuildGroup Group, GuildMember Self, CharRow Leader,
    (CharRow Row,GuildMember Member)[] Members, int Coins);
internal enum GuildAction
{
    Check,Create,Join,Leave,Disband,Delegate,Expel,Announce,Memo,Login,Speech,
    Clear,Goal,Claim,Donate,Promote,Visit,Buy,Use,Status,Appoint,HallUpgrade,HallContract,Produce
}
internal sealed record GuildReply(bool Ok,string Message,CharRow Row,int Slot=-1,long Count=0,int Reward=0,int Amount=0,int Error=0);
internal sealed record GuildOffer(int Item,int Currency,int Cost,int Limit=0,int Output=0,int Amount=0);
internal static partial class GuildCN
{
    internal const int MemberLimit=300,ApplicationLimit=32;
    internal const int Cost=300000,Coin=490011648,Potion=10153528,Shop=241,Merchant=400001061;
    internal const int MonthlyGoal=1100;
    internal const int GuardianStone=400001060;
    internal const uint PurificationAction=167;
    // [guild dungeon clear count] <dungeon> 0 1, one ordinary gauge increment.
    internal static uint ScrollDungeon(long item)=>item switch {
        10161078=>8504,10161079=>8507,10161080=>8505,
        10161081=>8503,10161082=>8508,10161083=>8500,_=>0
    };
    internal static bool CraftSecret(long item)=>item is 490001533 or 490001534;
    // guildreform.etc [npc benefit info]，守护石的五档 pure will crystal craft。
    internal const int CrystalCap=5000,CrystalSeconds=1440*60;
    internal static readonly (int Benefit,int Price,int Amount)[] CrystalRecipes=
        [(0,0,0),(1004,10000,1),(1009,30000,3),(1014,50000,5),(1019,100000,7),(1024,200000,10)];
    // 沒有生產單時原樣返回，公會其他資料不受影響。
    private static GuildGroup SettleCrystals(GuildGroup group,long unix)=>
        group.CrystalOrder is {Amount:>0,Until:>0} order && unix>=order.Until &&
        group.Crystals<=CrystalCap-order.Amount &&
        Array.Exists(CrystalRecipes,r=>r.Benefit==order.Benefit&&r.Amount==order.Amount)
            ?group with {Crystals=group.Crystals+order.Amount,CrystalOrder=null}:group;
    internal static readonly int Minimum=100;
    internal static readonly int Fame=7743;
    internal static readonly int SoloBonus=0;
    internal static bool Solo=>SoloBonus>0;
    static partial void SoloRules(ref int level,ref int fame,ref int bonus);
    static GuildCN() => SoloRules(ref Minimum,ref Fame,ref SoloBonus);
    static partial void ExtraSoloClear(GameSession run,int level,ref bool valid);
    internal static bool QualifiesForSolo(GameSession run,int level,bool recommended)
    {
        if(!Solo || run.PartyId!=0 || run.SpecialRunKind!=0)return false;
        bool valid=recommended;
        ExtraSoloClear(run,level,ref valid);
        return valid;
    }
    internal static bool Eligible(CharRow row)=>row.Level>=Minimum&&(Fame==0||AradRoster.GrowthFame(row)>=Fame);
    internal static bool ValidName(string text)=>text.Length is >=2 and <=16 && text.All(char.IsLetterOrDigit) &&
        Encoding.GetEncoding(54936).GetByteCount(text)<=16;
    internal static bool Line(string value,int limit)=>!string.IsNullOrWhiteSpace(value)&&
        !value.Any(char.IsControl)&&Encoding.GetEncoding(54936).GetByteCount(value)<=limit;
    // etc/guildreform.etc [guild level exp], 10 levels per class.
    internal static readonly int[] Goals=[
        150000,305250,465934,632241,804370,982523,1166911,1357753,1555274,1759709,
        2394478,3051465,3731446,4435226,5163638,5917545,6697839,7505443,8341313,9206439,
        11892654,14672886,17550427,20528681,23611175,26801556,30103600,33521215,37058447,40719483,
        49139864,57854958,66875081,76210908,85873489,95874260,106225059,116938135,128026169,139502284,
        159298583,179787752,200994042,222942552,245659260,269171053,293505758,318692178,344760123,371740446];
    internal static int Level(GuildGroup group)=>Math.Min(group.Tier*10,1+Goals.Count(t=>group.Xp>=t));
    internal static readonly int[] FundsCap=[0,2000000,3000000,5000000,7000000,10000000];
    internal static readonly int[] CoinCap=[0,10000,12000,15000,20000,25000];
    internal static readonly int[] UpgradeCost=[0,100000,200000,300000,500000];
    internal static readonly int[] CrystalCost=[0,1,15,30,50];
    internal static readonly int[] UpgradeMinutes=[0,5,7,10,15];
    internal static readonly string[] Tiers=["","初级","中级","高级","守护之翼","征服之翼"];
    internal static int Coins(CharRow row)=>(int)Math.Clamp(CharStore.GetInventory(row).Where(i=>i.ItemId==Coin).Sum(i=>i.Count),0,int.MaxValue);
    internal static int Weekly(int points)=>points switch {
        <=0=>0,<=1000=>300,<=3000=>500,<=5000=>700,<=8000=>1000,<=10000=>1500,<=15000=>2000,_=>2500};
    internal static (int Day,int Week,int Month) Period(DateTimeOffset now)
    {
        var cn=now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        int day=DateOnly.FromDateTime(cn.Date).DayNumber;
        return (day,(day-new DateOnly(1970,1,1).DayNumber)/7,cn.Year*100+cn.Month);
    }
    internal static GuildMember Roll(GuildMember member,DateTimeOffset now)
    {
        // Older saves have no lifetime total; floor it at the known
        // weekly/monthly counters, then keep it through period resets.
        member=member with {Total=Math.Max(member.Total,Math.Max(member.Points,member.Monthly))};
        var (day,week,month)=Period(now);
        if(week>member.Week)
            member=member with {Week=week,Due=checked(member.Due+Weekly(member.Points)),Points=0,Bought=null};
        if(month>member.Month)member=member with {Month=month,Monthly=0};
        if(day>member.ScrollDay)member=member with {ScrollDay=day,Scrolls=null};
        return member;
    }
    internal static GuildGroup Roll(GuildGroup group,long unix)=>SettleCrystals(RollTier(group,unix),unix);
    private static GuildGroup RollTier(GuildGroup group,long unix)=>group.Promotion>0&&unix>=group.Promotion&&group.Tier<5
        ?group with {Tier=group.Tier+1,Promotion=0}:group;
    internal static GuildMember Earn(GuildMember m,int amount)=>m with {Points=checked(m.Points+amount),Monthly=checked(m.Monthly+amount),Total=checked(m.Total+amount)};
    // NPC 400001061, ItemShop/Agitwar_Reward.shp and the item [need material] rows.
    internal static GuildOffer? Offer(int id)=>id switch {
        490011953=>new(id,Coin,500,3),
        490015906=>new(id,Coin,400,4,10312874,25),
        490015907=>new(id,Coin,200,4,3326,100),
        490001533=>new(id,Coin,60),490001534=>new(id,Coin,90),
        490016163=>new(id,Coin,20,50),490016162=>new(id,Coin,10,50),
        >=10161078 and <=10161083=>new(id,Coin,30,-1),
        >=100380051 and <=100380063=>new(id,Coin,1000),
        490015908=>new(id,Coin,800),
        >=90002 and <=90122 when id%10==2=>new(id,Coin,200),
        490011722=>new(id,10154439,100,0,Coin,50),
        490011723=>new(id,10154439,10,0,Coin,5),
        490011724=>new(id,10160848,10,0,Coin,10),
        490011725=>new(id,10160847,10,0,Coin,5),
        490011833=>new(id,490003262,100,0,Coin,500),
        490011726=>new(id,490003262,10,0,Coin,50),
        _=>null
    };
    internal static bool Box(long item)=>item is 490011953 or 490015906 or 490015907 or 490015908 or >=490011722 and <=490011726 or 490011833;
    internal static bool Timed(long item)=>item is 490015906 or 490015907 or 490015908 or 490016162 or 490016163;
    // Guild hall facilities (dof100service console-v4.2 LocalGuildHall):
    // eight NPC rows 400001060..67 in N1819. Row 0 guardian stone
    // levels with the guild tier; rows 1-3 cap at Lv5, contract rows
    // 4-7 (trainer/alchemist/witch/engineer) cap at Lv4. Upgrade
    // costs and class/level gates are the dof capture table; on this
    // private server an upgrade completes immediately instead of
    // waiting the native multi-day timer, so a maxed guild can raise
    // every facility by pressing upgrade repeatedly.
    internal static readonly uint[] FacilityIds=
        [400001060,400001061,400001062,400001063,400001064,400001065,400001066,400001067];
    internal static int FacilityIndex(uint npcId)=>Array.IndexOf(FacilityIds,npcId);
    internal static bool IsContractFacility(int index)=>index is >=4 and <=7;
    internal static int FacilityMaxLevel(int index)=>IsContractFacility(index)?4:5;
    internal static int FacilityLevel(GuildGroup g,int index)=>index==0?Math.Clamp(g.Tier,1,5):
        Math.Clamp(g.FacilityLevels is {} levels&&index<levels.Length?levels[index]:1,1,FacilityMaxLevel(index));
    internal static long FacilityContract(GuildGroup g,int index)=>
        g.FacilityContracts is {} ends&&index<ends.Length?Math.Max(0,ends[index]):0;
    internal sealed record HallUpgradeTier(int RequiredClass,int RequiredLevel,int Funds,int Crystals);
    internal static HallUpgradeTier? HallUpgrade(uint npcId,int currentLevel)
    {
        int index=FacilityIndex(npcId);
        if(index<0||currentLevel<1||currentLevel>=FacilityMaxLevel(index))return null;
        if(IsContractFacility(index))
        {
            (int funds,int crystals)=currentLevel switch
            {1=>(200000,15),2=>(300000,30),3=>(500000,50),_=>(0,0)};
            int reqLevel=npcId switch
            {400001064=>2,400001065=>1,400001066=>currentLevel==3?9:10,
             400001067=>currentLevel==3?7:8,_=>1};
            return new(currentLevel+1,reqLevel,funds,crystals);
        }
        (int nFunds,int nCrystals)=currentLevel switch
        {1=>(100000,1),2=>(200000,15),3=>(300000,30),4=>(500000,50),_=>(0,0)};
        if(index==0)return new(currentLevel-1,10,nFunds,nCrystals);
        int requiredLevel=npcId switch
        {400001061=>1,400001062=>4,400001063=>currentLevel==4?5:6,_=>1};
        return new(currentLevel,requiredLevel,nFunds,nCrystals);
    }
    // Contract renewal choice 0/1/2 = 1/7/15 days, per-day funds by
    // facility level (dof capture), capped at 90 days total.
    internal static (int Days,int Funds)? HallContractOption(int level,int choice)
    {
        int days=choice switch {0=>1,1=>7,2=>15,_=>0};
        int perDay=level switch {1=>3000,2=>6000,3=>10000,4=>15000,_=>0};
        return days==0||perDay==0?null:(days,perDay*days);
    }
    internal static string Status(GuildView v)
    {
        var m=v.Self;var g=v.Group;
        return $"{g.Name} · {Tiers[g.Tier]} {Level(g)} 级，{v.Members.Length} 人，会长 {v.Leader.Name}。经验 {g.Xp}，资金 {g.Funds}，晶体 {g.Crystals}。本周 {m.Points}，本月 {m.Monthly}/{MonthlyGoal}，待领硬币 {m.Due}，持有 {v.Coins}。";
    }
}


