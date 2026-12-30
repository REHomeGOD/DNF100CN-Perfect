#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

// PcRoom tier belongs to the local launcher. Black diamond is always on for
// every character and never expires: no switch file, missing file or broken
// file can turn it off (type 56 is sent with uint.MaxValue remaining).
internal readonly record struct SoloPerks(int PcRoom, bool BlackDiamond)
{
    public static readonly SoloPerks Legacy = new(2, true);
    // 0.8.12 stored the two QQ reward grades as 1 (A) and 2 (S).
    // The independent room identity has no QQ reward grade.
    public bool HasRoom => PcRoom is 1 or 2 or 3;
    public bool HasRewardGrade => PcRoom is 1 or 2;
    public bool Epic => PcRoom == 2;
    public byte RoomType => PcRoom switch { 2 => 128, 1 => 129, _ => 0 };
    public long LoginItem => PcRoom switch { 2 => 490007905, 1 => 490007906, _ => 0 };

    public static SoloPerks Read(string stateDir)
    {
        try
        {
            string file = Path.Combine(Directory.GetParent(Path.GetFullPath(stateDir))!.FullName, "solo-perks.json");
            if ((File.GetAttributes(file) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) return Legacy;
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is < 2 or > 4096) return Legacy;
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Legacy;
            int count = 0;
            foreach (var field in root.EnumerateObject()) ++count;
            // blackDiamond in the file is ignored on purpose: always on.
            if (count is <2 or >3 || !root.TryGetProperty("version",out var version) || version.ValueKind!=JsonValueKind.Number ||
                !version.TryGetInt32(out int v) || v!=1 ||
                !root.TryGetProperty("pcRoom",out var room) || room.ValueKind!=JsonValueKind.Number ||
                !room.TryGetInt32(out int tier) || tier is <0 or >3) return Legacy;
            return new(tier,true);
        }
        catch (FileNotFoundException) { return Legacy; }
        catch (DirectoryNotFoundException) { return Legacy; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return Legacy; }
    }
    internal static string SelfTest()
    {
        static void Check(bool ok,string name)
        { if(!ok)throw new InvalidOperationException("perks-selftest FAIL "+name); }
        Check(Legacy.BlackDiamond && Legacy.PcRoom==2,"legacy-on");
        RaidPcRoomCard.SelfTest();
        string root=Path.Combine(Path.GetTempPath(),"perks-selftest-"+Guid.NewGuid().ToString("N"));
        string state=Path.Combine(root,"state");
        Directory.CreateDirectory(state);
        try
        {
            Check(Read(state).BlackDiamond,"missing-file-on");
            File.WriteAllText(Path.Combine(root,"solo-perks.json"),
                "{\"version\":1,\"pcRoom\":1,\"blackDiamond\":false}");
            var off=Read(state);
            Check(off.BlackDiamond && off.PcRoom==1,"file-off-still-on");
            File.WriteAllText(Path.Combine(root,"solo-perks.json"),"not json");
            Check(Read(state).BlackDiamond,"broken-file-on");
            Check(SettlementCardRound.PaidCost==0,"paid-card-free");
            for(int i=0;i<4;i++)
                Check(GameServer.LinkedPaidIndex(i,false,false,false)==i,"linked-same-index-"+i);
            Check(GameServer.LinkedPaidIndex(0,true,false,false)==-1,"linked-no-duplicate");
            Check(GameServer.LinkedPaidIndex(1,false,true,false)==-1,"linked-no-paid-row");
            Check(GameServer.LinkedPaidIndex(2,false,false,true)==-1,"linked-slot-taken");
            Check(GameServer.LinkedPaidIndex(-1,false,false,false)==-1,"linked-bad-index-neg");
            Check(GameServer.LinkedPaidIndex(4,false,false,false)==-1,"linked-bad-index-big");
            // 哈林普通圖與強襲、災難領域會重名，按實際副本 ID 驗證下排資格。
            uint[] ordinary = [310,311,312,313,314,291100268,291100293,291100308,291100309,291100317,291100319];
            foreach(uint id in TayberrsMaterialCardPolicy.Dungeons)
                Check(!GameServer.RegionalSingleRow(id) && TayberrsMaterialCardPolicy.PaidPrice==15580,"tayberrs-manual-paid-"+id);
            uint[] singleRow = [315,316,7155,7539,530,7322,7191,
                5340,5341,5342,5343,5344,5345,..CharStore.AssaultDungeons];
            foreach(uint id in ordinary)
                Check(!GameServer.RegionalSingleRow(id),"ordinary-two-rows-"+id);
            foreach(uint id in singleRow)
                Check(GameServer.RegionalSingleRow(id),"special-single-row-"+id);
            // 九項修復斷言：凝視禮盒全放行/294解析、緹娜2514常開、祭壇正常StartMap
            Check(GuidanceItems.BoxCount==17,"watcher-box-count17");
            Check(GuidanceItems.Charge(490024868)==30000,"watcher-box-30000");
            Check(GuidanceItems.Charge(490709379)==30000 && GuidanceItems.Charge(490710730)==100000,"watcher-box-denominations");
            Check(GuidanceItems.Charge(490023472)==10000 && GuidanceItems.Charge(12345)==0,"watcher-box-charge-scope");
            var boxBody=new byte[19];
            BitConverter.GetBytes((ushort)65).CopyTo(boxBody,0);
            BitConverter.GetBytes(294u).CopyTo(boxBody,7);
            Check(GameServer.TryParseWatcherBoxAction(boxBody,out ushort boxSlot) && boxSlot==65,"watcher-box507-parse");
            boxBody[11]=1;
            Check(!GameServer.TryParseWatcherBoxAction(boxBody,out _),"watcher-box507-forged-reject");
            var visible=ActivityControl.VisibleEventIds(new ActivityControl.Snapshot(0,false,[]));
            Check(Array.IndexOf(visible,(ushort)2514)>=0,"tina-2514-always-on");
            Check(Array.IndexOf(visible,(ushort)2637)<0,"closed-activity-hidden");
            // 緹娜點了沒選單：C707 通用 NPC 限購查詢必須有 ACK707 四組回覆。
            var empty707=GameServer.NpcShopCounts707([]);
            Check(empty707.Length==17 && empty707[0]==1 &&
                empty707.Skip(1).All(x=>x==0),"npc-shop707-empty");
            var rows707=GameServer.NpcShopCounts707([(490026240u,1),(490026233u,2),(0u,5),(123u,0)]);
            Check(rows707.Length==17+16 && BitConverter.ToUInt32(rows707,1)==0 &&
                BitConverter.ToUInt32(rows707,5)==0 && BitConverter.ToUInt32(rows707,9)==2 &&
                BitConverter.ToUInt32(rows707,13)==490026233u && BitConverter.ToUInt32(rows707,17)==2 &&
                BitConverter.ToUInt32(rows707,21)==490026240u && BitConverter.ToUInt32(rows707,25)==1 &&
                BitConverter.ToUInt32(rows707,29)==0,"npc-shop707-account-group");
            // 世界樹之葉在帳號共用容器45：伽拉德商店持有材料讀此包（44是活動收藏）。
            var leaf44=Packets.CommonInventory45(new AradMaterials(0,0,0,0,0,
                Festival:new FestivalMaterials(219,0,0,0,0,0,0,0,0)));
            Check(leaf44[0]==45 && BitConverter.ToUInt16(leaf44,1)==1 &&
                BitConverter.ToUInt32(leaf44,5)==490025698u &&
                BitConverter.ToUInt32(leaf44,9)==219u,"world-tree-leaf-container45");
            // 世界樹果實在材料表36號位：容器45必須連續槽位下發，否則超容量顯示0。
            var fruit45=Packets.CommonInventory45(new AradMaterials(0,0,0,0,0,
                Festival:new FestivalMaterials(0,0,0,0,0,0,0,0,0,WorldTreeFruit:7)));
            Check(fruit45[0]==45 && BitConverter.ToUInt16(fruit45,1)==1 &&
                BitConverter.ToUInt16(fruit45,3)==0 &&
                BitConverter.ToUInt32(fruit45,5)==490710872u &&
                BitConverter.ToUInt32(fruit45,9)==7u,"world-tree-fruit-container45-compact");
            // 哈林強襲/黎明裂縫 N537 次數：新角色黎明2/強襲3，扣次與加次正確，跨日重置。
            var now=DateTimeOffset.UtcNow;
            string day=CharStore.DungeonCountsDay(now);
            CharRow HarlemRow(string json)=>new(1,"selftest",0,"harlem",100,0,json);
            Check(CharStore.HarlemRemaining(HarlemRow("{}"),now)==((byte)2,(byte)3),"harlem-fresh");
            Check(CharStore.HarlemRemaining(HarlemRow(
                $"{{\"daybreak_day\":\"{day}\",\"daybreak_spent\":2,\"daybreak_extra\":1," +
                $"\"assault_day\":\"{day}\",\"assault_spent\":3,\"assault_extra\":0}}"),now)==((byte)1,(byte)0),
                "harlem-spent-extra");
            Check(CharStore.HarlemRemaining(HarlemRow(
                "{\"daybreak_day\":\"20000101\",\"daybreak_spent\":9," +
                "\"assault_day\":\"20000101\",\"assault_spent\":9}"),now)==((byte)2,(byte)3),
                "harlem-day-reset");
            Check(CharStore.AssaultDungeons.Length==7 && CharStore.IsAssault(7327) &&
                !CharStore.IsAssault(7322) && !CharStore.IsAssault(530),"harlem-assault-set");
            // 強襲專用包投影：任務圖6張、隱藏輪換週日7326/週五7325、
            // 計數投影含隱藏已用（N1524/N1533/C1539 數據源）。
            Check(CharStore.AssaultMissions.Length==6 &&
                CharStore.AssaultHiddenByDay.Length==7 &&
                CharStore.AssaultHiddenByDay[0]==7326 &&
                CharStore.AssaultHiddenByDay[5]==7325,"assault-missions-hidden-rotation");
            var fri=new DateTimeOffset(2026,12,25,12,0,0,TimeSpan.FromHours(8));
            Check(CharStore.AssaultDayIndex(fri)==5,"assault-day-index-friday");
            Check(CharStore.HarlemUsageAll(HarlemRow(
                $"{{\"assault_day\":\"{day}\",\"assault_spent\":3,\"assault_hidden_spent\":1," +
                $"\"daybreak_day\":\"{day}\",\"daybreak_spent\":1,\"daybreak_extra\":1}}"),now)
                ==(3,0,1,1,1),"harlem-usage-all");
            // GM 入場次數統整：42 項含亡者峽谷/哈林/攻堅，鍵不重複；
            // 自帶日期戳過期讀 0，虛擬鍵（悲嘆/遺忘/啟示）寫讀往返。
            Check(CharStore.CountsGm.Length==42 &&
                CharStore.CountsGm.Select(x=>x.Key).Distinct().Count()==42 &&
                CharStore.CountsGm.Any(x=>x.Group=="亡者峽谷") &&
                CharStore.CountsGm.Any(x=>x.Group=="哈林") &&
                CharStore.CountsGm.Any(x=>x.Key=="ozma_weekly") &&
                CharStore.CountsGm.Any(x=>x.Key=="hope_weekly"),"gm-counts-list42");
            var gmRoot=System.Text.Json.Nodes.JsonNode.Parse(
                "{\"altar_entry_day\":\"20000101\",\"infinite_altar_entries\":3," +
                "\"assault_day\":\""+day+"\",\"assault_spent\":3}")!.AsObject();
            var altar=CharStore.CountsGm.Single(x=>x.Key=="infinite_altar_entries");
            var assault=CharStore.CountsGm.Single(x=>x.Key=="assault_spent");
            Check(CharStore.ReadGmCount(gmRoot,altar,now)==0 &&
                CharStore.ReadGmCount(gmRoot,assault,now)==3,"gm-counts-stamp");
            CharStore.WriteGmCount(gmRoot,assault,0,now);
            Check(CharStore.ReadGmCount(gmRoot,assault,now)==0,"gm-counts-reset-one");
            foreach(string vk in new[]{"grief_tower_tries","lost_land_used","revelation_daily"})
            {
                var ve=CharStore.CountsGm.Single(x=>x.Key==vk);
                CharStore.WriteGmCount(gmRoot,ve,ve.Limit,now);
                Check(CharStore.ReadGmCount(gmRoot,ve,now)==ve.Limit,"gm-counts-virtual-"+vk);
                CharStore.WriteGmCount(gmRoot,ve,0,now);
                Check(CharStore.ReadGmCount(gmRoot,ve,now)==0,"gm-counts-virtual0-"+vk);
            }
            // 祭壇/悲嘆原生結算包：208排名六u32、209獎勵列表、1255耗時/層/獎勵。
            var rank208=BloodAltar.Ranking208(12345,15,15);
            Check(rank208.Length==24 && BitConverter.ToUInt32(rank208,0)==12345 &&
                BitConverter.ToUInt32(rank208,4)==15 && BitConverter.ToUInt32(rank208,8)==12345 &&
                BitConverter.ToUInt32(rank208,12)==15 && BitConverter.ToUInt32(rank208,16)==15 &&
                BitConverter.ToUInt32(rank208,20)==0,"altar-ranking208");
            // 209：完成輪數、總輪數、自己那組獎勵（物品0=金幣）；自己那組不能是空的，否則停在黑幕。
            var altar209=BloodAltar.Reward209(15,15,[(0u,4200u),(10010001u,1u)]);
            Check(altar209.Length==2+1+16+3 && altar209[0]==15 && altar209[1]==15 && altar209[2]==2 &&
                BitConverter.ToUInt32(altar209,3)==0 && BitConverter.ToUInt32(altar209,7)==4200 &&
                BitConverter.ToUInt32(altar209,11)==10010001 && BitConverter.ToUInt32(altar209,15)==1 &&
                altar209[19]==0 && altar209[20]==0 && altar209[21]==0,"altar-reward209");
            var altarEmpty209=BloodAltar.Reward209(7,7,[]);
            Check(altarEmpty209[2]==1 && BitConverter.ToUInt32(altarEmpty209,3)==0 &&
                BitConverter.ToUInt32(altarEmpty209,7)>=1,"altar-reward209-never-empty");
            // 210 末尾 u16：只有本房間最後一波為 0（客戶端清空後才開門），其餘波次非 0。
            Check(!BloodAltar.LastWaveOfRoom(11006,0) && BloodAltar.LastWaveOfRoom(11006,4) &&
                !BloodAltar.LastWaveOfRoom(11006,5) && BloodAltar.LastWaveOfRoom(11006,14) &&
                !BloodAltar.LastWaveOfRoom(11007,5) && BloodAltar.LastWaveOfRoom(11007,6),"altar-door-last-wave");
            var altarPrize=BloodAltar.DrawPrizes(60,15,15,40,new Random(7));
            Check(altarPrize.Cards.Length is >=1 and <=10 && altarPrize.Gold==altarPrize.Cards.Where(c=>c.Item==0).Sum(c=>(long)c.Count) &&
                altarPrize.Cards.All(c=>c.Count>=1),"altar-prize-draw");
            Check(GriefTowerCN.ClearRewardOpcode==1255,"grief-clear1255-opcode");
            var grief1255=GriefTowerCN.ClearReward1255(15120,1,[(10160931u,3u),(10303266u,1u)]);
            Check(grief1255.Length==23 && BitConverter.ToUInt32(grief1255,0)==15120 &&
                BitConverter.ToUInt16(grief1255,4)==1 && grief1255[6]==2 &&
                BitConverter.ToUInt32(grief1255,7)==10160931 && BitConverter.ToUInt32(grief1255,11)==3 &&
                BitConverter.ToUInt32(grief1255,15)==10303266 && BitConverter.ToUInt32(grief1255,19)==1,
                "grief-clear1255");
            var griefEmpty=GriefTowerCN.ClearReward1255(1000,50,[]);
            Check(griefEmpty.Length==7 && griefEmpty[6]==0 &&
                BitConverter.ToUInt16(griefEmpty,4)==50,"grief-clear1255-empty");
            Check(new GriefTowerCN.State("d",1,1,true).SelectorFloor==2 &&
                new GriefTowerCN.State("d",1,1,false).SelectorFloor==2 &&
                new GriefTowerCN.State("d",100,1,true).SelectorFloor==100 &&
                new GriefTowerCN.State("d",0,0,false).SelectorFloor==1,"grief-selector-next-floor");
            // 結算階段推進0排名->1獎勵->2經驗收尾；專用頁後不送261，
            // 客戶端原生選單C72回城（261緊跟專用頁會暗屏卡死）。
            var altarStage=new BloodAltar(1,11006);
            Check(altarStage.ResultStage==0,"altar-result-stage0");
            altarStage.ResultStage=1; Check(altarStage.ResultStage==1,"altar-result-stage1");
            altarStage.ResultStage=2; Check(altarStage.ResultStage==2,"altar-result-stage2");
            // 專用頁後無C72選單：結算播完排自動回城，run身分守衛。
            var autoReturn=new GameSession();
            Check(autoReturn.SettlementAutoReturnDue==default &&
                autoReturn.SettlementAutoReturnRun==null,"settlement-auto-return-unset");
            autoReturn.SettlementAutoReturnRun=altarStage;
            autoReturn.SettlementAutoReturnDue=DateTimeOffset.UtcNow.AddSeconds(6);
            Check(ReferenceEquals(autoReturn.SettlementAutoReturnRun,altarStage) &&
                autoReturn.SettlementAutoReturnDue>DateTimeOffset.UtcNow,
                "settlement-auto-return-armed");
        }
        finally { Directory.Delete(root,true); }
        return "perks-selftest PASS black-diamond-always-on missing/file-off/broken paid-card-cost-0 linked-flip-same-index/no-duplicate";
    }

}

public sealed partial class CharStore
{
    private const string DiamondState = "solo_black_diamond";
    private const int DiamondExtra = 32;

    private static void ResetDiamond(JsonObject root, int limit)
    {
        if (root[DiamondState] is not JsonObject ledger) return;
        int extra = Math.Clamp(ledger["extra"]?.GetValue<int>() ?? 0, 0, Math.Min(limit, DiamondExtra));
        if (extra == 0) root.Remove(DiamondState);
        else ledger["baseLeft"] = limit - extra;
    }

    // Keep the original balance at activation. Spend the extra pool first and
    // park only the unused part on disable, including on a partially spent day.
    internal CharRow ApplyDiamond(CharRow row, bool enabled, DateTimeOffset now)
    {
        if (!enabled && !row.StateJson.Contains("\"solo_black_diamond\"",StringComparison.Ordinal)) return row;
        string normalized = NormalizeFatigueState(row.StateJson, now);
        var root = JsonNode.Parse(normalized)!.AsObject();
        var ledger = root[DiamondState] as JsonObject;
        int limit = Math.Clamp(root["fatigue_limit"]?.GetValue<int>() ?? 156, 0, ushort.MaxValue);
        int left = Math.Clamp(root["fatigue"]?.GetValue<int>() ?? limit, 0, limit);
        int extra = Math.Clamp(ledger?["extra"]?.GetValue<int>() ?? 0, 0, Math.Min(limit, DiamondExtra));
        if (enabled == (extra > 0)) return row; // Normal daily reset runs after the select ACK.
        if (enabled)
        {
            int bonus = Math.Min(DiamondExtra, ushort.MaxValue - limit);
            if (bonus == 0) return row;
            int unused = Math.Clamp(ledger?["unused"]?.GetValue<int>() ?? bonus, 0, bonus);
            root[DiamondState] = new JsonObject { ["extra"]=bonus, ["baseLeft"]=left };
            root["fatigue_limit"] = limit + bonus;
            root["fatigue"] = left + unused;
        }
        else
        {
            int original = limit - extra;
            int anchor = Math.Clamp(ledger!["baseLeft"]?.GetValue<int>() ?? original, 0, original);
            int unused = Math.Clamp(left - anchor, 0, extra);
            root[DiamondState] = new JsonObject { ["unused"]=unused };
            root["fatigue_limit"] = original;
            root["fatigue"] = left - unused;
        }
        return CommitCharacterState(row,root.ToJsonString()) ?? throw new IOException("Cannot update local fatigue allowance.");
    }
}
