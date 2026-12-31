#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// FIX-0001. Store a floor and its unpaid contents in a single change. Only the
// character who cleared the floor can turn those contents into a mailbox entry.
public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public GraveBook Grave {get;init;}=new();
    }

    private sealed record GraveRole(string Name,Guid Entry,int Best=0,int BonusVisits=0);
    private sealed record GraveDue(int Amount,uint Jar);
    private sealed record GraveBook
    {
        public int Week {get;init;}=-1;
        public int Total {get;init;}
        public Dictionary<int,GraveRole> Members {get;init;}=new();
        public Dictionary<int,int> Previous {get;init;}=new();
        public Dictionary<int,GraveDue> Due {get;init;}=new();

        // Unmailed items are debts to their original recipients, independent of
        // this week's six seats and coin allowance.
        public GraveBook? On(int week) => Week>week ? null : Week==week ? this :
            new GraveBook { Week=week,Due=Due,Previous=Week==week-1 ?
                Members.ToDictionary(p=>p.Key,p=>p.Value.Best) : new() };
    }

    private static int GraveWeek() => (FestivalDay(DateTimeOffset.UtcNow)-3)/7;

    private bool AtGraveGate(GameSession s) =>
        AtAbaddon(s) && s.Selected is { Level: >=100 } row && !IsAnyRaidChannel(s) &&
        QuestCatalog.EffectiveCompleted(row).Contains(3280u);

    private async Task<GraveTowerCN.Run?> EnterGraveAsync(Stream stream,GameSession s)
    {
        if(!AtGraveGate(s) || s.Selected is not {} row || s.DungeonId!=GraveTowerCN.Dungeon)
            return null;
        if(!await DeliverGraveAsync(stream,s,null)) return null;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if(!AtGraveGate(s) || s.Selected!=row) return null;
            var before=ReadFestival(state,row.AccountId);
            if(before.Grave.On(GraveWeek()) is not {} book || book.Due.ContainsKey(row.Id)) return null;
            if(!book.Members.TryGetValue(row.Id,out var member))
            {
                if(book.Members.Count>=GraveTowerCN.Seats) return null;
                member=new(row.Name,Guid.Empty);
            }
            var run=new GraveTowerCN.Run(row.Id,row.AccountId,book.Week);
            var changed=book with {Members=new(book.Members)
                {[row.Id]=member with {Name=row.Name,Entry=run.Entry}}};
            var change=BeginAuctionChange(state);
            change.Added.Festivals[row.AccountId]=before with {Grave=changed};
            return CommitAuctionChange(state,change) ? run : null;
        }
        finally { _auctionLock.Release(); }
    }

    private async Task PublishGraveAsync(Stream stream,GameSession s,bool recover=false)
    {
        if(_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not {Level:>=100} row) return;
        if(recover && s.Grave==null && !await DeliverGraveAsync(stream,s,null))
            await ActivityFeedbackAsync(stream,s,"冥灵之塔奖励已保留，重新进入角色时会再次投递。");
        var state=await EnsureAuctionStateAsync();
        GraveBook? book;
        await _auctionLock.WaitAsync();
        try { book=ReadFestival(state,row.AccountId).Grave.On(GraveWeek()); }
        finally { _auctionLock.Release(); }
        if(book==null || !CurrentPlayer(s) || s.Selected?.Id!=row.Id || s.Account!=row.AccountId) return;
        var packet=new byte[243];
        int offset=0;
        foreach(var member in book.Members.Values.Take(GraveTowerCN.Seats))
        {
            GraveTowerCN.Name(packet,offset,member.Name);
            packet[offset+37]=(byte)Math.Clamp(member.Best,0,GraveTowerCN.Max);
            offset+=40;
        }
        BitConverter.GetBytes((ushort)book.Total).CopyTo(packet,240);
        if(!book.Members.ContainsKey(row.Id))
            packet[242]=(byte)Math.Clamp(book.Previous.GetValueOrDefault(row.Id),0,GraveTowerCN.Max);
        await SendAsync(stream,s,0,2052,packet,"grave-roster2052");
    }

    // 選圖的「角色绑定地下城」：名字來自 0/1615（組號 10 = dungeonincountinfo.etc 冥靈之塔），
    // 層數來自 0/2052，兩邊按名字對應；缺少 0/1615 時框是空的（dof 亡者峽谷修復）。
    // 0/1615 每收一次會清掉客戶端全部名單，所以只在亡者峽谷打開選圖時、在 0/27 之前下發。
    private async Task PublishGraveBindingAsync(Stream stream,GameSession s)
    {
        if(!AtGraveGate(s) || s.Selected is not {} row) return;
        var state=await EnsureAuctionStateAsync();
        GraveBook? book;
        await _auctionLock.WaitAsync();
        try { book=ReadFestival(state,row.AccountId).Grave.On(GraveWeek()); }
        finally { _auctionLock.Release(); }
        if(book==null || !CurrentPlayer(s) || s.Selected?.Id!=row.Id) return;
        var members=book.Members.Take(GraveTowerCN.Seats).ToArray();
        var packet=new List<byte>();
        Wire.PutU16(packet,(ushort)members.Length);
        foreach(var (id,member) in members)
        {
            var name=System.Text.Encoding.UTF8.GetBytes(member.Name ?? "");
            if(name.Length>29) name=name[..29];
            Wire.PutU32(packet,10);
            Wire.PutU16(packet,(ushort)Math.Clamp(id,0,ushort.MaxValue));
            Wire.PutU32(packet,(uint)name.Length);
            packet.AddRange(name);
            Wire.PutU32(packet,0);
        }
        await SendAsync(stream,s,0,1615,packet.ToArray(),"grave-binding1615");
    }

    private async Task<bool> DeliverGraveAsync(Stream stream,GameSession s,GraveTowerCN.Run? run)
    {
        if(!CurrentPlayer(s) || _store.PostgresUp || s.Selected is not {} row ||
            (run!=null && !run.Matches(s))) return false;
        var state=await EnsureAuctionStateAsync();
        GraveDue? paid=null;
        await _auctionLock.WaitAsync();
        try
        {
            if(!CurrentPlayer(s) || s.Selected?.Id!=row.Id || s.Account!=row.AccountId ||
                s.Grave!=run) return false;
            var before=ReadFestival(state,row.AccountId);
            var book=before.Grave;
            if(run!=null && book.Week==run.Week &&
                (!book.Members.TryGetValue(row.Id,out var owner) || owner.Entry!=run.Entry)) return false;
            if(!book.Due.TryGetValue(row.Id,out paid)) return true;
            var items=new List<(long,long)>();
            if(paid.Amount>0) items.Add((GraveTowerCN.Coins,paid.Amount));
            if(paid.Jar>0) items.Add((paid.Jar,1));
            if(items.Count==0) return false;
            var due=new Dictionary<int,GraveDue>(book.Due);
            due.Remove(row.Id);
            var change=BeginAuctionChange(state);
            QueueAuctionMail(change.Added,row.Id,row.AccountId,"希莫娜","冥灵之塔",
                "冥灵之塔通关奖励已送达， 请查收~",0,0,items);
            change.Added.Festivals[row.AccountId]=before with {Grave=book with {Due=due}};
            if(!CommitAuctionChange(state,change)) return false;
        }
        finally { _auctionLock.Release(); }
        await AlarmMailboxAsync(row.Id);
        if(CurrentPlayer(s) && s.Selected?.Id==row.Id && s.Account==row.AccountId)
        {
            var list=new List<string>();
            if(paid.Amount>0) list.Add($"古旧的金色硬币 ×{paid.Amount}");
            if(paid.Jar>0) list.Add($"{FestivalName((int)paid.Jar)} ×1");
            await ActivityTextAsync(stream,s,$"冥灵之塔 · {string.Join("、",list)} 已寄至本角色邮箱。");
        }
        return true;
    }

    // 正常副本載入完成序列（同GameServer C37主路徑）：只發37+30時
    // 客戶端不啟動傳送門/計時（冥靈0/100層時間不動、祭壇進圖異常）。
    private async Task SendFinishLoadingAsync(Stream stream,GameSession s,string tag)
    {
        await SendAsync(stream,s,1,37,Packets.Ack(),tag+"-load37");
        await SendAsync(stream,s,0,30,new byte[5],tag+"-ready30");
        await SendSkillSnapshotAsync(stream,s,tag+"-skill19");
        await SendSwitchInventoryAsync(stream,s,tag+"-1361");
        await SendAsync(stream,s,0,120,S100LogBytes.TownOp120Noti.ToArray(),tag+"-noti120");
        await SendAsync(stream,s,0,36,FatiguePacketFor(s),tag+"-fatigue36");
        byte[] op3=S100LogBytes.DungeonOp3.ToArray();
        op3[1]=(byte)(s.Selected!.Id & 0xFF);
        op3[2]=(byte)((s.Selected!.Id >> 8) & 0xFF);
        await SendAsync(stream,s,0,3,op3,tag+"-op3");
        await SendAsync(stream,s,0,172,S100LogBytes.Town172.ToArray(),tag+"-172");
        await SendAsync(stream,s,0,174,S100LogBytes.Town174.ToArray(),tag+"-174");
        await SendAsync(stream,s,0,528,S100LogBytes.Town528.ToArray(),tag+"-528");
        await SendPcRoomBuffAsync(stream,s,tag+"-473",DateTimeOffset.UtcNow);
        await RefreshPrivilegeBuffAsync(stream,s);
        if(s.PlayerDead) await SendAsync(stream,s,0,32,PlayerLife32(s),tag+"-dead32");
    }

    private async Task LoadGraveAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s) || s.Grave is not {} run || !run.Matches(s) || run.Ended) return;
        s.Phase="Dungeon";
        run.OnLoad();
        await SendFinishLoadingAsync(stream,s,"grave");
        if(run.PendingObject is {} report && run.Floor==0 && !s.PlayerDead)
        {
            run.PendingObject=null;
            await HandleGraveTowerQuestAsync(stream,s,GraveTowerCN.Dummy,report);
        }
    }

    private async Task<bool> NextGraveAsync(GameSession s,byte[] body)
    {
        if(!CurrentPlayer(s) || s.Grave is not {} run || !run.CanAdvance(s,body)) return false;
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if(!CurrentPlayer(s) || !run.CanAdvance(s,body) || run.Week!=GraveWeek()) return false;
            var before=ReadFestival(state,run.Account);
            var book=before.Grave;
            if(book.Week!=run.Week || !book.Members.TryGetValue(run.Character,out var member) ||
               member.Entry!=run.Entry) return false;
            bool bonus=member.BonusVisits<GraveTowerCN.BonusChance && GraveTowerCN.Roll(GraveTowerCN.Chance);
            if(bonus)
            {
                // Once encountered, leaving the room cannot roll the encounter again.
                var next=book with {Members=new(book.Members)
                    {[run.Character]=member with {BonusVisits=member.BonusVisits+1}}};
                var change=BeginAuctionChange(state);
                change.Added.Festivals[run.Account]=before with {Grave=next};
                if(!CommitAuctionChange(state,change)) return false;
            }
            run.EnterNext(s,bonus);
            return true;
        }
        finally { _auctionLock.Release(); }
    }

    private async Task MoveGraveAsync(Stream stream,GameSession s,byte[] body)
    {
        if(!await NextGraveAsync(s,body) || s.Grave is not {} run)
        {
            await SendAsync(stream,s,1,45,Packets.Fail(20),"grave-denied45");
            if(s.Grave is {} old && old.Week!=GraveWeek() && CurrentPlayer(s))
                await ActivityFeedbackAsync(stream,s,"冥灵之塔已跨周，请回城领取已结算的奖励后重新进入。");
            return;
        }
        await SendAsync(stream,s,1,45,Packets.Ack(),"grave-move45");
        await SendAsync(stream,s,0,29,run.Map(),"grave-map29");
    }

    private async Task<byte[]?> SaveGraveFloorAsync(GameSession s,GraveTowerCN.Run run)
    {
        var state=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if(!CurrentPlayer(s) || s.Selected is not {} row || !run.Matches(s) || run.Week!=GraveWeek() ||
                !run.Loaded || run.Floor!=run.Cleared+1 || s.PlayerDead || run.Ended) return null;
            var before=ReadFestival(state,row.AccountId);
            var book=before.Grave;
            if(book.Week!=run.Week || !book.Members.TryGetValue(row.Id,out var member) ||
                member.Entry!=run.Entry) return null;
            int floor=run.Floor;
            int room=Math.Max(0,GraveTowerCN.Limit-book.Total);
            int Credit(int amount)
            {
                int count=Math.Min(room,amount);
                room-=count;
                return count;
            }
            var choices=GraveTowerCN.FloorCoins[floor];
            bool fresh=floor>member.Best;
            int ordinary=fresh ? Credit(choices[Random.Shared.Next(choices.Length)]) : 0;
            int bonus=run.Bonus ? Credit(GraveTowerCN.BonusCoins) : 0;
            uint jar=run.Bonus && GraveTowerCN.Roll(GraveTowerCN.JarChance) ?
                GraveTowerCN.Jars[Random.Shared.Next(GraveTowerCN.Jars.Length)] : 0;
            int rank=floor/10-1;
            int extra=fresh && floor%10==0 && rank>=0 && rank<GraveTowerCN.RankCoins.Length ?
                Credit(GraveTowerCN.RankCoins[rank]) : 0;
            int count=ordinary+bonus+extra;
            var pending=book.Due.GetValueOrDefault(row.Id) ?? new GraveDue(0,0);
            if(jar!=0 && pending.Jar!=0) return null;
            var due=new Dictionary<int,GraveDue>(book.Due);
            if(count>0 || jar!=0)
                due[row.Id]=new(pending.Amount+count,jar!=0 ? jar : pending.Jar);
            var updated=member with {Best=Math.Max(floor,member.Best)};
            string next=floor%10==0 ?
                TitleBook.Advance(row,row.StateJson,7016u+(uint)floor/10) : row.StateJson;
            var change=BeginAuctionChange(state);
            change.Added.Festivals[row.AccountId]=before with {Grave=book with {
                Total=book.Total+count,Due=due,Members=new(book.Members){[row.Id]=updated}}};
            if(next!=row.StateJson)
            {
                var edit=new CharStore.AuctionEdit(row,row with {StateJson=next});
                if(!CommitAuctionChange(state,change,edit)) return null;
                ApplyTicketRow(s,edit.After);
            }
            else if((fresh || count>0 || jar!=0) && !CommitAuctionChange(state,change)) return null;
            if(extra>0) run.Rank[rank]=extra;
            run.MarkClear(s);
            return GraveTowerCN.StagePacket(row.Name,floor,updated.Best,book.Total+count,ordinary,bonus,jar);
        }
        finally { _auctionLock.Release(); }
    }

    private async Task GraveDefeatAsync(Stream stream,GameSession s,byte[] body,EncounterDeath report)
    {
        if(body.Length<4 || s.Grave is not {} run || !CurrentPlayer(s) || !run.Matches(s)) return;
        uint actor=BitConverter.ToUInt32(body,0);
        // 玩家已死/已結算時仍回 N38，否則屍體白影不消失且客戶端重送。
        if(s.PlayerDead || s.SettlementStarted)
        {
            if(actor<=ushort.MaxValue)
                await SendAsync(stream,s,0,38,[(byte)actor,(byte)(actor>>8),0,0,0,0,255,0,0],"grave-death-replay38");
            return;
        }
        if(QuestObjects.IsObjectReport(body))
        {
            if(run.Floor!=0 || actor!=GraveTowerCN.Dummy || !s.AcceptedQuests.Contains(12476u)) return;
            if(s.Phase=="DungeonSelect") run.PendingObject ??= body[..70];
            else await HandleGraveTowerQuestAsync(stream,s,actor,body);
            return;
        }
        if(!run.Loaded || s.Phase!="Dungeon" || run.Floor==0 || actor!=run.Actor ||
            run.Actors.Length!=1 || !CombatDeathFrame.LivingActor(body)) return;
        byte[]? stage=null;
        if(run.Cleared!=run.Floor)
        {
            if(run.Ended)
                return;
            // 倒計時歸零後客戶端放毒霧，怪物全滅時毒霧停止；dof 亡者峽谷修復：
            // 毒霧裡打死怪物也能過層，所以逾時後的擊殺不再拒絕。
            stage=await SaveGraveFloorAsync(s,run);
            if(stage==null)
            {
                await ActivityFeedbackAsync(stream,s,run.Week==GraveWeek() ?
                    "冥灵之塔 · 本层保存未完成，请重试。" : "冥灵之塔已跨周，请先回城结算。");
                return;
            }
        }
        await SendAsync(stream,s,0,38,[(byte)actor,(byte)(actor>>8),0,0,0,0,255,0,0],"grave-defeat38");
        // N2053 advances the client's floor. A replay must only acknowledge the actor.
        if(stage!=null)
        {
            ConfirmEncounterDeath(s,report);
            await DirectModDropsAsync(stream,s,actor,run.Floor);
            await SendAsync(stream,s,0,2053,stage,"grave-floor2053");
        }
    }

    private async Task EndGraveAsync(Stream stream,GameSession s,string remote,byte[] body,bool results)
    {
        ushort command=(ushort)(results?1893:1892);
        if(s.Grave is not {} run || !CurrentPlayer(s) || !run.Matches(s) ||
            s.Phase!="Dungeon" || !run.Loaded ||
            (results ? body.Length!=13 : body.Length!=0))
        {
            await SendAsync(stream,s,1,command,Packets.Fail(20),"grave-end-denied");
            return;
        }
        // Neither death nor an early return can create a clear. Only already
        // committed floors contribute to the native score and the actual mail.
        run.Ended=true;
        if(!results)
        {
            // C1892 是死亡/放棄離開：只回 Ack 客戶端不動（幽靈卡死、ESC 無效，
            // 實測 09:49:30 後無下文）。Ack 後直接走 C42 回城流程，
            // 已結算樓層獎勵由 case42 的 DeliverGrave 投遞。
            await SendAsync(stream,s,1,1892,Packets.Ack(),"grave-end1892");
            await DispatchCoreAsync(stream,s,remote,42,Array.Empty<byte>());
            return;
        }
        if(run.Result==null)
        {
            if(!await DeliverGraveAsync(stream,s,run))
            {
                await SendAsync(stream,s,1,1893,Packets.Fail(20),"grave-save-pending1893");
                await ActivityFeedbackAsync(stream,s,"冥灵之塔 · 奖励已保留，请重新结算或回城后重试。");
                return;
            }
            run.Result=GraveTowerCN.ResultPacket(run.Rank);
            s.SettlementStarted=true;
            s.SettlementPublished=true;
        }
        await SendAsync(stream,s,1,1893,run.Result,"grave-score1893");
    }
}
