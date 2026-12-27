using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private bool CanEnterAcceleration(GameSession s, LevelAcceleration.Route route) =>
        CurrentPlayer(s) && s.Phase == "Town" && s.SpecialRunKind == 0 && s.PartyId == 0 &&
        s.GrowthRun == null && s.MiangRun == null && s.AccelerationRun == null &&
        route.Levels.Contains(s.Selected.Level) && BladeSongOpen() &&
        _store.GetBladeSong(s.Account, s.Selected.Id).HasAcceleration(s.Selected.Id) &&
        !WrongAccelerationGate(s, route);

    // 仅拒绝普通频道两个已知成长选图门之间的错选。保留旅馆直达、无选图门的场景和其他频道。
    private bool WrongAccelerationGate(GameSession s, LevelAcceleration.Route route)
    {
        if (LoginChannelType(s) != 22 || StoryEntry.At(s.Town, s.Area) is not { } gate) return false;
        int target = AccelerationGate(route.Dungeon);
        // SkyCastle 与 AbyssalSkyTower 都挂 9503、9504。按门号比较，不限制共用门的区域。
        uint current = gate.Id == 3 ? 185u : gate.Id;
        return target >= 0 && current != target &&
            LevelAcceleration.Routes.Any(r => AccelerationGate(r.Dungeon) == current);
    }

    private bool AccelerationRoomActive(GameSession s) =>
        s.AccelerationRun is { } run && CurrentPlayer(s) && s.Selected.Id == run.Character &&
        s.Phase == "Dungeon" && s.DungeonId == run.Route.Dungeon &&
        s.Room >= 0 && s.Room < run.Route.Rooms.Length && run.Route.Rooms[s.Room].Map == s.MapId;

    private (uint MapId, int Index) AccelerationRoomTarget(GameSession s, byte x, byte y)
    {
        if (!AccelerationRoomActive(s) || s.PlayerDead || s.SettlementStarted || !RoomClearedFor(s))
            return (0, -1);
        var rooms = s.AccelerationRun.Route.Rooms;
        int next = Array.FindIndex(rooms, r => r.X == x && r.Y == y);
        if (next < 0 || !LevelAcceleration.Connected(rooms[s.Room], rooms[next])) return (0, -1);
        return (rooms[next].Map, next);
    }

    private bool AccelerationBossDefeated(GameSession s) =>
        AccelerationRoomActive(s) && s.MapId == s.AccelerationRun.Route.Boss && RoomClearedFor(s);

    // 1 是真零，6 是仅回城，9 由原生选图界面决定下一步。可继续同一选图门的
    // 下一张成长图，但跨区、结束活动、满级或不足一次实际扣费时不提供重试。
    private byte AccelerationOptions(GameSession s,LevelAcceleration.Route previous)
    {
        var row=s.Selected;
        if (!CurrentPlayer(s) || s.PartyId!=0 || s.SpecialRunKind!=0 ||
            AccelerationParticipant(s)?.HasAcceleration(row.Id)!=true) return 6;
        int left=CharStore.GetFatigue(row);
        if (!GmPanelRates.FreeFatigue && left<=0) return 1;
        return LevelAcceleration.Routes.Any(r=>r.Levels.Contains(row.Level) &&
            AccelerationGate(r.Dungeon)==AccelerationGate(previous.Dungeon) &&
            left>=GmPanelRates.Cost(r.Fatigue)) ? (byte)9 : (byte)6;
    }

    // 同版 worldmap 的 [extra map] level acc，不能用上一次副本号猜下一关。
    private static int AccelerationGate(uint dungeon) => dungeon switch
    {
        9501 or 9507 or 9502=>2, 9503 or 9504=>185, 9511 or 9512=>4, 9513 or 9514=>11,
        9533 or 9534=>5, 9531 or 9532=>6, >=9561 and <=9563=>7, 9575 or 9576=>21,
        9577 or 9578=>22, 9565 or 9566=>24, >=9572 and <=9574=>12, >=9524 and <=9526=>15,
        >=9551 and <=9554=>17, 9555 or 9556=>19, 9505 or 9506=>28, >=9591 and <=9593=>32,
        9594 or 9557 or 9558=>42, 9508 or 9515 or 9516 or 9517=>39, >=9535 and <=9540=>49,
        9541=>45, 100003016 or 100003017=>183, 100003018 or 100003019=>184, _=>-1
    };

    // [disable clear reward] 和 [reward card] 0：只走本图原始固定通关经验，不进普通翻牌流程。
    private async Task PublishAccelerationResultAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!s.SettlementStarted || s.SettlementPublished || !AccelerationBossDefeated(s)) return;
        // A run can straddle a scheduled end or a GM change. Close the
        // result screen normally without manufacturing a clear after expiry.
        if (!BladeSongOpen())
        {
            s.SettlementPublished=s.FreeCardClaimed=true;
            s.CardRound=null;
            s.AutoCardDue=default;
            if (body.Length>0)
            {
                uint elapsed=(uint)Math.Clamp((DateTimeOffset.UtcNow-s.DungeonEnteredAt).TotalMilliseconds,0,int.MaxValue);
                await SendAsync(stream,s,0,34,Packets.PlayResult((ushort)s.Selected.Id,elapsed,
                    body.Length>10?body[10]:(byte)0,[(ushort)s.Selected.Id]),"level-acc-closed34");
                await SendAsync(stream,s,0,35,Packets.ClearReward(0,
                    partyRewards:new Dictionary<int,uint>()),"level-acc-closed35");
            }
            await SendAsync(stream,s,0,261,[6],"level-acc-closed261");
            return;
        }
        var route = s.AccelerationRun.Route;
        int oldLevel = s.Selected.Level;
        // 490024726 对接下来三次成功通关生效。先提交加成后的经验，再扣会话剩余次数。
        bool usePotion = AssaultPotionActive(s);
        bool joann = JoannBonus(s,route.Basis);
        var petBefore = PetProgress.Equipped(s.Selected);
        var saved = _store.FinishLevelAcceleration(s.Selected, route, usePotion, joann,
            s.EntryPetSerial, s.PetFatiguePaid, out uint credited);
        if (saved == null)
        {
            _log.Write($"DIAG level-acc clear-save-failed char={s.Selected.Id} dungeon={route.Dungeon}");
            return;
        }
        if (usePotion && credited>0) --s.AssaultPotionClears;
        if (joann && credited>0) --s.JoannPotionClears;
        ApplyTicketRow(s, saved);
        // 加速结算是独立路径，不经普通 C46 的 RecordBladeSongClear，
        // 此前通关从不计入 851（日常/周常/装备收集页全是 0）。
        // 必须在 SettlementPublished 置位前记，入口已由 SettlementPublished 防重。
        RecordBladeSongClear(s);
        s.SettlementPublished = s.FreeCardClaimed = true;
        s.CardRound = null;
        s.AutoCardDue = default;
        // 独立结算不经过普通 C46 的记录段。只在成功提交后记一次通关，
        // 冒险团是否计入仍由本版推荐/指定图表判断。
        _store.RecordAdventureDungeon(s);
        await RecordEventClearAsync(stream,s,body);
        await SendPetGrowthAsync(stream, s, petBefore);
        _log.Write($"DIAG level-acc clear char={saved.Id} dungeon={route.Dungeon} exp={credited} level={oldLevel}->{saved.Level} potion={usePotion} remaining={s.AssaultPotionClears}");
        if (body.Length > 0)
        {
            uint elapsed = (uint)Math.Clamp((DateTimeOffset.UtcNow - s.DungeonEnteredAt).TotalMilliseconds, 0, int.MaxValue);
            await SendAsync(stream, s, 0, 34, Packets.PlayResult((ushort)saved.Id, elapsed,
                body.Length > 10 ? body[10] : (byte)0, [(ushort)saved.Id]), "level-acc-result34");
        }
        await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)saved.Level, CharStore.GetExp(saved),
            (ushort)AvailableSp(s, saved.Level), DuelWinPointGain(s,saved)), "level-acc-exp37");
        if (body.Length > 0)
            await SendAsync(stream, s, 0, 35, Packets.ClearReward(credited,
                partyRewards: new Dictionary<int, uint>()), "level-acc-no-cards35");
        if (joann && credited>0) await JoannReceiptAsync(stream,s);
        if (saved.Level > oldLevel)
        {
            await SendLevelUpSkillsAsync(stream, s);
            // 跨区域门槛升级时同步补发完成位图，新区域通行标记立即生效。
            await SendAsync(stream, s, 0, 342,
                QuestCatalog.Completed(saved, AccelerationAreaUnlocks(s, saved)),
                "level-acc-levelup342", compressed: true);
            await SendAsync(stream, s, 0, 21, Packets.QuestList(saved.Level,
                QuestCatalog.Available(saved, Activities)), "level-acc-levelup21");
        }
        await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "level-acc-fatigue36");
        await SendAsync(stream, s, 0, 261, [AccelerationOptions(s,route)], "level-acc-return261");
    }
}
