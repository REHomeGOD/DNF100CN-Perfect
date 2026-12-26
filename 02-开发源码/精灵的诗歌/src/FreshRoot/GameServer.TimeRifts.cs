#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private bool TryChooseTimeRift(GameSession s, uint dungeon, StoryEntry.Door? admission,
        out EpicQuests.Entry? entry, out string reason)
    {
        entry = null;
        if (!TryQuoteTimeRift(s, dungeon, admission, out var cost, out reason)) return false;
        reason = "裂缝入场资料不完整，本次未扣除门票和疲劳值。";
        if (_store.PostgresUp || admission == null || SpecialDungeons.Find(dungeon) != null ||
            EpicQuests.DungeonEntry(dungeon) != null ||
            (cost.Length == 0 && !GmPanelRates.FreeTickets) ||
            TimeRifts.Select(dungeon) is not { } route || route.Dungeon != dungeon ||
            !TimeRifts.Ready(route)) return false;
        entry = new EpicQuests.Entry(dungeon, admission.Level, admission.FixedDifficulty,
            admission.StartCost, cost, [route]);
        reason = string.Empty;
        return true;
    }

    private async Task SummonTimeRiftAsync(Stream stream, GameSession s, byte[] body)
    {
        if (body.Length < 10) return;
        uint token = BitConverter.ToUInt32(body, 6);
        var batch = CurrentPlayer(s) ? s.RiftVisit?.Summon(s, body) : null;
        var reply = new List<byte> { (byte)(batch == null ? 0 : 1) };
        Wire.PutU32(reply, token);
        if (batch != null)
        {
            reply.Add(batch.Count);
            for (int i = 0; i < batch.Count; ++i)
            {
                Wire.PutU16(reply, checked((ushort)(batch.First + i)));
                Wire.PutU32(reply, batch.Code);
                reply.Add(0);
                Wire.PutU16(reply, TimeRiftVisit.Level);
            }
        }
        await SendAsync(stream,s,1,520,reply.ToArray(),"rift-pillar520");
    }
}
