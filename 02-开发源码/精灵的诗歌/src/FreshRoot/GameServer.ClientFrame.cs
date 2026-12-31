using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 只有实际收到的客户端帧执行前置刷新。内部转发沿用已有命令上下文。
    // 锁顺序与 GM、退角相同。读档到发布会话之间不能插入另一次角色修改。
    private async Task DispatchClientFrameAsync(Stream stream, GameSession session, string remote, ushort op, byte[] body)
    {
        long arrived = Stopwatch.GetTimestamp();
        // 心跳與計時封包不代表客戶端已處理完任務清單。
        if (session.QuestReplyAt != 0 && op is not (1270 or 1715 or 1426))
        {
            double gap = Stopwatch.GetElapsedTime(session.QuestReplyAt, arrived).TotalMilliseconds;
            session.QuestReplyAt = 0;
            if (gap < 5000)
                _log.Write($"DIAG quest-client-gap op={session.QuestReplyOp} next={op} ms={gap:F0}");
        }
        await _testCommandGate.WaitAsync();
        long started = Stopwatch.GetTimestamp();
        string questState = op is 31 or 32 or 34 ? session.Selected?.StateJson : null;
        _testCommandContext.Value = true;
        try
        {
            await FlushAutoPickupAsync(session, op);
            await RefreshDailyFatigueAsync(stream, session);
            await RefreshPetTermsAsync(stream,session,System.DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            TracePlayerInteraction(session, op, body);
            await ReconcileTicketProjectionAsync(stream, session, op);
            // C120 相容入口可能已發完首房；同一教學 C15/C16 此時才到，不能二次入場（1.5 #120）。
            if ((op==15 && body.Length==4 || op==16 && body.Length==25) &&
                session.Phase is "DungeonSelect" or "Dungeon" && session.DungeonEnteredAt!=default &&
                TutorialCatalog.IsTutorial(session.DungeonId) && CurrentPlayer(session) &&
                System.BitConverter.ToUInt32(body,0)==session.DungeonId)
                return;
            // 只認直接從城鎮發來的原始 C16 重送（公會/婚禮另有流程，不在此攔）。
            var entry=op==16 && body.Length>=5 && session.Phase=="Town" && session.SpecialRunKind==0 &&
                CurrentPlayer(session) && System.BitConverter.ToUInt32(body,0)!=WeddingCN.Dungeon &&
                !GuildDungeonCN.Is(System.BitConverter.ToUInt32(body,0)) ? session.Selected : null;
            if (entry!=null && GoodsReplay(session,entry.Id,16,body))
            {
                await SendAsync(stream,session,1,16,Packets.Fail(20),"town-entry-replay16");
                return;
            }
            var originalEntry=entry==null ? null : (byte[])body.Clone();
            var enteredAt=session.DungeonEnteredAt;
            if (op is 4 or 7) session.TutorialTownSync=null;
            if (session.TutorialTownSync is { } sync && session.Phase=="Town" &&
                session.Selected?.Id==sync.Character && CurrentPlayer(session) &&
                !session.TownAvatarRefreshPending && !session.ChannelEntryAreaPending &&
                (op==1715 && body.Length>=16 || AcceptedTownMovement(session,op,body)))
            {
                bool inn=DestinyCN.AtInn(session);
                if (inn || !sync.StreetReady)
                {
                    await PublishActivityDisplayAsync(stream,session,"tutorial-town-activities108");
                    await SendAsync(stream,session,0,13,Packets.PersonalCargo13(session.Selected),"tutorial-personal13");
                    await SendAsync(stream,session,0,13,AccountCargo13(session),"tutorial-account13");
                    session.TutorialTownSync=inn ? null : (sync.Character,true);
                }
            }
            // 用原始幀區分玩家再次購買與同一包重送。拒絕和異常都不能佔用成功憑據。
            if (op == 64 && CurrentPlayer(session) && session.Selected is { } buyer)
            {
                if (GoodsReplay(session, buyer.Id, op, body))
                {
                    uint sale = body.Length >= 11 ? System.BitConverter.ToUInt32(body, 7) : 0u;
                    int total = body.Length >= 3 && body[2] > 1 ? body[2] : 0;
                    await SendAsync(stream, session, 1, op, Packets.CashShopRejected(Packets.CashShopExplained, sale, total, total), "cash-replay64");
                    await ActivityFeedbackAsync(stream, session, "这笔订单已经完成，未重复扣费。");
                    await SendAsync(stream, session, 0, 14, Packets.GoldWallet14((uint)System.Math.Max(0, CharStore.GetGold(buyer))), "cash-replay-gold14");
                    await SendAsync(stream, session, 0, 53, Packets.CeraWallet53(CharStore.GetCera(buyer)), "cash-replay-wallet53");
                    return;
                }
                session.PendingCashOrder = (buyer.Id, body);
            }
            await DispatchAsync(stream, session, remote, op, body);
            if (entry!=null && session.Selected?.Id==entry.Id && session.DungeonEnteredAt!=default &&
                session.DungeonEnteredAt!=enteredAt && session.Phase is "DungeonSelect" or "Dungeon")
                GoodsReplay(session,entry.Id,16,originalEntry,true);
        }
        finally
        {
            if (op == 64) session.PendingCashOrder = null;
            _testCommandContext.Value = false;
            _testCommandGate.Release();
            long finished = Stopwatch.GetTimestamp();
            double waited = Stopwatch.GetElapsedTime(arrived, started).TotalMilliseconds;
            double ran = Stopwatch.GetElapsedTime(started, finished).TotalMilliseconds;
            // 重送的已接任務不改變角色資料，不逐筆記錄。
            bool quest = questState != null && !ReferenceEquals(questState, session.Selected?.StateJson);
            if (quest || waited + ran >= 100)
                _log.Write($"DIAG op-timing op={op} waitMs={waited:F1} runMs={ran:F1} char={session.Selected?.Id}" +
                    (quest ? $" accepted={session.AcceptedQuests.Count}" : ""));
            if (quest) { session.QuestReplyOp = op; session.QuestReplyAt = finished; }
        }
    }
}
