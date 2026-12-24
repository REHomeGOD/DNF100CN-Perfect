using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed class AuthPending
{
	private readonly object _gate = new object();

    private sealed record Entry(string Account, string Mac, DateTimeOffset Expires, SoloLogin.Bridge? Bridge, string Ip = "");
    private readonly List<Entry> entries = new();
    private readonly TimeProvider clock;

    public AuthPending() : this(TimeProvider.System) { }
    internal AuthPending(TimeProvider time) => clock = time;

	public static string NormalizeMac(string? mac)
	{
		if (string.IsNullOrEmpty(mac))
		{
			return "";
		}
		string text = mac.Trim().ToLowerInvariant().Replace(":", "")
			.Replace("-", "")
			.Replace(".", "");
		if (text.Length != 12 || !text.All((char c) => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
		{
			return "";
		}
		return text;
	}

    private void Remove(Entry item)
    {
        entries.Remove(item);
        item.Bridge?.Dispose();
    }

    private void Prune()
    {
        var now = clock.GetUtcNow();
        foreach (var item in entries.Where(x => x.Expires <= now).ToArray()) Remove(item);
    }

    public void Set(string account, string mac) => Set(account, mac, null);

    // Only reached after the original password and device checks. The normal
    // client report and the verified launch use the same one-use login.
    internal void Set(string account, string mac, SoloLogin.Bridge? bridge, string ip = "")
    {
        mac = NormalizeMac(mac);
        if (mac.Length == 0 || string.IsNullOrEmpty(account)) { bridge?.Dispose(); return; }
        Enqueue(account, mac, bridge, ip);
    }

    // An empty key is reserved for a verified local profile. It is never
    // addressable through the legacy device lookup, even with an empty report.
    internal void SetLocalProfile(string account, SoloLogin.Bridge bridge)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        if (string.IsNullOrEmpty(account)) { bridge.Dispose(); return; }
        Enqueue(account, string.Empty, bridge);
    }

    private void Enqueue(string account, string mac, SoloLogin.Bridge? bridge, string ip = "")
    {
        lock (_gate)
        {
            Prune();
            foreach (var old in entries.Where(x => x.Account == account && x.Mac == mac).ToArray()) Remove(old);
            entries.Add(new Entry(account, mac, clock.GetUtcNow().AddMinutes(5), bridge, ip ?? ""));
        }
    }

    public bool TryTake(string mac, out string account) =>
        Take(null, mac ?? "", null, out account, out _);

    internal bool Take(SoloLogin.Client? client, string? report, string? requested,
        out string account, out string mac, string? remoteIp = null, bool ipFallback = false)
    {
        account = mac = "";
        string key = NormalizeMac(report);
        lock (_gate)
        {
            Prune();
            // Resolve the authenticated bridge and its own game first. The game
            // and bridge can see different adapters on the same Windows host.
            var matches = client == null ? new List<Entry>() :
                entries.FindAll(x => x.Bridge?.Owns(client.Value) == true);
            if (matches.Count == 0)
            {
                // Legacy device reports need exactly one verified, unbound login.
                // A different launch on the same device is never a substitute.
                if (key.Length != 0)
                {
                    matches = entries.FindAll(x => x.Mac == key);
                    if (matches.Count != 1 || matches[0].Bridge != null) matches.Clear();
                }
                if (matches.Count == 0)
                {
                    // Remote (cloud) play: the game client can report a
                    // different adapter MAC than the launcher verified, which
                    // left the roster empty despite a verified login. Fall
                    // back to the password-verified source IP, but only when
                    // exactly one account is pending from that IP.
                    string ip = IpOf(remoteIp);
                    if (ip.Length == 0 || (report == null && requested == null && !ipFallback)) return false;
                    var byIp = entries.FindAll(x => x.Bridge == null && x.Mac.Length != 0 && x.Ip == ip);
                    if (byIp.Count == 0 || byIp.Select(x => x.Account).Distinct().Count() != 1) return false;
                    if (requested != null && requested != byIp[0].Account) return false;
                    account = byIp[0].Account;
                    mac = byIp[byIp.Count - 1].Mac;
                    foreach (var used in byIp) Remove(used);
                    return true;
                }
            }
            if (matches.Count != 1) return false;
            var found = matches[0];
            if (found.Mac.Length != 0 && report != null && key != found.Mac) return false;
            if (requested != null && requested != found.Account) return false;
            account = found.Account;
            mac = found.Mac;
            Remove(found);
            return true;
        }
    }

    internal static string SelfTest()
    {
        void Check(bool cond, string name)
        {
            if (!cond) throw new InvalidOperationException("login-selftest FAIL " + name);
        }
        // Roster request without C585 report: IP fallback binds, one-use.
        var p = new AuthPending();
        p.Set("acct", "d8bbc1dc3069", null, "61.0.0.1");
        p.Set("acct", "0a0027000003", null, "61.0.0.1");
        Check(p.Take(null, null, null, out var a1, out _, "61.0.0.1:5000", ipFallback: true) && a1 == "acct", "roster-ip-fallback");
        Check(!p.Take(null, null, null, out _, out _, "61.0.0.1:5001", ipFallback: true), "one-use");
        // Without the explicit roster flag, a bare take never binds by IP.
        var q = new AuthPending();
        q.Set("acct", "d8bbc1dc3069", null, "61.0.0.1");
        Check(!q.Take(null, null, null, out _, out _, "61.0.0.1:5000"), "bare-take-no-ip");
        // Two accounts pending from one IP: ambiguous, refuse.
        var r = new AuthPending();
        r.Set("acct", "d8bbc1dc3069", null, "61.0.0.1");
        r.Set("other", "aabbccddeeff", null, "61.0.0.1");
        Check(!r.Take(null, null, null, out _, out _, "61.0.0.1:5000", ipFallback: true), "ambiguous-ip");
        // Different IP never binds.
        var s = new AuthPending();
        s.Set("acct", "d8bbc1dc3069", null, "61.0.0.1");
        Check(!s.Take(null, null, null, out _, out _, "62.0.0.1:5000", ipFallback: true), "wrong-ip");
        // C585 MAC mismatch still binds by IP (previous fix retained).
        var u = new AuthPending();
        u.Set("acct", "d8bbc1dc3069", null, "61.0.0.1");
        Check(u.Take(null, "112233445566", null, out var a2, out _, "61.0.0.1:5000") && a2 == "acct", "c585-ip-fallback");
        return "login-selftest PASS";
    }

    private static string IpOf(string? remote)
    {
        if (string.IsNullOrEmpty(remote)) return "";
        int idx = remote.LastIndexOf(':');
        return idx > 0 && remote.IndexOf(':') == idx ? remote.Substring(0, idx) : remote;
    }
}
