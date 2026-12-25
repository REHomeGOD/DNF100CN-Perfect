using System;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

// Classic hell / Inferno abyss (110cn PR118 logic port, batch 1).
//
// Verified native contract (PR118, same client family):
// - C16 Field7 (body[7]) = 1 requests classic hell on eligible routes;
//   Field5 (body[5..6]) and Field8 (body[8]) stay 0, Flag (body[20]) 0.
// - N28 dungeon info carries hell room coords + hell type at [10..12]
//   (255,255,0 = no hell room; classic hell type = 2), which drives the
//   minimap abyss-room marker.
// - N29 room packet tail is [extraItemCount][extra items 21B each]
//   [specialFlag][groupCount][recipientSlot]; specialFlag=1 marks a
//   hell run for the whole dungeon, extras bind ground items to a
//   special passive object ordinal (also PR117's material channel).
//
// Batch 1 scope: recognize the marker, keep the PR118 fallback (no
// resource-backed plan -> ordinary entry, no ticket consumed) but tell
// the player instead of silently entering normal mode, and land the
// N28/N29 wire support with selftests. The seal-room replacement,
// hellparty wave spawns, ticket freeze and final-wave concentrated
// drops need per-dungeon PVF data ([seal door pos/map], map
// [hellparty] groups, etc/hellparty.etc, ticket counts) that could not
// be extracted from the server PVF: its segmented envelope keys do not
// match the 110cn bundled sk.dat/profile (signature mismatch), and
// guessing seal rooms/groups would spawn wrong encounters. Those land
// in batch 2 once the matching sk.dat/profile or extracted
// dgn/map/hellparty texts are available. Wisdom (100000151) and
// watcher (100002511/100002512) reuse Field7 as their own mode marker
// and are never treated as classic hell.
public sealed partial class GameServer
{
    internal static bool ClassicHellMarker(uint dungeon, byte[] body) =>
        body.Length > 7 && body[7] == 1 &&
        (body.Length <= 8 || body[8] == 0) &&
        body[5] == 0 && body[6] == 0 &&
        (body.Length <= 20 || body[20] == 0) &&
        dungeon is not (100000151u or 100002511u or 100002512u);

    // No dungeon has a resource-backed classic-hell plan yet (batch 2).
    internal static bool ClassicHellPlanned(uint dungeon) => false;

    private async Task ClassicHellEntryNoticeAsync(Stream stream, GameSession s)
    {
        if (!s.ClassicHellRequested) return;
        s.ClassicHellRequested = false;
        if (ClassicHellPlanned(s.DungeonId)) return;
        _log.Write($"DIAG classic-hell-unplanned dungeon={s.DungeonId} char={s.Selected?.Id}");
        await ActivityFeedbackAsync(stream, s,
            "經典深淵 · 本副本深淵尚未啟用，本次以普通模式進入，未扣除深淵派對邀請函。");
    }

    internal static string ClassicHellSelfTest()
    {
        int failed = 0;
        void Check(string name, bool ok) { if (!ok) failed++; }
        byte[] Body(byte field7, byte field8 = 0, byte flag = 0)
        {
            var b = new byte[21];
            BitConverter.TryWriteBytes(b.AsSpan(0), 104u);
            b[7] = field7; b[8] = field8; b[20] = flag;
            return b;
        }
        Check("marker", ClassicHellMarker(104, Body(1)));
        Check("normal", !ClassicHellMarker(104, Body(0)));
        Check("field8", !ClassicHellMarker(104, Body(1, field8: 1)));
        Check("flag", !ClassicHellMarker(104, Body(1, flag: 1)));
        Check("wisdom-excluded", !ClassicHellMarker(100000151, Body(1)));
        Check("watcher-excluded", !ClassicHellMarker(100002511, Body(1)));
        Check("short", !ClassicHellMarker(104, new byte[5]));
        // N28 hell coords/type at [10..12]; default stays 255,255,0.
        var plain = Packets.DungeonInfo(104, 0);
        Check("n28-plain", plain[10] == 255 && plain[11] == 255 && plain[12] == 0);
        var hell = Packets.DungeonInfo(104, 0, hellX: 2, hellY: 1, hellType: 2);
        Check("n28-hell", hell[10] == 2 && hell[11] == 1 && hell[12] == 2
            && hell.Length == plain.Length);
        // N29 tail: extras count + 21B rows + specialFlag + group + recipient.
        var room = Packets.StartMap(42002, 1, null);
        Check("n29-plain-tail", room[^4] == 0 && room[^3] == 0 && room[^2] == 0 && room[^1] == 255);
        var hellRoom = Packets.StartMap(42002, 1, null, hellFlag: true,
            extraItems: [(3, 0xFFFF0001u, 3341u, 1u)]);
        Check("n29-hell-length", hellRoom.Length == room.Length + 21);
        Check("n29-hell-tail", hellRoom[^3] == 1 && hellRoom[^2] == 0 && hellRoom[^1] == 255);
        int extraAt = hellRoom.Length - 3 - 21;
        Check("n29-extra-count", hellRoom[extraAt - 1] == 1);
        Check("n29-extra-row", hellRoom[extraAt] == 3
            && BitConverter.ToUInt32(hellRoom, extraAt + 1) == 0xFFFF0001u
            && BitConverter.ToUInt32(hellRoom, extraAt + 5) == 3341u
            && BitConverter.ToUInt32(hellRoom, extraAt + 9) == 1u);
        return $"classic-hell-selftest {(failed == 0 ? "PASS" : "FAIL")} failed={failed}";
    }
}
