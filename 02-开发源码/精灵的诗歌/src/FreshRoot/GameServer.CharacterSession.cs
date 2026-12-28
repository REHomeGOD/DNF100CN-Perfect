using System;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // C7 保留登录连接，角色已离队。C16 的同局续层才可恢复洞察击杀，
    // 下一次 C4 不能再用旧角色的队伍、战况、翻牌或临时道具槽。
    private static void ReleaseCharacterRunOnRosterReturn(GameSession s)
    {
        // 地图、队员和界面缓存只属于旧角色。断线也不能给尚持有旧会话的计时器留下房间。
        s.RoomLoad=null;
        s.PendingRoom=null;
        s.LoadedRooms.Clear();
        s.KilledByMap.Clear();
        s.PickedDrops.Clear();
        s.RoomKills.Clear();
        s.KnownTownActors.Clear();
        s.DungeonId=s.MapId=0;
        s.Room=s.Kills=s.Op43Count=0;
        s.Op31Sent=false;
        s.BackpackInitSent=false;
        s.NeedTownAvatarResend=false;
        s.AccelerationHintLevel=0;
        s.PendingEpicWishes=false;
        s.LastUdpHostSlot=null;
        s.SpecialPeerActorsInitialized=false;
        s.ThroneVisibleActors.Clear();
        // ClearPartyOnDisconnectAsync 已在退队前释放地图占用。这里只清本次会话，不动票、次数和结算。
        s.RaidMapOpen=false;
        s.RaidTitles=null;
        s.Anton=null;
        s.RaidWaiting=false;
        s.AntonVisitToken=Guid.Empty;
        s.Sirocco=null;
        s.Ozma=null;
        s.Prey=null;
        s.CosmoFiend=null;
        s.RaidBoardView=null;
        s.RaidBoardDue=0;
        s.RaidBoardStopped=false;
        s.OzmaZoneView=default;
        s.SpecialRunKind=0;
        s.SpecialRunPartyId=0;
        s.SpecialRunMembers=0;
        s.SpecialPartyMode=0;
        s.Evildom=null;
        s.Exile=null;
        s.BlackCrow=null;
        s.Oculus=null;
        s.OculusGridReplayDue=default;
        s.OculusGridReplayMap=0;
        s.OculusMovieDone=false;
        s.OculusNotifyState=-1;
        s.LastOculusCounts=null;
        s.SiroccoChallenge=null;
        s.SirocoChainQuest=0;
        s.ActiveDungeonRoute=null;
        s.WatcherRun=null;
        s.Hope=null;
        s.GuildVisit=null;
        s.RevelationEntry=default;
        s.EkernEntry=default;
        s.EntryPetSerial=0;
        s.PetFatiguePaid=0;
        s.MaterialRunPaid=false;
        s.SpecialPeerReadyMap=s.SpecialPeerPublishedMap=0;
        s.PendingStoryWalk=null;
        s.PlayerDead=false;
        s.DungeonEnteredAt=default;
        s.GroundDrops.Clear();

        s.SettlementStarted=s.SettlementPublished=false;
        s.CardRound=null;
        s.AutoCardDue=default;
        s.FreeCardIndex=s.PaidCardIndex=-1;
        s.CardScrollReady=s.CardLayoutReady=s.FreeCardClaimed=s.PaidCardRevealed=false;
        ClearPreviousCards(s);

        s.MiangPlacedSlot=-1;
        s.MiangPlacedOwner=0;
        s.MiangPreview=null;
        s.MiangFundingPrice=0;
        s.PendingChangeAbility=null;
    }

    // 先完成注销，再由城镇发布在同一把锁里移除视图、清掉身份和通知仍在线的同城角色。
    private async Task ReleaseTownActorAsync(GameSession session)
    {
        try { await SyncTownPresenceAsync(session, 0, Array.Empty<byte>(), disconnected: true); }
        catch (Exception ex) { _log.Write($"town-presence-close {ex.GetType().Name}"); }
    }

    // C3 已在命令锁内。保留主动退出连接的 Stream，周常只给真正断线的未完成单人局登记补偿。
    // 无论交接应答能否送达，外层 finally 都不能再按断线办理一次。
    private async Task RetireGameSessionLockedAsync(GameSession session)
    {
        if (session.ExitHandled) return;
        // C7 后可能直接换线或关闭连接。仍让 C3 办理交接，但不再走一遍旧角色的离场。
        if (session.RosterReleased && session.Selected==null && session.PartyId==0)
        {
            session.ExitHandled=true;
            if (session.Closing) session.Authed=false;
            return;
        }
        try
        {
            // A lost socket during the final N1770/N1771, N38 or N37 can
            // interrupt C39 after a verified clear, before its first save.
            // Keep the regular pending card. Never manufacture an animation,
            // inventory grant or disconnect ticket for a completed run.
            if (session.SpecialRunKind==6 && session.SpecialRunMembers==1 &&
                session.PartyId!=0 && session.SpecialRunPartyId==session.PartyId &&
                session.Oculus is {Completed:true} eye && !session.SettlementPublished)
            {
                try
                {
                    if (ClearedPaidRaidRoom(session) && CharStore.OculusPaid(session.Selected,eye,open:true) &&
                        !CharStore.RaidProgressSaved(session))
                    {
                        session.SettlementStarted=true;
                        ReserveCompletedStage(session);
                    }
                }
                catch (Exception ex) { _log.Write($"oculus-close {ex}"); }
            }
            if (!session.SettlementPublished && RubyFloor03.Managed(session.DungeonId) && CurrentPlayer(session))
            {
                // No wire writes. Use the paid entry, the original box and the
                // same all-actors check as C46, while the session still owns it.
                try
                {
                    if (session.Selected is {} rubyRow && RubyFloor03.Find(session) is {} rubyRun &&
                        rubyRun.Won(session) && CharStore.RubyReceipt03(rubyRow,rubyRun,settled:false))
                    {
                        session.SettlementStarted=true;
                        if (!SaveRubyClear03(session))
                            _log.Write($"ruby-clear-close-pending char={rubyRow.Id} floor={rubyRun.Floor}");
                    }
                }
                catch (Exception ex) { _log.Write($"ruby-close {ex}"); }
            }
            if (session.GuildVisit != null)
            {
                try { PreserveGuildClearOnClose(session); }
                catch (Exception ex) { _log.Write($"guild-close {ex}"); }
            }
            if (session.SanctuaryRun is {} holyRun && !session.SettlementPublished && CurrentPlayer(session))
            {
                try
                {
                    if (holyRun.Won(session) && SanctuaryOpen(holyRun))
                    {
                        session.SettlementStarted=true;
                        if (SaveSanctuaryClear(session) != null) session.SettlementPublished=true;
                        else _log.Write($"sanctuary-clear-close-pending char={session.Selected?.Id}");
                    }
                }
                catch (Exception ex) { _log.Write($"sanctuary-close {ex}"); }
            }
            try { RememberPublicTown(session); }
            catch (Exception ex) { _log.Write($"town-resume-close {ex}"); }
            try { await RecordFestivalTimeAsync(session,leaving:true); }
            catch (Exception ex) { _log.Write($"event-playtime-close {ex}"); }
            try { await TryIssueDamagedCompassMailAsync(session); }
            catch (Exception ex) { _log.Write($"compass-close {ex}"); }
            try { ParkDisconnectedSoloRaid(session); }
            catch (Exception ex) { _log.Write($"raid-disconnect {ex}"); }
            try { await ClearPartyOnDisconnectAsync(session); }
            catch (Exception ex) { _log.Write($"party-close {ex}"); }
        }
        finally
        {
            try { UnregisterOnline(session); }
            catch (Exception ex) { _log.Write($"unregister-close {ex}"); }
            finally
            {
                // 其他成员仍可能持有同一翻牌轮，不能再向已离场的会话发送或代翻。
                session.ExitHandled = true;
                ReleaseCharacterRunOnRosterReturn(session);
                if (session.Closing) session.Authed = false;
                // 同号 C4 帮忙清理时也要先发布离场。旧 finally 不得再次刷新新角色所在的场景。
                await ReleaseTownActorAsync(session);
            }
        }
    }

    private async Task CloseGameSessionAsync(GameSession session)
    {
        // 仅连接读循环的 finally 会到达这里。即使新 C4 已先排队，也能识别旧连接已经退出。
        session.Closing = true;
        await _testCommandGate.WaitAsync();
        _testCommandContext.Value = true;
        try
        {
            session.Stream = null;
            await RetireGameSessionLockedAsync(session);
        }
        finally
        {
            _testCommandContext.Value = false;
            _testCommandGate.Release();
        }
    }
}
