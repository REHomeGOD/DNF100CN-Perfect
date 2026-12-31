using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

public static partial class QuestCatalog
{
    private sealed record Quest(uint Id, int Min, int Max, string Job, string Grade,
        uint[] Previous, uint[] Excluded, int Grow = -1, int Stage = -1, int Chain = 0,
        int[][] Targets = null, int[][] NonTargets = null, uint[][] OtherPrevious = null,
        uint AnswerParent = 0, int EquipSlotBit = 0, int Awakening = 0,
        bool OnAccept = false, bool AccountWide = false, ushort Event = 0,
        bool EventOnly = false, uint BookItem = 0);
    private static readonly string[] Jobs={"swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"};
    private static readonly Lazy<Quest[]> Quests=new(()=>{
        var asm=typeof(QuestCatalog).Assembly;using var input=asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(n=>n.EndsWith(".quest-catalog.json")||n=="quest-catalog.json"))!;
        var main=JsonSerializer.Deserialize<Quest[]>(input)!;
        // DIAG blade-song-quests: 合并刃影专属任务目录（blade-quest-catalog.json，
        // 12450-12461 剧情链 + 12443-12446 指引；12486-12497 无原文不进目录）。
        // 主目录已有的 ID 以主目录为准，不覆盖。
        var known=main.Select(q=>q.Id).ToHashSet();
        var blade=BladeSongRestrictions.QuestEntries.Where(e=>!known.Contains(e.Id))
            .Select(e=>new Quest(e.Id,e.Min,e.Max,e.Job,e.Grade,e.Previous,Array.Empty<uint>(),e.Grow,-1,0,Array.Empty<int[]>(),Array.Empty<int[]>()));
        var neo=NeoDimensionCN.Quests.Where(id=>!known.Contains(id))
            .Select(id=>new Quest(id,100,10000,"`[all]`","`[special]`",
                id==8891 ? [] : [id-1],[],Targets:[],NonTargets:[],AccountWide:true,Event:NeoDimensionCN.Event));
        return main.Concat(blade).Concat(neo).ToArray();
    });
    internal static void PrepareIndex() => _ = ById.Value;
    internal static uint[] AllIds => ById.Value.Keys.ToArray();

    private static readonly Lazy<Dictionary<uint, Quest>> ById = new(() => Quests.Value.ToDictionary(q => q.Id));
    private static readonly Lazy<Dictionary<long, Quest>> Books = new(() => Quests.Value
        .Where(q => q.BookItem != 0).ToDictionary(q => (long)q.BookItem));
    internal static uint StoryQuest(long item, int level) =>
        Books.Value.TryGetValue(item, out var q) && level >= q.Min && level <= q.Max ? q.Id : 0;
    internal static bool IsStoryItem(long item) => Books.Value.ContainsKey(item);
    // 故事簿物品對應任務與最低等級（不分等級，供拒絕提示用）。
    internal static (uint Id, int Min) StoryBookQuest(long item) =>
        Books.Value.TryGetValue(item, out var q) ? (q.Id, q.Min) : (0u, 0);
    internal static bool IsStoryQuest(uint id) => ById.Value.TryGetValue(id, out var q) && q.BookItem != 0;
    // 仅用于活动的单人主线目标。物品故事、普通支线和活动任务都不作为替代图。
    internal static bool ActiveCampaign(CharRow row,IReadOnlyList<uint> accepted,uint id)
    {
        if (id==0 || !ById.Value.TryGetValue(id,out var q) || q.Event!=0 || q.EventOnly ||
            q.BookItem!=0 || row.Level<q.Min || row.Level>q.Max) return false;
        uint parent=EpicQuests.ParentOf(id);
        if (q.Grade!="`[epic]`" && !(q.Grade=="`[sub]`" && parent!=0 &&
            ById.Value.TryGetValue(parent,out var main) && main.Grade=="`[epic]`" &&
            main.Event==0 && !main.EventOnly)) return false;
        return EffectiveAccepted(row,accepted).Contains(id);
    }
    internal static bool IsAutoMission(uint id) =>
        ById.Value.GetValueOrDefault(id)?.Grade == "`[automission]`";
    internal static int EquipSlotBit(uint id) => ById.Value.GetValueOrDefault(id)?.EquipSlotBit ?? 0;
    internal static int Awakening(uint id) => ById.Value.GetValueOrDefault(id)?.Awakening ?? 0;
    internal static bool ReadyOnAccept(uint id) => ById.Value.GetValueOrDefault(id)?.OnAccept == true;
    internal static bool DailyGrade(uint id) =>
        ById.Value.GetValueOrDefault(id)?.Grade is "`[daily]`" or "`[daily mission]`" or "`[auto daily mission]`";
    internal static bool Shared(uint id) => WorldTreeStory.Handles(id) || GrowthCommand.IsQuest(id)
        || ById.Value.GetValueOrDefault(id)?.AccountWide == true;

    // Channel eligibility and a quest receipt are different things. Neither
    // level 95 (8672/8935) nor level 100 (12312/12422) completes dialogue.
    public static List<uint> EffectiveCompleted(CharRow row)
    {
        var list = CharStore.GetCompletedQuests(row);
        // Older saves predate [casecade clear]. Only the invisible scene
        // switches follow the completed main quest, without another payout.
        foreach (uint id in new uint[] { 6211, 6308, 6352 })
        {
            uint flag = LevelStory.SceneFlag(id);
            if (list.Contains(id) && flag != 0 && !list.Contains(flag)) list.Add(flag);
        }
        IncludeLucilleClosures(list);
        return list;
    }

    // CN100 [casecade clear] in the two Black Purgatory branches.
    // 12372 and 12373 have no item reward. Leave the direct 12374
    // conversation (unique item 10318029) intact pending its payout rule.
    internal static void IncludeLucilleClosures(List<uint> completed)
    {
        bool ordinary = completed.Contains(12384u);
        if (!ordinary && !completed.Contains(12401u)) return;
        if (!completed.Contains(12372u)) completed.Add(12372u);
        if (ordinary && !completed.Contains(12373u)) completed.Add(12373u);
    }

    // Effective accepted quest ids for SENDING to the client.
    // 接取資格只管新接取（CanAccept/Available 的 offer 側）：已接任務
    // 不因覺醒階段、寵物卸下、活動角色轉換、事件活動關閉等資格變化
    // 從投影消失，否則重登後手冊顯示未接、玩家以為進度丟了。
    // retainUnequippedPet 保留簽名相容舊呼叫，現在所有已接一律保留。
    public static IReadOnlyList<uint> EffectiveAccepted(CharRow? row, IReadOnlyList<uint> accepted,
        bool retainUnequippedPet = false)
    {
        var completed=row==null?new HashSet<uint>():EffectiveCompleted(row).ToHashSet();
        var active=accepted.ToHashSet();
        return accepted.Where(id=>!completed.Contains(id) && EpicQuests.CanUseStep(id,active,completed))
            .Distinct().ToArray();
    }
    public static bool CharacterEligible(CharRow row,uint id)
    {
        // DIAG blade-song-quests: 专属任务只有活动角色可接；12486-12497 无 PVF 原文，
        // 条件没查到，一律不可接（不猜等级/前置）。
        if(BladeSongRestrictions.IsUnmappedBladeQuest(id))return false;
        if(BladeSongRestrictions.IsBladeQuest(id)&&!BladeSongRestrictions.IsBladeSongChar(row))return false;
        return !ById.Value.TryGetValue(id, out var q) || CharacterEligible(row, q, CharStore.GetGrowType(row));
    }
    // CN100 Northmyre episode 28: all 79 alternatives follow 3356, end
    // at room 53546 of dungeon 7123 and lead to 3427. None are a ticket.
    internal static bool NorthmyreChoice(uint id) => id is >=3357 and <=3424
        or >=6875 and <=6879 or 7102 or 7103 or 12462 or 12463 or 12498 or 12499;

    private static bool NorthmyreEligible(CharRow row, Quest q, int branch, int stage, string job)
    {
        if (q.Grow >= 0 && q.Grow != branch || q.Job != "" && q.Job != job) return false;
        if (q.Id == 3413 && ImperialKnight.Is(row.Job,branch)) return ImperialKnight.Enabled && stage is >=1 and <=3;
        if (q.Chain == 2)
        {
            // Keep the exact map objective already accepted before a ticket.
            // The two late fifth branches have a visible script and a hidden
            // duplicate, and no stage-one target in their class-wide script.
            if (q.Id is 12462 or 12499) return true;
            if (stage == 0 && q.Id is not (12463 or 12498)) return true;
            return CharStore.GetAcceptedQuests(row).Contains(q.Id);
        }
        // Class-wide post-awakening scripts explicitly list stage 1. Later
        // awakenings retain it. Independent jobs use wildcard stage instead.
        return q.Targets.Any(t => t.Length == 3 && t[0] == row.Job &&
            (t[1] == branch && (t[2] == -1 || t[2] == Math.Min(1,stage))
             || t[1] == 0 && t[2] == -1 && CharStore.GetAcceptedQuests(row).Contains(q.Id)));
    }

    private static bool CharacterEligible(CharRow row, Quest q, int grow)
    {
        int branch=grow&15,stage=grow>>4;
        if (branch==5) branch=ModCareers.QuestBranch(row.Job,q.Id,branch);
        string job=row.Job>=0&&row.Job<Jobs.Length?"`["+Jobs[row.Job]+"]`":"";
        // The nine OP Hope objectives have no individual [pre required quest].
        // They belong to the 8523 area list unlocked by Operation_open (6170).
        if(q.Id is >=6171 and <=6179 && !CharStore.HopeUnlocked(row))return false;
        // Same local Lv35 duel roster as the playable NPC match (4742).
        if (q.Id is >=6592 and <=6594 && !CharacterEligible(row,4742)) return false;
        if (NorthmyreChoice(q.Id)) return NorthmyreEligible(row,q,branch,stage,job);
        bool Target(int[] t)=>t.Length==3&&(t[0]<0||t[0]==row.Job)&&(t[1]<0||t[1]==branch)&&(t[2]<0||t[2]==stage);
        return (q.Job==""||q.Job=="`[all]`"||q.Job==job)&&(q.Grow<0||q.Grow==branch)
            &&(q.Chain switch {
                10 => PetProgress.Eligible(row,q.Id),
                20 => ExpertJobs.Eligible(row,q.Id),
                _ => q.Chain<2 || q.Chain-2==stage
            })
            &&(q.Targets==null||q.Targets.Length==0||q.Targets.Any(Target)||ModCareers.AddedQuestTarget(row.Job,grow&15,q.Id))
            &&!(q.NonTargets??Array.Empty<int[]>()).Any(Target);
    }

    // Each CN100 [pre required quest] block is one complete route. IDs inside
    // a block are required together. Mixing parts from two routes is invalid.
    private static bool RequirementsMet(Quest q, HashSet<uint> completed)
    {
        if (q.Grade == "`[title]`" && !TitleBook.HistoryAllows(q.Id,completed)) return false;
        // CN100 Elvengard: [condition quest hide] 3156 on 4873 and 4875.
        // Only gates new offers. Existing accepted entries keep their progress.
        if (q.Id is 4873 or 4875 && completed.Contains(3156u)) return false;
        if (q.AnswerParent != 0 && !completed.Contains(q.AnswerParent)) return false;
        if (q.Excluded.Any(completed.Contains) ||
            (NorthmyreChoice(q.Id) && completed.Any(NorthmyreChoice))) return false;
        return q.Previous.All(completed.Contains)
            || (q.OtherPrevious?.Any(group => group.Length != 0 && group.All(completed.Contains)) ?? false);
    }

    // 三觉入口 12313 原前置是希洛克剧情 12301。加速角色跳过剧情链，
    // Lv100 且已二觉时直接开放领悟者卷轴，不再卡在剧情前置后看不到三觉任务。
    internal static bool ThirdAwakeningEntry(CharRow row, uint id) =>
        id == 12313 && row != null && row.Level >= 100 && (CharStore.GetGrowType(row) >> 4) == 2
        && !EffectiveCompleted(row).Contains(12313u) && !EffectiveCompleted(row).Contains(6413u);

    // 一觉的职业独立路线原前置是北方避难所之后的 3427。已转职角色要到那里只能先走剧情一觉，
    // 独立路线等于用不到。Lv50 尚未一觉时直接开放本转职独立路线的第一步，后续步骤仍按原顺序。
    internal static bool FirstAwakeningEntry(CharRow row, uint id)
    {
        if (row == null || row.Level < 50 || row.Job is 9 or 10) return false;
        byte grow = CharStore.GetGrowType(row);
        return (grow >> 4) == 0 && (grow & 15) != 0 &&
            AwakeningProfiles.Get(row.Job, grow & 15, 1)?.Routes?.Any(route =>
                route.Length != 0 && route[0] == id && !NorthmyreChoice(route[^1])) == true;
    }

    // 黑暗武士和缔造者没有转职，走的是自我觉醒，与上面的职业一觉分开判断。
    // 2680 两职业共用，缔造者另有专用的 5835，只开放后者，避免列出两个同名任务。
    internal static bool SelfAwakeningEntry(CharRow row, uint id) =>
        row is { Level: >= 50 } && (row.Job, id) is (9, 2680) or (10, 5835) &&
        CharStore.GetGrowType(row) >> 4 == 0;

    internal static bool RequirementsMet(CharRow row, uint id) =>
        ThirdAwakeningEntry(row, id) || FirstAwakeningEntry(row, id) || SelfAwakeningEntry(row, id)
        || !ById.Value.TryGetValue(id, out var q) || RequirementsMet(q, EffectiveCompleted(row).ToHashSet());

    // 同 RequirementsMet(row,id)，但完成集合由呼叫端算好傳入。
    // Available 全表掃描時逐任務重建集合曾耗時約60ms（2639候選×1500完成）。
    private static bool RequirementsMet(CharRow row, Quest q, HashSet<uint> completed) =>
        (q.Id == 12313 && row.Level >= 100 && (CharStore.GetGrowType(row) >> 4) == 2
            && !completed.Contains(12313u) && !completed.Contains(6413u))
        || q.Chain == 2 && (FirstAwakeningEntry(row, q.Id) || SelfAwakeningEntry(row, q.Id))
        || RequirementsMet(q, completed);

    // This gate only controls new offers. Expiration must not erase a quest
    // that the player had accepted, or add it to their completed list.
    private static bool OpenForOffer(Quest q, IReadOnlySet<ushort> events,
        IReadOnlySet<uint> books, bool dungeonEntry)
    {
        // 3879 and 3880 point to [main quest] 3878, absent in CN100.
        // No orphaned [sub] can be a standalone offer. Retain old progress.
        if (q.Grade == "`[sub]`" && EpicQuests.ParentOf(q.Id) == 0) return false;
        // FIX-0011. The CN100 title book marks the general page as
        // unreachable and the Tower of Despair page as historical.
        // Restrict only the 74 remaining new offers. Existing accepted
        // rows, earned items, completion flags and pending mail stay intact.
        if (q.Grade == "`[title]`" && q.Id is
            >=6600 and <=6648 or                 // Tower of Despair
            >=6546 and <=6548 or                 // Tower of Death
            >=6555 and <=6562 or 6649 or 6650 or // Otherverse
            >=6754 and <=6759 or                 // Luke raid
            >=8907 and <=8912) return false;     // original Fiend War
        // 6741..6747 explicitly carry [impossible achievement quest].
        // CN100 titlebook.etc has no zombie event slots and hides the
        // event page. Its 12 obsolete script records must not become
        // level-only offers. Existing accepted and completed records stay.
        if (q.Grade=="`[title]`" && (q.Id is >=6713 and <=6718 or >=6741 and <=6753 ||
            TitleBook.PostalOnly(q.Id))) return false;
        if (q.EventOnly || (q.Event != 0 && !events.Contains(q.Event))) return false;
        if (q.BookItem != 0 && !books.Contains(q.Id)) return false;
        if (!dungeonEntry && (q.Grade is "`[automission]`" or "`[auto daily mission]`" ||
            EpicQuests.AssignedOnEntry(q.Id))) return false;
        return true;
    }

    // FIX-0001. The normal solo story can open a district after its last
    // auto-mission level. Keep the original range, allowing a late start
    // only while the character is still in that part of the campaign.
    private static bool InOfferRange(int level, Quest q, HashSet<uint> completed, bool dungeonEntry)
    {
        if (level < q.Min) return false;
        if (level <= q.Max) return true;
        // A single Lv86 side quest requires 3944, normally finished at 89.
        if (q.Id == 6250) return completed.Contains(3944) && !completed.Contains(3989);
        if (!dungeonEntry || q.Grade != "`[auto daily mission]`") return false;
        (uint open, uint next) = q.Id switch
        {
            13031 => (3280u, 3332u),
            13033 => (3332u, 3428u),
            13036 => (3428u, 3449u),
            13037 => (3449u, 3478u),
            13040 => (3478u, 3515u),
            13044 => (3554u, 3622u),
            13047 => (3622u, 3697u),
            13050 => (3697u, 3757u),
            13053 => (3779u, 3944u),
            _ => (0u, 0u)
        };
        return open != 0 && completed.Contains(open) && !completed.Contains(next);
    }

    public static bool CanAccept(CharRow row, uint id, ActivityControl activities, bool dungeonEntry = false)
    {
        if (row == null || !CharacterEligible(row, id) || !FactionQuests.Visible(row, id)) return false;
        if (Sanctuary.Quest(id) && !Sanctuary.Unlocked(id,activities.MayWeek(Sanctuary.Event,DateTimeOffset.UtcNow))) return false;
        if (!ById.Value.TryGetValue(id, out var q)) return CharStore.GetAcceptedQuests(row).Contains(id);
        var completed = EffectiveCompleted(row).ToHashSet();
        if (completed.Contains(id) || EpicQuests.IsSubOfCompletedParent(id, completed)) return false;
        var active = CharStore.GetAcceptedQuests(row);
        if (!active.Contains(id) && (q.Excluded.Any(active.Contains) || (NorthmyreChoice(id) && active.Any(NorthmyreChoice)) ||
            !OpenForOffer(q, activities.VisibleEventIds().ToHashSet(), CharStore.UnlockedStoryBooks(row), dungeonEntry))) return false;
        return EpicQuests.CanUseStep(id,active,completed) && EpicQuests.DailyAvailable(id,active,completed)
            && (active.Contains(id)
            || (InOfferRange(row.Level, q, completed, dungeonEntry) && RequirementsMet(row, q, completed)));
    }
    // 任務鏈後繼表（Previous/OtherPrevious 反向），供完成位圖判斷
    // 加速通行標記是否落在正在進行的任務鏈後面。
    private static readonly Lazy<Dictionary<uint, List<uint>>> Successors = new(() =>
    {
        var map = new Dictionary<uint, List<uint>>();
        void Link(uint from, uint to)
        {
            if (!map.TryGetValue(from, out var list)) map[from] = list = new List<uint>();
            if (!list.Contains(to)) list.Add(to);
        }
        foreach (var q in Quests.Value)
        {
            foreach (uint prev in q.Previous) Link(prev, q.Id);
            if (q.OtherPrevious != null)
                foreach (var group in q.OtherPrevious)
                    foreach (uint prev in group) Link(prev, q.Id);
        }
        return map;
    });

    internal static byte[] Completed(CharRow row, int roadStage) => Completed(row, null, roadStage);
    public static byte[] Completed(CharRow row, IEnumerable<uint>? extraUnlocks = null, int roadStage = 0)
    {
        var bytes=new byte[30004];BitConverter.GetBytes(30000u).CopyTo(bytes,0);
        // 已接未完成的任務不能同時在完成位圖亮起：加速通行疊加與合成
        // 完成標記若蓋到正在做的任務，客戶端手冊/引導會把它當已完成
        // 或未接。真完成（存檔 completed_quests）優先，不受影響。
        var real=row==null?new HashSet<uint>():CharStore.GetCompletedQuests(row).ToHashSet();
        var active=row==null?new HashSet<uint>()
            :CharStore.GetAcceptedQuests(row).Where(id=>!real.Contains(id)).ToHashSet();
        if(row!=null)foreach(uint id in EffectiveCompleted(row))
            if(id>0&&id<30000&&!active.Contains(id))bytes[4+id]=1;
        // 加速通行標記也不能蓋到已接任務的後續步：12171[風暴航路]/
        // 12176[智慧的引導]已接時若位圖仍標 12172/12177 完成，客戶端
        // 在同一入口只給普通本（需先交付 12172/12177）不給劇情本，
        // 進圖被服務端擋下、出圖同步後任務看起來變未接。鏈進行中
        // 只抑制該鏈後續步的疊加，其他區域通行標記照舊；真完成後
        // 由存檔完成位圖接手。
        var blocked = new HashSet<uint>(active);
        if (extraUnlocks != null && active.Count != 0)
        {
            var queue = new Queue<uint>(active);
            while (queue.Count != 0)
            {
                uint current = queue.Dequeue();
                if (!Successors.Value.TryGetValue(current, out var next)) continue;
                foreach (uint id in next)
                    if (!real.Contains(id) && blocked.Add(id)) queue.Enqueue(id);
            }
        }
        // 加速角色的区域通行标记只叠加在下发位图上，存档 completed_quests 不变。
        if(extraUnlocks!=null)foreach(uint id in extraUnlocks)
            if(id>0&&id<30000&&!blocked.Contains(id))bytes[4+id]=1;
        if (row != null && roadStage > 0) AddTravelFlags(bytes, roadStage);
        return Wire.ZlibCompress(bytes);
    }
    public static IReadOnlyList<uint> Available(CharRow row, ActivityControl activities)
    {
        var complete=EffectiveCompleted(row).ToHashSet();var accepted=CharStore.GetAcceptedQuests(row).ToHashSet();
        // DIAG blade-song-quests: 限制中的活动角色可接列表只剩 etc [acceptable quest list]；
        // 非活动角色看不到专属任务。活动结束的转换在角色列表阶段已落标记，这里不用再判结束。
        int grow = CharStore.GetGrowType(row);
        var events = activities.VisibleEventIds().ToHashSet();
        int sanctuaryWeek=events.Contains(Sanctuary.Event) ? activities.MayWeek(Sanctuary.Event,DateTimeOffset.UtcNow) : -1;
        var books = CharStore.UnlockedStoryBooks(row);
        var blade = BladeSongRestrictions.Parse(row);
        // 20698-20701 決鬥稱號任務在客戶端 PVF 無名稱, 投影到可接列表會顯示
        // 空名「角色」任務; 只保留愛莎旁聊天接取路徑, 不進可接投影。
        // 便宜的職業/資格判定先行，短路掉大半候選再做前置鏈檢查。
        var offered = Quests.Value.Where(q => q.Id is not (>=20698 and <=20701)
            && !complete.Contains(q.Id)
            && CharacterEligible(row, q, grow) && FactionQuests.Visible(row, q.Id)
            && BladeSongRestrictions.AllowsQuest(blade,row.Level,q.Id)
            && !EpicQuests.IsSubOfCompletedParent(q.Id,complete)
            && (!Sanctuary.Quest(q.Id) || Sanctuary.Unlocked(q.Id,sanctuaryWeek))
            && EpicQuests.CanUseStep(q.Id,accepted,complete)
            && EpicQuests.DailyAvailable(q.Id,accepted,complete)
            && (accepted.Contains(q.Id) || (InOfferRange(row.Level, q, complete, false)
                && OpenForOffer(q, events, books, false) && !q.Excluded.Any(accepted.Contains)
                && !(NorthmyreChoice(q.Id) && accepted.Any(NorthmyreChoice))
                && q.Grade != "`[invisible]`" && q.Grade != "`[system]`" && RequirementsMet(row, q, complete))))
            .Select(q=>q.Id).ToList();
        // 手冊候選（N21）必須包含全部已接任務，客戶端才會把 N561 的
        // 已接狀態顯示出來。事件活動關閉、聖域週次未開、資格變化只
        // 擋新接取，不能讓已接的事件/活動任務重登後變回未接。
        foreach (uint id in accepted)
        {
            if (id is >=20698 and <=20701 || complete.Contains(id)
                || EpicQuests.IsSubOfCompletedParent(id,complete)
                || !EpicQuests.CanUseStep(id,accepted,complete)) continue;
            if (ById.Value.TryGetValue(id,out var q)
                && q.Grade is "`[invisible]`" or "`[system]`") continue;
            offered.Add(id);
        }
        return offered.Distinct().Order().ToArray();
    }

    // 接取持久化投影自測：事件任務、聖域任務、資格已變的任務在
    // 活動全關時仍須同時出現在 N561 已接與 N21 手冊候選，且完成
    // 位圖不能把已接任務標成完成（加速通行疊加亦然）。
    internal static string SelfTest()
    {
        var row = new CharRow(1,"selftest",0,"quest-selftest",100,0,
            "{\"grow_type\":49,\"accepted_quests\":[8886,17004,12450,8665],"
            +"\"completed_quests\":[8884,8885,17000]}");
        // GM 已接清單名稱/類型:8886 須有名稱,目錄任務名稱全覆蓋。
        if (QuestName(8886).Length == 0 || GmInfo(8886).Grade.Length == 0
            || Quests.Value.Any(q => QuestName(q.Id).Length == 0))
            throw new InvalidOperationException("quest-selftest FAIL gm-name");
        // Completion window rows: 100+30 stack, replaced slot, untouched slot,
        // spent slot, avatar kept out. 3 header bytes plus 19 per reward.
        var gains = GameServer.QuestWindowGains(
            [(121,3037,100),(122,3171,5),(123,3171,9),(124,3037,8)],
            [(121,3037,130),(122,3037,2),(123,3171,9),(124,3037,3),(9,43158,1)]);
        var tail = new List<byte>();
        GameServer.AppendQuestWindowGains(tail, gains);
        if (gains.Count != 2 || gains[0] != (121,3037L,30L,false) || gains[1] != (122,3037L,2L,true) ||
            tail.Count != 3+19*2 || tail[2] != 2 || tail[3] != 121 || tail[9] != 30)
            throw new InvalidOperationException("quest-selftest FAIL window-gains");
        var active = EffectiveAccepted(row, CharStore.GetAcceptedQuests(row));
        foreach (uint id in new uint[]{8886,17004,12450,8665})
            if (!active.Contains(id))
                throw new InvalidOperationException("quest-selftest FAIL active "+id);
        string dir = Path.Combine(Path.GetTempPath(),
            "quest-selftest-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var activities = new ActivityControl(dir);
            // 没推过主线的 Lv50 角色：每个转职恰好多出独立路线的第一步，49 级和已一觉的不开放。
            // 自我觉醒是另一套任务，黑暗武士与缔造者各只列一个。
            for (int job = 0; job < 16; job++)
                for (int branch = 0; branch <= 5; branch++)
                {
                    if (AwakeningProfiles.Get(job,branch,1)?.Routes is not { } routes) continue;
                    uint[] expected = job switch
                    {
                        9 => [2680u], 10 => [5835u],
                        _ => routes.Where(t => !NorthmyreChoice(t[^1])).Select(t => t[0]).Distinct().Order().ToArray()
                    };
                    uint[] Offered(int level, int stage) => Available(new CharRow(1,"selftest",0,"quest-selftest",level,job,
                        "{\"grow_type\":"+(branch|stage<<4)+"}"),activities)
                        .Where(id => ById.Value.TryGetValue(id,out var q) && q.Chain == 2).ToArray();
                    if (expected.Length == 0 || !Offered(50,0).SequenceEqual(expected)
                        || Offered(49,0).Length != 0 || Offered(50,1).Length != 0)
                        throw new InvalidOperationException($"quest-selftest FAIL awakening {job}/{branch}");
                }
            var manual = Available(row, activities);
            foreach (uint id in new uint[]{8886,17004,12450,8665})
                if (!manual.Contains(id))
                    throw new InvalidOperationException("quest-selftest FAIL manual "+id);
            // 巴恩是 PVF 城鎮常駐錨點, 活動 2646 關閉藏不了人; 服務端須
            // 保證入口全關: 未接的聖域任務不下發、17000..17004 全不可接
            // (含已接 17004 的重接同步)、Closed 判定與關閉提示就緒供
            // C33/C34/商店拒絕回覆。重新開啟後判定須翻回開放。
            if (!Sanctuary.Closed(activities)
                || manual.Any(id => id is >=17000 and <=17003)
                || Sanctuary.Quests.Any(id => CanAccept(row,id,activities)
                    || Sanctuary.Unlocked(id,-1))
                || !Sanctuary.ClosedNotice.Contains("已关闭"))
                throw new InvalidOperationException("quest-selftest FAIL sanctuary-closed");
            activities.Update(activities.Read().Revision,true,
                new[]{new ActivityControl.Entry(Sanctuary.Event,"圣域降临",true)});
            if (Sanctuary.Closed(activities) || !CanAccept(row,17001,activities))
                throw new InvalidOperationException("quest-selftest FAIL sanctuary-reopen");
        }
        finally { Directory.Delete(dir, true); }
        var bitmap = Wire.ZlibDecompress(Completed(row, new uint[]{8665,12168}));
        if (bitmap[4+8665] != 0 || bitmap[4+12168] != 1 || bitmap[4+8884] != 1)
            throw new InvalidOperationException("quest-selftest FAIL bitmap");
        // 已接劇情步的後續步不能被加速通行標記蓋成完成，否則同一入口
        // 客戶端只給普通本不給劇情本（12171->12172 風暴航路、
        // 12176->12177 智慧的引導）；無關分支通行標記（12124）照舊。
        var chainRow = new CharRow(1,"selftest",0,"quest-selftest",100,0,
            "{\"accepted_quests\":[12171,12176],\"completed_quests\":[12170,12175]}");
        var chainBitmap = Wire.ZlibDecompress(Completed(chainRow,
            new uint[]{12171,12172,12176,12177,12124}));
        if (chainBitmap[4+12171] != 0 || chainBitmap[4+12172] != 0
            || chainBitmap[4+12176] != 0 || chainBitmap[4+12177] != 0
            || chainBitmap[4+12124] != 1 || chainBitmap[4+12170] != 1)
            throw new InvalidOperationException("quest-selftest FAIL bitmap-successor");
        // 已 ready 重複 C33 只 ACK 無 561 (12383 閃退); 未 ready 首次仍走正常下發。
        var readyRow = new CharRow(1,"selftest",0,"quest-selftest",100,0,
            "{\"accepted_quests\":[12383],\"wisdom_map_ready\":{\"12383\":true}}");
        if (!CharStore.WisdomReady(readyRow,12383)
            || !GameServer.SirocoRangeDupAckOnly(true,true,CharStore.WisdomReady(readyRow,12383))
            || GameServer.SirocoRangeDupAckOnly(true,true,false)
            || GameServer.SirocoRangeDupAckOnly(false,true,true)
            || GameServer.SirocoRangeDupAckOnly(true,false,true))
            throw new InvalidOperationException("quest-selftest FAIL siroco-dup-ack-only");
        // 聖域巴恩在賽麗亞旅館 (38/1): 實測點擊點 (426,281) 須通過會面
        // 判定 (舊座標錚點曾拒絕致 17000 點了不完成), 房外仍拒絕。
        var inn = new GameSession { Phase="Town", Town=38, Area=1, X=426, Y=281 };
        if (!Sanctuary.AtBhan(inn)
            || Sanctuary.AtBhan(new GameSession { Phase="Town", Town=38, Area=0, X=426, Y=281 })
            || Sanctuary.AtBhan(new GameSession { Phase="Town", Town=39, Area=1, X=426, Y=281 })
            || Sanctuary.AtBhan(new GameSession { Phase="Dungeon", Town=38, Area=1, X=426, Y=281 }))
            throw new InvalidOperationException("quest-selftest FAIL sanctuary-bhan-inn");
        // 聖域劇情出本落點教團前哨 155/0: 會面仍須回旅館, 交付在城鎮
        // 任意處可按完成 (17001 1/1 在 155 按完成曾被位置門檻拒絕);
        // 地下城內交付仍拒絕。
        var outpost = new GameSession { Phase="Town", Town=155, Area=0, X=340, Y=344 };
        if (Sanctuary.ConversationPlace(outpost,handIn:false)
            || !Sanctuary.ConversationPlace(outpost,handIn:true)
            || !Sanctuary.ConversationPlace(inn,handIn:true)
            || Sanctuary.ConversationPlace(new GameSession { Phase="Dungeon", Town=155, Area=0 },handIn:true))
            throw new InvalidOperationException("quest-selftest FAIL sanctuary-handin-town");
        // 獵殺 remaining 逐目標 9-bit 打包: 17004 全未殺須 1|1<<9|1<<18
        // (舊總和 3 顯示第一目標 -2/1), 部分達成與全達成欄位正確;
        // 一般三目標 3203 (4/6/7) 同理。
        CharRow HuntRow(string counts) => new CharRow(1,"selftest",0,"quest-selftest",100,0,
            "{\"accepted_quests\":[17004,3203],\"completed_quests\":[17000]"
            +(counts=="" ? "" : ",\"epic_hunt_counts\":{"+counts+"}")+"}");
        if (EpicQuests.HuntRemaining(HuntRow(""),17004) != (1u|1u<<9|1u<<18)
            || EpicQuests.HuntRemaining(HuntRow("\"17004\":[1,0,1]"),17004) != 1u<<9
            || EpicQuests.HuntRemaining(HuntRow("\"17004\":[1,1,1]"),17004) != 0
            || EpicQuests.HuntRemaining(HuntRow(""),3203) != (4u|6u<<9|7u<<18)
            || EpicQuests.HuntRemaining(HuntRow("\"3203\":[4,3,7]"),3203) != 3u<<9)
            throw new InvalidOperationException("quest-selftest FAIL hunt-remaining-packed");
        // 17004 三目標只在普通本 115/116/117 的命名 BOSS (普通級以上)
        // 計數: 劇情本 112/113/114 的 BOSS 是不同怪物不計 (實測打完劇情
        // 113/114 仍 0/1), 錯本目標與非 BOSS 不計; 隱藏迷宮 BOSS
        // 109013890 取代目標時計入該本目標, 不再打完普通本也不計數。
        var hunt17004 = EpicQuests.GetHunt(17004);
        if (hunt17004 == null || hunt17004.Targets.Length != 3
            || Sanctuary.HuntIndex(400002115,109013881,true) != 0
            || Sanctuary.HuntIndex(400002116,109014572,true) != 1
            || Sanctuary.HuntIndex(400002117,407004417,true) != 2
            || Sanctuary.HuntIndex(400002115,Sanctuary.HiddenBoss,true) != 0
            || Sanctuary.HuntIndex(400002116,Sanctuary.HiddenBoss,true) != 1
            || Sanctuary.HuntIndex(400002117,Sanctuary.HiddenBoss,true) != 2
            || Sanctuary.HuntIndex(400002112,109014009,true) != -1
            || Sanctuary.HuntIndex(400002113,407004419,true) != -1
            || Sanctuary.HuntIndex(400002114,109013885,true) != -1
            || Sanctuary.HuntIndex(400002116,109013881,true) != -1
            || Sanctuary.HuntIndex(400002116,109014572,false) != -1
            || Sanctuary.StoryStage(400002112,109014009,true) != 0
            || Sanctuary.StoryStage(400002113,407004419,true) != 1
            || Sanctuary.StoryStage(400002114,109013885,true) != 2
            || Sanctuary.StoryStage(400002116,109014572,true) != -1)
            throw new InvalidOperationException("quest-selftest FAIL sanctuary-hunt-targets");
        for (int i = 0; i < 3; i++)
            foreach (int difficulty in new[]{0,1,2})
                if (!EpicQuests.MatchesTarget(hunt17004.Targets[i],
                        (uint)hunt17004.Targets[i].Dungeon,difficulty,
                        (uint)hunt17004.Targets[i].Monster,1,true))
                    throw new InvalidOperationException("quest-selftest FAIL sanctuary-hunt-targets");
        // 疑惑之村任務3352電梯房76384:布景哥布林423不阻塞清房,
        // 獨眼巨人424/56716(Lv49,special1/index0,team100)為唯一敵人,
        // 其死亡清房後送N254停穩電梯(普通入口16408同款)。StartMap
        // 每隻22byte,表頭18byte+count1byte。
        var lift = Packets.StartMap(76384, 1);
        ushort LiftActor(int i) => BitConverter.ToUInt16(lift, 19 + i * 22 + 6);
        uint LiftCode(int i) => BitConverter.ToUInt32(lift, 19 + i * 22 + 8);
        if (lift[18] != 2 || LiftActor(0) != 423 || LiftCode(0) != 1 || lift[19 + 21] != 1
            || LiftActor(1) != 424 || LiftCode(1) != 56716 || lift[19 + 22 + 12] != 49
            || lift[19 + 22 + 15] != 1 || lift[19 + 22 + 16] != 0
            || BitConverter.ToUInt32(lift, 19 + 22 + 17) != 100 || lift[19 + 22 + 21] != 0
            || Packets.RoomMonsterCount(76384) != 1
            || Packets.ClearedEnemyCount(76384, new HashSet<uint>{424}) != 1
            || Packets.ClearedEnemyCount(76384, new HashSet<uint>{423}) != 0
            || !Packets.IsExtendedFriend(76384, 423) || Packets.IsExtendedFriend(76384, 424)
            || Packets.NativeMonsterTeam(76384, 424) != 100)
            throw new InvalidOperationException("quest-selftest FAIL village-elevator-76384");
        // 米內特雙錨點:3266/3268/3276在阿法利亞(41,1)與暗黑城廣場
        // (42,0)任一處會面都放行,其他地點與其他任務不放行。
        if (!GameServer.MinetteMeetPlace(3268, 41, 1) || !GameServer.MinetteMeetPlace(3268, 42, 0)
            || !GameServer.MinetteMeetPlace(3276, 42, 0) || !GameServer.MinetteMeetPlace(3276, 41, 1)
            || !GameServer.MinetteMeetPlace(3266, 41, 1) || !GameServer.MinetteMeetPlace(3266, 42, 0)
            || GameServer.MinetteMeetPlace(3268, 42, 2) || GameServer.MinetteMeetPlace(3268, 40, 1)
            || GameServer.MinetteMeetPlace(3250, 42, 0))
            throw new InvalidOperationException("quest-selftest FAIL minette-dual-anchor");
        // 毀滅紀碎片補齊:3473需10164800x3,前置應得5。持有0補3、
        // 持有2補1、持有5不補、前置未完成不補、3473已完成不補;
        // 後段3509需10,應得10持有8補2。
        CharRow FragRow(string active, string done, long held) => new CharRow(1,"selftest",0,"quest-selftest",100,0,
            "{\"accepted_quests\":["+active+"],\"completed_quests\":["+done+"]"
            +(held>0 ? ",\"inventory\":[[177,10164800,"+held+"]]" : "")+"}");
        long FragGrant(CharRow r) => LevelStory.TopUpGrants(r)
            .Where(g => g.Item == 10164800).Sum(g => g.Count);
        if (FragGrant(FragRow("3458,3473","3449,3456,3460,3472",0)) != 3
            || FragGrant(FragRow("3458,3473","3449,3456,3460,3472",2)) != 1
            || FragGrant(FragRow("3458,3473","3449,3456,3460,3472",5)) != 0
            || FragGrant(FragRow("3473","",0)) != 0
            || FragGrant(FragRow("","3449,3456,3460,3472,3473",0)) != 0
            || FragGrant(FragRow("3509","3449,3456,3460,3472,3473,3476,3483",8)) != 2
            || FragGrant(FragRow("3509","3449,3456,3460,3472,3473,3476,3483",10)) != 0)
            throw new InvalidOperationException("quest-selftest FAIL fragment-topup");
        // 故事簿:53 本全有任務映射且不重複,蒼穹上的旋渦(1/3)
        // 10160467->2905 Lv90;C507 action139 body 解析實測形狀,
        // action130/非零保留欄不誤認。
        var bookItems = Enumerable.Range(10149044,45).Select(i=>(long)i)
            .Concat(new long[]{10160467,10160468,10160469,10162995,10162996,10162997,10162998,10317368})
            .ToArray();
        if (bookItems.Length != 53
            || bookItems.Any(i => !CharStore.StoryVolume(i) || !IsStoryItem(i)
                || StoryQuest(i,100) == 0 || StoryBookQuest(i).Id != StoryQuest(i,100))
            || bookItems.Select(i => StoryQuest(i,100)).Distinct().Count() != 53
            || StoryBookQuest(10160467) != (2905u,90)
            || StoryQuest(10160467,89) != 0)
            throw new InvalidOperationException("quest-selftest FAIL story-book-map");
        var bookBody = new byte[19];
        BitConverter.GetBytes((ushort)65).CopyTo(bookBody,0);
        BitConverter.GetBytes(139u).CopyTo(bookBody,7);
        BitConverter.GetBytes(2905u).CopyTo(bookBody,11);
        if (!GameServer.TryParseStoryBookAction(bookBody,out ushort bookSlot,out uint bookQuest)
            || bookSlot != 65 || bookQuest != 2905)
            throw new InvalidOperationException("quest-selftest FAIL story-book507-parse");
        BitConverter.GetBytes(130u).CopyTo(bookBody,7);
        bool badAction = GameServer.TryParseStoryBookAction(bookBody,out _,out _);
        BitConverter.GetBytes(139u).CopyTo(bookBody,7);
        bookBody[2] = 1;
        if (badAction || GameServer.TryParseStoryBookAction(bookBody,out _,out _))
            throw new InvalidOperationException("quest-selftest FAIL story-book507-reject");
        // N703 故事簿完成資訊：空清單 4B 清視圖；每筆 48B、首字節
        // 完成態 1、+4 任務號；重複/越界去重過濾。
        var info703 = GameServer.StoryBookInfo703(new uint[]{2905,2905,0,30000});
        if (!GameServer.StoryBookInfo703(Array.Empty<uint>()).SequenceEqual(new byte[4])
            || info703.Length != 52 || BitConverter.ToUInt32(info703,0) != 1
            || info703[4] != 1 || BitConverter.ToUInt32(info703,8) != 2905)
            throw new InvalidOperationException("quest-selftest FAIL story-book703");
        // 客戶端不單獨交付分步任務，主任務的每一步都要有伺服器端結案路徑。
        foreach (uint parent in Quests.Value.Select(q=>q.Id).Where(EpicQuests.NeedsAllSteps))
            foreach (uint step in EpicQuests.RequiredSubs(parent))
                if (step != 3473 && !EpicQuests.IsMapStep(step) && !LevelStory.ParentStep(step))
                    throw new InvalidOperationException("quest-selftest FAIL parent-step "+step);
        foreach (uint step in new uint[]{3614,3426})
        {
            uint parent = EpicQuests.ParentOf(step);
            if (!EpicQuests.NeedsAllSteps(parent) || !LevelStory.ParentStep(step))
                throw new InvalidOperationException("quest-selftest FAIL parent-step-known "+step);
        }
        return "quest-selftest PASS accepted-projection event/sanctuary/ineligible/bitmap siroco-dup-ack-only sanctuary-bhan-inn sanctuary-handin-town hunt-remaining-packed sanctuary-hunt-targets sanctuary-closed bitmap-successor village-elevator-76384 minette-dual-anchor fragment-topup story-book507 story-book703";
    }

    // 接任/完成投影耗時量測（合成滿級角色：已完成約1500、已接20）。
    // 只印耗時不判 PASS/FAIL，供優化前後對比；不碰真存檔。
    internal static string PerfSelfTest()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "quest-perf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var activities = new ActivityControl(dir);
            var completed = string.Join(",", Enumerable.Range(3000, 1500));
            var accepted = string.Join(",", Enumerable.Range(12000, 20));
            var row = new CharRow(1, "perf", 0, "quest-perf", 100, 0,
                "{\"grow_type\":49,\"accepted_quests\":[" + accepted +
                "],\"completed_quests\":[" + completed + "]}");
            string Bench(string name, Func<object> run)
            {
                run();
                var times = new List<double>();
                for (int i = 0; i < 50; i++)
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    run();
                    times.Add(sw.Elapsed.TotalMilliseconds);
                }
                times.Sort();
                return $"{name} median={times[25]:F2}ms p90={times[45]:F2}ms";
            }
            return "quest-perf " + string.Join(" | ",
                Bench("Available21", () => Available(row, activities)),
                Bench("Completed342", () => Completed(row, null)),
                Bench("EffectiveAccepted561",
                    () => EffectiveAccepted(row, CharStore.GetAcceptedQuests(row))),
                Bench("CanAccept", () => CanAccept(row, 12171, activities)));
        }
        finally { Directory.Delete(dir, true); }
    }
    // The existing solo campaign boost belongs to a completed episode.
    // Only a direct successor in a satisfied route can set the level floor.
    internal static int NextStoryLevel(CharRow row, uint finished)
    {
        if (row.Level >= 100 || !ById.Value.TryGetValue(finished,out var source)
            || source.Grade != "`[epic]`" || LevelStory.ExcludedFromSkip(finished)) return 0;
        var done = CharStore.GetCompletedQuests(row).ToHashSet();
        if (!done.Contains(finished)) return 0;
        var active = CharStore.GetAcceptedQuests(row);
        int grow = CharStore.GetGrowType(row);
        int best = int.MaxValue;
        bool Follows(uint[] group) => group.Contains(finished) && group.All(done.Contains);
        foreach (var q in Quests.Value)
        {
            if (q.Grade != "`[epic]`" || q.Min > 100 || LevelStory.ExcludedFromSkip(q.Id)
                || done.Contains(q.Id) || q.Max < row.Level || q.Min > row.Level + 5
                || (!Follows(q.Previous) && q.OtherPrevious?.Any(Follows) != true)
                || !RequirementsMet(q,done) || q.Excluded.Any(active.Contains)
                || !CharacterEligible(row,q,grow) || !FactionQuests.Visible(row,q.Id)
                || !BladeSongRestrictions.CanAcceptQuest(row,q.Id)) continue;
            // The 95 quest points at a permanent item with [minimum level] 96.
            // Retain the solo rule only on hand-in. These CN100 main quests
            // name a single dungeon with a higher [minimum required level].
            // Neither a login nor merely accepting a quest grants experience.
            int threshold = q.Id switch
            {
                CharStore.BoardAirshipQuest => Math.Max(96, q.Min),
                3188 => Math.Max(23, q.Min), // 15
                3524 => Math.Max(65, q.Min), // 82
                3851 or 3858 or 3859 or 3861 or 3864 or 3875 or 3876 or 3877 or 3881
                    => Math.Max(86, q.Min), // 193, 194, 195
                _ => q.Min
            };
            best = Math.Min(best,threshold);
        }
        return best > row.Level && best <= 100 ? best : 0;
    }
}
