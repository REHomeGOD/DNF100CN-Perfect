using System;
using System.Collections.Generic;
using System.Net;
using System.Text;

namespace GMWorkbench
{
    // Server-rendered pages, inline CSS, no external assets.
    public static class Pages
    {
        public static string Esc(string s)
        {
            return WebUtility.HtmlEncode(s ?? "");
        }

        // Standard DNF base-job ids; display only, unknown ids fall back to #n.
        private static readonly string[] JobNames =
        {
            "鬼劍士(男)", "格鬥家(女)", "神槍手(男)", "魔法師(女)", "聖職者(男)",
            "神槍手(女)", "暗夜使者", "格鬥家(男)", "魔法師(男)", "黑暗武士",
            "締造者", "鬼劍士(女)", "守護者", "魔槍士", "槍劍士", "弓箭手",
        };

        public static string JobLabel(int job, int growType)
        {
            string name = job >= 0 && job < JobNames.Length ? JobNames[job] : ("職業#" + job);
            return name + " · grow " + growType;
        }

        private static string Layout(string title, string body, bool loggedIn)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("<!DOCTYPE html><html lang=\"zh-Hant\"><head><meta charset=\"utf-8\">");
            sb.Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
            sb.Append("<title>").Append(Esc(title)).Append(" · GM 工作台</title><style>");
            sb.Append("body{font-family:system-ui,'Microsoft JhengHei',sans-serif;margin:0;background:#14161a;color:#e6e8eb}");
            sb.Append("header{display:flex;gap:16px;align-items:center;padding:12px 20px;background:#1d2026;border-bottom:1px solid #333}");
            sb.Append("header a{color:#9ecbff;text-decoration:none}main{max-width:1100px;margin:0 auto;padding:20px}");
            sb.Append("table{border-collapse:collapse;width:100%;margin:12px 0}th,td{border:1px solid #333;padding:6px 8px;text-align:left;font-size:14px}");
            sb.Append("th{background:#23262e}tr:nth-child(even) td{background:#191c21}");
            sb.Append(".warn{background:#4a2b12;border:1px solid #a86a1c;padding:12px;border-radius:6px;margin:12px 0}");
            sb.Append(".ok{background:#17351d;border:1px solid #2e7d43;padding:12px;border-radius:6px;margin:12px 0}");
            sb.Append(".err{background:#4a1616;border:1px solid #a83a3a;padding:12px;border-radius:6px;margin:12px 0}");
            sb.Append(".card{background:#1d2026;border:1px solid #333;border-radius:8px;padding:16px;margin:16px 0}");
            sb.Append("input,select{background:#111318;color:#e6e8eb;border:1px solid #444;border-radius:4px;padding:6px 8px}");
            sb.Append("button{background:#2f6fd0;color:#fff;border:0;border-radius:4px;padding:7px 16px;cursor:pointer}");
            sb.Append("label{display:inline-block;margin:4px 10px 4px 0}.muted{color:#9aa3ad;font-size:13px}");
            sb.Append("form.inline{display:inline}h2{margin-top:28px}");
            sb.Append("</style></head><body><header><strong>GM 工作台</strong>");
            if (loggedIn)
            {
                sb.Append("<a href=\"/\">角色</a><a href=\"/guilds\">公會</a>");
                sb.Append("<span style=\"flex:1\"></span>");
                sb.Append("<form class=\"inline\" method=\"post\" action=\"/logout\"><button type=\"submit\">登出</button></form>");
            }
            sb.Append("</header><main>").Append(body).Append("</main></body></html>");
            return sb.ToString();
        }

        public static string Login(string error)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("<h1>登入</h1>");
            if (!string.IsNullOrEmpty(error))
                sb.Append("<div class=\"err\">").Append(Esc(error)).Append("</div>");
            sb.Append("<form method=\"post\" action=\"/login\">");
            sb.Append("<label>管理密碼 <input type=\"password\" name=\"password\" autocomplete=\"current-password\" required></label>");
            sb.Append("<button type=\"submit\">登入</button></form>");
            return Layout("登入", sb.ToString(), false);
        }

        public static string Banner(bool gameRunning)
        {
            if (gameRunning)
                return "<div class=\"warn\"><strong>遊戲服務運行中。</strong>"
                     + "服務端把存檔載入記憶體，運行中改文件不會被它看到，"
                     + "且會被它下一次存檔覆蓋。正確流程：先停遊戲服 → 在這裡修改 → 再啟遊戲服。"
                     + "若仍要寫入，必須勾選確認，並在寫入後、任何遊戲內存檔發生前立即重啟遊戲服。</div>";
            return "<div class=\"ok\">遊戲服務未運行（server.lock 未被持有），可安全修改存檔；改完再啟動遊戲服即可生效。</div>";
        }

        private static string ForceCheck(bool gameRunning)
        {
            if (!gameRunning) return "";
            return "<label><input type=\"checkbox\" name=\"force\" value=\"1\" required> "
                 + "我知道運行中寫入可能被覆蓋，寫後立即重啟遊戲服</label><br>";
        }

        private static string Csrf(string token)
        {
            return "<input type=\"hidden\" name=\"csrf\" value=\"" + Esc(token) + "\">";
        }

        public static string Dashboard(List<GameStore.AccountView> accounts,
                                       List<GameStore.CharView> chars,
                                       bool gameRunning, string message, string error)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("<h1>角色總覽</h1>").Append(Banner(gameRunning));
            if (!string.IsNullOrEmpty(message))
                sb.Append("<div class=\"ok\">").Append(Esc(message)).Append("</div>");
            if (!string.IsNullOrEmpty(error))
                sb.Append("<div class=\"err\">").Append(Esc(error)).Append("</div>");

            sb.Append("<h2>帳號（").Append(accounts.Count).Append("）</h2><table>");
            sb.Append("<tr><th>帳號</th><th>角色數</th><th>點券（帳號錢包）</th><th>註冊時間</th></tr>");
            foreach (GameStore.AccountView a in accounts)
            {
                sb.Append("<tr><td>").Append(Esc(a.Id)).Append("</td><td>").Append(a.CharacterCount)
                  .Append("</td><td>").Append(a.Cera.ToString("N0")).Append("</td><td>")
                  .Append(Esc(FormatUnix(a.Created))).Append("</td></tr>");
            }
            sb.Append("</table>");

            sb.Append("<h2>角色（").Append(chars.Count).Append("）</h2>");
            sb.Append("<label>搜尋 <input id=\"q\" type=\"search\" placeholder=\"角色名/帳號/公會\"></label>");
            sb.Append("<table id=\"chars\"><tr><th>ID</th><th>角色名</th><th>帳號</th><th>槽</th><th>等級</th>")
              .Append("<th>職業</th><th>金幣</th><th>點券</th><th>疲勞</th><th>公會</th><th>背包種類</th><th></th></tr>");
            foreach (GameStore.CharView c in chars)
            {
                sb.Append("<tr><td>").Append(c.Id).Append("</td><td>").Append(Esc(c.Name))
                  .Append("</td><td>").Append(Esc(c.AccountId)).Append("</td><td>").Append(c.Slot)
                  .Append("</td><td>").Append(c.Level).Append("</td><td>").Append(Esc(JobLabel(c.Job, c.GrowType)))
                  .Append("</td><td>").Append(c.Gold.ToString("N0")).Append("</td><td>").Append(c.Cera.ToString("N0"))
                  .Append("</td><td>").Append(c.Fatigue).Append("/").Append(c.FatigueLimit)
                  .Append("</td><td>").Append(Esc(c.GuildName)).Append("</td><td>").Append(c.InventoryKinds)
                  .Append("</td><td><a href=\"/char?id=").Append(c.Id).Append("\">編輯</a> · <a href=\"/inbox?id=")
                  .Append(c.Id).Append("\">郵箱</a></td></tr>");
            }
            sb.Append("</table>");
            sb.Append("<script>document.getElementById('q').addEventListener('input',function(e){"
                    + "var q=e.target.value.toLowerCase();document.querySelectorAll('#chars tr').forEach(function(r,i){"
                    + "if(i>0)r.style.display=r.textContent.toLowerCase().includes(q)?'':'none';});});</script>");
            return Layout("角色總覽", sb.ToString(), true);
        }

        public static string CharEdit(GameStore.CharView c, bool gameRunning,
                                      string csrf, string message, string error)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("<h1>").Append(Esc(c.Name)).Append(" <span class=\"muted\">#").Append(c.Id)
              .Append(" · 帳號 ").Append(Esc(c.AccountId)).Append(" · Lv").Append(c.Level)
              .Append(" · ").Append(Esc(JobLabel(c.Job, c.GrowType))).Append("</span></h1>");
            sb.Append(Banner(gameRunning));
            if (!string.IsNullOrEmpty(message))
                sb.Append("<div class=\"ok\">").Append(Esc(message)).Append("</div>");
            if (!string.IsNullOrEmpty(error))
                sb.Append("<div class=\"err\">").Append(Esc(error)).Append("</div>");

            sb.Append(AmountCard("金幣", c.Gold, "/edit/gold", c.Id, csrf, gameRunning,
                                 "角色金幣（state.gold）。"));
            sb.Append(AmountCard("點券", c.Cera, "/edit/cera", c.Id, csrf, gameRunning,
                                 "帳號錢包（AccountCera + 全帳號角色鏡像），同帳號所有角色共用。"));
            sb.Append(AmountCard("疲勞（剩餘）", c.Fatigue, "/edit/fatigue", c.Id, csrf, gameRunning,
                                 "上限 " + c.FatigueLimit + "，只能用「設定為」。", true));

            sb.Append("<div class=\"card\"><h2>等級</h2><p class=\"muted\">目前 Lv").Append(c.Level)
              .Append("。離線改級只寫 level+exp，不補成長技能/副職業階級（遊戲內 GM 才有）；")
              .Append("SP 按等級派生。降級同樣不回收技能。</p>");
            sb.Append("<form method=\"post\" action=\"/edit/level\">").Append(Csrf(csrf))
              .Append(HiddenId(c.Id)).Append(ForceCheck(gameRunning))
              .Append("<label>等級 <input type=\"number\" name=\"level\" min=\"1\" max=\"100\" value=\"")
              .Append(c.Level).Append("\" required></label><button type=\"submit\">設定等級</button></form></div>");

            sb.Append("<div class=\"card\"><h2>發放物品（郵件）</h2>");
            sb.Append("<p class=\"muted\">寫入郵箱（auction.json），進遊戲開郵箱領取，入包分類/堆疊由服務端處理。")
              .Append("只發 +0 物品：背包/郵件模型沒有強化/增幅實例字段。時裝/寵物/符文等特殊物品領取路徑未驗證，慎發。")
              .Append("郵件 30 天過期。</p>");
            sb.Append("<form method=\"post\" action=\"/edit/mail\">").Append(Csrf(csrf))
              .Append(HiddenId(c.Id)).Append(ForceCheck(gameRunning))
              .Append("<label>物品 ID <input type=\"number\" name=\"itemId\" min=\"1\" required></label>")
              .Append("<label>數量 <input type=\"number\" name=\"count\" min=\"1\" value=\"1\" required></label>")
              .Append("<label>附帶金幣 <input type=\"number\" name=\"gold\" min=\"0\" value=\"0\"></label><br>")
              .Append("<label>標題 <input type=\"text\" name=\"title\" maxlength=\"60\" placeholder=\"GM發放\"></label>")
              .Append("<label>正文 <input type=\"text\" name=\"body\" maxlength=\"500\" size=\"40\"></label>")
              .Append("<button type=\"submit\">發送郵件</button></form></div>");

            sb.Append("<p><a href=\"/\">← 返回總覽</a> · <a href=\"/inbox?id=").Append(c.Id)
              .Append("\">查看郵箱</a></p>");
            return Layout(c.Name, sb.ToString(), true);
        }

        private static string HiddenId(int id)
        {
            return "<input type=\"hidden\" name=\"charId\" value=\"" + id + "\">";
        }

        private static string AmountCard(string label, long current, string action, int charId,
                                         string csrf, bool gameRunning, string note,
                                         bool setOnly = false)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("<div class=\"card\"><h2>").Append(Esc(label)).Append("</h2>");
            sb.Append("<p class=\"muted\">目前 ").Append(current.ToString("N0"))
              .Append("。").Append(Esc(note)).Append("</p>");
            sb.Append("<form method=\"post\" action=\"").Append(action).Append("\">")
              .Append(Csrf(csrf)).Append(HiddenId(charId)).Append(ForceCheck(gameRunning));
            if (setOnly)
            {
                sb.Append("<input type=\"hidden\" name=\"mode\" value=\"set\">");
            }
            else
            {
                sb.Append("<label><select name=\"mode\"><option value=\"add\">增加</option>")
                  .Append("<option value=\"set\">設定為</option></select></label>");
            }
            sb.Append("<label>數值 <input type=\"number\" name=\"amount\" required></label>");
            sb.Append("<button type=\"submit\">套用</button></form></div>");
            return sb.ToString();
        }

        public static string Guilds(List<GameStore.GuildView> guilds, bool gameRunning)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("<h1>公會（").Append(guilds.Count).Append("）</h1>").Append(Banner(gameRunning));
            sb.Append("<table><tr><th>ID</th><th>名稱</th><th>會長</th><th>成員</th><th>階級</th>")
              .Append("<th>經驗</th><th>資金</th><th>晶體</th><th>公告</th></tr>");
            foreach (GameStore.GuildView g in guilds)
            {
                sb.Append("<tr><td>").Append(g.Id).Append("</td><td>").Append(Esc(g.Name))
                  .Append("</td><td>").Append(Esc(g.LeaderName)).Append("</td><td>").Append(g.Members)
                  .Append("</td><td>").Append(g.Tier).Append("</td><td>").Append(g.Xp.ToString("N0"))
                  .Append("</td><td>").Append(g.Funds.ToString("N0")).Append("</td><td>")
                  .Append(g.Crystals.ToString("N0")).Append("</td><td>").Append(Esc(g.Notice))
                  .Append("</td></tr>");
            }
            sb.Append("</table><p class=\"muted\">唯讀。公會等級由經驗+階級派生，見 GuildCN.Goals。</p>");
            return Layout("公會", sb.ToString(), true);
        }

        public static string Inbox(GameStore.CharView c, List<GameStore.MailView> mails,
                                   bool gameRunning)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("<h1>").Append(Esc(c.Name)).Append(" 的郵箱（最近 ")
              .Append(mails.Count).Append(" 封）</h1>").Append(Banner(gameRunning));
            sb.Append("<table><tr><th>ID</th><th>寄件人</th><th>標題</th><th>附件</th><th>金幣</th>")
              .Append("<th>點券</th><th>狀態</th><th>到期</th></tr>");
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (GameStore.MailView m in mails)
            {
                string status = m.ExpiresAt <= now ? "已過期"
                    : m.Claimed ? "已領取" : m.Read ? "已讀" : "未讀";
                sb.Append("<tr><td>").Append(m.Id).Append("</td><td>").Append(Esc(m.Sender))
                  .Append("</td><td>").Append(Esc(m.Title)).Append("<div class=\"muted\">")
                  .Append(Esc(m.Body)).Append("</div></td><td>").Append(Esc(m.Items))
                  .Append("</td><td>").Append(m.Gold.ToString("N0")).Append("</td><td>")
                  .Append(m.Cera.ToString("N0")).Append("</td><td>").Append(status)
                  .Append("</td><td>").Append(Esc(FormatUnix(m.ExpiresAt))).Append("</td></tr>");
            }
            sb.Append("</table><p><a href=\"/char?id=").Append(c.Id).Append("\">← 返回編輯</a></p>");
            return Layout("郵箱", sb.ToString(), true);
        }

        public static string FormatUnix(long seconds)
        {
            if (seconds <= 0) return "-";
            try
            {
                return DateTimeOffset.FromUnixTimeSeconds(seconds)
                    .ToOffset(TimeSpan.FromHours(8))
                    .ToString("yyyy-MM-dd HH:mm");
            }
            catch
            {
                return seconds.ToString();
            }
        }
    }
}
