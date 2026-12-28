#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// 晶之契約的晶塊選擇。C527 送 U8 來源、U8 選擇（0–5，255 為未選）。
// 回包 0x143189F00 讀 U8（忽略）與 U8 選擇，成敗都會解除介面等待；不回包窗口會一直鎖住。
// N889 0x14318A0A0 讀 U8（忽略）與 U8 選擇，登入後還原。
internal static class CrystalChoice
{
    internal const byte Contract=97, None=byte.MaxValue;
    internal const string Key="crystal_choice";

    internal static bool Read(ReadOnlySpan<byte> body,out byte origin,out byte choice)
    {
        origin=0; choice=None;
        if (body.Length!=2 || body[0]>1 || body[1] is >5 and not None) return false;
        origin=body[0]; choice=body[1];
        return true;
    }
}

public sealed partial class CharStore
{
    internal static byte SavedCrystal(CharRow row)
    {
        if (!row.StateJson.Contains("\""+CrystalChoice.Key+"\"",StringComparison.Ordinal)) return CrystalChoice.None;
        return JsonNode.Parse(row.StateJson)?[CrystalChoice.Key] is JsonValue value &&
            value.TryGetValue(out int choice) && choice is >=0 and <=5 ? (byte)choice : CrystalChoice.None;
    }

    internal bool CrystalContractActive(string account) =>
        PremiumExpirations(account).GetValueOrDefault(CrystalChoice.Contract)>DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    internal CharRow? SaveCrystal(CharRow row,byte choice)
    {
        if (choice==SavedCrystal(row)) return row;
        if (choice!=CrystalChoice.None && !CrystalContractActive(row.AccountId)) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (choice==CrystalChoice.None) root.Remove(CrystalChoice.Key);
        else root[CrystalChoice.Key]=(int)choice;
        return CommitCharacterState(row,root.ToJsonString());
    }
}

public sealed partial class GameServer
{
    private async Task HandleCrystalChoiceAsync(Stream stream,GameSession s,byte[] body)
    {
        bool valid=CrystalChoice.Read(body,out byte origin,out byte choice);
        var saved=valid && CurrentPlayer(s) && s.Selected is {} row && s.Phase is "Town" or "Dungeon"
            ? _store.SaveCrystal(s.Selected!,choice) : null;
        if (saved==null)
        {
            await SendAsync(stream,s,1,527,Packets.Fail(0),"crystal-choice-denied527");
            if (valid && CurrentPlayer(s))
                await ActivityFeedbackAsync(stream,s,"晶之契约 · 契约未生效或角色状态有变化，晶块选择未保存。");
            return;
        }
        if (saved!=s.Selected) ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,527,new byte[]{1,origin,choice},"crystal-choice527");
    }

    // 未選擇過時不發：N889 帶 255 會讓客戶端主動彈出選擇窗。
    private async Task RestoreCrystalChoiceAsync(Stream stream,GameSession s)
    {
        if (s.Selected is not {} row || CharStore.SavedCrystal(row) is not (<=5 and var choice) ||
            !_store.CrystalContractActive(row.AccountId)) return;
        await SendAsync(stream,s,0,889,new byte[]{0,choice},"crystal-restore889");
    }
}
