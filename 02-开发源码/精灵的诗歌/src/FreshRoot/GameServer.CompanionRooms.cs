#if CN100_SHORTCUTS
#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal sealed record CompanionRoom((uint Map,byte X,byte Y) Key,int Room,Dictionary<ushort,int> Actors);

public sealed partial class GameServer
{
    // 普通频道 N1382 不是精锐列表。地图友军只用原生 N29 类型 5。
    // 保持服务器原地图号，地图别名只在最后的下行副本中出现。
    // 整局不适用的玩法在出发时就排除。单独的剧情房在每次进房时检查。
    private static bool CompanionMapDungeon(GameSession s) =>
        s.GoldenDream==null && s.MockBattle==null && s.GrowthRun==null && s.AccelerationRun==null &&
        s.ForestRun==null && s.Altar==null && s.SoulRush==null && s.Grave==null &&
        s.Land==null && s.Dazzle==null && s.WatcherRun==null && s.DarkRun==null &&
        s.Oculus==null && s.Evildom==null && s.BlackCrow==null && s.Exile==null &&
        s.DungeonId is not (CareerPreview.Dungeon or GatheringRun.Dungeon or DestinyCN.Dungeon or
            AwakeningTrial.Dungeon or SirocoStory.Dungeon or SirocoQuestChain.FirstAwakening) &&
        !EmpireArenaCN.Dungeon(s.DungeonId) && SpecialDungeons.Find(s.DungeonId)==null &&
        EliteParty.GroupOf(s.DungeonId)==0;

    private bool CompanionField(GameSession s) =>
        s.CompanionTrip is {} trip && trip.Current(s) &&
        s.Phase is "DungeonSelect" or "Dungeon" &&
        !s.Closing && !s.PlayerDead && !s.SettlementStarted && !s.SettlementPublished &&
        s.DungeonId!=0 && s.MapId!=0 && s.DungeonEnteredAt!=default && LoginChannelType(s)==22 &&
        CompanionSolo(s) && ModCatalog.CompanionRooms && CompanionMapDungeon(s) &&
        !EnlightenmentScene.IsCurrent(s) && StoryScene.For(s.SirocoChainQuest)?.ActorRoom(s)!=true;

    // 出发和实际布置使用相同的地图条件。允许任务图有局部过场，不给全程空缺的图挂 N9。
    private static bool CompanionMapAlias(GameSession s,uint map,out uint alias,out int first)
    {
        alias=map;
        first=-1;
        if (map is 0 or 100000485 or 100000656 or 53546 ||
            s.DungeonId==EnlightenmentScene.Dungeon && map==EnlightenmentScene.Map) return false;
        if (StoryScene.For(s.SirocoChainQuest) is {Terminal:>0} scene &&
            s.ActiveDungeonRoute is {} route && route.Quest==scene.Quest &&
            route.Dungeon==scene.Dungeon && s.DungeonId==scene.Dungeon &&
            (map==scene.Map || scene.Quest==12421 && map==100003309)) return false;
        return CompanionMaps.TryGet(map,out alias,out first) && alias!=0 && alias!=map &&
            first is >=0 and <=61 && ModCatalog.HasCompanionMap(alias);
    }

    private byte[] ProjectCompanionRoom(GameSession s,byte[] packet)
    {
        var plan=s.CompanionVisit;
        if (plan is {NativeElite:true}) return packet;
        if (plan!=null)
        {
            // 同一房尚未确认载入时重发相同 N29，沿用原实例号。正常回访仍走模式 0。
            if (!plan.Invalid && !plan.Settled && plan.Map==0 && plan.Placement is {} pending &&
                pending.Key.Map==s.MapId && pending.Room==s.Room && plan.UnconfirmedRoom is {} notice &&
                plan.SameRun(s) && CompanionField(s) && packet.AsSpan().SequenceEqual(notice.Original))
                return (byte[])notice.Projected.Clone();
            // 即便下一个房间不适用，也先结束上一房间的计时。只有该房 C37 后才重开。
            plan.UnconfirmedRoom=null;
            plan.Map=0;
            plan.LastActivity=0;
            plan.Placement=null;
            if (plan.Invalid || plan.Settled || !plan.SameRun(s) || !plan.Departure.Current(s)) return packet;
        }
        if (packet.Length<16 || !CompanionField(s)) return packet;
        var key=(Map:s.MapId,X:packet[0],Y:packet[1]);
        if (packet[13]==0)
        {
            // 模式 0 只有 16 字节。客户端保留原来的房间，不能重建队员或补写地图号。
            if (packet.Length==16 && plan!=null && plan.Rooms.TryGetValue(key,out var kept))
                plan.Placement=kept with {Room=s.Room};
            return packet;
        }
        if (packet[13] is not (1 or 2) || packet.Length<23 ||
            BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(14))!=s.MapId ||
            packet.Length!=23+22*packet[18]) return packet;
        try
        {
            if (!CompanionMapAlias(s,s.MapId,out uint clientMap,out int firstSlot)) return packet;
            plan??=s.CompanionTrip?.Pending;
            if (plan==null || plan.NativeElite || !plan.Departure.Current(s)) return packet;
            // 倒下的隊友只缺席當時那間房，布置下一間房時重新出場。
            plan.Fallen.Clear();
            var live=Enumerable.Range(0,plan.Members.Length)
                .Where(i=>!plan.Fallen.Contains(plan.Members[i])).ToArray();
            if (live.Length==0 || packet[18]+live.Length>byte.MaxValue) return packet;
            // 三个独立概念。城镇角色号沿用原组，房间实例号防迟报，模板号决定职业。
            var occupied=new HashSet<int>(plan.UsedActors.Select(a=>(int)a)) {plan.Owner};
            occupied.UnionWith(s.KnownTownActors.Keys);
            occupied.UnionWith(_online.Keys);
            foreach (var original in RoomMonstersFor(s)) occupied.Add(original.Item1);
            int end=19+22*packet[18];
            for (int offset=19;offset<end;offset+=22)
            {
                var index=BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(offset+2));
                if (packet[offset+13] is >=5 and <=8 &&
                    (index>=(uint)firstSlot || Array.IndexOf(plan.Templates,
                        BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(offset+8)))>=0)) return packet;
                occupied.Add(BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(offset+6)));
            }
            if (plan.Departure.Numbers.Any(occupied.Contains)) return packet;
            occupied.UnionWith(plan.Departure.Numbers);
            var wireIds=_store.ReserveCompanionNumbers(occupied,live.Length);
            if (wireIds.Length!=live.Length) return packet;
            var result=new byte[packet.Length+22*live.Length];
            packet.AsSpan(0,end).CopyTo(result);
            packet.AsSpan(end).CopyTo(result.AsSpan(end+22*live.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(14),clientMap);
            result[18]=checked((byte)(packet[18]+live.Length));
            var actors=new Dictionary<ushort,int>();
            // N29 的位置、实例、模板三者独立。保留原表怪物、剧情友方、机关及尾部原字节。
            for (int i=0;i<live.Length;i++)
            {
                int slot=live[i];
                var progress=plan.Roster[slot];
                uint template=plan.Templates[slot];
                ushort actor=checked((ushort)wireIds[i]);
                var line=result.AsSpan(end+22*i,22);
                BinaryPrimitives.WriteUInt32LittleEndian(line[2..],checked((uint)(firstSlot+slot)));
                BinaryPrimitives.WriteUInt16LittleEndian(line[6..],actor);
                BinaryPrimitives.WriteUInt32LittleEndian(line[8..],template);
                line[12]=checked((byte)progress.Level);
                line[13]=5;
                line[16]=255;
                // [17..20] 队伍 0 与别名 MAP 同槽阵营一致。
                line[21]=1;
                actors.Add(actor,progress.Id);
            }
            if (s.CompanionVisit==null && !RegisterCompanions(s,plan)) return packet;
            plan.UsedActors.UnionWith(actors.Keys);
            plan.Placement=new CompanionRoom(key,s.Room,actors);
            plan.UnconfirmedRoom=((byte[])packet.Clone(),(byte[])result.Clone());
            return result;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _log.Write($"MOD-0020 room-not-projected dungeon={s.DungeonId} map={s.MapId} error={error.GetType().Name}");
            return packet;
        }
    }

    private async Task<bool> HandleCompanionDeathAsync(Stream stream,GameSession s,byte[] body)
    {
        if (s.CompanionTrip is not {} trip || body.Length<4 || QuestObjects.IsObjectReport(body))
            return false;
        uint raw=BinaryPrimitives.ReadUInt32LittleEndian(body);
        if (raw>ushort.MaxValue) return false;
        ushort actor=(ushort)raw;
        // N9 名单号属于角色。不能按敌方实例结算，也不能用它移除 N29 的友军。
        // 检查的是受击者号，伤害明细中由队友造成的真实敌人击杀仍交原 C39。
        if (Array.IndexOf(trip.Numbers,(int)actor)>=0)
            return !RoomMonstersFor(s).Any(m=>m.Item1==actor);
        if (s.CompanionVisit is not {NativeElite:false} plan || !plan.SameRun(s)) return false;
        // 原生演员和任务对象始终交回本图自己的分支。过期房间的假人号不能成为新击杀。
        if (!plan.UsedActors.Contains(actor) || RoomMonstersFor(s).Any(m=>m.Item1==actor)) return false;
        if (!plan.Here(s) || !CurrentPlayer(s) || !AwakeningTrial.DeathFrame(body) ||
            !CombatDeathFrame.ActorFlag(body) ||
            plan.Placement is not {} room || !room.Actors.Remove(actor,out int id)) return true;
        // 原因 7 是离开当前房间。无论报告是否带主人，都不等同于本局阵亡。
        if (body[68+14*body[30]]!=7)
        {
            plan.Fallen.Add(id);
            foreach (var cached in plan.Rooms.Values)
                foreach (ushort old in cached.Actors.Where(pair=>pair.Value==id).Select(pair=>pair.Key).ToArray())
                    cached.Actors.Remove(old);
        }
        await SendAsync(stream,s,0,38,Packets.GroundDeath(actor,0,[]),"companion-left38");
        return true;
    }
}
#endif
