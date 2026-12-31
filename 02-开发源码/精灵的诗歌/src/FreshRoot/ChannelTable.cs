using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace FreshRoot;

public sealed class ChannelTable
{
	internal const int ExtraPortStart = 20000;
	internal const int ExtraPortLimit = 49152;
	public sealed record ChanEndpoint(ChanDef Def, int Port);

	private const int FieldsPerChannel = 16;

	public static readonly uint[] DirectoryGroupOrder = new uint[26]
	{
		1u, 2u, 3u, 4u, 5u, 6u, 7u, 8u, 9u, 99u,
		100u, 101u, 111u, 103u, 104u, 105u, 106u, 107u, 108u, 110u,
		102u, 112u, 115u, 114u, 113u, 109u
	};

	private static readonly HashSet<int> SpecialTypes = new HashSet<int> { 8, 13, 23, 45, 50, 63, 67, 68, 69, 71, 72, 73, 74, 75, 76, 78 };

	private const string Group111Block = "[server]\n111\n1 `魔界大战` 54 `[evildom_war]` 0 0 0 0 0 0 0 0 0 0 0 `Lv.95~100`\n[/server]\n";

	private const string EvildomDungeonLine = "`[evildom_war]` `魔界大战` 5416 5417 5418 5419 5420 5421 5422 5423 5424 5425 5426 5427 5436 5437 5438 5439 5440 5441 100002670 100002671 100002672 100002673 100002674 100002675";

	public string ScriptText { get; }

	public IReadOnlyList<ChanDef> Channels { get; }

	public IReadOnlyList<ChanEndpoint> Endpoints { get; }

	public IReadOnlyList<ChanEndpoint> DirectoryEndpoints { get; }

	public IReadOnlyList<uint> GroupOrder { get; }

	// 仅在监听成功后生成本次会话的频道表。列表和进图路由共用相同的实际端口。
	internal ChannelTable(ChannelTable source, IReadOnlyDictionary<int, int> moved)
	{
		ScriptText = source.ScriptText;
		Channels = source.Channels;
		GroupOrder = source.GroupOrder;
		ChanEndpoint Bind(ChanEndpoint e) => moved.TryGetValue(e.Port, out int port) ? e with { Port = port } : e;
		Endpoints = source.Endpoints.Select(Bind).ToArray();
		DirectoryEndpoints = source.DirectoryEndpoints.Select(Bind).ToArray();
	}

	public ChannelTable(string scriptText,bool includeNeo=false)
	{
		string text = scriptText;
		if (!Regex.IsMatch(text, "\\[server\\]\\s*111\\s*\\r?\\n", RegexOptions.IgnoreCase))
		{
			text = text.TrimEnd() + "\n\n[server]\n111\n1 `魔界大战` 54 `[evildom_war]` 0 0 0 0 0 0 0 0 0 0 0 `Lv.95~100`\n[/server]\n";
		}
		// 只扩展本次启动的内存频道表。预留的 116 号组若已由本地脚本占用，则不覆盖。
		if (includeNeo && !Regex.IsMatch(text,@"\[server\]\s*116\s*\r?\n",RegexOptions.IgnoreCase) &&
			!Regex.IsMatch(text,@"(?m)^\s*\d+\s+`[^`]+`\s+79\s+",RegexOptions.IgnoreCase))
		{
			if (!text.Contains("`[neo_dimension]`",StringComparison.OrdinalIgnoreCase))
				text=text.TrimEnd()+"\n\n[dungeon]\n`[neo_dimension]` `魂·异界 - 彼方次元` 100000734 100000735 100000736 100000737 100000738 100000739\n[/dungeon]\n";
			text=text.TrimEnd()+"\n\n[server]\n116\n1 `魂·异界 - 彼方次元` 79 `[neo_dimension]` 0 0 0 0 0 0 0 0 0 0 0 `Lv.100~100`\n[/server]\n";
		}
		// The CN100 selector searches by Type 75. Group 117 is the local directory slot,
		// not the type. Never replace a server block or update the on-disk script.
		if (!Regex.IsMatch(text,@"\[server\]\s*117\s*\r?\n",RegexOptions.IgnoreCase) &&
			!Regex.IsMatch(text,@"(?m)^\s*\d+\s+`[^`]+`\s+75\s+"))
		{
			if (!text.Contains("`[ilrustrea]`",StringComparison.OrdinalIgnoreCase))
			{
				var maps=Enumerable.Range(400001003,301).Where(id=>AeternaStory.Linked((uint)id)!=null);
				text=text.TrimEnd()+"\n\n[dungeon]\n`[ilrustrea]` `永恒大陆` "+string.Join(" ",maps)+"\n[/dungeon]\n";
			}
			text=text.TrimEnd()+"\n\n[server]\n117\n1 `永恒大陆` 75 `[ilrustrea]` 0 0 0 0 0 0 0 0 0 0 0 `Lv.100~100`\n[/server]\n";
		}
        // 團隊頻道頁按類型找攻堅頻道：漩渦45/普雷50/希洛克67/奧茲瑪76。
        // 部署腳本只有普通頻道時團隊頁無頻道可進，內存補齊缺失攻堅組
        // （組號/類型/副本表對照完整 channel_info.etc），不改磁盤腳本。
        text = WithRaidChannel(text,115,45,"超时空漩涡","fiendwar",
            Enumerable.Range(291100339,25).Concat(new[]{5346}).Concat(Enumerable.Range(5350,9)).Append(400000016),"Lv.95~100");
        text = WithRaidChannel(text,114,50,"普雷·伊希斯","prey",
            Enumerable.Range(4988,12).Concat(new[]{5001,5002,5003}).Concat(Enumerable.Range(400000032,15)),"Lv.95~100");
        text = WithRaidChannel(text,113,67,"希洛克攻坚战","siroco",
            Enumerable.Range(100000231,42),"Lv.100~100");
        text = WithRaidChannel(text,109,76,"混沌之奥兹玛","ozma",
            Enumerable.Range(100000592,21).Concat(Enumerable.Range(400001551,10)),"Lv.100~100");
        // 半攻堅/特殊頻道同類缺失：部署腳本只有普通頻道時，洞察之眼63/
        // 未央幻境69/冥域71/流放者72/黑鴉73/啟示74/安徒恩23 在頻道表與
        // 目錄都沒有端點，客戶端切換查無目標只報「擁擠/無可連接頻道」。
        // 組號/類型對照服務端判定（IsOculusChannel 103/63、DarkChannel
        // 104/71、RevelationChannel 106/74、安徒恩 112/23），副本表取各玩法
        // 已登記的入場圖，不改磁盤腳本。
        // 本版 etc/channel_info.etc 的 99 组有 51、55。单机压缩表只保留了
        // 10..14。只补本组缺项，已有编号与本地配置均保留。
        text = WithDuelChannels(text);
        // 類型以 100CN 客戶端的頻道名稱表為準：69 MIANG_DEVIL_PALACE、
        // 72 MT_RANGE_OF_EXILE、73 BLACK_PURGATORY。編號錯位時客戶端會用
        // 另一個玩法的建隊介面，隊伍一定建不起來。征戰（舊 110/73）在客戶端
        // 沒有頻道類型，從西海岸城鎮 40 區域 8 進入，不再佔用黑鴉的 73。
        // 鍵值同樣沿用客戶端的寫法。
        text = WithRaidChannel(text,103,63,"洞察之眼","oculus",
            new[]{100000007,100000213,400000389,100002669},"Lv.100~100");
        text = WithRaidChannel(text,104,71,"冥域时空","dark_dimension",
            new[]{9650}.Concat(Enumerable.Range(400000897,20)),"Lv.100~100");
        text = WithRaidChannel(text,105,72,"流放者山脉","MTRangeOfExile",
            new[]{100000377,100000490,100000379,100000380,100000381}
                .Concat(Enumerable.Range(100000382,5)).Concat(Enumerable.Range(100002664,5)),"Lv.100~100");
        text = WithRaidChannel(text,106,74,"启示之夜","night_revelation",
            new[]{100000548},"Lv.100~100");
        text = WithRaidChannel(text,107,73,"黑鸦之境","black_purgatory",
            Enumerable.Range(100000521,7).Append(100002663),"Lv.100~100");
        text = WithRaidChannel(text,108,69,"云上长安","miang",
            MiangCatalog.Current.Dungeons.Dungeons.Keys.Order(),"Lv.100~100");
        text = WithRaidChannel(text,112,23,"安徒恩攻坚战","anton",
            Enumerable.Range(210,7).Concat(Enumerable.Range(218,7)),"Lv.85~100");
        // 00CFF670 按频道类型取精锐组。普通攻坚 67/76 不进入小队组 2。
        // 只给已存在的团本补独立入口，不改本机脚本或占用用户已定义的频道号。
        text = WithSquadChannel(text,113,67,68,"希洛克小队","siroco_squad",100000447,30);
        text = WithSquadChannel(text,109,76,78,"奥兹玛小队","ozma_squad",400001556,5);
		// 决斗场页按频道类型筛选：自由决斗 13、排位决斗 8（110cn 同型）。
		// 本地脚本缺失时在内存补齐，不改磁盘脚本；已有同型行不重复注入。
		if (!Regex.IsMatch(text, @"(?m)^\s*\d+\s+`[^`]+`\s+13\s+") ||
			!Regex.IsMatch(text, @"(?m)^\s*\d+\s+`[^`]+`\s+8\s+"))
		{
			if (!text.Contains("`[pvp]`", StringComparison.OrdinalIgnoreCase))
				text = text.TrimEnd() + "\n\n[dungeon]\n`[pvp]` `决斗场`\n[/dungeon]\n";
			var duel = new List<string>();
			if (!Regex.IsMatch(text, @"(?m)^\s*251\s+`") && !Regex.IsMatch(text, @"(?m)^\s*\d+\s+`[^`]+`\s+13\s+"))
				duel.Add("251 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 50 100 0 0 0 0 `Lv.50~100`");
			if (!Regex.IsMatch(text, @"(?m)^\s*252\s+`") && !Regex.IsMatch(text, @"(?m)^\s*\d+\s+`[^`]+`\s+8\s+"))
				duel.Add("252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 100 0 0 0 0 `Lv.50~100`");
			if (duel.Count > 0)
			{
				// 必须并入既有 1 组区块：另起一个同组 [server] 1 区块会让客户端
				// 解析时覆盖原频道，自动连接找不到上次频道而无限重试。
				var group1 = Regex.Match(text, @"(?is)(\[server\]\s*1\s*\r?\n)(.*?)(\[/server\])");
				text = group1.Success
					? text.Insert(group1.Groups[2].Index + group1.Groups[2].Length,
						string.Join("\n", duel) + "\n")
					: text.TrimEnd() + "\n\n[server]\n1\n" + string.Join("\n", duel) + "\n[/server]\n";
			}
		}
		ScriptText = BuildScriptText(text);
		List<ChanDef> list = new List<ChanDef>();
		foreach (Match item in Regex.Matches(text, "\\[server\\](.*?)\\[/server\\]", RegexOptions.IgnoreCase | RegexOptions.Singleline))
		{
			string[] array = (from l in item.Groups[1].Value.Split('\n')
				select l.Trim().TrimEnd('\r') into l
				where l.Length > 0
				select l).ToArray();
			if (array.Length < 2 || !uint.TryParse(array[0], NumberStyles.None, CultureInfo.InvariantCulture, out var group))
			{
				continue;
			}
			foreach (string item2 in array.Skip(1))
			{
				string[] array2 = (from m in Regex.Matches(item2, "`[^`]*`|\\S+")
					select m.Value).ToArray();
				if (array2.Length != 16 || !uint.TryParse(array2[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || !int.TryParse(array2[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
				{
					continue;
				}
				string text2 = array2[1].Trim('`');
				string dungeon = array2[3].Trim('`');
				if (text2.Length == 0)
				{
					continue;
				}
				bool flag = true;
				for (int num = 4; num <= 14; num++)
				{
					if (!double.TryParse(array2[num], NumberStyles.Float, CultureInfo.InvariantCulture, out var _))
					{
						flag = false;
						break;
					}
				}
				if (flag && !list.Any((ChanDef d) => d.Group == group && d.Id == id))
				{
					list.Add(new ChanDef(group, id, result, text2, dungeon));
				}
			}

		}
		Channels = list;
		List<ChanEndpoint> list2 = new List<ChanEndpoint>();
		int next = ExtraPortStart;
		bool first = true;
		ChanDef[] source = (from d in list
			orderby d.Group, d.Id
			select d).ToArray();
		foreach (ChanDef item3 in source.Where((ChanDef d) => d.Type == 22))
		{
			list2.Add(new ChanEndpoint(item3, Assign(item3)));
		}
		foreach (ChanDef item4 in source.Where((ChanDef d) => SpecialTypes.Contains(d.Type) || d.Type==EmpireArenaCN.Channel || d.Group == 111 ||
			includeNeo && d.Type==NeoDimensionCN.Channel && d.Dungeon=="[neo_dimension]"))
		{
			list2.Add(new ChanEndpoint(item4, Assign(item4)));
		}
        // Append after every existing endpoint to preserve their port assignments.
        foreach(var channel in source.Where(d=>d.Group==99 && d.Dungeon=="[none]" &&
            ((d.Id==51 && d.Type==4) || (d.Id==55 && d.Type==5) || d.Type is 8 or 13)))
            list2.Add(new ChanEndpoint(channel,Assign(channel)));
		Endpoints = list2;
		DirectoryEndpoints = list2.Where((ChanEndpoint e) => e.Def.Group != 98 && e.Def.Dungeon != "[stormpass]").ToArray();
		GroupOrder = DirectoryGroupOrder.Where((uint g) => DirectoryEndpoints.Any((ChanEndpoint e) => e.Def.Group == g))
			.Concat(DirectoryEndpoints.Where(e=>e.Def.Type is NeoDimensionCN.Channel or AeternaCN.Channel or EmpireArenaCN.Channel)
				.Select(e=>e.Def.Group)).Distinct().ToArray();
		int Assign(ChanDef c)
		{
			int result3;
			if (first)
			{
				result3 = 10019;
				first = false;
			}
			else
			{
				if (next >= ExtraPortLimit)
				{
					throw new InvalidDataException("Channel endpoint capacity exceeded");
				}
				result3 = next++;
			}
			return result3;
		}
	}

    private static string WithRaidChannel(string text,int group,int type,string name,
        string key,IEnumerable<int> maps,string level)
    {
        if (Regex.IsMatch(text,$@"\[server\]\s*{group}\s*\r?\n",RegexOptions.IgnoreCase) ||
            Regex.IsMatch(text,$@"(?m)^\s*\d+\s+`[^`]+`\s+{type}\s+")) return text;
        string dungeon=text.Contains($"`[{key}]`",StringComparison.OrdinalIgnoreCase) ? "" :
            $"\n[dungeon]\n`[{key}]` `{name}` {string.Join(" ",maps)}\n[/dungeon]\n";
        return text.TrimEnd()+dungeon+
            $"\n[server]\n{group}\n1 `{name}` {type} `[{key}]` 0 0 0 0 0 0 0 0 0 0 0 `{level}`\n[/server]\n";
    }

    internal static string SelfTest()
    {
        var table=new ChannelTable(DefaultScript());
        (uint Group,int Type)[] raids={(115,45),(114,50),(113,67),(109,76),(113,68),(109,78),(103,63),(104,71),(105,72),(106,74),(107,73),(108,69),(112,23)};
        foreach(var (group,type) in raids)
            if(!table.Endpoints.Any(e=>e.Def.Group==group&&e.Def.Type==type))
                return $"channel-selftest FAIL missing group={group} type={type}";
        if(table.Endpoints.Select(e=>e.Port).Distinct().Count()!=table.Endpoints.Count)
            return "channel-selftest FAIL duplicate endpoint port";
        if(!table.ScriptText.Contains("`[fiendwar]`")||!table.ScriptText.Contains("`[ozma]`")||
           !table.ScriptText.Contains("`[oculus]`")||!table.ScriptText.Contains("`[miang]`")||
           !table.ScriptText.Contains("`[MTRangeOfExile]`")||!table.ScriptText.Contains("`[black_purgatory]`"))
            return "channel-selftest FAIL script missing raid dungeon";
        var again=new ChannelTable(table.ScriptText);
        if(again.Endpoints.Count(e=>e.Def.Type==45)!=1||again.Endpoints.Count(e=>e.Def.Type==76)!=1||
           again.Endpoints.Count(e=>e.Def.Type==63)!=1||again.Endpoints.Count(e=>e.Def.Type==73)!=1||
           again.Endpoints.Count(e=>e.Def.Type==72)!=1||again.Endpoints.Count(e=>e.Def.Type==69)!=1||
           !raids.All(r=>table.GroupOrder.Contains(r.Group)&&table.DirectoryEndpoints.Any(e=>e.Def.Group==r.Group)))
            return "channel-selftest FAIL raid channel duplicated";
        return $"channel-selftest PASS endpoints={table.Endpoints.Count} raids=4 squads=2 special=7";
    }

    private static string WithSquadChannel(string text,int group,int ordinary,int squad,string name,
        string key,int first,int count)
    {
        if (Regex.IsMatch(text,$@"(?m)^\s*\d+\s+`[^`]+`\s+{squad}\s+")) return text;
        var block=Regex.Match(text,$@"(?is)\[server\]\s*{group}\s*\r?\n(.*?)\[/server\]");
        if (!block.Success || !Regex.IsMatch(block.Groups[1].Value,$@"(?m)^\s*\d+\s+`[^`]+`\s+{ordinary}\s+"))
            return text;
        var taken=Regex.Matches(block.Groups[1].Value,@"(?m)^\s*(\d+)\s+`")
            .Select(m=>int.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture)).ToHashSet();
        int id=Enumerable.Range(2,254).FirstOrDefault(i=>!taken.Contains(i));
        if (id==0) return text;
        string row=$"{id} `{name}` {squad} `[{key}]` 0 0 0 0 0 0 0 0 0 0 0 `Lv.100~100`\n";
        string maps=text.Contains($"`[{key}]`",StringComparison.OrdinalIgnoreCase) ? "" :
            $"[dungeon]\n`[{key}]` `{name}` {string.Join(" ",Enumerable.Range(first,count))}\n[/dungeon]\n";
        return text.Insert(block.Groups[1].Index+block.Groups[1].Length,row).Insert(block.Index,maps);
    }

	public static string BuildScriptText(string raw)
	{
		List<string> list = (from l in raw.Split('\n')
			select l.TrimEnd('\r')).ToList();
		while (list.Count > 0)
		{
			if (list[list.Count - 1].Length != 0)
			{
				break;
			}
			list.RemoveAt(list.Count - 1);
		}
		for (int num = 0; num + 1 < list.Count; num++)
		{
			if (list[num] == "[server]" && list[num + 1] == "111")
			{
				int num2 = list.IndexOf("[/server]", num);
				if (num2 < 0)
				{
					num2 = list.Count - 1;
				}
				int num3 = ((num > 0 && list[num - 1].Length == 0) ? (num - 1) : num);
				list.RemoveRange(num3, num2 - num3 + 1);
				break;
			}
		}
		StringBuilder w = new StringBuilder();
		int num4 = 0;
		while (num4 < list.Count)
		{
			string text = list[num4];
			if (text == "[dungeon]")
			{
				int num5 = list.IndexOf("[/dungeon]", num4);
				if (num5 < 0)
				{
					num5 = list.Count - 1;
				}
				for (int num6 = num4; num6 <= num5; num6++)
				{
					Line(list[num6], "\r\n");
				}
				num4 = num5 + 1;
			}
			else if (text == "[server]")
			{
				int num7 = list.IndexOf("[/server]", num4);
				if (num7 < 0)
				{
					num7 = list.Count - 1;
				}
				uint result = 0u;
				if (num4 + 1 < list.Count)
				{
					uint.TryParse(list[num4 + 1], out result);
				}
				if (result == 98)
				{
					Line("", "\r\n");
				}
				else
				{
					bool flag = result >= 99;
					for (int num8 = num4; num8 <= num7; num8++)
					{
						string text2 = list[num8];
						if (!text2.Contains("[stormpass]"))
						{
							string ending;
							if (flag)
							{
								ending = "\r\n";
							}
							else
							{
								ending = ((text2 == "[/server]") ? "\r\n" : "\n");
							}
							Line(text2, ending);
						}
					}
				}
				num4 = num7 + 1;
			}
			else if (text.Length == 0)
			{
				Line("", "\r\n");
				num4++;
			}
			else
			{
				Line(text, "\n");
				num4++;
			}
		}
		Line("", "\n");
		Line("[dungeon]", "\n");
		Line("`[evildom_war]` `魔界大战` 5416 5417 5418 5419 5420 5421 5422 5423 5424 5425 5426 5427 5436 5437 5438 5439 5440 5441 100002670 100002671 100002672 100002673 100002674 100002675", "\n");
		Line("[/dungeon]", "\n");
		Line("[server]", "\n");
		Line("111", "\n");
		Line("1 `魔界大战` 54 `[evildom_war]` 0 0 0 0 0 0 0 0 0 0 0 `Lv.95~100`", "\n");
		Line("[/server]", "\n");
		return w.ToString();
		void Line(string value, string value2)
		{
			w.Append(value);
			w.Append(value2);
		}
	}

	public bool TryGetChannelByPort(int port, out uint group, out uint id)
	{
		group = 99;
		id = 14;
		foreach (ChanEndpoint endpoint in Endpoints)
		{
			if (endpoint.Port == port)
			{
				group = endpoint.Def.Group;
				id = endpoint.Def.Id;
				return true;
			}
		}
		return false;
	}

	public static ChannelTable Load(string path, FileLog log,bool includeNeo=false)
	{
		if (!File.Exists(path))
		{
			log.Write("channel script missing, using built-in default: " + path);
			return new ChannelTable(DefaultScript(),includeNeo);
		}
		return new ChannelTable(File.ReadAllText(path),includeNeo);
	}

	public static string DefaultScript()
	{
		return "[server]\n1\n1 `洛兰` 2 `[elven_guard]` 10 0 0 0 0 0 0 0 0 0 0 ``\n10 `格兰之森` 22 `[granfloris]` 5 0 0 0 0 0 0 0 0 0 0 `Lv.01~16`\n[/server]\n[dungeon]\n`[elven_guard]` `艾尔文防线` 1 2\n[/dungeon]\n";
	}

	public byte[] BuildDirectoryPlain(string publicIp, Func<ChanDef, uint> online)
	{
		List<byte> list = new List<byte>();
		uint[] array = GroupOrder.ToArray();
		Wire.PutU32(list, (uint)array.Length);
		uint[] array2 = array;
		foreach (uint g in array2)
		{
			ChanEndpoint[] array3 = (from e in DirectoryEndpoints
				where e.Def.Group == g
				orderby e.Def.Id
				select e).ToArray();
			Wire.PutU32(list, g);
			Wire.PutU32(list, (uint)array3.Length);
			ChanEndpoint[] array4 = array3;
			foreach (ChanEndpoint chanEndpoint in array4)
			{
				Wire.PutFixed(list, "#ch." + chanEndpoint.Def.Id, 20);
				Wire.PutU32(list, 500u);
				Wire.PutU32(list, online(chanEndpoint.Def));
				Wire.PutFixed(list, publicIp, 32);
				Wire.PutU32(list, (uint)chanEndpoint.Port);
			}
		}
		return list.ToArray();
	}
    private static string WithDuelChannels(string text)
    {
        var group=Regex.Match(text,@"(?ms)^\[server\]\r?\n99\r?\n(?<rows>.*?)^\[/server\]");
        if(!group.Success)return text;
        var rows=group.Groups["rows"];
        string add="";
        if(!Regex.IsMatch(rows.Value,@"(?m)^[ \t]*51[ \t]"))
            add+="51 `新手决斗场` 4 `[none]` 0 0 0 0 0 0 0 0 0 0 0 ``\n";
        if(!Regex.IsMatch(rows.Value,@"(?m)^[ \t]*55[ \t]"))
            add+="55 `自由练习场` 5 `[none]` 0 0 0 0 0 0 0 0 0 0 0 ``\n";
        // 031A4F17 按类型 8 选频道，0219C041 仅在类型 8 为 10/4 加载风铃道场。
        // 99 组原表没有该类型，54 只用作本机空位，不覆盖原表或管理者的自定义行。
        if(!Regex.IsMatch(rows.Value,@"(?m)^[ \t]*54[ \t]") &&
           !Regex.IsMatch(rows.Value,@"(?m)^[ \t]*\d+[ \t]+`[^`]+`[ \t]+8[ \t]"))
            add+="54 `决斗场` 8 `[none]` 0 0 0 0 0 0 0 0 0 0 0 `Lv.50~100`\n";
        // 022F3B26..022F3BE4 的自由决斗分支另取类型 13。56 也只是本地空位。
        if(!Regex.IsMatch(rows.Value,@"(?m)^[ \t]*56[ \t]") &&
           !Regex.IsMatch(rows.Value,@"(?m)^[ \t]*\d+[ \t]+`[^`]+`[ \t]+13[ \t]"))
            add+="56 `自由决斗场` 13 `[none]` 0 0 0 0 0 0 0 0 0 0 0 `Lv.50~100`\n";
        return text.Insert(rows.Index+rows.Length,add);
}

}
