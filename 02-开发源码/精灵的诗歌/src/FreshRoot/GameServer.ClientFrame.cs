using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 只有实际收到的客户端帧执行前置刷新。内部转发沿用已有命令上下文。
    // 锁顺序与 GM、退角相同。读档到发布会话之间不能插入另一次角色修改。
    private async Task DispatchClientFrameAsync(Stream stream, GameSession session, string remote, ushort op, byte[] body)
    {
        await _testCommandGate.WaitAsync();
        _testCommandContext.Value = true;
        try
        {
            await RefreshDailyFatigueAsync(stream, session);
            TracePlayerInteraction(session, op, body);
            await ReconcileTicketProjectionAsync(stream, session, op);
            // 用原始帧区分玩家再次购买与同一包重送。拒绝和异常都不能占用成功凭据。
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
        }
        finally
        {
            if (op == 64) session.PendingCashOrder = null;
            _testCommandContext.Value = false;
            _testCommandGate.Release();
        }
    }
}
