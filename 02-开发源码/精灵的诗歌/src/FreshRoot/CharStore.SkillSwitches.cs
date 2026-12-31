#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    private const string SwitchKey="skill_switches";

    // 舊版 C1904 存檔（角色 StateJson、無分頁、整表覆蓋）。新版改存
    // NativeOptions.SkillSeals（GameServer.SkillSeals.cs）；這裡只保留讀取，
    // 供未遷移存檔下發與首次寫入時併入。只還原現在仍學會的技能。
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
            // 舊存檔（無 SkillSeals 欄位）要能讀：NativeOptions 缺欄位回 null、不抛。
            Check(store.ReadNativeOptions("one").Character(row.Id).SkillSeals==null,"old-save-no-field");
            var oldJson=JsonSerializer.Serialize(new NativeGameOptions());
            Check(!oldJson.Contains("SkillSeals"),"null-not-written");
            var legacyParsed=JsonSerializer.Deserialize<NativeGameOptions>(
                "{\"Characters\":{\""+row.Id+"\":{\"Values\":null,\"Bindings\":null}}}");
            Check(legacyParsed!.Character(row.Id).SkillSeals==null,"old-json-loads");
            // C1904 解析：升序、可封印、值 0/1、空尾補零。
            byte[] Body(params (int Id,bool Off)[] rows)
            {
                var body=new byte[SkillSealsCN.Size];
                for (int i=0;i<rows.Length;i++)
                {
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(i*4),(ushort)rows[i].Id);
                    body[i*4+2]=rows[i].Off ? (byte)1 : (byte)0;
                }
                return body;
            }
            Check(SkillSealsCN.CanSeal(0,10) && !SkillSealsCN.CanSeal(0,11),"can-seal-list");
            var read=SkillSealsCN.Read(0,Body((10,true),(36,false)));
            Check(read is {Count:2} && read[10] && !read[36],"read-rows");
            Check(SkillSealsCN.Read(0,Body((36,false),(10,true)))==null,"read-order");
            Check(SkillSealsCN.Read(0,Body((11,true)))==null,"read-unsealable");
            var bad=Body((10,true)); bad[2]=2;
            Check(SkillSealsCN.Read(0,bad)==null,"read-value");
            Check(SkillSealsCN.Read(0,new byte[19])==null,"read-short");
            Check(SkillSealsCN.Read(0,[..Body((10,true)),0,0,0,0]) is {Count:1},"read-padding");
            Check(SkillSealsCN.CanSeal(14,284) && SkillSealsCN.CanSeal(14,285),"can-seal-priest");
            // 新欄位存讀與分頁鍵隔離；重送同值不改版。
            int page=SkillSealsCN.PageKey(row);
            store.SaveSkillSeals(row,page,new Dictionary<int,bool>{{10,true}});
            var saved=store.ReadNativeOptions("one").Character(row.Id).SkillSeals;
            Check(saved is {Count:1} && saved[page|10],"save-round-trip");
            store.SaveSkillSeals(row,page|(1<<16),new Dictionary<int,bool>{{10,false}});
            saved=store.ReadNativeOptions("one").Character(row.Id).SkillSeals;
            Check(saved is {Count:2} && saved[page|10] && !saved[(page|(1<<16))|10],"page-isolation");
            // 落檔後重讀（新 store 實例）仍在。SaveFile 是 debounce，先 flush。
            store.FlushPendingSave();
            var reopened=new CharStore(new AppConfig(),new FileLog(dir),dir);
            Check(reopened.ReadNativeOptions("one").Character(row.Id).SkillSeals is {Count:2},"persist-reload");
            // 舊 skill_switches 首次寫入時併入當前頁。
            var row2=store.CreateCharacter("one","legacy",0,1)!;
            // 新角尚未學會可封印技能，偽造已學 10 號模擬舊存檔。
            var learned=new[]{10};
            {
                var rootNode=JsonNode.Parse(row2.StateJson)!.AsObject();
                rootNode["skills"]=new JsonArray(new JsonArray(10,1,0));
                rootNode[SwitchKey]=new JsonObject{{learned[0].ToString(),true}};
                var legacyRow=row2 with {StateJson=rootNode.ToJsonString()};
                Check(SkillSwitches(legacyRow).GetValueOrDefault(learned[0]),"legacy-read");
                int page2=SkillSealsCN.PageKey(legacyRow);
                store.SaveSkillSeals(legacyRow,page2,new Dictionary<int,bool>{{36,true}});
                var merged=store.ReadNativeOptions("one").Character(row2.Id).SkillSeals;
                Check(merged!=null && merged.GetValueOrDefault(page2|learned[0]) &&
                      merged.GetValueOrDefault(page2|36),"legacy-merged");
            }
            // C332 與 C331 送出空清單相同（原有檢查保留）。
            Check(store.SaveSkillCommands(row,[0])==row,"command-reset-empty");
        }
        finally { Directory.Delete(dir,true); }
        return failed.Count==0 ? $"skill-switch-selftest PASS checks={checks}" : "skill-switch-selftest FAIL "+string.Join(",",failed);
    }
}
