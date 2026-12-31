using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // CN100 原生 [special passive object item] 材料表（對照 110cn PR117 邏輯移植）：
    // DGN 表 index0 綁定地圖 [special passive object] 的無條件 [item] 宣告。
    // 下表為 1.1 已按 100 PVF 實際放置整理的 (副本,地圖,物件碼)->數量；
    // 只看該房間實際放置的物件。70/311 等其餘原生表副本因放置序號/數量
    // 需 PVF 萃取（伺服器 PVF 封裝金鑰與 110cn 附帶不匹配）尚未納入。
    // 發放沿用 100 版既有直接入包+收據核銷（非 PR117 的 N29 extra 地面掉落，
    // 因 extra item 需物件在地圖中的序號，無 PVF 數據不可猜）；組隊時 C39
    // 已由 RouteOrdinaryPartyAsync 扇出到每位隊員，各自計數/抽取/收據。
    private static int PowerObjectCount(uint dungeon, uint map, uint code) => (dungeon, map, code) switch
    {
        (101, 42106, 11230) => 4,
        (101, 42106, 11231) => 1,
        (102, 42153 or 42165, 16111) => 4,
        (102, 42153 or 42157, 16112) => 3,
        (102, 42154, 16111) => 1,
        (102, 42157, 16111) => 3,
        (102, 42165, 16112) => 5,
        (103, 42053, 15102) => 4,
        (103, 42054 or 42055 or 42057, 15102) => 3,
        (103, 42054, 15103) => 2,
        (103, 42055, 15103) => 4,
        (103, 42056, 15102) => 2,
        (103, 42056 or 42057, 15103) => 1,
        (104, 42002, 10673) => 2,
        (104, 42003 or 42004, 10673) => 4,
        (104, 42004, 10674) => 5,
        (104, 42005 or 42008, 10674) => 2,
        (104, 42006, 10673) => 6,
        (104, 42006 or 42007, 10674) => 4,
        (104, 42007, 10673) => 5,
        (104, 42008 or 42009, 10673) => 3,
        (190, 58485 or 58488 or 58492 or 58493 or 58494 or 58495, 68001) => 2,
        (190, 58490, 68001) => 3,
        (191, 58498 or 58500 or 58503 or 58504 or 58507, 68002) => 2,
        (191, 58501 or 58502 or 58505 or 58508, 68002) => 1,
        (192, 38160 or 38165 or 38166 or 38168, 68003) => 2,
        (192, 38162 or 38163 or 38164 or 38169, 68003) => 1,
        (193, 58525 or 58527 or 58531 or 58532 or 58534, 68004) => 1,
        (193, 58528 or 58530 or 58533, 68004) => 2,
        (194, 38200 or 58512 or 58515 or 58521 or 58522, 68005) => 2,
        (194, 58516, 68005) => 1,
        (195, 58535 or 58538 or 58540 or 58541 or 58542 or 58544 or 58545 or 58547, 68006) => 1,
        (195, 58539 or 58543, 68006) => 2,
        _ => 0
    };

    // [special passive object item] 0 -1 1，原版每萬份權重。未命中也消耗物件。
    internal static (int Item, int Weight) PowerObjectReward(uint dungeon) =>
        dungeon <= 104 ? (3341, 1500) : (10099829, 2600);

    // Consume one placement for a report. Returns the 1-based ordinal of
    // the consumed placement, or 0 when the report is a replay (same
    // stamp) or every placement in the room is already consumed.
    internal static int ConsumePowerObject(
        Dictionary<(uint Map, uint Code), int> used,
        HashSet<(uint Map, uint Code, ushort Stamp)> stamps,
        uint map, uint code, ushort stamp, int total)
    {
        if (total <= 0 || !stamps.Add((map, code, stamp))) return 0;
        var key = (map, code);
        int count = used.GetValueOrDefault(key);
        if (count >= total) return 0;
        used[key] = count + 1;
        return count + 1;
    }


    private async Task<bool> HandlePowerObjectAsync(Stream stream, GameSession s, uint code, byte[] body)
    {
        if (!QuestObjects.IsObjectReport(body)) return false;
        if (SceneMaterials.Rooms.TryGetValue((s.DungeonId,s.MapId,code),out var rule))
            return await HandleSceneMaterialObjectAsync(stream,s,code,body,rule);
        int total = PowerObjectCount(s.DungeonId, s.MapId, code);
        if (total == 0) return await HandleRegionalObjectAsync(stream,s,code);
        if (s.Phase != "Dungeon" || s.DungeonEnteredAt == default || s.PlayerDead ||
            s.SpecialRunKind != 0 || s.SirocoChainQuest != 0 ||
            s.SettlementStarted || s.SettlementPublished || !CurrentPlayer(s) ||
            s.Selected is not {} before) return true;

        // 同類物件共用報告編號。沿用本次入場計數，回房不還次數；
        // 同一報告 stamp 重放不重複消耗/抽取（重連/重送防重複）。
        ushort stamp = body.Length >= 41 ? BitConverter.ToUInt16(body, 39) : (ushort)0;
        int used = ConsumePowerObject(s.DestroyedQuestObjects, s.PowerObjectStamps,
            s.MapId, code, stamp, total);
        if (used == 0) return true;

        var (item, weight) = PowerObjectReward(s.DungeonId);
        if (Random.Shared.Next(10000) >= weight) return true;

        // 物件編號可超過 16 位，不能冒充怪物發 N38。按現有場景物件方式入包並通知。
        // 收據綁入場時間+地圖+物件+序號，C43/重連重送都不能重複領取。
        string receipt = $"power:{s.DungeonEnteredAt.UtcTicks}:{s.MapId}:{code}:{used}";
        var saved = _store.GrantDungeonLoot(before, receipt, [(item, 1)]);
        if (saved == null)
        {
            await ActivityFeedbackAsync(stream, s, "材料未能放入，請檢查材料欄剩餘空間。");
            return true;
        }
        ApplyTicketRow(s, saved);
        await SendQuestInventoryChangesAsync(stream, s, before, saved);
        _log.Write($"DIAG power-object dungeon={s.DungeonId} map={s.MapId} code={code} used={used}/{total} item={item} party={s.PartyId}");
        return true;
    }

    private async Task<bool> HandleSceneMaterialObjectAsync(Stream stream,GameSession s,uint code,
        byte[] body,SceneMaterials.Rule rule)
    {
        if (s.Phase!="Dungeon" || s.DungeonEnteredAt==default || s.PlayerDead || s.PendingRoom!=null ||
            s.SpecialRunKind!=0 || !CurrentPlayer(s) || s.Selected is not {} before ||
            s.PartyId!=0 && !SoloGuideParty(s) ||
            s.ActiveDungeonRoute is {} route &&
            (route.Dungeon!=s.DungeonId || SirocoQuestChain.CurrentRoom(route,s)==null))
            return false;
        bool handled = QuestObjects.Find(s.DungeonId,s.MapId,code)==null;
        var key=(s.MapId,code);
        int used=s.HarvestedObjects.GetValueOrDefault(key);
        bool pending=used<0;
        if (pending) used=~used;
        if (used>=rule.Quantities.Length) return handled;
        byte[] report=new byte[sizeof(long)+body.Length];
        BitConverter.TryWriteBytes(report,s.DungeonEnteredAt.UtcTicks);
        body.CopyTo(report,sizeof(long));
        if (GoodsReplay(s,before.Id,39,report)) return handled;
        int quantity=rule.Quantities[used];
        if (!pending && Random.Shared.Next(10000)>=rule.Rate)
        {
            GoodsReplay(s,before.Id,39,report,true);
            s.HarvestedObjects[key]=used+1;
            return handled;
        }
        s.HarvestedObjects[key]=~used;
        string receipt=$"power:{s.DungeonEnteredAt.UtcTicks}:{s.MapId}:{code}:{used+1}";
        var saved=_store.SaveSceneMaterial(before,receipt,rule.Item,quantity,out bool mailed);
        if (saved==null)
        {
            await ActivityFeedbackAsync(stream,s,"場景材料暫未保存，請重試。");
            return handled;
        }
        GoodsReplay(s,before.Id,39,report,true);
        s.HarvestedObjects[key]=used+1;
        if (ReferenceEquals(saved,before)) return handled;
        ApplyTicketRow(s,saved);
        if (mailed)
        {
            await FlushAdventureQueueAsync(s,CharStore.WeeklyMailQueue);
            await ActivityFeedbackAsync(stream,s,"材料欄無法放入，已轉交郵件系統，請留意收件箱。");
        }
        else await SendQuestInventoryChangesAsync(stream,s,before,saved);
        _log.Write($"DIAG scene-object dungeon={s.DungeonId} map={s.MapId} code={code} used={used+1}/{rule.Quantities.Length} item={rule.Item} count={quantity} mail={mailed}");
        return handled;
    }

    internal static string PowerObjectSelfTest()
    {
        int failed = 0;
        void Check(string name, bool ok) { if (!ok) failed++; }
        // 已整理放置表：發電站/格藍迪 101-104、190-195 有表，其餘無表不發。
        Check("grandine", PowerObjectCount(104, 42006, 10673) == 6);
        Check("power101", PowerObjectCount(101, 42106, 11230) == 4);
        Check("harlem190", PowerObjectCount(190, 58490, 68001) == 3);
        Check("unknown-dungeon", PowerObjectCount(70, 42106, 11230) == 0);
        Check("unknown-map", PowerObjectCount(104, 99999, 10673) == 0);
        Check("reward-104", PowerObjectReward(104) == (3341, 1500));
        Check("reward-190", PowerObjectReward(190) == (10099829, 2600));
        // 消耗/防重：同 stamp 重放不消耗，超量不消耗，不同 stamp 依序消耗。
        var used = new Dictionary<(uint, uint), int>();
        var stamps = new HashSet<(uint, uint, ushort)>();
        Check("consume1", ConsumePowerObject(used, stamps, 42006, 10673, 7, 2) == 1);
        Check("replay", ConsumePowerObject(used, stamps, 42006, 10673, 7, 2) == 0);
        Check("consume2", ConsumePowerObject(used, stamps, 42006, 10673, 8, 2) == 2);
        Check("exhausted", ConsumePowerObject(used, stamps, 42006, 10673, 9, 2) == 0);
        Check("other-map", ConsumePowerObject(used, stamps, 42007, 10673, 7, 2) == 1);
        return $"power-object-selftest {(failed == 0 ? "PASS" : "FAIL")} failed={failed}";
    }
}
