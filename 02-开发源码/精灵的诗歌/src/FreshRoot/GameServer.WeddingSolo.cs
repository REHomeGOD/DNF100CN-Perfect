#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// One account, two actual characters. Each must visit the priest and act in
// person. The other character is never selected or logged in by the server.
internal static class WeddingCN
{
    internal const uint Dungeon=3541;
    internal const uint Room=25294;
    internal const uint Home=101;
    internal const int Ticket=10002609;
    // DNF.exe RVA 02AE0CD0 / 02AE0D04. Both 0..15 job groups are checked.
    internal static bool SameGroup(int a,int b) => a is <0 or >15 || b is <0 or >15 ||
        (a is 0 or 2 or 4 or 7 or 8 or 9 or 13 or 15)==(b is 0 or 2 or 4 or 7 or 8 or 9 or 13 or 15);
}

// CN100 map 25294. The aircraft are fixed MAP placements. These four
// dynamic actors belong to the attack effects only, never the clear list.
internal sealed class WeddingFlight
{
    internal sealed record Wave(byte[] Request, ushort First, uint Code, byte Count);
    private readonly int owner;
    private readonly string account;
    private readonly DateTimeOffset entered;
    private readonly Dictionary<uint,Wave> waves=new();
    private readonly HashSet<ushort> retired=new();
    // Same dynamic range as LostLandCN, disjoint from the three MAP actors.
    private const int FirstGuest=8000;
    private int nextGuest=FirstGuest;

    internal WeddingFlight(GameSession s)
    {
        owner=s.Selected!.Id;
        account=s.Selected.AccountId;
        entered=s.DungeonEnteredAt;
    }

    internal bool InRoom(GameSession s) =>
        s.WeddingRun==this && entered!=default && entered==s.DungeonEnteredAt &&
        s.Phase=="Dungeon" && s.MapId==WeddingCN.Room && s.DungeonId==WeddingCN.Dungeon &&
        s.DungeonDifficulty==2 && s.SpecialRunKind==0 && s.PartyId==0 && s.Account==account &&
        s.Selected is {} row && row.Id==owner && row.AccountId==account && CharStore.WeddingMarried(row);

    // 54138: three 64765, one 64764, two 64766 and two 64763.
    // 54153: eight 64766. 54157 only emits one 64765 or 64766 at a time.
    // A single C520 can combine identical actors. Never trust supplied levels.
    internal Wave? Summon(GameSession s,byte[] body)
    {
        if (!InRoom(s) || s.PlayerDead || s.SettlementStarted || s.SettlementPublished ||
            body.Length!=19 || BitConverter.ToUInt16(body,0)!=0) return null;
        uint code=BitConverter.ToUInt32(body,2),token=BitConverter.ToUInt32(body,6);
        byte count=body[18];
        // When +10 names the original passive object, use its exact group.
        // For an opaque scene handle, keep the MAP-wide per-action bounds.
        uint source=BitConverter.ToUInt32(body,10);
        int max=source switch
        {
            54138 => code switch {64763=>2,64764=>1,64765=>3,64766=>2,_=>0},
            54153 => code==64766 ? 8 : 0,
            54157 => code is 64765 or 64766 ? 1 : 0,
            _ => code switch {64763=>2,64764=>1,64765=>3,64766=>8,_=>0}
        };
        if (count==0 || count>max) return null;
        if (waves.TryGetValue(token,out var previous))
        {
            if (!body.AsSpan().SequenceEqual(previous.Request)) return null;
            for (int i=0;i<count;i++)
                if (retired.Contains((ushort)(previous.First+i))) return null;
            return previous;
        }
        if (nextGuest+count>ushort.MaxValue) return null;
        var wave=new Wave((byte[])body.Clone(),(ushort)nextGuest,code,count);
        nextGuest+=count;
        waves.Add(token,wave);
        return wave;
    }

    // A minion's death or scripted exit removes only that scene actor.
    // Never promote it to an aircraft death, C46 trigger or ticket roll.
    internal bool Retire(byte[] body,out ushort actor)
    {
        actor=0;
        if (!CombatDeathFrame.ActorReport(body,out _)) return false;
        uint scene=BitConverter.ToUInt32(body,0);
        if (scene<FirstGuest || scene>=nextGuest) return false;
        actor=(ushort)scene;
        retired.Add(actor);
        return true;
    }
}

public static partial class Packets
{
    private static void LoadWeddingRoom(Dictionary<uint,ExtendedRoom> rooms)
    {
        // chn_wedding_couple.dgn, chn_wedding_couple_01.map. Keep the PVF
        // placement indices even though all three actors start close together.
        rooms.Add(WeddingCN.Room,new ExtendedRoom(WeddingCN.Room,0,0,
            [[402,64760,50,0,0,255],[403,64761,50,0,0,255],[404,64762,50,3,0,255]],
            [402,403,404],Indexes:new Dictionary<int,uint>{{402,0},{403,1},{404,2}}));
    }
}

public sealed partial class CharStore
{
    // Applying and accepting are separate actions. The engagement is shared
    // only after both accept. A saved pledge is not a marriage.
    internal sealed record WeddingBond(int Other,int Id,int State,bool Initiator,int Tier,long Date,long Start=0,
        int MinuteIndex=0,int Applicant=0)
    {
        // Id and Initiator are the permanent engagement identity. The
        // ceremony has its own applicant, who must also pay at completion.
        internal int Payer => Applicant==0 ? Id : Applicant;
        internal int DelaySeconds => WeddingTableCN.DelaySeconds(MinuteIndex);
    }
    internal static WeddingBond? WeddingOf(CharRow row)
    {
        if (JsonNode.Parse(row.StateJson)?["wedding_bond"] is not JsonObject data) return null;
        long begin=0;
        int minute=0,applicant=0;
        if (data["start"] is {} start && (start is not JsonValue clock || !clock.TryGetValue<long>(out begin)) ||
            data["minute"] is {} minutes && (minutes is not JsonValue choice || !choice.TryGetValue<int>(out minute)) ||
            data["applicant"] is {} applicantNode &&
                (applicantNode is not JsonValue who || !who.TryGetValue<int>(out applicant) || applicant<=0) ||
            minute is <0 or >2 || begin<0) return null;
        if (data["partner"] is not JsonValue pv || !pv.TryGetValue<int>(out var other) ||
            data["id"] is not JsonValue iv || !iv.TryGetValue<int>(out var id) ||
            data["state"] is not JsonValue sv || !sv.TryGetValue<int>(out var state) ||
            data["initiator"] is not JsonValue sender || !sender.TryGetValue<bool>(out var initiator) ||
            data["tier"] is not JsonValue tv || !tv.TryGetValue<int>(out var tier) ||
            data["date"] is not JsonValue dv || !dv.TryGetValue<long>(out var date) ||
            other<=0 || other==row.Id || id!=(initiator?row.Id:other) ||
            applicant!=0 && (state<2 || applicant!=row.Id && applicant!=other) ||
            state is <0 or >4 || tier is <0 or >2 || (state==4 ? date<=0 : date!=0)) return null;
        return new WeddingBond(other,id,state,initiator,tier,date,begin,minute,applicant);
    }

    internal static bool WeddingMarried(CharRow row) => WeddingOf(row) is { State:4, Date:>0 };
    internal static bool WeddingTrialsDone(CharRow row)
    {
        var done=GetCompletedQuests(row);
        return done.Contains(20737u) && done.Contains(20738u);
    }

    private static CharRow SetWedding(CharRow row,WeddingBond? bond)
    {
        var data=JsonNode.Parse(row.StateJson)!.AsObject();
        if (bond is not {State:4}) data.Remove("wedding_guests");
        if (bond==null) data.Remove("wedding_bond");
        else data["wedding_bond"]=new JsonObject
        {
            ["partner"]=bond.Other,["id"]=bond.Id,["state"]=bond.State,
            ["initiator"]=bond.Initiator,["tier"]=bond.Tier,["date"]=bond.Date,
            ["start"]=bond.Start,["minute"]=bond.MinuteIndex
        };
        if (bond is {Applicant:>0}) data["wedding_bond"]!["applicant"]=bond.Applicant;
        return row with {StateJson=data.ToJsonString()};
    }

    internal CharRow? WeddingPartner(CharRow owner)
    {
        if (WeddingOf(owner) is not {State:>0} a || FindCharacter(a.Other) is not {} other ||
            !WeddingPair(owner,other)) return null;
        return other;
    }

    private static bool WeddingPair(CharRow owner,CharRow other)
    {
        return WeddingOf(owner) is {State:>0} a && WeddingOf(other) is {} b &&
            a.Other==other.Id && b.Other==owner.Id && owner.AccountId==other.AccountId &&
            b.Id==a.Id && a.Id==(a.Initiator?owner.Id:other.Id) && b.State==a.State &&
            b.Initiator!=a.Initiator && b.Tier==a.Tier && b.Date==a.Date &&
            b.Start==a.Start && b.MinuteIndex==a.MinuteIndex && b.Applicant==a.Applicant &&
            !WeddingCN.SameGroup(owner.Job,other.Job);
    }

    internal bool WeddingDeleteBlocked(CharRow row) =>
        WeddingOf(row) is {State:1 or 2 or 3} && WeddingPartner(row)!=null;

    // Called under _gate in the same staged roster write as the actual C6
    // removal. A missing lookup, transient error or stale roster cannot
    // establish that a spouse was deleted.
    private static bool StageWeddingRemoval(FileDb next,CharRow removed)
    {
        if (WeddingOf(removed) is not {State:>0} bond) return true;
        int i=next.Characters.FindIndex(c=>c.Id==bond.Other);
        if (i<0 || !WeddingPair(removed,next.Characters[i])) return true;
        if (bond.State!=4) return false;
        var survivor=next.Characters[i];
        var root=JsonNode.Parse(survivor.StateJson)!.AsObject();
        // Only the initiating character stores the active guest book.
        // Preserve it with the survivor before the host leaves the roster.
        CopyWeddingBookForArchive(removed,root);
        root["wedding_partner_removed"]=root["wedding_bond"]!.DeepClone();
        next.Characters[i]=survivor with {StateJson=root.ToJsonString()};
        return true;
    }

    internal static bool WeddingRemovalRecorded(CharRow row)
    {
        if(!WeddingMarried(row)) return false;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        return root["wedding_partner_removed"] is JsonObject receipt &&
            JsonNode.DeepEquals(receipt,root["wedding_bond"]);
    }

    internal CharRow? ReleaseDeletedMarriage(CharRow owner)
    {
        lock(_gate)
        {
            if (PostgresUp || WeddingOf(owner) is not {State:4} bond ||
                !WeddingRemovalRecorded(owner) || _file.Characters.Any(c=>c.Id==bond.Other))
                return null;
            var root=JsonNode.Parse(owner.StateJson)!.AsObject();
            if (!ArchiveWeddingHouse(root)) return null;
            return CommitCharacterState(owner,root.ToJsonString());
        }
    }

    private static bool WeddingAvailable(CharRow row) =>
        JsonNode.Parse(row.StateJson) is JsonObject data &&
        !data.ContainsKey("wedding_bond") && !data.ContainsKey("wedding_partner_removed") && WeddingWait(row)==0;

    internal CharRow? BeginWeddingOffer(CharRow owner,CharRow other)
    {
        if (owner.AccountId!=other.AccountId || owner.Id==other.Id || owner.Level<30 ||
            other.Level<30 || WeddingCN.SameGroup(owner.Job,other.Job) ||
            !WeddingAvailable(owner) || !WeddingAvailable(other)) return null;
        var offer=new WeddingBond(other.Id,owner.Id,0,true,0,0);
        return CommitCharacterState(owner,SetWedding(owner,offer).StateJson);
    }

    internal CharRow? CancelWeddingOffer(CharRow owner)
    {
        if (WeddingOf(owner) is not {State:0,Initiator:true}) return null;
        return CommitCharacterState(owner,SetWedding(owner,null).StateJson);
    }

    internal CharRow? AcceptWeddingOffer(CharRow owner,CharRow proposer)
    {
        if (owner.AccountId!=proposer.AccountId || owner.Id==proposer.Id || owner.Level<30 ||
            proposer.Level<30 || WeddingCN.SameGroup(owner.Job,proposer.Job) || !WeddingAvailable(owner) ||
            WeddingWait(proposer)!=0 || WeddingOf(proposer) is not {State:0,Initiator:true} offer || offer.Other!=owner.Id) return null;
        return SaveWeddingPair(owner,proposer,new WeddingBond(proposer.Id,offer.Id,1,false,0,0));
    }

    // SaveMiangParty is the existing compare-and-swap for several CharRows.
    // It checks both original states, then saves once or commits one SQL tx.
    private CharRow? SaveWeddingPair(CharRow owner,CharRow other,WeddingBond? bond,
        CharRow? paid=null,CharRow? partnerAfter=null)
    {
        if (owner.AccountId!=other.AccountId || owner.Id==other.Id ||
            bond!=null && bond.Other!=other.Id) return null;
        var first=SetWedding(paid??owner,bond);
        var second=SetWedding(partnerAfter??other,bond==null?null:
            bond with {Other=owner.Id,Initiator=!bond.Initiator});
        return SaveMiangParty([owner,other],[first,second]) ? first : null;
    }

    internal CharRow? EnterWeddingDungeon(CharRow row)
    {
        if (!WeddingMarried(row) || row.Level<30 || WeddingPartner(row)==null) return null;
        var bag=GetInventory(row);
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        int left=3;
        // The invitation is [quest]. Also accept its existing legacy consumable
        // and shortcut positions, subject to the actual unlocked tab width.
        int extra=Math.Min(24,(int)GetExpansionExtraSlots(row));
        for(int i=bag.Count-1;i>=0 && left>0;i--)
        {
            var item=bag[i];
            if(item.ItemId!=WeddingCN.Ticket || item.Count is <=0 or >1000 ||
                !(item.Slot is >=3 and <=8 || item.Slot>=65 && item.Slot<=96+extra ||
                  item.Slot>=177 && item.Slot<=208+extra) ||
                LockedInBag(row,item.Slot)) continue;
            if (bag.Count(itemAt=>itemAt.Slot==item.Slot)!=1) return null;
            int n=(int)Math.Min(left,item.Count);
            if(n==item.Count)
            {
                if(!ClearBagPosition(root,row,item.Slot,false)) return null;
                bag.RemoveAt(i);
            }
            else bag[i]=(item.Slot,item.ItemId,item.Count-n);
            left-=n;
        }
        if(left!=0) return null;
        var state=WriteReceivedItems(row,root.ToJsonString(),bag);
        return state==null ? null : CommitCharacterState(row,state);
    }
    // weddingsystem.etc [ceremony], [charged wedding ticket], [wedding gift].
    // Work only on a copy. The quote never spends anything. At the final
    // vow, both gifts and the applicant's one payment must commit together.
    private static CharRow? WeddingPlan(CharRow row,int tier,bool charge,bool reward)
    {
        if (!WeddingTableCN.TryCeremony(tier,out var plan)) return null;
        var bag=GetInventory(row);
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (charge && plan.Gold>0)
        {
            int price=plan.Gold;
            int wallet=GetGold(row);
            if (wallet<price) return null;
            root["gold"]=wallet-price;
        }
        else if (charge)
        {
            if (plan.Ticket<=0 || plan.TicketCount!=1) return null;
            long letter=plan.Ticket;
            // New sales are material. Accept an actual older consumable or
            // shortcut copy only within the unlocked part of its old tab.
            int extra=Math.Min(24,(int)GetExpansionExtraSlots(row));
            int index=bag.FindIndex(i=>i.ItemId==letter && i.Count is >0 and <=1000 &&
                (i.Slot is >=3 and <=8 || i.Slot>=65 && i.Slot<=96+extra ||
                 i.Slot>=121 && i.Slot<=152+extra) && !LockedInBag(row,i.Slot));
            if (index<0) return null;
            var item=bag[index];
            if (bag.Count(i=>i.Slot==item.Slot)!=1) return null;
            if (item.Count==1)
            {
                if (!ClearBagPosition(root,row,item.Slot,false)) return null;
                bag.RemoveAt(index);
            }
            else bag[index]=(item.Slot,letter,item.Count-1);
        }
        if (!reward) return row;
        if (!PlaceInBag(row,bag,plan.Gift,plan.GiftCount,out var added) || LockedInBag(row,added.Slot))
            return null;
        var state=WriteReceivedItems(row,root.ToJsonString(),bag,newGrant:true);
        return state==null ? null : row with {StateJson=state};
    }

    internal CharRow? WeddingPledge(CharRow owner,CharRow other,int stage,int tier=2,int minuteIndex=0)
    {
        if (owner.Level<30 || other.Level<30 || !WeddingTrialsDone(owner) || !WeddingTrialsDone(other) ||
            WeddingPartner(owner)!=other || WeddingOf(owner) is not {} bond ||
            bond.State+1!=stage) return null;
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (stage==2)
        {
            if (minuteIndex is <0 or >2 || WeddingPlan(owner,tier,true,false)==null) return null;
            return SaveWeddingPair(owner,other,bond with
                { State=2,Tier=tier,Start=0,MinuteIndex=minuteIndex,Applicant=owner.Id });
        }
        // C1026 only requests a ceremony. C1027/N989 acceptance opens the
        // countdown window. Changing characters must not reset its deadline.
        if (stage==3)
        {
            if (bond.Payer!=other.Id || WeddingPlan(other,bond.Tier,true,false)==null) return null;
            return SaveWeddingPair(owner,other,bond with {State=3,Start=now+bond.DelaySeconds});
        }
        if (stage!=4 || bond.Payer!=owner.Id || bond.Start<=0 || now<bond.Start ||
            WeddingPlan(owner,bond.Tier,true,true) is not {} paid ||
            WeddingPlan(other,bond.Tier,false,true) is not {} spouse) return null;
        return SaveWeddingPair(owner,other,bond with {State=4,Date=now},paid,spouse);
    }
}

public sealed partial class GameServer
{
    private async Task WeddingSummonAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length<10) return;
        var wave=CurrentPlayer(s) ? s.WeddingRun?.Summon(s,body) : null;
        var reply=new List<byte>{(byte)(wave==null ? 0 : 1)};
        Wire.PutU32(reply,BitConverter.ToUInt32(body,6));
        if (wave!=null)
        {
            reply.Add(wave.Count);
            for (int i=0;i<wave.Count;i++)
            {
                Wire.PutU16(reply,(ushort)(wave.First+i));
                Wire.PutU32(reply,wave.Code);
                reply.Add(0);
                Wire.PutU16(reply,10);
            }
        }
        await SendAsync(stream,s,1,520,reply.ToArray(),"wedding-summon520");
    }

    // Only one paid 3541 room exists. Objects and no-owner retirement
    // frames must stop before generic C39 removes the actor or rolls loot.
    private bool WeddingFightReport(GameSession s,byte[] body)
    {
        if (!InWeddingVoyage(s) || s.Selected is not {} row || s.Phase!="Dungeon" ||
            s.MapId!=WeddingCN.Room || s.DungeonDifficulty!=2 || s.SpecialRunKind!=0 ||
            s.DungeonEnteredAt==default || s.PartyId!=0 || s.PlayerDead ||
            s.SettlementStarted || s.SettlementPublished || !CharStore.WeddingMarried(row) ||
            !CombatDeathFrame.DefeatReport(body)) return false;
        uint actor=BitConverter.ToUInt32(body,0);
        if (actor is <402 or >404 || !TryGetRoomMonsterFor(s,(ushort)actor,out uint code,out _,out _) ||
            code!=64760u+(actor-402)) return false;
        // The map starts with 54139 only. Die 64760 creates 54140, and die
        // 64761 creates 54141. No other action can expose the next aircraft.
        return actor==402 || s.KilledByMap.TryGetValue(s.MapId,out var killed) &&
            killed.Contains(402) && (actor==403 || killed.Contains(403));
    }

    // Only unilateral confirmations 5/6 have no remote UID. A request or
    // timeout in a two-player dialog never authorizes an offline partner.
    private async Task WeddingApplicationAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if (op==1026 && body.Length==20 && body[17] is 5 or 6)
        {
            await WeddingSeparationAsync(stream,s,body);
            return;
        }
        await SendAsync(stream,s,1,op,Packets.Fail(20),"wedding-live-party-only");
        if (!CurrentPlayer(s) || !AtWeddingPriest(s) || body.Length!=(op==1026?20:21) ||
            body[17] is not (1 or 2) || op==1027 && body[20]!=0) return;
        await ActivityFeedbackAsync(stream,s,
            "大司祭 · 此窗口需双方同时在线。请退出队伍，在我旁边用普通聊天输入“婚礼指引”，同账号可依次换角色办理。");
    }

    private static bool WeddingRequest(string text,out int tier,out int minuteIndex)
    {
        var words=text.Split(' ');
        tier=words[0] switch {"普通婚礼"=>0,"高级婚礼"=>1,"豪华婚礼"=>2,_=>-1};
        minuteIndex=words.Length==1 ? 0 : words[1] switch {"5"=>0,"10"=>1,"15"=>2,_=>-1};
        return words.Length<=2 && tier>=0 && minuteIndex>=0;
    }

    private async Task SendWeddingRelationAsync(Stream stream,GameSession s,bool showBooking=true)
    {
        if(!CurrentPlayer(s) || s.Selected is not {} row) return;
        // N991 reads exactly 15 bytes (02ADE950) and publishes the new state
        // at 02AE1BF0. Reset the previous character's data even on a switch
        // to an unrelated character. Do not issue a synthetic divorce N993.
        byte[] packet=new byte[15];
        BitConverter.GetBytes(-1).CopyTo(packet,0);
        packet[14]=byte.MaxValue;
        string? booking=null;
        if (CharStore.WeddingOf(row) is {State:>0} bond && _store.WeddingPartner(row) is {} other)
        {
            BitConverter.GetBytes(bond.Id).CopyTo(packet,0);
            // First refresh the base relationship. Only a confirmed booking
            // gets the separate reservation payload after this notification.
            packet[4]=(byte)(bond.State==4?4:1);
            if (showBooking && (bond.State is 2 or 3))
                booking=WeddingGuide(row,bond,other);
            if(bond.State==4)
            {
                packet[5]=(byte)bond.Tier;
                BitConverter.GetBytes((uint)bond.Date).CopyTo(packet,6);
                BitConverter.GetBytes(CharStore.WeddingPoints(row)).CopyTo(packet,10);
                packet[14]=CharStore.WeddingRing(row);
            }
        }
        await SendAsync(stream,s,0,991,packet,"wedding-relation991");
        await PublishWeddingReservationAsync(stream,s);
        if (booking!=null)
            await ActivityTextAsync(stream,s,"赫顿玛尔大司祭 · 请到我身旁使用普通聊天。"+booking);
        if(CharStore.WeddingRemovalRecorded(row))
            await ActivityTextAsync(stream,s,"大司祭 · 配偶角色已删除，请在我身旁用普通聊天输入“婚礼指引”，查看解除方式。");
    }

    // C1029 constructs a 17-byte block. The last dword is zero for the
    // caller's own entry. A partner is resolved only from a reciprocal bond.
    private async Task WeddingInfoAsync(Stream stream,GameSession s,byte[] body)
    {
        byte[] reply=Packets.Fail(20);
        if (CurrentPlayer(s) && s.Phase=="Town" && body.Length==17 &&
            s.Selected is {} owner && CharStore.WeddingOf(owner) is {State:>0} bond &&
            _store.WeddingPartner(owner) is {} other)
        {
            uint target=BitConverter.ToUInt32(body,13);
            if (target==0 || target==(uint)(ushort)owner.Id || target==(uint)(ushort)other.Id)
            {
                var name=System.Text.Encoding.GetEncoding(54936).GetBytes(other.Name);
                if(name.Length is >0 and <30 && !name.Contains((byte)0) &&
                    other.Level is >=1 and <=100 && other.Job is >=0 and <=15)
                {
                    byte[] info=new byte[97];
                    BitConverter.GetBytes(bond.Id).CopyTo(info,4);
                    name.CopyTo(info,12);
                    info[42]=(byte)other.Level;
                    info[43]=(byte)other.Job;
                    info[44]=CharStore.GetGrowType(other);
                    // 配偶可离线，装扮过期时未必发生过登录清理。该包只带物品号，空槽保持为零。
                    long shownAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    foreach (var a in CharStore.GetWornAvatars(other))
                    {
                        int part=a.Slot==24 ? CharStore.ActorSlotForEquipSlot(24) : a.Slot;
                        if (part is >=0 and <13 && a.ItemId is >0 and <uint.MaxValue &&
                            Packets.AvatarExpiry(a.Period,a.PurchasedAt,shownAt).AvatarValue!=uint.MaxValue)
                            BitConverter.GetBytes((uint)a.ItemId).CopyTo(info,45+part*4);
                    }
                    reply=[1,..info];
                }
            }
        }
        await SendAsync(stream,s,1,1029,reply,"wedding-partner1029");
    }

    private bool WeddingAccess(GameSession s) =>
        CurrentPlayer(s) && s.Phase=="Town" && s.Selected is { Level:>=30 } row &&
        s.SpecialRunKind==0 && LoginChannelType(s)==22 && !BladeSongRestricted(s) &&
        CharStore.WeddingMarried(row) && _store.WeddingPartner(row)!=null;

    private async Task<bool> VisitWeddingHomeAsync(Stream stream,GameSession s,byte[] body)
    {
        if (BitConverter.ToUInt32(body,0)!=WeddingCN.Home) return false;
        if (!WeddingAccess(s) || body[4]!=0 || s.PartyId!=0)
        {
            await SendAsync(stream,s,1,36,[..Packets.Fail(20),..body[..5]],"wedding-room-denied36");
            if(CurrentPlayer(s) && s.Phase=="Town")
                await ActivityFeedbackAsync(stream,s,"只有已婚角色可在普通频道单人进入自己的婚房。");
            return true;
        }
        await SetWeddingHomeAsync(stream,s,true);
        return true;
    }

    private async Task SetWeddingHomeAsync(Stream stream,GameSession s,bool enter)
    {
        s.Town=enter?WeddingCN.Home:39u;
        s.Area=0;
        s.X=enter?474:2306;
        // The priest is drawn at Y=156. At X=2306 the street starts at
        // Y=176, otherwise RememberPublicTown rejects the return position.
        s.Y=enter?234:176;
        s.Dir=5;
        s.PendingStoryWalk=null;
        s.SeriaWarpTown=0;
        s.SeriaDoorSentUntil=0;
        if (!enter) RememberPublicTown(s);
        await SendTownAreaAsync(stream,s);
        if (enter) await SendWeddingFurnitureAsync(stream,s);
        if (enter) await ActivityFeedbackAsync(stream,s,"婚房 · 云清可兑换心意点商品。输入“离开婚房”返回大司祭。");
    }

    private static bool WeddingWords(GameSession s,byte[] body,out string words)
    {
        words="";
        int at=7;
        if(body.Length<12 || body[0] is not (2 or 3) || s.Phase!="Town" ||
            !NativeSocialText.Read(body,ref at,48,out words) || at!=body.Length) return false;
        if(s.Town==WeddingCN.Home && s.Area==0) return words=="离开婚房";
        return AtWeddingPriest(s) && (words is "婚礼指引" or "婚约查询" or "撤回订婚" or "解除婚约" or "解除失效婚姻"
                or "婚礼宣誓" or "确认成婚" or "进入婚房" or "爱之摩伽陀" ||
            WeddingRequest(words,out _,out _) ||
            words.StartsWith("申请订婚 ",StringComparison.Ordinal) ||
            words.StartsWith("同意订婚 ",StringComparison.Ordinal));
    }

    private async Task SoloWeddingAsync(Stream stream,GameSession s,string remote,string words)
    {
        if(!CurrentPlayer(s) || s.Selected is not {} owner || s.Phase!="Town") return;
        Task Tell(string text)=>ActivityFeedbackAsync(stream,s,"大司祭 · "+text);
        if (words=="离开婚房" && s.Town==WeddingCN.Home && s.Area==0)
        {
            await SetWeddingHomeAsync(stream,s,false);
            return;
        }
        if(!AtWeddingPriest(s) || s.PartyId!=0 || s.SpecialRunKind!=0 ||
            LoginChannelType(s)!=22 || BladeSongRestricted(s) || owner.Level<30)
        {
            await Tell("请达到 30 级后，在普通频道独自到我旁边办理。");
            return;
        }
        var bond=CharStore.WeddingOf(owner);
        var partner=_store.WeddingPartner(owner);
        if (words=="解除婚约")
        {
            // This shortcut was free in an earlier build. Do not charge an
            // old shortcut without the native confirmation showing the fee.
            await Tell(CharStore.WeddingReservationActive(bond) ? "预约生效期间不能退婚，未扣款。" :
                bond is {State:1 or 2 or 3} ? WeddingCancelHelp : "当前没有可解除的婚约。");
            return;
        }
        if (bond==null && CharStore.WeddingWait(owner)!=0)
        {
            await Tell(WeddingWaitHelp(owner));
            return;
        }
        if (words is "婚礼指引" or "婚约查询")
        {
            if (bond is {State:3}) await ActivityTextAsync(stream,s,"礼堂 · 输入“邀请宾客 角色名”“婚礼名单”或“进入礼堂”。请在开场前至少 60 秒办理。");
            await ActivityTextAsync(stream,s,"宾客 · 输入“查看请柬”查看同账号其他角色发来的邀请。");
            if (bond is {State:1 or 2 or 3} && !CharStore.WeddingReservationActive(bond))
                await ActivityTextAsync(stream,s,"大司祭 · "+WeddingCancelHelp);
            if (bond==null && IncomingWeddingOffer(owner) is {Length:>0} invitation)
                await Tell(invitation);
            else await Tell(WeddingGuide(owner,bond,partner));
            return;
        }
        if (words is "进入婚房" or "爱之摩伽陀")
        {
            if (!WeddingAccess(s)) { await Tell("请先完成婚礼。输入“婚礼指引”查看当前步骤。"); return; }
            if (words=="进入婚房") await SetWeddingHomeAsync(stream,s,true);
            else
            {
                byte[] selection=[..BitConverter.GetBytes(WeddingCN.Dungeon),2,..new byte[20]];
                await DispatchCoreAsync(stream,s,remote,16,selection);
            }
            return;
        }
        CharRow? saved=null;
        if (words=="撤回订婚")
            saved=_store.CancelWeddingOffer(owner);
        else if (words=="解除失效婚姻")
            saved=_store.ReleaseDeletedMarriage(owner);
        else if (words.StartsWith("申请订婚 ",StringComparison.Ordinal) || words.StartsWith("同意订婚 ",StringComparison.Ordinal))
        {
            string name=words[(words.IndexOf(' ')+1)..];
            var matches=_store.ListCharacters(owner.AccountId)
                .Where(r=>r.AccountId==owner.AccountId && r.Id!=owner.Id && r.Name==name).Take(2).ToArray();
            if(matches.Length!=1 || IsOnline(matches[0].Id))
            { await Tell("请输入同一账号另一名离线角色的完整名字。"); return; }
            var other=matches[0];
            if (other.Level<30 || WeddingCN.SameGroup(owner.Job,other.Job))
            { await Tell("请选另一性别且达到 30 级的角色。"); return; }
            if (CharStore.WeddingWait(other)!=0)
            { await Tell("对方暂时无法订婚。"+WeddingWaitHelp(other)); return; }
            saved=words.StartsWith("申请订婚 ",StringComparison.Ordinal)
                ? _store.BeginWeddingOffer(owner,other) : _store.AcceptWeddingOffer(owner,other);
        }
        else if (partner!=null && !IsOnline(partner.Id))
        {
            saved=words switch
            {
                _ when WeddingRequest(words,out var tier,out var minuteIndex) =>
                    _store.WeddingPledge(owner,partner,2,tier,minuteIndex),
                "婚礼宣誓" => _store.WeddingPledge(owner,partner,3),
                "确认成婚" => _store.WeddingPledge(owner,partner,4),
                _ => null
            };
        }
        if (saved==null)
        {
            string hint="";
            if (bond is {State:1} && WeddingRequest(words,out var selectedTier,out _) &&
                partner!=null && CharStore.WeddingTrialsDone(owner) && CharStore.WeddingTrialsDone(partner))
                hint=$"请确认付款角色备足费用（{WeddingPrice(selectedTier)}）。";
            if (words=="婚礼宣誓" && bond is {State:2} && bond.Payer!=owner.Id)
                hint="请先确认申请方仍有足够的金币或未锁定的订制函。";
            await Tell("未办理，未扣费。"+hint+WeddingGuide(owner,bond,partner));
            return;
        }
        ApplyTicketRow(s,saved);
        await SendQuestInventoryChangesAsync(stream,s,owner,saved);
        await SendWeddingRelationAsync(stream,s,showBooking:false);
        if (words is "确认成婚" or "解除失效婚姻") await SendWeddingCapsuleStateAsync(stream,s);
        if (words=="确认成婚" && CharStore.WeddingOf(saved) is {State:4} completed)
            await ActivityTextAsync(stream,s,$"大司祭 · 已举办{WeddingPrice(completed.Tier)}已扣除，双方各获得一个对应的婚礼化妆箱。");
        await Tell(WeddingGuide(saved,CharStore.WeddingOf(saved),_store.WeddingPartner(saved)));
    }

    private static string WeddingGuide(CharRow owner,CharStore.WeddingBond? bond,CharRow? other)
    {
        if (bond==null) return "输入“申请订婚 角色名”。切换到对方后，在这里输入“同意订婚 发起者名字”。双方需同账号、异性、达到 30 级。";
        if (bond.State==0) return $"已申请。请切换至对方，在这里输入“同意订婚 {owner.Name}”。发起者可输入“撤回订婚”。";
        if (other==null && CharStore.WeddingRemovalRecorded(owner))
            return "配偶角色已删除。输入“解除失效婚姻”可结束这段关系，原婚戒和婚房物品将封存，心意点与任务记录保留。";
        if (other==null) return "未能核实双方关系，未开放婚房及专属地下城。";
        if (bond.State==4) return $"已与{other.Name}成婚。输入“进入婚房”拜访云清，输入“爱之摩伽陀”将消耗 3 张邀请函。单方离婚需 50 万金币，原婚戒和婚房物品将封存。";
        if (!CharStore.WeddingTrialsDone(owner) || !CharStore.WeddingTrialsDone(other))
            return $"已与{other.Name}订婚。双方都需在这里输入“考验接取”并完成两项考验。退婚请在大司祭菜单确认，需50万金币。";
        if (bond.State==1)
            return "由付款角色输入“普通婚礼”（50万金币）、“高级婚礼”（200万金币）或“豪华婚礼”（1张订制函）。对方宣誓后等5分钟，可在申请时加空格和10或15。";
        string price=WeddingPrice(bond.Tier);
        bool applicant=bond.Payer==owner.Id;
        if (bond.State==2) return applicant
            ? $"{price}，由你支付。请切换至{other.Name}，在这里输入“婚礼宣誓”，宣誓后{bond.DelaySeconds/60}分钟可成婚。"
            : $"{price}，由{other.Name}支付。愿意结婚请在这里输入“婚礼宣誓”，宣誓后{bond.DelaySeconds/60}分钟可成婚。";
        long wait=bond.Start-DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (wait>0) return $"{price}。距开场{wait}秒，可输入“进入礼堂”“邀请宾客 角色名”或“婚礼名单”。到时请由{(applicant?"你":other.Name)}回到大司祭旁输入“确认成婚”。";
        if (!applicant) return $"已宣誓。请切换至{other.Name}，现在可在这里输入“确认成婚”。";
        return $"{price}。双方消耗品栏各留一格，现在可输入“确认成婚”扣费并各领一个化妆箱。";
    }

    private static string WeddingPrice(int tier) => tier switch
    {
        0=>"普通婚礼，50万金币",1=>"高级婚礼，200万金币",_=>"豪华婚礼，1张未锁定的订制函"
    };

    private string IncomingWeddingOffer(CharRow row)
    {
        var offers=_store.ListCharacters(row.AccountId).Where(c=>c.Id!=row.Id && c.AccountId==row.AccountId &&
            CharStore.WeddingOf(c) is {State:0,Initiator:true} offer && offer.Other==row.Id).ToArray();
        if (offers.Length==0) return "";
        string names=string.Join("、",offers.Take(3).Select(c=>c.Name));
        if (offers.Length>3) names+=$"等{offers.Length}人";
        return $"收到{names}的订婚申请。愿意订婚请在这里输入“同意订婚 角色名”，例如“同意订婚 {offers[0].Name}”。";
    }
}
