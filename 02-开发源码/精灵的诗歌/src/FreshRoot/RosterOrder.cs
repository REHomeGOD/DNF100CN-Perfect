#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal static ReadOnlySpan<long> GeneralRosterBoxes => [10305479,10306027,10308058,10309766];
    internal const string GeneralRosterDefinition =
        "[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n[minimum level]\n1\n" +
        "[stackable type]\n`[booster]` 0\n[booster info]\n[etc]\n1 2660239 1000 1\n[/etc]\n[/booster info]\n" +
        "[item category]\n`event`\n[/item category]\n[action usable server type]\n`[general server]`\n[/action usable server type]\n";

    // C295 has two namespaces. The ordinary key is an index in the last N2,
    // while favorite slots are one-based, including the empty destinations.
    private sealed record RosterOrder(int[] Ordinary, Dictionary<int,int> Favorites);

    private List<CharRow> DisplayRoster(string account)
    {
        var rows = _file.Characters.Where(c=>c.AccountId==account);
        if (_file.RosterOrders?.GetValueOrDefault(account) is not { } saved)
            return rows.OrderBy(c=>c.Slot).ToList();
        var ranks=saved.Ordinary.Select((id,i)=>(id,i)).ToDictionary(p=>p.id,p=>p.i);
        var fav=saved.Favorites.Values.ToHashSet();
        // A stable sort by rank after slot order is the same as rank, then slot.
        return rows.OrderBy(c=>fav.Contains(c.Id) ? int.MaxValue : ranks.GetValueOrDefault(c.Id,int.MaxValue-1))
            .ThenBy(c=>c.Slot).ToList();
    }

    internal Dictionary<int,byte>? FavoriteSlots(string account)
    {
        lock (_gate)
        {
            if (PostgresUp || _file.RosterOrders?.GetValueOrDefault(account) is not {} layout) return null;
            return layout.Favorites.Where(p=>p.Key>0 && p.Key<=_cfg.RosterSlots)
                .ToDictionary(p=>p.Value,p=>(byte)p.Key);
        }
    }

    private static void RemoveRosterPosition(FileDb next, CharRow row)
    {
        if (next.RosterOrders?.GetValueOrDefault(row.AccountId) is not {} layout) return;
        next.RosterOrders = new(next.RosterOrders);
        next.RosterOrders[row.AccountId]=new(layout.Ordinary.Where(id=>id!=row.Id).ToArray(),
            layout.Favorites.Where(p=>p.Value!=row.Id).ToDictionary(p=>p.Key,p=>p.Value));
    }

    internal bool SaveRosterOrder(string account, IReadOnlyList<CharRow> wire, ReadOnlySpan<byte> body)
    {
        // 00BF81C4 omits the side byte for an exchange. 00BEEBDF and
        // 00BEEDFD distinguish placing after/before a normal cell.
        if (PostgresUp || body.Length is not (11 or 12) || body[0]>1 ||
            body.Length!=12-body[0] || (body[0]==0 && body[1]>1)) return false;
        bool swap=body[0]==1, before=!swap && body[1]!=0;
        var ends=body[^10..];
        if (ends[0]>1 || ends[5]>1) return false;
        bool fromFav=ends[0]!=0, toFav=ends[5]!=0;
        int src=BinaryPrimitives.ReadInt32LittleEndian(ends[1..]);
        int dst=BinaryPrimitives.ReadInt32LittleEndian(ends[6..]);
        if (fromFav && (src<1 || src>_cfg.RosterSlots) ||
            toFav && (dst<1 || dst>_cfg.RosterSlots)) return false;
        lock (_gate)
        {
            var live=DisplayRoster(account);
            if(live.Count==0 || live.Count!=wire.Count || wire.Any(c=>c.AccountId!=account)) return false;
            var liveIds=live.Select(c=>c.Id).ToHashSet();
            if(!liveIds.SetEquals(wire.Select(c=>c.Id))) return false;
            var old=_file.RosterOrders?.GetValueOrDefault(account);
            var fav=old?.Favorites.Where(p=>liveIds.Contains(p.Value)).ToDictionary(p=>p.Key,p=>p.Value) ?? new();
            var normal=live.Where(c=>!fav.ContainsValue(c.Id)).Select(c=>c.Id).ToList();
            int NormalAt(int key) => (uint)key<(uint)wire.Count && normal.Contains(wire[key].Id) ? wire[key].Id : -1;
            int moving=fromFav ? fav.GetValueOrDefault(src,-1) : NormalAt(src);
            int target=toFav ? fav.GetValueOrDefault(dst,-1) : NormalAt(dst);
            if (moving<0 || moving==target) return false;
            if (swap)
            {
                if (target<0) return false;
                int i=normal.IndexOf(moving),j=normal.IndexOf(target);
                if (fromFav) fav[src]=target; else normal[i]=target;
                if (toFav) fav[dst]=moving; else normal[j]=moving;
            }
            else
            {
                if (toFav && target>=0) return false;
                // 00BEFC6D uses zero when the last ordinary character was pinned.
                if (!toFav && target<0 && !(fromFav && normal.Count==0 && dst==0)) return false;
                if (fromFav) fav.Remove(src); else normal.Remove(moving);
                if (toFav) fav[dst]=moving;
                else normal.Insert(target<0 ? 0 : normal.IndexOf(target)+(before?0:1),moving);
            }
            if (normal.Count+fav.Count!=live.Count ||
                normal.Concat(fav.Values).Distinct().Count()!=live.Count) return false;
            var staged=_file.Stage();
            staged.RosterOrders=_file.RosterOrders is null ? new() : new(_file.RosterOrders);
            staged.RosterOrders[account]=new(normal.ToArray(),fav);
            // SaveFile 在替换成功前不会发布 staged。失败沿原有 C295 拒绝分支重发原名单。
            try { SaveFile(staged); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                System.Text.Json.JsonException or System.Security.SecurityException)
            {
                return false;
            }
            return true;
        }
    }
}

public sealed partial class GameServer
{
    private async Task MoveRosterAsync(Stream stream, GameSession s, byte[] body)
    {
        bool list=s.Authed && !string.IsNullOrEmpty(s.Account) && s.Selected==null && s.Phase=="CharacterList";
        bool ok=list && _store.SaveRosterOrder(s.Account!,s.Roster,body);
        // The client rearranges its own view. Keep the wire indexes valid until the next N2.
        await SendAsync(stream,s,1,295,ok?Packets.Ack():Packets.Fail(19),"roster-move");
        if (list && !ok) await SendRosterAsync(stream,s);
    }
}
