using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// FIX-0001. Use the client's altar actor list, not the empty ordinary-room
// placement list. A C255 can contain several kills for the current list.
internal sealed partial class BloodAltar
{
    private sealed record WaveEntry(byte Index,uint Code,byte Kind,byte Copies,ushort X,ushort Y,ushort Z,
        int Gap,byte Group,int Delay,byte Choice);
    internal readonly record struct Enemy(byte Index,ushort Actor,uint Code,byte Kind,byte Level,
        ushort Time,ushort X,ushort Y,ushort Z);

    internal readonly uint Dungeon;
    private readonly int owner;
    private readonly uint[] maps;
    internal readonly Dictionary<ushort,Enemy> Active = new();
    private WaveEntry[][] rows;
    private ushort nextActor=400;
    internal bool Ultimate => Dungeon==11007;
    internal int CoinLimit => Ultimate ? 7 : 5;
    internal int CoinsUsed;
    internal int Room { get; private set; }
    internal int Round { get; private set; }
    internal int MaxRounds => Ultimate ? 7 : 15;
    internal uint Map => maps[Room];
    internal bool Loaded { get; set; }
    internal bool Waiting => !Won && !RoomDone && Loaded && Active.Count==0;
    internal bool RoomDone { get; private set; }
    internal bool Won => Round==MaxRounds;
    internal bool NeedChoice => Ultimate && Round is >=1 and <=5;
    internal byte Choice;
    internal bool Prepared;
    internal bool Spawned;
    internal int WaveGen;
    // 結算階段：0=已送208排名等209，1=209獎勵已送。C72回城可提前推進。
    internal int ResultStage;

    internal BloodAltar(int character,uint dungeon)
    {
        owner=character;
        Dungeon=dungeon;
        maps=Ultimate ? [17030u] :
            [(uint)Random.Shared.Next(16348,16351),(uint)Random.Shared.Next(16351,16354),16354u];
        rows=Table(Map);
    }

    internal static bool CanEnter(GameSession s,uint dungeon) => s.Town==38 && s.Area==5 &&
        s.Phase=="Town" && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && s.Altar==null &&
        s.Selected!=null && s.Selected.Level>=(dungeon==11006 ? 60 : 65);
    internal EpicQuests.Entry Entry() => new(Dungeon,Ultimate ? 65 : 60,0,0,[],
        [new(0,Dungeon,maps[0],maps[^1],0,
            maps.Select((id,i)=>new SirocoQuestChain.Room(id,(byte)i,0,false)).ToArray(),0)]);

    internal bool InRoom(GameSession s) => s.Altar==this && s.Selected?.Id==owner &&
        s.Account==s.Selected.AccountId && s.DungeonId==Dungeon && s.MapId==Map &&
        s.Phase=="Dungeon" && Loaded;
    internal bool Current(GameSession s) => InRoom(s) && !s.SettlementStarted && !s.PlayerDead;

    // 入場改正常StartMap(N29)序列：原N211自製頭在100客戶端進圖即閃退
    // （無盡/極限祭壇皆然，C37都沒發出）。波次仍走215/214/210。
    internal byte[] StartMap()
    {
        byte[] packet=Packets.StartMap(Map,(uint)Random.Shared.Next(),null,0,[]);
        packet[0]=(byte)Room;
        packet[1]=0;
        return packet;
    }

    internal byte[] Interval()
    {
        var packet=new List<byte>{(byte)(Round+1)};
        Wire.PutU32(packet,NeedChoice ? 5000u : 3000u);
        return packet.ToArray();
    }

    internal byte[] StartRound()
    {
        if (!Waiting || !Prepared || NeedChoice && Choice==0) return null;
        // Clear the free-slot chain as well as the live entries. Otherwise a new round
        // can enumerate in reverse death order rather than the script's phase order.
        Active.Clear();
        var selected=rows[Ultimate ? Round : Round%5].Where(e=>e.Choice==0 || e.Choice==Choice);
        var groupTimes=new Dictionary<byte,int>();
        int start=0;
        foreach (var e in selected)
        {
            if (!groupTimes.TryGetValue(e.Group,out int time))
            {
                time=start+e.Delay;
                groupTimes[e.Group]=time;
                start=time;
            }
            for (int i=0;i<e.Copies;i++)
            {
                ushort actor=checked(++nextActor);
                var unit=new Enemy(e.Index,actor,e.Code,e.Kind,(byte)(Ultimate ? 70 : 60),
                    checked((ushort)(time+e.Gap*i)),e.X,e.Y,e.Z);
                Active.Add(actor,unit);
            }
        }
        if (Active.Count==0) throw new InvalidDataException("Missing altar phase.");
        var packet=new List<byte>();
        Wire.PutU16(packet,checked((ushort)Active.Count));
        foreach (var enemy in Active.Values)
        {
            packet.Add(enemy.Index);
            Wire.PutU16(packet,enemy.Actor);
            Wire.PutU32(packet,enemy.Code);
            packet.Add(enemy.Kind);
            packet.Add(enemy.Level);
            Wire.PutU16(packet,enemy.Time);
            Wire.PutU16(packet,enemy.X);
            Wire.PutU16(packet,enemy.Y);
            Wire.PutU16(packet,enemy.Z);
        }
        Wire.PutU16(packet,0);
        return packet.ToArray();
    }

    internal Enemy[] Deaths(byte[] body)
    {
        if (body.Length<3 || body.Length!=1+2*body[0] || body[0]>Active.Count) return [];
        var seen=new HashSet<ushort>();
        var batch=new Enemy[body[0]];
        for (int i=0;i<batch.Length;i++)
        {
            ushort actor=BitConverter.ToUInt16(body,1+2*i);
            if (!seen.Add(actor) || !Active.TryGetValue(actor,out batch[i])) return [];
        }
        return batch;
    }

    internal void Advance()
    {
        if (Active.Count!=0 || Won || RoomDone || !Prepared) return;
        Prepared=false;
        Spawned=false;
        WaveGen++;
        Choice=0;
        Round++;
        RoomDone=Won || !Ultimate && Round%5==0;
    }

    internal bool NextRoom(byte[] body)
    {
        if (body.Length<2 || Won || !RoomDone || body[0]!=Room+1 || body[1]!=0) return false;
        Room++;
        rows=Table(Map);
        Loaded=RoomDone=false;
        Spawned=false;
        WaveGen++;
        return true;
    }

    // 祭壇原生結算不是普通翻牌（34/35 客戶端不開）：208 排名六個 u32
    // [本次耗時,完成回合,最佳耗時,最佳回合,最大回合,經驗]，209 獎勵
    // [完成回合,最大回合] 後固定四個隊員槽（count u8 + 物品/數量 u32 對）。
    // 本服祭壇通關不另發結算物品（波次掉落已入帳），209 四槽皆空如實顯示。
    internal static byte[] Ranking208(uint elapsedMs,int rounds,int maxRounds)
    {
        var packet=new List<byte>();
        foreach (uint field in new[]{elapsedMs,(uint)rounds,elapsedMs,(uint)rounds,(uint)maxRounds,0u})
            Wire.PutU32(packet,field);
        return packet.ToArray();
    }

    internal static byte[] Reward209(int rounds,int maxRounds) =>
        [(byte)rounds,(byte)maxRounds,0,0,0,0];
}

public sealed partial class GameServer
{
    private async Task LoadAltarAsync(Stream stream, GameSession s)
    {
        if (s.Altar is not {} run || !CurrentPlayer(s) || s.Phase is not ("DungeonSelect" or "Dungeon") ||
            s.DungeonId!=run.Dungeon || s.MapId!=run.Map || s.SettlementStarted) return;
        bool first=!run.Loaded;
        run.Loaded=true;
        s.Phase="Dungeon";
        await SendFinishLoadingAsync(stream,s,"altar");
        if (first)
        {
            await SendAsync(stream,s,0,215,run.Interval(),"altar-interval215");
            ScheduleAltarWave(stream,s,run);
        }
    }

    // 死亡確認 N38 必送（無掉落也送）：不送客戶端不移除屍體（白影）
    // 且會每秒重送 C39。重複/未知 actor 只回空 N38，不重複結算。
    private async Task<bool> SlayAltarEnemyAsync(Stream stream,GameSession s,BloodAltar run,ushort actor)
    {
        if (!run.Active.TryGetValue(actor,out var enemy))
        {
            await SendAsync(stream,s,0,38,Packets.GroundDeath(actor,0,[]),"altar-death-replay38");
            return true;
        }
        if (!await CreditAltarEnemyAsync(stream,s,enemy.Code))
        {
            await ActivityFeedbackAsync(stream,s,"本次任务材料未保存，请检查任务栏空间。");
            return false;
        }
        run.Active.Remove(actor);
        s.Kills++;
        var drops=AddModDrops(s,TrialLoot(s,enemy.Code));
        await SendAsync(stream,s,0,38,Packets.GroundDeath(actor,0,drops),"altar-death38");
        return true;
    }

    private async Task AdvanceAltarAsync(Stream stream,GameSession s,BloodAltar run)
    {
        if (run.Active.Count!=0 || !run.Prepared || run.Won) return;
        run.Advance();
        if (run.Won)
        {
            // 只開結算許可等客戶端 C46：此前立刻 Finish+261，C46 到時
            // 已 Published 被擋，208/209 從未送出，刷完不進結算畫面。
            s.SettlementStarted=true;
            s.Op31Sent=true;
            await SendAsync(stream,s,0,31,new byte[1],"altar-boss31");
        }
        else if (run.RoomDone)
            await ActivityFeedbackAsync(stream,s,"本房间五轮试炼已完成，请从右侧进入下一个房间。");
        else
        {
            await SendAsync(stream,s,0,215,run.Interval(),"altar-next215");
            ScheduleAltarWave(stream,s,run);
        }
    }

    // 客戶端 C258 只在首波發（實測 Round2 起不再發），後續波次靠
    // 伺服器計時刷（95JP 同模型）：215 間隔到期直接 214+210，
    // C258/C317 提前觸發與計時共用 Spawned 守衛不重刷。
    private void ScheduleAltarWave(Stream stream,GameSession s,BloodAltar run)
    {
        int gen=run.WaveGen, round=run.Round;
        int delay=run.NeedChoice ? 5000 : 3000;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay);
                if (s.Altar!=run || run.WaveGen!=gen || run.Round!=round) return;
                await SpawnAltarWaveAsync(stream,s,run);
            }
            catch (Exception ex) { _log.Write($"DIAG altar-wave-timer failed: {ex.Message}"); }
        });
    }

    private async Task SpawnAltarWaveAsync(Stream stream,GameSession s,BloodAltar run)
    {
        if (!run.Current(s) || run.Won || run.RoomDone || run.Spawned || run.Active.Count!=0) return;
        if (run.NeedChoice && run.Choice==0) run.Choice=1;
        run.Prepared=true;
        if (run.StartRound() is not {} spawn) return;
        run.Spawned=true;
        var time=new List<byte>{1,(byte)(run.Round+1)};
        Wire.PutU32(time,0);
        Wire.PutU32(time,0);
        await SendAsync(stream,s,0,214,time.ToArray(),"altar-round214");
        await SendAsync(stream,s,0,210,spawn,"altar-enemies210");
    }

    private async Task HandleAltarAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if (!CurrentPlayer(s) || s.Altar is not {} run) return;
        // C39 死亡報告：即使已通關/玩家死亡也要回 N38，否則白影+重送洪水。
        if (op==39)
        {
            if (body.Length<4) return;
            uint actor=BitConverter.ToUInt32(body,0);
            if (actor>ushort.MaxValue) return;
            if (!run.Current(s) || run.Won)
            {
                await SendAsync(stream,s,0,38,Packets.GroundDeath((ushort)actor,0,[]),"altar-death-replay38");
                return;
            }
            if (await SlayAltarEnemyAsync(stream,s,run,(ushort)actor))
                await AdvanceAltarAsync(stream,s,run);
            return;
        }
        if (!run.Current(s) || run.Won) return;
        if (op==255)
        {
            var slain=run.Deaths(body);
            if (slain.Length==0) return;
            foreach (var enemy in slain)
            {
                if (!run.Current(s)) return;
                if (!await SlayAltarEnemyAsync(stream,s,run,enemy.Actor)) return;
            }
            await AdvanceAltarAsync(stream,s,run);
            return;
        }
        if (op==317)
        {
            if (!run.Waiting || !run.NeedChoice || run.Choice!=0 || body.Length!=1 || body[0] is not (1 or 2))
            {
                await SendAsync(stream,s,1,317,Packets.Fail(20),"altar-choice-denied317");
                return;
            }
            run.Choice=body[0];
            await SendAsync(stream,s,1,317,new byte[]{1,run.Choice},"altar-choice317");
        }
        else if (op==258 && run.Waiting && body.Length==0 && !run.Spawned)
        {
            await SpawnAltarWaveAsync(stream,s,run);
            return;
        }
        else return;

        await SpawnAltarWaveAsync(stream,s,run);
    }

    private async Task<bool> CreditAltarEnemyAsync(Stream stream,GameSession s,uint code)
    {
        // Use the real monster from the outstanding N210 row. Never take a
        // monster template or a quest id from the client's list of death ids.
        var before=s.Selected;
        var drops=_store.GrantQuestCollections(before,s.DungeonId,s.DungeonDifficulty,code);
        if (drops.Row==null) return false;
        if (drops.Updates.Count!=0)
        {
            ApplyTicketRow(s,drops.Row);
            await SendQuestInventoryChangesAsync(stream,s,before,drops.Row);
        }
        var hunt=_store.RecordEpicHuntKill(s.Selected,s.DungeonId,code,s.DungeonDifficulty,1,
            code is 61165 or 62134,0);
        if (hunt.Changed)
        {
            if (hunt.Row==null) return false;
            ApplyTicketRow(s,hunt.Row);
        }
        if (drops.Updates.Count!=0 || hunt.Changed)
            await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
                QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"altar-progress561");
        return true;
    }

    private async Task MoveAltarAsync(Stream stream, GameSession s,byte[] body)
    {
        if (!CurrentPlayer(s) || s.Altar is not {} run || !run.Current(s) || !run.NextRoom(body))
        {
            await SendAsync(stream,s,1,45,Packets.Fail(20),"altar-move-denied45");
            return;
        }
        s.MapId=run.Map;
        s.Room=run.Room;
        s.Phase="DungeonSelect";
        s.RoomKills.Clear();
        await SendAsync(stream,s,1,45,Packets.Ack(),"altar-move45");
        await SendAsync(stream,s,0,29,run.StartMap(),"altar-next29");
    }

    private async Task FinishAltarAsync(Stream stream,GameSession s,byte[] body)
    {
        if (!CurrentPlayer(s) || s.Altar is not { Won:true } run ||
            !run.InRoom(s) || s.SettlementPublished) return;
        var saved=_store.RecordSettlementProgress(s);
        if (saved==null) return;
        ApplyTicketRow(s,saved);
        s.SettlementStarted=s.SettlementPublished=s.FreeCardClaimed=true;
        s.CardRound=null;
        s.AutoCardDue=default;
        _store.RecordAdventureDungeon(s);
        await RecordEventClearAsync(stream,s,body);
        uint elapsed=s.DungeonEnteredAt==default ? 0u :
            (uint)Math.Clamp((DateTimeOffset.UtcNow-s.DungeonEnteredAt).TotalMilliseconds,0,uint.MaxValue);
        await SendAsync(stream,s,0,208,BloodAltar.Ranking208(elapsed,run.Round,run.MaxRounds),"altar-ranking208");
        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
            QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"altar-clear561");
        // 209 獎勵頁在排名頁後約 8 秒（原生節奏）；C72 回城可提前推進。
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(8000);
                if (s.Altar!=run || s.Phase!="Dungeon") return;
                await PublishAltarRewardAsync(stream,s,run);
            }
            catch (Exception ex) { _log.Write($"DIAG altar-result-timer failed: {ex.Message}"); }
        });
    }

    internal async Task PublishAltarRewardAsync(Stream stream,GameSession s,BloodAltar run)
    {
        if (s.Altar!=run || !run.Won || run.ResultStage!=0 || !s.SettlementPublished) return;
        run.ResultStage=1;
        await SendAsync(stream,s,0,209,BloodAltar.Reward209(run.Round,run.MaxRounds),"altar-reward209");
        // 不送261：261緊跟209把客戶端切進EPLP暗屏，獎勵頁不跑、不出
        // 回城選單（11:30日誌實證，208/209/261全送仍無C72）。
        // 同95JP三段：209後約8秒送經驗刷新收尾，客戶端原生出選單送C72。
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(8000);
                if (s.Altar!=run || s.Phase!="Dungeon" || run.ResultStage!=1) return;
                run.ResultStage=2;
                await SendAsync(stream,s,0,37,Packets.ExpBody((byte)s.Selected.Level,
                    CharStore.GetExp(s.Selected),(ushort)AvailableSp(s,s.Selected.Level),
                    DuelWinPointGain(s,s.Selected)),"altar-exp37");
                // 100客戶端專用頁後不出回城選單（11:41實證無C72）：
                // 經驗收尾後6秒伺服器主動回城，不再等玩家ESC。
                s.SettlementAutoReturnRun=run;
                s.SettlementAutoReturnDue=DateTimeOffset.UtcNow.AddSeconds(6);
            }
            catch (Exception ex) { _log.Write($"DIAG altar-result-stage2 failed: {ex.Message}"); }
        });
    }
}

public sealed partial class CharStore
{
    internal static bool AltarBagReady(CharRow row,uint dungeon)
    {
        var bag=GetInventory(row);
        var state=row.StateJson;
        foreach (uint q in GetAcceptedQuests(row))
        {
            if (!(dungeon==11006 ? q is >=5651 and <=5654 : q==7342)) continue;
            var goal=QuestCollectionDrops.Get(q);
            if (goal==null) return false;
            foreach (var (item,count) in QuestCollectionDrops.Required(goal))
            {
                long missing=count-QuestCollectionDrops.Held(row,item);
                if (missing<=0) continue;
                if (item==4365 && q==5654 || bag.Any(i=>i.ItemId==item && LockedInBag(row,i.Slot)) ||
                    !AddQuestItems(row,bag,[(item,missing)],ref state)) return false;
            }
        }
        return true;
    }
}
