#nullable enable
using System;
using System.Linq;

namespace FreshRoot;

// 053：协战师、女蓝拳使者、帝国骑士第五转职护石/符文补齐。
// 新符文 490986300..899（每技能 20 枚，档序同 m21），新护石 400400840..871，
// 帝国骑士勋章 260923330..335，命运宝石 490986900..917。既有编号不改。
internal static partial class ModCareers
{
    // (职业, 技能, 首编号)；含既有 m21 五技能，抽取池为全技能。
    private static readonly (int Job,int Skill,int First)[] RuneSkills053 =
    [
        (5,416,490986380),
        (5,417,490986340),
        (5,419,490986320),
        (5,420,490986300),
        (5,423,490986360),
        (5,424,490986000),
        (5,427,490986020),
        (5,428,490986040),
        (5,432,490986060),
        (5,433,490986080),
        (5,435,490986400),
        (5,436,490986420),
        (12,313,490986640),
        (12,316,490986660),
        (12,317,490986680),
        (12,319,490986700),
        (12,320,490986740),
        (12,321,490986760),
        (12,322,490986780),
        (12,323,490986800),
        (12,326,490986820),
        (12,327,490986840),
        (12,329,490986860),
        (12,330,490986880),
        (12,335,490986720),
        (14,293,490986440),
        (14,294,490986460),
        (14,295,490986480),
        (14,297,490986500),
        (14,298,490986520),
        (14,300,490986540),
        (14,301,490986560),
        (14,302,490986100),
        (14,303,490986580),
        (14,304,490986120),
        (14,305,490986140),
        (14,308,490986160),
        (14,309,490986180),
        (14,311,490986600),
        (14,312,490986620)
    ];
    // (编号, 职业, 技能, 稀有度, 等级)；含既有 m21 护石。
    private static readonly (int Id,int Job,int Skill,int Rarity,int Level)[] Stones053 =
    [
        (400400800,5,424,3,95),
        (400400801,5,427,3,95),
        (400400802,5,428,3,95),
        (400400803,5,432,3,95),
        (400400804,5,433,3,95),
        (400400805,14,302,3,95),
        (400400806,14,304,3,95),
        (400400807,14,305,3,95),
        (400400808,14,308,3,95),
        (400400809,14,309,3,95),
        (400400810,5,424,2,95),
        (400400811,5,427,2,95),
        (400400812,5,428,2,95),
        (400400813,5,432,2,95),
        (400400814,5,433,2,95),
        (400400815,14,302,2,95),
        (400400816,14,304,2,95),
        (400400817,14,305,2,95),
        (400400818,14,308,2,95),
        (400400819,14,309,2,95),
        (400400820,5,424,2,100),
        (400400821,5,427,2,100),
        (400400822,5,428,2,100),
        (400400823,5,432,2,100),
        (400400824,5,433,2,100),
        (400400825,14,302,2,100),
        (400400826,14,304,2,100),
        (400400827,14,305,2,100),
        (400400828,14,308,2,100),
        (400400829,14,309,2,100),
        (400400830,5,424,3,100),
        (400400831,5,427,3,100),
        (400400832,5,428,3,100),
        (400400833,5,432,3,100),
        (400400834,5,433,3,100),
        (400400835,14,302,3,100),
        (400400836,14,304,3,100),
        (400400837,14,305,3,100),
        (400400838,14,308,3,100),
        (400400839,14,309,3,100),
        (400400840,5,435,2,100),
        (400400841,5,436,2,100),
        (400400842,5,435,3,100),
        (400400843,5,436,3,100),
        (400400844,14,311,2,100),
        (400400845,14,312,2,100),
        (400400846,14,311,3,100),
        (400400847,14,312,3,100),
        (400400848,12,320,3,95),
        (400400849,12,322,3,95),
        (400400850,12,323,3,95),
        (400400851,12,326,3,95),
        (400400852,12,327,3,95),
        (400400853,12,320,2,95),
        (400400854,12,322,2,95),
        (400400855,12,323,2,95),
        (400400856,12,326,2,95),
        (400400857,12,327,2,95),
        (400400858,12,320,2,100),
        (400400859,12,322,2,100),
        (400400860,12,323,2,100),
        (400400861,12,326,2,100),
        (400400862,12,327,2,100),
        (400400863,12,329,2,100),
        (400400864,12,330,2,100),
        (400400865,12,320,3,100),
        (400400866,12,322,3,100),
        (400400867,12,323,3,100),
        (400400868,12,326,3,100),
        (400400869,12,327,3,100),
        (400400870,12,329,3,100),
        (400400871,12,330,3,100)
    ];

    internal static bool Career053Id(long id) =>
        id is >=490986300 and <490986900 or >=400400840 and <400400872;
    internal static int Career053Job(long id)
    {
        foreach(var r in RuneSkills053) if(id>=r.First && id<r.First+20) return r.Job;
        foreach(var s in Stones053) if(s.Id==id) return s.Job;
        return -1;
    }
    private static bool Ready053(int job) => job switch
    {
        5 or 14 => TalismanReady(job),
        12 => ImperialKnight.Enabled && talismanFiles,
        _ => false
    };
    internal static RuneBook.Entry? Entry053(long item)
    {
        int job=Career053Job(item);
        if(job<0 || !Ready053(job)) return null;
        foreach(var s in Stones053)
            if(s.Id==item) return new((uint)item,s.Level>=100?2:1,s.Rarity,job,5,s.Skill,s.Level,0);
        foreach(var r in RuneSkills053)
        {
            if(item<r.First || item>=r.First+20) continue;
            int n=(int)(item-r.First);
            int rarity=n<15?n%3:3;
            return new((uint)item,0,rarity,job,5,r.Skill,rarity==3?100:95,n<15?1+n/3:n-14);
        }
        return null;
    }
    internal static RuneBook.Entry? Draw053(int job,int family,int rarity,Random random)
    {
        if(!Ready053(job)) return null;
        if(family==0)
        {
            if(rarity is <0 or >3) return null;
            var skills=RuneSkills053.Where(r=>r.Job==job).ToArray();
            if(skills.Length==0) return null;
            var pick=skills[random.Next(skills.Length)];
            int camp=random.Next(5);
            int id=rarity<3?pick.First+camp*3+rarity:pick.First+15+camp;
            return Entry053(id) ?? TalismanEntry(id);
        }
        if(family is 1 or 2)
        {
            if(rarity is not (2 or 3)) return null;
            int level=family==1?95:100;
            var pool=Stones053.Where(s=>s.Job==job && s.Rarity==rarity && s.Level==level).ToArray();
            if(pool.Length==0) return null;
            int id=pool[random.Next(pool.Length)].Id;
            return Entry053(id) ?? TalismanEntry(id);
        }
        return null;
    }
    internal static RuneBook.Entry? Next053(RuneBook.Entry source)
    {
        if(Entry053(source.Item)!=source) return null;
        if(source is {Family:1,Rarity:3,Level:95})
        {
            var up=Stones053.FirstOrDefault(s=>s.Job==source.Job && s.Skill==source.Skill && s.Rarity==3 && s.Level==100);
            return up.Id>0?Entry053(up.Id) ?? TalismanEntry(up.Id):null;
        }
        if(source is {Family:0,Rarity:2})
        {
            var r=RuneSkills053.FirstOrDefault(x=>x.Job==source.Job && x.Skill==source.Skill);
            return r.First>0?Entry053(r.First+14+source.Camp) ?? TalismanEntry(r.First+14+source.Camp):null;
        }
        return null;
    }
    // 仅供自测：临时视护石文件已就绪，结束后还原。
    internal static T WithTalismanFilesForTest<T>(Func<T> run)
    {
        bool before=talismanFiles; int before13=release13;
        try { talismanFiles=true; release13|=1<<5|1<<14; return run(); }
        finally { talismanFiles=before; release13=before13; }
    }
}
