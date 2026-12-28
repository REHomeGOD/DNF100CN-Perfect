#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // C72 继续时，内部 C16 仍执行相同的选图、入场事务和成功后的疲劳统计。
    // 只绑定这次命令，不能把角色之后发来的 C16 当成上局的继续请求。
    private sealed class GuideRetry(GameSession session, Stream connection, byte[] request)
    {
        internal readonly GameSession Session = session;
        internal readonly Stream Connection = connection;
        internal readonly byte[] Request = request;
        internal readonly DateTimeOffset PreviousEntry = session.DungeonEnteredAt;
        internal readonly int Character = session.Selected!.Id;
        internal readonly Sanctuary.Run? SanctuaryFrom = session.SanctuaryRun;
        internal bool Committed { get; set; } internal bool Denied, Closed;
    }

    private readonly AsyncLocal<GuideRetry?> _guideRetry = new();

    private GuideRetry? PendingGuideRetry(Stream stream, GameSession s) =>
        _guideRetry.Value is { Closed: false, Committed: false } retry &&
        ReferenceEquals(retry.Connection, stream) && ReferenceEquals(retry.Session, s) ? retry : null;

    private bool CanContinueGuide(GuideRetry retry, byte[] body)
    {
        var s = retry.Session;
        return !retry.Denied && ReferenceEquals(retry.Request, body) &&
            CurrentPlayer(s) && s.Phase == "Dungeon" && s.SettlementPublished &&
            s.SpecialRunKind == 0 && s.Selected?.Id == retry.Character &&
            s.DungeonEnteredAt == retry.PreviousEntry && s.DungeonId == BitConverter.ToUInt32(body, 0) &&
            s.DungeonDifficulty == body[4] &&
            (s.DungeonId == CharStore.WisdomDungeon || WatcherDungeons.Handles(s.DungeonId) ||
             retry.SanctuaryFrom is { } run && run == s.SanctuaryRun && Sanctuary.Handles(s.DungeonId) &&
             s.FreeCardClaimed && run.Won(s));
    }

    private Task RejectGuideRetryAsync(GuideRetry retry)
    {
        if (retry.Denied) return Task.CompletedTask;
        retry.Denied = true;
        return SendAsync(retry.Connection, retry.Session, 1, 72, [0, 22, 0, 0],
            retry.SanctuaryFrom != null ? "sanctuary-retry-rejected72" : "wisdom-retry-rejected72");
    }

    // 新场次已扣次数和疲劳后才告诉客户端离开结算页。
    private async Task CommitGuideRetryAsync(Stream stream, GameSession s, GuideRetry? retry)
    {
        if (retry == null || retry.Committed) return;
        retry.Committed = true;
        string kind = retry.SanctuaryFrom != null ? "sanctuary" : "wisdom";
        await SendAsync(stream, s, 1, 72, [1, 1, 0], kind + "-retry72");
        await SendAsync(stream, s, 0, 27, new byte[47], kind + "-retry-selector27");
    }

    private async Task RetryGuideAsync(Stream stream, GameSession s, string remote)
    {
        var enter = new byte[25];
        BitConverter.GetBytes(s.DungeonId).CopyTo(enter, 0);
        enter[4] = s.DungeonDifficulty;
        var previous = _guideRetry.Value;
        var retry = new GuideRetry(s, stream, enter);
        _guideRetry.Value = retry;
        try
        {
            await DispatchAsync(stream, s, remote, 16, enter);
            if (!retry.Committed && !retry.Denied) await RejectGuideRetryAsync(retry);
        }
        finally
        {
            retry.Closed = true;
            _guideRetry.Value = previous;
        }
    }

    // 一人队也有真实队号。N2087 仅同步注视者点数，不能代替 N9 的队伍刷新。
    private bool SoloGuideParty(GameSession s)
    {
        if (!s.IsLoopback || s.SpecialRunKind != 0 || s.PartyId == 0 || s.Selected is not { } row)
            return false;
        var members = _parties.Members(s.PartyId);
        return members.Count == 1 && members[0].Item1 == s.Account && members[0].Item2 == (uint)row.Id;
    }
}
