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

        // 033641FC / 0336421A / 03364229 / 0336CEF5 / 0336CEFF.
        // The profile has a 27-byte header of its own, not the 21-byte
        // town header. Only copy fields with the same native setters.
        int skillCountAt = skillAt + 6 - 3;
        byte[] profile = new byte[skillCountAt + 1 + 3*count + 41];
        input[..5].CopyTo(profile);
        profile[0] = 3;
        input.Slice(5,2).CopyTo(profile.AsSpan(9));   // 030F6070
        input.Slice(19,7).CopyTo(profile.AsSpan(11)); // 03A832D0 ... 038DAD40

        // Both readers take the same role ID, stats, equipment and the
        // six-byte end of 0304F200. Only town mode invokes 03368130 (2+1
        // when empty). The 8+4+4 bytes after it have identical consumers.
        input.Slice(26,end+6-26).CopyTo(profile.AsSpan(32));
        input.Slice(end+9,16).CopyTo(profile.AsSpan(end+12));
        input.Slice(skillAt-1,2+3*count).CopyTo(profile.AsSpan(skillCountAt-1));

        // 03368760: no second skill list. 0336D246: no extra flag.
        // 033649A0: 3 DWORDs, 4 bytes and count 0. 0336D425: active set 0.
        // 033669B0: word, DWORD, empty text, two bytes. 0336D43F: no entries.
        // 03365060,03365480: no auxiliary lists. All are absent on this actor.
        packet = profile;
        return true;
    }
}
#endif
