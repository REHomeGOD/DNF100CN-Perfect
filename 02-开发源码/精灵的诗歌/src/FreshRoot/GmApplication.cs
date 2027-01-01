using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed class GmApplication
{
	private readonly CharStore _store;

	private readonly GameServer _game;

	private readonly FileLog _log;

	private readonly string _root;

	public GmApplication(CharStore store, GameServer game, FileLog log, string root)
	{
		_store = store;
		_game = game;
		_log = log;
		_root = root;
	}

	public Task<object?> Dispatch(string operation, JsonElement payload)
	{
        if (operation is "fatigue" or "gold" or "cera" or "level" or "duel" or "quest-dungeons" or
            "quest-complete" or "quest-uncomplete" or "quest-level" or "gm-undo" or
            "gm-count-set" or "gm-count-reset" or "gm-gear-set" or "gm-gear-quality-all" or "gm-gear-plus15" or "gm-gear-enchant" or "gm-panel-edit")
            return _game.EditGmCharacterAsync(RequireCharacterId(payload),operation,payload,
                () => DispatchCore(operation,payload));
        return DispatchCore(operation,payload);
    }

    private async Task<object?> DispatchCore(string operation, JsonElement payload)
    {
		switch (operation)
		{
#if CN100_SHORTCUTS
		case "companion-gm-online":
		case "companion-gm-state":
		case "companion-gm-save":
		case "companion-gm-rename":
			return await _game.CompanionGmAsync(operation, payload);
#endif
		case "pickup-broadcast-status":
            return _game.PickupBroadcastStatus();
        case "pickup-broadcast-update":
            return _game.PickupBroadcastUpdate(payload);
        case "pickup-broadcast-test":
            return await _game.PickupBroadcastTestAsync();
		case "events-status":
            return _game.Activities.Read();
        case "events-update":
        {
            var revision=payload.GetProperty("revision").GetInt64();
            var master=payload.GetProperty("masterEnabled").GetBoolean();
            var current=_game.Activities.Read();
            var changes=payload.GetProperty("changes").EnumerateArray().Select(e=>{
                var id=e.GetProperty("id").GetUInt16();
                var existing=current.Events.FirstOrDefault(x=>x.Id==id);
                return new ActivityControl.Entry(id,e.GetProperty("name").GetString() ?? "",e.GetProperty("enabled").GetBoolean(),
                    ReadEventDate(e,"startUtc",existing?.StartUtc),ReadEventDate(e,"endUtc",existing?.EndUtc));
            }).ToArray();
            var result=_game.Activities.Update(revision,master,changes);
            _log.Write($"GM events-update revision={result.Revision} master={result.MasterEnabled} configured={result.Events.Length}");
            return result;
        }
        case "status":
			return Status();
		case "test-clear-room-now":
            if(!payload.TryGetProperty("developer",out var dev)||dev.ValueKind!=JsonValueKind.True)
                throw new InvalidDataException("仅允许明确确认的开发调试操作。");
            return await _game.TestClearRoomNowAsync(payload.GetProperty("charId").GetInt32());
		case "characters":
			return Characters();
		// GM 熱更新（工作台經 gm-http 通道）：帶在線/公會/貨幣的面板形狀。
		case "workbench-characters":
			return _store.GmWorkbenchCharacters(id => (_game.IsOnline(id), _game.GmTownReady(id)));
		case "guild-status":
			return _store.GmGuildStatus();
		case "guild-max":
		{
			var data = _store.GmGuildMax(payload);
			await _game.RefreshGmGuildAsync();
			return data;
		}
		case "guild-create":
		{
			var data = _store.GmGuildCreate(payload);
			await _game.RefreshGmGuildAsync();
			return data;
		}
		case "guild-join":
		{
			var data = _store.GmGuildJoin(payload);
			await _game.RefreshGmGuildAsync();
			return data;
		}
		case "guild-leave":
		{
			var data = _store.GmGuildLeave(payload);
			await _game.RefreshGmGuildAsync();
			return data;
		}
		case "guild-grade":
		{
			var data = _store.GmGuildGrade(payload);
			await _game.RefreshGmGuildAsync();
			return data;
		}
		case "create-account":
		{
			string account = payload.TryGetProperty("account", out var accEl)
				&& accEl.ValueKind == JsonValueKind.String ? (accEl.GetString() ?? "").Trim() : "";
			string password = payload.TryGetProperty("password", out var pwEl)
				&& pwEl.ValueKind == JsonValueKind.String ? pwEl.GetString() ?? "" : "";
			if (account.Length < 1 || password.Length == 0)
				throw new InvalidDataException("請填寫帳號與密碼。");
			// 同舊面板：已存在帳號即重置密碼。
			_store.CreateAccount(account, password);
			_log.Write("gm create-account account=" + account);
			return new { account };
		}
		case "tutorial-finish":
		{
			int cid = payload.TryGetProperty("characterId", out var cidEl)
				&& cidEl.TryGetInt32(out int cidVal) ? cidVal : 0;
			var targets = cid > 0
				? new[] { RequireCharacter(cid) }
				: _store.ListAllCharacters().ToArray();
			int updated = 0;
			foreach (var row in targets)
			{
				if (CharStore.IsTutorialFinished(row)) continue;
				// 經 EditGmCharacterAsync：在線城鎮角色同步替換會話行；
				// 副本中的角色跳過（不擋其他角色），下次再標即可。
				try
				{
					await _game.EditGmCharacterAsync(row.Id, operation, payload, () =>
					{
						if (_store.SetTutorialFinished(row.AccountId, row.Id) == null)
							throw new InvalidDataException("找不到角色 ID=" + row.Id + "。");
						updated++;
						return Task.FromResult<object?>(null);
					});
				}
				catch (InvalidDataException) when (cid == 0) { /* 副本中跳過 */ }
			}
			// 全部角色略過時一併記住，之後新建的角色也不再進教學。
			if (cid <= 0) File.WriteAllText(Path.Combine(_store.StateDir, "skip-new-tutorial"), "1");
			return new { characterId = cid, checkedCount = targets.Length, updatedCount = updated };
		}
		case "character-delete":
			return await _game.GmDeleteCharacterAsync(RequireCharacterId(payload), payload.Required("name"));
		case "inbox-clear":
		{
			CharRow row = RequireCharacter(RequireCharacterId(payload));
			int removed = await _game.GmClearInboxAsync(row.Id);
			return new
			{
				characterId = row.Id, accountId = row.AccountId, removed,
				note = "已清空該角色郵箱並保存。",
			};
		}
		case "gm-panel":
        case "gm-panel-edit":
            return await _game.GmPanelAsync(RequireCharacter(RequireCharacterId(payload)),payload,operation=="gm-panel-edit");
        case "fatigue-status":
			return FatigueStatus(payload);
		case "fatigue":
			return _store.GmWrite(RequireCharacterId(payload),"疲劳",()=>Fatigue(payload));
		case "gold-status":
			return GoldStatus(payload);
		case "gold":
			return _store.GmWrite(RequireCharacterId(payload),"金币",()=>Gold(payload));
		case "cera-status":
			return CeraStatus(payload);
		case "cera":
			return _store.GmWrite(RequireCharacterId(payload),"点券",()=>Cera(payload));
		case "level":
			return _store.GmWrite(RequireCharacterId(payload),"等级",()=>Level(payload));
		case "duel-status":
			return DuelStatus(payload);
		case "duel":
			return _store.GmWrite(RequireCharacterId(payload),"决斗数据",()=>Duel(payload));
		case "quests":
			return Quests(payload);
        case "quest-dungeons":
        {
            int cid = RequireCharacterId(payload);
            RequireEditable(cid);
            string token = payload.GetProperty("token").GetString() ?? "";
            return _store.GmWrite(cid, "解锁副本前置", () =>
                _store.GmUnlockDungeons(RequireCharacter(cid), token));
        }
		case "quest-complete":
			return _store.GmWrite(RequireCharacterId(payload),"手动完成任务",()=>QuestComplete(payload));
		case "quest-uncomplete":
			return _store.GmWrite(RequireCharacterId(payload),"取消完成任务",()=>QuestUncomplete(payload));
		case "mail":
			return await MailAsync(payload);
		case "inbox":
			return await InboxAsync(payload);
#if CN100_SHORTCUTS
		case "convenience-shortcut":
			return await _game.HandleShortcutAsync(payload, Path.Combine(_root, "state", "shortcut-sale.json"));
#endif
		case "convenience-get":
		{
			int cid = RequireCharacterId(payload);
			RequireCharacter(cid);
			return ConvenienceLoad(cid);
		}
		case "convenience-set":
		{
			int cid = RequireCharacterId(payload);
			RequireCharacter(cid);
			return ConvenienceSave(cid, payload);
		}
        case "receipt":
        case "full-prepare":
        case "full-receipt":
        case "full-mail":
            return await _game.DeliveryAsync(operation,RequireCharacter(RequireCharacterId(payload)),payload);
        case "item-options":
            return CharStore.ItemOptions(payload.GetProperty("itemId").GetInt32());
        case "gm-counts":return CharStore.GmCounts(RequireCharacter(RequireCharacterId(payload)));
        case "gm-gear":return new{items=CharStore.GmGear(RequireCharacter(RequireCharacterId(payload)))};
        case "gm-history":return new{items=CharStore.GmHistory(RequireCharacter(RequireCharacterId(payload)))};
        case "quest-preview":return QuestCatalog.Preview(CharStore.DatedQuests(RequireCharacter(RequireCharacterId(payload))),_game.Activities,payload.TryGetProperty("awaken",out var a)&&a.GetBoolean(),payload.TryGetProperty("faction",out var f)?f.GetUInt32():0);
        case "gm-undo":
        case "gm-count-set":
        case "gm-count-reset":
        case "gm-gear-set":
        case "gm-gear-quality-all":
        case "gm-gear-plus15":
        case "gm-gear-enchant":
        case "quest-level":
        {
            var row=RequireCharacter(RequireCharacterId(payload));RequireEditable(row.Id);
            if(operation=="gm-undo")
            {
                return _store.GmUndo(row,payload.GetProperty("snapshot").GetString()??"",()=>RequireWalletEditable(row));
            }
            if(operation=="gm-count-set")return _store.GmWrite(row.Id,"副本次数",()=>_store.ChangeCount(row,payload));
            if(operation=="gm-count-reset")return _store.GmWrite(row.Id,"副本次数",()=>_store.ResetCounts(row,payload));
            if(operation=="gm-gear-set")return _store.GmWrite(row.Id,"单件装备",()=>_store.ChangeGear(row,payload),payload.GetProperty("slot").GetInt32());
            if(operation=="gm-gear-quality-all")return _store.GmWrite(row.Id,"全部装备品级100%",()=>_store.GearQualityAll(row));
            if(operation=="gm-gear-enchant")return _store.GmWrite(row.Id,"一键毕业附魔",()=>_store.GraduationEnchant(row,payload));
            if(operation=="gm-gear-plus15")return _store.GmWrite(row.Id,"一键+15",()=>_store.GearPlus15(row,payload));
            return _store.GmWrite(row.Id,"等级范围任务",()=>_store.GmCompleteLevel(row,payload.GetProperty("token").GetString()??"",payload.TryGetProperty("awaken",out var aa)&&aa.GetBoolean(),payload.TryGetProperty("faction",out var ff)?ff.GetUInt32():0));
        }
		default:
			throw new InvalidDataException("未知 GM 操作：" + operation + "。");
		}
	}

	private static DateTimeOffset? ReadEventDate(JsonElement e, string name, DateTimeOffset? keep)
	{
		if(!e.TryGetProperty(name, out var v)) return keep;
		if(v.ValueKind==JsonValueKind.Null) return null;
		if(v.ValueKind==JsonValueKind.String && DateTimeOffset.TryParse(v.GetString(), out var d)) return d;
		throw new InvalidDataException("活动日期 " + name + " 格式无效");
	}

	private static int RequireCharacterId(JsonElement payload)
	{
		if (!payload.TryGetProperty("characterId", out var value) || !value.TryGetInt32(out var value2) || value2 <= 0)
		{
			throw new InvalidDataException("characterId 必须是正整数。");
		}
		return value2;
	}

	private string ConveniencePath => Path.Combine(_root, "state", "convenience.json");

	private Dictionary<string, JsonElement> ConvenienceRead()
	{
		try
		{
			if (!File.Exists(ConveniencePath)) return new Dictionary<string, JsonElement>();
			using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(ConveniencePath));
			var map = new Dictionary<string, JsonElement>();
			foreach (JsonProperty p in doc.RootElement.EnumerateObject())
			{
				map[p.Name] = p.Value.Clone();
			}
			return map;
		}
		catch
		{
			return new Dictionary<string, JsonElement>();
		}
	}

	private object ConvenienceLoad(int charId)
	{
		Dictionary<string, JsonElement> map = ConvenienceRead();
		if (map.TryGetValue(charId.ToString(), out JsonElement v))
		{
			return new { characterId = charId, found = true, settings = v };
		}
		return new { characterId = charId, found = false, settings = (object?)null };
	}

	private object ConvenienceSave(int charId, JsonElement payload)
	{
		if (!payload.TryGetProperty("settings", out JsonElement settings))
		{
			throw new InvalidDataException("缺少 settings。");
		}
		Dictionary<string, JsonElement> map = ConvenienceRead();
		map[charId.ToString()] = settings.Clone();
		Directory.CreateDirectory(Path.Combine(_root, "state"));
		File.WriteAllText(ConveniencePath, JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true }));
		int keys = 0;
		foreach (JsonProperty _ in settings.EnumerateObject()) keys++;
		_log.Write($"GM convenience-set cid={charId} keys={keys}");
		return new { characterId = charId, saved = true, settings = settings.Clone() };
	}

	private CharRow RequireCharacter(int charId)
	{
		return _store.FindCharacter(charId) ?? throw new InvalidDataException($"角色不存在：cid={charId}。");
	}

    private void RequireEditable(int charId) => _game.RequireGmEdit(charId);

	private object Status()
	{
		var (accounts, characters) = _store.Counts();
		return new
		{
			ready = true,
			profile = "FreshRoot",
			backend = _store.Backend,
			accounts = accounts,
			characters = characters
		};
	}

	private object Characters()
	{
		return (from c in _store.ListAllCharacters()
			select new
			{
				characterId = c.Id,
				accountId = c.AccountId,
				name = c.Name,
				level = c.Level,
				job = c.Job,
				growType = 0,
				online = _game.IsOnline(c.Id),
                inTown = _game.GmTownReady(c.Id)
			}).ToArray();
	}

	private object FatigueStatus(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		int fatigueLimit = CharStore.GetFatigueLimit(charRow);
		int fatigue = CharStore.GetFatigue(charRow);
		return new
		{
			characterId = charRow.Id,
			used = fatigueLimit - fatigue,
			maximum = fatigueLimit,
			remaining = fatigue,
			online = _game.IsOnline(charRow.Id)
		};
	}

	private object Fatigue(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		bool flag = payload.TryGetProperty("full", out var value) && value.ValueKind == JsonValueKind.True;
		// 工作台 set 語意：直接設疲勞值，超過上限抬上限（999 按鈕）。
		if (payload.TryGetProperty("set", out var setEl) && setEl.ValueKind == JsonValueKind.True)
		{
			if (!payload.TryGetProperty("amount", out var setAmt) || !setAmt.TryGetInt32(out int target) || target < 0)
				throw new InvalidDataException("set 的 amount 不能小於 0。");
			if (_game.IsInDungeon(charRow.Id))
				throw new InvalidDataException("角色正在副本里：回城后再恢復疲劳，副本内不改。");
			int beforeLimit = CharStore.GetFatigueLimit(charRow);
			int beforeFatigue = CharStore.GetFatigue(charRow);
			CharRow afterRow = _store.GmSetFatigueExact(charRow.AccountId, charRow.Id, target)
				?? throw new InvalidDataException("疲劳修改没有生效，什么都没改。");
			int afterLimit = CharStore.GetFatigueLimit(afterRow);
			int afterFatigue = CharStore.GetFatigue(afterRow);
			return new
			{
				characterId = charRow.Id,
				beforeUsed = Math.Max(0, beforeLimit - beforeFatigue),
				beforeMaximum = beforeLimit,
				afterUsed = Math.Max(0, afterLimit - afterFatigue),
				afterMaximum = afterLimit,
				recovered = afterFatigue - beforeFatigue,
				note = "已更新疲勞，城鎮角色同步刷新。",
			};
		}
		int value2 = 0;
		if (!flag && (!payload.TryGetProperty("amount", out var value3) || !value3.TryGetInt32(out value2) || value2 <= 0))
		{
			throw new InvalidDataException("amount 必须是正数，或用 full=true 回满。");
		}
		if (_game.IsInDungeon(charRow.Id))
		{
			throw new InvalidDataException("角色正在副本里：回城后再恢复疲劳，副本内不改。");
		}
		int fatigueLimit = CharStore.GetFatigueLimit(charRow);
		int fatigue = CharStore.GetFatigue(charRow);
		int num = fatigueLimit - fatigue;
		if (num == 0)
		{
			return new
			{
				characterId = charRow.Id,
				beforeUsed = 0,
				beforeMaximum = fatigueLimit,
				afterUsed = 0,
				afterMaximum = fatigueLimit,
				recovered = 0,
				note = "疲劳已满，不用恢复。"
			};
		}
		int num2 = (flag ? num : Math.Min(value2, num));
		int fatigue2 = CharStore.GetFatigue(_store.SetFatigue(charRow.AccountId, charRow.Id, fatigue + num2) ?? throw new InvalidDataException("疲劳恢复没有生效，什么都没改。"));
		return new
		{
			characterId = charRow.Id,
			beforeUsed = num,
			beforeMaximum = fatigueLimit,
			afterUsed = fatigueLimit - fatigue2,
			afterMaximum = fatigueLimit,
			recovered = num2,
			note = "已更新疲劳，城镇角色同步刷新。"
		};
	}

	private object GoldStatus(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		return new
		{
			characterId = charRow.Id,
			gold = CharStore.GetGold(charRow),
			online = _game.IsOnline(charRow.Id)
		};
	}

	private object Gold(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		bool flag = payload.TryGetProperty("set", out var value) && value.ValueKind == JsonValueKind.True;
		if (!payload.TryGetProperty("amount", out var value2) || !value2.TryGetInt32(out var value3))
		{
			throw new InvalidDataException("amount 必须是整数。");
		}
		if (flag)
		{
			if (value3 < 0)
			{
				throw new InvalidDataException("set 的 amount 不能小于 0。");
			}
		}
		else if (value3 <= 0)
		{
			throw new InvalidDataException("add 的 amount 必须是正数，或用 set=true。");
		}
		RequireEditable(charRow.Id);
		int gold = CharStore.GetGold(charRow);
		long num = (flag ? value3 : ((long)gold + (long)value3));
		if (num > int.MaxValue)
		{
			throw new InvalidDataException("金币结果会超出整数上限。");
		}
		int gold2 = CharStore.GetGold(_store.SetGold(charRow.AccountId, charRow.Id, (int)num) ?? throw new InvalidDataException("金币修改没有生效，什么都没改。"));
		if (gold2 != (int)num)
		{
			throw new InvalidDataException("金币修改没有生效，什么都没改。");
		}
		return new
		{
			characterId = charRow.Id,
			before = gold,
			after = gold2,
			changed = gold2 - gold,
			mode = (flag ? "set" : "add"),
			note = "金币已保存，城镇角色同步刷新。"
		};
	}

	private object CeraStatus(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		return new
		{
			characterId = charRow.Id,
			accountId = charRow.AccountId,
			cera = CharStore.GetCera(charRow),
			online = _game.IsOnline(charRow.Id),
			note = "按当前角色读取点券。"
		};
	}

    private void RequireWalletEditable(CharRow row)
    {
        if (_store.ListCharacters(row.AccountId).Any(c => c.Id != row.Id && _game.IsOnline(c.Id)))
            throw new InvalidDataException("请切换到正在使用的角色，再调整点券或撤销快照。");
    }

	private object Cera(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		bool flag = payload.TryGetProperty("set", out var value) && value.ValueKind == JsonValueKind.True;
		if (!payload.TryGetProperty("amount", out var value2) || !value2.TryGetInt32(out var value3))
		{
			throw new InvalidDataException("amount 必须是整数。");
		}
		if (flag)
		{
			if (value3 < 0)
			{
				throw new InvalidDataException("set 的 amount 不能小于 0。");
			}
		}
		else if (value3 <= 0)
		{
			throw new InvalidDataException("add 的 amount 必须是正数，或用 set=true。");
		}
		RequireWalletEditable(charRow);
		int cera = CharStore.GetCera(charRow);
		long num = (flag ? value3 : ((long)cera + (long)value3));
		if (num > int.MaxValue)
		{
			throw new InvalidDataException("点券结果会超出整数上限。");
		}
		int cera2 = CharStore.GetCera(_store.SetCera(charRow.AccountId, charRow.Id, (int)num) ?? throw new InvalidDataException("点券修改没有生效，什么都没改。"));
		if (cera2 != (int)num)
		{
			throw new InvalidDataException("点券修改没有生效，什么都没改。");
		}
		return new
		{
			characterId = charRow.Id,
			beforeCera = cera,
			afterCera = cera2,
			changed = cera2 - cera,
			mode = (flag ? "set" : "add"),
			note = "点券已保存，城镇角色同步刷新。"
		};
	}

	private object Level(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		if (!payload.TryGetProperty("level", out var value) || !value.TryGetInt32(out var value2) || value2 < 1 || value2 > 100)
		{
			throw new InvalidDataException("level 必须是 1 到 100。");
		}
		RequireEditable(charRow.Id);
		int level = charRow.Level;
		ulong exp = CharStore.GetExp(charRow);
		ulong exp2 = CharStore.GetExp(_store.SetLevel(charRow.AccountId, charRow.Id, value2) ?? throw new InvalidDataException("等级修改没有生效，什么都没改。"));
		return new
		{
			characterId = charRow.Id,
			beforeLevel = level,
			beforeExp = exp,
			afterLevel = value2,
			afterExp = exp2,
			note = "SP 按等级派生，改级后 SP 自动对上；TP 在 50 级以下本来就是 0。"
		};
	}

	private object DuelStatus(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		var duel = CharStore.GetDuel(charRow);
		return new
		{
			characterId = charRow.Id,
			duelGrade = duel.Grade,
			duelGradeName = CharStore.DuelGradeNames[duel.Grade],
			duelWinPoint = duel.WinPoint,
			duelWins = duel.Wins,
			duelLosses = duel.Losses,
			online = _game.IsOnline(charRow.Id)
		};
	}

	private object Duel(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		int Read(string key,int max)
		{
			if (!payload.TryGetProperty(key, out var value) || !value.TryGetInt32(out int n) || n < 0 || n > max)
				throw new InvalidDataException(key + " 超出范围。");
			return n;
		}
		int grade = Read("duelGrade", 34);
		int winPoint = Read("duelWinPoint", 999999999);
		int wins = Read("duelWins", 999999999);
		RequireEditable(charRow.Id);
		var before = CharStore.GetDuel(charRow);
		var after = CharStore.GetDuel(_store.SetDuel(charRow.AccountId, charRow.Id, grade, winPoint, wins)
			?? throw new InvalidDataException("决斗数据修改没有生效，什么都没改。"));
		if (after.Grade != grade || after.WinPoint != winPoint || after.Wins != wins)
			throw new InvalidDataException("决斗数据修改没有生效，什么都没改。");
		return new
		{
			characterId = charRow.Id,
			beforeGrade = before.Grade,
			beforeWinPoint = before.WinPoint,
			beforeWins = before.Wins,
			duelGrade = after.Grade,
			duelGradeName = CharStore.DuelGradeNames[after.Grade],
			duelWinPoint = after.WinPoint,
			duelWins = after.Wins,
			note = "决斗等级/胜点/胜场已保存，城镇角色同步刷新。"
		};
	}

	private object Quests(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		List<uint> acceptedQuests = CharStore.GetAcceptedQuests(charRow);
		List<uint> list = (from q in CharStore.GetCompletedQuests(charRow)
			orderby q
			select q).ToList();
		JsonElement state = default;
		try { state = JsonDocument.Parse(charRow.StateJson).RootElement.Clone(); } catch { }
		string Progress(uint q)
		{
			if (state.ValueKind != JsonValueKind.Object) return "";
			string key = q.ToString();
			if (state.TryGetProperty("npc_quest_ready", out var ready)
				&& ready.ValueKind == JsonValueKind.Object
				&& ready.TryGetProperty(key, out var rv) && rv.ValueKind == JsonValueKind.True)
				return "可交付";
			foreach (string field in new[] { "epic_hunt_counts", "quest_clear_counts" })
				if (state.TryGetProperty(field, out var map)
					&& map.ValueKind == JsonValueKind.Object
					&& map.TryGetProperty(key, out var v))
					return "進度 " + v.GetRawText();
			return "";
		}
		return new
		{
			characterId = charRow.Id,
			online = _game.IsOnline(charRow.Id),
			active = acceptedQuests.Select((uint q, int i) =>
			{
				var info = QuestCatalog.GmInfo(q);
				return new
				{
					slot = i,
					questId = (int)q,
					name = info.Name,
					grade = info.Grade,
					minLevel = info.Min,
					maxLevel = info.Max,
					progress = Progress(q),
					triggerValue = 0
				};
			}).ToArray(),
			// 遊戲任務手冊可接、尚未接取的任務（含冒險），判斷沿用 N21 的候選。
			available = QuestCatalog.Available(CharStore.DatedQuests(charRow), _game.Activities)
				.Where(q => !acceptedQuests.Contains(q)).Select(q =>
				{
					var info = QuestCatalog.GmInfo(q);
					return new { questId = (int)q, name = info.Name, grade = info.Grade, minLevel = info.Min, maxLevel = info.Max };
				}).ToArray(),
			dungeons = QuestCatalog.PreviewDungeons(charRow),
			completedCount = list.Count,
			completed = list.Select((uint q) => (int)q).ToArray()
		};
	}

	private object QuestComplete(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		List<uint> list = new List<uint>();
		JsonElement value3;
		if (payload.TryGetProperty("questIds", out var value) && value.ValueKind == JsonValueKind.Array)
		{
			foreach (JsonElement item in value.EnumerateArray())
			{
				if (!item.TryGetUInt32(out var value2))
				{
					throw new InvalidDataException("questIds 里有非整数。");
				}
				list.Add(value2);
			}
		}
		else if (payload.TryGetProperty("questId", out value3))
		{
			if (!value3.TryGetUInt32(out var value4))
			{
				throw new InvalidDataException("questId 必须是整数。");
			}
			list.Add(value4);
		}
		list = list.Distinct().ToList();
		if (list.Count < 1 || list.Count > 100)
		{
			throw new InvalidDataException("一次最多完成 100 个任务，至少 1 个。");
		}
		foreach (uint item2 in list)
		{
			if (item2 < 1 || item2 > 65535)
			{
				throw new InvalidDataException($"任务编号超出范围：{item2}。");
			}
		}
		var blocked = list.Where(q => ProtectedQuests.Reason(q) != null).ToArray();
		list = list.Except(blocked).ToList();
		if (list.Count == 0)
			throw new InvalidDataException($"任务 {blocked[0]} 是{ProtectedQuests.Reason(blocked[0])}，直接标记完成会让角色失去对应功能，未作改动。");
		RequireEditable(charRow.Id);
		(List<uint> Completed, List<uint> AlreadyCompleted, CharRow? Row) tuple = _store.CompleteQuests(charRow.AccountId, charRow.Id, list);
		var (source, source2, _) = tuple;
		if ((object)tuple.Row == null)
		{
			throw new InvalidDataException("任务完成没有生效，什么都没改。");
		}
		return new
		{
			characterId = charRow.Id,
			completed = source.Select((uint q) => (int)q).ToArray(),
			alreadyCompleted = source2.Select((uint q) => (int)q).ToArray(),
			titlesDelivered = 0,
			growChanged = false,
			note = "FreshRoot 管理完成只标记完成，不发任务奖励经验/金币/物品，不处理转职/觉醒/称号，不授予副职业。完成后可重新打开任务栏。"
		};
	}

	private object QuestUncomplete(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		if (!payload.TryGetProperty("questId", out var value) || !value.TryGetUInt32(out var value2) || value2 < 1 || value2 > 65535)
		{
			throw new InvalidDataException("questId 必须是 1 到 65535 的整数。");
		}
		RequireEditable(charRow.Id);
		(int Deleted, CharRow? Row) tuple = _store.UncompleteQuest(charRow.AccountId, charRow.Id, value2);
		var (deleted, _) = tuple;
		if ((object)tuple.Row == null)
		{
			throw new InvalidDataException("取消完成没有生效，什么都没改。");
		}
		return new
		{
			characterId = charRow.Id,
			questId = (int)value2,
			deleted = deleted
		};
	}
	// GM mail（2026-12-03）：走满级邮件同一条发邮件路（GameServer.GmSendMailAsync ->
	// AppendAuctionMail 写 auction.json，角色在线时补 noti 99 提醒）。在线也能发，
	// 进游戏开邮箱领（op95 领取走现有领取逻辑）。不要求角色离线。
	// 强化/增幅：grant 里的 mode/level/attribute 在现有机制里没有落点——背包只存
	// (slot, itemId, count)，邮件附件只存 (itemId, count)，领取时 AddInventoryItem
	// 也只认 (itemId, count)，强化/增幅写进去也会在领取时丢掉。所以 enhance>0 /
	// mode!=None / attribute!=None 直接报错拒绝（DIAG 留痕），绝不静默发 +0 装备；
	// 要发强化/增幅装，得先有装备实例模型（另议，不在这里发明）。
	private async Task<object> MailAsync(JsonElement payload)
	{
		int charId = RequireCharacterId(payload);
		CharRow row = RequireCharacter(charId);
		string? grantAccount = null;
		if (payload.TryGetProperty("accountId", out var acc))
		{
			if (acc.ValueKind == JsonValueKind.Number && acc.TryGetInt32(out var ai)) grantAccount = ai.ToString();
			else if (acc.ValueKind == JsonValueKind.String) grantAccount = acc.GetString();
			else throw new InvalidDataException("accountId 格式不对。");
		}
		if (grantAccount != null && grantAccount != row.AccountId)
		{
			throw new InvalidDataException($"accountId 与角色不符：grant={grantAccount}，角色归属={row.AccountId}。");
		}
		if (!payload.TryGetProperty("itemId", out var itemEl) || !itemEl.TryGetInt64(out var itemId) || itemId <= 0)
		{
			throw new InvalidDataException("itemId 必须是正整数。");
		}
		if (!payload.TryGetProperty("count", out var countEl) || !countEl.TryGetInt64(out var count) || count < 1 || count > int.MaxValue)
		{
			throw new InvalidDataException("count 必须是 1 到 2147483647 的整数。");
		}
		long gold = 0;
		if (payload.TryGetProperty("gold", out var goldEl) && (!goldEl.TryGetInt64(out gold) || gold < 0))
		{
			throw new InvalidDataException("gold 不能小于 0。");
		}
		string mode = payload.TryGetProperty("mode", out var modeEl) && modeEl.ValueKind == JsonValueKind.String ? modeEl.GetString() ?? "None" : "None";
		int level = 0;
		if (payload.TryGetProperty("level", out var levelEl) && !levelEl.TryGetInt32(out level))
		{
			throw new InvalidDataException("level 必须是整数。");
		}
		string attribute = payload.TryGetProperty("attribute", out var attrEl) && attrEl.ValueKind == JsonValueKind.String ? attrEl.GetString() ?? "None" : "None";
		if (level < 0 || level > 31)
		{
			throw new InvalidDataException("level 必须是 0 到 31。");
		}
		if (mode is not ("None" or "Reinforcement" or "Amplification"))
		{
			throw new InvalidDataException($"mode 不认识：{mode}。");
		}
		if (attribute is not ("None" or "Strength" or "Intelligence" or "Vitality" or "Spirit"))
		{
			throw new InvalidDataException($"attribute 不认识：{attribute}。");
		}
		if (level != 0 || !string.Equals(mode, "None", StringComparison.OrdinalIgnoreCase) || !string.Equals(attribute, "None", StringComparison.OrdinalIgnoreCase))
		{
			_log.Write($"DIAG gm-mail-enhance-rejected char={charId} item={itemId} mode={mode} level={level} attribute={attribute}");
			throw new InvalidDataException("强化/增幅发放暂不支持：服务端背包没有装备强化/增幅实例模型（背包只存 slot/itemId/count，邮件附件只存 itemId/count），带强化/增幅的装备发到邮箱、领取后会丢属性；请先发 +0 装备（enhance=0），等装备实例模型实现后再发强化/增幅装。");
		}
		string text = payload.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String ? textEl.GetString() ?? "" : "";
		if (string.IsNullOrWhiteSpace(text) && payload.TryGetProperty("subject", out var subjEl) && subjEl.ValueKind == JsonValueKind.String) text = subjEl.GetString() ?? "";
		string requestId = payload.TryGetProperty("requestId", out var reqEl) && reqEl.ValueKind == JsonValueKind.String ? reqEl.GetString() ?? "" : "";
		string title = string.IsNullOrWhiteSpace(text) ? "GM发放" : text;
		string body = $"GM发放：物品 {itemId}×{count}。" + (gold > 0 ? $"金币 {gold}。" : "") + (requestId.Length > 0 ? $"（requestId={requestId}）" : "") + "请在邮箱领取。";
		ulong mailId = await _game.GmSendMailAsync(charId, row.AccountId, itemId, count, gold, title, body);
		_log.Write($"DIAG gm-mail char={charId} mail={mailId} item={itemId}x{count} gold={gold} req={requestId}");
		return new
		{
			characterId = charId,
			accountId = row.AccountId,
			mailId = mailId,
			itemId = itemId,
			count = count,
			gold = gold,
			sender = "GM",
			title = title,
			online = _game.IsOnline(charId),
			note = "已发到邮箱，进游戏开邮箱领取。"
		};
	}

	// GM inbox（2026-12-03）：读 auction.json 里该角色的全部邮件（GmListInboxAsync）。
	private async Task<object> InboxAsync(JsonElement payload)
	{
		CharRow row = RequireCharacter(RequireCharacterId(payload));
		object inbox = await _game.GmListInboxAsync(row.Id);
		return new
		{
			characterId = row.Id,
			accountId = row.AccountId,
			name = row.Name,
			level = row.Level,
			inbox = inbox
		};
	}

}
