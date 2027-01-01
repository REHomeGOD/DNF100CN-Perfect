using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public static class Program
{
	public static async Task<int> Main(string[] args)
	{
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		try
		{
			string root = Directory.GetCurrentDirectory();
			int num = Array.IndexOf(args, "--root");
			if (num >= 0)
			{
				if (num + 1 >= args.Length)
				{
					throw new ArgumentException("--root requires a directory");
				}
				root = Path.GetFullPath(args[num + 1]);
			}
			Directory.CreateDirectory(root);
			FileLog fileLog = new FileLog(root);
			string text = args.FirstOrDefault() ?? "status";
			AppConfig appConfig = AppConfig.Load(root, fileLog);
			int ipArg = Array.IndexOf(args, "--game-ip");
			if (ipArg >= 0 && !string.IsNullOrWhiteSpace(args.ElementAtOrDefault(ipArg + 1)))
				appConfig.PublicAddress = args[ipArg + 1].Trim();
			if (string.IsNullOrWhiteSpace(appConfig.PublicAddress))
				appConfig.PublicAddress = IPAddress.Loopback.ToString();
			switch (text)
			{
			case "mileage-selftest":
			{
				string mileageTest = GameServer.MileageSelfTest();
				Console.WriteLine(mileageTest);
				return mileageTest.Contains(" PASS ") ? 0 : 1;
			}
			case "guide-6404-selftest":
			{
				string guideTest = CharStore.GuideQuestSelfTest();
				Console.WriteLine(guideTest);
				return guideTest.Contains(" PASS ") ? 0 : 1;
			}
			case "channel-selftest":
			{
				string channelTest = ChannelTable.SelfTest();
				Console.WriteLine(channelTest);
				return channelTest.Contains(" PASS ") ? 0 : 1;
			}
			case "login-selftest":
				Console.WriteLine(AuthPending.SelfTest());
				Console.WriteLine(CareerKeys.SelfTest());
				Console.WriteLine(GameServer.CareerStateSelfTest());
				return 0;
			case "party-selftest":
				Console.WriteLine(GameServer.PartySelfTest());
				Console.WriteLine(GameServer.CharacterInfoSelfTest());
				Console.WriteLine(GameServer.TradeSelfTest());
				return 0;
			case "party-dungeon-selftest":
			{
				string partyDungeonTest = GameServer.PartyDungeonSelfTest();
				Console.WriteLine(partyDungeonTest);
				return partyDungeonTest.Contains(" PASS ") ? 0 : 1;
			}
			case "shop-selftest":
			{
				string shopTest = GiftCatalog.ShopSelfTest();
				Console.WriteLine(shopTest);
				return shopTest.Contains(" PASS ") ? 0 : 1;
			}
			case "gift-selftest":
			{
				string giftTest = GiftCatalog.SelfTest();
				Console.WriteLine(giftTest);
				return giftTest.Contains(" PASS ") ? 0 : 1;
			}
			case "duel-data-selftest":
			{
				string duelTest = CharStore.DuelDataSelfTest();
				Console.WriteLine(duelTest);
				return duelTest.Contains(" PASS ") ? 0 : 1;
			}
			case "dungeon-log-selftest":
			{
				string logTest = FileLog.SelfTest();
				Console.WriteLine(logTest);
				return logTest.Contains(" PASS ") ? 0 : 1;
			}
			case "chat-selftest":
				Console.WriteLine(GameServer.ChatSelfTest());
				return 0;
			case "combo-selftest":
			{
				string comboTest = GameServer.ComboSelfTest();
				Console.WriteLine(comboTest);
				return comboTest.Contains(" PASS ") ? 0 : 1;
			}
			case "weapon-glow-selftest":
			{
				string glowTest = GameServer.WeaponGlowSelfTest();
				Console.WriteLine(glowTest);
				return glowTest.Contains(" PASS ") ? 0 : 1;
			}
			case "avatar-selftest":
			{
				string avatarTest = CharStore.AvatarSocketSelfTest();
				Console.WriteLine(avatarTest);
				return avatarTest.Contains(" PASS ") ? 0 : 1;
			}
#if CN100_SHORTCUTS
			case "companion-selftest":
			{
				string companionTest = CharStore.CompanionSelfTest();
				Console.WriteLine(companionTest);
				return companionTest.Contains(" PASS ") ? 0 : 1;
			}
#endif
			case "mock-battle-selftest":
			{
				string mockTest = GameServer.MockBattleSelfTest();
				Console.WriteLine(mockTest);
				return mockTest.Contains(" PASS ") ? 0 : 1;
			}
			case "ozma-reward-selftest":
			{
				string ozmaRewardTest = OzmaRun.MultiRewardSelfTest();
				Console.WriteLine(ozmaRewardTest);
				return ozmaRewardTest.Contains(" PASS ") ? 0 : 1;
			}
			case "imperial-knight-selftest":
			{
				string knightTest = CharStore.ImperialKnightSelfTest();
				Console.WriteLine(knightTest);
				return knightTest.Contains(" PASS ") ? 0 : 1;
			}
			case "talismans053-selftest":
			{
				string t053Test = ModCareers.Talismans053SelfTest();
				Console.WriteLine(t053Test);
				return t053Test.Contains(" PASS ") ? 0 : 1;
			}
			case "ruby-selftest":
			{
				string rubyTest = RubyFloor03.SelfTest();
				Console.WriteLine(rubyTest);
				return rubyTest.Contains(" PASS ") ? 0 : 1;
			}
			case "vending-selftest":
			{
				string vendingTest = CharStore.VendingSelfTest();
				Console.WriteLine(vendingTest);
				return vendingTest.Contains(" PASS ") ? 0 : 1;
			}
			case "character-delete-selftest":
			{
				string deleteTest = CharStore.GmDeleteSelfTest();
				Console.WriteLine(deleteTest);
				return deleteTest.Contains(" PASS ") ? 0 : 1;
			}
			case "friend-selftest":
			{
				string friendTest = GameServer.FriendSelfTest();
				Console.WriteLine(friendTest);
				return friendTest.Contains(" FAIL") ? 1 : 0;
			}
			case "guild-selftest":
				Console.WriteLine(GameServer.GuildSelfTest());
				return 0;
			case "duel-selftest":
				Console.WriteLine(GameServer.DuelSelfTest());
				return 0;
			case "awakening-selftest":
				Console.WriteLine(AwakeningSp.SelfTest());
				Console.WriteLine(CharStore.SkillResetSelfTest());
				Console.WriteLine(CharStore.SkillBookSelfTest());
				Console.WriteLine(AwakeningSp.ThirdPriceSelfTest());
				Console.WriteLine(AwakeningSp.CareerPassiveSelfTest());
				Console.WriteLine(TpTraining.SelfTest());
				Console.WriteLine(SirocoStory.SelfTest());
				return 0;
			case "announcement-selftest":
				Console.WriteLine(GameServer.AnnouncementSelfTest());
				return 0;
			case "consumable-selftest":
				GameServer.SummerJuiceSelfTest03();
				Console.WriteLine(EpicProductionCN.SelfTest());
			{
				string consumableTest = GameServer.ConsumableSelfTest();
				Console.WriteLine(consumableTest);
				return consumableTest.Contains(" PASS ") ? 0 : 1;
			}
			case "quest-selftest":
				Console.WriteLine(QuestCatalog.SelfTest());
				return 0;
			case "quest-perf":
				Console.WriteLine(QuestCatalog.PerfSelfTest());
				return 0;
			case "power-object-selftest":
			{
				string powerTest = GameServer.PowerObjectSelfTest();
				Console.WriteLine(powerTest);
				return powerTest.Contains(" PASS ") ? 0 : 1;
			}
			case "classic-hell-selftest":
			{
				string hellTest = GameServer.ClassicHellSelfTest();
				Console.WriteLine(hellTest);
				return hellTest.Contains(" PASS ") ? 0 : 1;
			}
			case "guidance-selftest":
			{
				string guidanceTest = CharStore.GuidanceSelfTest();
				Console.WriteLine(guidanceTest);
				return guidanceTest.Contains(" PASS ") ? 0 : 1;
			}
			case "rift-admission-selftest":
			{
				string riftTest = RiftAdmissionPolicy.SelfTest();
				Console.WriteLine(riftTest);
				return riftTest.Contains(" PASS ") ? 0 : 1;
			}
			case "elven-aria-multibuy-selftest":
			{
				string elvenTest = GameServer.ElvenAriaMultiBuySelfTest();
				Console.WriteLine(elvenTest);
				return elvenTest.Contains(" PASS ") ? 0 : 1;
			}
			case "gift-replay-selftest":
			{
				string giftReplayTest = GameServer.GiftReplaySelfTest();
				Console.WriteLine(giftReplayTest);
				return giftReplayTest.Contains(" PASS ") ? 0 : 1;
			}
			case "adjust-terranium-replay-selftest":
			{
				string adjustTerraniumTest = GameServer.AdjustTerraniumReplaySelfTest();
				Console.WriteLine(adjustTerraniumTest);
				return adjustTerraniumTest.Contains(" PASS ") ? 0 : 1;
			}
			case "replay-batch-selftest":
			{
				string replayBatchTest = GameServer.ReplayBatchSelfTest();
				Console.WriteLine(replayBatchTest);
				return replayBatchTest.Contains(" PASS ") ? 0 : 1;
			}
			case "pickup-broadcast-selftest":
			{
				string broadcastTest = GameServer.PickupBroadcastSelfTest();
				Console.WriteLine(broadcastTest);
				return broadcastTest.Contains(" PASS ") ? 0 : 1;
			}
			case "auto-pickup-selftest":
			{
				string pickupTest = GameServer.AutoPickupSelfTest();
				Console.WriteLine(pickupTest);
				return pickupTest.Contains(" PASS ") ? 0 : 1;
			}
			case "acceleration-guide-selftest":
			{
				string result = CharStore.AccelerationGuideSelfTest();
				Console.WriteLine(result);
				return result.Contains(" PASS ") ? 0 : 1;
			}
			case "acceleration-drop-selftest":
			{
				string result = DungeonRewards.AccelerationDropSelfTest();
				Console.WriteLine(result);
				return result.Contains(" PASS ") ? 0 : 1;
			}
			case "skill-switch-selftest":
			{
				string result = CharStore.SkillSwitchSelfTest();
				Console.WriteLine(result);
				return result.Contains(" PASS ") ? 0 : 1;
			}
			case "anton-multi-selftest":
			{
				string result = AntonMultiSelfTest.Run();
				Console.WriteLine(result);
				return result.Contains(" PASS ") ? 0 : 1;
			}
			case "raid-trophy-selftest":
			{
				string result = CharStore.RaidTrophySelfTest();
				Console.WriteLine(result);
				return result.Contains(" PASS ") ? 0 : 1;
			}
			case "fiend-board-selftest":
			{
				string result = CosmoFiendWarRun.BoardSelfTest();
				string fieldResult = CosmoFiendWarRun.FieldSelfTest();
				Console.WriteLine(fieldResult);
				if (!fieldResult.Contains(" PASS ")) return 1;
				Console.WriteLine(result);
				return result.Contains(" PASS ") ? 0 : 1;
			}
			case "burning-selftest":
			{
				string result = CharStore.BurningFatigueSelfTest();
				Console.WriteLine(result);
				return result.Contains(" PASS ") ? 0 : 1;
			}
			case "epic-book-selftest":
			{
				string epicBookTest = EpicBookSelfTest.Run();
				Console.WriteLine(epicBookTest);
				return epicBookTest.Contains(" PASS ") ? 0 : 1;
			}
			case "auction-selftest":
			{
				string auctionTest = GameServer.AuctionSelfTest();
				Console.WriteLine(auctionTest);
				return auctionTest.Contains(" PASS ") ? 0 : 1;
			}
			case "stack-merge-selftest":
			{
				string stackTest = CharStore.StackMergeSelfTest();
				Console.WriteLine(stackTest);
				return stackTest.Contains(" PASS ") ? 0 : 1;
			}
			case "account-cargo-selftest":
			{
				string cargoTest = AccountCargoPolicy.SelfTest();
				Console.WriteLine(cargoTest);
				return cargoTest.Contains(" PASS ") ? 0 : 1;
			}
			case "soul-crystal-selftest":
			{
				string soulTest = CharStore.SoulCrystalSelfTest();
				Console.WriteLine(soulTest);
				return soulTest.Contains(" PASS ") ? 0 : 1;
			}
			case "save-selftest":
				Console.WriteLine(CharStore.SaveSelfTest());
				return 0;
			case "perks-selftest":
				Console.WriteLine(SoloPerks.SelfTest());
				return 0;
			case "growth-selftest":
				Console.WriteLine(AdventureRules.RecommendedSelfTest());
				Console.WriteLine(AdventureRules.CapsuleSelfTest());
				Console.WriteLine(GameServer.WisdomClearSelfTest());
				Console.WriteLine(GameServer.WisdomStoryPassJourneySelfTest());
				return 0;
			case "pet-selftest":
			{
				string petTest = CharStore.PetSelfTest();
				Console.WriteLine(petTest);
				return petTest.Contains(" PASS ") ? 0 : 1;
			}
			case "arad-conquest-selftest":
			{
				string aradTest = AradCampaign.ConquestSelfTest();
				Console.WriteLine(aradTest);
				return aradTest.Contains(" PASS ") ? 0 : 1;
			}
						case "convenience-selftest":
			{
				string repairTest = GameServer.TownRepairSelfTest();
				string qualityTest = CharStore.GearQualitySelfTest();
				string plus15Test = CharStore.GearPlus15SelfTest();
				Console.WriteLine(repairTest);
				Console.WriteLine(qualityTest);
				Console.WriteLine(plus15Test);
				string graduationTest = CharStore.GraduationSelfTest();
				Console.WriteLine(graduationTest);
				return repairTest.Contains(" PASS ") && qualityTest.Contains(" PASS ") && plus15Test.Contains(" PASS ") && graduationTest.Contains(" PASS ") ? 0 : 1;
			}
			case "run":
				return await RunAsync(root, appConfig, fileLog);
			case "start":
				return Start(root, fileLog);
			case "stop":
				return Stop(root, fileLog);
			case "status":
				return Status(root, appConfig, fileLog);
			case "preflight":
				return Preflight(root, appConfig, fileLog);
			case "initialize-db":
			{
				CharStore charStore3 = new CharStore(appConfig, fileLog, root);
				var (flag2, text4) = charStore3.InitializeDb();
				fileLog.Write("initialize-db " + (flag2 ? "PASS " : "FAIL ") + text4 + " backend=" + charStore3.Backend);
				return (!flag2) ? 1 : 0;
			}
			case "validate-db":
			{
				CharStore charStore2 = new CharStore(appConfig, fileLog, root);
				var (flag, text3) = charStore2.ValidateDb();
				fileLog.Write("validate-db " + (flag ? "PASS " : "FAIL ") + text3 + " backend=" + charStore2.Backend);
				return (!flag) ? 1 : 0;
			}
			case "create-account":
			{
				string[] array = args.Where((string a) => a != "--root" && a != root).ToArray();
				if (array.Length < 3)
				{
					Console.WriteLine("usage: create-account <account> <password> [--root <dir>]");
					return 1;
				}
				using var saveLock = LockState(root);
				CharStore charStore = new CharStore(appConfig, fileLog, root);
				charStore.CreateAccount(array[1], array[2]);
				charStore.FlushPendingSave();
				fileLog.Write("create-account " + array[1] + " backend=" + charStore.Backend);
				return 0;
			}
			default:
				Console.WriteLine("Commands: run | start | stop | status | preflight | initialize-db | validate-db | create-account <account> <password>");
				Console.WriteLine("Options: --root <dir>  (100CN local only)");
				return 1;
			}
		}
		catch (Exception value)
		{
			Console.Error.WriteLine(value);
			return 1;
		}
	}

	private static string PidPath(string root)
	{
		return Path.Combine(root, "state", "server.pid");
	}

	private static string ReadyPath(string root)
	{
		return Path.Combine(root, "state", "ready");
	}

	private static string StopPath(string root) => Path.Combine(root, "state", "stop.request");

	private static FileStream LockState(string root)
	{
		Directory.CreateDirectory(Path.Combine(root, "state"));
		return File.Open(Path.Combine(root, "state", "server.lock"), FileMode.OpenOrCreate,
			FileAccess.ReadWrite, FileShare.None);
	}

	private static int[] GamePorts(AppConfig cfg, ChannelTable table) =>
		table.Endpoints.Select(e => e.Port).Append(cfg.GamePort).Distinct().Order().ToArray();

	private static TcpListener Listen(int port, List<TcpListener> listeners)
	{
		var listener = new TcpListener(IPAddress.Any, port);
		try { listener.Start(); }
		catch (SocketException e)
		{
			listener.Stop();
			throw new IOException($"本机端口 {port} 无法启动。{e.Message}", e);
		}
		listeners.Add(listener);
		return listener;
	}

	// 频道地址由目录下发。保留固定登录、主服、中继地址及其他频道的原编号，
	// 附加端口冲突时直接持有替代监听，避免先探测再绑定产生时间差。
	private static (ChannelTable Table, TcpListener[] Games) BindGamePorts(
		AppConfig cfg, ChannelTable table, FileLog log, List<TcpListener> listeners)
	{
		var ports = GamePorts(cfg, table);
		var reserved = new HashSet<int> { cfg.ChannelPort, cfg.RelayPort, cfg.GmPort, AuthHttpHost.Port, GmHttpHost.Port };
		var unavailable = new HashSet<int>(ports);
		unavailable.UnionWith(reserved);
		var moved = new Dictionary<int, int>();
		int next = ChannelTable.ExtraPortStart;
		bool TryListen(int port, out TcpListener listener)
		{
			try { listener = Listen(port, listeners); return true; }
			catch (IOException e) when (e.InnerException is SocketException
				{ SocketErrorCode: SocketError.AddressAlreadyInUse or SocketError.AccessDenied })
			{
				listener = null;
				return false;
			}
		}
		TcpListener Bind(int port)
		{
			if (port == cfg.GamePort)
				return Listen(port, listeners);
			if (!reserved.Contains(port) && TryListen(port, out var original)) return original;
			while (next < ChannelTable.ExtraPortLimit)
			{
				int candidate = next++;
				if (unavailable.Contains(candidate) || !TryListen(candidate, out var target)) continue;
				moved.Add(port, candidate);
				var def = table.Endpoints.First(e => e.Port == port).Def;
				log.Write($"频道 {def.Group}/{def.Id} {def.Name} 的本机端口 {port} 被占用或保留，本次改用 {candidate}。");
				return target;
			}
			throw new IOException($"附加频道端口 {port} 不可用，未能分配其他本机端口。");
		}
		var games = ports.Select(Bind).ToArray();
		return (moved.Count == 0 ? table : new ChannelTable(table, moved), games);
	}

	private static async Task<int> RunAsync(string root, AppConfig cfg, FileLog log)
	{
		using var stateLock = LockState(root);
		ModCatalog.LoadForSession(fileLog: log);
		using var cts = new CancellationTokenSource();
		var listeners = new List<TcpListener>();
		var workers = new List<Task>();
		GmPipeHost gm = null;
		string pid = Environment.ProcessId.ToString();
		void OnCancel(object sender, ConsoleCancelEventArgs e)
		{
			e.Cancel = true;
			cts.Cancel();
		}

		File.Delete(ReadyPath(root));
		File.Delete(StopPath(root));
		File.WriteAllText(PidPath(root), pid);
		Console.CancelKeyPress += OnCancel;
		try
		{
			var store = new CharStore(cfg, log, root);
			string script = Path.Combine(root, cfg.ChannelScriptPath);
			if (!File.Exists(script)) throw new FileNotFoundException("缺少频道表", script);
			var table = ChannelTable.Load(script, log, store.ActivitySwitches.Enabled(NeoDimensionCN.Event));
			if (table.Endpoints.Count == 0) throw new InvalidDataException("频道表无可用频道");
			var channel = Listen(cfg.ChannelPort, listeners);
			var bound = BindGamePorts(cfg, table, log, listeners);
			table = bound.Table;
			var games = bound.Games;
			var relay = Listen(cfg.RelayPort, listeners);
			log.Write($"freshroot starting backend={store.Backend} channels={table.Channels.Count} public={cfg.PublicAddress} ports={string.Join(",", listeners.Select(l => ((IPEndPoint)l.LocalEndpoint).Port))}");
			var pending = new AuthPending();
			var game = new GameServer(cfg, store, log, pending, table, new ChannelHandoff(log));
			var auth = new AuthHttpHost(store, log, pending, game);
			workers.Add(auth.RunAsync(cts.Token));
			gm = new GmPipeHost(root, new GmApplication(store, game, log, root), log)
			{
				ProfileLogin = (pipe, payload) => SoloLogin.AuthorizeProfile(pipe, payload, store, pending)
			};
			gm.Start();
			// GM 熱更新通道（Linux/雲端工作台用）：只綁 loopback + token。
			// 綁定失敗不擋遊戲服啟動，工作台會回退停服寫入並明確提示。
			if (GmHttpHost.Enabled)
			{
				try { workers.Add(new GmHttpHost(root, new GmApplication(store, game, log, root), log).RunAsync(cts.Token)); }
				catch (Exception ex) { log.Write("gm-http unavailable: " + ex.Message); }
			}
			workers.Add(new ChannelServer(cfg, table, log, _ => 0u).RunAsync(channel, cts.Token));
			workers.Add(game.RunRelayAsync(relay, cts.Token));
			// One-shot ledger repair; not a worker (WhenAny would stop the server).
			_ = Task.Run(async () => { try { await game.ReconcileElvenAriaMultiBuyAsync(); } catch (Exception ex) { log.Write("elven-aria-reconcile failed: " + ex.Message); } });
			workers.AddRange(games.Select(listener => game.RunAsync(listener, cts.Token)));
			// A completed placeholder would immediately stop the server via Task.WhenAny.
			if (GameServer.AuctionServicesEnabled)
			{
				workers.Add(game.StartAuctionBot(cts.Token));
				log.Write($"auction-services open items=1 consignment=1 bot={(GameServer.AuctionBotEnabled?1:0)}");
			}
			else
				log.Write("auction-services closed items=0 consignment=0 bot=0");
			var serviceEnded = Task.WhenAny(workers);
			log.Write("freshroot ready");
			File.WriteAllText(ReadyPath(root), pid);
			while (!cts.IsCancellationRequested)
			{
				if (serviceEnded.IsCompleted)
				{
					await await serviceEnded;
					throw new IOException("本地服务意外退出");
				}
				if (File.Exists(StopPath(root)) && File.ReadAllText(StopPath(root)).Trim() == pid) break;
				await Task.Delay(250, cts.Token);
			}
		}
		catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
		catch (Exception ex)
		{
			log.Write($"本机服务异常退出 {ex.GetType().Name} {ex.Message}");
			throw;
		}
		finally
		{
			Console.CancelKeyPress -= OnCancel;
			File.Delete(ReadyPath(root));
			cts.Cancel();
			try
			{
				if (gm != null) await gm.StopAsync();
				try { await Task.WhenAll(workers); }
				catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
			}
			finally
			{
				foreach (var listener in listeners) listener.Stop();
				File.Delete(StopPath(root));
				File.Delete(PidPath(root));
				log.Write("freshroot stopped");
			}
		}
		return 0;
	}

	private static int Start(string root, FileLog log)
	{
		var info = new ProcessStartInfo(Environment.ProcessPath)
		{
			WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true
		};
		if (Path.GetFileNameWithoutExtension(info.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
			info.ArgumentList.Add(typeof(Program).Assembly.Location);
		info.ArgumentList.Add("run");
		info.ArgumentList.Add("--root");
		info.ArgumentList.Add(root);
		using var child = Process.Start(info);
		log.Write($"start spawned pid={child.Id}");
		for (int i = 0; i < 200 && !child.HasExited; i++)
		{
			if (File.Exists(ReadyPath(root)) && File.ReadAllText(ReadyPath(root)).Trim() == child.Id.ToString()) return 0;
			Thread.Sleep(100);
		}
		return 1;
	}

	private static int Stop(string root, FileLog log)
	{
		string path = PidPath(root);
		if (!File.Exists(path) || !int.TryParse(File.ReadAllText(path), out int pid)) return 1;
		// Only the server holding this save directory lock can consume this request.
		string tmp = StopPath(root) + "." + Environment.ProcessId;
		File.WriteAllText(tmp, pid.ToString());
		File.Move(tmp, StopPath(root), true);
		for (int i = 0; i < 200; i++)
		{
			if (!File.Exists(path) || File.ReadAllText(path).Trim() != pid.ToString()) return 0;
			Thread.Sleep(100);
		}
		log.Write("stop timeout, no process was force-killed");
		return 1;
	}

	private static int Status(string root, AppConfig cfg, FileLog log)
	{
		string path = PidPath(root);
		bool flag = false;
		if (File.Exists(path) && int.TryParse(File.ReadAllText(path).Trim(), out var result))
		{
			try
			{
				flag = !Process.GetProcessById(result).HasExited;
			}
			catch
			{
				flag = false;
			}
		}
		bool flag2 = flag && File.Exists(ReadyPath(root)) && File.ReadAllText(ReadyPath(root)) == File.ReadAllText(path);
		log.Write($"status alive={flag} ready={flag2} channelPort={cfg.ChannelPort} gamePort={cfg.GamePort} log={log.Path}");
		Console.WriteLine(JsonSerializer.Serialize(new
		{
			alive = flag,
			ready = flag2
		}));
		return (!flag) ? 1 : 0;
	}

	private static int Preflight(string root, AppConfig cfg, FileLog log)
	{
		int fails = 0;
		var store = new CharStore(cfg, log, root);
		var script = Path.Combine(root, cfg.ChannelScriptPath);
		var channelTable = ChannelTable.Load(script, log, store.ActivitySwitches.Enabled(NeoDimensionCN.Event));
		Check("config", ok: true, $"channel={cfg.ChannelPort} game={cfg.GamePort} public={cfg.PublicAddress}");
		Check("channel-script", File.Exists(script) && channelTable.Endpoints.Count > 0,
			$"channels={channelTable.Channels.Count} endpoints={channelTable.Endpoints.Count}");
		var fixedPorts = GmHttpHost.Enabled
				? new[] { cfg.ChannelPort, cfg.RelayPort, AuthHttpHost.Port, GmHttpHost.Port }
				: new[] { cfg.ChannelPort, cfg.RelayPort, AuthHttpHost.Port };
		var listeners = new List<TcpListener>();
		try
		{
			var bound = BindGamePorts(cfg, channelTable, log, listeners);
			var ports = GamePorts(cfg, bound.Table).Concat(fixedPorts).ToArray();
			Check("ports-unique", ports.Distinct().Count() == ports.Length, $"loopback ports={ports.Length}");
			foreach (var port in GamePorts(cfg, bound.Table))
				Check("port-free", true, "127.0.0.1:" + port);
			foreach (var port in fixedPorts)
				Check("port-free", PortFree(port), "127.0.0.1:" + port);
		}
		catch (IOException e) { Check("port-free", false, e.Message); }
		finally { foreach (var listener in listeners) listener.Stop(); }
		Check("local-file", !store.PostgresUp, store.StateDir);
		return (fails != 0) ? 1 : 0;
		void Check(string name, bool ok, string detail)
		{
			log.Write($"preflight {name} {(ok ? "PASS" : "FAIL")} {detail}");
			if (!ok)
			{
				fails++;
			}
		}
	}

	private static bool PortFree(int port)
	{
		try
		{
			TcpListener tcpListener = new TcpListener(IPAddress.Any, port);
			tcpListener.Start();
			tcpListener.Stop();
			return true;
		}
		catch
		{
			return false;
		}
	}
}
