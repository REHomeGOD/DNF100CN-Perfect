#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 0218242B uses the epic piece catalog. 02180CB7 limits page 0 to Lv70–95
    // and page 1 to Lv100. Five positions per page, including gaps (item 0).
    private static bool ValidWish(int page, int id)
    {
        if (id == 0) return true;
        if (id < 0 || EpicPieceCN.Material(id) == 0 || EquipmentMetadata.Rarity(id) != 4) return false;
        int level = EquipmentMetadata.Level(id);
        return page == 0 ? level is >= 70 and <= 95 : level == 100;
    }

    internal CharRow? SaveEpicWishes(CharRow expected, byte[] request)
    {
        if (request.Length < 2 || request[0] > 1 || request[1] > 5 ||
            request.Length != 2 + request[1] * 4) return null;

        var ids = new JsonArray();
        var seen = new HashSet<int>();
        for (int i = 0; i < request[1]; i++)
        {
            int id = BitConverter.ToInt32(request, 2 + 4 * i);
            if (!ValidWish(request[0], id) || (id != 0 && !seen.Add(id))) return null;
            ids.Add(id);
        }

        var root = JsonNode.Parse(expected.StateJson)!.AsObject();
        var pages = root["epic_wishes"] as JsonObject;
        if (pages == null) root["epic_wishes"] = pages = new JsonObject();
        string key = request[0] == 0 ? "0" : "1";
        if (JsonNode.DeepEquals(pages[key], ids)) return expected;
        pages[key] = ids;
        return CommitCharacterState(expected, root.ToJsonString());
    }

    internal static byte[] EpicWishList(CharRow row)
    {
        // 01BC287E clears the character's entire cache only for a two-page N1280.
        // Keep the two page headers even when a character hasn't set a wish.
        var result = new List<byte>(45) { 2 };
        var pages = JsonNode.Parse(row.StateJson)?["epic_wishes"] as JsonObject;
        for (byte page = 0; page < 2; page++)
        {
            result.Add(page);
            var ids = pages?[page == 0 ? "0" : "1"] as JsonArray;
            int count = Math.Min(5, ids?.Count ?? 0);
            result.Add((byte)count);
            for (int i = 0; i < count; i++)
            {
                int id = ids![i] is JsonValue n && n.TryGetValue<int>(out var value) ? value : 0;
                Wire.PutU32(result, ValidWish(page, id) ? (uint)id : 0u);
            }
        }
        return result.ToArray();
    }
}

public sealed partial class GameServer
{
    private async Task SendEpicWishesAsync(Stream stream, GameSession s)
    {
        if (!CurrentPlayer(s)) return;
        await SendAsync(stream, s, 0, 1280, CharStore.EpicWishList(s.Selected!), "epic-wishes1280");
        s.PendingEpicWishes = false;
    }

    private async Task SaveEpicWishesAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Phase is not ("Town" or "DungeonSelect" or "Dungeon") ||
            _store.SaveEpicWishes(s.Selected!, body) is not {} saved)
        {
            await SendAsync(stream, s, 1, 1346, Packets.Fail(20), "epic-wishes-denied1346");
            return;
        }
        ApplyTicketRow(s, saved);
        s.PendingEpicWishes = true;
        await SendAsync(stream, s, 1, 1346, Packets.Ack(), "epic-wishes-saved1346");
        // The client matches its N1280 cache against actual drops (01BC2E40).
        // Changes in a dungeon are for the next run. Never alter this run's
        // drop list or apply the separate 2021 epic wish event's bonus.
        if (s.Phase == "Town") await SendEpicWishesAsync(stream, s);
    }
}
