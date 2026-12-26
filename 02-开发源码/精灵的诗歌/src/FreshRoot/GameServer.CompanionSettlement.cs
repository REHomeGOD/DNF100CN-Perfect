#if CN100_SHORTCUTS
#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // N9 的临时角色没有独立会话。资格以出发时锁定的主人、队伍和入图时间为准。
    private bool CompanionSettlementRun(GameSession s) =>
        s.CompanionTrip is {} trip && s.Phase=="Dungeon" && s.DungeonEnteredAt!=default &&
        trip.Current(s) && CompanionSolo(s) && ModCatalog.CollectionEnabled;

    private bool CompanionOwnerCard(GameSession s) =>
        CompanionSettlementRun(s) && s.SettlementStarted && s.SettlementPublished &&
        !NoOrdinaryCard(s) && s.CardEquipment!=0 && s.Selected is {} owner &&
        s.CardRound is {} round && round.Members.Length==1 && round.Members[0]==s &&
        round.CharacterIds[0]==owner.Id && round.Rewards.TryGetValue(0,out uint item) &&
        item==s.CardEquipment;

    // 一般地下城可无任务号，基础图也可没有剧情路线。仅在 C39 已开启结算后，
    // 按实际首领房和清怪记录复核。剧情和专用玩法仍走 PendingClearOnExit。
    private static bool CompanionFieldWon(GameSession s)
    {
        if (!s.SettlementStarted || s.SettlementPublished || s.PendingRoom!=null ||
            s.SirocoChainQuest!=0 || !s.KilledByMap.TryGetValue(s.MapId,out var killed)) return false;
        if (s.ActiveDungeonRoute is {} route)
        {
            if (route.Quest!=0 || route.Dungeon!=s.DungeonId || route.Boss!=s.MapId ||
                !SirocoQuestChain.IsEndRoom(route,s.MapId) ||
                !(Circulation.Is(s.DungeonId) || PalaceAndMines.Is(s.DungeonId) ||
                  StormLane.Is(s.DungeonId) || KurunCN.Find(s.DungeonId)!=null)) return false;
        }
        else if (!Packets.IsBossRoom(s.MapId) || !CompanionMapDungeon(s)) return false;
        int count=Packets.RoomMonsterCount(s.MapId);
        return count>0 && Packets.ClearedEnemyCount(s.MapId,killed)==count;
    }

    // true 表示已经应答；false 继续原来的拾取、退场、切角色及队伍清理。
    private async Task<bool> HandleCompanionSettlementAsync(Stream stream,GameSession s,
        string remote,ushort op,byte[] body)
    {
        if (!CompanionSettlementRun(s)) return false;
        if (op==43)
        {
            // 旧房拾取晚到也必须回包。保留教学 7115 两个不在 GroundDrops 的固定金币。
            if (body.Length>=4 && (!s.GroundDrops.TryGetValue(BitConverter.ToUInt32(body,0),out var drop) ||
                drop.Map==s.MapId)) return false;
            await SendAsync(stream,s,1,43,Packets.Fail(22),"companion-other-room43");
            return true;
        }
        if (!s.SettlementStarted || TutorialCatalog.IsTutorial(s.DungeonId)) return false;
        // 时空裂缝已有 C7、C42 专用的物件保存和补结算，必须由原入口先处理。
        if (op is 7 or 42 && TimeRifts.Is(s.DungeonId)) return false;
        bool valid=op==72
            ? body.Length is 2 or 3 && body[0] is 1 or 2 && body[1]<=3 &&
              (body[0]!=2 || body.Length==3 && body[2]==1)
            : body.Length==0;
        if (!valid) return await RejectExitAsync(20);

        // C7 也可能在 N31 后、C46 前到达。只用本次通关证据提交原有结算，
        // 不为 AI 造结算回报。保存失败时保留当前场次供玩家重试。
        if (!s.SettlementPublished && (PendingClearOnExit(s) || CompanionFieldWon(s)))
        {
            await DispatchCoreAsync(stream,s,remote,46,Array.Empty<byte>());
            if (!s.SettlementPublished) return await RejectExitAsync(20);
        }
        if (!s.SettlementPublished || s.FreeCardClaimed || s.CardEquipment==0 ||
            NoOrdinaryCard(s) || s.DungeonId is CharStore.RevelationDungeon or WeeklyRift.Dungeon)
            return false;
        if (!CompanionOwnerCard(s)) return await RejectExitAsync(20);
        if (op==72 && body[0]==2)
        {
            // 预览不代替玩家选牌，也不等不存在的其他网络会话确认。
            if (body[1]==0 && LukeNormal.Continuing(s))
                await ContinueLukeAsync(stream,s,remote,body);
            else
                await SendAsync(stream,s,1,72,[1,2,body[1]],"companion-preview72");
            return true;
        }

        // 真正离开时即使 C70 未到，也只补主人的免费牌。保留原牌组与入场凭据。
        if (s.CardLayoutReady)
            await ClaimFreeCardOnExitAsync(stream,s,"companion-exit");
        else
        {
            // 沿用退场补牌条件，但客户端没有打开牌面，不能向它推送选牌动画。
            // 命令锁内恢复原状态，保存失败时仍须先收到真实 C70 才能手动翻牌。
            s.CardLayoutReady=true;
            try { await ClaimFreeCardAsync(stream,s,"companion-exit"); }
            finally { s.CardLayoutReady=false; }
        }
        return !s.FreeCardClaimed && await RejectExitAsync(22);

        async Task<bool> RejectExitAsync(byte code)
        {
            byte[] reply=op==72 ? [..Packets.Fail(code),body.Length>1 ? body[1] : (byte)0] : Packets.Fail(code);
            await SendAsync(stream,s,1,op,reply,"companion-pending-exit");
            return true;
        }
    }
}
#endif
