using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
namespace FreshRoot;

// Owns the activity configuration. All GM mutations persist before publishing the new snapshot.
public sealed partial class ActivityControl
{
    public sealed record Entry(ushort Id, string Name, bool Enabled, DateTimeOffset? StartUtc = null, DateTimeOffset? EndUtc = null);
    public sealed record Snapshot(long Revision, bool MasterEnabled, Entry[] Events);
    private readonly object _gate = new();
    private readonly string _path;
    private Snapshot _state;

    // 仅服务进程内的在线计时使用。即使一次采样间切了两次开关，也能识别中间停开的时段。
    internal readonly record struct OnlineChanges(long Journey,long Fruit,long Honey);
    private OnlineChanges _onlineChanges;
    internal (Snapshot Settings,OnlineChanges Changes,DateTimeOffset Now,long Tick) ReadOnlineSettings()
    {
        lock (_gate) return (_state with {Events=_state.Events.ToArray()},_onlineChanges,
            DateTimeOffset.UtcNow,Environment.TickCount64);
    }

    internal OnlineChanges OnlineMarkers()
    {
        lock (_gate) return _onlineChanges;
    }

    private void TrackOnlineChanges(Snapshot next)
    {
        static bool Open(Snapshot settings,ushort id) =>
            settings.MasterEnabled && settings.Events.Any(e=>e.Id==id && e.Enabled) &&
            // 与 OnlineWelfare03.MachineAvailable 一致，独立 322 启用会停用 2347 的计时。
            (id!=OnlineWelfare03.Id || !settings.Events.Any(e=>e.Id==322 && e.Enabled));
        long Mark(ushort id,long previous) => Open(_state,id)==Open(next,id) ? previous : next.Revision;
        _onlineChanges=new(Mark(389,_onlineChanges.Journey),
            Mark(OnlineWelfare03.Id,_onlineChanges.Fruit),Mark(HoneyTimeCN.Id,_onlineChanges.Honey));
    }
    public ActivityControl(string stateDir)
    {
        _path = Path.Combine(stateDir, "activities.json");
        // 2107 保留 PVF 控制面板编号。下发时联动选角 368 和任务 851。
        var saved = File.Exists(_path)
            ? JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(_path)) ?? throw new InvalidDataException("活动设置为空")
            : null;
        // 旧版工作台会在服务端未启动过时写出空清单，按首次启动的默认清单补回。
        _state = saved is {Events:not {Length:0}} ? saved
            : new Snapshot(saved?.Revision ?? 0, saved?.MasterEnabled ?? false, new[]{new Entry(368,"升级加速作战",true),new Entry(389,"与土罐携手·阿拉德流浪之旅",false),new Entry(427,"奇迹缝纫机",false),new Entry(601,"像素勇士大创造",false),new Entry(615,"土罐的特别袖珍罐商店",false),new Entry(851,"升级加速作战·任务奖励",true),new Entry(2107,"刃影之歌",false),new Entry(2208,"累计签到",false),new Entry(2347,"消暑果汁机",false),new Entry(2365,"骑士大竞猜",false),new Entry(2370,"赛丽亚的花篮",false),new Entry(2483,"DNF优享礼遇特权·主入口",true),new Entry(2484,"DNF优享礼遇特权",true),new Entry(2520,"阿拉德探险记",false),new Entry(2535,"云上长安战未央",true),new Entry(2552,"冥域时空",true),new Entry(2557,"飞空艇传说",false),new Entry(2615,"每周任务",false),new Entry(2636,"土罐的笔记本",false),new Entry(4171,"命运抉择Ⅱ：混沌的余响",false),new Entry(4180,"精灵战歌",false),new Entry(4181,"精灵宝戒",false),new Entry(4182,"精灵传说·世界树",false),new Entry(4188,"精灵之森大冒险",false)}.ToArray());
        // 已有存档只在内存中补缺，保留已配置的开关、时间、名称与修订号。
        // 320 对应本版 list/event.lst 的 DailyGiftEvent.evt。只有 GM 确认保存才落盘。
        foreach (var entry in new Entry[] {
            new(WorldTreeStory.PortalEvent, "周年庆世界树城镇与任务", false),
            new(320, "合金战士初上阵", false),
            // 沿用第 198 批旧表迁移，已有泡点开关优先。2347 只保留为果汁机的存储键。
            new(HoneyTimeCN.Id, "累积在线得好礼", _state.Events.Any(e=>e.Id==2347 && e.Enabled)),
            new(2107, "成长加速作战", false),
            new(2520, "阿拉德探险记", false),
            // NPC 400001417 opens 2637. Bhan and quests 17000..17004 use 2646.
            // Entries are opt-in and stay in memory until a normal GM save.
            new(143, "袖珍罐碎片不要扔", false),
            // 沿用已发布的独立祈愿玩法开关。原选择优先，不附带计数窗。
            new(GoldenDust.Event, "黄金之沙 神秘之瞳", true),
            new(2637, "萌萌熊猫对对胖", false),
            new(NeoDimensionCN.Event, "魂·异界 - 彼方次元", false),
            new(2646, "圣域降临", false),
            new(MonsterMockBattleCN.Event, "阿拉德谋略战第二季", false),
            // 城镇底部的燃烧疲劳勾选框。
            new(BurningFatigue.Event, "燃烧疲劳", false),
            new(MileageCN.Event, "商城积分", false)
        })
            if (_state.Events.Length < 256 && !_state.Events.Any(e => e.Id == entry.Id))
                _state = _state with { Events = _state.Events.Append(entry).ToArray() };
        // 本版沿用早期脚本键，实际任务、邮件和礼盒均为国服成长加速作战。
        _state = _state with { Events = _state.Events.Select(e =>
            e.Id == OnlineWelfare03.Id && e.Name == "在线福利" ? e with { Name="消暑果汁机" } :
            e.Id == 2107 && e.Name == "刃影之歌" ? e with { Name="成长加速作战" } : e).ToArray() };
        Validate(_state.Events);
        if(_state.Revision<0) throw new InvalidDataException("活动版本号无效");
    }
    private static void Validate(Entry[] entries)
    {
        if(entries==null || entries.Length>256 || entries.Any(e=>e==null || e.Id==0 || string.IsNullOrWhiteSpace(e.Name) || e.Name.Length>80)
            || entries.Select(e=>e.Id).Distinct().Count()!=entries.Length)
            throw new InvalidDataException("活动编号必须在1~65535之间且不能重复，名称1~80字，最多256项");
        if(entries.Any(e=>e.StartUtc.HasValue && e.EndUtc.HasValue && e.StartUtc.Value>=e.EndUtc.Value))
            throw new InvalidDataException("活动开始时间必须早于结束时间");
    }
    public Snapshot Read() { lock(_gate) return _state with {Events=_state.Events.ToArray()}; }
    public Snapshot Update(long revision, bool masterEnabled, IReadOnlyList<Entry> changes)
    {
        lock(_gate)
        {
            if(revision!=_state.Revision) throw new InvalidDataException("活动设置已被其他操作修改，请刷新后重试");
            var changed=changes.ToArray();Validate(changed);
            var map=_state.Events.ToDictionary(e=>e.Id);
            foreach (var entry in changed)
            {
                var update=entry with {Name=entry.Name.Trim()};
                // 旧档期仅作为历史信息和轮换起点，切换开关时保留原值。
                if (map.TryGetValue(entry.Id,out var prior))
                    update=update with {StartUtc=prior.StartUtc,EndUtc=prior.EndUtc};
                map[entry.Id]=update;
            }
            var next=new Snapshot(checked(_state.Revision+1),masterEnabled,map.Values.OrderBy(e=>e.Id).ToArray());
            Validate(next.Events);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp=_path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {File.WriteAllText(temp,JsonSerializer.Serialize(next,new JsonSerializerOptions{WriteIndented=true}));File.Move(temp,_path,true);}
            finally {if(File.Exists(temp)) File.Delete(temp);}
            TrackOnlineChanges(next);
            _state=next;
            return Read();
        }
    }
    // Always-on raid channel open event IDs checked by DNF_unpacked.exe
    // (0x03604D30, 0x022F04D0, 0x022F65F0 -> EventMgr::IsActive / 0x033B4870):
    //   414  (0x19E) = 普雷·伊希斯 (ch_type=50)
    //   462  (0x1CE) = 希洛克攻坚战 (ch_type=67)
    //   482  (0x1E2) = 混沌之奥兹玛 (ch_type=76)
    //   2449 (0x991) = 超时空漩涡   (ch_type=45)
    // 2514 緹娜NPC可見事件：常開下發，否則旅館找不到緹娜。
    private static readonly ushort[] PermanentRaidEventIds = new ushort[] { 414, 462, 482, 2449, 2514 };

    // GM 的总开关和各项开关共同决定是否开放。旧活动起日只用于轮换与局标识。
    internal static DateTimeOffset Anchor(Entry entry, DateTimeOffset now) =>
        entry.StartUtc is {} from && from<=now ? from : DateTimeOffset.UnixEpoch;

    internal bool Enabled(ushort id)
    {
        lock (_gate) return _state.MasterEnabled && _state.Events.Any(e=>e.Id==id && e.Enabled);
    }

    internal bool DestinyBackgroundUntil(DateTimeOffset now, out DateTimeOffset cutoff)
    {
        // 角色选择背景的客户端字段必须是正的 32 位秒数。旧角色已学期限不改写。
        cutoff=DateTimeOffset.FromUnixTimeSeconds(int.MaxValue);
        return Enabled(DestinyCN.Event);
    }

    internal bool SanctuaryGiftPeriod(DateTimeOffset now) => Enabled(Sanctuary.Event);

    internal int MayWeek(ushort eventId,DateTimeOffset now)
    {
        lock (_gate)
            return _state.MasterEnabled && _state.Events.FirstOrDefault(e=>e.Id==eventId) is {} entry &&
                MayPeriod(entry,now,out int relativeDay) ? relativeDay/7 : -1;
    }

    internal static bool MayPeriod(Entry entry, DateTimeOffset now, out int day)
    {
        day=-1;
        if (entry.Id is not (143 or 2637 or 2646) || !entry.Enabled) return false;
        // 圣地最后一阶段开放全部地图，任务链和实际通关条件仍由 Sanctuary 校验。
        day=entry.Id==Sanctuary.Event ? 14 : (now-Anchor(entry,now)).Days;
        return true;
    }

    // 服務端有實裝（窗口數據/計數/領取）的活動編號全集，含下發別名
    // 312/322/4179 與常開團本。GM 清單裡若有表外編號（例如舊版
    // 「回歸勇士送好禮」這類本版未實裝活動），客戶端只會按 PVF 開出
    // 使命名稱 Static Text、進度全 0 的空窗口，故一律不下發入口；
    // 開關本身保留在存檔，實裝後把編號加進本表即可開放。
    private static readonly HashSet<ushort> ImplementedEventIds = new()
    { BurningFatigue.Event,
        143,312,313,320,322,368,389,414,427,462,482,601,615,851,2107,
        2208,2347,2365,2370,2403,2449,2483,2484,2520,2532,2535,2552,2557,2565,
        2615,2631,2636,2637,2646,4171,4179,4180,4181,4182,4188,10003
    };

    internal ushort[] VisibleEventIds() => VisibleEventIds(Read());
    internal static ushort[] VisibleEventIds(Snapshot snapshot)
    {
        var now=DateTimeOffset.UtcNow;
        var activeEvents=snapshot.MasterEnabled
            ? snapshot.Events.Where(e=>e.Enabled && ImplementedEventIds.Contains(e.Id)).Select(e=>e.Id)
            : Array.Empty<ushort>();
        if (snapshot.MasterEnabled && snapshot.Events.Any(e=>e.Enabled && e.Id==HoneyTimeCN.Id) && !HoneyTimeCN.RewardsPresent)
            activeEvents=activeEvents.Where(id=>id!=HoneyTimeCN.Id);
        // Native SongOfBlade HUD (A1D8BD) and info2085 (58F8F3) use event851.
        // 2107 is the PVF control-panel name, retained as the GM/storage key.
        // N1588 (12ACBC0) resolves 368 before updating the character selection UI.
        // 同一活动只有一份时段。旧存档中 368、851 的单独开关留存，
        // 但不能在 2107 已关闭时额外显示无法参与和领取的两个入口。
        if (snapshot.Events.Any(e=>e.Id==2107))
            activeEvents=activeEvents.Where(id=>id is not (368 or 851))
                .SelectMany(id=>id==2107 ? new ushort[]{368,851} : new ushort[]{id});
        // 购买必须同时开放 2483 和 2484。只关购买入口时，已有合约仍由 2484 提供服务。
        if (!snapshot.Events.Any(e=>e.Id==2484 && e.Enabled))
            activeEvents=activeEvents.Where(id=>id!=2483);
        // Native Danjin Journey needs both 312 (ordinary missions) and
        // 389 (challenge and rewards). Never expose 312 independently.
        activeEvents=activeEvents.Where(id=>id!=312)
            .SelectMany(id=>id==389 ? new ushort[]{312,389} : new ushort[]{id});
        // 2347 remains a settings key only. A stale standalone 322 or 295
        // must not reactivate the retired online gift or a second HUD.
        bool juicer=OnlineWelfare03.MachineAvailable(snapshot,now);
        activeEvents=activeEvents.Where(id=>id!=322 && id!=GoldenDust.Counter)
            .Where(id=>id!=OnlineWelfare03.Id || juicer)
            .Select(id=>id==OnlineWelfare03.Id ? (ushort)322 : id);
        // The jeweler checks event 4181, but this client subscribes to
        // JewelCraftEventWindow and sends its C681 action as event 4179.
        // This alias is output only. Never read it as a second toggle.
        activeEvents=activeEvents.Where(id=>id!=4179)
            .SelectMany(id=>id==4181 ? new ushort[]{4181,4179} : new ushort[]{id});
        // Monster Mock Battle S2 checks 2532 (main system/NPCs) and 2565 (companion flag).
        // Expose 2565 only together with 2532, never as a second standalone toggle.
        activeEvents=activeEvents.Where(id=>id!=MonsterMockBattleCN.CompanionEvent)
            .SelectMany(id=>id==MonsterMockBattleCN.Event ? new ushort[]{MonsterMockBattleCN.Event,MonsterMockBattleCN.CompanionEvent} : new ushort[]{id});
        // Guild hongbao tab gate: activity 2378 is always published
        // (dof100service console-v4.2 NativeFinishedModule WithEvent
        // 2378), now that C1294/1296/1297/1298 are implemented.
        // The anniversary town is an event. Its portal follows the same
        // explicit switch as both quests, independently of the raid channels.
        return activeEvents.Concat(new ushort[]{2378}).Concat(PermanentRaidEventIds).Distinct().OrderBy(id=>id).ToArray();
    }
    // 官方抓包 108 長記錄（活動日曆條目）：短記錄只影響開關判定，不生成
    // 日曆/HUD 入口。字符串長度為 GBK 字節數，逐條原樣保留，勿手改。
    private static readonly Dictionary<ushort, byte[]> OfficialFullRecords = new()
    {
        [2615] = Convert.FromHexString("370A01000000000000000000000001020408000000C3BFD6DCC8CECEF108000000C3BFD6DCC8CECEF100000000809D0D6BFF7B366B0000000024000000CDEAB3C9C3BFD6DCCEAFCDD0BBF1C8A1BBFDB7D6A3ACC1ECC8A1BDD7B6CEBDB1C0F8A1A300"),
        [389] = Convert.FromHexString("85010100000000000000000000000102041A000000D3EBCDC1B9DED0AFCAD6A1A4B0A2C0ADB5C2C1F7C0CBD6AEC2C31A000000D3EBCDC1B9DED0AFCAD6A1A4B0A2C0ADB5C2C1F7C0CBD6AEC2C300000000809D0D6BFF7B366B0000000028000000CDEAB3C9C1F7C0CBD6AEC2C3C8CECEF1A3ACBBFDC0DBD1D0BEBFC1A6B2A2C1ECC8A1BDB1C0F8A1A300"),
        [851] = Convert.FromHexString("53030100000000000000000000000102040C000000B3C9B3A4BCD3CBD9D7F7D5BD0C000000B3C9B3A4BCD3CBD9D7F7D5BD00000000809D0D6BFF7B366B000000001C000000CDEAB3C9B3C9B3A4C8CECEF1B2A2C1ECC8A1BDD7B6CEBDB1C0F8A1A300"),
        [368] = Convert.FromHexString("70010100000000000000000000000102040C000000C9FDBCB6BCD3CBD9D7F7D5BD0C000000C9FDBCB6BCD3CBD9D7F7D5BD00000000809D0D6BFF7B366B000000001A000000B2E9BFB4B3C9B3A4BCD3CBD9D7F7D5BDC8CECEF1D3EBBDB1C0F800"),
        [4188] = Convert.FromHexString("5C100100000000000000000000000102040E000000BEABC1E9D6AEC9ADB4F3C3B0CFD50E000000BEABC1E9D6AEC9ADB4F3C3B0CFD500000000809D0D6BFF7B366B320000006C6976652F6576656E742F63686E2F323032322F303432315F656C666576656E742F63616C656E6461722E7875692F302F3020000000B4A9D4BDBEABC1E9D6AEC9ADA3ACCDEAB3C9B9D8BFA8C1ECC8A1BDB1C0F8A1A301"),
        [4180] = Convert.FromHexString("541001000000000000000000000001020408000000BEABC1E9D5BDB8E808000000BEABC1E9D5BDB8E800000000809D0D6BFF7B366B320000006C6976652F6576656E742F63686E2F323032322F303432315F656C666576656E742F63616C656E6461722E7875692F302F302A000000BDA8C9E8D3AAB5D8A1A2D5D0C4BCCABFB1F8D3EBD1D0BEBFBFC6BCBCA3ACCAD8BBA4CAC0BDE7CAF7A1A301"),
        [4181] = Convert.FromHexString("551001000000000000000000000001020408000000BEABC1E9B1A6BDE408000000BEABC1E9B1A6BDE400000000809D0D6BFF7B366B320000006C6976652F6576656E742F63686E2F323032322F303432315F656C666576656E742F63616C656E6461722E7875692F302F3022000000CAD5BCAFB1A6CAAFA3ACCFE2C7B6B1A6BDE4B2A2B7A2CFD6D7E9BACFD0A7B9FBA1A301"),
        [4182] = Convert.FromHexString("561001000000000000000000000001020410000000BEABC1E9B4ABCBB5A1A4CAC0BDE7CAF710000000BEABC1E9B4ABCBB5A1A4CAC0BDE7CAF700000000809D0D6BFF7B366B320000006C6976652F6576656E742F63686E2F323032322F303432315F656C666576656E742F63616C656E6461722E7875692F302F3038000000D4DAC8FCC0F6D1C7B7BFBCE4D5D2B0AEB6FBCEC2BDD3C8A1D5CBBAC5C8CECEF1A3ACC7B0CDF9BEABC1E9B4E5CAD8BBA4CAC0BDE7CAF7A1A301"),
        [2370] = Convert.FromHexString("42090100000000000000000000000102040C000000C8FCC0F6D1C7B5C4BBA8C0BA0C000000C8FCC0F6D1C7B5C4BBA8C0BA00000000809D0D6BFF7B366B5400000075692F6576656E742F63686E5F6576656E745F323031362F3136303832355F6461696C795F617474656E64616E63652F666C6F776572626173636B65746F66736572696163616C656E6461722E7875692F302F3020000000CDEAB3C9BBA8C0BABBEEB6AFC8CECEF1A3ACC1ECC8A1B6D4D3A6BDB1C0F8A1A301"),
        [601] = Convert.FromHexString("59020100000000000000000000000102040E000000CFF1CBD8D3C2CABFB4F3B4B4D4EC0E000000CFF1CBD8D3C2CABFB4F3B4B4D4EC00000000809D0D6BFF7B366B0000000026000000BEADD3AACFF1CBD8C1ECB5D8A1A2CDEAB3C9BBEEB6AFC8CECEF1B2A2C1ECC8A1BDB1C0F8A1A300"),
        [4171] = Convert.FromHexString("4B1001000000000000000000000001020416000000C3FCD4CBBEF1D4F1A2F2A3BABBECE3E7B5C4D3E0CFEC16000000C3FCD4CBBEF1D4F1A2F2A3BABBECE3E7B5C4D3E0CFEC00000000809D0D6BFF7B366B3D0000004C6976652F4576656E742F43686E2F323032312F303931345F4465636973696F6E73756E746F44657374696E79322F55492F63616C2E7875692F302F3046000000D4DAC8FCC0F6D1C7C2C3B9DDD3EBC5B7B1B4CBB9A1A4C2DECAB2B0CDBAD5BDBBCCB8A3ACCDEAB3C9BBEEB6AFC8CECEF1BAF3BDF8C8EBB5C2C2E5CBB9BFF3C9BDCDE2CEA7A1A301"),
        [2532] = Convert.FromHexString("E40901000000000000000000000001020412000000B0A2C0ADB5C2C4B1C2D4D5BDB5DAB6FEBCBE12000000B0A2C0ADB5C2C4B1C2D4D5BDB5DAB6FEBCBE00000000809D0D6BFF7B366B2600000075692F6576656E742F6D6F6E737465726D6F636B626174746C655F63616C2E7875692F302F3052000000D4DAC8FCC0F6D1C7C2C3B9DDD5D2C5B5C0BCB2CED3EBB0A2C0ADB5C2C4B1C2D4D5BDB5DAB6FEBCBEA3ACD7E9BDA8B9D6CEEFD5F3C8DDCCF4D5BDBEE7C7E9A1A2CAD4C1B6D6AECBFED3EBC5C5CEBBC8FCA1A301"),
    };
    // Same event list for the native activity packet and [show quest on event].
    public byte[] VisibilityPacket()
    {
        var snapshot=Read();
        var active=VisibleEventIds(snapshot);
        var bytes=new List<byte>();Wire.PutU16(bytes,(ushort)active.Length);
        foreach(var id in active)
        {
            if (OfficialFullRecords.TryGetValue(id, out var full)) { bytes.AddRange(full); continue; }
            Wire.PutU16(bytes,id);bytes.Add(1);Wire.PutU32(bytes,0);Wire.PutU32(bytes,0);Wire.PutU32(bytes,0);
        }
        // Current client33B7750 reads U8 extras, then U16 id and twelve I32s.
        // Event2520 routes the first absolute Unix timestamp to DE3900.
        // An unset end stays unlimited in storage; 2038 is only the signed-I32 display horizon.
        WriteActivity03Parameters(bytes,snapshot,active);
        return bytes.ToArray();
    }
}
