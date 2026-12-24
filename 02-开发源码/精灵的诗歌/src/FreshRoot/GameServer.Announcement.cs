#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// 進城公告: 服務端 N488 系統提示逐行下發, 不改 PVF。
// 小醬油/幸運勇士是客戶端 PVF 常駐按鈕, 點擊在本地開官網,
// 服務端收不到請求、攔截不了; 改以城鎮聊天「公告」隨時重看。
// 公告內容存 state/announcement.txt, 一行一條, 改完下次進城生效,
// 不用改代碼不用重啟; 檔案清空即停用公告。
public sealed partial class GameServer
{
    internal static readonly string[] DefaultAnnouncementLines =
    {
        "【伺服器公告】城鎮聊天輸入「公告」可隨時重看本公告。",
        "成長加速：先輸入「参加成长加速」報名，再輸入兩次「转换成长加速」確認轉換（60 秒內第二次生效，滿級前無法轉回劇情）。",
        "成長加速：等級禮包到級自動寄郵箱；95-99 級指引門點不動時，城鎮聊天輸入「前往指引」直達入口。",
        "決鬥任務：鷹吉/風鈴在本版不會顯示不用找人。廣場或決鬥大廳普通聊天輸入「鷹吉請教」或「決鬥請教」完成會面（繁簡都認）。",
        "決鬥任務：愛莎旁輸入「決鬥接取/決鬥挑戰/決鬥交付」，修煉、進階、勇士、單挑、擂台、配合、個人同理（名稱加接取/挑戰/交付）。",
        "決鬥任務：愛莎旁輸入「爱莎指引」看全部決鬥任務說明；勝點/段位達標的任務也可直接在任務面板交付。",
        "公會：城鎮聊天輸入「公会帮助」看公會指令；新角色創建即自動加入滿級公會。",
        "聖域降臨：Lv105史詩武器自選禮盒右鍵不會彈框，城鎮聊天輸入「開105武器盒」看說明，再輸入「開105武器盒勝負」或「開105武器盒本源」換子盒，子盒右鍵選武器。",
    };

    internal static string[] NormalizeAnnouncementLines(string[]? lines) =>
        (lines ?? Array.Empty<string>())
            .Select(line => (line ?? "").Trim())
            .Where(line => line.Length != 0)
            .Select(line => line.Length > 120 ? line[..120] : line)
            .Take(12)
            .ToArray();

    private string[] AnnouncementLines()
    {
        string path = Path.Combine(_store.StateDir, "announcement.txt");
        try
        {
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(_store.StateDir);
                File.WriteAllLines(path, DefaultAnnouncementLines);
                return DefaultAnnouncementLines;
            }
            return NormalizeAnnouncementLines(File.ReadAllLines(path));
        }
        catch (Exception e)
        {
            _log.Write("DIAG announcement-read-failed " + e.GetType().Name);
            return DefaultAnnouncementLines;
        }
    }

    private async Task PublishAnnouncementAsync(Stream stream, GameSession s, bool force = false)
    {
        if (s.Selected == null || s.Phase != "Town" || DuelChannel(s)) return;
        if (!force && s.AnnouncementShownCharacter == s.Selected.Id) return;
        string[] lines = AnnouncementLines();
        if (lines.Length == 0) return;
        s.AnnouncementShownCharacter = s.Selected.Id;
        foreach (string line in lines)
            await ActivityTextAsync(stream, s, line);
        await ActivityTextAsync(stream, s, "公告 · 以上指令在城鎮普通聊天輸入即可，輸入「公告」隨時重看。", shortNotice: true);
        _log.Write($"DIAG announcement char={s.Selected.Id} lines={lines.Length} force={force}");
    }

    private async Task<bool> TryAnnouncementChatAsync(Stream stream, GameSession s, byte[] body)
    {
        if (body.Length < 17 || body[0] is not (2 or 3) || s.Phase != "Town" ||
            !CurrentPlayer(s) || DuelChannel(s)) return false;
        int at = 7;
        if (!NativeSocialText.Read(body, ref at, 8, out string text) || at != body.Length ||
            text is not ("公告" or "公告框" or "查看公告" or "服务器公告" or "伺服器公告" or "指令" or "指令帮助" or "指令說明"))
            return false;
        await PublishAnnouncementAsync(stream, s, force: true);
        return true;
    }

    internal static string AnnouncementSelfTest()
    {
        void Assert(bool ok, string name)
        {
            if (!ok) throw new InvalidDataException("announcement-selftest " + name);
        }
        Assert(DefaultAnnouncementLines.Any(l => l.Contains("转换成长加速")), "growth-command");
        Assert(DefaultAnnouncementLines.Any(l => l.Contains("鷹吉請教")), "duel-meet");
        Assert(DefaultAnnouncementLines.Any(l => l.Contains("決鬥交付")), "duel-deliver");
        Assert(DefaultAnnouncementLines.Any(l => l.Contains("開105武器盒勝負")), "sanctuary-weapon-box");
        Assert(NormalizeAnnouncementLines(new[] { "  一  ", "", "二" }).SequenceEqual(new[] { "一", "二" }), "normalize");
        Assert(NormalizeAnnouncementLines(Enumerable.Range(0, 20).Select(i => "行" + i).ToArray()).Length == 12, "cap-lines");
        Assert(NormalizeAnnouncementLines(new[] { new string('字', 200) })[0].Length == 120, "cap-length");
        return "announcement-selftest PASS lines=" + DefaultAnnouncementLines.Length;
    }
}
