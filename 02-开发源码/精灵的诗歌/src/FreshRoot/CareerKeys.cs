#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace FreshRoot;

// 登录成功后发给登录器的查询凭证，每个账号同时只有一个，闲置一天失效，不写入磁盘。
// 登录器会按网卡逐一登录，因此重复登录沿用原凭证，不能作废前一次的。
internal sealed class CareerKeys
{
    private static readonly TimeSpan Idle = TimeSpan.FromDays(1);
    private readonly object gate = new();
    private readonly Dictionary<string,(string Account,DateTimeOffset Until)> keys = new(StringComparer.Ordinal);
    private readonly TimeProvider clock;

    internal CareerKeys(TimeProvider? time = null) => clock = time ?? TimeProvider.System;

    internal string Issue(string account)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            foreach (var old in keys.Where(k => k.Value.Until <= now).Select(k => k.Key).ToArray()) keys.Remove(old);
            string key = keys.FirstOrDefault(k => k.Value.Account == account).Key ??
                Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            keys[key] = (account, now + Idle);
            return key;
        }
    }

    internal bool Find(string key, out string account)
    {
        account = "";
        if (key.Length != 32) return false;
        lock (gate)
        {
            var now = clock.GetUtcNow();
            if (!keys.TryGetValue(key, out var found) || found.Until <= now) return false;
            keys[key] = (found.Account, now + Idle);
            account = found.Account;
            return true;
        }
    }

    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal static string SelfTest()
    {
        void Check(bool ok, string name) { if (!ok) throw new InvalidOperationException("career-keys-selftest FAIL " + name); }
        var time = new Clock();
        var all = new CareerKeys(time);
        string a = all.Issue("a"), b = all.Issue("b");
        Check(a.Length == 32 && a != b, "distinct");
        Check(all.Issue("a") == a, "reuse");
        Check(all.Find(a, out var who) && who == "a" && all.Find(b, out who) && who == "b", "owner");
        Check(!all.Find("", out _) && !all.Find(new string('0', 32), out _) && !all.Find(a.ToLowerInvariant() + "0", out _), "unknown");
        time.Now += TimeSpan.FromHours(23);
        Check(all.Find(a, out _), "sliding");
        time.Now += TimeSpan.FromHours(2);
        Check(all.Find(a, out _) && !all.Find(b, out _), "expiry");
        Check(all.Issue("b") != b, "renew");
        return "career-keys-selftest PASS";
    }
}
