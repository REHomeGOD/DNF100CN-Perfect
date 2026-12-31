#if CN100_SHORTCUTS
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// 只有从城镇主动编队并通过 C16 才产生这张快照。剧情首房可能不能布置 APC。
// 角色和编号来自相同城镇席位。战果提交后保留城镇身份，下次出发再取新等级和修订。
internal sealed class CompanionDeparture(CompanionFormation group,CompanionTeam team,uint dungeon,long entry)
{
    internal readonly CompanionTeam Team=team with
    {
        Members=(int[])group.Members.Clone(),
        Roster=(CompanionProgress[])team.Roster.Clone(),
        CustomNames=team.CustomNames?.ToDictionary(pair=>pair.Key,pair=>pair.Value)
    };
    internal readonly int[] Numbers=(int[])group.Numbers.Clone();
    internal readonly ushort PartyNumber=group.PartyNumber;
    // N9 公布队伍前已核对的战斗资料。到首个可用房间才移交给 CompanionVisit。
    internal CompanionDeployment? Pending;
    internal bool Current(GameSession s) =>
        ReferenceEquals(s.CompanionTrip,this) && ReferenceEquals(s.CompanionGroup,group) &&
        s.PartyId==0 && s.SpecialRunPartyId==0 && s.SpecialRunMembers==0 &&
        group.PartyNumber==PartyNumber && s.CompanionRosterNumber==PartyNumber &&
        PartyNumber is >0 and <9999 &&
        s.DungeonId==dungeon && s.DungeonEnteredAt.UtcTicks==entry &&
        group.Matches(s,Team) && group.Numbers.SequenceEqual(Numbers);
}

// 单局投影，不能用来注册账号、占队伍槽、分配装备或加入翻牌名单。
internal sealed class CompanionDeployment(int owner,string account,uint dungeon,long entry,
    int revision,bool nativeElite,CompanionProgress[] roster,EliteActor[] actors,CompanionDeparture departure)
{
    internal readonly CompanionDeparture Departure=departure;
    internal readonly int Owner=owner;
    internal readonly string Account=account;
    internal readonly uint Dungeon=dungeon;
    internal readonly long Entry=entry;
    internal readonly bool NativeElite=nativeElite;
    internal readonly CompanionProgress[] Roster=roster;
    internal readonly int[] Members=roster.Select(member=>member.Id).ToArray();
    internal readonly EliteActor[] Actors=actors;
    internal readonly uint[] Templates=new uint[actors.Length];
    internal byte[]? EliteGroups, EliteDetails;
    internal readonly string Encounter=FormattableString.Invariant($"{owner}:{revision}:{Guid.NewGuid():N}");
    internal uint Map;
    internal int Room;
    internal long LastActivity;
    internal TimeSpan Active;
    internal int Kills;
    internal bool Settled, Invalid, Assisted;
    // 客户端地图里的假人标为 follow，会跟着主人换房。这里记下仍在场的实例号与成员，
    // 新房只补不在场的人，否则每过一间房就多出一组。
    internal readonly Dictionary<ushort,int> Following=new();
    internal int[] MissingSlots() => Enumerable.Range(0,Members.Length)
        .Where(i=>!Following.ContainsValue(Members[i])).ToArray();
    internal CompanionRoom Carry((uint Map,byte X,byte Y) key,int room,Dictionary<ushort,int>? joined=null)
    {
        var actors=new Dictionary<ushort,int>(Following);
        if (joined!=null) foreach (var pair in joined) actors[pair.Key]=pair.Value;
        return new CompanionRoom(key,room,actors);
    }
    // 只有 C37 确认载入的房间才算到场，未载入的布置可以重放。
    internal void Arrived(CompanionRoom room)
    {
        Following.Clear();
        foreach (var pair in room.Actors) Following[pair.Key]=pair.Value;
    }
    internal readonly HashSet<ushort> UsedActors=new();
    internal readonly HashSet<int> Fallen=new();
    internal readonly HashSet<int> Fought=new();
    internal CompanionRoom? Placement;
    internal (byte[] Original,byte[] Projected)? UnconfirmedRoom;

    internal bool SameRun(GameSession s) => s.Selected?.Id==Owner && s.Account==Account &&
        s.DungeonId==Dungeon && s.DungeonEnteredAt.UtcTicks==Entry;
    internal bool Here(GameSession s) => !Invalid && !Settled && SameRun(s) && Departure.Current(s) &&
        Map!=0 && Map==s.MapId && Room==s.Room && s.Phase=="Dungeon" && s.PendingRoom==null;
}

public sealed partial class CharStore
{
    // 临时角色号也走 N1382 的 U16 编码。真实角色表没有保留高号段，必须排除离线角色。
    internal int[] ReserveCompanionNumbers(HashSet<int> occupied,int count)
    {
        if (PostgresUp || count is <1 or >3) return [];
        lock (_gate)
        {
            foreach (var row in _file.Characters) occupied.Add(row.Id);
            var ids=new int[count];
            int used=0;
            for (int id=ushort.MaxValue-1;id>0 && used<count;--id)
                if (occupied.Add(id)) ids[used++]=id;
            return used==count ? ids : [];
        }
    }
}

public sealed partial class GameServer
{
    private bool CompanionSolo(GameSession s) =>
        CurrentPlayer(s) &&
        s.PartyId==0 && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && s.SpecialRunMembers==0 &&
        s.Anton==null && !s.RaidWaiting && s.LoadedEliteParty==null &&
        s.EmpireFight==null && s.EmpireReady==null && s.SoulTournament==null &&
        s.MiangRun==null && s.SiroccoChallenge==null && s.Expedition==null;

    // 调用者已验证 MOD 开关、当前角色和命令锁。返回城镇时旧图号可在界面回执之后才清。
    private bool CanEditCompanions(GameSession s) =>
        s.Phase=="Town" && s.Stream!=null && !s.Closing && !s.ExitHandled &&
        s.CompanionVisit==null && CompanionSolo(s) && !IsAnyRaidChannel(s) &&
        !EmpireArenaChannel(s) && !ExpeditionChannel(s) && !NeoChannel(s);

    private bool NativeCompanionMap(GameSession s) =>
        EliteChannelGroup(s)==1 && EliteParty.GroupOf(s.DungeonId)==1 &&
        ((DarkShip(s) && DarkDimensionCN.Selectable(s.DungeonId) &&
          s.DarkRun is {} dark && dark.Character==s.Selected?.Id && dark.Source.Dungeon==s.DungeonId &&
          s.ActiveDungeonRoute==dark.Route) || (RevelationChannel(s) && Revelation.Active(s)));

    // 仅在主角已获准进入、写入本次 DungeonEnteredAt 之后调用。失败或预览不会改队伍。
    private void LockCompanionDeparture(GameSession s,CompanionFormation? departing)
    {
        // 旧图直接续层不从存档自动建队。上局投影不得跨入新局。
        s.CompanionTrip=null;
        s.CompanionVisit=null;
        if (departing==null || !ReferenceEquals(departing,s.CompanionGroup) ||
            departing.PartyNumber==0 || departing.PartyNumber!=s.CompanionRosterNumber ||
            s.DungeonId==7115 || TutorialCatalog.IsTutorial(s.DungeonId) ||
            s.Phase!="DungeonSelect" || s.DungeonId==0 || s.DungeonEnteredAt==default ||
            s.Selected is not {} owner || owner.Id is <=0 or >ushort.MaxValue ||
            !CompanionSolo(s) || s.Stream==null || s.Closing || s.ExitHandled ||
            !ModCatalog.CollectionEnabled || IsAnyRaidChannel(s) || EmpireArenaChannel(s) ||
            ExpeditionChannel(s) || NeoChannel(s)) return;
        try
        {
            // 不在此处要求首房有别名。3146 的 76131 是原演出，76132 才开始同行。
            bool nativeElite=LoginChannelType(s)!=22;
            if (!nativeElite)
            {
                if (!ModCatalog.CompanionRooms || !CompanionMapDungeon(s)) return;
            }
            else if (!NativeCompanionMap(s) ||
                _store.EliteParties(owner.AccountId)[0].Members.Any(m=>m!=null)) return;

            var team=_store.ReadCompanions(owner);
            if (team==null || s.CompanionGroup is not {} group || !group.Matches(s,team) ||
                team.Members.Any(id=>id<1 || id>CompanionRoster.Count) ||
                team.Members.Distinct().Count()!=team.Members.Length) return;
            if (group.Numbers.Any(id=>_online.ContainsKey(id) || s.KnownTownActors.ContainsKey(id) ||
                s.Roster.Any(row=>row.Id==id) || _store.FindCharacter(id)!=null)) return;
            // A 和 V 在返回后据 Trip 决定保留本机 N2/N9 或先撤下整组。
            // 不允许队伍栏已经出发才发现全程没有合法战斗角色。
            var trip=new CompanionDeparture(group,team,s.DungeonId,s.DungeonEnteredAt.UtcTicks);
            s.CompanionTrip=trip;
            trip.Pending=PrepareCompanions(s,nativeElite);
            if (trip.Pending==null) s.CompanionTrip=null;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            s.CompanionTrip=null;
            _log.Write($"MOD-0020 departure-skipped dungeon={s.DungeonId} error={error.GetType().Name}");
        }
    }

    private CompanionDeployment? PrepareCompanions(GameSession s,bool nativeElite)
    {
        if (s.CompanionTrip is not {} trip || !trip.Current(s) ||
            s.CompanionVisit!=null || s.Phase is not ("DungeonSelect" or "Dungeon") ||
            nativeElite && s.Phase!="DungeonSelect" || s.Stream==null || s.Closing ||
            !CompanionSolo(s) || !ModCatalog.CollectionEnabled || s.Selected is not {} owner ||
            owner.Id is <=0 or >ushort.MaxValue || s.DungeonEnteredAt==default || s.MapId==0 ||
            s.DungeonId==0 || s.SettlementStarted || s.SettlementPublished || s.PlayerDead ||
            IsAnyRaidChannel(s) || EmpireArenaChannel(s) || ExpeditionChannel(s) || NeoChannel(s) ||
            (nativeElite ? !NativeCompanionMap(s) : EliteParty.GroupOf(s.DungeonId)!=0 || EliteChannelGroup(s)!=0))
            return null;
        var team=trip.Team;
        if (s.CompanionGroup is not {} group || !group.Matches(s,team)) return null;

        var route=s.ActiveDungeonRoute?.Rooms.Select(r=>r.Id) ?? Packets.DungeonRooms(s.DungeonId);
        var maps=route.Append(s.MapId).Distinct().ToArray();
        if (!nativeElite && !maps.Any(map=>CompanionMapAlias(s,map,out _,out _))) return null;
        var occupied=new HashSet<int>(s.Roster.Select(p=>p.Id)) {owner.Id};
        occupied.UnionWith(s.KnownTownActors.Keys);
        occupied.UnionWith(_online.Keys);
        var mobs=RoomMonstersFor(s);
        foreach (var m in mobs) occupied.Add(m.Item1);
        foreach (uint map in maps)
            foreach (var m in Packets.BaseRoomMonsters(map)) occupied.Add(m.Item1);
        // 城镇号固定。资格冲突只能保留原图，不能替已有队员换号或临时补人。
        if (trip.Numbers.Any(occupied.Contains)) return null;

        // 同转职与本人冲突时不能借原生精锐出场。普通图由其实际友军入口决定。
        var participants=new List<CompanionProgress>();
        for (int townSlot=0;townSlot<team.Members.Length;townSlot++)
        {
            int id=team.Members[townSlot];
            var progress=team.Roster.FirstOrDefault(p=>p.Id==id);
            if (progress==null || progress.Level<1 || progress.Level>CompanionRoster.LevelFor(owner.Level)) return null;
            var profile=CompanionRoster.Profile(id);
            // 换位时队号不变，仍须逐个核对 V 已登记的 N2 人物。升级和换装取本局最新进度。
            int number=trip.Numbers[townSlot];
            if (!TryGetCompanionTownActor(s,number,out var shown) || shown.Slot!=townSlot ||
                shown.Role.Id!=number || shown.Role.Job!=profile.Job || shown.Role.AccountId!=string.Empty ||
                shown.Role.Name!=team.DisplayName(id)) return null;
            if (nativeElite && profile.Job==owner.Job &&
                (owner.Job is 9 or 10 || (profile.Grow&15)==AdventureRules.Branch(owner))) continue;
            participants.Add(progress);
        }
        if (participants.Count==0) return null;
        var enemies=mobs.Where(m=>m.Item2 is not (0 or 56718 or 75100) && m.Item5!=1 &&
            !StoryBoss.NoReward(s,m.Item1) &&
            !Packets.IsExtendedFriend(s.MapId,m.Item1) &&
            (!s.KilledByMap.TryGetValue(s.MapId,out var dead) || !dead.Contains(m.Item1))).ToArray();
        bool boss=enemies.Any(m=>m.Item4 is 3 or 8);
        int threat=enemies.Length==0 ? 0 :
            Math.Clamp((boss ? 55 : 0)+Math.Min(35,enemies.Length*7)+5*s.DungeonDifficulty,0,100);
        var actors=new List<EliteActor>();
        var branchKeys=new HashSet<int> { AdventureRules.Key(owner) };
        foreach (var p in participants)
        {
            int slot=actors.Count;
            bool support=participants.Any(other=>other.Id!=p.Id && CompanionRoster.Profile(other.Id).Role==3);
            var scene=new CompanionSituation(participants.Count,enemies.Length,boss,threat,support);
            // 原生精锐同转职过滤后报文槽位仍连续，但角色号必须按原职业席位取。
            int number=trip.Numbers[Array.IndexOf(team.Members,p.Id)];
            var actor=CompanionRoster.Build(_store,owner,p,slot,number,scene,team);
            if (actor==null || actor.Slot!=slot || actor.Role.Id!=number ||
                actor.Role.Name!=team.DisplayName(p.Id) ||
                actor.Role.Level!=p.Level || actor.Role.Job!=CompanionRoster.Profile(p.Id).Job ||
                nativeElite && !branchKeys.Add(AdventureRules.Key(actor.Role))) return null;
            actors.Add(actor);
        }
        var plan=new CompanionDeployment(owner.Id,owner.AccountId,s.DungeonId,s.DungeonEnteredAt.UtcTicks,team.Revision,
            nativeElite,participants.ToArray(),actors.ToArray(),trip);
        if (nativeElite)
        {
            // 保留原有精锐等级、职业、空组和技能编码门槛，不把 N9 的本人算入三席。
            var roster=_store.EliteParties(plan.Account);
            if (roster[0].Members.Any(m=>m!=null)) return null;
            var proposed=new EliteMember?[3];
            foreach (var actor in plan.Actors) proposed[actor.Slot]=new EliteMember(actor.Role.Id,[]);
            roster[0]=new EliteParty(1,proposed);
            plan.EliteGroups=CompanionGroupNotice(roster);
            plan.EliteDetails=Packets.EliteCharacters((ushort)plan.Owner,plan.Actors);
            if (plan.EliteDetails==null) return null;
        }
        else
        {
            // 模板取自同一次出发的等级和装备档。同房、换房不因结算或面板刷新换模板。
            for (int i=0;i<plan.Roster.Length;i++)
            {
                uint template=CompanionTemplates.Resolve(plan.Roster[i]);
                if (template==0 || !ModCatalog.HasCompanionTemplate(template)) return null;
                plan.Templates[i]=template;
            }
        }
        return plan;
    }

    private bool RegisterCompanions(GameSession s,CompanionDeployment plan)
    {
        if (s.CompanionVisit!=null || !ReferenceEquals(plan.Departure.Pending,plan) ||
            !plan.SameRun(s) || !plan.Departure.Current(s) ||
            !CompanionSolo(s) || s.Closing ||
            s.Phase is not ("DungeonSelect" or "Dungeon") || s.Stream==null || !ModCatalog.CollectionEnabled ||
            plan.Actors.Length==0 || plan.Actors.Length!=plan.Members.Length ||
            plan.NativeElite && !NativeCompanionMap(s)) return false;
        plan.Departure.Pending=null;
        s.CompanionVisit=plan;
        return true;
    }

    // 只给已证实读类型 2 且使用组 1 的本版频道。22 的 N1382 生成类型 0，不能复用。
    private async Task BeginCompanionPartyAsync(Stream stream,GameSession s)
    {
        if (s.CompanionTrip?.Pending is not {NativeElite:true} plan ||
            !plan.Departure.Current(s) || s.CompanionVisit!=null || !CompanionSolo(s) ||
            !NativeCompanionMap(s) || plan.EliteGroups is not {} groups || plan.EliteDetails is not {} details)
            return;
        await SendAsync(stream,s,0,1762,groups,"companion-list1762");
        await SendAsync(stream,s,0,1382,details,"companion-details1382");
        await SendAsync(stream,s,0,1887,[1,0],"companion-activate1887");
        plan.EliteGroups=plan.EliteDetails=null;
        if (!RegisterCompanions(s,plan)) await RestoreCompanionGroupAsync(stream,s,plan);
    }

    // 本版组数据之后的两张可选表分别读一次 U8 长度。只给本功能的临时通知补空表。
    private static byte[] CompanionGroupNotice(EliteParty[] roster) =>
        [..EliteParty.Notification(roster),0,0];

    private void ConfirmCompanions(GameSession s,CompanionDeployment plan)
    {
        if (s.CompanionVisit!=plan || plan.Invalid || plan.Settled || s.Phase!="Dungeon" ||
            s.MapId==0 || s.PendingRoom!=null || s.PlayerDead || s.SettlementStarted || s.SettlementPublished)
            return;
        if (!plan.SameRun(s) || !plan.Departure.Current(s) || !CompanionSolo(s) || !ModCatalog.CollectionEnabled ||
            plan.NativeElite && !NativeCompanionMap(s))
        {
            plan.Invalid=true;
            return;
        }
        if (!plan.NativeElite)
        {
            if (plan.Placement is not {} room || room.Key.Map!=s.MapId || room.Room!=s.Room) return;
            plan.UnconfirmedRoom=null;
        }
        if (plan.Map==s.MapId && plan.Room==s.Room) return;
        if (plan.Placement is {} arrived && !plan.NativeElite) plan.Arrived(arrived);
        plan.Map=s.MapId;
        plan.Room=s.Room;
        plan.LastActivity=Stopwatch.GetTimestamp();
    }

    private void RecordCompanionKill(GameSession s,string remote)
    {
        if (s.CompanionVisit is not {} plan || !plan.Here(s) || s.PlayerDead) return;
        if (remote is "local-shortcut" or "local-test-tool")
        {
            plan.Assisted=true;
            plan.LastActivity=0;
            return;
        }
        if (!CompanionSolo(s)) { plan.Invalid=true; return; }
        if (plan.NativeElite) plan.Fought.UnionWith(plan.Members);
        else
        {
            if (plan.Placement is not {} room || room.Actors.Count==0) return;
            plan.Fought.UnionWith(room.Actors.Values);
        }
        long now=Stopwatch.GetTimestamp();
        var elapsed=Stopwatch.GetElapsedTime(plan.LastActivity,now);
        // 单次有效间隔超过 30 秒时无法判定在线战斗时间，不补挂机秒数。
        if (plan.LastActivity!=0 && elapsed>TimeSpan.Zero && elapsed<=TimeSpan.FromSeconds(30)) plan.Active+=elapsed;
        plan.LastActivity=now;
        plan.Kills++;
    }

    private void CreditCompanionVisit(GameSession s)
    {
        if (s.CompanionVisit is not {} plan || plan.Settled || plan.Invalid ||
            !plan.SameRun(s) || !plan.Departure.Current(s) || !CompanionSolo(s) || s.Selected is not {} owner ||
            !ModCatalog.CollectionEnabled) return;
        // 已保存的结算必须来自本房，拒收空过场、仅载入、快捷清图和未确认的编组。
        bool published=s.SettlementStarted && s.SettlementPublished ||
            s.Op31Sent && TutorialCatalog.IsTutorial(s.DungeonId);
        bool cleared=!plan.Assisted && published && plan.Here(s) &&
            (plan.NativeElite || plan.Placement is {Actors.Count:>0});
        if (plan.Kills==0 || plan.Fought.Count==0) return;
        try
        {
            var result=_store.AdvanceCompanions(owner,plan.Members.Where(plan.Fought.Contains).ToArray(),plan.Encounter,
                Math.Min(1800,(int)plan.Active.TotalSeconds),plan.Kills,cleared);
            plan.Settled=result!=null;
            _log.Write($"MOD-0020 combat char={owner.Id} dungeon={plan.Dungeon} kills={plan.Kills} clear={cleared} saved={plan.Settled}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Write($"MOD-0020 growth-not-saved char={owner.Id} error={ex.GetType().Name}");
        }
    }

    private async Task RestoreCompanionGroupAsync(Stream stream,GameSession s,CompanionDeployment plan)
    {
        if (!plan.NativeElite || s.Stream!=stream || !CurrentPlayer(s) || s.Selected?.Id!=plan.Owner ||
            s.Account!=plan.Account || s.LoadedEliteParty!=null || EliteChannelGroup(s)!=1) return;
        var roster=_store.EliteParties(plan.Account);
        var actors=_store.EliteActors(s.Selected,roster[0]);
        if (Packets.EliteCharacters((ushort)plan.Owner,actors) is not {} original) return;
        await SendAsync(stream,s,0,1762,CompanionGroupNotice(roster),"companion-restore1762");
        await SendAsync(stream,s,0,1382,original,"companion-restore1382");
        await SendAsync(stream,s,0,1887,[1,0],"companion-restore1887");
    }

    private async Task EndCompanionPartyAsync(Stream stream,GameSession s)
    {
        var plan=s.CompanionVisit;
        if (plan!=null) CreditCompanionVisit(s);
        s.CompanionVisit=null;
        s.CompanionTrip=null;
        if (plan!=null) await RestoreCompanionGroupAsync(stream,s,plan);
    }

    private void ForgetCompanionParty(GameSession s)
    {
        if (s.CompanionVisit!=null) CreditCompanionVisit(s);
        s.CompanionVisit=null;
        s.CompanionTrip=null;
        s.CompanionGroup=null;
        s.CompanionRosterNumber=0;
    }
}
#endif
