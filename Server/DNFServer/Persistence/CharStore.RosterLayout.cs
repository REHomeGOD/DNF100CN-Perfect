using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 角色选择界面拖动保存的布局，存放在角色已有 StateJson 的根字段中：
    // {"order": 显示顺序, "showcase": 0 普通列表 / 展示槽位+1}。
    private const string RosterPositionKey = "roster_position";

    private static (int Order, int Showcase)? ReadRosterPosition(string stateJson)
    {
        try
        {
            var root = ReadState(stateJson).RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty(RosterPositionKey, out var value) ||
                value.ValueKind != JsonValueKind.Object) return null;
            if (!value.TryGetProperty("order", out var orderElement) || orderElement.ValueKind != JsonValueKind.Number ||
                !orderElement.TryGetInt32(out int order)) return null;
            if (!value.TryGetProperty("showcase", out var showcaseElement) || showcaseElement.ValueKind != JsonValueKind.Number ||
                !showcaseElement.TryGetInt32(out int showcase)) return null;
            if (order < 0 || showcase < 0) return null;
            return (order, showcase);
        }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private static string? WithRosterPosition(string stateJson, int order, int showcase)
    {
        try
        {
            JsonObject obj = JsonNode.Parse(stateJson)?.AsObject() ?? new JsonObject();
            obj[RosterPositionKey] = new JsonObject { ["order"] = order, ["showcase"] = showcase };
            return obj.ToJsonString();
        }
        catch (JsonException) { return null; }
    }

    private static Dictionary<int, (int Order, int Showcase)> RosterPositions(IReadOnlyList<CharRow> rows, bool validate)
    {
        bool legacy = rows.All(r => ReadRosterPosition(r.StateJson) == null);
        var positions = new Dictionary<int, (int Order, int Showcase)>();
        for (int i = 0; i < rows.Count; i++)
        {
            CharRow row = rows[i];
            var saved = ReadRosterPosition(row.StateJson);
            if (saved is { } pos) positions[row.Id] = pos;
            else positions[row.Id] = (legacy ? i : 100 + row.Slot, 0);
        }
        if (validate)
        {
            if (rows.Select(r => r.Id).Distinct().Count() != rows.Count ||
                positions.Values.Any(p => p.Order is < 0 or > 255) ||
                positions.Values.Select(p => p.Order).Distinct().Count() != rows.Count ||
                positions.Values.Where(p => p.Showcase > 0).Select(p => p.Showcase).Distinct().Count() !=
                    positions.Values.Count(p => p.Showcase > 0))
                throw new InvalidDataException("Saved roster order or showcase positions conflict");
        }
        return positions;
    }

    private static List<CharRow> OrderRoster(IReadOnlyList<CharRow> rows)
    {
        if (rows.Count <= 1) return rows.ToList();
        try
        {
            var positions = RosterPositions(rows, validate: false);
            return rows.OrderBy(c => positions[c.Id].Order).ThenBy(c => c.Slot).ToList();
        }
        catch (InvalidDataException)
        {
            return rows.OrderBy(c => c.Slot).ToList();
        }
    }

    // N2/Mode2 每行尾部偏移 65 的原生展示位置。
    public static byte[] RosterShowcases(IReadOnlyList<CharRow> rows)
    {
        var positions = RosterPositions(rows, validate: false);
        return rows.Select(c => (byte)Math.Clamp(positions[c.Id].Showcase, 0, 255)).ToArray();
    }

    public (bool Ok, string Error, Dictionary<int, CharRow> Updated) MoveRosterLayout(
        string accountId, IReadOnlyList<int> sessionRowIds,
        byte mode, byte direction, byte sourceArea, uint sourceIndex,
        byte destinationArea, uint destinationIndex)
    {
        if (string.IsNullOrEmpty(accountId) || sessionRowIds.Count == 0 || sessionRowIds.Count > 100)
            return (false, "invalid-roster", new Dictionary<int, CharRow>());
        if (PostgresUp)
        {
            try { return MoveRosterLayoutPostgres(accountId, sessionRowIds, mode, direction, sourceArea, sourceIndex, destinationArea, destinationIndex); }
            catch (Exception ex)
            {
                _log.Write("DIAG roster-layout-save-failed backend=postgres " + ex.Message);
                return (false, "persistence", new Dictionary<int, CharRow>());
            }
        }
        lock (_gate)
        {
            try
            {
                var stored = _file.Characters.Where(c => c.AccountId == accountId).ToList();
                if (stored.Count != sessionRowIds.Count ||
                    !stored.Select(c => c.Id).ToHashSet().SetEquals(sessionRowIds))
                    return (false, "stale-roster", new Dictionary<int, CharRow>());
                var applied = ApplyRosterLayout(stored, sessionRowIds, mode, direction, sourceArea, sourceIndex,
                    destinationArea, destinationIndex);
                if (applied == null) return (false, "rejected", new Dictionary<int, CharRow>());
                var byId = stored.ToDictionary(c => c.Id);
                var updated = new Dictionary<int, CharRow>();
                var allUpdated = new Dictionary<int, CharRow>();
                foreach (var (id, pos) in applied)
                {
                    CharRow row = byId[id];
                    string? state = WithRosterPosition(row.StateJson, pos.Order, pos.Showcase);
                    if (state == null) return (false, "corrupt-state", new Dictionary<int, CharRow>());
                    if (state == row.StateJson) continue;
                    var changed = row with { StateJson = state };
                    updated[id] = changed;
                    allUpdated[id] = changed;
                }
                if (updated.Count > 0)
                {
                    var next = _file.StageRoster();
                    next.Characters = new List<CharRow>(_file.Characters);
                    for (int i = 0; i < next.Characters.Count; i++)
                        if (updated.TryGetValue(next.Characters[i].Id, out var changed) &&
                            next.Characters[i].AccountId == accountId)
                            next.Characters[i] = changed;
                    SaveFile(next);
                }
                return (true, "", allUpdated);
            }
            catch (Exception ex)
            {
                _log.Write("DIAG roster-layout-save-failed backend=file " + ex.Message);
                return (false, "persistence", new Dictionary<int, CharRow>());
            }
        }
    }

    private (bool Ok, string Error, Dictionary<int, CharRow> Updated) MoveRosterLayoutPostgres(
        string accountId, IReadOnlyList<int> sessionRowIds,
        byte mode, byte direction, byte sourceArea, uint sourceIndex,
        byte destinationArea, uint destinationIndex)
    {
        using var connection = new NpgsqlConnection(_cfg.ConnectionString);
        ((DbConnection)(object)connection).Open();
        using var tx = connection.BeginTransaction();
        var stored = new List<CharRow>();
        using (var command = new NpgsqlCommand(
            "SELECT id,account_id,slot,name,state_json FROM characters WHERE account_id=@a ORDER BY slot FOR UPDATE", connection, tx))
        {
            command.Parameters.AddWithValue("a", accountId);
            using var reader = ((DbCommand)(object)command).ExecuteReader(CommandBehavior.Default);
            while (((DbDataReader)(object)reader).Read())
            {
                string state = ((DbDataReader)(object)reader).GetString(4);
                var (level, job) = ParseState(state);
                stored.Add(new CharRow(((DbDataReader)(object)reader).GetInt32(0), accountId,
                    ((DbDataReader)(object)reader).GetInt32(2), ((DbDataReader)(object)reader).GetString(3),
                    level, job, state));
            }
        }
        if (stored.Count != sessionRowIds.Count || !stored.Select(c => c.Id).ToHashSet().SetEquals(sessionRowIds))
        {
            tx.Rollback();
            return (false, "stale-roster", new Dictionary<int, CharRow>());
        }
        var applied = ApplyRosterLayout(stored, sessionRowIds, mode, direction, sourceArea, sourceIndex,
            destinationArea, destinationIndex);
        if (applied == null)
        {
            tx.Rollback();
            return (false, "rejected", new Dictionary<int, CharRow>());
        }
        var byId = stored.ToDictionary(c => c.Id);
        var updated = new Dictionary<int, CharRow>();
        foreach (var (id, pos) in applied)
        {
            CharRow row = byId[id];
            string? state = WithRosterPosition(row.StateJson, pos.Order, pos.Showcase);
            if (state == null)
            {
                tx.Rollback();
                return (false, "corrupt-state", new Dictionary<int, CharRow>());
            }
            if (state == row.StateJson) continue;
            using var write = new NpgsqlCommand(
                "UPDATE characters SET state_json=@next, revision=revision+1 WHERE id=@id AND account_id=@a AND state_json=@previous",
                connection, tx);
            write.Parameters.AddWithValue("next", state);
            write.Parameters.AddWithValue("id", id);
            write.Parameters.AddWithValue("a", accountId);
            write.Parameters.AddWithValue("previous", row.StateJson);
            if (((DbCommand)(object)write).ExecuteNonQuery() != 1)
            {
                tx.Rollback();
                return (false, "stale-row", new Dictionary<int, CharRow>());
            }
            updated[id] = row with { StateJson = state };
        }
        tx.Commit();
        return (true, "", updated);
    }

    private static Dictionary<int, (int Order, int Showcase)>? ApplyRosterLayout(
        IReadOnlyList<CharRow> stored, IReadOnlyList<int> sessionRowIds,
        byte mode, byte direction, byte sourceArea, uint sourceIndex,
        byte destinationArea, uint destinationIndex)
    {
        if (mode > 1 || direction > 1 || sourceArea > 1 || destinationArea > 1) return null;
        if (mode == 1 && (direction != 0 || (sourceArea == 0 && destinationArea == 0))) return null;
        if (sourceArea == 0 && sourceIndex >= sessionRowIds.Count) return null;
        if (destinationArea == 0 && destinationIndex >= sessionRowIds.Count) return null;
        if (sourceArea == 1 && sourceIndex is 0 or > 255) return null;
        if (destinationArea == 1 && destinationIndex is 0 or > 255) return null;
        var positions = RosterPositions(stored, validate: true);
        if (!sessionRowIds.All(positions.ContainsKey)) return null;

        // N2 原总行映射来自当前会话；持久布局可能已被前一次拖动改写。
        var ordinary = sessionRowIds
            .Where(id => positions[id].Showcase == 0)
            .OrderBy(id => positions[id].Order)
            .ThenBy(id => stored.First(c => c.Id == id).Slot)
            .ToList();
        int? Resolve(byte area, uint index)
        {
            if (area == 0)
            {
                if (index >= sessionRowIds.Count) return null;
                int id = sessionRowIds[(int)index];
                if (positions[id].Showcase != 0) return null;
                return id;
            }
            if (index is 0 or > 255) return null;
            var match = positions.Where(p => p.Value.Showcase == (int)index).Select(p => (int?)p.Key).ToList();
            return match.Count == 1 ? match[0] : null;
        }
        int? source = Resolve(sourceArea, sourceIndex);
        if (source is null) return null;
        bool emptyOrdinary = mode == 0 && sourceArea == 1 && destinationArea == 0 &&
            ordinary.Count == 0 && destinationIndex == 0 && direction == 1;
        int? target = emptyOrdinary ? null : Resolve(destinationArea, destinationIndex);
        if (target == source) return null;
        int sourceId = source.Value;
        if (mode == 1)
        {
            if (target is null) return null;
            int otherId = target.Value;
            int oldShowcase = positions[sourceId].Showcase;
            bool targetWasOrdinary = positions[otherId].Showcase == 0;
            positions[sourceId] = positions[sourceId] with { Showcase = positions[otherId].Showcase };
            positions[otherId] = positions[otherId] with { Showcase = oldShowcase };
            if (oldShowcase == 0)
            {
                int index = ordinary.IndexOf(sourceId);
                if (index < 0) return null;
                ordinary[index] = otherId;
            }
            else if (targetWasOrdinary)
            {
                int index = ordinary.IndexOf(otherId);
                if (index < 0) return null;
                ordinary[index] = sourceId;
            }
        }
        else if (destinationArea == 1)
        {
            if (target is not null) return null;
            ordinary.Remove(sourceId);
            positions[sourceId] = positions[sourceId] with { Showcase = checked((int)destinationIndex) };
        }
        else
        {
            ordinary.Remove(sourceId);
            int at;
            if (target is { } destinationId)
            {
                int index = ordinary.IndexOf(destinationId);
                if (index < 0) return null;
                at = index + (direction == 0 ? 1 : 0);
            }
            else at = 0;
            ordinary.Insert(at, sourceId);
            positions[sourceId] = positions[sourceId] with { Showcase = 0 };
        }
        var order = ordinary
            .Concat(positions.Where(p => p.Value.Showcase > 0)
                .OrderBy(p => p.Value.Showcase).Select(p => p.Key))
            .ToList();
        for (int i = 0; i < order.Count; i++)
            positions[order[i]] = positions[order[i]] with { Order = i };
        if (positions.Values.Select(p => p.Order).Distinct().Count() != stored.Count ||
            positions.Values.Where(p => p.Showcase > 0).Select(p => p.Showcase).Distinct().Count() !=
                positions.Values.Count(p => p.Showcase > 0))
            return null;
        return positions;
    }
}
