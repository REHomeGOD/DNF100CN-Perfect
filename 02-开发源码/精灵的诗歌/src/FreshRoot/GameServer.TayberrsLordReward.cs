#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Called only after C39 has accepted a new, real kill and inserted the
    // actor into KilledByMap. Type71 is independent of C38 ground drops and
    // of the later C46 free/paid card receipts.
    private async Task<bool> GrantTayberrsLordRewardOnDeathAsync(Stream stream, GameSession s, ushort actor,
        Func<int, int>? next = null)
    {
        if (!RiftAdmissionPolicy.IsTayberrsFormal(s.DungeonId) || s.SpecialRunKind != 0 ||
            s.Phase != "Dungeon" || s.Selected is not { } before || s.Account != before.AccountId ||
            !TayberrsDropPolicy.IsRewardBoss(s.DungeonId, s.MapId, actor) ||
            !s.KilledByMap.TryGetValue(s.MapId, out var killed) || !killed.Contains(actor)) return false;
        string key = $"tayberrs-lord:{s.DungeonEnteredAt.UtcTicks}";
        var frozen = _store.FreezeTayberrsLord(before, key, DateTimeOffset.UtcNow, next);
        if (frozen is null)
        {
            _log.Write($"DIAG tayberrs-lord71-freeze-deferred char={before.Id} dungeon={s.DungeonId} key={key}");
            return false;
        }
        if (frozen.AlreadyClaimed)
        {
            if (frozen.Row.StateJson != before.StateJson) ApplyTicketRow(s, frozen.Row);
            _log.Write($"DIAG tayberrs-lord71-duplicate char={before.Id} key={key}");
            return true;
        }
        if (frozen.Row.StateJson != before.StateJson) ApplyTicketRow(s, frozen.Row);
        var result = _store.ClaimTayberrsLordReward(s.Selected, key);
        if (result is not null)
        {
            if (result.Duplicate) return true;
            var beforeItems = s.Selected;
            var oldInv = CharStore.GetInventory(beforeItems);
            ApplyTicketRow(s, result.Row);
            foreach (var changed in CharStore.GetInventory(result.Row).Where(n =>
                         !oldInv.Any(o => o.Slot == n.Slot && o.ItemId == n.ItemId && o.Count == n.Count)))
                await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(changed.Slot, changed.ItemId, changed.Count,
                    CharStore.GetUnsealed(result.Row), CharStore.GetDurability(result.Row)), "tayberrs-lord71-14");
            _log.Write($"DIAG tayberrs-lord71-direct char={before.Id} key={key} stone={result.StoneCount} ore={result.OreCount}");
            return true;
        }
        // Full bag: consume the frozen type71 receipt while atomically staging
        // the same items for reliable two-phase mail delivery.
        var reserved = _store.ReserveTayberrsLordMail(s.Selected, key);
        if (reserved is null)
        {
            _log.Write($"DIAG tayberrs-lord71-claim-deferred char={before.Id} key={key}");
            return false;
        }
        ApplyTicketRow(s, reserved);
        await DeliverTayberrsRewardMailAsync(s);
        _log.Write($"DIAG tayberrs-lord71-mail char={before.Id} key={key} stone={frozen.Reward.StoneCount} ore={frozen.Reward.OreCount}");
        return true;
    }
}
