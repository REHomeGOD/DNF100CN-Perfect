#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Guild celebration. The native activity (hall NPC ticket
    // purchase/use, celebration area, dance floor, rock-paper-
    // scissors with 梅米特) has no same-version packet evidence:
    // dof100service main/console-v4.2 contains no festival
    // implementation and the client celebration tab is a local
    // display. Rather than invent a wire sequence that could crash
    // the client, the three activities run as town chat commands
    // with the client's own limits from the celebration page:
    // Thursday/Friday service days, dance 5/day and 10/week with
    // 5th/10th bonuses, 20 rock-paper-scissors matches with
    // 3-match and 15-win milestones, and a daily guild-dungeon
    // quest settled on the next recommended clear. Rewards are
    // guild coins through the existing Due/claim path.
    // Owner-closed 2026-12-26; flip only with a native packet
    // implementation or an explicit reopen decision.
    private static readonly bool FestivalClosed=true;
    internal static bool FestivalOpen(DateTimeOffset now)
    {
        var cn=now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        return cn.DayOfWeek is DayOfWeek.Thursday or DayOfWeek.Friday;
    }

    internal GuildReply GuildFestival(CharRow expected,string kind,string arg,DateTimeOffset now)
    {
        // Closed by owner decision 2026-12-26: the native celebration
        // page has no same-version packet evidence and the chat
        // substitute is disabled too, so misclicks cannot enter a
        // half-implemented activity. Saved counters/fields stay for
        // save compatibility; already-earned Due remains claimable
        // through 公会领奖.
        if(FestivalClosed)return new(false,"公会庆典未开放。",expected);
        lock(_gate)
        {
            GuildReply No(string message)=>new(false,message,expected);
            if(PostgresUp)return No("单机存储未就绪。");
            int who=expected.Id;
            int index=_file.Characters.FindIndex(c=>c.Id==who&&c.AccountId==expected.AccountId);
            if(index<0||_file.Characters[index]!=expected)return No("角色资料已更新，请重新操作。");
            var b=_file.Guilds?.Copy()??GuildBook.Empty();
            var (today,week,_)=GuildCN.Period(now);
            var m=GuildCN.Roll(b.People.GetValueOrDefault(who)??new(),now);
            if(m.Guild==0||!b.Groups.ContainsKey(m.Guild))return No("请先加入公会。");
            if(m.FestDay!=today)m=m with {FestDay=today,FestDance=0,FestRps=0,FestRpsWins=0};
            if(m.FestWeek!=week)m=m with {FestWeek=week,FestDanceWeek=0};
            string status=$"公会庆典{(FestivalOpen(now)?"进行中":"未开启（每周四、周五 06:00 至次日 05:59）")}："+
                $"跳舞今日 {m.FestDance}/5、本周 {m.FestDanceWeek}/10；"+
                $"剪刀布今日 {m.FestRps}/20、胜 {m.FestRpsWins}；"+
                $"地下城任务{(m.FestQuestDay==today?"已接取，通关推荐地下城结算":"未接取")}。"+
                "城镇聊天输入“公会庆典跳舞”“公会庆典剪刀布 石头/剪刀/布”“公会庆典地下城”。";
            if(kind=="status")return new(true,status,expected);
            if(!FestivalOpen(now))return No("公会庆典未开启：每周四、周五 06:00 至次日 05:59。");
            int coins=0;string message;
            switch(kind)
            {
                case "dance":
                    if(m.FestDance>=5)return No("今日跳舞奖励已达上限（5 次）。");
                    if(m.FestDanceWeek>=10)return No("本周跳舞奖励已达上限（10 次）。");
                    m=m with {FestDance=m.FestDance+1,FestDanceWeek=m.FestDanceWeek+1};
                    coins=20+(m.FestDance==5?50:0)+(m.FestDanceWeek==10?100:0);
                    message=$"庆典跳舞完成（今日 {m.FestDance}/5、本周 {m.FestDanceWeek}/10），公会硬币 +{coins}。";
                    break;
                case "rps":
                {
                    string[] hands=["石头","剪刀","布"];
                    int mine=Array.IndexOf(hands,arg.Trim());
                    if(mine<0)return No("请输入“公会庆典剪刀布 石头/剪刀/布”。");
                    if(m.FestRps>=20)return No("今日剪刀布已达上限（20 场）。");
                    int npc=Random.Shared.Next(3);
                    int result=(mine-npc+3)%3; // 0 draw, 2 win, 1 lose
                    m=m with {FestRps=m.FestRps+1,
                        FestRpsWins=m.FestRpsWins+(result==2?1:0)};
                    coins=result==2?10:result==0?3:1;
                    if(m.FestRps==3)coins+=30;
                    if(m.FestRpsWins==15&&result==2)coins+=100;
                    message=$"梅米特出{hands[npc]}，你出{hands[mine]}，"+
                        $"{(result==2?"获胜":result==0?"平局":"落败")}（今日 {m.FestRps}/20、胜 {m.FestRpsWins}），公会硬币 +{coins}。";
                    break;
                }
                case "dungeon":
                    if(m.FestQuestDay==today)return No("今日公会地下城任务已接取，通关任意推荐地下城即可结算。");
                    m=m with {FestQuestDay=today};
                    message="已接取公会庆典地下城任务：通关任意推荐地下城后结算公会硬币 +100。";
                    break;
                default:return No(status);
            }
            if(coins>0)m=m with {Due=m.Due+coins};
            b.People[who]=m;
            var next=_file.StageRoster();
            next.Guilds=b;
            try{SaveFile(next);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            {return No("存档写入失败，请稍后重试。");}
            return new(true,message+"（硬币用“公会领奖”领取）",expected);
        }
    }
}
