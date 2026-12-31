#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

// The account purchases one day, not one C16. Store the sampled lineup and
// ordinary per-round draws with it. A retry cannot reroll a failed bag save.
internal sealed record EmpireArenaTicket(byte Mode,uint[] Rooms,int[] Ordinary,int Credited)
{
    internal static EmpireArenaTicket Draw(byte mode)
    {
        if(mode==2) return new(2,[44911,44912,44913,44914,44915,44916,44917,44918],[],0);
        uint[] ordinary=[44902,44903,44904,44905,44906];
        Random.Shared.Shuffle(ordinary);
        return new(1,[44901,..ordinary.Take(4),Random.Shared.Next(2)==0 ? 44907u : 44908u],
            Enumerable.Range(0,4).Select(_=>Random.Shared.Next(2)+2).ToArray(),0);
    }

    internal bool Valid() => Rooms!=null && Ordinary!=null && Credited>=0 && Credited<Rooms.Length &&
        (Mode==2 ? Rooms.SequenceEqual(new uint[]{44911,44912,44913,44914,44915,44916,44917,44918}) :
         Mode==1 && Rooms.Length==6 && Rooms[0]==44901 && Rooms[5] is 44907 or 44908 &&
         Rooms.Skip(1).Take(4).All(m=>m is >=44902 and <=44906) && Rooms.Distinct().Count()==6 &&
         Ordinary.Length==4 && Ordinary.All(n=>n is 2 or 3));

    // tagtournament.etc [tag tournament hard reward] is the amount at
    // each reached tier. Only pay the increase since the prior paid tier.
    private static readonly int[] HardA=[0,3,6,9,13,17,21,27], HardB=[0,3,6,10,14,19,24,30];
    internal (int A,int B) Reward(int stage) => Mode==2
        ? (HardA[stage]-HardA[stage-1],HardB[stage]-HardB[stage-1])
        : stage==5 ? (5,3) : (Ordinary[stage-1],3);
}

internal sealed partial class ChallengeLedger
{
    public Dictionary<int,EmpireArenaTicket> EmpireTickets {get;set;}=new();
    internal void WriteEmpire(int day,EmpireArenaTicket ticket)
    {
        foreach(int old in EmpireTickets.Keys.Where(x=>x<day-1).ToArray()) EmpireTickets.Remove(old);
        EmpireTickets[day]=ticket;
        Dirty=true;
    }
}

internal sealed class EmpireArenaRun
{
    internal readonly int Day,Captain,Partner;
    internal readonly string Account;
    internal readonly EmpireArenaTicket Ticket;
    internal readonly SirocoQuestChain.Layout Route;
    internal int Cleared;
    internal bool Explained;
    internal byte[] Details=[];
    internal byte ActiveRole;
    internal byte Defeated;
    private long? _clockStart;
    internal uint? ElapsedMs {get;private set;}
    internal void BeginClock() => _clockStart??=Environment.TickCount64;
    internal void StopClock()
    {
        if(_clockStart is {} start)
            ElapsedMs??=(uint)Math.Clamp(Environment.TickCount64-start,0L,(long)int.MaxValue);
    }
    internal long SwapAt;
    internal EmpireArenaRun(CharRow row,int partner,int day,EmpireArenaTicket ticket)
    {
        Account=row.AccountId;
        Captain=row.Id;
        Partner=partner;
        Day=day;
        Ticket=ticket;
        var maps=ticket.Rooms;
        Route=new(0,ticket.Mode==2?336u:320u,maps[0],maps[^1],maps[^1],
            maps.Select((m,i)=>new SirocoQuestChain.Room(m,(byte)i,0,false)).ToArray(),0);
    }

    // Use the per-map named target in the tournament table. Spider helpers
    // and the extra Parumeru forms do not themselves advance the round.
    internal static uint Target(uint map)=>map switch
    {
        44902=>63843,44903=>107002855,44904=>107002070,44905=>71027,44906=>71026,
        44907=>107002858,44908=>107001251,44912=>63847,44913=>107002862,44914=>107001255,
        44915=>71029,44916=>71028,44917=>107002863,44918=>107001253,_=>0
    };

    internal bool Active(GameSession s) => s.EmpireFight==this && s.Account==Account &&
        s.Selected?.Id==Captain && s.Selected.AccountId==Account && s.EmpireArenaTeam is {} t &&
        t.Captain==Captain && t.Partner==Partner && s.PartyId==0 && s.SpecialRunKind==0 &&
        s.SpecialRunPartyId==0 && s.ActiveDungeonRoute==Route && s.DungeonId==Route.Dungeon &&
        s.DungeonDifficulty==0 && s.Phase=="Dungeon" && s.DungeonEnteredAt!=default &&
        !s.PlayerDead && s.Room>=0 && s.Room<Route.Rooms.Length && Route.Rooms[s.Room].Id==s.MapId;

    internal bool CanMove(GameSession s,SirocoQuestChain.Room to) =>
        Active(s) && !s.SettlementStarted && !s.SettlementPublished && s.Room==Cleared &&
        to.Y==0 && !to.Layer && to.X==s.Room+1 && to.X<Route.Rooms.Length && Route.Rooms[to.X]==to;

    internal bool Won(GameSession s)=>Active(s) && s.Room==Cleared && Cleared==Route.Rooms.Length-1 &&
        s.MapId==Route.Boss;
}

public static partial class Packets
{
    private static void LoadEmpireArenaRooms(Dictionary<uint,ExtendedRoom> rooms)
    {
        int actor=402;
        void Register(uint map,params uint[] codes)
        {
            var spawns=new List<long[]>();
            var enemies=new List<int>();
            foreach(uint code in codes)
            {
                enemies.Add(actor);
                // Both DGN bases and each [monster] row follow the CN100 scripts.
                spawns.Add([actor++,code,map>=44911 ? 120 : 100,code==107002858 ? 3 : 0,0,255]);
            }
            rooms[map]=new(map,0,0,spawns.ToArray(),enemies.ToArray());
        }
        Register(44901);
        Register(44902,63840,63841,63842,63843);
        Register(44903,107002855);
        Register(44904,107002070);
        Register(44905,71027);
        Register(44906,71026);
        Register(44907,107002858,107002861,107002859);
        Register(44908,107001251);
        Register(44911);
        Register(44912,63844,63845,63846,63847);
        Register(44913,107002862);
        Register(44914,107001255);
        Register(44915,71029);
        Register(44916,71028);
        Register(44917,107002863,107002864,107002866);
        Register(44918,107001253);
    }
}

public sealed partial class CharStore
{
    internal const int EmpireEntryGold=150000;

    internal EmpireArenaTicket? EmpireToday(CharRow row)
    {
        lock(_gate)
        {
            if(PostgresUp || !_file.Characters.Contains(row)) return null;
            var ledger=ChallengeLedger.Read(AdventureData(row.AccountId).ChallengeState);
            var ticket=ledger.EmpireTickets.GetValueOrDefault(AdventureServiceDay());
            return ticket?.Valid()==true ? ticket : null;
        }
    }

    internal CharRow? BuyEmpireDay(CharRow row,byte mode,out string notice)
    {
        lock(_gate)
        {
            notice="请重新核实角色和当日挑战模式。";
            if(PostgresUp || mode is not (1 or 2) || row.Level<EmpireArenaCN.Level ||
               !_file.Characters.Contains(row)) return null;
            int day=AdventureServiceDay();
            var account=AdventureData(row.AccountId);
            var ledger=ChallengeLedger.Read(account.ChallengeState);
            if(ledger.EmpireTickets.TryGetValue(day,out var ticket))
            {
                if(ticket==null || !ticket.Valid() || ticket.Mode!=mode) return null;
                notice="今天已购买入场资格，不再扣金币。";
                return row;
            }
            if(GetGold(row)<EmpireEntryGold)
            {
                notice="购买当日入场资格需要15万金币。";
                return null;
            }
            ledger.WriteEmpire(day,EmpireArenaTicket.Draw(mode));
            int balance=GetGold(row)-EmpireEntryGold;
            var state=WithGold(row.StateJson,balance);
            if(GetGold(row with { StateJson=state })!=balance || day!=AdventureServiceDay())return null;
            var saved=CommitTeamAndCharacter(row,WithLedger(account,ledger),state,row.Level);
            notice=saved==null ? "未能保存，未扣金币。" : "已支付15万金币，同一账号当天重试不再收费。";
            return saved;
        }
    }

    internal CharRow? SaveEmpireRound(GameSession s,EmpireArenaRun run,out string notice,out bool mailed)
    {
        lock(_gate)
        {
            notice="本轮奖励未保存，请稍后重试。";
            mailed=false;
            if(PostgresUp || !run.Active(s) || s.SettlementStarted || s.SettlementPublished ||
               s.Room!=run.Cleared+1 || s.Selected is not {} row || !_file.Characters.Contains(row) ||
               !s.KilledByMap.TryGetValue(s.MapId,out var dead) ||
               !Packets.BaseRoomMonsters(s.MapId).Any(m=>m.Item2==EmpireArenaRun.Target(s.MapId) && dead.Contains(m.Item1)))
                return null;
            var account=AdventureData(row.AccountId);
            var ledger=ChallengeLedger.Read(account.ChallengeState);
            if(!ledger.EmpireTickets.TryGetValue(run.Day,out var ticket) || ticket==null || !ticket.Valid() ||
               ticket.Mode!=run.Ticket.Mode || !ticket.Rooms.SequenceEqual(run.Ticket.Rooms) ||
               !ticket.Ordinary.SequenceEqual(run.Ticket.Ordinary) || ticket.Credited+1<s.Room) return null;
            // Only a verified final target, after every earlier target. A re-run
            // can improve the account's time without reissuing any materials.
            bool record=false;
            if(s.Room==run.Route.Rooms.Length-1 && s.MapId==run.Route.Boss)
            {
                run.StopClock();
                if(ticket.Mode==2 && run.ElapsedMs is {} time && row.Id!=run.Partner &&
                   _file.Characters.FirstOrDefault(c=>c.Id==run.Partner && c.AccountId==row.AccountId) is {} mate)
                    record=ledger.RecordEmpireTime(run.Day,AdventureServiceDay(),time,row,mate);
            }
            if(ticket.Credited>=s.Room)
            {
                if(record)
                {
                    try { SaveAdventureData(row.AccountId,WithLedger(account,ledger)); }
                    catch(Exception e) when(e is System.IO.IOException or UnauthorizedAccessException or
                          JsonException or System.Security.SecurityException)
                    {
                        notice="本轮材料已领，竞速记录未保存，请稍后重试。";
                        return null;
                    }
                }
                notice="账号已领取本轮奖励。";
                return row;
            }
            var (a,b)=ticket.Reward(s.Room);
            var rewards=new Dictionary<int,int>{{10304532,a},{10304533,b}};
            var started=DateTimeOffset.UtcNow;
            var inventory=GetInventory(row);
            bool fits=rewards.All(p=>PlaceInBag(row,inventory,p.Key,p.Value,out var slot) && !LockedInBag(row,slot.Slot));
            string? state=fits ? WriteReceivedItems(row,row.StateJson,inventory,newGrant:true) : null;
            if(state==null || CrossedBagExpiry(row,started,inventory))
            {
                var root=JsonNode.Parse(row.StateJson)!.AsObject();
                if((root[WeeklyMailQueue] ??= new JsonObject()) is not JsonObject queue) return null;
                queue.Add(Guid.NewGuid().ToString("N"),JsonSerializer.SerializeToNode(rewards));
                state=root.ToJsonString();
                mailed=true;
            }
            ledger.WriteEmpire(run.Day,ticket with { Credited=s.Room });
            var saved=CommitTeamAndCharacter(row,WithLedger(account,ledger),state,row.Level);
            if(saved!=null) notice=$"第{s.Room}轮材料 +{a}、+{b}，"+(mailed ? "已转入邮件队列。" : "已放入背包。");
            return saved;
        }
    }
}
