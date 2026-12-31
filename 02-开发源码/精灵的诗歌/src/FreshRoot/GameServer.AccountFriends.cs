#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Adventure-group friends. Wire layouts checked in DNF.exe:
    // senders C1431 0x183ed32, C1432 0x183e6f1, C1433 0x183e3c1,
    // C1434 0x1840c14, C1435 0x183e2e8, C1675 0x1de8060,
    // C1676 0x1de77d0 (empty); ACK handlers 0x2ffdd40 / 0x2ffd9a0 /
    // 0x2ffe130 / 0x2ffe360 / 0x30298f0 / 0x2ff4cd0; notifications
    // N1364 0x3051b00, N1365 0x30521d0, N1366 0x30519e0,
    // N1690 0x3082010. Strings are u32-length GBK (NativeSocialText),
    // adventure name <=16 bytes, message/memo <=40, group name <=10.
    private sealed record AccountFriendEdit(string Name, byte Group, string Memo,
        string Message, byte Action);

    private static bool ZeroPadding(byte[] body, int at) =>
        at <= body.Length && body.AsSpan(at).IndexOfAnyExcept((byte)0) < 0;

    // A malformed body is answered with a failure ACK, never an
    // exception: the session must survive a bad packet.
    private static bool TryParseAccountFriendEdit(ushort op, byte[] body,
        out AccountFriendEdit edit)
    {
        edit = new("", 0, "", "", 0);
        int at = 0;
        byte action = 0;
        if (op == 1434)
        {
            if (body.Length < 1) return false;
            action = body[at++];
            if (action is not (4 or 5)) return false;
        }
        if (!NativeSocialText.Read(body, ref at, 16, out string name) ||
            string.IsNullOrWhiteSpace(name)) return false;
        string memo = "", message = "";
        byte group = 0;
        switch (op)
        {
            case 1431:
                if (!NativeSocialText.Read(body, ref at, 40, out message) ||
                    at >= body.Length) return false;
                group = body[at++];
                if (!NativeSocialText.Read(body, ref at, 40, out memo)) return false;
                break;
            case 1432:
                if (at >= body.Length) return false;
                group = body[at++];
                if (!NativeSocialText.Read(body, ref at, 40, out memo)) return false;
                break;
            case 1433:
            case 1434:
                break;
            case 1435:
                if (!NativeSocialText.Read(body, ref at, 40, out memo) ||
                    at >= body.Length) return false;
                group = body[at++];
                break;
            default:
                return false;
        }
        if (group > 4 || !ZeroPadding(body, at)) return false;
        edit = new(name.Trim(), group, memo, message, action);
        return true;
    }

    // C1675 is a fixed 61-byte block: 13 unused zero bytes, four icon
    // bytes at 13..16, then four 11-byte NUL-terminated group names.
    private static bool TryParseAccountFriendGroups(byte[] body,
        out CharStore.AccountFriendGroup[] groups)
    {
        groups = [];
        if (body.Length < 61 || !ZeroPadding(body, 61)) return false;
        var parsed = new CharStore.AccountFriendGroup[4];
        for (int i = 0; i < 4; i++)
        {
            var slot = body.AsSpan(17 + 11 * i, 11);
            int length = slot.IndexOf((byte)0);
            if (length < 0) return false;
            int at = 0;
            var field = new byte[4 + length];
            BitConverter.GetBytes(length).CopyTo(field, 0);
            slot[..length].CopyTo(field.AsSpan(4));
            if (!NativeSocialText.Read(field, ref at, 10, out string name)) return false;
            parsed[i] = new(body[13 + i], name);
        }
        groups = parsed;
        return true;
    }

    private static byte[] AccountFriendAck(ushort op, string peerName,
        AccountFriendEdit edit)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((byte)1);
        if (op == 1434) w.Write(edit.Action);
        NativeSocialText.Write(w, peerName, 16);
        if (op is 1431 or 1432)
        {
            w.Write(edit.Group);
            NativeSocialText.Write(w, edit.Memo, 40);
        }
        else if (op == 1435)
        {
            NativeSocialText.Write(w, edit.Memo, 40);
            w.Write(edit.Group);
        }
        return ms.ToArray();
    }

    private byte[] AccountFriendListPacket(string account, long now, GameSession? exclude = null)
    {
        var book = _store.AccountFriendBookFor(account, now);
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((byte)Math.Min(book.Friends.Length, byte.MaxValue));
        foreach (var row in book.Friends.Take(byte.MaxValue))
        {
            var peer = _online.Values
                .Where(p => p != exclude && p.Account == row.Account && CurrentPlayer(p))
                .OrderBy(p => p.Selected!.Id).FirstOrDefault();
            var shown = peer?.Selected ?? row.Character;
            var channel = peer == null ? (Group: (byte)0, Id: (byte)0) : ChannelGroupId(peer);
            w.Write((ushort)(shown?.Id ?? 0));
            w.Write(channel.Group);
            NativeSocialText.Write(w, shown?.Name ?? "", 29);
            w.Write((byte)Math.Clamp(shown?.Level ?? 0, 0, 255));
            w.Write((byte)(shown?.Job ?? 0));
            w.Write(shown == null ? (byte)0 : CharStore.GetGrowType(shown));
            w.Write((ushort)channel.Id);
            NativeSocialText.Write(w, row.AdventureName, 16);
            NativeSocialText.Write(w, row.Memo, 40);
            long offline = peer != null || row.LastSeen <= 0 ? 0
                : Math.Clamp(now - row.LastSeen, 0, uint.MaxValue);
            w.Write((uint)offline);
            w.Write(peer == null ? (byte)1 : (byte)0);
            w.Write(row.Group);
            w.Write((byte)0);
            w.Write(0);
        }
        return ms.ToArray();
    }

    private byte[] AccountFriendRequestsPacket(string account, long now)
    {
        var book = _store.AccountFriendBookFor(account, now);
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((byte)Math.Min(book.Requests.Length, byte.MaxValue));
        foreach (var row in book.Requests.Take(byte.MaxValue))
        {
            w.Write(row.Sent ? (byte)1 : (byte)0);
            NativeSocialText.Write(w, row.AdventureName, 16);
            NativeSocialText.Write(w, row.Message, 40);
            w.Write((uint)Math.Clamp(row.Expires, 0, uint.MaxValue));
        }
        return ms.ToArray();
    }

    private byte[] AccountFriendGroupsPacket(string account, long now)
    {
        var book = _store.AccountFriendBookFor(account, now);
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        foreach (var group in book.Groups)
        {
            w.Write(group.Icon);
            NativeSocialText.Write(w, group.Name, 10);
        }
        return ms.ToArray();
    }

    private static byte[] AccountFriendRemovedPacket(string adventureName)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        NativeSocialText.Write(w, adventureName, 16);
        return ms.ToArray();
    }

    private async Task SendAccountFriendBookAsync(Stream stream, GameSession s,
        bool groups)
    {
        if (!CurrentPlayer(s)) return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (groups)
            await SendAsync(stream, s, 0, 1690,
                AccountFriendGroupsPacket(s.Account!, now), "account-friend-groups1690");
        await SendAsync(stream, s, 0, 1364,
            AccountFriendListPacket(s.Account!, now), "account-friend-list1364");
        await SendAsync(stream, s, 0, 1365,
            AccountFriendRequestsPacket(s.Account!, now), "account-friend-requests1365");
    }

    private async Task RefreshAccountFriendPeerAsync(string peerAccount,
        ushort removedOp, string removedName, GameSession? exclude = null)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var peer in _online.Values
                     .Where(p => p.Account == peerAccount && CurrentPlayer(p))
                     .Distinct().ToArray())
        {
            if (removedOp == 1366)
                await SendToSessionAsync(peer, 0, 1366,
                    AccountFriendRemovedPacket(removedName), "account-friend-removed1366");
            else
            {
                await SendToSessionAsync(peer, 0, 1364,
                    AccountFriendListPacket(peerAccount, now, exclude), "account-friend-peer1364");
                await SendToSessionAsync(peer, 0, 1365,
                    AccountFriendRequestsPacket(peerAccount, now), "account-friend-peer1365");
            }
        }
    }

    private async Task EditAccountFriendsAsync(Stream stream, GameSession s,
        ushort op, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Selected == null) return;
        if (op == 1675)
        {
            bool ok = TryParseAccountFriendGroups(body, out var groups) &&
                _store.SetAccountFriendGroups(s.Account!, groups);
            // The ACK1675 handler only reports error 0x9f.
            await SendAsync(stream, s, 1, op,
                ok ? new byte[] { 1 } : Packets.Fail(159), "account-friend-groups-ack1675");
            if (ok) await SendAccountFriendBookAsync(stream, s, groups: true);
            return;
        }
        if (!TryParseAccountFriendEdit(op, body, out var edit))
        {
            await SendAsync(stream, s, 1, op, Packets.Fail(3), "account-friend-invalid");
            return;
        }
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        ushort error = _store.EditAccountFriend(s.Account!, op, edit.Name, edit.Group,
            edit.Memo, edit.Message, edit.Action, now,
            out string peerAccount, out string peerName, out string ownerName);
        if (error != 0)
        {
            await SendAsync(stream, s, 1, op, Packets.Fail((byte)error),
                "account-friend-rejected");
            return;
        }
        await SendAsync(stream, s, 1, op, AccountFriendAck(op, peerName, edit),
            "account-friend-ack");
        if (op == 1433)
        {
            await SendAsync(stream, s, 0, 1366,
                AccountFriendRemovedPacket(peerName), "account-friend-removed1366");
            await RefreshAccountFriendPeerAsync(peerAccount, 1366, ownerName);
        }
        else if (op != 1435)
        {
            await SendAccountFriendBookAsync(stream, s, groups: false);
            await RefreshAccountFriendPeerAsync(peerAccount, 0, "");
        }
    }

    // Login: show the list and any requests that arrived while away,
    // then refresh every online friend's list with this channel.
    private async Task AccountFriendLoginAsync(Stream stream, GameSession s)
    {
        if (!CurrentPlayer(s) || s.Selected == null) return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        _store.NoteAccountFriendPresence(s.Account!, s.Selected.Id, now);
        await SendAccountFriendBookAsync(stream, s, groups: false);
        await NotifyAccountFriendPresenceAsync(s);
    }

    private async Task NotifyAccountFriendPresenceAsync(GameSession s, bool online = true)
    {
        if (s.Selected == null || string.IsNullOrEmpty(s.Account)) return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        _store.NoteAccountFriendPresence(s.Account!, s.Selected.Id, now);
        foreach (string friend in _store.AccountFriendAccounts(s.Account, now))
            await RefreshAccountFriendPeerAsync(friend, 0, "", online ? null : s);
    }

    internal static string AccountFriendPacketSelfTest()
    {
        int checks = 0;
        var failed = new List<string>();
        void Check(bool ok, string name) { checks++; if (!ok) failed.Add(name); }

        byte[] Body(Action<BinaryWriter> write)
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            write(w);
            return ms.ToArray();
        }
        var apply = Body(w =>
        {
            NativeSocialText.Write(w, "BetaTeam", 16);
            NativeSocialText.Write(w, "hello", 40);
            w.Write((byte)2);
            NativeSocialText.Write(w, "memo", 40);
        });
        Check(TryParseAccountFriendEdit(1431, apply, out var parsed) &&
            parsed.Name == "BetaTeam" && parsed.Message == "hello" &&
            parsed.Group == 2 && parsed.Memo == "memo", "parse-apply");
        Check(TryParseAccountFriendEdit(1434,
            Body(w => { w.Write((byte)4); NativeSocialText.Write(w, "BetaTeam", 16); }),
            out var refuse) && refuse.Action == 4, "parse-refuse");
        // Bad packets parse as failure, they do not throw.
        Check(!TryParseAccountFriendEdit(1431, [], out _), "bad-empty");
        Check(!TryParseAccountFriendEdit(1431, [9, 9, 9], out _), "bad-short");
        Check(!TryParseAccountFriendEdit(1431,
            Body(w => { w.Write(999); w.Write(new byte[8]); }), out _), "bad-name-length");
        Check(!TryParseAccountFriendEdit(1434,
            Body(w => { w.Write((byte)9); NativeSocialText.Write(w, "BetaTeam", 16); }),
            out _), "bad-action");
        var padded = apply.Concat(new byte[] { 0, 0, 0 }).ToArray();
        Check(TryParseAccountFriendEdit(1431, padded, out _), "zero-padding-ok");
        var dirty = apply.Concat(new byte[] { 1 }).ToArray();
        Check(!TryParseAccountFriendEdit(1431, dirty, out _), "dirty-trailing-rejected");

        var groupBody = new byte[61];
        for (int i = 0; i < 4; i++)
        {
            groupBody[13 + i] = (byte)(i + 1);
            var name = System.Text.Encoding.GetEncoding(54936).GetBytes("g" + i);
            name.CopyTo(groupBody, 17 + 11 * i);
        }
        Check(TryParseAccountFriendGroups(groupBody, out var groups) &&
            groups[3].Icon == 4 && groups[3].Name == "g3", "parse-groups");
        Check(!TryParseAccountFriendGroups(new byte[60], out _), "bad-groups-short");
        Check(TryParseAccountFriendGroups(new byte[61], out _), "empty-groups-ok");

        var ack = AccountFriendAck(1431, "BetaTeam", parsed);
        int at = 1;
        Check(ack[0] == 1 && NativeSocialText.Read(ack, ref at, 16, out string ackName) &&
            ackName == "BetaTeam" && ack[at] == 2, "ack-layout");
        return failed.Count == 0
            ? $"account-friend-packet-selftest PASS checks={checks}"
            : $"account-friend-packet-selftest FAIL checks={checks} failed={string.Join(",", failed)}";
    }
}
