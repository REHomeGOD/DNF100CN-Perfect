#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static class JoannGoldJar
{
    internal const long Item = 10001558;
    private const int Weight = 100_000;

    // stackable/10001001/10001558.stk [int data]，保留 238 个原始三元组和原顺序。
    // 0 表示金币。相同金额在原表有多个区间，不能合并后等概率抽金额。
    private static ReadOnlySpan<int> Rows =>
    [
        0, 6071, 20000, 0, 146, 30000, 0, 146, 40000, 0, 26, 370000,
        0, 146, 50000, 0, 8, 880000, 0, 307, 60000, 0, 307, 70000,
        0, 146, 30000, 0, 6071, 20000, 0, 146, 30000, 0, 307, 80000,
        0, 307, 90000, 0, 307, 60000, 0, 307, 100000, 0, 3, 990000,
        0, 6071, 20000, 0, 146, 30000, 0, 90, 110000, 0, 8, 880000,
        0, 90, 220000, 0, 146, 30000, 0, 90, 120000, 0, 146, 30000,
        0, 90, 130000, 0, 90, 140000, 0, 90, 150000, 0, 6071, 20000,
        0, 8, 880000, 0, 26, 370000, 0, 90, 160000, 0, 26, 390000,
        0, 307, 60000, 0, 146, 30000, 0, 6071, 20000, 0, 90, 170000,
        0, 146, 30000, 0, 90, 180000, 0, 90, 190000, 0, 6071, 20000,
        0, 90, 200000, 0, 3, 990000, 0, 90, 220000, 0, 26, 470000,
        0, 8, 900000, 0, 146, 30000, 0, 8, 880000, 0, 146, 30000,
        0, 90, 210000, 0, 90, 220000, 0, 90, 230000, 0, 6071, 20000,
        0, 90, 240000, 0, 146, 40000, 0, 90, 250000, 0, 90, 220000,
        0, 90, 260000, 0, 26, 390000, 0, 6071, 20000, 0, 90, 220000,
        0, 90, 270000, 0, 146, 30000, 0, 90, 280000, 0, 3, 990000,
        0, 146, 30000, 0, 6071, 20000, 0, 90, 290000, 0, 26, 370000,
        0, 8, 880000, 0, 90, 300000, 0, 146, 30000, 0, 90, 310000,
        0, 307, 60000, 0, 6071, 20000, 0, 90, 170000, 0, 26, 370000,
        0, 146, 40000, 0, 26, 470000, 0, 90, 220000, 0, 6071, 20000,
        0, 26, 320000, 0, 26, 330000, 0, 146, 30000, 0, 26, 340000,
        0, 26, 390000, 0, 8, 900000, 0, 26, 350000, 0, 6071, 20000,
        0, 3, 990000, 0, 26, 360000, 0, 26, 370000, 0, 26, 390000,
        0, 26, 370000, 0, 146, 40000, 0, 8, 880000, 0, 6071, 20000,
        0, 26, 380000, 0, 146, 30000, 0, 26, 390000, 0, 26, 400000,
        0, 26, 410000, 0, 26, 470000, 0, 307, 60000, 0, 26, 420000,
        0, 26, 430000, 0, 90, 170000, 0, 146, 40000, 0, 8, 880000,
        0, 26, 390000, 0, 146, 30000, 0, 26, 430000, 0, 26, 370000,
        0, 26, 440000, 0, 26, 450000, 0, 26, 460000, 0, 146, 40000,
        0, 3, 990000, 0, 3, 1000000, 0, 26, 470000, 0, 146, 40000,
        0, 26, 480000, 0, 26, 490000, 0, 26, 500000, 0, 26, 510000,
        0, 146, 30000, 0, 8, 900000, 0, 26, 520000, 0, 26, 530000,
        0, 90, 170000, 0, 307, 60000, 0, 8, 620000, 0, 8, 880000,
        0, 146, 40000, 0, 26, 430000, 0, 26, 540000, 0, 26, 550000,
        0, 3, 990000, 0, 26, 560000, 0, 26, 570000, 0, 26, 390000,
        0, 3, 1000000, 0, 26, 580000, 0, 146, 30000, 0, 26, 590000,
        0, 26, 470000, 0, 26, 430000, 0, 26, 600000, 0, 8, 880000,
        0, 146, 40000, 0, 8, 610000, 0, 8, 620000, 0, 146, 40000,
        0, 8, 630000, 0, 3, 1000000, 0, 8, 620000, 0, 8, 640000,
        0, 26, 430000, 0, 146, 30000, 0, 8, 650000, 0, 3, 990000,
        0, 8, 660000, 0, 8, 670000, 0, 90, 170000, 0, 307, 60000,
        0, 146, 40000, 0, 8, 680000, 0, 8, 900000, 0, 8, 620000,
        0, 8, 690000, 0, 3, 1000000, 0, 8, 700000, 0, 8, 710000,
        0, 8, 880000, 0, 3, 1000000, 0, 8, 720000, 0, 146, 30000,
        0, 90, 170000, 0, 146, 40000, 0, 3, 990000, 0, 8, 730000,
        0, 8, 740000, 0, 26, 430000, 0, 8, 880000, 0, 8, 900000,
        0, 8, 620000, 0, 8, 750000, 0, 8, 760000, 0, 8, 770000,
        0, 307, 60000, 0, 8, 780000, 0, 8, 790000, 0, 3, 1000000,
        0, 146, 40000, 0, 146, 30000, 0, 8, 800000, 0, 8, 620000,
        0, 8, 810000, 0, 3, 990000, 0, 146, 30000, 0, 8, 820000,
        0, 8, 830000, 0, 26, 430000, 0, 8, 880000, 0, 3, 980000,
        0, 146, 30000, 0, 8, 840000, 0, 26, 430000, 0, 8, 850000,
        0, 8, 620000, 0, 8, 860000, 0, 146, 40000, 0, 90, 170000,
        0, 8, 870000, 0, 3, 1000000, 0, 8, 620000, 0, 3, 990000,
        0, 146, 30000, 0, 8, 880000, 0, 8, 890000, 0, 307, 60000,
        0, 8, 900000, 0, 3, 910000, 0, 8, 880000, 0, 3, 920000,
        0, 3, 930000, 0, 3, 940000, 0, 146, 40000, 0, 3, 950000,
        0, 146, 30000, 0, 3, 960000, 0, 8, 900000, 0, 3, 970000,
        0, 90, 170000, 0, 3, 980000, 0, 3, 990000, 0, 8, 900000,
        0, 3, 1000000, 0, 6238, 10000,
    ];

    internal static int Draw()
    {
        int pick = RandomNumberGenerator.GetInt32(Weight);
        var rows = Rows;
        for (int i = 0; i < rows.Length; i += 3)
        {
            pick -= rows[i + 1];
            if (pick < 0) return rows[i] == 0 ? rows[i + 2] : 0;
        }
        return 0;
    }
}

public sealed partial class CharStore
{
    internal CharRow? OpenJoannGoldJar(CharRow row, ushort slot, out int award, out bool overLimit)
    {
        award = 0;
        overLimit = false;
        if (row.Level < 1 || !AllowedBagPosition(row, JoannGoldJar.Item, slot)) return null;
        var started = DateTimeOffset.UtcNow;
        var root = PrepareBagRemoval(row, [(0u, slot, JoannGoldJar.Item, 1L)], out var bag);
        if (root == null) return null;
        int balance = GetGold(row);
        if (root.ContainsKey("gold") &&
            (root["gold"] is not JsonValue value || !value.TryGetValue<int>(out int actual) || actual != balance))
            return null;

        int amount = JoannGoldJar.Draw();
        if (amount <= 0) return null;
        // 不缩减原表范围，不截断奖励，也不在一次请求里重抽。
        if (amount > NativeWalletLimit(row.Level) - balance)
        {
            overLimit = true;
            return null;
        }
        root["gold"] = balance + amount;
        string inputJson = root.ToJsonString(); string writtenJson = WithInventory(inputJson, bag); if (ReferenceEquals(inputJson, writtenJson)) return null; string next = writtenJson;
        var candidate = row with { StateJson = next };
        if (GetGold(candidate) != balance + amount ||
            !GetInventory(candidate).OrderBy(i => i.Slot).SequenceEqual(bag.OrderBy(i => i.Slot)))
            return null;
        var saved = CommitCharacterState(row, next);
        if (saved != null) award = amount;
        return saved;
    }
}

public sealed partial class GameServer
{
    private async Task OpenJoannGoldJarAsync(Stream stream, GameSession s, ushort slot, byte[]? use)
    {
        int award = 0;
        bool overLimit = false;
        var saved = CurrentPlayer(s) && s.Phase == "Town" && s.Selected is {} row &&
            SupplyAvailable(s, JoannGoldJar.Item)
            ? _store.OpenJoannGoldJar(row, slot, out award, out overLimit) : null;
        if (saved == null)
        {
            await SendAsync(stream, s, 1, (ushort)(use == null ? 27 : 44), Packets.Fail(20), "joann-jar-rejected");
            if (CurrentPlayer(s))
                await ActivityFeedbackAsync(stream, s, overLimit
                    ? "金币空间不足，黄金罐已保留。请先存放部分金币。"
                    : "黄金罐未开启，请在城镇检查道具位置和道具锁。");
            return;
        }
        ApplyTicketRow(s, saved);
        if (use == null)
        {
            // C27 的奖励行给出本次获得量，随后 N14 用实际钱包总额刷新。
            var ack = new List<byte> { 1 };
            Wire.PutU16(ack, slot);
            ack.AddRange(Packets.GoldWallet14((uint)award).AsSpan(3).ToArray());
            Wire.PutU32(ack, 0);
            await SendAsync(stream, s, 1, 27, ack.ToArray(), "joann-jar27");
        }
        else await SendGrowthUseAckAsync(stream, s, slot, JoannGoldJar.Item, use);
        await SendGrowthSupplyAsync(stream, s, slot, JoannGoldJar.Item);
        await SendAsync(stream, s, 0, 14, Packets.GoldWallet14((uint)CharStore.GetGold(saved)), "joann-gold14");
        await ActivityFeedbackAsync(stream, s, $"乔安的黄金罐已开启，获得 {award:N0} 金币。");
    }
}

