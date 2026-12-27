#if CN100_SHORTCUTS
#nullable enable
using System;
using System.Buffers.Binary;
using System.Linq;
namespace FreshRoot;

// Same-channel N2/3, used only with an already published local actor. The
// caller owns the active-group, owner, phase and published-view checks.
internal static class CompanionProfilePacket
{
    internal static bool TryMode3(EliteActor actor, byte[] details, out byte[] packet)
    {
        packet = Array.Empty<byte>();
        if (actor.Role.Id is <= 0 or >= ushort.MaxValue || actor.Role.AccountId != string.Empty ||
            details.Length < 134 + 26 + 1 + 22 ||
            details[0] != 1 || BinaryPrimitives.ReadUInt16LittleEndian(details.AsSpan(1)) != 1 ||
            BinaryPrimitives.ReadUInt16LittleEndian(details.AsSpan(26)) != actor.Role.Id)
            return false;

        // Mode1Dynamic builds the actual variable rows, then a 26-byte
        // pre-skill segment, one skill count, three bytes per skill and 22 trailing bytes.
        ReadOnlySpan<byte> input = details;
        // V publishes all learned skills with the role's fixed ranks.
        // EliteActor.Skills is the battle hotbar only. Do not substitute its
        // count or recompute ranks from the owner's own contracts.
        var ids = CharStore.GetSkills(actor.Role).Where(e => e.Value.Level > 0)
            .Select(e => e.Key).OrderBy(id => id).ToArray();
        int count = ids.Length;
        if (count is < 1 or > 255) return false;
        int skillAt = details.Length - 22 - 3*count - 1;
        int end = skillAt - 26;
        if (end < 134 || input[skillAt] != count || input[end + 4] != 0 ||
            input[end + 5] != 0 || input[end + 8] != 0 ||
            input[skillAt-1] is not (0 or 255)) return false;
        int at = skillAt + 1;
        foreach (int id in ids)
        {
            if (id is < 0 or > ushort.MaxValue ||
                BinaryPrimitives.ReadUInt16LittleEndian(input.Slice(at,2)) != id) return false;
            at += 3;
        }

        // 與查看其他玩家共用同一份 N2/3 版面（DNF.exe F8AAF5D9，角色號在 +18）。
        if (GameServer.Mode3FromMode1(details, 1, 0, true, count, 0) is not { } profile) return false;
        packet = profile;
        return true;
    }
}
#endif
