#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private Dictionary<byte, long> GetPremiumDeadlines(GameSession s)
    {
        var deadlines = _store.PremiumExpirations(s.Account ?? "");
        s.PremiumDeadlines = deadlines;
        return deadlines;
    }

    // C527 晶之契约晶块选择：2B = 来源(0/1) + 选择(0..5 / 0xFF)；ACK527 [1, origin, selection] 或 Rejected(0)+N488。
    // 切换选择需要晶之契约生效且所选晶块持有 > 0；0xFF 始终允许清除；重复下发同值按 Replay 接受（110 LocalCrystalContractRules）。
    private async Task HandleCrystalSelectionAsync(Stream stream, GameSession s, byte[] body)
    {
        async Task Reject(string? notice, string reason)
        {
            await SendAsync(stream, s, 1, 527, new byte[] { 0, 0, 0 }, "crystal-select-reject527");
            if (notice != null) await SendAsync(stream, s, 0, 488, CrystalNotice488(notice), "crystal-select-notice488");
            _log.Write($"DIAG crystal-select-rejected char={s.Selected?.Id} reason={reason} body={Convert.ToHexString(body)}");
        }
        if (!CurrentPlayer(s) || s.Selected == null || s.Account == null || body.Length != 2 || body[0] > 1 || !CrystalContract.ValidSelection(body[1]))
        { await Reject(null, "bad-request"); return; }
        byte origin = body[0], selection = body[1];
        byte current = CharStore.GetCrystalSelection(s.Selected);
        if (selection != current && selection != CrystalContract.None)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var deadlines = GetPremiumDeadlines(s);
            if (!deadlines.TryGetValue(PremiumContracts.CrystalType, out long until) || until <= now)
            { await Reject("晶之契约未生效，无法更改晶块选择。", "inactive"); return; }
            if (!CharStore.HasCrystal(s.Selected, selection))
            { await Reject("所选晶块数量不足，无法更改选择。", "no-crystal"); return; }
        }
        if (selection != current)
        {
            var saved = _store.SetCrystalSelection(s.Selected, selection);
            if (saved == null) { await Reject("晶之契约选择保存失败，请稍后重试。", "persist"); return; }
            ApplyTicketRow(s, saved);
        }
        s.CrystalCycleScene = null;
        s.CrystalCycleStartedAt = default;
        await SendAsync(stream, s, 1, 527, new byte[] { 1, origin, selection }, "crystal-select-ack527");
        _log.Write($"DIAG crystal-select-ok char={s.Selected?.Id} origin={origin} selection={selection} previous={current}");
    }
}
