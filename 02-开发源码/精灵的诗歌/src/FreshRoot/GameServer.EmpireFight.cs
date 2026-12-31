#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 02367A10 reads paid, mode and credited stage in that order.
    private async Task EmpireStatusAsync(Stream stream,GameSession s)
    {
        if(!EmpireArenaChannel(s) || !CurrentPlayer(s) || s.Selected is not {} row) return;
        var t=_store.EmpireToday(row);
        byte[] state=t==null ? new byte[3] : new byte[]{1,t.Mode,(byte)t.Credited};
        await SendAsync(stream,s,0,1391,state,"dtt-today1391");
        await SendAsync(stream,s,0,1620,_store.EmpireTimeView(row),"dtt-week1620");
    }

    private byte[]? EmpireParticipants(GameSession s,out int partner)
    {
        partner=0;
        if(!InEmpireArena(s) || s.PartyId!=0 || s.EmpireFight!=null || s.Selected is not {} owner ||
           s.EmpireArenaTeam is not {} t || t.Captain!=owner.Id || t.Captain is <=0 or >ushort.MaxValue ||
           t.Partner is <=0 or >ushort.MaxValue) return null;
        int a=s.Roster.FindIndex(c=>c.Id==t.Captain);
        int b=s.Roster.FindIndex(c=>c.Id==t.Partner);
        if(!EmpireArenaPair(s,a,b,out int captain,out partner) || captain!=owner.Id ||
           partner!=t.Partner || IsOnline(partner) || _store.FindCharacter(partner) is not {} other ||
           other.AccountId!=owner.AccountId || other.Level<EmpireArenaCN.Level) return null;
        // N1382's owner is already on the map. Only the second member is added.
        // CN100 02365722 sets the owner index to 0. 02365D3E sets the second to 1.
        return Packets.EliteCharacters((ushort)captain,[new EliteActor(1,other,_store.DisplaySkills(other))]);
    }

    private async Task PurchaseEmpireArenaAsync(Stream stream,GameSession s,byte[] body)
    {
        s.EmpireReady=null;
        if(body.Length!=1 || body[0] is not (1 or 2) || EmpireParticipants(s,out _)==null)
        {
            await DenyEmpireArenaBattleAsync(stream,s,1453);
            return;
        }
        var saved=_store.BuyEmpireDay(s.Selected!,body[0],out var why);
        if(saved==null)
        {
            await SendAsync(stream,s,1,1453,Packets.Fail(20),"dtt-denied1453");
            await ActivityFeedbackAsync(stream,s,"帝国竞技场 · "+why);
            return;
        }
        ApplyTicketRow(s,saved);
        // C1453 success consumes the updated gold DWORD before sending C15.
        await SendAsync(stream,s,1,1453,Packets.AckU32((uint)CharStore.GetGold(saved)),"dtt-day1453");
        await EmpireStatusAsync(stream,s);
        await ActivityFeedbackAsync(stream,s,"帝国竞技场 · "+why);
    }

    private async Task EmpireSelectorAsync(Stream stream,GameSession s,byte[] body)
    {
        s.EmpireReady=null;
        int day=CharStore.AdventureServiceDay();
        if(body.Length!=6 || BitConverter.ToUInt16(body,4)!=0 ||
           EmpireParticipants(s,out int partner)==null || s.Selected is not {} owner ||
           _store.EmpireToday(owner) is not {} ticket || day!=CharStore.AdventureServiceDay() ||
           BitConverter.ToUInt32(body,0)!=(ticket.Mode==2 ? 336u : 320u))
        {
            await DenyEmpireArenaBattleAsync(stream,s,15);
            return;
        }
        s.EmpireReady=new EmpireArenaRun(owner,partner,day,ticket);
        await SendAsync(stream,s,1,15,new byte[]{1,1,0},"dtt-enter15");
        await SendAsync(stream,s,0,27,new byte[47],"dtt-list27");
    }

    private EmpireArenaRun? EnterEmpireArena(GameSession s,byte[] body)
    {
        var run=s.EmpireReady;
        s.EmpireReady=null;
        if(run==null || body.Length!=25 || body[4]!=0 || BitConverter.ToUInt32(body,0)!=run.Route.Dungeon ||
           EmpireParticipants(s,out int partner) is not {} details || partner!=run.Partner ||
           s.Selected?.Id!=run.Captain || s.Account!=run.Account ||
           _store.EmpireToday(s.Selected) is not {} live || live.Mode!=run.Ticket.Mode ||
           run.Day!=CharStore.AdventureServiceDay()) return null;
        run.Details=details;
        return run;
    }

    // The client sends the zero-based position of the other living role.
    // ACK1460 clears its pending bit. N1395 invokes the actual index change.
    private async Task SwapEmpireArenaAsync(Stream stream,GameSession s,byte[] body)
    {
        long now=Environment.TickCount64;
        if(body.Length!=1 || body[0]>1 || !CurrentPlayer(s) || !EmpireArenaChannel(s) ||
           s.EmpireFight is not {} run || !run.Active(s) || s.SettlementStarted || s.SettlementPublished ||
           run.ActiveRole==body[0] || (run.Defeated & (1<<body[0]))!=0 || now<run.SwapAt)
        {
            await SendAsync(stream,s,1,1460,Packets.Fail(20),"dtt-tag-denied1460");
            return;
        }
        ResetEmpireCast(s);
        run.ActiveRole=body[0];
        run.SwapAt=now+5000;
        await SendAsync(stream,s,1,1460,Packets.Ack(),"dtt-tag1460");
        await SendAsync(stream,s,0,1395,new byte[]{run.ActiveRole},"dtt-tag1395");
    }

    private static void ResetEmpireCast(GameSession s)
    {
        // C18 的凭据与 C38 的回报只属于当时出战的角色。
        s.PaidSkillCubes=null;
        s.AwakeningTitleReport=null;
    }

    // 038D4E54 -> 0236EA30 按对象得到从 0 开始的下标，02373530 写一个字节。
    // 02362DF0 成功不再读取字段。N1395 只切换出战对象，不切换登录角色。
    private async Task EmpireMemberDownAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length!=1 || body[0]>1 || !CurrentPlayer(s) || !EmpireArenaChannel(s) ||
           s.EmpireFight is not {} run || !run.Active(s) || s.SettlementStarted || s.SettlementPublished ||
           body[0]!=run.ActiveRole || (run.Defeated & (1<<body[0]))!=0)
        {
            await SendAsync(stream,s,1,1461,Packets.Fail(20),"dtt-down-denied1461");
            return;
        }
        ResetEmpireCast(s);
        run.Defeated|=(byte)(1<<body[0]);
        if(run.Defeated==3)
        {
            // 整队倒下后 Active 阻止移动、击杀、换人及领奖。保留 C42 回城。
            s.PlayerDead=true;
            await SendAsync(stream,s,1,1461,Packets.Ack(),"dtt-out1461");
            await ActivityFeedbackAsync(stream,s,"帝国竞技场 · 两名队员均已倒下，请回城重新挑战。当天已领取的轮次不会重复发放。");
            return;
        }
        run.ActiveRole=(byte)(1-body[0]);
        await SendAsync(stream,s,1,1461,Packets.Ack(),"dtt-down1461");
        await SendAsync(stream,s,0,1395,new byte[]{run.ActiveRole},"dtt-survivor1395");
    }

    private async Task DefeatEmpireArenaAsync(Stream stream,GameSession s,byte[] body,EncounterDeath report)
    {
        if(!CurrentPlayer(s) || !EmpireArenaChannel(s) || s.EmpireFight is not {} run ||
           !run.Active(s) || s.SettlementPublished || s.Room==0 || s.PendingRoom!=null ||
           !s.LoadedRooms.TryGetValue(((byte)s.Room,0),out uint current) || current!=s.MapId ||
           !CombatDeathFrame.DefeatReport(body)) return;
        uint id=BitConverter.ToUInt32(body,0);
        if(id>ushort.MaxValue || !TryGetRoomMonsterFor(s,(ushort)id,out uint code,out _,out _)) return;
        if(!s.KilledByMap.TryGetValue(s.MapId,out var dead)) s.KilledByMap[s.MapId]=dead=new();
        if(!dead.Contains(id) && !s.SettlementStarted)
        {
            dead.Add(id);
            if(code==EmpireArenaRun.Target(s.MapId))
            {
                var before=s.Selected!;
                var saved=_store.SaveEmpireRound(s,run,out var notice,out bool mailed);
                if(saved==null)
                {
                    dead.Remove(id);
                    await ActivityFeedbackAsync(stream,s,"帝国竞技场 · "+notice);
                    return;
                }
                run.Cleared=s.Room;
                if(saved!=before)
                {
                    ApplyTicketRow(s,saved);
                    if(mailed) await FlushAradMailAsync(s);
                    else await SendQuestInventoryChangesAsync(stream,s,before,saved);
                    // N1390 (0236504B–0236508F) describes only the two committed materials.
                    // Replaying a credited round returns the same row and must not show a new award.
                    var (a,b)=run.Ticket.Reward(s.Room);
                    var receipt=new List<byte>(13){2};
                    Wire.PutU32(receipt,10304532);
                    Wire.PutU16(receipt,checked((ushort)a));
                    Wire.PutU32(receipt,10304533);
                    Wire.PutU16(receipt,checked((ushort)b));
                    await SendAsync(stream,s,0,1390,receipt.ToArray(),"dtt-round1390");
                }
                await ActivityFeedbackAsync(stream,s,"帝国竞技场 · "+notice);
                if(run.Won(s)) s.SettlementStarted=true;
            }
            s.Kills++;
            // This arena has a fixed empty N38. Use the same independent
            // roll as other non-pickup maps, only on a first confirmed kill.
            // The round's two N1390 rewards and their limits stay separate.
            if (code!=0 && !CombatDeathFrame.IsSceneExit(body) &&
                !Packets.IsExtendedFriend(s.MapId,id))
            {
                // 两个 Parumeru_Dummy 是地图中的 fixture，不算参战击杀。
                if (code is not (107002861 or 107002866)) ConfirmEncounterDeath(s,report);
                await DirectModDropsAsync(stream,s,id);
            }
        }
        if(!dead.Contains(id)) return;
        await SendAsync(stream,s,0,38,Packets.GroundDeath((ushort)id,0,[]),"dtt-death38");
        if(!s.SettlementStarted || s.Op31Sent) return;
        await SendAsync(stream,s,0,31,new byte[1],"dtt-clear31");
        s.Op31Sent=true;
    }

    private async Task PublishEmpireArenaAsync(Stream stream,GameSession s,byte[] body,bool exiting=false)
    {
        // 039BA97A–039BB02E always writes the fixed result fields (42 bytes or more).
        // C42/C72 can finish a won run internally without a client result frame.
        if(!exiting && body.Length<42) return;
        if(!CurrentPlayer(s) || !EmpireArenaChannel(s) || s.EmpireFight is not {} run ||
           !run.Won(s) || !s.SettlementStarted || s.SettlementPublished) return;
        s.SettlementPublished=s.FreeCardClaimed=true;
        s.CardRound=null;
        s.AutoCardDue=default;
        await EmpireStatusAsync(stream,s);
        if(exiting) return;
        uint ms=run.ElapsedMs??(uint)Math.Clamp((DateTimeOffset.UtcNow-s.DungeonEnteredAt).TotalMilliseconds,0,int.MaxValue);
        await SendAsync(stream,s,0,34,Packets.PlayResult((ushort)run.Captain,ms,
            body[10],[(ushort)run.Captain]),"dtt-result34");
        await SendAsync(stream,s,0,35,Packets.ClearReward(0,partyRewards:new Dictionary<int,uint>()),"dtt-no-cards35");
        await SendAsync(stream,s,0,261,new byte[]{6},"dtt-return261");
    }
}
