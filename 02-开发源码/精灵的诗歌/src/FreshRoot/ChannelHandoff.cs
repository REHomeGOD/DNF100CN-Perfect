using System;
using System.Collections.Generic;

namespace FreshRoot;

// Local profiles carry no adapter key. A switch belongs to the same game
// process instance and IP for 30s. Legacy logins still require their MAC.
public sealed class ChannelHandoff
{
    private sealed record Ticket(string Account, string Mac, string Ip, DateTimeOffset Expires,
        SoloLogin.Client? Owner, int[]? RosterIds);
    private readonly List<Ticket> tickets = new();
    private readonly FileLog? log;

    public ChannelHandoff(FileLog? log = null) => this.log = log;

    public void Grant(string account, string mac, string remoteIp) => Grant(account, mac, remoteIp, null);

    internal void Grant(string account, string mac, string remoteIp, SoloLogin.Client? owner,
        IReadOnlyList<CharRow>? roster = null)
    {
        bool local = mac == string.Empty && owner.HasValue;
        mac = local ? string.Empty : AuthPending.NormalizeMac(mac);
        string ip = IpOf(remoteIp);
        if ((!local && mac.Length == 0) || string.IsNullOrEmpty(account) || ip.Length == 0) return;

        // 只保留客户端上次收到的 N2 序号和角色 ID，不携带旧角色资料或属性。
        int[]? ids = null;
        if (roster != null)
        {
            ids = new int[roster.Count];
            for (int i = 0; i < roster.Count; i++)
            {
                if (roster[i].AccountId != account) return;
                ids[i] = roster[i].Id;
            }
        }
        lock (tickets)
        {
            var now = DateTimeOffset.UtcNow;
            tickets.RemoveAll(t => t.Expires <= now ||
                (t.Account == account && t.Mac == mac && (!local || t.Owner == owner)));
            tickets.Add(new Ticket(account, mac, ip, now.AddSeconds(30), owner, ids));
        }
    }

    public bool TryTake(string mac, string remoteIp, out string account) => TryTake(mac, remoteIp, null, out account);

    internal bool TryTake(string mac, string remoteIp, SoloLogin.Client? owner, out string account)
        => TryTake(mac, remoteIp, owner, out account, out _);

    internal bool TryTake(string mac, string remoteIp, SoloLogin.Client? owner, out string account, out int[]? rosterIds)
    {
        account = "";
        rosterIds = null;
        mac = AuthPending.NormalizeMac(mac);
        return mac.Length != 0 && Consume(mac, remoteIp, owner, null, out account, out rosterIds);
    }

    internal bool TryTakeLocal(string remoteIp, SoloLogin.Client? owner, out string account)
        => TryTakeLocal(remoteIp, owner, null, out account, out _);

    internal bool TryTakeLocal(string remoteIp, SoloLogin.Client? owner, string? requested,
        out string account, out int[]? rosterIds)
    {
        account = "";
        rosterIds = null;
        return owner.HasValue && Consume(string.Empty, remoteIp, owner, requested, out account, out rosterIds);
    }

    private bool Consume(string mac, string remoteIp, SoloLogin.Client? owner, string? requested,
        out string account, out int[]? rosterIds)
    {
        account = "";
        rosterIds = null;
        string ip = IpOf(remoteIp);
        if (ip.Length == 0) return false;
        lock (tickets)
        {
            var now = DateTimeOffset.UtcNow;
            tickets.RemoveAll(t => t.Expires <= now);
            var matches = tickets.FindAll(t => t.Mac == mac && t.Ip == ip && t.Owner == owner);
            if (matches.Count != 1)
            {
                if (matches.Count > 1) log?.Write("channel-handoff ambiguous, login again");
                return false;
            }
            var match = matches[0];
            // C1 明示的账号只用于复核。不得用它消除多张票的歧义，错号不耗票。
            if (requested != null && match.Account != requested) return false;
            account = match.Account;
            rosterIds = match.RosterIds;
            tickets.Remove(match);
            return true;
        }
    }

	private static string IpOf(string? remote)
	{
		if (string.IsNullOrEmpty(remote))
		{
			return "";
		}
		int idx = remote.LastIndexOf(':');
		if (idx > 0)
		{
			return remote.Substring(0, idx);
		}
		return remote;
	}
}
