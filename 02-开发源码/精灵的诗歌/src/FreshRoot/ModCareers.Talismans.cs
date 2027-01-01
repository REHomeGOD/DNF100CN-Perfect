#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static FreshRoot.CharStore;

namespace FreshRoot;

// 1.3 协战师与女蓝拳的护石、符文和任务礼盒。
// 护石 400400800..39，每组 5 枚归协战师、5 枚归女蓝拳；符文 490986000..199，每个技能 20 枚。
internal static partial class ModCareers
{
    private const int FirstStone=400400800,FirstRune=490986000;
    internal const int GunnerBox=490986201,PriestBox=490986202;
    private const string TalismanDigest="4380F6F422BCCD4E5DF89D69CA5E4E49E1B7AFC39EA7A72930E4338008C956C9";
    private static readonly int[] StoneSkills=[424,427,428,432,433,302,304,305,308,309];
    private static bool talismanFiles;

    // 云端只有清单、没有作品原档，因此核对清单记录的散列。
    // 894 个脚本必须来自同一个启用作品并与发布版完全一致，本版原有的护石脚本不能被改动。
    internal static bool ReadTalismans(JsonElement root)
    {
        if (!root.TryGetProperty("Packs",out var packs) || packs.ValueKind!=JsonValueKind.Array) return false;
        var found=new SortedDictionary<string,string>(StringComparer.Ordinal);
        int owner=-1,index=-1;
        var lists=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ownerLists=new Dictionary<int,int>();
        foreach (var pack in packs.EnumerateArray())
        {
            index++;
            if (!pack.TryGetProperty("Enabled",out var on) || on.ValueKind!=JsonValueKind.True ||
                !pack.TryGetProperty("Files",out var files) || files.ValueKind!=JsonValueKind.Array) continue;
            foreach (var file in files.EnumerateArray())
            {
                if (!file.TryGetProperty("Path",out var entry) || entry.GetString() is not {Length:>0} text) continue;
                string path=text.Replace('\\','/').ToLowerInvariant();
                if (NativeTalismanScript(path)) return false;
                if (path is "merge/list/equipment.lst" or "merge/list/stackable.lst" or
                    "merge/string/equipment.chn.str" or "merge/string/stackable.chn.str")
                    ownerLists[index]=ownerLists.GetValueOrDefault(index)+1;
                if (!TalismanScript(path)) continue;
                if (owner>=0 && owner!=index || !file.TryGetProperty("Hash",out var hash) ||
                    hash.GetString() is not {Length:64} digest || !found.TryAdd(path,digest.ToUpperInvariant())) return false;
                owner=index;
            }
        }
        if (owner<0 || ownerLists.GetValueOrDefault(owner)!=4) return false;
        var lines=new StringBuilder();
        foreach (var (path,digest) in found) lines.Append(path).Append('\t').Append(digest).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(lines.ToString())))==TalismanDigest;
    }

    private static bool TalismanScript(string path) =>
        path.StartsWith("pvf/stackable/rune/m21/",StringComparison.Ordinal) ||
        path.StartsWith("pvf/stackable/rune/m053/",StringComparison.Ordinal) ||
        path.StartsWith("pvf/equipment/character/common/talisman/m053/",StringComparison.Ordinal) ||
        path.StartsWith("pvf/stackable/m053/",StringComparison.Ordinal) ||
        path.StartsWith("pvf/equipment/character/common/talisman/m21/",StringComparison.Ordinal) ||
        path is "pvf/stackable/m21/490986201.stk" or "pvf/stackable/m21/490986202.stk" or "pvf/etc/runebook.etc" or
            "pvf/n_quest/quest_renewal/side_quest/evildomwar/talisman_01.qst";

    private static bool NativeTalismanScript(string path) => path is
        "pvf/etc/runesystem.etc" or
        "pvf/n_quest/quest_renewal/side_quest/evildomwar/talisman_00.qst" or
        "pvf/n_quest/quest_renewal/side_quest/evildomwar/chn_talisman_00.qst" or
        "pvf/stackable/10310001/10310786.stk" or "pvf/stackable/10311001/10311102.stk" or
        "pvf/stackable/10312001/10312876.stk" or "pvf/stackable/10317001/10317419.stk" or
        "pvf/stackable/10317001/10317420.stk" or "pvf/stackable/10317001/10317421.stk" or
        "pvf/stackable/10317001/10317434.stk" or "pvf/stackable/10317001/10317913.stk" or
        "pvf/stackable/10317001/10317914.stk" or "pvf/stackable/10321001/10321126.stk" or
        "pvf/stackable/490014001/chn_490014022.stk" or "pvf/stackable/490014001/chn_490014160.stk" or
        "pvf/stackable/490014001/chn_490014161.stk";

    // 其他作品的规则若也用了这些编号，就不启用，避免把别人的道具当作护石。
    private static readonly Lazy<bool> TalismanRulesClear=new(() =>
    {
        static bool Here(long id) => CareerItemJob(id)>0;
        var data=ModCatalog.Data;
        return !data.Binding.Keys.Any(Here) && !data.Gifts.Keys.Any(Here) && !data.Kinds.Keys.Any(Here) &&
            !data.StackLimits.Keys.Any(Here) && !data.Beads.Keys.Any(Here) && !data.Avatars.Keys.Any(Here) &&
            !data.Pets.Keys.Any(id=>Here(id)) && data.Coins?.Keys.Any(Here)!=true && data.Flags?.Keys.Any(Here)!=true &&
            !data.Shop.Any(s=>Here(s.Item) || Here(s.Material));
    });

    private static bool TalismanReady(int job) =>
        Release13(job) && talismanFiles && TalismanRulesClear.Value &&
        SkillBranches.HasBranch(5,5) && SkillBranches.HasBranch(14,5);

    private static int TalismanJob(long item) => item switch {GunnerBox=>5,PriestBox=>14,_=>-1};

    internal static bool CareerStoneId(long id) => id is >=FirstStone and <FirstStone+40 or >=FirstRune and <FirstRune+200 || Career053Id(id);

    private static int CareerItemJob(long item) => Career053Job(item) is >0 and var job053 ? job053 : item switch
    {
        >=FirstStone and <FirstStone+40 => (item-FirstStone)%10<5 ? 5 : 14,
        >=FirstRune and <FirstRune+100 => 5,
        >=FirstRune+100 and <FirstRune+200 => 14,
        _ => TalismanJob(item)
    };

    internal static bool CareerTalismanActive(long item) => CareerItemJob(item) is >0 and var job && TalismanReady(job);
    internal static bool TalismanBoxReserved(long item) => TalismanJob(item)>0 && CareerTalismanActive(item);
    internal static string? CareerBoxBinding(long item) => TalismanBoxReserved(item) ? "[trade]" : null;

    internal static bool MayOpenTalisman(CharRow row,int job) =>
        row.Job==job && row.Level>=95 && (Supported(job,GetGrowType(row)&15) && TalismanReady(job) ||
            ImperialKnight.Is(job,GetGrowType(row)&15) && ImperialKnight.Enabled && talismanFiles);

    internal static RuneBook.Entry? TalismanEntry(long item)
    {
        if (Entry053(item) is {} entry053) return entry053;
        if (!CareerStoneId(item) || CareerItemJob(item) is var job && !TalismanReady(job)) return null;
        if (item<FirstRune)
        {
            int at=(int)(item-FirstStone),group=at/10;
            return new((uint)item,group<2 ? 1 : 2,group is 0 or 3 ? 3 : 2,job,5,StoneSkills[at%10],group<2 ? 95 : 100,0);
        }
        int place=(int)(item-FirstRune),n=place%20;
        int rarity=n<15 ? n%3 : 3;
        return new((uint)item,0,rarity,job,5,StoneSkills[place/20],rarity==3 ? 100 : 95,n<15 ? 1+n/3 : n-14);
    }

    internal static RuneBook.Entry? DrawCareerItem(int job,int family,int rarity,Random random) =>
        Draw053(job,family,rarity,random);

    internal static int DrawQuestStone(int job) => FirstStone+(job==5 ? 0 : 5)+RandomNumberGenerator.GetInt32(5);

    internal static bool QuestStoneFor(int job,RuneBook.Entry entry) =>
        entry is {Family:1,Rarity:3,Level:95,Grow:5} && entry.Job==job &&
        entry.Item is >=FirstStone and <FirstStone+10 && TalismanEntry(entry.Item)==entry;

    // 95 级护石升 100 级同技能护石，稀有符文升同派系的史诗符文。
    internal static RuneBook.Entry? NextCareerItem(RuneBook.Entry source)
    {
        if (Next053(source) is {} next053) return next053;
        if (!CareerStoneId(source.Item) || TalismanEntry(source.Item)!=source) return null;
        if (QuestStoneFor(source.Job,source)) return TalismanEntry(source.Item+30L);
        return source is {Family:0,Rarity:2}
            ? TalismanEntry(FirstRune+(source.Item-FirstRune)/20*20+14+source.Camp) : null;
    }

    internal static void AddTalismanGifts(Dictionary<long,string> gifts)
    {
        foreach (int box in new[]{GunnerBox,PriestBox})
            if (TalismanBoxReserved(box)) gifts.TryAdd(box,"[minimum level]\n95\n[stackable type]\n`[booster]`\n0\n");
    }

    internal static RuneGifts.Rule? TalismanRule(long item) =>
        TalismanBoxReserved(item) && TalismanJob(item) is var job
            ? new RuneGifts.Rule(1<<job,0,true,1,new(),[]) {FifthJob=job} : null;

    // 任务 6405 交付 3 个原石换本职业的礼盒。8714 的奖励两职业本来就能领取。
    internal static int QuestTalisman(CharRow row)
    {
        if (!MayOpenTalisman(row,row.Job) || !QuestCatalog.RequirementsMet(row,6405) ||
            QuestCollectionDrops.Get(6405)?.Requirements is not [10311102,3]) return 0;
        int box=row.Job==5 ? GunnerBox : PriestBox;
        return GiftCatalog.Contains(box) && RuneGifts.Box(box)?.FifthJob==row.Job ? box : 0;
    }

    // 1.3 资料没有启用时一律放行，两职业的这两个任务维持原来的交付方式。
    internal static bool TalismanHandIn(CharRow row,uint id,bool handIn,int[]? costs,List<(long Item,long Count)> items)
    {
        if (!Supported(row.Job,GetGrowType(row)&15) || !TalismanReady(row.Job)) return true;
        if (!handIn || !MayOpenTalisman(row,row.Job) || !QuestCatalog.RequirementsMet(row,id)) return false;
        return id switch
        {
            6405 => costs is [10311102,3] && items.Count==1 && items[0].Count==1 &&
                QuestTalisman(row) is >0 and var box && items[0].Item==box,
            8714 => costs is [490014160,1] && items.Count==2 && items.Contains((490014161L,1L)) &&
                items.Contains((10310786L,12L)),
            _ => false
        };
    }
}
