#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FreshRoot;

// A live shop belongs to one town session. The offline workshop is separate.
public sealed record NativeDisassemblyShop(int Owner, uint Town, uint Area, byte[] Title, uint Fee, ushort X, ushort Y)
{
    // B 的 ExpertJobs 以 state_json.expert_job 保存；job 3（分解师）含 machine_level / durability。
    public static uint Durability(CharRow row) =>
        ExpertJobs.Current(row) == 3
            ? (uint)Math.Max(0, ExpertJobs.State(row)?["durability"]?.GetValue<int>() ?? 0)
            : 0;
    static byte Rank(CharRow row) =>
        (byte)Math.Clamp((ExpertJobs.State(row)?["machine_level"]?.GetValue<int>() ?? 1) - 1, 0, 255);
    public bool Visible(GameSession s) =>
        s.Selected is { } row && row.Id == Owner && s.Phase == "Town" &&
        s.Town == Town && s.Area == Area && Durability(row) > 0;
    public static NativeDisassemblyShop? Parse(GameSession s, byte[] b)
    {
        if (s.Selected == null || b.Length is < 15 or > 270 || b[0] != 0 ||
            BitConverter.ToUInt32(b, 1) != b.Length - 15 || Durability(s.Selected) == 0) return null;
        int at = b.Length - 10;
        var title = b[5..at];
        if (Encoding.GetEncoding(54936).GetString(title).Any(char.IsControl)) return null;
        uint fee = BitConverter.ToUInt32(b, at);
        if (fee > 10000) return null;
        return new(s.Selected.Id, s.Town, s.Area, title, fee, BitConverter.ToUInt16(b, at + 4), BitConverter.ToUInt16(b, at + 6));
    }
    public byte[] Opened(CharRow row)
    {
        var w = new List<byte> { 0 }; Wire.PutU16(w, (ushort)Owner);
        Wire.PutU32(w, (uint)Title.Length); w.AddRange(Title);
        Wire.PutU32(w, Fee); Wire.PutU32(w, Rank(row)); Wire.PutU16(w, X); Wire.PutU16(w, Y);
        Wire.PutU32(w, Durability(row)); w.Add(0); return w.ToArray();
    }
    public byte[] Entered(CharRow row, bool self)
    {
        var w = new List<byte> { 1, 0, Rank(row) };
        Wire.PutU32(w, Durability(row)); Wire.PutU32(w, self ? 0 : Fee); return w.ToArray();
    }
}

public sealed partial class GameServer
{
    private async Task NotifyShopAsync(Stream stream, GameSession s, ushort op, byte[] data)
    {
        await SendAsync(stream, s, 0, op, data, "native-shop" + op);
        foreach (var peer in _online.Values.Distinct().Where(p => SharesTown(s, p)))
            await SendToSessionAsync(peer, 0, op, data, "peer-shop" + op);
    }

    private async Task CloseNativeShopAsync(Stream stream, GameSession s)
    {
        s.DisassemblyShop = null; s.VisitingMachine = null;
        await NotifyShopAsync(stream, s, 526, BitConverter.GetBytes((ushort)(s.Selected?.Id ?? 0)));
    }

    // C590 开启分解机商店 / C591 进入他人商店 / C592 关闭或离开。
    private async Task HandleNativeShopAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        if (CurrentPlayer(s) && s.Phase == "Town")
        {
            if (op == 592 && body.Length == 0)
            {
                if (s.DisassemblyShop != null) await CloseNativeShopAsync(stream, s);
                else
                {
                    s.VisitingMachine = null;
                    await SendAsync(stream, s, 0, 526, BitConverter.GetBytes((ushort)(s.Selected?.Id ?? 0)), "shop-idle526");
                }
                return;
            }
            if (op == 590 && NativeDisassemblyShop.Parse(s, body) is { } created && s.Selected != null)
            {
                s.VisitingMachine = null; s.DisassemblyShop = created;
                await SendAsync(stream, s, 1, 590, new byte[] { 1 }, "shop-open590");
                await NotifyShopAsync(stream, s, 525, created.Opened(s.Selected));
                _log.Write($"DIAG shop-open owner={created.Owner} fee={created.Fee} town={s.Town}/{s.Area}");
                return;
            }
            if (op == 591 && body.Length == 2 && _online.TryGetValue(BitConverter.ToUInt16(body), out var owner) &&
                owner.DisassemblyShop is { } shop && shop.Visible(owner) && (s == owner || SharesTown(s, owner)))
            {
                s.VisitingMachine = shop;
                await SendAsync(stream, s, 1, 591, shop.Entered(owner.Selected!, s == owner), "shop-enter591");
                return;
            }
        }
        _log.Write($"DIAG shop-rejected op={op} phase={s.Phase} len={body.Length} kind={body.FirstOrDefault()}");
        await SendAsync(stream, s, 1, op, Packets.Fail(20), "shop-denied" + op);
    }
}
