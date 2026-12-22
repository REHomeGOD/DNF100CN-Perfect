using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using Npgsql;

namespace FreshRoot;

// P5：A 公会模块只引用 GuildDungeon 的目录查询，不整份迁入 A 的公会副本入口。
public static class GuildDungeon
{
    public record Doll(int Apc, int Level, int Min, int Duration, int Cooldown);
    public record Rules(SpecialDungeons.Layout[] Layouts, Dictionary<uint, int[][]> Rooms,
        Dictionary<int, Doll> Dolls, Dictionary<uint, Dictionary<int, Dictionary<string, string[]>>> Cards, HashSet<int> BeadItems);
    public static readonly Lazy<Rules> Catalog = new(() =>
    {
        using var file = PvfAssetCache.Open("FreshRoot.guild-workshop.json.gz");
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Rules>(gzip)!;
    });
    public static SpecialDungeons.Layout? Find(uint id) => id is 8500 or 8503 or 8504 or 8505 or 8507 or 8508
        ? Catalog.Value.Layouts.Single(x => x.Id == id) : null;
    public static (ushort, uint, byte, byte, byte, byte)[] Placements(uint map, int level) =>
        Catalog.Value.Rooms[map].Select(m => ((ushort)m[0], (uint)m[1], (byte)Math.Clamp(level, 1, 100), (byte)m[3], (byte)m[4], (byte)m[5])).ToArray();

    public static bool BossDefeated(GameSession s)
    {
        var layout = Find(s.DungeonId);
        return layout != null && s.MapId == layout.Boss && s.KilledByMap.TryGetValue(layout.Boss, out var killed)
            && Catalog.Value.Rooms[layout.Boss].Any(m => m[3] == 3 && killed.Contains((uint)m[0]));
    }
}

public sealed partial class CharStore
{
    internal Guild? GuildMembership(int id)
    {
        if (!PostgresUp)
        {
            lock (_gate) return _file.GuildRegistry.Guilds.SingleOrDefault(g => g.Members.ContainsKey(id));
        }
        try
        {
            using var db = new NpgsqlConnection(_cfg.ConnectionString);
            db.Open();
            using var cmd = new NpgsqlCommand("SELECT to_regclass('fresh_guilds')::text", db);
            if (cmd.ExecuteScalar() is not string) return null;
            cmd.CommandText = "SELECT registry FROM fresh_guilds WHERE world=1";
            return cmd.ExecuteScalar() is string s
                ? JsonSerializer.Deserialize<GuildBook>(s)!.Guilds.SingleOrDefault(g => g.Members.ContainsKey(id))
                : null;
        }
        catch (Exception ex) { _log.Write("Guild read failed " + ex.GetType().Name); return null; }
    }
}
