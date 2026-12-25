using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// 便利優化：刷圖掉落自動入包（用戶 2026-12-25）。
// 裝備不限品級、金錢、材料紫品級（稀有 2）以上，掉落即由服務端代拾；
// 史詩以上不經客戶端手動拾取，自然不彈確認框。
// 實作點：N38 地面掉落包發出後，解析其中地面物件，逐件複用既有
// HandleDungeonPickupAsync（與一鍵拾取快捷同一路徑，含各特殊掉落的
// 專屬校驗與入帳回執），背包滿則物品留地面並提示一次。
// 只拾本 session 自己登記的 GroundDrops（組隊各人各一份掉落表），
// 不搶隊友的；回城自動賣白裝/分解藍裝在進城時處理，與此不衝突。
public sealed partial class GameServer
{
    // 品級來源（服務端無完整 stackable 品級表，逐源合併，取已知最高）：
    // 裝備表、拍賣池 PVF 品級、禮盒定義 [rarity]、劇情掉落 stack 表。
    internal static int KnownItemRarity(long item)
    {
        int rarity = EquipmentMetadata.Rarity(item);
        rarity = Math.Max(rarity, PoolRarity(item)); // AuctionHouse.cs 池子品級
        rarity = Math.Max(rarity, GiftCatalog.StackableRarity(item));
        rarity = Math.Max(rarity, DungeonRewards.StackRarity(item));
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
        // 裝備不限品級：可穿戴位、裝備欄、符文/護石、寵物欄、辟邪玉/司南。
        if (EquipmentMetadata.WornSlot(item) >= 0 || QuestRewards.IsEquipment(item) ||
            CharStore.CategoryRange(item).Start == 9 ||
            CharStore.IsRune(item) || CharStore.IsTalisman(item) ||
            CharStore.IsPetTabItem(item) ||
            JadeInventory.IsJade(item) || JadeInventory.IsCompass(item))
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
        s.AutoPickupBusy = true;
        try
        {
            // 等掉落物件在客戶端落地再發移除/入包，避免同幀生成又移除留殘影。
            await Task.Delay(350);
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
        Check("gold", AutoPickupEligible(0));
        Check("white-gear", AutoPickupEligible(10018));   // rarity 0 可穿戴
        Check("blue-gear", AutoPickupEligible(10019));    // rarity 1
        Check("purple-gear", AutoPickupEligible(10020));  // rarity 2
        Check("epic-gear", AutoPickupEligible(10114));    // rarity 4 史詩不彈確認代拾
        Check("mythic-gear", AutoPickupEligible(100050897)); // rarity 7
        Check("guidance-stone-material", AutoPickupEligible(10312874)); // 材料欄 品級3
        Check("plain-material-stays", !AutoPickupEligible(3028)); // 白/藍材料留地面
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
