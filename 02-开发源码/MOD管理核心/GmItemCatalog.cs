using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal sealed partial class ModManager
{
    private sealed record CatalogItem(int id,string name,string kind,string path,string key,string mod="",string icon="",int frame=-1);
    private sealed record CatalogIndex(string Hash,string Origin,List<CatalogItem> Items);
    private volatile CatalogIndex? itemIndex;
    private readonly object catalogBuild = new(), warmGate = new();
    private CancellationTokenSource? warmStop;
    private readonly ManualResetEventSlim catalogMayRead = new(true);

    // 仅后台预读让路。正常游戏校验和用户主动检索均不在这里等待。
    private void YieldToLaunch(CancellationToken stop)
    {
        if (!stop.CanBeCanceled) return;
        stop.ThrowIfCancellationRequested();
        if (!catalogMayRead.IsSet) catalogMayRead.Wait(stop);
    }

    private async Task<string> HashWarmPvfAsync(FileStream file, CancellationToken stop)
    {
        const int chunk = 128 * 1024;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] bytes = System.Buffers.ArrayPool<byte>.Shared.Rent(chunk);
        try
        {
            while (true)
            {
                YieldToLaunch(stop);
                int size = await file.ReadAsync(bytes.AsMemory(0, chunk), stop).ConfigureAwait(false);
                if (size == 0) break;
                hash.AppendData(bytes, 0, size);
            }
            YieldToLaunch(stop);
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(bytes, clearArray: true); }
    }

    private Task warmTask = Task.CompletedTask;

    // 两个 GM 入口和启动预读共用一次构建。只发布完整、已校验且过滤过的同版结果。
    private CatalogIndex IndexFor(string digest, CancellationToken stop = default)
    {
        if (itemIndex is { } ready && ready.Hash == digest) return ready;
        lock (catalogBuild)
        {
            YieldToLaunch(stop);
            if (itemIndex is { } current && current.Hash == digest) return current;
            var loaded = ReadCatalog(digest, stop);
            loaded.Items.RemoveAll(row => row.id < 0 || IsJewelAttribute(row.id));
            YieldToLaunch(stop);
            itemIndex = loaded;
            return loaded;
        }
    }

    // 窗口显示即准备，不等游戏开服。脚本和合包有更新时，先归还所有只读句柄。
    internal Task WarmCatalogAsync()
    {
        lock (warmGate)
        {
            if (!warmTask.IsCompleted) return warmTask;
            warmStop?.Dispose();
            warmStop = new CancellationTokenSource();
            var stop = warmStop.Token;
            return warmTask = Task.Run(async () =>
            {
                try
                {
                    if (stop.IsCancellationRequested || HasPending) return;
                    YieldToLaunch(stop);
                    using var file = OpenCatalogPvf();
                    var digest = await HashWarmPvfAsync(file, stop).ConfigureAwait(false);
                    IndexFor(digest, stop);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    // 此处只记录，实际查找仍需通过正常校验。临时失败允许前台重试。
                    log("GM 物品目录暂未预载，查找时会重新检查。"+ex.Message);
                }
            });
        }
    }

    internal Task PauseCatalogAsync()
    {
        lock (warmGate)
        {
            warmStop?.Cancel();
            return warmTask;
        }
    }

    private const int PageSize=30;

    // 宝戒的临时战斗属性借用装备附魔格式，不能作为玩家物品寄出。
    // 只认本次打包的专用清单，避开同一段内其它作品或原版的物品。
    private const string JewelAttributes="elf-jewel-enchant-v1";
    private const string JewelWatcher="jewel-watcher-room-v1";
    private const string JewelCrow="jewel-crow-monster-v1";
    private const string JewelCrowEffect="jewel-crow-effect-v1";
    private static readonly Lazy<HashSet<int>> BattleCards=new(() =>
    {
        var ids=new HashSet<int>();
        var templates=RepairTemplates.Value;
        foreach (var files in new[]{templates.Jewel.Files,templates.CrowEffect.Files})
        {
            using var reader=new StringReader(new UTF8Encoding(false,true).GetString(files["merge/list/stackable.lst"]).TrimStart('\uFEFF'));
            while(reader.ReadLine() is {} raw)
            {
                var line=raw.Trim();
                if(line.Length==0||line.StartsWith("//",StringComparison.Ordinal)||line=="#PVF_File")continue;
                int end=line.IndexOfAny([' ','\t']);
                if(end<=0||!int.TryParse(line.AsSpan(0,end),out int number)||number<=0)
                    throw new InvalidDataException("精灵宝戒内置资料的编号无效。");
                if(!ids.Add(number)||!files.ContainsKey("pvf/"+line[end..].Trim().Trim((char)96).Replace('\\','/')))
                    throw new InvalidDataException("宝戒临时属性清单重复或缺少资料。");
            }
        }
        return ids;
    });
    internal static bool IsJewelAttribute(int id)=>BattleCards.Value.Contains(id);

    internal (int[] Applied,bool Pending) AppliedEventRepairs()
    {
        try
        {
            var data=Load();
            if(HasPending || data.AppliedPvfHash==null)return ([],true);
            var repairs=RepairsFor(data,ReadRepairs());
            if(data.AppliedPvfHash!=Hash(Path.Combine(client,Script)))return ([],false);
            // 调整一项活动的档期时，其他已提交的基础修复仍然有效。
            var installed=data.Packs.Where(p=>p.RepairKey!=null&&p.Enabled).Select(p=>p.Id).ToHashSet(Names);
            bool Includes(string key)=>repairs.Any(r=>r.Key==key&&installed.Contains(r.Id));
            var ids=new List<int>();
            foreach(var repair in repairs)
            {
                if(!installed.Contains(repair.Id)||!int.TryParse(repair.Key,out int id))continue;
                if(id==2365&&!Includes("joust-lancelot"))continue;
                if(id==4171&&!Includes("destiny-guidance"))continue;
                if(id==4181&&(!Includes(JewelAttributes)||!Includes(JewelWatcher)||
                    !Includes(JewelCrow)||!Includes(JewelCrowEffect)))continue;
                ids.Add(id);
            }
            return (ids.ToArray(),ids.Count==0&&NeedsRepairs(data,repairs));
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            log("活动资源状态暂时不可用。"+ex.Message);
            return ([],false);
        }
    }

    // 取索引和发信分别校验客户端正在使用的文件，句柄保留到各自的操作结束。
    private FileStream OpenCatalogPvf()
    {
        if(HasPending)throw new InvalidOperationException("请先在 MOD 管理中恢复上次应用，再查找物品。");
        string path=Path.Combine(client,Script);
        ModImport.CheckParents(path);
        return File.OpenRead(path);
    }

    private (FileStream File,string Digest) LockPvf()
    {
        var file=OpenCatalogPvf();
        try {return (file,Convert.ToHexString(SHA256.HashData(file)));}
        catch {file.Dispose();throw;}
    }

    internal IDisposable HoldSelectedItem(string digest,int id,string name,string path)
    {
        if(IsJewelAttribute(id))throw new InvalidOperationException("精灵宝戒临时属性无法邮寄。");
        var (file,actual)=LockPvf();
        try
        {
            var index=itemIndex;
            if(actual!=digest||index?.Hash!=actual||
               !index.Items.Any(x=>x.id==id && x.name==name && x.path==path))
                throw new InvalidOperationException("客户端物品已变化，请刷新并重新选择物品。");
            return file;
        }
        catch {file.Dispose();throw;}
    }

    private static readonly Lazy<char[]> CatalogHanInitials = new(() =>
    {
        const string first = "啊芭擦搭蛾发噶哈击喀垃妈拿哦啪期然撒塌挖昔压匝";
        const string letters = "ABCDEFGHJKLMNOPQRSTWXYZ";
        var gbk = CodePagesEncodingProvider.Instance.GetEncoding(936);
        if (gbk == null) return Array.Empty<char>();
        var bytes = new byte[3755 * 2];
        for (int i = 0; i < bytes.Length / 2; i++)
        {
            bytes[2 * i] = (byte)(0xB0 + i / 94);
            bytes[2 * i + 1] = (byte)(0xA1 + i % 94);
        }
        var map = new char[0xA000 - 0x4E00];
        int group = -1;
        foreach (char c in gbk.GetString(bytes))
        {
            if (group + 1 < first.Length && c == first[group + 1]) group++;
            if (group < 0 || c is < '一' or > '鿿') return Array.Empty<char>();
            map[c - 0x4E00] = letters[group];
        }
        return group == letters.Length - 1 ? map : Array.Empty<char>();
    });

    private static int RankCatalogInitials(string name, string query, char[] map)
    {
        int matched = 0, start = 0;
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i], initial;
            if (char.IsAsciiLetter(c))
            {
                if (i > 0 && char.IsAsciiLetter(name[i - 1]) &&
                    !(char.IsAsciiLetterLower(name[i - 1]) && char.IsAsciiLetterUpper(c))) continue;
                initial = char.ToUpperInvariant(c);
            }
            else if (char.IsWhiteSpace(c) || char.IsPunctuation(c)) continue;
            else initial = (uint)(c - 0x4E00) < (uint)map.Length ? map[c - 0x4E00] : ' ';
            if (initial == query[matched])
            {
                if (matched == 0) start = i;
                if (++matched == query.Length) return start == 0 ? 5 : 6;
            }
            else if (matched != 0)
            {
                i = start;
                matched = 0;
            }
        }
        return -1;
    }

    internal object FindGmItems(string query,string category,int offset)
    {
        string text=query.Trim().Normalize(NormalizationForm.FormKC);
        if(text.Length is <1 or >60 || category is not ("" or "装备" or "道具" or "宠物" or "皮肤") || offset<0)
            throw new InvalidDataException("请填写 1 至 60 字的物品名称、首字母或编号。");
        var (file,digest)=LockPvf();
        using var lease=file;
        var index=IndexFor(digest);
        string[] words=text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        string digits=text.TrimStart('#');
        bool number=digits.Length>0&&digits.All(char.IsAsciiDigit);
        string? initials=text.Length>=2 && text.All(char.IsAsciiLetter) ? text.ToUpperInvariant() : null;
        var map=initials==null ? Array.Empty<char>() : CatalogHanInitials.Value;
        int Score(CatalogItem x)
        {
            if(number)
            {
                string n=x.id.ToString();
                if(n==digits)return 0;
                if(n.StartsWith(digits,StringComparison.Ordinal))return 1;
            }
            string name=x.name;
            if(Names.Equals(name,text))return 2;
            if(name.StartsWith(text,StringComparison.OrdinalIgnoreCase))return 3;
            foreach(string word in words)
                if(!name.Contains(word,StringComparison.OrdinalIgnoreCase))
                    return initials==null ? -1 : RankCatalogInitials(name,initials,map);
            return 4;
        }
        // 邮件接口的物品号必须为正数，0 号金币由“随信金币”单独填写。
        var hits=new List<(CatalogItem Item,int Rank)>();
        foreach(var row in index.Items)
        {
            if(row.id<1 || category!="" && row.kind!=category)continue;
            int rank=Score(row);
            if(rank>=0)hits.Add((row,rank));
        }
        var page=hits.OrderBy(x=>x.Rank).ThenBy(x=>x.Item.name.Length).ThenBy(x=>x.Item.id)
            .ThenBy(x=>x.Item.path,StringComparer.Ordinal).Skip(offset).Take(PageSize)
            .Select(x=>x.Item).ToArray();
        var icons=ModSpriteMerge.PreviewIcons(Path.Combine(client,"ImagePacks2"),page.Select(x=>(x.icon,x.frame)),log);
        var items=page.Select(x=>new{x.id,x.name,x.kind,x.path,x.mod,x.frame,icon=icons.GetValueOrDefault((x.icon,x.frame))}).ToArray();
        return new {items,total=hits.Count,offset,pageSize=PageSize,hash=digest,origin=index.Origin,size=index.Items.Count};
    }

    private CatalogIndex ReadCatalog(string digest, CancellationToken stop)
    {
        // 只缓存本进程中经过校验的这一版。旧版磁盘缓存和未应用的开关均不能改变结果。
        const string error="启动器的原版物品索引不完整，请恢复同版启动器。";
        if(digest!=BasePvf && !File.Exists(catalog))
            throw new InvalidDataException("找不到当前合包的作品清单，请恢复同版客户端的 extend/100CN管理 目录。");
        using var packed=typeof(ModManager).Assembly.GetManifestResourceStream("CN100.Items.gz")
            ??throw new InvalidDataException(error);
        using var input=new GZipStream(packed,CompressionMode.Decompress);
        using var reader=new StreamReader(input,new UTF8Encoding(false,true),false,65536);
        if(reader.ReadLine()!="CN100-v1 "+BasePvf)throw new InvalidDataException(error);
        var rows=new List<CatalogItem>();
        while(true)
        {
            if((rows.Count & 1023)==0)YieldToLaunch(stop);
            string line=reader.ReadLine()??throw new InvalidDataException(error);
            if(line=="END")break;
            var row=JsonSerializer.Deserialize<CatalogItem>(line);
            if(row==null || string.IsNullOrWhiteSpace(row.name) || string.IsNullOrWhiteSpace(row.path)
                || row.key==null || row.kind is not ("装备" or "道具" or "皮肤" or "宠物"))
                throw new InvalidDataException(error);
            rows.Add(row);
        }
        if(!reader.EndOfStream || rows.Count==0)throw new InvalidDataException(error);
        if(digest==BasePvf)return new CatalogIndex(digest,"本版原包 · 内置物品索引",rows);
        return new CatalogIndex(digest,"已核对内置修复和启用的拓展",OverlayItems(rows,digest,stop));
    }
}
