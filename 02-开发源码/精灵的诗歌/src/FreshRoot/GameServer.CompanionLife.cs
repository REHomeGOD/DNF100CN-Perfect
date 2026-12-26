#if CN100_SHORTCUTS
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // The command gate serializes a viewer's updates. The key is the actual
    // placement, not MapId: a new N29 (including a return visit) may rebuild
    // the scene. A repeated C37 in the same placement is not another load.
    private readonly ConditionalWeakTable<CompanionRoom, HashSet<ushort>> _companionDeathsShown = new();

    private async Task PublishCompanionDeathsAsync(Stream stream, GameSession s)
    {
        // HandleCompanionDeathAsync alone validates the actor and decides
        // death vs. exit. Never infer a death from a missing APC or a timeout.
        if (s.CompanionVisit is not { NativeElite: false, Fallen.Count: > 0 } plan ||
            !plan.Here(s) || ActiveCompanionRoster(s) is not { } group ||
            plan.Placement is not { } room || room.Key.Map != s.MapId || room.Room != s.Room ||
            s.Stream != stream || s.SettlementStarted || s.SettlementPublished || s.Op31Sent ||
            !CompanionSolo(s))
            return;

        var shown = _companionDeathsShown.GetOrCreateValue(room);
        for (int slot = 0; slot < group.Members.Length; slot++)
        {
            int id = group.Members[slot];
            if (!plan.Fallen.Contains(id) || room.Actors.ContainsValue(id)) continue;

            // N32 consumes the persistent N2/N9 role number, never the
            // transient N29 actor number, career index or party slot.
            int number = group.Numbers[slot];
            int index = Array.IndexOf(plan.Members, id);
            if (index < 0 || index >= plan.Actors.Length ||
                plan.Actors[index].Role.Id != number || number is <= 0 or >= ushort.MaxValue ||
                number == plan.Owner || _online.ContainsKey(number) ||
                s.KnownTownActors.ContainsKey(number)) continue;
            ushort role = (ushort)number;
            if (shown.Contains(role) || plan.UsedActors.Contains(role)) continue;

            byte[] death = [(byte)(role & 255), (byte)(role >> 8), 0, 0];
            await SendAsync(stream, s, 0, 32, death, "companion-party-dead32");
            shown.Add(role);
        }
    }
}
#endif
