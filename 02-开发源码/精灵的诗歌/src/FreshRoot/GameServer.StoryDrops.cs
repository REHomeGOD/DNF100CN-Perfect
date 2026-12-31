using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

public static partial class DungeonRewards
{
    // PVF itemdropinfo_monseter, itemdropinfo_common, equipment and stackable creation tables.
    private sealed record StoryRules(int[][] Rates, int[] Rarity, double[] Type, double[] Difficulty,
        double[] Party, int[][] Gold, int[][] Ranges, int[][] Gear, int[][] Stacks);
    private static readonly Lazy<StoryRules> Story = new(() =>
    {
        using var input = typeof(DungeonRewards).Assembly.GetManifestResourceStream("FreshRoot.story-drops.json.gz")!;
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<StoryRules>(gzip)!;
    });

    // etc/independent_drop.etc. Each of these twelve monster codes has
    // the same fourteen unconditional single-item rows at all difficulties.
    private static readonly (long Item,int Rate)[] IndependentMaterials =
    [
        (3028, 16600), (3142, 16600), (3151, 16600), (3156, 16600),
        (3019, 2000), (3020, 2000), (3021, 2000), (3022, 2000),
        (3027, 16600), (3030, 17000), (3176, 20000), (3051, 20000),
        (3052, 20000), (3053, 20000),
    ];

    // 劇情掉落 stack 表的品級欄，供自動拾取判材料品級；不在表回 -1。
    private static readonly Lazy<Dictionary<long,int>> StackRarities = new(() =>
        Story.Value.Stacks.GroupBy(r => (long)r[0])
            .ToDictionary(g => g.Key, g => g.Max(r => r[2])));
    internal static int StackRarity(long item) =>
        StackRarities.Value.TryGetValue(item, out int rarity) ? rarity : -1;

    internal static bool IsDropMaterial(long item) =>
        IndependentMaterials.Any(r => r.Item == item) || StoryMaterials.Any(r => r.Item == item) ||
        IsStoryIndependentMaterial(item) || IsStoryFragment(item) || item is 3311 or 3326 or 3330 or 3331 or 3341 or 10159142 or 10159144 || SceneMaterials.Material(item) || RegionalSalvage.Material(item);

    // Use the existing solo campaign's ordinary drop scale. The CN100
    // world table specifies per-level entries, separate from monster-specific
    // independent_drop.etc. No arena, PC-room or timed event variants.
    private const int StoryRollScale = 10000;
    internal static void AppendStoryMaterials(List<(long Item,long Count)> loot, int level, Random rng)
    {
        foreach (var rule in StoryMaterials)
            if (level >= rule.Min && level <= rule.Max && rng.Next(StoryRollScale) < GmPanelRates.Scale(rule.Rate,GmPanelRates.World,StoryRollScale))
                loot.Add((rule.Item,1));
        // 世界徽章是不同欄位，按原表每條非零權重獨立判定（1.5 #93/#181）。
        if (level is >=25 and <=200 && GmPanelRates.World>0)
            foreach (var row in WorldEmblems)
                if (!row.Platinum || level>=99 || (level&1)!=0)
                    if (rng.Next(1_000_000) < GmPanelRates.Scale(row.Rate*100,GmPanelRates.World,1_000_000))
                        loot.Add((row.Item,1));
    }

    internal static void AppendIndependentMaterials(List<(long Item,long Count)> loot, uint monster, int difficulty, Random rng)
    {
        if (monster is not (56107 or 56410 or 56411 or 56418 or 56419 or 61007 or 61116 or 61153 or 61400 or 61401 or 61421 or 61424)) return;
        foreach (var row in IndependentMaterials)
            if (rng.Next(1000000) < row.Rate) loot.Add((row.Item,1));
        // 12 個通用來源中只有 8 個列出挑戰書 3331，保留同怪多條概率行（1.5 #181）。
        if (difficulty is <0 or >4) return;
        void Book(int rate,int count=1){ if (rng.Next(1_000_000)<rate) loot.Add((3331,count)); }
        if (monster is 56107 or 56410 or 56418 or 56419)
            Book(new[]{39200,44800,50400,56000,56000}[difficulty]);
        else if (monster==56411)
            Book(new[]{9800,11200,12600,14000,14000}[difficulty]);
        else if (monster is 61007 or 61153 or 61424)
        {
            Book(new[]{65333,74667,84000,93333,93333}[difficulty]);
            Book(new[]{65333,74667,84000,93333,93333}[difficulty]);
            Book(new[]{0,93333,186667,373333,373333}[difficulty]);
            Book(new[]{0,46667,93333,186667,186667}[difficulty]);
            if (rng.Next(1_000_000)<new[]{116667,233333,350000,583333,583333}[difficulty])
                loot.Add((3229,2));
        }
    }

    // CN100 stackable [creation rate] uses the same relative-weight selection as gear.
    // The reachable nonuniform pool contains fourteen common throwing items.
    // All 56 recipes use 1000. Rarity 4 is outside the current ordinary draw.
    private static int CommonStackWeight(int item) => item switch
    {
        6009 or 6010 or 6012 or 6013 => 700,
        6001 or 6008 => 750,
        6004 or 6011 => 800,
        6005 or 6007 => 850,
        6002 or 6006 => 900,
        6003 or 80006 => 1000,
        _ => 0
    };

    private static int DrawStack(int[][] matches, Random rng)
    {
        if (matches[0][2] == 0)
        {
            int total = matches.Sum(r => CommonStackWeight(r[0]));
            if (total > 0 && matches.All(r => CommonStackWeight(r[0]) > 0))
            {
                int draw = rng.Next(total);
                foreach (var item in matches)
                    if ((draw -= CommonStackWeight(item[0])) < 0) return item[0];
            }
        }
        // Keep unknown or uniform pools intact if the embedded roster changes.
        return matches[rng.Next(matches.Length)][0];
    }

    private static bool RollStoryCategory(int[] rates,int kind,int difficulty,int members,
        int category,Random rng)
    {
        var rules=Story.Value;
        double p=rates[category+2]*rules.Type[category*4+Math.Clamp(kind,0,3)]
            *rules.Difficulty[category*5+Math.Clamp(difficulty,0,4)]
            *rules.Party[category*4+Math.Clamp(members,1,4)-1];
        if (category==2 && GmPanelRates.Equipment!=100) p=Math.Min(StoryRollScale,p*GmPanelRates.Equipment/100d);
        return rng.Next(StoryRollScale)<Math.Floor(p);
    }

    // The CN festival specifies recommended dungeons and level 17, but
    // no dedicated server drop rate. Draw separately at the map's own
    // stackable rate. Do not replace an ordinary drop or any other event.
    internal static bool JewelPouchRoll(int level,int kind,int difficulty,int members)
    {
        level=Math.Clamp(level,1,Story.Value.Gold.Length);
        var rates=Story.Value.Rates.FirstOrDefault(r=>level>=r[0] && level<=r[1]);
        return rates!=null && RollStoryCategory(rates,kind,difficulty,members,1,Random.Shared);
    }

    public static List<(long Item,long Count)> StoryLoot(int level, int kind, int difficulty, int members, Random rng,
        bool allowItems = true)
    {
        var result = new List<(long,long)>();
        var rules = Story.Value;
        level = Math.Clamp(level, 1, rules.Gold.Length);
        var rates = rules.Rates.First(r => level >= r[0] && level <= r[1]);
        var range = rules.Ranges[level - 1];
        int min = Math.Max(1,level - range[1]), end = level + range[2];
        bool Roll(int category) => RollStoryCategory(rates,kind,difficulty,members,category,rng);
        int RarityRoll()
        {
            int value = rng.Next(1,1000001);
            return Array.FindIndex(rules.Rarity, limit => value <= limit);
        }
        if (Roll(0))
        {
            var gold = rules.Gold[level - 1];
            result.Add((0, Math.Max(1, gold[1] * (100 + rng.Next(-gold[2], gold[2]+1)) / 100)));
        }
        if (!allowItems) return result;
        if (Roll(1))
        {
            int rarity = RarityRoll();
            var pool = rules.Stacks.Where(r => r[1] >= min && r[1] < end).ToArray();
            var matches = pool.Where(r => r[2] == rarity).ToArray();
            if (matches.Length == 0) matches = pool.Where(r => r[2] == 0).ToArray();
            if (matches.Length > 0) result.Add((DrawStack(matches,rng),1));
        }
        if (Roll(2))
        {
            int rarity = RarityRoll();
            // PVF item drop ref table and (r)dungeondropinfo normal table use grade.
            // Minimum level is for wearing. Grade 85 is already eligible at monster level 82.
            var pool = rules.Gear.Where(r => r[3] == rarity && r[1] >= min && r[1] < end).ToArray();
            long weight = pool.Sum(r => (long)r[4]);
            if (weight > 0)
            {
                long draw = rng.NextInt64(weight);
                foreach (var gear in pool)
                    if ((draw -= gear[4]) < 0) { result.Add((gear[0],1)); break; }
            }
        }
        AppendStoryMaterials(result,level,rng);
        return result;
    }
}

public sealed partial class GameServer
{
    private static readonly Lazy<HashSet<uint>> StoryDungeonIds = new(() =>
        SirocoQuestChain.Layouts.Value.Select(l => l.Dungeon).ToHashSet());

    private static bool IsStoryDropRoom(GameSession s) =>
        s.SpecialRunKind == 0 && s.MiangRun == null && s.SiroccoChallenge == null
        && !Sanctuary.Handles(s.DungeonId) && !StormLane.Is(s.DungeonId) && s.DungeonId is not (100000151u or SirocoQuestChain.SecondAwakening) && !TutorialCatalog.IsTutorial(s.DungeonId)
        && (TimeRifts.OnRoute(s) || MetroRiftCN.OnRoute(s) || NativeRooms.Find(s.DungeonId) != null || StoryDungeonIds.Value.Contains(s.DungeonId) || s.SirocoChainQuest != 0 ||
            Circulation.Is(s.DungeonId) && s.ActiveDungeonRoute?.Dungeon == s.DungeonId);

    // Wire type 5 is an AI character, not a monster grade. Use the grade
    // from [ai character] in the original MAP. 6111 and 20313 each appear
    // in both roles, so code alone is insufficient. Only the 57 [normal]
    // placements need an override. The remaining 32 enemies are [boss].
    private static int StoryDropGrade(uint map, ushort actor, uint code, byte wireType) =>
        wireType != 5 ? wireType : (map, actor, code) switch
    {
        // [hellparty] 的敌方 APC 不是领主，不能回落到首领倍率。
        _ when ManualHellPillar.Phase(map,actor)!=0 => 0,
        (35904, 438, 25004) => 0,
        (35904, 439, 12002) => 0,
        (35908, 469, 25505) => 0,
        (35908, 470, 25505) => 0,
        (35908, 473, 25505) => 0,
        (35908, 474, 25505) => 0,
        (35940, 427, 25505) => 0,
        (35940, 428, 25505) => 0,
        (35943, 420, 25505) => 0,
        (35943, 421, 25505) => 0,
        (35943, 422, 25505) => 0,
        (35947, 453, 25505) => 0,
        (35947, 454, 25505) => 0,
        (35948, 458, 25505) => 0,
        (35948, 459, 25505) => 0,
        (70295, 441, 5008) => 0,
        (91298, 470, 10426) => 0,
        (92139, 481, 20607) => 0,
        (92224, 447, 10606) => 0,
        (92224, 448, 5604) => 0,
        (92224, 449, 10605) => 0,
        (92224, 450, 10604) => 0,
        (92256, 463, 10610) => 0,
        (92256, 464, 10610) => 0,
        (92256, 465, 10610) => 0,
        (92259, 466, 10610) => 0,
        (92259, 467, 10610) => 0,
        (92259, 468, 10610) => 0,
        (92334, 516, 10409) => 0,
        (92342, 519, 10409) => 0,
        (655524, 425, 1301) => 0,
        (655528, 415, 1301) => 0,
        (655562, 407, 6111) => 0,
        (655921, 402, 31112) => 0,
        (655921, 403, 31116) => 0,
        (655921, 404, 31114) => 0,
        (655922, 405, 31116) => 0,
        (655923, 406, 31112) => 0,
        (655923, 407, 31114) => 0,
        (655924, 408, 31114) => 0,
        (655925, 410, 31112) => 0,
        (655951, 403, 31111) => 0,
        (655951, 404, 31115) => 0,
        (655951, 405, 31113) => 0,
        (655954, 426, 31115) => 0,
        (655955, 428, 31111) => 0,
        (100000154, 403, 482) => 0,
        (292101552, 432, 25505) => 0,
        (292101552, 433, 25505) => 0,
        (292101552, 434, 25505) => 0,
        (292101554, 448, 25505) => 0,
        (292101554, 449, 25505) => 0,
        (292101554, 450, 25505) => 0,
        (292105271, 420, 20313) => 0,
        (292106546, 417, 25506) => 0,
        (292106546, 418, 25506) => 0,
        (292106546, 419, 25506) => 0,
        _ => 3
    };

    // Called only after the current room and duplicate death checks in op39.
    private const long JewelPouch=490025757;

    private bool EligibleJewelPouch(GameSession s) =>
        !_store.PostgresUp && CurrentPlayer(s) && s.Phase=="Dungeon" &&
        s.DungeonEnteredAt!=default && !s.SettlementPublished && s.ForestRun==null &&
        s.Selected is {Level:>=17} row && row.AccountId==s.Account &&
        ActivityRecommended(s,row,clear:false) &&
        VisibleTogether(4181) && GiftCatalog.Contains(JewelPouch);

    // 10163135 以地下城等級和疲勞為準；每場至多一顆（1.5 #181）。
    private static bool AtMaterialBoss(GameSession s) =>
        s.ActiveDungeonRoute is {} route
            ? route.Dungeon==s.DungeonId && route.Boss==s.MapId && SirocoQuestChain.CurrentRoom(route,s)!=null
            : Packets.IsBossRoom(s.MapId);

    internal void AppendGrowthDrop(GameSession s,List<(long Item,long Count)> loot)
    {
        if (loot.Count>=byte.MaxValue || s.SpecialRunKind!=0 || s.MiangRun!=null ||
            s.SiroccoChallenge!=null || !AtMaterialBoss(s) || s.Selected is not {} row ||
            row.AccountId!=s.Account || s.PartyId!=0 && !SoloGuideParty(s) ||
            StoryEntry.FreeEntry(s.DungeonId)) return;
        var door=StoryEntry.ForSelection(row,s.DungeonId);
        if (!s.MaterialRunPaid && !(GmPanelRates.FreeFatigue &&
            (EpicQuests.DungeonEntry(s.DungeonId)?.Fatigue>0 || door?.StartCost>0 ||
             TimeRifts.OnRoute(s)))) return;
        int level=Packets.ExperienceDungeonLevel(s.DungeonId);
        if (level==0) level=door?.Level ?? 0;
        if (level>=55 && row.Level>=55 && !s.CarbonDropped)
        {
            s.CarbonDropped=true;
            if (!loot.Any(x=>x.Item==10163135)) loot.Add((10163135,1));
        }
        // 任務 2112 仍只認入場寵物、格蘭之森原普通圖和未湊齊五朵花。
        if (s.SirocoChainQuest==0 && s.ActiveDungeonRoute==null && door?.Gate==2 &&
            s.DungeonId is 3 or 5 or 6 or 7 or 8 or 9 &&
           s.EntryPetSerial!=0 && PetProgress.Equipped(row)?.Serial==s.EntryPetSerial &&
           CharStore.GetAcceptedQuests(row).Contains(2112u) && PetProgress.Eligible(row,2112) &&
            CharStore.GetInventory(row).Where(i=>i.ItemId==1065).Sum(i=>i.Count)<5 &&
            !s.GroundDrops.Values.Any(x=>x.Item==1065) && !loot.Any(x=>x.Item==1065))
            loot.Add((1065,1));
    }

    private static bool BirthSeedField(uint dungeon) => dungeon is
        >=310 and <=314 or 317 or 5406 or 5407 or 9611 or 9612 or 9613 or
        291100318 or 291100331 or 291100332 or 7155 or 7322 or
        291100268 or 291100293 or 291100308 or 291100309 or 291100317 or 291100319;

    // 仍須拾取；C43 以同一地面物收據入包或寄信（1.5 #181，突襲段因無 AssaultCN 未移）。
    internal static bool RegionalMaterialMail(GameSession s,DungeonGroundDrop drop) => drop.Item switch
    {
        10163135 => s.CarbonDropped && drop.Count==1,
        10159144 => s.DungeonId==7155 && drop.Count is >=5 and <=11,
        10161610 => BirthSeedField(s.DungeonId) && drop.Count is >=1 and <=13,
        _ => false
    };

    private void AppendRegionalMaterials(GameSession s,ushort actor,byte type,
        List<(long Item,long Count)> loot,Random rng)
    {
        if (loot.Count>=byte.MaxValue || type==5 || !BirthSeedField(s.DungeonId) ||
            s.Phase!="Dungeon" || s.DungeonEnteredAt==default || s.PendingRoom!=null ||
            s.SettlementStarted || s.SettlementPublished || !CurrentPlayer(s) ||
            s.PartyId!=0 && !SoloGuideParty(s) || ManualHellPillar.Phase(s.MapId,actor)!=0) return;
        if (s.ActiveDungeonRoute is {} route &&
            (route.Dungeon!=s.DungeonId || SirocoQuestChain.CurrentRoom(route,s)==null)) return;
        // 適配值，非官方概率：普通擊殺獨立判定一顆誕生之芽。
        int seeds=rng.Next(10000)<GmPanelRates.Scale(200,GmPanelRates.World,10000) ? 1 : 0;
        if (type==3 && AtMaterialBoss(s))
        {
            if (s.DungeonId==7155 && !s.GroundDrops.Values.Any(d=>d.Item==10159144))
                loot.Add((10159144,rng.Next(5,12)));
            else if (s.DungeonId==7322)
                seeds+=rng.Next(9,13);
            else if (s.DungeonId is >=310 and <=314)
                seeds+=MetroQuestSeeds(s,actor,seeds);
        }
        if (seeds>0 && loot.Count<byte.MaxValue) loot.Add((10161610,seeds));
    }

    // 單人額外補給只補尚缺任務材料/首張門票；持有 25 顆不阻斷自然掉落。
    private static int MetroQuestSeeds(GameSession s,ushort actor,int natural)
    {
        const int seed = 10161610;
        if (s.Selected is not { Level: >= 90 } row) return 0;
        if (s.KilledByMap.TryGetValue(s.MapId,out var dead) &&
            dead.Any(id=>id!=actor && id<=ushort.MaxValue && Packets.IsRoomBossActor(s.MapId,(ushort)id))) return 0;
        var accepted = CharStore.GetAcceptedQuests(row);
        bool Pending(uint id) => accepted.Contains(id) && CharStore.QuestRemaining(row, id) > 0;
        int fee = Pending(6085) || Pending(8711) ? 20 : Pending(6084) ? 10 : Pending(2942) ? 5 : 0;
        if (fee == 0) return 0;
        long held = CharStore.GetInventory(row).Where(i => i.ItemId == seed).Sum(i => (long)i.Count)
            + natural + s.GroundDrops.Values.Where(d=>d.Map==s.MapId && !d.Picked && d.Item==seed).Sum(d=>d.Count);
        return held < 0 || held >= fee ? 0 : (int)Math.Min(5L, fee - held);
    }

    // CN100 independent_drop.etc, 64760..64762. All five rate columns agree.
    // #1065 uses the conservative one-player count shared with Ekern.
    // The boss's extra 5% ticket row is independent.
    private void AppendWeddingLoot(GameSession s, ushort actor, uint monster,
        List<(long Item,long Count)> loot, Random rng)
    {
        if (s.MapId != WeddingCN.Room || s.DungeonDifficulty != 2 || s.PartyId != 0 ||
            s.Phase != "Dungeon" || s.DungeonEnteredAt == default || s.SettlementStarted ||
            s.SettlementPublished || !CurrentPlayer(s) || !CharStore.WeddingMarried(s.Selected))
            return;

        void Roll(int item, int chance, int count = 1)
        {
            if (rng.Next(1_000_000) < chance) loot.Add((item,count));
        }

        if ((actor,monster) is (402,64760) or (403,64761))
        {
            loot.Add((10002765,1));
            Roll(10002915,200_000);
            loot.Add((WeddingCN.Ticket,1));
            Roll(10002768,50_000);
            Roll(10002766,50_000);
            Roll(10002767,50_000);
        }
        else if (actor == 404 && monster == 64762)
        {
            loot.Add((10002765,1));
            Roll(10002915,500_000); // #1065 counts 1/2/2/2/2
            loot.Add((10002901,1));
            loot.Add((WeddingCN.Ticket,2));
            Roll(WeddingCN.Ticket,50_000,2);
            Roll(10002758,30_000);
        }
    }

    private List<DungeonGroundDrop> RollStoryDrops(GameSession s, ushort actor)
    {
        var drops = new List<DungeonGroundDrop>();
        // 三張正式圖只有終末領主掉碳晶；任務圖維持原本的掉落。
        if (RiftAdmissionPolicy.IsTayberrsFormal(s.DungeonId)) return RollTayberrsGroundDrops(s, actor);
        if (s.SpecialRunKind != 0 || s.MiangRun != null || s.SiroccoChallenge != null ||
            s.Selected == null || Packets.IsExtendedFriend(s.MapId,actor)) return drops;
        var mob = RoomMonstersFor(s).FirstOrDefault(m => m.Item1 == actor);
        // kcontents3/siroco_quest/raina/raina_quest.mob: [drop restriction]
        // item gold. Combat experience and quest objectives are independent.
        if (mob.Item2 is 0 or 109011603 || mob.Item5 == 1) return drops;
        // CN100 dungeon scripts specify [disable drop item] separately
        // from [gold drop prob]. Only the five scenes below explicitly
        // set gold to zero as well. Collection objectives use another path.
        if (s.DungeonId is 291100371 or 291100373 or 291100374 or 291100420 or 291100430)
            return drops;
        bool allowItems = s.DungeonId is not (9609 or 9610 or SirocoQuestChain.SecondAwakening
            or (>= 100000157 and <= 100000161));
        var loot = IsStoryDropRoom(s)
            ? DungeonRewards.StoryLoot(mob.Item3,StoryDropGrade(s.MapId,actor,mob.Item2,mob.Item4),s.DungeonDifficulty,
                s.PartyId == 0 ? 1 : _parties.Members(s.PartyId).Count,Random.Shared,allowItems)
            : new List<(long Item,long Count)>();
        if (allowItems) if (mob.Item4!=5) DungeonRewards.AppendIndependentMaterials(loot,mob.Item2,s.DungeonDifficulty,Random.Shared);
        if (allowItems && LukeNormal.OnRoute(s) && LukeNormal.Roots(mob.Item2) is >0 and var roots &&
            s.ActiveDungeonRoute!.Rooms.Any(r=>r.Id==s.MapId))
            loot.Add((10159142,roots));
        if (allowItems && KurunCN.Crystal(s,actor)) loot.Add((10094602,1));
        // Ground loot only. Do not turn a quest item, a friend or an APC
        // with a matching number into a second source of monster cards.
        if (allowItems && s.DungeonId == WeddingCN.Dungeon)
            AppendWeddingLoot(s,actor,mob.Item2,loot,Random.Shared);
        else if (allowItems && s.DungeonId == CharStore.HopeDungeon)
            OperationHope.AppendHopeLoot(s,actor,mob.Item2,mob.Item4,loot,Random.Shared);
        else if (allowItems && Ekern.OnRoute(s) && mob.Item4!=5 &&
            (s.PartyId==0 || _parties.Members(s.PartyId).Count==1))
            Ekern.AppendIndependentSingle(s,actor,mob.Item2,mob.Item4,loot,Random.Shared);
        else if (allowItems && mob.Item4 != 5 && PalaceAndMines.Is(s.DungeonId) &&
            s.ActiveDungeonRoute is { Quest: 0 } mineRoute && mineRoute.Dungeon == s.DungeonId &&
            mineRoute.Rooms.Any(room => room.Id == s.MapId))
        {
            // These 14 routes use a dedicated layout, not a quest ID.
            DungeonRewards.AppendMonsterItems(loot,s.MapId,mob.Item2,s.DungeonDifficulty,Random.Shared);
            bool mineBoss = mineRoute.Boss == s.MapId && mob.Item4 == 3;
            if (mineBoss || mob.Item4 == 0)
                DungeonRewards.AppendMineFieldItems(loot,s.DungeonId,s.MapId,mob.Item2,s.DungeonDifficulty,mineBoss,Random.Shared);
            if (mineBoss)
                DungeonRewards.AppendMineBossItems(loot,s.DungeonId,s.MapId,mob.Item2,s.DungeonDifficulty,Random.Shared);
        }
        else if (allowItems && IsStoryDropRoom(s))
        {
            if (mob.Item4 != 5)
            {
                DungeonRewards.AppendMonsterItems(loot,s.MapId,mob.Item2,s.DungeonDifficulty,Random.Shared);
                AppendTimeRiftCard(loot,s,actor,mob.Item2,Random.Shared);
                DungeonRewards.AppendStoryFragments(loot,s.MapId,mob.Item2,s.DungeonDifficulty,Random.Shared);
                DungeonRewards.AppendStoryStones(loot,s.DungeonId,s.SirocoChainQuest,s.MapId,
                    actor,mob.Item2,s.DungeonDifficulty,Random.Shared);
            }
            else if (s.HellPillar is { Difficulty: 2 } gate && gate.InRoom(s,s.MapId) &&
                     ManualHellPillar.Phase(s.MapId,actor)!=0)
                DungeonRewards.AppendHellApcItem(loot,mob.Item2,s.DungeonDifficulty);
            else if (s.DungeonId is 89 or 7150)
                DungeonRewards.AppendApcItems(loot,s.MapId,mob.Item2,s.DungeonDifficulty,Random.Shared);
            DungeonRewards.AppendStoryBooks(loot,s.MapId,mob.Item2,mob.Item4 == 5,Random.Shared);
        }
        if (allowItems && mob.Item4!=5)
        {
            AppendHellVisitLoot(s,actor,mob.Item2,loot,Random.Shared);
            AppendRegionalSubstituteLoot(s,actor,mob.Item2,mob.Item4,loot,Random.Shared);
            AppendRegionalMaterials(s,actor,mob.Item4,loot,Random.Shared);
        }
        if (allowItems && Packets.RoomBossPlacement(s.MapId,actor,mob.Item2,mob.Item4) &&
            loot.Count<byte.MaxValue)
            AppendGrowthDrop(s,loot);
        if (allowItems && loot.Count<byte.MaxValue && mob.Item4!=5 &&
            mob.Item2 is not (KnightMonster03 or 56718) &&
            EligibleJewelPouch(s) &&
            DungeonRewards.JewelPouchRoll(mob.Item3,StoryDropGrade(s.MapId,actor,mob.Item2,mob.Item4),
                s.DungeonDifficulty,s.PartyId==0 ? 1 : _parties.Members(s.PartyId).Count))
            loot.Add((JewelPouch,1));

        foreach (var (item,count) in loot)
        {
            ushort scene = checked((ushort)(2000 + s.GroundDrops.Count));
            uint key = 200000u + scene;
            var drop = new DungeonGroundDrop(key,scene,ImperialLoot(s,item,count),count,s.MapId);
            s.GroundDrops.Add(key,drop);
            drops.Add(drop);
        }
        if (drops.Count != 0)
            _log.Write($"DIAG story-ground38 dungeon={s.DungeonId} map={s.MapId} actor={actor} monster={mob.Item2} drops={string.Join(",",drops.Select(d=>$"{d.Key}:{d.Item}x{d.Count}"))}");
        return drops;
    }
}
