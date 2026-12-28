#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// 暗黑武士（職業 9）的連擊排列。C500 上傳、C502 自動排列、N433 還原。
// N433 讀取端 0x143037990：U8 重建旗標、U8 頁數，每頁 U8 頁號、U8 欄數，
// 每欄 U16 起手技能、U8 數量、U16 後續技能。C500 沒有回包處理函式。
internal static class ComboChains
{
    internal const int Job=9, Columns=6, Steps=6;
    internal const string Key="combo_chains";

    // C500：U8 頁號、U8 欄數、六欄（同 N433 的欄格式）、U8 模式。
    internal static bool Read(ReadOnlySpan<byte> body,out byte page,out byte mode,out ushort[][] rows)
    {
        page=mode=0;
        rows=Array.Empty<ushort[]>();
        if (body.Length<3 || body[0]>1 || body[1]!=Columns || body[^1] is not (0 or 2)) return false;
        page=body[0];
        mode=body[^1];
        var rest=body[2..^1];
        var parsed=new ushort[Columns][];
        for (int i=0;i<Columns;i++)
        {
            if (rest.Length<3 || rest[2]>Steps || rest.Length<3+rest[2]*2) return false;
            var row=new ushort[1+rest[2]];
            row[0]=BinaryPrimitives.ReadUInt16LittleEndian(rest);
            for (int n=1;n<row.Length;n++)
                row[n]=BinaryPrimitives.ReadUInt16LittleEndian(rest[(1+n*2)..]);
            if (row.Any(id=>id is 0 or >(ushort)short.MaxValue)) return false;
            parsed[i]=row;
            rest=rest[(3+(row.Length-1)*2)..];
        }
        if (!rest.IsEmpty || parsed.Select(r=>r[0]).Distinct().Count()!=Columns) return false;
        rows=parsed;
        return true;
    }

    internal static byte[] Restore(byte page,ushort[][] rows)
    {
        var body=new List<byte>{0,1,page,(byte)rows.Length};
        foreach (var row in rows)
        {
            Wire.PutU16(body,row[0]);
            body.Add((byte)(row.Length-1));
            foreach (ushort id in row.Skip(1)) Wire.PutU16(body,id);
        }
        return body.ToArray();
    }

    // 起手技能與後續技能都必須仍是已學會的技能，洗點後不會還原失效的招式。
    internal static ushort[][] Learned(ushort[][] rows,ICollection<int> skills) =>
        rows.Where(r=>skills.Contains(r[0]))
            .Select(r=>r.Take(1).Concat(r.Skip(1).Where(id=>skills.Contains(id))).ToArray()).ToArray();
}

public sealed partial class CharStore
{
    private static byte ComboPage(CharRow row) => StyleIndex(row) is 1 ? (byte)1 : (byte)0;

    internal static (byte Page,ushort[][] Rows)? SavedCombos(CharRow row)
    {
        if (row.Job!=ComboChains.Job ||
            !row.StateJson.Contains("\""+ComboChains.Key+"\"",StringComparison.Ordinal)) return null;
        byte page=ComboPage(row);
        if (JsonNode.Parse(row.StateJson)?[ComboChains.Key] is not JsonObject pages ||
            pages[page.ToString()] is not JsonArray saved) return null;
        try
        {
            var rows=saved.Select(r=>r!.AsArray().Select(id=>id!.GetValue<ushort>()).ToArray()).ToArray();
            if (rows.Length>ComboChains.Columns || rows.Any(r=>r.Length is 0 or >ComboChains.Steps+1)) return null;
            rows=ComboChains.Learned(rows,GetSkills(row).Keys);
            return rows.Length==0 ? null : (page,rows);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or NullReferenceException)
        {
            return null;
        }
    }

    internal CharRow? SaveCombos(CharRow row,byte page,ushort[][] rows)
    {
        if (row.Job!=ComboChains.Job || page!=ComboPage(row)) return null;
        var learned=GetSkills(row).Keys;
        if (rows.Any(r=>!learned.Contains(r[0]))) return null;
        rows=ComboChains.Learned(rows,learned);
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (root[ComboChains.Key] is not JsonObject pages)
        {
            if (root.ContainsKey(ComboChains.Key)) return null;
            root[ComboChains.Key]=pages=new JsonObject();
        }
        var saved=new JsonArray(rows.Select(r=>(JsonNode)new JsonArray(
            r.Select(id=>(JsonNode)JsonValue.Create(id)).ToArray())).ToArray());
        string slot=page.ToString();
        if (JsonNode.DeepEquals(pages[slot],saved)) return row;
        pages[slot]=saved;
        return CommitCharacterState(row,root.ToJsonString());
    }
}

public sealed partial class GameServer
{
    private async Task HandleComboChainsAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        bool ready=CurrentPlayer(s) && s.Selected is {Job:ComboChains.Job} && s.Phase is "Town" or "Dungeon";
        if (op==502)
        {
            // 成功後客戶端自行排列，再用 C500 上傳結果；失敗時直接返回。
            bool valid=ready && body.Length==2 && body[0]<=1 && body[1] is 0 or 2;
            await SendAsync(stream,s,1,502,valid ? new byte[]{1} : Packets.Fail(19),
                valid ? "combo-auto502" : "combo-auto-denied502");
            return;
        }
        // 決鬥場另有一套配點，這裡只保存刷圖頁。
        bool parsed=ComboChains.Read(body,out byte page,out byte mode,out var rows);
        var saved=ready && parsed && mode==0 && !DuelChannel(s) ? _store.SaveCombos(s.Selected!,page,rows) : null;
        if (saved!=null && saved!=s.Selected) ApplyTicketRow(s,saved);
        _log.Write($"DIAG combo-save char={s.Selected?.Id} page={page} mode={mode} parsed={parsed} saved={saved!=null}");
    }

    // N2 mode1 與 N19 都會重建技能物件，排列要在本次請求結束前補回。
    // 沒有保存過排列的角色不發 N433，維持客戶端預設。
    private async Task RestoreCombosAsync(Stream stream,GameSession s)
    {
        s.ComboRestorePending=false;
        if (s.Selected is not {} row || CharStore.SavedCombos(row) is not {} saved) return;
        await SendAsync(stream,s,0,433,ComboChains.Restore(saved.Page,saved.Rows),"combo-restore433");
    }

    internal static string ComboSelfTest()
    {
        var checks=new List<(string Name,bool Ok)>();
        var body=new List<byte>{0,6};
        for (ushort i=0;i<6;i++)
        {
            Wire.PutU16(body,(ushort)(118+i));
            body.Add((byte)(i==0 ? 2 : 0));
            if (i==0) { Wire.PutU16(body,46); Wire.PutU16(body,8); }
        }
        body.Add(0);
        byte[] wire=body.ToArray();
        bool ok=ComboChains.Read(wire,out byte page,out byte mode,out var rows);
        checks.Add(("read",ok && wire.Length==25 && page==0 && mode==0 && rows[0].SequenceEqual(new ushort[]{118,46,8})));
        checks.Add(("restore",ComboChains.Restore(0,rows).AsSpan(2).SequenceEqual(wire.AsSpan(0,wire.Length-1))));
        checks.Add(("truncated",!ComboChains.Read(wire.AsSpan(0,wire.Length-2),out _,out _,out _)));
        checks.Add(("tail",!ComboChains.Read(wire.Append((byte)0).ToArray(),out _,out _,out _)));
        var kept=ComboChains.Learned(rows,new HashSet<int>{118,119,46});
        checks.Add(("learned",kept.Length==2 && kept[0].SequenceEqual(new ushort[]{118,46})));

        var state="{\"skills\":[[118,1,0],[119,1,1],[120,1,2],[121,1,3],[122,1,4],[123,1,5],[46,1,6]],\"combo_chains\":{\"0\":[[118,46,8],[119]]}}";
        var row=new CharRow(1,"selftest",0,"selftest",50,9,state);
        var saved=CharStore.SavedCombos(row);
        checks.Add(("stored",saved is {Page:0} v && v.Rows.Length==2 && v.Rows[0].SequenceEqual(new ushort[]{118,46})));
        checks.Add(("other-job",CharStore.SavedCombos(row with {Job=1})==null));
        checks.Add(("no-data",CharStore.SavedCombos(row with {StateJson="{}"})==null));

        checks.Add(("crystal",CrystalChoice.Read(new byte[]{0,3},out _,out byte pick) && pick==3 &&
            CrystalChoice.Read(new byte[]{1,255},out _,out _) && !CrystalChoice.Read(new byte[]{0,6},out _,out _) &&
            !CrystalChoice.Read(new byte[]{2,0},out _,out _)));
        // 真實紀錄：0004000000B0AECDE6
        checks.Add(("follow",ReadFollowTarget(Convert.FromHexString("0004000000B0AECDE6"),out byte region,out string name) &&
            region==0 && name=="爱玩" && FollowFound(0,name,1,22) is {} found &&
            Convert.ToHexString(found)=="010004000000B0AECDE60116"));
        checks.Add(("follow-bad",!ReadFollowTarget(new byte[]{0,0,0,0,0},out _,out _) &&
            !ReadFollowTarget(Convert.FromHexString("0004000000B0AECD"),out _,out _)));
        var failed=checks.Where(c=>!c.Ok).Select(c=>c.Name).ToArray();
        return failed.Length==0 ? $"combo-selftest PASS checks={checks.Count}"
            : "combo-selftest FAIL "+string.Join(",",failed);
    }
}
