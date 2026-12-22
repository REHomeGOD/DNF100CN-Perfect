using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // C295：角色选择界面的拖动/交换布局。只保存布局，不立即重发 N2，
    // 当前会话继续保持原 N2 总行索引映射。
    private async Task HandleRosterLayoutAsync(Stream stream, GameSession s, byte[] body)
    {
        static byte[] Reject() => new byte[] { 0, 0, 0 };
        if (!s.Authed || s.Account == null || s.Selected != null || s.Phase != "CharacterList")
        {
            _log.Write($"DIAG roster-layout-reject phase={s.Phase} authed={s.Authed} selected={s.Selected?.Id ?? 0}");
            await SendAsync(stream, s, 1, 295, Reject(), "roster-layout-reject295");
            return;
        }
        if (body.Length == 0 || body[0] > 1 || body.Length != (body[0] == 0 ? 12 : 11))
        {
            _log.Write($"DIAG roster-layout-reject body={body.Length} mode={(body.Length > 0 ? body[0] : 255)}");
            await SendAsync(stream, s, 1, 295, Reject(), "roster-layout-reject295");
            return;
        }
        int at = 1;
        byte mode = body[0];
        byte direction = mode == 0 ? body[at++] : (byte)0;
        byte sourceArea = body[at++];
        uint sourceIndex = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at));
        at += 4;
        byte destinationArea = body[at++];
        uint destinationIndex = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at));
        bool invalid = direction > 1 || sourceArea > 1 || destinationArea > 1 ||
            (sourceArea == 0 && sourceIndex >= 100) ||
            (sourceArea == 1 && (sourceIndex == 0 || sourceIndex > 255)) ||
            (destinationArea == 0 && destinationIndex >= 100) ||
            (destinationArea == 1 && (destinationIndex == 0 || destinationIndex > 255));
        if (invalid)
        {
            _log.Write($"DIAG roster-layout-reject field mode={mode} dir={direction} src={sourceArea}:{sourceIndex} dst={destinationArea}:{destinationIndex}");
            await SendAsync(stream, s, 1, 295, Reject(), "roster-layout-reject295");
            return;
        }
        var rowIds = s.Roster.Select(c => c.Id).ToList();
        var result = _store.MoveRosterLayout(s.Account, rowIds, mode, direction, sourceArea, sourceIndex,
            destinationArea, destinationIndex);
        if (!result.Ok)
        {
            _log.Write($"DIAG roster-layout-reject reason={result.Error} mode={mode} dir={direction} src={sourceArea}:{sourceIndex} dst={destinationArea}:{destinationIndex}");
            await SendAsync(stream, s, 1, 295, Reject(), "roster-layout-reject295");
            return;
        }
        // 保持 s.Roster 的原行顺序，只刷新已保存的 StateJson，避免后续 CAS 使用旧状态。
        for (int i = 0; i < s.Roster.Count; i++)
            if (result.Updated.TryGetValue(s.Roster[i].Id, out var updated)) s.Roster[i] = updated;
        _log.Write($"DIAG roster-layout-ok mode={mode} dir={direction} src={sourceArea}:{sourceIndex} dst={destinationArea}:{destinationIndex}");
        await SendAsync(stream, s, 1, 295, new byte[] { 1 }, "ack-roster-layout295");
    }
}
