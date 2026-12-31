using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;

namespace FreshRoot;

public sealed class GameSession
{
    internal SoloPerks Perks = SoloPerks.Legacy;
    internal uint PcRoomBuff;
	public uint SirocoChainQuest;
	public SirocoQuestChain.Layout ActiveDungeonRoute;
	// True only while the server fans a leader-validated C45 out to this
	// member (or a member follows the leader); per-member room gates that
	// the leader already satisfied must not strand this member behind.
	internal bool PartyMoveFanout;
	// Ordinary-party door readiness: this member reached a door and sent
	// C45 for it; the request is held (no ack) until every living member in
	// the room is ready at the same door, then all cross together.
	internal (uint Party, uint Dungeon, uint From, byte Tx, byte Ty, long At, string Remote, byte[] Body)? PartyDoorReady;
	// True only while the leader's settlement return pulls the whole
	// cleared party to town: those members must not auto-leave one by
	// one (the party stays together for the next run). An individual
	// return while teammates are still in the dungeon does auto-leave.
	internal bool SuppressPartyAutoLeave;
    internal TimeRiftVisit RiftVisit;
    internal MetroRiftCN MetroRift;
    internal ManualHellPillar HellPillar;
    internal SoulTournament SoulTournament;
    internal int AishaHintCharacter;
    internal uint LessonMeetHintQuest;
    internal int AnnouncementShownCharacter;
    internal int LoginBroadcastCharacter;
    internal WatcherDungeons.Run WatcherRun;
    internal Sanctuary.Run SanctuaryRun;
    internal DarkDimensionCN.Run DarkRun;
    internal (int Owner,uint Dungeon,long Entry)? WeddingEntry;
    internal WeddingFlight WeddingRun;
    // C1452 can trigger C7 followed by C4 on the same channel. Keep IDs, never wire indices.
    internal (int Captain,int Partner,byte Realm)? EmpireArenaTeam;
    internal EmpireArenaRun? EmpireReady, EmpireFight;
    internal AbaddonCN.Run Abaddon;
    internal GraveTowerCN.Run Grave;
    internal GriefTowerCN.Run Grief;
    internal SoulRushCN.Run SoulRush;
    internal BloodAltar Altar;
    internal (uint Mission,bool Hidden)? AssaultPick;
    internal DazzlementCN.Run Dazzle;
    internal DazzlementCN.Page? DazzlePage;
    internal LostLandCN.Run Land;
    internal GoldenDreamCN.Run GoldenDream;
    internal AeternaCN.Run Expedition;
    internal AeternaCN.View ExpeditionView;
    internal readonly List<(byte Type,int Id)> RecentSkins=new();
    internal (int Character,int Slot,int Fingerprint,long At)? LastExpeditionSpeech;
    internal NeoDimensionCN.Run Neo;
    internal MonsterMockBattleCN.Run? MockBattle;
    internal MockOpponent[]? MockBattleCandidates;
    internal MockOpponent? MockBattleSearchedOpponent;
    internal MockOpponent? MockBattleRankOpponent;
    internal Guid RevelationEntry;
    internal long BastetToken;
    internal Guid EkernEntry;
    internal Guid ElfDefensePlay;
    internal Guid ElfDefenseNotice;
    internal OperationHope.Run Hope;
	public string? Account;
    internal string? NativeOptionsAccount;

	public string? Mac;

	public bool IsLoopback;
	// 客戶端目前持有的完成任務位圖（N342）與所屬角色。
	internal byte[]? CompletedSent;
	internal int CompletedSentTo;
	// 接／交任務回覆送完的時刻，用來量客戶端多久後才有下一個動作。
	internal long QuestReplyAt;
	internal ushort QuestReplyOp;
    internal SoloLogin.Client? LoginClient;
    internal long? LoginListDue;
    internal bool LoginRejected;

	public string? AdventureGroup;
    internal (string Account, string Name)? PendingAdventureName;
    internal AdventureProgress Adventure;
    internal int AdventureOwner;
    internal int AdventureDay;
    internal bool CapsuleFullNotified;
    internal long AradRefreshAt;
    internal byte AradRegion;
    internal string? LastChallengeState;
    internal ChallengeView[]? ChallengeRows;
    internal int FeaturedChallenge;
    internal GatheringRun? Gathering;
    internal EliteParty? LoadedEliteParty;
    internal int EliteOwner;
#if CN100_SHORTCUTS
    internal CompanionDeparture? CompanionTrip;
    internal CompanionDeployment? CompanionVisit;
    internal CompanionFormation? CompanionGroup;
    internal ushort CompanionRosterNumber;
    internal int RelayVisit;
    internal readonly object CareerGate = new();
    internal uint CareerSerial;
    internal (int Character,int Visit,bool Trial) CareerSeen;
    internal (uint Selection,uint Visit,bool Solo) CareerLogged;
#endif
    internal bool ChallengeAwardPending;
    internal int ChallengeMasteryLevel;
    internal ulong LastMasteryExperience;
    // Client duel win-point wallet as last synced via NOTI37 gain
    // deltas; null value = not synced yet this session/character.
    internal int DuelWinPointSyncedCharacter;
    internal int? DuelWinPointSyncedValue;

	public int Peer;

	public int GamePort;
    public bool RaidWaiting;

	public bool Authed;

	public int TicketProjectionCharacter;

    public byte[]? LastOculusCounts;
    public bool ChannelReconnect;

    public bool ChannelEntryAreaPending;
    public bool InLoginRoom;
    internal long SeriaDoorSentUntil;
    internal uint SeriaEntryTown;
    internal uint SeriaWarpTown;
    internal uint TitleRejectLogged;
    internal long DuelAutoAddUntil;
    internal (int Character,uint Dungeon,DateTimeOffset Entered)? AwakeningTitleReport;
    internal (int Character,bool StreetReady)? TutorialTownSync;
    internal (WeakReference<CharRow> After, ushort Op, int Tab, int Cell, uint Item, long Tick)? LastWornTitleMove;
    internal readonly Dictionary<(uint Map, uint Code), int> HarvestedObjects = new();
    internal bool CarbonDropped;
    internal readonly Dictionary<int,int> RegionalHarvest = new();
    internal readonly DeathReplayGuard ConfirmedDeaths = new();
    internal object? PendingStoryLayerDeath;
    internal bool AdventureRosterSent;

    public bool EntryQuestSyncPending;
    public bool DuelReadySent;
    // 自動加點 C483(action=1) 成功後待 C29 批量加點提交的風雲兒任務與期限。
    internal uint PendingAutoAddQuest;
    internal long PendingAutoAddUntil;
    internal ushort DuelPracticeRoom;
    // 決鬥房模式6練習/10AI決鬥與難度1普通2冒險3勇士, 及AI決鬥回合進度。
    internal byte DuelRoomMode;
    internal bool DuelRoomSkillsPending; // 房間場景載入後補送 PK 技能頁
    internal byte DuelRoomDifficulty;
    // 上一場決鬥房號, 新房隨機分配時避開, 避免AI對手種子連續重複。
    internal ushort DuelLastRoomId;
    internal int DuelArcadeWins;
    internal int DuelArcadeTotal;
    internal int DuelArcadeRound;
    internal bool DuelArcadeCleared;
    // 世界树任务已接但人在活动城镇外时，每会话只自动传送一次，避免出村后被拉回。
    internal bool WorldTreeQuestTeleported;

    public byte[]? AuctionSearchRequest;
    public ushort AuctionSearchOpcode=186;

    public string? RemoteAddress;

	public List<CharRow> Roster = new List<CharRow>();

	public CharRow? Selected;
    internal int AssaultPotionClears;
    internal long JoannPotion;
    internal int JoannPotionClears;
    internal (int Owner,uint Dungeon,DateTimeOffset Entered,uint Map,int Room,long Item)? OwlCargo;
    internal long JoannReadyAt;
    internal long AssaultPotionReadyAt;
    internal long PortableAmplifyReadyAt;
    internal (int Character,byte List,ushort Slot,uint Item,ushort Material,long Until) LastRemodel;
    internal (int Character,byte List,ushort Slot,uint Item,long Until) LastLightRoll;
    internal readonly Dictionary<int,long> PotionReadyAt = new();

	public string Phase = "CharacterList";
    internal (int Character,int Page,Dictionary<int,bool> Entries)? LastSkillSeals;
	// 副本日誌記憶體緩衝（Boss結算/回城/斷線/上限才落檔）。
	internal FileLog.DungeonLogBuffer? DungeonLog;
	internal bool DungeonLogSettlementFlushed;
    // N2 mode1 重建角色會清掉客戶端 Buff 強化登記，置位後於本次請求尾部恢復。
    internal bool SwitchRestorePending;
    internal bool ItemLockRestorePending;
    internal bool ComboRestorePending;
    // 已檢查過契約的存檔列；存檔列一換（獲得道具、換角、收信）就再檢查一次。
    internal CharRow ContractsCheckedRow;

	public uint Town = 38u;

	public uint Area;
    internal (int Owner,uint Quest,uint Town,uint Area,long Tick)? PendingStoryWalk;
    internal (int Owner,byte Profession,uint Town,uint Area,uint Price)? ExpertStall;

	public int X = 1677;

	public int Y = 222;

	public byte Dir = 5;

	// DIAG fix-exit-return: town position before entering the dungeon, so
	// op42 returns the player to the pre-entry spot (defaults = old hardcoded
	// Elvenguard point, used only if op16 never saved a position).
	public uint PreDungeonTown = 38u;

	public uint PreDungeonArea = 2u;

	public int PreDungeonX = 131;

	public int PreDungeonY = 249;

	public byte PreDungeonDir = 5;

	// DIAG fix-boss-clear: noti 31 already sent for this dungeon run.
	internal RaidTitleProgress RaidTitles;
	// 只用在補發奧茲瑪階段獎勵的臨時副本，正式連線永遠是 false。
	internal bool OzmaPhaseGrant;
	public bool SettlementStarted = false;

	public bool SettlementPublished = false;
    public uint EntryPetSerial;
    internal bool MaterialRunPaid;
    public int PetFatiguePaid;
	public SettlementCardRound? CardRound;
	public int FreeCardIndex=-1, PaidCardIndex=-1;
	public bool CardScrollReady;

	// DIAG ticket507-awaken: UTC time of the last successful ticket use
	// (awakening tickets, 1000ms cooldown per S100 UseCompletionTicket).
	public DateTimeOffset LastTicketUse;
	public DateTimeOffset LastAirshipUse;
	public int AirshipUser;
	public DateTimeOffset AutoCardDue; public bool CardLayoutReady;
	// 祭壇/悲嘆專用結算頁播完後伺服器主動回城（100客戶端不回C72選單，
	// 11:41日誌208/209/37全送仍暗屏靠ESC C42退出）。Run以物件身分守衛，
	// 玩家先手動回城/再挑戰換了run就不觸發。
	public DateTimeOffset SettlementAutoReturnDue; public object? SettlementAutoReturnRun;
	public bool FreeCardClaimed;
	public bool PaidCardRevealed;

	// DIAG fix-settle31: UTC time the current dungeon run started (stamped
	// in op16). op46 uses it for the PLAY_RESULT clear time (elapsed ms).
	public DateTimeOffset DungeonEnteredAt;
    // 同一次進圖可能多次進入 DungeonSelect，也可能折返第 0 房；只按本人本局
    // 記首房技能同步，過門不再重送技能頁與換裝登記。
    internal (int Character, long Entry) RoomSkillsSent;
    internal ushort? EpicMachineSeq;
    internal long EpicMachineFrame;
    internal readonly Queue<(int Char,ushort Op,ushort Seq,long Frame,byte[] Data)> EpicMachineOpens=new();
    internal (int Character,uint Dungeon,DateTimeOffset Entered) CombatTitleRun;
    internal readonly HashSet<(ushort Quest,ushort Sequence)> CombatTitleReports=new();
    internal ushort TrialSequence;
    internal DateTimeOffset PaidRevivalEntry;
    internal DateTimeOffset SpecialRewardEntry;
    internal byte[] LastActivityDisplay=Array.Empty<byte>();
    internal GameServer.FestivalSample? FestivalSample;
    // 水果礼盒寄出后再补一次邮箱提醒的时刻与收件角色。
    internal (long Tick,int Character) FruitReminder;
    internal (int Character,int Week,long Revision)? WeeklyView;
    internal (int Character,long Day,long Revision)? BattlePassView;
    internal GameServer.Ring? ElfRing;
    internal string? ElfRingAccount;
    internal TownBeast? Beast;
    internal GameServer.JarView? JarsShown;
    internal GameServer.JourneyView? JourneyShown;
    internal GameServer.KnightTrip? KnightTrip;
    internal long DanjinTownSpeedUntil;
    internal string? PrivilegeAccount;
    internal DateTimeOffset PrivilegeFrom, PrivilegeTo;
    internal (int Character,int Day,bool Enabled,DateTimeOffset Start)? PrivilegeView;
    internal long PrivilegeTravelReady;
    internal DateTimeOffset TracePrivilege;
    internal long PrivilegeBuffEntry;

	// DIAG fix-exit-avatar2: op2 sent on op42 exit is discarded by the client
	// mid-transition (fashion stays missing in town). Re-send it on the
	// client's first op31 after entering town, when the client is fully in
	// town and consumes the refresh.
	public bool NeedTownAvatarResend = false;

	public uint DungeonId;
    internal (int Character,uint Dungeon,long Tick,byte[] Body)? PreviousEventSkill;
    internal (int Character,uint Dungeon,uint Room,long At,int Count)? PaidSkillCubes;

    internal GrowthDungeons.Run? GrowthRun;
    internal LevelAcceleration.Run? AccelerationRun;
    internal ElfForest.Run ForestRun;
    internal (string Account,int Character,int Day)? ForestSpiceChecked;

	public byte DungeonDifficulty;

	public bool OculusMovieDone; public int OculusNotifyState=-1; public (uint Item,uint Count)[] OculusRewards=Array.Empty<(uint,uint)>();
	public (uint Item,uint Count)[] EvildomRewards=[];
	public (uint Item,uint Count)[] ExileRewards=Array.Empty<(uint,uint)>(); public (uint Item,uint Count)[] ExileTalismanRewards=Array.Empty<(uint,uint)>();
	public (uint Item,uint Count)[] BlackCrowRewards=Array.Empty<(uint,uint)>();
	internal (CharRow Row, CharStore.PurgatoryTarget Target, byte Rolled)? PendingChangeAbility;
	public (uint Item,uint Count)[] SiroccoRewards=Array.Empty<(uint,uint)>();
	public bool TrophiesShown;
	public DateTimeOffset BurningEntry;
	internal readonly FiendBoard FiendBoard=new();
	public (uint Item,uint Count)[] OzmaRewards=Array.Empty<(uint,uint)>();
	public (uint Item,uint Count)[] PreyRewards=Array.Empty<(uint,uint)>();
	public CosmoFiendWarRun CosmoFiend; public (uint Item,uint Count)[] CosmoFiendRewards=Array.Empty<(uint,uint)>();
	public int MiangPlacedSlot = -1;
    internal int MiangPlacedOwner;
    internal JadeItem MiangPreview;
	public int MiangFundingPrice = 0;
	public MiangRunState? MiangRun;
	public DateTimeOffset OculusGridReplayDue; public uint OculusGridReplayMap;
	public bool SpecialPeerActorsInitialized;
    public HashSet<int> ThroneVisibleActors = new();
	public uint SpecialPeerReadyMap, SpecialPeerPublishedMap; public bool PlayerDead; public Dictionary<uint,DungeonGroundDrop> GroundDrops=new(); public bool AutoPickupBusy, AutoPickupWorker; public readonly Dictionary<uint,long> AutoPickupQueue=new(); public HashSet<string> AutoPickupPrompted=new(); public uint CardEquipment; public bool WisdomLootGranted; public DungeonRewards.WisdomPlan? WisdomRewardPlan; public bool WisdomPillarInitialized; public List<(long Item,long Count)>? WisdomLootPlan; public uint WisdomBossMap; public uint MapId;

	public int Kills;

	public int Room;

	public int Op43Count;

	public HashSet<uint> PickedDrops = new HashSet<uint>();

	public HashSet<uint> RoomKills = new HashSet<uint>();

    // Only a completed load (C37) establishes a room that the client can reuse.
    internal readonly Dictionary<(byte X, byte Y), uint> LoadedRooms = new();
    internal (byte X, byte Y, uint Map)? PendingRoom;
    internal RoomLoadTiming? RoomLoad;

	// DIAG fix-cleared-room: actor IDs killed per MapId in this dungeon run.
	// A room re-entered after all its monsters died stays empty.
	public Dictionary<uint, HashSet<uint>> KilledByMap = new Dictionary<uint, HashSet<uint>>();

    // A quest object uses its PVF code. Several copies can share one map.
    internal readonly Dictionary<(uint Map, uint Code), int> DestroyedQuestObjects = new();
    // Native special-passive-object material reports already consumed in
    // this run, keyed by the client report stamp (C39 +39). A replayed
    // report must not consume another placement or roll again.
    internal readonly HashSet<(uint Map, uint Code, ushort Stamp)> PowerObjectStamps = new();
    // C16 classic-hell option (Field7=1) on the current entry request.
    internal bool ClassicHellRequested;
    internal QuestObjects.EarlyReport PendingStoryObject;
    internal StoryDummy.EarlyDeath PendingStoryDummy;
    internal uint StoryCinematicQuest;

	public bool Op31Sent;

	public uint PartyId;
    public ushort SpecialPartyMode;
    public int SpecialRunMembers; public uint SpecialRunPartyId; public byte SpecialRunKind; public EvildomRun Evildom; public OculusRun Oculus;
	public OzmaRun? Ozma;
	public PreyRun? Prey;
	public AntonRaid? Anton;
	public Guid AntonVisitToken;
	// 安徒恩每連線已送狀態（共用 raid 物件上不可放，否則只有第一人收到更新）。
	public AntonWireState AntonWire = new AntonWireState();
	public ExileRun? Exile;
	public BlackCrowRun? BlackCrow;
	public SiroccoChallengeRun? SiroccoChallenge;
	public SiroccoRun? Sirocco;

    public readonly ConcurrentDictionary<int,byte> KnownTownActors = new();

	public Stream? Stream;

    internal long LastPassBonusAt;

	public readonly SemaphoreSlim SendLock = new SemaphoreSlim(1, 1);

	public PartyUdp.UdpEndpoint? UdpEndpoint;

	public byte? LastUdpHostSlot;

	public List<uint> AcceptedQuests = new List<uint>();

	public bool BackpackInitSent;

    public bool TownAvatarRefreshPending;

    // 回城自動處理裝備的防重複觸發戳（同角色 1.5 秒內只跑一次）。
    public int LastTownCleanupChar;
    public long LastTownCleanupTick;

	internal readonly Dictionary<ushort, int> InteractionTraceCounts = new();

	internal ushort? GoodsSequence;
	internal (int Owner, byte[] Body)? PendingCashOrder;
	internal long GoodsFrame;
	internal bool FatigueNoticeSent;
	internal bool PendingEpicWishes;
	internal GuildDungeonVisit GuildVisit;
	internal volatile bool Closing;
	internal bool ExitHandled;
	internal bool RosterReleased { get; set; }
	internal bool RaidMapOpen;
	internal int AccelerationHintLevel;
	internal (int Owner,int Stage)? AccelerationTrip;
	internal (uint Id, DateTimeOffset Start, bool Active, bool Locked) OzmaZoneView;
	internal (uint Id, DateTimeOffset Start, bool Active, bool Locked) OzmaSanityZoneView;
	internal byte[] RaidBoardView;
	internal uint RaidBoardDue;
	internal bool RaidBoardStopped;
	internal readonly Queue<(int Owner, ushort Op, ushort Seq, long Frame, byte[] Data)> GoodsReceipts = new();
	// Dedicated Tayberrs material-card settlement. Transient session projections
	// of the durable receipts in character state, never the source of truth.
	internal bool TayberrsSettlement;
	internal TayberrsFrozenReward? TayberrsCard;
	internal TayberrsFrozenPaid? TayberrsPaid;

	public ushort Seq;
}

