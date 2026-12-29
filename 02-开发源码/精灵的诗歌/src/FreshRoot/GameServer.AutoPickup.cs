using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// 便利優化：刷圖掉落自動入包（用戶 2026-12-25）。
// 裝備粉品級（神器 3）以下、金錢、材料紫品級（稀有 2）以上代拾；
// 史詩（4）/傳說（6）/神話（7）裝備留地面手動拾（用戶同日改）：
// 地面行只帶物品 ID，客戶端依 PVF 品級原生觸發史詩閃光（光柱），
// 服務端無閃光包可送；此前 0.35 秒代拾移除，閃光來不及播。
// 留地面後閃光原生播放，手動拾取走原生流程（史詩確認框照原生）。
// 實作點：N38 地面掉落包發出後，解析其中地面物件，逐件複用既有
// HandleDungeonPickupAsync（與一鍵拾取快捷同一路徑，含各特殊掉落的
// 專屬校驗與入帳回執），背包滿則物品留地面並提示一次。
// 只拾本 session 自己登記的 GroundDrops（組隊各人各一份掉落表），
// 不搶隊友的；回城自動賣白裝/分解藍裝在進城時處理，與此不衝突。
public sealed partial class GameServer
{
    // 經典材料品級表：不可交易材料不在拍賣池、非禮盒定義、也不在劇情
    // stack 表，四源全查不到（2026-12-25 實證：3052 赫仑皇帝的印章、
    // 3332 无尽的永恒紫材料留地面，裝備/金錢正常代拾）。整類補齊
    // IsDropMaterial（世界/獨立掉落材料）+ 生產材料 + 元素/魔石系，
    // 白/藍明列 0/1 留地面，紫以上 2+ 代拾，不再靠品級不明猜。
    internal static int MaterialRarity(long item) => item switch
    {
        // 世界/獨立掉落白材料：碎布片/破旧的皮革/生锈的铁片/风化的碎骨/
        // 最下级硬化剂/最下级砥石。
        3030 or 3028 or 3027 or 3142 or 3151 or 3156 => 0,
        // 寶石：紫玛瑙/黑曜石白，血滴石/海蓝宝石藍，金刚石紫。
        3019 or 3020 => 0,
        3021 or 3022 => 1,
        3023 => 2,
        // 印章系全紫：克尔顿/斯卡迪女王/赫仑皇帝/撒勒/魔法师琳恩/波罗丁。
        3050 or 3051 or 3052 or 3053 or 3176 or 3186 => 2,
        // 世界掉落紫材料：灵魂晶石/灾难的征兆/英雄的宿命/无尽的永恒。
        3187 or 3221 or 3303 or 3332 => 2,
        // 魔石/碎片/票據：混沌魔石碎片/虚空魔石碎片/强烈的气息/魔刹石/
        // 混沌魔石/虚空魔石/光辉魔石/光辉魔石碎片/深渊派对邀请函紫，
        // 深渊派对挑战书粉。
        3229 or 3300 or 3326 or 3341 or 3228 or 3299 or 3240 or 3241 or 3330 => 2,
        3331 => 3,
        3309 or 3324 => 2, // 卡勒特指令书/卡勒特勋章
        // 元素結晶：下级藍、上级粉；加工石（火焰/冰晶/闪光/暗影/透明）紫。
        3166 => 1,
        3167 => 3,
        3168 or 3169 or 3172 or 3173 or 3174 => 2,
        3170 => 2, // 无重力碎片
        3171 => 1, // 炉岩炭
        // 異次元系：矛盾的结晶体/浓缩的纯洁之骸粉，强烈之痕迹/华丽的曲玉紫，
        // 普通的曲玉藍。
        3242 or 3244 => 3,
        3243 or 3323 => 2,
        3329 => 1,
        // 生產材料五階（布片/皮革/碎骨/铁片/硬化剂/砥石）：最高階紫，
        // 次高藍，其餘白/藍留地面。
        3137 or 3141 or 3146 or 3150 or 3155 or 3160 => 2,
        3136 or 3140 or 3145 or 3149 or 3154 or 3159 => 1,
        3134 or 3135 or 3138 or 3139 or 3143 or 3144 or 3147 or 3148 or
        3152 or 3153 or 3157 or 3158 => 0,
        _ => -1
    };

    // 品級來源（服務端無完整 stackable 品級表，逐源合併，取已知最高）：
    // 裝備表、拍賣池 PVF 品級、禮盒定義 [rarity]、劇情掉落 stack 表、
    // 經典材料品級表（上）。
    internal static int KnownItemRarity(long item)
    {
        int rarity = EquipmentMetadata.Rarity(item);
        rarity = Math.Max(rarity, PoolRarity(item)); // AuctionHouse.cs 池子品級
        rarity = Math.Max(rarity, GiftCatalog.StackableRarity(item));
        rarity = Math.Max(rarity, DungeonRewards.StackRarity(item));
        rarity = Math.Max(rarity, MaterialRarity(item));
        return rarity;
    }

    internal static bool AutoPickupEligible(long item)
    {
        if (item == 0) return true; // 金錢
        if (item < 0) return false;
        // 虛擬機制石（紅玉石頭走過觸發限時 buff）與騎士碎片（活動專屬
        // 校驗）不代拾，維持原玩法。
        if (item is RubyFloor03.NormalStone or RubyFloor03.BrightStone or KnightFragment03)
            return false;
        if (QuestCollectionDrops.IsQuestItem(item)) return false;
        // 裝備粉品級以下代拾：可穿戴位、裝備欄、符文/護石、寵物欄、
        // 辟邪玉/司南。史詩 4/勇者 5/傳說 6/神話 7 留地面閃光手動拾；
        // 品級不明（-1）維持代拾，避免漏拾普通裝備。
        if (EquipmentMetadata.WornSlot(item) >= 0 || QuestRewards.IsEquipment(item) ||
            CharStore.CategoryRange(item).Start == 9 ||
            CharStore.IsRune(item) || CharStore.IsTalisman(item) ||
            CharStore.IsPetTabItem(item) ||
            JadeInventory.IsJade(item) || JadeInventory.IsCompass(item))
            return KnownItemRarity(item) < 4;
        // 怪物卡片（專家欄）全為紫品級以上，同樣不在拍賣池/禮盒定義，
        // 品級查不到會留地面，整類代拾（含魂卡 3779-3792）。
        if (EnchantCards.Items.ContainsKey(item) || item is >= 3779 and <= 3792)
            return true;
        // 材料類（材料欄/專家欄）紫品級以上；品級不明或白/藍留地面手動拾。
        int start = CharStore.CategoryRange(item).Start;
        return start is 121 or 233 && KnownItemRarity(item) >= 2;
    }

    // N38 地面行佈局：actor u16、count u16、每行 key u32 + 153B 物件行
    // + FFFF u16 + owner u16。只回 (key,item)，呼叫端再與 GroundDrops 核對，
    // 其他佈局的 N38（清圖/終端演出）解析不出吻合行即無動作。
    internal static List<(uint Key, long Item)> ParseGround38(byte[] body)
    {
        var rows = new List<(uint, long)>();
        if (body.Length < 4) return rows;
        int count = BitConverter.ToUInt16(body, 2);
        const int stride = 4 + 153 + 4;
        if (count == 0 || body.Length < 4 + count * stride) return rows;
        for (int i = 0; i < count; i++)
        {
            int at = 4 + i * stride;
            uint key = BitConverter.ToUInt32(body, at);
            long item = BitConverter.ToUInt32(body, at + 4 + 2);
            rows.Add((key, item));
        }
        return rows;
    }

    private async Task AutoPickupGroundAsync(Stream stream, GameSession s, byte[] body)
    {
        if (s.AutoPickupBusy || s.Phase != "Dungeon" || s.Selected == null ||
            s.Account != s.Selected.AccountId || s.Stream != stream || !CurrentPlayer(s))
            return;
        var targets = ParseGround38(body)
            .Where(r => s.GroundDrops.TryGetValue(r.Key, out var d) && !d.Picked &&
                        d.Item == r.Item && d.Map == s.MapId && AutoPickupEligible(d.Item))
            .Select(r => r.Key).Distinct().ToArray();
        if (targets.Length == 0) return;
        // 等掉落物件在客戶端落地再發移除/入包，避免同幀生成又移除留殘影。
        // 只登記到期時間：在此等待會佔住全服共用的 _testCommandGate，
        // 連殺時每隻怪都讓所有玩家的封包多排隊 350ms。
        long due = Environment.TickCount64 + AutoPickupDelayMs;
        bool start;
        lock (s.AutoPickupQueue)
        {
            foreach (uint key in targets) s.AutoPickupQueue.TryAdd(key, due);
            start = !s.AutoPickupWorker;
            s.AutoPickupWorker = true;
            _autoPickupPending[s] = 0;
        }
        if (!start) return;
        // 不繼承命令上下文，背景撿取必須自行取得 _testCommandGate。
        using (System.Threading.ExecutionContext.SuppressFlow())
            _ = Task.Run(() => AutoPickupWorkerAsync(s));
    }

    private const int AutoPickupDelayMs = 350;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<GameSession, byte> _autoPickupPending = new();

    // 這些請求不換房、不結算、不離場，不必提前撿取。
    internal static bool AutoPickupMayWait(ushort op) =>
        op is 33 or 35 or 37 or 38 or 39 or 409 or 585 or 623 or 1270 or 1426 or 1715 or 1959;

    internal static uint[] TakeAutoPickup(Dictionary<uint, long> queue, long now)
    {
        lock (queue)
        {
            var keys = queue.Where(p => p.Value <= now).Select(p => p.Key).ToArray();
            foreach (uint key in keys) queue.Remove(key);
            return keys;
        }
    }

    private async Task AutoPickupWorkerAsync(GameSession s)
    {
        while (true)
        {
            long wait;
            lock (s.AutoPickupQueue)
            {
                if (s.AutoPickupQueue.Count == 0)
                {
                    s.AutoPickupWorker = false;
                    _autoPickupPending.TryRemove(s, out _);
                    return;
                }
                wait = s.AutoPickupQueue.Values.Min() - Environment.TickCount64;
            }
            if (wait > 0) await Task.Delay((int)wait);
            await _testCommandGate.WaitAsync();
            _testCommandContext.Value = true;
            try { await PickQueuedAsync(s, TakeAutoPickup(s.AutoPickupQueue, Environment.TickCount64)); }
            catch (Exception ex) { _log.Write($"DIAG auto-pickup-failed char={s.Selected?.Id} {ex.GetType().Name}: {ex.Message}"); }
            finally { _testCommandContext.Value = false; _testCommandGate.Release(); }
        }
    }

    // 呼叫端已持有 _testCommandGate。換房等請求前先撿完，隊友的掉落一併處理。
    private async Task FlushAutoPickupAsync(GameSession s, ushort op)
    {
        if (_autoPickupPending.IsEmpty || AutoPickupMayWait(op)) return;
        foreach (var member in _autoPickupPending.Keys)
            if (member == s || s.PartyId != 0 && member.PartyId == s.PartyId)
                await PickQueuedAsync(member, TakeAutoPickup(member.AutoPickupQueue, long.MaxValue));
    }

    private async Task PickQueuedAsync(GameSession s, uint[] targets)
    {
        if (targets.Length == 0 || s.Stream is not { } stream) return;
        s.AutoPickupBusy = true;
        try
        {
            foreach (uint key in targets)
            {
                if (s.Phase != "Dungeon" || s.Stream != stream || s.Selected == null ||
                    !CurrentPlayer(s) ||
                    !s.GroundDrops.TryGetValue(key, out var drop) || drop.Picked ||
                    drop.Map != s.MapId)
                    continue;
                await HandleDungeonPickupAsync(stream, s, BitConverter.GetBytes(key));
                if (s.GroundDrops.TryGetValue(key, out var after) && !after.Picked)
                {
                    // 背包滿（或專屬欄滿）：留地面，只提示一次；專屬掉落
                    // handler 已自帶提示的不重複。
                    string promptKey = $"{s.DungeonEnteredAt.UtcTicks}:{key}";
                    if (s.AutoPickupPrompted.Add(promptKey) &&
                        !JadeInventory.IsJade(drop.Item) && !JadeInventory.IsCompass(drop.Item) &&
                        drop.Item != GoldenDust.Sand && drop.Item != JarPiece03 &&
                        s.SanctuaryRun == null && s.MiangRun == null)
                        await ActivityFeedbackAsync(stream, s,
                            "自動拾取：背包已滿，物品留在地面，騰出空位後手動拾取。");
                    _log.Write($"DIAG auto-pickup-left char={s.Selected?.Id} key={key} item={drop.Item} map={drop.Map}");
                }
                else
                    _log.Write($"DIAG auto-pickup char={s.Selected?.Id} key={key} item={drop.Item} count={drop.Count}");
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _log.Write($"DIAG auto-pickup-abort char={s.Selected?.Id} {ex.GetType().Name}");
        }
        finally { s.AutoPickupBusy = false; }
    }

    internal static string AutoPickupSelfTest()
    {
        var checks = new List<(string Name, bool Ok)>();
        void Check(string name, bool ok) => checks.Add((name, ok));
        var queue = new Dictionary<uint, long> { [1] = 100, [2] = 200, [3] = 300 };
        Check("queue-due", TakeAutoPickup(queue, 200).Order().SequenceEqual(new uint[] { 1, 2 }) && queue.Count == 1);
        Check("queue-flush", TakeAutoPickup(queue, long.MaxValue).SequenceEqual(new uint[] { 3 }) && queue.Count == 0);
        Check("kill-waits", AutoPickupMayWait(39));
        Check("room-change-flushes", new ushort[] { 16, 29, 36, 45, 72, 132 }.All(op => !AutoPickupMayWait(op)));
        Check("gold", AutoPickupEligible(0));
        Check("white-gear", AutoPickupEligible(10018));   // rarity 0 可穿戴
        Check("blue-gear", AutoPickupEligible(10019));    // rarity 1
        Check("purple-gear", AutoPickupEligible(10020));  // rarity 2
        Check("pink-gear", AutoPickupEligible(10021));    // rarity 3 神器仍代拾
        Check("epic-gear-stays", !AutoPickupEligible(10114)); // rarity 4 史詩留地面閃光
        Check("mythic-gear-stays", !AutoPickupEligible(100050897)); // rarity 7 神話留地面
        Check("guidance-stone-material", AutoPickupEligible(10312874)); // 材料欄 品級3
        Check("plain-material-stays", !AutoPickupEligible(3028)); // 白/藍材料留地面
        // 經典紫材料（2026-12-25 截圖留地面實證 3052/3332，同類整批）：
        Check("seal-helm", AutoPickupEligible(3052));       // 赫仑皇帝的印章
        Check("endless-eternity", AutoPickupEligible(3332)); // 无尽的永恒
        Check("seals-all", new long[] { 3050, 3051, 3053, 3176 }
            .All(AutoPickupEligible));
        Check("world-purple-materials", new long[] { 3187, 3221, 3303, 3023 }
            .All(AutoPickupEligible)); // 灵魂晶石/灾难的征兆/英雄的宿命/金刚石
        Check("world-white-materials-stay", new long[]
            { 3030, 3027, 3142, 3151, 3156, 3019, 3020, 3021, 3022 }
            .All(i => !AutoPickupEligible(i)));
        // IsDropMaterial 整類品級都有表，不再有查不到留地面的紫材料。
        Check("drop-materials-all-graded", new long[]
            { 3028, 3142, 3151, 3156, 3019, 3020, 3021, 3022, 3027, 3030,
              3176, 3051, 3052, 3053, 3187, 3221, 3303, 3332,
              3309, 3324, 3326, 3229, 3300, 3330, 3331, 3341, 10159142 }
            .All(i => KnownItemRarity(i) >= 0));
        Check("monster-card", AutoPickupEligible(3600)); // 光之城主赛格哈特卡片
        Check("soul-card", AutoPickupEligible(3779));    // 魂卡
        Check("ruby-stone-stays", !AutoPickupEligible(RubyFloor03.NormalStone));
        Check("knight-fragment-stays", !AutoPickupEligible(KnightFragment03));
        Check("negative", !AutoPickupEligible(-1));
        // N38 解析：GroundDeath 產包後逐行還原 key/item，空包與短包無行。
        var drops = new[]
        {
            new DungeonGroundDrop(200001, 1, 0, 500, 42),
            new DungeonGroundDrop(200002, 2, 10114, 1, 42),
        };
        var parsed = ParseGround38(Packets.GroundDeath(7, 0, drops));
        Check("parse38", parsed.Count == 2 && parsed[0] == (200001u, 0L) &&
              parsed[1] == (200002u, 10114L));
        Check("parse38-empty", ParseGround38(Packets.GroundDeath(7, 0, [])).Count == 0);
        Check("parse38-short", ParseGround38(new byte[] { 1, 0, 0, 0, 0, 0, 255, 0, 0 }).Count == 0);
        int failed = checks.Count(c => !c.Ok);
        return $"auto-pickup-selftest {(failed == 0 ? "PASS" : "FAIL")} " +
               string.Join(" ", checks.Select(c => $"{c.Name}={(c.Ok ? 1 : 0)}"));
    }
}
