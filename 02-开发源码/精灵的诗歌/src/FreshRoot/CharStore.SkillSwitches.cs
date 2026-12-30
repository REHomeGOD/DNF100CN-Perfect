#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    private const string SwitchKey="skill_switches";
    private const int SwitchRows=5;

    // C1904（03A74A24、0438A39F）與 N2079（03077C90）同為五列：U16 技能、U8 開關、U8 0。
    // 後面只可能是封包補零。編號 0 是空列。
    internal static SortedDictionary<int,bool>? ReadSkillSwitches(ReadOnlySpan<byte> body)
    {
        if (body.Length is <20 or >32 || body[20..].IndexOfAnyExcept((byte)0)>=0) return null;
        var rows=new SortedDictionary<int,bool>();
        for (int at=0;at<SwitchRows*4;at+=4)
        {
            int id=BinaryPrimitives.ReadUInt16LittleEndian(body[at..]);
            if (id==0) continue;
            if (body[at+2]>1 || !rows.TryAdd(id,body[at+2]==1)) return null;
        }
        return rows;
    }

    internal static byte[] SkillSwitchPacket(IEnumerable<KeyValuePair<int,bool>> rows)
    {
        var body=new byte[SwitchRows*4];
        int at=0;
        foreach (var (id,on) in rows.Take(SwitchRows))
        {
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(at),checked((ushort)id));
            body[at+2]=on ? (byte)1 : (byte)0;
            at+=4;
        }
        return body;
    }

    // 只還原現在仍學會的技能。洗點、轉職後留在存檔的舊列不送。
    internal static SortedDictionary<int,bool> SkillSwitches(CharRow row)
    {
        var result=new SortedDictionary<int,bool>();
        if (!row.StateJson.Contains("\""+SwitchKey+"\"",StringComparison.Ordinal)) return result;
        using var doc=JsonDocument.Parse(row.StateJson);
        if (!doc.RootElement.TryGetProperty(SwitchKey,out var saved) || saved.ValueKind!=JsonValueKind.Object) return result;
        var learned=GetSkills(row);
        foreach (var entry in saved.EnumerateObject())
            if (int.TryParse(entry.Name,out int id) && id is >0 and <=ushort.MaxValue && learned.ContainsKey(id) &&
                entry.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                result[id]=entry.Value.GetBoolean();
        return result;
    }

    internal CharRow? SaveSkillSwitches(CharRow row,ReadOnlySpan<byte> body)
    {
        if (ReadSkillSwitches(body) is not {} next) return null;
        var learned=GetSkills(row);
        if (next.Keys.Any(id=>!learned.ContainsKey(id))) return null;
        if (SkillSwitches(row).SequenceEqual(next)) return row;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (next.Count==0) root.Remove(SwitchKey);
        else
        {
            var saved=new JsonObject();
            foreach (var (id,on) in next) saved[id.ToString()]=on;
            root[SwitchKey]=saved;
        }
        return CommitCharacterState(row,root.ToJsonString());
    }

    internal static string SkillSwitchSelfTest()
    {
        int checks=0;
        var failed=new List<string>();
        void Check(bool ok,string name) { checks++; if(!ok) failed.Add(name); }
        string dir=Path.Combine(Path.GetTempPath(),"skill-switch-selftest-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store=new CharStore(new AppConfig(),new FileLog(dir),dir);
            store.CreateAccount("one","p");
            var row=store.CreateCharacter("one","switch",0,0)!;
            var known=GetSkills(row).Keys.Where(id=>id>0).Order().Take(2).ToArray();
            Check(known.Length==2,"starting-skills");
            var body=SkillSwitchPacket([new(known[0],true),new(known[1],false)]);
            Check(body.Length==20 && body[2]==1 && body[6]==0,"wire");
            var saved=store.SaveSkillSwitches(row,body);
            Check(saved!=null && SkillSwitchPacket(SkillSwitches(saved)).AsSpan().SequenceEqual(body),"round-trip");
            Check(store.SaveSkillSwitches(saved!,[..body,0,0,0,0])==saved,"padding-unchanged");
            Check(store.SaveSkillSwitches(saved!,body.AsSpan(0,19))==null,"short");
            var twice=body.ToArray(); twice[4]=twice[0]; twice[5]=twice[1];
            Check(store.SaveSkillSwitches(saved!,twice)==null,"duplicate");
            var strange=body.ToArray(); strange[0]=0xf0; strange[1]=0xff;
            Check(store.SaveSkillSwitches(saved!,strange)==null,"unlearned");
            var bad=body.ToArray(); bad[2]=2;
            Check(store.SaveSkillSwitches(saved!,bad)==null,"value");
            var cleared=store.SaveSkillSwitches(saved!,new byte[20]);
            Check(cleared!=null && !cleared.StateJson.Contains(SwitchKey),"clear");
            // C332 與 C331 送出空清單相同。
            Check(store.SaveSkillCommands(cleared!,[0])==cleared,"command-reset-empty");
        }
        finally { Directory.Delete(dir,true); }
        return failed.Count==0 ? $"skill-switch-selftest PASS checks={checks}" : "skill-switch-selftest FAIL "+string.Join(",",failed);
    }
}

public sealed partial class GameServer
{
    // 客戶端沒有登記 S1904，存不成就不回包，下次完整同步仍送舊狀態。
    private void HandleSkillSwitches(GameSession s,byte[] body)
    {
        var before=s.Selected;
        if (before==null || DuelChannel(s) || !CurrentPlayer(s) || s.Phase is not ("Town" or "Dungeon")) return;
        var updated=_store.SaveSkillSwitches(before,body);
        if (updated==null) _log.Write($"DIAG skill-switch-rejected id={before.Id} len={body.Length}");
        else if (updated!=before) ApplyTicketRow(s,updated);
    }

    private async Task SendSkillSwitchesAsync(Stream stream,GameSession s)
    {
        if (s.Selected is not {} row || DuelChannel(s)) return;
        var rows=CharStore.SkillSwitches(row);
        if (rows.Count!=0)
            await SendAsync(stream,s,0,2079,CharStore.SkillSwitchPacket(rows),"skill-switches2079");
    }

    // C332 不帶內容。03028140 成功後自行重建指令視窗。
    private async Task ResetSkillCommandsAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        var updated=before!=null && body.AsSpan().IndexOfAnyExcept((byte)0)<0 && !DuelChannel(s) &&
            CurrentPlayer(s) && s.Phase is ("Town" or "Dungeon") ? _store.SaveSkillCommands(before,[0]) : null;
        if (updated!=null && updated!=before) ApplyTicketRow(s,updated);
        await SendAsync(stream,s,1,332,updated==null ? Packets.Fail(250) : Packets.Ack(),
            updated==null ? "skill-command-reset-rejected332" : "skill-command-reset332");
    }
}
