#nullable enable
using System;

namespace FreshRoot;

internal static partial class ModCareers
{
    internal static string Talismans053SelfTest() => WithSupportedCareers(() =>
        WithTalismanFilesForTest(() => ImperialKnight.WithEnabled(Talismans053Checks)));

    private static string Talismans053Checks()
    {
        int checks=0;
        void Check(bool ok,string what)
        {
            checks++;
            if(!ok) throw new InvalidOperationException("053-selftest:"+what);
        }
        // 新编号都认得且职业正确
        foreach(long id in new long[]{490986300,490986439,490986440,490986639,490986640,490986899,
                400400840,400400847,400400848,400400871})
            Check(TalismanEntry(id) is not null,"entry:"+id);
        Check(TalismanEntry(490986300)!.Job==5 && TalismanEntry(490986440)!.Job==14 &&
            TalismanEntry(490986640)!.Job==12,"jobs");
        Check(TalismanEntry(490986900) is null,"gem-not-stone");
        // 三职业各途径抽样无别职业东西
        var random=new Random(53);
        foreach(int job in new[]{5,14,12})
        foreach(int family in new[]{0,1,2})
        foreach(int rarity in family==0?new[]{0,1,2,3}:new[]{2,3})
        for(int i=0;i<200;i++)
        {
            var e=DrawCareerItem(job,family,rarity,random);
            Check(e is not null && e.Job==job && e.Grow==5 && e.Family==family && e.Rarity==rarity,
                $"draw:{job}/{family}/{rarity}");
        }
        // 升级：稀有符文升同派系神器、95 神器护石升 100
        var rune=TalismanEntry(490986302)!;
        Check(NextCareerItem(rune) is {Rarity:3,Skill:420,Camp:1},"rune-upgrade");
        var stone=TalismanEntry(400400848)!;
        Check(NextCareerItem(stone) is {Item:400400865},"stone-upgrade");
        // 背包分类认得
        Check(CharStore.IsRune(490986300) && CharStore.IsRune(490986899),"is-rune");
        Check(CharStore.IsTalisman(400400840) && CharStore.IsTalisman(400400871),"is-talisman");
        return $"talismans053-selftest PASS checks={checks}";
    }
}
