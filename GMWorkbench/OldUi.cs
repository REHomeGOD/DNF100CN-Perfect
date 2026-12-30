namespace GMWorkbench
{
    // Old B-version GM panel UI, ported verbatim from
    // Server/DNFServer/GmWeb/GmHttpHost.cs (HtmlUi) in the retired
    // /opt/dnf100-src tree. Only changes: api() gained a confirm-retry for
    // writes while the game server is running (standalone file editing can
    // be overwritten by the server), and two hint lines describe the
    // stop-server workflow instead of online hot-refresh.
    internal static class OldUi
    {
        public const string Html = """

<!doctype html>
<html lang="zh-Hant">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>DNF100 · GM 營運工作台</title>
<style>
:root{--bg:#f4f6fb;--card:#fff;--line:#e2e8f0;--ink:#0f172a;--muted:#64748b;--pri:#2563eb;--pri-d:#1d4ed8;--ok:#16a34a;--warn:#d97706;--err:#dc2626;--soft:#eff6ff;--r:10px}
*{box-sizing:border-box}
body{margin:0;background:var(--bg);color:var(--ink);font:14px/1.5 "Microsoft JhengHei","PingFang TC",system-ui,-apple-system,sans-serif}
header{position:sticky;top:0;z-index:20;background:#fff;border-bottom:1px solid var(--line);padding:10px 18px;display:flex;align-items:center;gap:12px;flex-wrap:wrap}
.brand{display:flex;align-items:center;gap:8px;font-weight:800;font-size:17px;color:var(--ink);text-decoration:none}
.brand-mark{width:28px;height:28px;border-radius:8px;background:var(--pri);color:#fff;display:grid;place-items:center;font-weight:900}
.brand small{font-weight:500;font-size:12px;color:var(--muted);margin-left:4px}
.tag{background:var(--soft);color:var(--pri);padding:3px 9px;border-radius:99px;font-size:12px;font-weight:600}
.pills{display:flex;gap:8px;margin-left:auto;align-items:center;flex-wrap:wrap}
.pill{background:#f1f5f9;border:1px solid var(--line);padding:4px 10px;border-radius:99px;font-size:12px;color:#334155}
.pill.ok{background:#dcfce7;border-color:#bbf7d0;color:#15803d}
.shell{display:grid;grid-template-columns:300px 1fr;min-height:calc(100vh - 51px)}
@media(max-width:900px){.shell{grid-template-columns:1fr}}
aside{background:#fff;border-right:1px solid var(--line);padding:14px;display:flex;flex-direction:column;gap:12px}
.focus{border:1px solid #bfdbfe;background:linear-gradient(180deg,#eff6ff,#fff);border-radius:var(--r);padding:12px}
.focus-head{display:flex;justify-content:space-between;font-size:12px;color:var(--muted)}
.focus-name{display:flex;align-items:center;gap:8px;font-size:16px;font-weight:800;margin:4px 0}
.dot{width:9px;height:9px;border-radius:50%;background:#94a3b8;display:inline-block}
.dot.on{background:var(--ok);box-shadow:0 0 0 3px #dcfce7}
.focus-meta{font-size:12px;color:#334155;display:grid;grid-template-columns:1fr 1fr;gap:4px 8px;margin-top:8px}
.char-list{display:flex;flex-direction:column;gap:6px;max-height:calc(100vh - 330px);overflow:auto}
.char-item{border:1px solid var(--line);border-radius:8px;padding:8px 10px;cursor:pointer;background:#fff;text-align:left;transition:.12s}
.char-item:hover{border-color:#93c5fd;background:#f8fafc}
.char-item.active{border-color:var(--pri);background:var(--soft)}
.char-row1{display:flex;justify-content:space-between;align-items:center;font-weight:700}
.char-row2{font-size:12px;color:var(--muted);margin-top:2px;display:flex;gap:6px;flex-wrap:wrap}
main{padding:16px 20px;display:flex;flex-direction:column;gap:14px;max-width:1280px}
.tabs{display:flex;gap:6px;flex-wrap:wrap;border-bottom:1px solid var(--line);padding-bottom:8px}
.tab{border:1px solid transparent;background:transparent;padding:7px 14px;border-radius:8px;cursor:pointer;font-weight:600;color:#475569;font-size:14px}
.tab:hover{background:#e2e8f0}
.tab.active{background:var(--pri);color:#fff}
.pane{display:none;flex-direction:column;gap:14px}
.pane.active{display:flex}
.card{background:var(--card);border:1px solid var(--line);border-radius:var(--r);padding:16px}
.card h3{margin:0 0 10px;font-size:15px;display:flex;align-items:center;justify-content:space-between}
.grid2{display:grid;grid-template-columns:repeat(auto-fit,minmax(280px,1fr));gap:14px}
.row{display:flex;gap:8px;align-items:center;flex-wrap:wrap}
.field{display:flex;flex-direction:column;gap:4px;font-size:12px;color:#475569;flex:1;min-width:120px}
input,select{border:1px solid #cbd5e1;border-radius:7px;padding:7px 10px;font:14px inherit;background:#fff;color:var(--ink)}
input:focus,select:focus{outline:2px solid #93c5fd;border-color:var(--pri)}
button{border:1px solid #cbd5e1;background:#fff;color:var(--ink);border-radius:7px;padding:7px 12px;font:13px/1.2 inherit;font-weight:600;cursor:pointer}
button:hover{background:#f1f5f9}
button.pri{background:var(--pri);border-color:var(--pri);color:#fff}
button.pri:hover{background:var(--pri-d)}
button.ok{background:var(--ok);border-color:var(--ok);color:#fff}
button.warn{background:#fef3c7;border-color:#fde68a;color:#92400e}
button.err{background:#fee2e2;border-color:#fecaca;color:#b91c1c}
button.sm{padding:4px 9px;font-size:12px}
table{width:100%;border-collapse:collapse;font-size:13px}
th,td{padding:7px 8px;border-bottom:1px solid var(--line);text-align:left}
th{background:#f8fafc;color:#475569;font-weight:600}
.scroll-box{max-height:360px;overflow:auto;border:1px solid var(--line);border-radius:8px}
.badge{display:inline-block;padding:2px 7px;border-radius:99px;font-size:11px;font-weight:700;background:#e2e8f0;color:#334155}
.badge.eq{background:#dbeafe;color:#1d4ed8}
.badge.it{background:#dcfce7;color:#15803d}
.badge.pet{background:#fce7f3;color:#be185d}
.badge.sk{background:#fef3c7;color:#b45309}
.toast{position:fixed;right:20px;bottom:20px;z-index:50;padding:10px 16px;border-radius:9px;color:#fff;font-weight:600;box-shadow:0 8px 24px rgba(15,23,42,.2);display:none;max-width:460px}
.toast.ok{background:#15803d}.toast.err{background:#b91c1c}.toast.info{background:#1d4ed8}
.hint{font-size:12px;color:var(--muted);margin:4px 0 0}
.notice{background:#fffbeb;border:1px solid #fde68a;color:#92400e;padding:9px 12px;border-radius:8px;font-size:13px}
.modal-mask{position:fixed;inset:0;background:rgba(15,23,42,.45);z-index:60;display:none;align-items:center;justify-content:center}
.modal-mask.open{display:flex}
.modal{background:#fff;border-radius:12px;padding:20px;min-width:300px;max-width:92vw;box-shadow:0 18px 50px rgba(15,23,42,.3)}
.modal h4{margin:0 0 6px;font-size:16px}
.modal .opts{display:flex;gap:8px;flex-wrap:wrap;margin-top:14px}
.modal .opts button{flex:1;padding:12px 10px;font-size:15px}
input:disabled,select:disabled{background:#f1f5f9;color:#94a3b8}
</style>
</head>
<body>
<header>
  <a class="brand" href="/"><span class="brand-mark">D</span>DNF100 <small>GM 營運工作台</small></a>
  <span class="tag">100級原生檔案模式 · 區網專用</span>
  <div class="pills">
    <span id="pill-online" class="pill">在線 — 人</span>
    <span id="pill-cat" class="pill">PVF 索引載入中…</span>
    <span id="pill-conn" class="pill ok">連線正常</span>
    <button id="btn-refresh" type="button">重新整理</button>
  </div>
</header>

<div class="shell">
  <aside>
    <div class="focus">
      <div class="row" style="margin-bottom:8px"><button id="btn-char-delete" class="err sm" type="button" disabled>刪除角色</button><button id="btn-wipe" class="err sm" type="button">一鍵清檔</button></div>
      <div class="focus-head"><span>目前聚焦角色</span><span id="f-acc">未選擇</span></div>
      <div class="focus-name"><span id="f-dot" class="dot"></span><span id="f-name">請點擊下方角色</span></div>
      <div class="focus-meta" id="f-meta"></div>
    </div>
    <input id="char-filter" type="search" placeholder="篩選角色名 / 帳號 / ID">
    <div id="char-list" class="char-list">載入角色中…</div>
    <p class="hint">舊版工作台介面，線上熱更新：修改經遊戲服 GM 通道即時生效，不停服、不斷線（在線角色請在城鎮，副本中會被拒絕）。通道不可用時才會回退停服寫入並跳提示。</p>
  </aside>

  <main>
    <nav class="tabs">
      <button class="tab active" data-pane="pane-items">發送郵件與物品搜尋</button>
      <button class="tab" data-pane="pane-role">角色屬性與貨幣</button>
      <button class="tab" data-pane="pane-quest">任務與副本次數</button>
      <button class="tab" data-pane="pane-gear">裝備強化打造</button>
      <button class="tab" data-pane="pane-guild">滿級公會管理</button>
      <button class="tab" data-pane="pane-sys">活動、帳號與系統</button>
      <button class="tab" data-pane="pane-broadcast">拾取播報</button>
      <button class="tab" data-pane="pane-companion">智能隊友</button>
    </nav>

    <section id="pane-items" class="pane active">
      <div class="card">
        <h3>100 級 Script.pvf 物品搜尋 <span id="search-stat" class="hint">支援繁體／簡體中文名稱或物品 ID</span></h3>
        <div class="row">
          <input id="q-text" type="search" style="flex:2;min-width:220px" placeholder="輸入物品名稱（如 疲勞、強化券、史詩、無色）或數字 ID">
          <select id="q-kind">
            <option value="">全部類別</option>
            <option value="装备">裝備</option>
            <option value="道具">道具</option>
            <option value="宠物">寵物</option>
            <option value="皮肤">皮膚</option>
          </select>
          <button id="btn-search" class="pri" type="button">搜尋物品</button>
        </div>
        <div class="row" style="margin-top:8px">
          <span class="hint">常用快搜：</span>
          <button class="sm" data-q="疲劳">疲勞藥</button>
          <button class="sm" data-q="强化券">強化券</button>
          <button class="sm" data-q="增幅券">增幅券</button>
          <button class="sm" data-q="无色小晶块">無色小晶塊</button>
          <button class="sm" data-q="时间引导石">時間引導石</button>
          <button class="sm" data-q="契约">契約</button>
          <button class="sm" data-q="礼盒">禮盒</button>
        </div>
        <div class="scroll-box" style="margin-top:10px">
          <table>
            <thead><tr><th style="width:105px">物品 ID</th><th>物品名稱</th><th style="width:70px">類別</th><th style="width:150px">操作</th></tr></thead>
            <tbody id="search-tbody"><tr><td colspan="4" class="hint">輸入關鍵字後按 Enter 或點「搜尋物品」</td></tr></tbody>
          </table>
        </div>
      </div>

      <div class="grid2">
        <div class="card">
          <h3>發送物品郵件（線上寄出，在線即時提醒）</h3>
          <div class="row">
            <label class="field">物品 ID<input id="m-item" type="number" placeholder="點上方搜尋結果自動填入"></label>
            <label class="field">數量<input id="m-count" type="number" value="1" min="1"></label>
          </div>
          <div class="row" style="margin-top:8px">
            <label class="field">隨信金幣<input id="m-gold" type="number" value="0" min="0"></label>
            <label class="field">郵件標題<input id="m-subject" type="text" value="GM發放" maxlength="40"></label>
          </div>
          <div class="row" style="margin-top:8px">
            <button class="sm" onclick="document.getElementById('m-gold').value=1000000">100萬</button>
            <button class="sm" onclick="document.getElementById('m-gold').value=10000000">1000萬</button>
            <button class="sm" onclick="document.getElementById('m-gold').value=100000000">1億</button>
            <button id="btn-send-mail" class="pri" style="margin-left:auto" type="button">發送郵件</button>
          </div>
        </div>
        <div class="card">
          <h3>角色收件箱 <button id="btn-inbox" class="sm" type="button">重新載入</button> <button id="btn-inbox-clear" class="sm err" type="button">刪除所有信件</button></h3>
          <div id="inbox-box" class="scroll-box" style="max-height:200px;padding:8px">選擇角色後點擊「重新載入」檢視郵件。</div>
        </div>
      </div>
    </section>

    <section id="pane-role" class="pane">
      <div class="notice">提醒：等級、金幣、點券、疲勞值線上即時生效，在線角色請先回城鎮再修改。</div>
      <div class="grid2">
        <div class="card">
          <h3>等級調整 (1–100)</h3>
          <div class="row">
            <input id="r-level" type="number" min="1" max="100" value="100" style="width:110px">
            <button id="btn-level" class="pri" type="button">設定等級</button>
          </div>
          <div class="row" style="margin-top:8px">
            <button class="sm" onclick="setLevelQuick(50)">Lv.50</button>
            <button class="sm" onclick="setLevelQuick(85)">Lv.85</button>
            <button class="sm" onclick="setLevelQuick(95)">Lv.95</button>
            <button class="sm" onclick="setLevelQuick(100)">Lv.100 滿級</button>
          </div>
        </div>
        <div class="card">
          <h3>金幣調整</h3>
          <div class="row">
            <input id="r-gold" type="number" value="100000000" min="0" style="flex:1">
            <button id="btn-gold-add" class="pri" type="button">增加</button>
            <button id="btn-gold-set" type="button">直接設為</button>
          </div>
          <div class="row" style="margin-top:8px">
            <button class="sm" onclick="doGold(10000000,false)">+1000萬</button>
            <button class="sm" onclick="doGold(100000000,false)">+1億</button>
            <button class="sm" onclick="doGold(900000000,true)">設為 9億</button>
          </div>
        </div>
        <div class="card">
          <h3>點券調整 (Cera)</h3>
          <div class="row">
            <input id="r-cera" type="number" value="1000000" min="0" style="flex:1">
            <button id="btn-cera-add" class="pri" type="button">增加</button>
            <button id="btn-cera-set" type="button">直接設為</button>
          </div>
          <div class="row" style="margin-top:8px">
            <button class="sm" onclick="doCera(100000,false)">+10萬</button>
            <button class="sm" onclick="doCera(1000000,false)">+100萬</button>
            <button class="sm" onclick="doCera(10000000,true)">設為 1000萬</button>
          </div>
        </div>
        <div class="card">
          <h3>疲勞值與新手教學</h3>
          <div class="row">
            <input id="r-ftg" type="number" value="156" min="0" max="9999" style="width:110px">
            <button id="btn-ftg" class="pri" type="button">設定疲勞</button>
            <button class="sm" onclick="doFtg(156)">回滿 156</button>
            <button class="sm" onclick="doFtg(999)">設為 999</button>
          </div>
          <div class="row" style="margin-top:12px;border-top:1px solid var(--line);padding-top:10px">
            <button id="btn-tut-one" class="ok" type="button">標記此角色跳過新手教學</button>
            <button id="btn-tut-all" type="button">全部角色跳過教學</button>
          </div>
        </div>
        <div class="card">
          <h3>決鬥數據調整</h3>
          <div class="row">
            <label class="field">決鬥等級<select id="r-duel-grade"></select></label>
            <label class="field">決鬥勝點<input id="r-duel-winpoint" type="number" min="0" max="999999999" value="5000" style="width:130px"></label>
            <label class="field">勝場<input id="r-duel-wins" type="number" min="0" max="999999999" value="100" style="width:110px"></label>
            <button id="btn-duel" class="pri" type="button">保存決鬥數據</button>
          </div>
          <div class="hint" style="margin-top:8px">在線城鎮角色即時刷新決鬥等級與勝點；修改會記入修改記錄，可撤銷。</div>
        </div>
      </div>
    </section>

    <section id="pane-quest" class="pane">
      <div class="grid2">
        <div class="card">
          <h3>任務管理 <button id="btn-q-load" class="sm" type="button">讀取任務狀態</button></h3>
          <div id="q-summary" class="hint" style="margin-bottom:10px">點擊「讀取任務狀態」檢視進行中與已完成任務。</div>
          <div id="q-list" class="scroll-box" style="max-height:420px;padding:8px;margin-bottom:10px">尚未讀取已接任務。</div>
          <div class="row" style="margin-bottom:10px">
            <select id="q-kind" style="width:140px"><option value="">可接任務：全部</option></select>
            <input id="q-find" placeholder="搜尋名稱或 ID" style="width:160px">
          </div>
          <div id="q-avail" class="scroll-box" style="max-height:320px;padding:8px;margin-bottom:10px">尚未讀取可接任務。</div>
          <div class="row">
            <button id="btn-q-level" class="pri" type="button">一鍵完成當前等級範圍主線任務</button>
          </div>
          <div class="row" style="margin-top:10px">
            <input id="q-id" type="number" placeholder="輸入任務 ID" style="width:140px">
            <button id="btn-q-comp" type="button">手動完成</button>
            <button id="btn-q-uncomp" class="warn" type="button">取消完成</button>
          </div>
        </div>
        <div class="card">
          <h3>副本次數檢視與重置 <button id="btn-cnt-load" class="sm" type="button">讀取副本次數</button>
          <button id="btn-cnt-reset-all" class="sm warn" type="button">全部重置</button></h3>
          <div class="hint" style="margin-bottom:6px">統整亡者峽谷、哈林、洞察/魔界/流放者/黑鴉、攻堅戰、希望等入場次數；在線城鎮角色即時生效不踢人。帳號共享次數（啟示之夜每週、聖域、成長副本）不在此列。</div>
          <div id="cnt-box" class="scroll-box" style="max-height:420px;padding:8px">選擇角色後點擊「讀取副本次數」。</div>
        </div>
      </div>
    </section>

    <section id="pane-gear" class="pane">
      <div class="card">
        <h3>裝備強化／增幅／鍛造 <span><button id="btn-gear-plus15" class="sm warn" type="button">一鍵 +15</button> <button id="btn-gear-load" class="sm pri" type="button">讀取角色裝備</button> <button id="btn-gear-quality-all" class="sm warn" type="button">全部裝備 100% 品級</button></span></h3>
        <div class="scroll-box">
          <table>
            <thead><tr><th>欄位</th><th>裝備名稱</th><th>物品 ID</th><th>品級</th><th>強化</th><th>增幅屬性</th><th>增幅</th><th>鍛造</th><th>調整操作</th></tr></thead>
            <tbody id="gear-tbody"><tr><td colspan="9" class="hint">點擊「讀取角色裝備」載入穿戴與背包可編輯裝備（在線城鎮或離線皆可）；強化與增幅互斥，選增幅屬性後填增幅值，選「無（強化）」填強化值；改造裝備不可增幅。「一鍵 +15」與「全部裝備 100% 品級」含鎖定裝備（穿戴+背包），在線城鎮即時生效。</td></tr></tbody>
          </table>
        </div>
      </div>
    </section>

    <section id="pane-guild" class="pane">
      <div class="card">
        <h3>公會現況 <button id="btn-g-load" class="sm" type="button">重新整理</button></h3>
        <div id="guild-list">載入中…</div>
      </div>
      <div class="grid2">
        <div class="card">
          <h3>滿級公會一鍵設定／改名／全員入會</h3>
          <div class="row">
            <label class="field">公會名稱（2~8中文字）<input id="g-name" type="text" placeholder="留空維持原名，預設 阿拉德公会"></label>
            <label class="field">公會公告<input id="g-notice" type="text" placeholder="留空維持原公告"></label>
          </div>
          <div class="row" style="margin-top:10px">
            <label><input id="g-joinall" type="checkbox" checked> 同時將所有角色加入此公會</label>
            <button id="btn-g-max" class="pri" style="margin-left:auto" type="button">更新為 Lv.50 滿級公會</button>
          </div>
        </div>
        <div class="card">
          <h3>角色入會／退會與新建公會</h3>
          <div class="row">
            <button id="btn-g-join" class="ok" type="button">聚焦角色加入公會</button>
            <button id="btn-g-leave" class="err" type="button">聚焦角色退出公會</button>
          </div>
          <div class="row" style="margin-top:10px;border-top:1px solid var(--line);padding-top:10px">
            <input id="g-new-name" type="text" placeholder="新建滿級公會名稱（以聚焦角色為會長）" style="flex:1">
            <button id="btn-g-create" type="button">新建滿級公會</button>
          </div>
        </div>
      </div>
    </section>

    <section id="pane-sys" class="pane">
      <div class="grid2">
        <div class="card">
          <h3>快速建立遊戲帳號</h3>
          <div class="row">
            <label class="field">帳號<input id="acc-u" type="text" placeholder="英文或數字"></label>
            <label class="field">密碼<input id="acc-p" type="password" placeholder="密碼"></label>
            <button id="btn-acc" class="pri" style="align-self:flex-end" type="button">建立帳號</button>
          </div>
        </div>
        <div class="card">
          <h3>修改紀錄與撤銷 <button id="btn-hist" class="sm" type="button">讀取紀錄</button></h3>
          <div id="hist-box" class="scroll-box" style="max-height:200px;padding:8px">點擊「讀取紀錄」檢視聚焦角色最近 GM 修改。</div>
        </div>
      </div>
      <div class="card">
        <h3>伺服器活動開關 <button id="btn-ev-load" class="sm" type="button">讀取活動清單</button></h3>
        <div id="ev-box" class="scroll-box" style="max-height:260px;padding:8px">點擊「讀取活動清單」檢視目前活動設定。</div>
      </div>
    </section>
    <section id="pane-broadcast" class="pane">
      <div class="card">
        <h3>拾取播報 <span><button id="btn-bc-load" class="sm" type="button">重新整理</button> <button id="btn-bc-test" class="sm pri" type="button">發送測試播報</button></span></h3>
        <div class="hint" style="margin-bottom:10px">玩家在副本中拾取到達品級的物品時，以世界喇叭向全服播報；可附帶可點擊的物品連結。保存後立即生效，不需要重啟服務端。</div>
        <div id="bc-msg" class="hint" style="margin-bottom:10px"></div>
        <h3>播報開關與品級</h3>
        <div class="row" style="gap:18px;flex-wrap:wrap">
          <label><input id="bc-enabled" type="checkbox" checked> 啟用拾取播報（總開關）</label>
          <label><input id="bc-link" type="checkbox" checked> 帶物品連結（喇叭內可點擊查看裝備）</label>
          <label><input id="bc-artifact" type="checkbox"> 神器（品級 3）</label>
          <label><input id="bc-epic" type="checkbox" checked> 史詩／勇者（品級 4-5）</label>
          <label><input id="bc-legend" type="checkbox" checked> 傳說（品級 6）</label>
          <label><input id="bc-mythic" type="checkbox" checked> 神話（品級 7）</label>
          <label><input id="bc-login" type="checkbox" checked> 上線喇叭播報（通知其他在線玩家）</label>
        </div>
        <div class="hint" style="margin:8px 0">默認只開啟史詩/勇者、傳說、神話；神器需自行勾選，低於神器的品級不會播報。金幣拾取不播報。</div>
        <h3>播報文案</h3>
        <label class="field">模板<textarea id="bc-template" rows="3" style="width:100%;box-sizing:border-box">恭喜玩家 {player} 在副本 [{dungeon}·{difficulty}] 中获得 [{item}]</textarea></label>
        <div class="hint" style="margin:8px 0">可用佔位符：{player} 角色名、{dungeon} 副本名、{difficulty} 難度、{item} 物品名。啟用物品連結時模板中需保留 [{item}]。</div>
        <label class="field">上線播報模板<textarea id="bc-login-template" rows="2" style="width:100%;box-sizing:border-box">玩家 {player}（Lv.{level}）上线了</textarea></label>
        <div class="hint" style="margin:8px 0">可用佔位符：{player} 角色名、{level} 等級。角色登入進城後以世界喇叭通知其他在線玩家。</div>
        <div class="row"><button id="btn-bc-save" class="pri" style="margin-left:auto" type="button">保存設定</button></div>
      </div>
      <div class="card">
        <h3>最近播報</h3>
        <div class="scroll-box">
          <table>
            <thead><tr><th>時間</th><th>角色</th><th>物品</th><th>品級</th><th>副本</th><th>形式</th><th>送達</th><th>文案</th></tr></thead>
            <tbody id="bc-recent"><tr><td colspan="8" class="hint">點擊「重新整理」讀取最近播報。</td></tr></tbody>
          </table>
        </div>
      </div>
    </section>
    <section id="pane-companion" class="pane">
      <div class="card">
        <h3>智能隊友 <span><button id="btn-cp-refresh" class="sm" type="button">重新整理在線角色</button></span></h3>
        <div class="hint" style="margin-bottom:10px">選擇目前在線的角色，設定智能隊友。只有角色在城鎮、且未加入真人隊伍時才能修改；修改後立即生效，不需重啟。遊戲內也可在城鎮聊天輸入「/ai」查看指令。</div>
        <div id="cp-msg" class="hint" style="margin-bottom:10px"></div>
        <div class="row" style="gap:10px;flex-wrap:wrap;align-items:center">
          <label>在線角色：</label>
          <select id="cp-online" style="min-width:320px"><option value="">（載入中）</option></select>
          <span id="cp-state" class="hint"></span>
        </div>
        <hr>
        <div class="row" style="gap:18px;flex-wrap:wrap;align-items:center">
          <label><input id="cp-enabled" type="checkbox"> 啟用智能隊友</label>
          <span id="cp-capacity" class="hint"></span>
        </div>
        <div class="row" style="gap:10px;flex-wrap:wrap;align-items:center;margin-top:8px">
          <label>第 1 位 <select id="cp-a" style="min-width:220px"></select></label>
          <label>第 2 位 <select id="cp-b" style="min-width:220px"></select></label>
          <label>第 3 位 <select id="cp-c" style="min-width:220px"></select></label>
        </div>
        <div class="row" style="gap:10px;margin-top:10px">
          <button id="btn-cp-apply" class="pri" type="button">套用並組隊</button>
          <button id="btn-cp-off" type="button">解散隊友</button>
        </div>
        <hr>
        <h3>隊友改名</h3>
        <div class="row" style="gap:10px;flex-wrap:wrap;align-items:center">
          <label>隊友 <select id="cp-rename-id" style="min-width:220px"></select></label>
          <input id="cp-rename-name" type="text" maxlength="12" placeholder="新名字（最多 12 字元）">
          <button id="btn-cp-rename" type="button">保存名字</button>
          <button id="btn-cp-reset" class="sm" type="button">恢復預設名字</button>
        </div>
      </div>
    </section>
  </main>
</div>

<div id="toast" class="toast"></div>
<div id="gear-modal" class="modal-mask">
  <div class="modal">
    <h4 id="gear-modal-title">一鍵 +15</h4>
    <div id="gear-modal-desc" class="hint"></div>
    <div id="gear-modal-opts" class="opts"></div>
  </div>
</div>

<script>
const $=id=>document.getElementById(id);
let chars=[], selId=0, evState=null;

function toast(msg, kind){
  kind = kind || 'ok';
  const t=$('toast'); t.textContent=msg; t.className='toast '+kind; t.style.display='block';
  clearTimeout(toast._tm); toast._tm=setTimeout(()=>t.style.display='none', 3800);
}
async function api(url, body){
  const opt = body===undefined ? {method:'GET'} : {method:'POST', headers:{'Content-Type':'application/json'}, body:JSON.stringify(body)};
  const r = await fetch(url, opt);
  const j = await r.json();
  if(!j.ok){
    throw new Error(j.error || '操作失敗');
  }
  if(j.data && j.data.fallbackNote) toast(j.data.fallbackNote,'err');
  return j;
}
const gm=(op, payload)=>api('/api/gm', {op, payload});
function needChar(){
  if(!selId) throw new Error('請先從左側點選一個角色');
  return selId;
}

document.querySelectorAll('.tab').forEach(b=>b.onclick=()=>{
  document.querySelectorAll('.tab').forEach(x=>x.classList.remove('active'));
  document.querySelectorAll('.pane').forEach(x=>x.classList.remove('active'));
  b.classList.add('active'); $(b.dataset.pane).classList.add('active');
  if(b.dataset.pane==='pane-guild') loadGuilds();
  if(b.dataset.pane==='pane-broadcast') loadBroadcast();
  if(b.dataset.pane==='pane-companion') loadCompanions();
});

async function refreshAll(){
  try{
    const [st, ch] = await Promise.all([api('/api/health'), api('/api/characters')]);
    const d = st.data || {};
    chars = Array.isArray(ch.data) ? ch.data : ((ch.data && ch.data.characters) ? ch.data.characters : []);
    const onCnt = chars.filter(c=>c.online).length;
    $('pill-online').textContent = '在線 ' + onCnt + ' / ' + chars.length + ' 人';
    $('pill-cat').textContent = d.catalogLoading ? 'PVF 索引載入中…' : (d.catalogSource || ('PVF ' + (d.catalogCount||0) + ' 筆'));
    $('pill-conn').textContent = d.gmChannel ? '熱更新通道正常（不停服）' : '熱更新通道不可用（寫入將停服回退）';
    if(!selId && chars.length) selId = chars[0].characterId;
    renderChars();
  }catch(e){
    $('pill-conn').textContent = '連線異常';
    toast(e.message, 'err');
  }
}

function esc(s){ return String(s??'').replace(/[&<>"']/g, m=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[m])); }
function fmt(n){ return Number(n||0).toLocaleString('zh-TW'); }

function renderChars(){
  const kw = ($('char-filter').value||'').trim().toLowerCase();
  const list = chars.filter(c=>!kw || (c.name||'').toLowerCase().includes(kw) || (c.accountId||'').toLowerCase().includes(kw) || String(c.characterId)===kw);
  const box = $('char-list');
  if(!list.length){ box.innerHTML='<div class="hint">尚無符合的角色</div>'; }
  else{
    box.innerHTML = list.map(c=>
      '<button type="button" class="char-item '+(c.characterId===selId?'active':'')+'" onclick="selectChar('+c.characterId+')">'+
      '<div class="char-row1"><span><span class="dot '+(c.online?'on':'')+'"></span> '+esc(c.name)+'</span><span>Lv.'+c.level+'</span></div>'+
      '<div class="char-row2"><span>ID:'+c.characterId+'</span><span>帳號:'+esc(c.accountId)+'</span>'+(c.guildName?'<span>公會:'+esc(c.guildName)+'(Lv.'+c.guildLevel+')</span>':'')+'</div>'+
      '</button>'
    ).join('');
  }
  const cur = chars.find(c=>c.characterId===selId);
  $('btn-char-delete').disabled = !cur;
  if(cur){
    $('f-name').textContent = cur.name + ' · Lv.' + cur.level;
    $('f-acc').textContent = '帳號 ' + cur.accountId + ' (ID:' + cur.characterId + ')';
    $('f-dot').className = 'dot ' + (cur.online?'on':'');
    $('f-meta').innerHTML =
      '<div>金幣：<b>'+fmt(cur.gold)+'</b></div>'+
      '<div>點券：<b>'+fmt(cur.cera)+'</b></div>'+
      '<div>疲勞：<b>'+(cur.fatigue??0)+'/'+(cur.fatigueLimit??156)+'</b></div>'+
      '<div>決鬥：<b>'+(DUEL_GRADES[cur.duelGrade??0]||('等級'+(cur.duelGrade??0)))+' · 勝點'+fmt(cur.duelWinPoint)+' · '+fmt(cur.duelWins)+'勝</b></div>'+
      '<div>教學：<b>'+(cur.tutorialFinished?'已跳過':'未完成')+'</b></div>'+
      '<div style="grid-column:1/-1">公會：<b>'+(cur.guildName?(esc(cur.guildName)+' (Lv.'+cur.guildLevel+')'):'未加入')+'</b></div>';
    $('r-duel-grade').value = String(cur.duelGrade??0);
    $('r-duel-winpoint').value = cur.duelWinPoint??0;
    $('r-duel-wins').value = cur.duelWins??0;
  }else{
    $('f-name').textContent='請點擊下方角色'; $('f-acc').textContent='未選擇';
    $('f-dot').className='dot'; $('f-meta').innerHTML='';
  }
}
window.selectChar = id => { selId = id; renderChars(); };

$('char-filter').oninput = renderChars;
$('btn-refresh').onclick = refreshAll;

async function doSearch(){
  const q = $('q-text').value.trim();
  const kind = $('q-kind').value;
  $('search-stat').textContent = '搜尋中…';
  try{
    const r = await api('/api/items/search?q='+encodeURIComponent(q)+'&kind='+encodeURIComponent(kind)+'&limit=80');
    $('search-stat').textContent = r.loading ? 'PVF 索引仍在背景載入，請稍後再試' : ('找到 '+fmt(r.total)+' 筆（顯示前 '+r.items.length+' 筆 · 來源 '+r.source+'）');
    const tb = $('search-tbody');
    if(!r.items.length){ tb.innerHTML='<tr><td colspan="4" class="hint">查無符合項目</td></tr>'; return; }
    tb.innerHTML = r.items.map(it=>{
      const cls = it.kind==='装备'?'eq':it.kind==='道具'?'it':it.kind==='宠物'?'pet':'sk';
      const safeName = esc(it.name).replace(/'/g, '');
      return '<tr>'+
        '<td><code>'+it.id+'</code></td>'+
        '<td><b>'+esc(it.name)+'</b></td>'+
        '<td><span class="badge '+cls+'">'+esc(it.kind)+'</span></td>'+
        '<td><button class="sm" onclick="pickItem('+it.id+')">填入</button> <button class="sm pri" onclick="quickMail('+it.id+',\''+safeName+'\')">直發×1</button></td>'+
        '</tr>';
    }).join('');
  }catch(e){ toast(e.message,'err'); }
}
window.pickItem = id => { $('m-item').value = id; toast('已填入物品 ID: ' + id, 'info'); };
window.quickMail = async (id, name) => {
  try{
    const cid = needChar();
    await gm('mail', {characterId:cid, itemId:id, count:1, gold:0, subject:'GM發放'});
    toast('已寄出 ' + name + ' (ID:' + id + ') ×1 至角色郵箱');
  }catch(e){ toast(e.message,'err'); }
};
$('btn-search').onclick = doSearch;
$('q-text').onkeydown = e => { if(e.key==='Enter') doSearch(); };
document.querySelectorAll('[data-q]').forEach(b=>b.onclick=()=>{ $('q-text').value=b.dataset.q; doSearch(); });

$('btn-send-mail').onclick = async () => {
  try{
    const cid = needChar();
    const itemId = Number($('m-item').value);
    const count = Number($('m-count').value||1);
    const gold = Number($('m-gold').value||0);
    const subject = $('m-subject').value.trim() || 'GM發放';
    if(!itemId) throw new Error('請輸入或選取物品 ID');
    await gm('mail', {characterId:cid, itemId, count, gold, subject});
    toast('郵件已寄出：物品 ' + itemId + ' ×' + count + (gold ? (' + 金幣 ' + fmt(gold)) : ''));
  }catch(e){ toast(e.message,'err'); }
};

$('btn-inbox-clear').onclick = async () => {
  try{
    const cid = needChar();
    if(!confirm('確定刪除此角色的所有信件？此操作無法復原。')) return;
    const r = await api('/api/inbox-clear', {characterId:cid});
    toast('已刪除 ' + ((r.data && r.data.removed) || 0) + ' 封信件');
    $('btn-inbox').click();
  }catch(e){ toast(e.message,'err'); }
};

$('btn-inbox').onclick = async () => {
  try{
    const cid = needChar();
    const r = await gm('inbox', {characterId:cid});
    const d = (r.data && r.data.inbox) ? r.data.inbox : (r.data || {});
    const mails = d.mails || [];
    $('inbox-box').innerHTML = '<div class="hint">共 '+(d.total||mails.length)+' 封 · 未讀 '+(d.unread||0)+' 封</div>' +
      (mails.length ? mails.slice(0,30).map(m=>'<div style="padding:5px 0;border-bottom:1px solid var(--line)"><b>'+esc(m.title||m.subject||'系統郵件')+'</b> · 來自 '+esc(m.sender||'系統')+(m.gold?' · 金幣 '+fmt(m.gold):'')+'</div>').join('') : '<div class="hint">收件箱為空</div>');
  }catch(e){ toast(e.message,'err'); }
};

window.setLevelQuick = async lv => {
  $('r-level').value = lv;
  try{ const cid=needChar(); await gm('level',{characterId:cid, level:lv}); toast('等級已設為 Lv.'+lv); refreshAll(); }catch(e){ toast(e.message,'err'); }
};
$('btn-level').onclick = () => setLevelQuick(Number($('r-level').value));

window.doGold = async (amt, isSet) => {
  try{ const cid=needChar(); await gm('gold',{characterId:cid, amount:amt, set:isSet}); toast(isSet?('金幣已設為 '+fmt(amt)):('金幣已增加 '+fmt(amt))); refreshAll(); }catch(e){ toast(e.message,'err'); }
};
$('btn-gold-add').onclick = () => doGold(Number($('r-gold').value), false);
$('btn-gold-set').onclick = () => doGold(Number($('r-gold').value), true);

window.doCera = async (amt, isSet) => {
  try{ const cid=needChar(); await gm('cera',{characterId:cid, amount:amt, set:isSet}); toast(isSet?('點券已設為 '+fmt(amt)):('點券已增加 '+fmt(amt))); refreshAll(); }catch(e){ toast(e.message,'err'); }
};
$('btn-cera-add').onclick = () => doCera(Number($('r-cera').value), false);
$('btn-cera-set').onclick = () => doCera(Number($('r-cera').value), true);

window.doFtg = async amt => {
  $('r-ftg').value = amt;
  try{ const cid=needChar(); await gm('fatigue',{characterId:cid, fatigue:amt, amount:amt, set:true}); toast('疲勞值已設為 '+amt); refreshAll(); }catch(e){ toast(e.message,'err'); }
};
$('btn-ftg').onclick = () => doFtg(Number($('r-ftg').value));

const DUEL_GRADES = ['10級','9級','8級','7級','6級','5級','4級','3級','2級','1級',
  '1段','2段','3段','4段','5段','6段','7段','8段','9段','10段',
  '至尊1','至尊2','至尊3','至尊4','至尊5','至尊6','至尊7','至尊8','至尊9','至尊10',
  '達人','名人','小霸王','霸王','鬥神'];
$('r-duel-grade').innerHTML = DUEL_GRADES.map((n,i)=>'<option value="'+i+'">'+n+'</option>').join('');
$('r-duel-grade').value = '20';
$('btn-duel').onclick = async () => {
  try{
    const cid=needChar();
    const duelGrade=Number($('r-duel-grade').value);
    const duelWinPoint=Number($('r-duel-winpoint').value);
    const duelWins=Number($('r-duel-wins').value);
    if(!Number.isInteger(duelWinPoint)||duelWinPoint<0||duelWinPoint>999999999) throw new Error('決鬥勝點須為 0 至 999999999 的整數');
    if(!Number.isInteger(duelWins)||duelWins<0||duelWins>999999999) throw new Error('勝場須為 0 至 999999999 的整數');
    await gm('duel',{characterId:cid, duelGrade, duelWinPoint, duelWins});
    toast('決鬥數據已保存：'+DUEL_GRADES[duelGrade]+' · 勝點'+fmt(duelWinPoint)+' · '+fmt(duelWins)+'勝');
    refreshAll();
  }catch(e){ toast(e.message,'err'); }
};

$('btn-tut-one').onclick = async () => {
  try{ const cid=needChar(); await api('/api/tutorial/finish',{characterId:cid}); toast('已標記此角色完成新手教學'); refreshAll(); }catch(e){ toast(e.message,'err'); }
};
$('btn-tut-all').onclick = async () => {
  try{ const r=await api('/api/tutorial/finish',{characterId:0}); toast('已檢查 '+r.data.checkedCount+' 名角色，補標記 '+r.data.updatedCount+' 名'); refreshAll(); }catch(e){ toast(e.message,'err'); }
};

async function loadQuests(){
  const cid=needChar();
  const r=await gm('quests',{characterId:cid});
  const d=r.data||{};
  const list=d.active||[];
  $('q-summary').innerHTML = '進行中任務：<b>'+list.length+'</b> 個 · 已完成任務：<b>'+(d.completedCount||0)+'</b> 個';
  availQuests=d.available||null;
  const kinds=[...new Set((availQuests||[]).map(q=>q.grade).filter(Boolean))].sort(), now=$('q-kind').value;
  $('q-kind').innerHTML='<option value="">可接任務：全部</option>'+kinds.map(k=>'<option>'+esc(k)+'</option>').join('');
  $('q-kind').value=kinds.includes(now)?now:'';
  drawAvail();
  $('q-list').innerHTML = list.length ? list.map(questRow).join('') : '<div class="hint">目前沒有已接任務</div>';
}
let availQuests=null;
function drawAvail(){
  if(!availQuests){ $('q-avail').innerHTML='<div class="hint">遊戲伺服器連線時才能列出可接任務。</div>'; return; }
  const kind=$('q-kind').value, word=$('q-find').value.trim();
  const hit=availQuests.filter(q=>(!kind||q.grade===kind)&&(!word||(q.name||'').includes(word)||String(q.questId).includes(word)));
  $('q-avail').innerHTML='<div class="hint">可接未接 '+hit.length+' 個'+(hit.length>200?'，只顯示前 200 個':'')+'</div>'+hit.slice(0,200).map(questRow).join('');
}
$('q-kind').onchange=drawAvail;
$('q-find').oninput=drawAvail;
function questRow(q){
    const meta=[q.grade, q.minLevel?('Lv.'+q.minLevel+(q.maxLevel&&q.maxLevel<10000?('-'+q.maxLevel):'+')):'', q.progress].filter(Boolean).join(' · ');
    return '<div class="row" style="justify-content:space-between;padding:5px 0;border-bottom:1px solid var(--line)">'+
      '<span>'+esc(q.name||'(無名稱)')+' <code>ID '+q.questId+'</code>'+(meta?'<br><span class="hint">'+esc(meta)+'</span>':'')+'</span>'+
      '<span><button class="sm pri" onclick="completeQuest('+q.questId+')">完成</button> '+
      '<button class="sm" onclick="fillQuest('+q.questId+')">填入ID</button></span></div>';
}
window.fillQuest = id => { $('q-id').value=id; };
window.completeQuest = async id => {
  try{ const cid=needChar(); await gm('quest-complete',{characterId:cid, questId:id}); toast('任務 '+id+' 已標記完成'); loadQuests(); }catch(e){ toast(e.message,'err'); }
};
$('btn-q-load').onclick = async () => { try{ await loadQuests(); }catch(e){ toast(e.message,'err'); } };
$('btn-q-level').onclick = async () => {
  try{
    const cid=needChar();
    const prev=await gm('quest-preview',{characterId:cid, awaken:false, faction:0});
    const token = prev.data && prev.data.token;
    if(!token) throw new Error('目前沒有可批次完成的等級範圍任務');
    await gm('quest-level',{characterId:cid, token, awaken:false, faction:0});
    toast('已完成等級範圍內主線任務，任務欄即時刷新'); loadQuests();
  }catch(e){ toast(e.message,'err'); }
};
$('btn-q-comp').onclick = async () => {
  try{ const cid=needChar(); const qid=Number($('q-id').value); await gm('quest-complete',{characterId:cid, questId:qid}); toast('任務 '+qid+' 已標記完成'); loadQuests(); }catch(e){ toast(e.message,'err'); }
};
$('btn-q-uncomp').onclick = async () => {
  try{ const cid=needChar(); const qid=Number($('q-id').value); await gm('quest-uncomplete',{characterId:cid, questId:qid}); toast('任務 '+qid+' 已取消完成'); loadQuests(); }catch(e){ toast(e.message,'err'); }
};
$('btn-cnt-load').onclick = async () => {
  try{
    const cid=needChar();
    const r=await gm('gm-counts',{characterId:cid});
    const list = (r.data && (r.data.items || r.data.counts)) || [];
    if(!list.length){ $('cnt-box').innerHTML='<div class="hint">目前無副本次數紀錄</div>'; return; }
    const groups=[...new Set(list.map(x=>x.group||'其他'))];
    $('cnt-box').innerHTML = groups.map(g=>
      '<div class="row" style="justify-content:space-between;padding:6px 0 2px"><b>'+esc(g)+'</b>'+
      '<button class="sm" onclick="resetCntGroup(\''+esc(g)+'\')">重置本組</button></div>'+
      list.filter(x=>(x.group||'其他')===g).map(x=>'<div class="row" style="justify-content:space-between;padding:5px 0;border-bottom:1px solid var(--line)"><span>'+esc(x.label||x.key)+' ('+(x.used??x.value??0)+'/'+(x.limit??'-')+')</span><button class="sm" onclick="resetCnt(\''+esc(x.key)+'\')">歸零</button></div>').join('')
    ).join('');
  }catch(e){ toast(e.message,'err'); }
};
window.resetCnt = async key => {
  try{ const cid=needChar(); await gm('gm-count-set',{characterId:cid, key, value:0}); toast('副本次數已重置'); $('btn-cnt-load').click(); }catch(e){ toast(e.message,'err'); }
};
window.resetCntGroup = async group => {
  try{ const cid=needChar(); const r=await gm('gm-count-reset',{characterId:cid, group}); toast((r.data&&r.data.message)||'本組次數已重置'); $('btn-cnt-load').click(); }catch(e){ toast(e.message,'err'); }
};
$('btn-cnt-reset-all').onclick = async () => {
  try{ const cid=needChar(); const r=await gm('gm-count-reset',{characterId:cid}); toast((r.data&&r.data.message)||'全部入場次數已重置'); $('btn-cnt-load').click(); }catch(e){ toast(e.message,'err'); }
};

const GEAR_ATTRS=['無（強化）','力量','智力','體力','精神'];
$('btn-gear-load').onclick = async () => {
  try{
    const cid=needChar();
    const r=await gm('gm-gear',{characterId:cid});
    const items=(r.data && r.data.items)||[];
    $('gear-tbody').innerHTML = items.length ? items.map(g=>{
      const attr=(g.attribute>=1&&g.attribute<=4)?g.attribute:0;
      const noAmp=g.remodel===true||g.canAmplify===false;
      const maxLv=g.remodel?49:31;
      const opts=GEAR_ATTRS.map((n,i)=>'<option value="'+i+'"'+(i===attr?' selected':'')+((i>0&&noAmp)?' disabled':'')+'>'+n+'</option>').join('');
      return '<tr>'+
      '<td>'+esc(g.location||g.slot)+'</td>'+
      '<td>'+esc(g.name||'（名稱未載入）')+(g.remodel?' <span class="badge">改造</span>':'')+'</td>'+
      '<td><code>'+g.itemId+'</code></td>'+
      '<td>'+(g.qualityPercent==null?'預設':g.qualityPercent+'%')+'</td>'+
      '<td><input id="glv-'+g.slot+'" type="number" value="'+(attr===0?(g.level||0):0)+'" min="0" max="'+maxLv+'" style="width:70px"'+(attr>0?' disabled':'')+'></td>'+
      '<td><select id="gattr-'+g.slot+'" onchange="gearAttrChanged('+g.slot+')">'+opts+'</select></td>'+
      '<td><input id="gamp-'+g.slot+'" type="number" value="'+(attr>0?(g.level||0):0)+'" min="0" max="31" style="width:70px"'+(attr===0?' disabled':'')+'></td>'+
      '<td><input id="gfg-'+g.slot+'" type="number" value="'+(g.forge||0)+'" min="0" max="8" style="width:65px"></td>'+
      '<td><button class="sm pri" onclick="saveGear('+g.slot+')">套用</button></td>'+
      '</tr>';
    }).join('') : '<tr><td colspan="9" class="hint">此角色目前無可編輯裝備</td></tr>';
  }catch(e){ toast(e.message,'err'); }
};
// 強化與增幅互斥：切換屬性時把目前等級帶到另一欄，只啟用對應欄位。
window.gearAttrChanged = slot => {
  const attr=Number($('gattr-'+slot).value||0);
  const lv=$('glv-'+slot), amp=$('gamp-'+slot);
  if(attr>0){ if(!amp.disabled) return; amp.value=lv.value; amp.disabled=false; lv.disabled=true; }
  else { if(!lv.disabled) return; lv.value=amp.value; lv.disabled=false; amp.disabled=true; }
};
$('btn-gear-quality-all').onclick = async () => {
  try{
    const cid=needChar();
    if(!confirm('將此角色全部裝備（穿戴+背包，含鎖定）品級設為 100%？')) return;
    const r=await gm('gm-gear-quality-all',{characterId:cid});
    toast((r.data&&r.data.message)||'全部裝備品級已設為 100%');
    $('btn-gear-load').click();
  }catch(e){ toast(e.message,'err'); }
};
window.saveGear = async slot => {
  try{
    const cid=needChar();
    const attribute=Number($('gattr-'+slot).value||0);
    const level=Number((attribute>0?$('gamp-'+slot):$('glv-'+slot)).value||0);
    const forge=Number($('gfg-'+slot).value||0);
    const r=await gm('gm-gear-set',{characterId:cid, slot, level, forge, attribute});
    toast((r.data&&r.data.message)||'裝備已更新');
  }catch(e){ toast(e.message,'err'); }
};
// 一鍵 +15：先彈框選強化/增幅，選增幅再彈框選屬性，確認後套用全部裝備。
function gearModal(title, desc, options){
  return new Promise(resolve=>{
    $('gear-modal-title').textContent=title;
    $('gear-modal-desc').textContent=desc;
    const box=$('gear-modal-opts');
    box.innerHTML='';
    const done=v=>{ $('gear-modal').classList.remove('open'); resolve(v); };
    options.forEach(o=>{
      const b=document.createElement('button');
      b.type='button'; b.textContent=o.label; if(o.cls) b.className=o.cls;
      b.onclick=()=>done(o.value);
      box.appendChild(b);
    });
    $('gear-modal').onclick=e=>{ if(e.target.id==='gear-modal') done(null); };
    $('gear-modal').classList.add('open');
  });
}
// 刪除角色：兩次確認。目標在第一次按下時就固定，中途改選角色不會刪錯。
$('btn-char-delete').onclick = async () => {
  const btn=$('btn-char-delete');
  try{
    const cur=chars.find(c=>c.characterId===needChar());
    if(!cur) throw new Error('請先從左側點選一個角色');
    const who=cur.name+'（ID '+cur.characterId+'・Lv.'+cur.level+'・帳號 '+cur.accountId+'）';
    if(!await gearModal('刪除角色？',who+'。角色身上的裝備、背包、個人倉庫、郵件與公會資格會一併刪除；帳號點券與帳號倉庫保留。帳號需先登出。',[
      {label:'取消',value:null},
      {label:'繼續',value:'next',cls:'err'},
    ])) return;
    if(!await gearModal('再次確認：永久刪除 '+cur.name,who+'。刪除後工作台無法還原，角色名稱與 ID 會釋出給新角色使用。',[
      {label:'取消',value:null},
      {label:'永久刪除',value:'delete',cls:'err'},
    ])) return;
    btn.disabled=true;
    const r=await api('/api/character-delete',{characterId:cur.characterId, name:cur.name});
    if(selId===cur.characterId) selId=0;
    await refreshAll();
    toast((r.data&&r.data.message)||('已刪除 '+cur.name));
  }catch(e){ toast(e.message,'err'); }
  finally{ btn.disabled=!chars.some(c=>c.characterId===selId); }
};
// 一鍵清檔：兩次確認。保留滿級公會；新角色福利由創角流程給予，不受影響。
$('btn-wipe').onclick = async () => {
  const btn=$('btn-wipe');
  try{
    const online=chars.filter(c=>c.online).length;
    if(!await gearModal('一鍵清檔？','將清除全部帳號與 '+chars.length+' 個角色，包含裝備、倉庫、點券、郵件、拍賣與活動進度。保留：滿級公會、新角色自動入會、新角色 100 萬點券與滿格倉庫、活動開關與伺服器設定。',[
      {label:'取消',value:null},
      {label:'繼續',value:'next',cls:'err'},
    ])) return;
    if(!await gearModal('再次確認：清除全部玩家資料','伺服器會重新啟動'+(online?'，目前在線的 '+online+' 人會斷線':'')+'。之後所有玩家都要重新註冊帳號。清檔前會自動備份，只保留最近一次。',[
      {label:'取消',value:null},
      {label:'確定清檔',value:'wipe',cls:'err'},
    ])) return;
    btn.disabled=true; btn.textContent='清檔中…';
    const r=await api('/api/wipe',{confirm:'WIPE'});
    selId=0;
    await refreshAll();
    toast(r.data.message);
  }catch(e){ toast(e.message,'err'); }
  finally{ btn.disabled=false; btn.textContent='一鍵清檔'; }
};
$('btn-gear-plus15').onclick = async () => {
  try{
    const cid=needChar();
    const mode=await gearModal('一鍵 +15','將此角色全部裝備（穿戴+背包，含鎖定）套用 +15，請選擇類型。已達 +15 者不降級，不可增幅者跳過。',[
      {label:'強化 +15',value:'reinforce',cls:'pri'},
      {label:'增幅 +15',value:'amplify',cls:'warn'},
      {label:'取消',value:null},
    ]);
    if(!mode) return;
    let attribute=0;
    if(mode==='amplify'){
      attribute=await gearModal('選擇增幅屬性','全部裝備將轉為所選異次元屬性增幅 +15（原強化/其他增幅屬性會被取代）。',[
        {label:'力量',value:1,cls:'pri'},
        {label:'智力',value:2,cls:'pri'},
        {label:'體力',value:3,cls:'pri'},
        {label:'精神',value:4,cls:'pri'},
        {label:'取消',value:null},
      ]);
      if(!attribute) return;
    }
    const label=mode==='amplify'?('增幅'+GEAR_ATTRS[attribute]+' +15'):'強化 +15';
    if(!confirm('確定將全部裝備（穿戴+背包，含鎖定）一鍵設為'+label+'？')) return;
    const r=await gm('gm-gear-plus15',{characterId:cid, mode, attribute});
    toast((r.data&&r.data.message)||('一鍵'+label+'完成'));
    $('btn-gear-load').click();
  }catch(e){ toast(e.message,'err'); }
};

async function loadGuilds(){
  try{
    const r=await api('/api/guild/status');
    const gs=(r.data && r.data.guilds)||[];
    $('guild-list').innerHTML = gs.length ? gs.map(g=>
      '<div style="border:1px solid var(--line);border-radius:8px;padding:12px;margin-bottom:8px;background:#f8fafc">'+
      '<div class="row" style="justify-content:space-between"><div><b>'+esc(g.name)+'</b> <span class="badge eq">'+esc(g.tierName)+' Lv.'+Math.max(1,Math.min(10,g.level-(g.tier-1)*10))+'（累計 '+g.level+'/50）</span></div><span class="hint">ID:'+g.id+' · 會長：'+esc(g.leaderName)+'</span></div>'+
      '<div class="hint" style="margin-top:4px">經驗：'+fmt(g.xp)+' / '+fmt(g.maxXp)+' · 公會資金：'+fmt(g.funds)+' / '+fmt(g.maxFunds)+' · 晶體：'+fmt(g.crystals)+' / '+fmt(g.maxCrystals)+'</div>'+
      '<div class="hint">公告：'+esc(g.notice||'（無）')+'</div>'+
      '<div class="hint" style="margin-top:4px">成員 ('+g.memberCount+')，等級離線可調：</div>'+
      (g.members||[]).map(m=>'<div class="row" style="justify-content:space-between;padding:3px 0"><span>'+esc(m.name)+' Lv.'+m.level+(m.isLeader?' [會長]':'')+'</span>'+(m.isLeader?'<span class="hint">會長固定</span>':'<span><select id="g-grade-'+m.characterId+'"><option value="2"'+(m.grade===2?' selected':'')+'>副會長</option><option value="3"'+(m.grade===3?' selected':'')+'>資深會員</option><option value="4"'+((!m.grade||m.grade===4)?' selected':'')+'>普通會員</option></select> <button class="sm" type="button" onclick="setGuildGrade('+m.characterId+')">調整等級</button></span>')+'</div>').join('')+
      '</div>'
    ).join('') : '<div class="hint">尚未建立公會，點擊下方按鈕可一鍵建立征服之翼 Lv.10（累計 50/50）滿級公會。</div>';
  }catch(e){ toast(e.message,'err'); }
}
$('btn-g-load').onclick = loadGuilds;
async function setGuildGrade(cid){
  try{ const grade=parseInt($('g-grade-'+cid).value,10);
    const r=await api('/api/guild/grade',{characterId:cid,grade});
    toast(r.data.name+' 等級已調整'); loadGuilds();
  }catch(e){ toast(e.message,'err'); }
}
$('btn-g-max').onclick = async () => {
  try{
    const body = { joinAll: $('g-joinall').checked };
    if($('g-name').value.trim()) body.name = $('g-name').value.trim();
    if($('g-notice').value.trim()) body.notice = $('g-notice').value.trim();
    const r = await api('/api/guild/max', body);
    toast('公會「'+r.data.name+'」已更新為累計 Lv.'+r.data.level+'/50 滿級（遊戲顯示征服之翼 Lv.10）（新加入 '+r.data.joined+' 人）');
    loadGuilds(); refreshAll();
  }catch(e){ toast(e.message,'err'); }
};
$('btn-g-join').onclick = async () => {
  try{ const cid=needChar(); const r=await api('/api/guild/join',{characterId:cid}); toast('已加入公會：'+r.data.guildName); loadGuilds(); refreshAll(); }catch(e){ toast(e.message,'err'); }
};
$('btn-g-leave').onclick = async () => {
  try{ const cid=needChar(); await api('/api/guild/leave',{characterId:cid}); toast('已退出公會'); loadGuilds(); refreshAll(); }catch(e){ toast(e.message,'err'); }
};
$('btn-g-create').onclick = async () => {
  try{
    const cid=needChar();
    const name=$('g-new-name').value.trim();
    if(!name) throw new Error('請輸入新公會名稱');
    const r=await api('/api/guild/create',{name, leaderCharId:cid});
    toast('已建立滿級公會「'+r.data.name+'」累計 Lv.'+r.data.level+'/50（遊戲顯示征服之翼 Lv.10）');
    loadGuilds(); refreshAll();
  }catch(e){ toast(e.message,'err'); }
};

$('btn-acc').onclick = async () => {
  try{
    const account=$('acc-u').value.trim(), password=$('acc-p').value;
    await api('/api/create-account',{account, password});
    toast('帳號已建立：'+account); $('acc-u').value=''; $('acc-p').value='';
  }catch(e){ toast(e.message,'err'); }
};
$('btn-hist').onclick = async () => {
  try{
    const cid=needChar();
    const r=await gm('gm-history',{characterId:cid});
    const list=(r.data && r.data.items)||[];
    $('hist-box').innerHTML = list.length ? list.map(h=>'<div class="row" style="justify-content:space-between;padding:4px 0;border-bottom:1px solid var(--line)"><span>'+esc(h.time)+' · '+esc(h.label)+'</span><button class="sm warn" onclick="undoSnap(\''+esc(h.id)+'\')">撤銷</button></div>').join('') : '<div class="hint">尚無修改紀錄</div>';
  }catch(e){ toast(e.message,'err'); }
};
window.undoSnap = async id => {
  try{ const cid=needChar(); await gm('gm-undo',{characterId:cid, snapshot:id}); toast('已撤銷該筆修改'); $('btn-hist').click(); refreshAll(); }catch(e){ toast(e.message,'err'); }
};
$('btn-ev-load').onclick = async () => {
  try{
    const r=await gm('events-status',{});
    evState = r.data;
    const evs = (evState && evState.events) || [];
    $('ev-box').innerHTML = '<div class="row" style="margin-bottom:8px"><label><input id="ev-master" type="checkbox" '+(evState.masterEnabled?'checked':'')+'> 總活動開關</label><button class="sm pri" onclick="saveEvents()">儲存活動設定</button></div>' +
      evs.map(e=>'<div class="row" style="padding:4px 0;border-bottom:1px solid var(--line)"><label><input type="checkbox" class="ev-chk" data-id="'+e.id+'" data-name="'+esc(e.name)+'" '+(e.enabled?'checked':'')+'> ['+e.id+'] '+esc(e.name)+'</label></div>').join('');
  }catch(e){ toast(e.message,'err'); }
};
window.saveEvents = async () => {
  try{
    if(!evState) return;
    const changes = Array.from(document.querySelectorAll('.ev-chk')).map(x=>({id:Number(x.dataset.id), name:x.dataset.name, enabled:x.checked}));
    const r = await gm('events-update', {revision:evState.revision, masterEnabled:$('ev-master').checked, changes});
    evState = r.data;
    toast('活動設定已儲存');
  }catch(e){ toast(e.message,'err'); }
};


async function loadBroadcast(){
  try{
    const r=await gm('pickup-broadcast-status',{});
    const d=r.data||{};
    $('bc-enabled').checked=!!d.enabled;
    $('bc-link').checked=!!d.link;
    $('bc-artifact').checked=!!d.artifact;
    $('bc-epic').checked=!!d.epicBrave;
    $('bc-legend').checked=!!d.legend;
    $('bc-mythic').checked=!!d.mythic;
    if(d.template) $('bc-template').value=d.template;
    $('bc-login').checked=d.loginEnabled!==false;
    if(d.loginTemplate) $('bc-login-template').value=d.loginTemplate;
    const list=d.recent||[];
    $('bc-recent').innerHTML=list.length?list.map(e=>'<tr><td>'+esc(e.time)+'</td><td>'+esc(e.player)+'</td><td>'+esc(e.item)+'</td><td>'+(e.rarity>=0?e.rarity:'—')+'</td><td>'+esc(e.dungeon)+'·'+esc(e.difficulty)+'</td><td>'+esc(e.form)+'</td><td>送達 '+e.delivered+' 人</td><td>'+esc(e.text)+'</td></tr>').join(''):'<tr><td colspan="8" class="hint">尚無播報紀錄（重啟服務端後清空）。</td></tr>';
  }catch(e){ toast(e.message,'err'); }
}
$('btn-bc-load').onclick=loadBroadcast;
$('btn-bc-save').onclick=async()=>{
  try{
    await gm('pickup-broadcast-update',{enabled:$('bc-enabled').checked,link:$('bc-link').checked,artifact:$('bc-artifact').checked,epicBrave:$('bc-epic').checked,legend:$('bc-legend').checked,mythic:$('bc-mythic').checked,template:$('bc-template').value,loginEnabled:$('bc-login').checked,loginTemplate:$('bc-login-template').value});
    $('bc-msg').textContent='設定已保存，立即生效。';
    toast('拾取播報設定已保存');
    loadBroadcast();
  }catch(e){ toast(e.message,'err'); }
};
$('btn-bc-test').onclick=async()=>{
  try{
    const r=await gm('pickup-broadcast-test',{});
    $('bc-msg').textContent='已向 '+((r.data&&r.data.delivered)||0)+' 名在線角色發送測試播報。';
    toast('測試播報已發送');
    loadBroadcast();
  }catch(e){ toast(e.message,'err'); }
};


// ---- GB-80 智能队友 ----
let cpState=null;
function cpMsg(text, bad){ const m=$('cp-msg'); m.textContent=text||''; m.style.color=bad?'#c0392b':''; }
function cpOption(r){ return '<option value="'+r.id+'">'+r.id+'. '+esc(r.name)+'（'+esc(r.profession)+'，Lv.'+r.level+'）</option>'; }
function cpFillSlots(){
  if(!cpState) return;
  const cap=cpState.capacity||0;
  const roster=cpState.roster||[];
  const ids=['cp-a','cp-b','cp-c'];
  const chosen=ids.map(id=>parseInt($(id).value||'0',10)||0);
  ids.forEach((id,idx)=>{
    const sel=$(id);
    const cur=chosen[idx];
    let html='<option value="0">（空）</option>';
    roster.forEach(r=>{
      const dup=chosen.some((c,j)=>j!==idx && c===r.id);
      html+='<option value="'+r.id+'"'+(dup?' disabled':'')+'>'+r.id+'. '+esc(r.name)+'（'+esc(r.profession)+'，Lv.'+r.level+'）</option>';
    });
    sel.innerHTML=html;
    sel.value=String(cur);
    sel.disabled = idx>=cap || !$('cp-enabled').checked;
  });
}
function cpRender(d){
  cpState=d;
  const cap=d.capacity||0;
  $('cp-capacity').textContent='等級 '+d.level+'，最多可帶 '+cap+' 位；目前'+(d.enabled?'已開啟':'已關閉')+(d.formed?'，已組隊':'，未組隊');
  $('cp-enabled').checked=!!d.enabled;
  const ids=['cp-a','cp-b','cp-c'];
  ids.forEach(id=>{ $(id).innerHTML='<option value="0">（空）</option>'; $(id).value='0'; });
  const slots=[d.a||0,d.b||0,d.c||0];
  ids.forEach(id=>{
    $(id).innerHTML='<option value="0">（空）</option>'+(d.roster||[]).map(cpOption).join('');
  });
  ids.forEach((id,i)=>{ $(id).value=String(slots[i]); });
  cpFillSlots();
  const rid=$('cp-rename-id');
  const prev=rid.value;
  rid.innerHTML=(d.roster||[]).map(cpOption).join('');
  if(prev) rid.value=prev;
  let st='角色 '+d.name+'（Lv.'+d.level+'）目前在'+d.phaseText+'；'+(d.editable?'可以編輯':'目前不可編輯');
  if(!d.editable) st += d.phase==='Town' ? '（可能已加入真人隊伍或位於特殊頻道）' : '（請先回到城鎮）';
  $('cp-state').textContent=st;
}
async function cpLoadState(){
  const cid=parseInt($('cp-online').value||'0',10)||0;
  if(!cid){ cpState=null; $('cp-state').textContent=''; return; }
  try{
    const r=await api('/api/companions/state',{cid});
    cpRender(r.data);
    cpMsg('');
  }catch(e){ cpState=null; cpMsg(e.message,true); }
}
async function loadCompanions(){
  try{
    const keep=$('cp-online').value;
    const r=await api('/api/companions/online');
    const list=(r.data&&r.data.online)||[];
    const sel=$('cp-online');
    if(!list.length){
      sel.innerHTML='<option value="">（目前沒有角色在線）</option>';
      cpState=null; $('cp-state').textContent='';
      cpMsg('目前沒有角色在線。請先登入遊戲並進入城鎮。');
      return;
    }
    sel.innerHTML=list.map(o=>'<option value="'+o.cid+'">'+esc(o.name)+'（Lv.'+o.level+'，'+esc(o.phaseText)+'，'+(o.editable?'可編輯':'不可編輯')+'）</option>').join('');
    if(keep && list.some(o=>String(o.cid)===keep)) sel.value=keep;
    await cpLoadState();
  }catch(e){ cpMsg(e.message,true); }
}
function cpSlots(){
  const raw=['cp-a','cp-b','cp-c'].map(id=>parseInt($(id).value||'0',10)||0);
  const out=[];
  raw.forEach(v=>{ if(v>0) out.push(v); });
  return out;
}
async function cpSave(enabled){
  const cid=parseInt($('cp-online').value||'0',10)||0;
  if(!cid){ cpMsg('請先選擇在線角色',true); return; }
  const s=cpSlots();
  if(new Set(s).size!==s.length){ cpMsg('不能重複選擇同一位隊友',true); return; }
  if(enabled && cpState && s.length>cpState.capacity){ cpMsg('此角色目前等級最多可帶 '+cpState.capacity+' 位隊友',true); return; }
  try{
    const r=await api('/api/companions/save',{cid, enabled:enabled?1:0, a:s[0]||0, b:s[1]||0, c:s[2]||0});
    cpRender(r.data);
    cpMsg((r.data&&r.data.message)||'已保存');
    toast((r.data&&r.data.message)||'已保存');
  }catch(e){ cpMsg(e.message,true); toast(e.message,'err'); }
}
async function cpRename(reset){
  const cid=parseInt($('cp-online').value||'0',10)||0;
  if(!cid){ cpMsg('請先選擇在線角色',true); return; }
  const id=parseInt($('cp-rename-id').value||'0',10)||0;
  const name=($('cp-rename-name').value||'').trim();
  if(!reset && !name){ cpMsg('請輸入新名字',true); return; }
  try{
    const r=await api('/api/companions/rename',{cid, id, name, reset:!!reset});
    cpRender(r.data);
    cpMsg((r.data&&r.data.message)||'已保存名字');
  }catch(e){ cpMsg(e.message,true); }
}
$('btn-cp-refresh').onclick=loadCompanions;
$('cp-online').onchange=cpLoadState;
$('cp-enabled').onchange=cpFillSlots;
['cp-a','cp-b','cp-c'].forEach(id=>{ $(id).onchange=cpFillSlots; });
$('btn-cp-apply').onclick=()=>{ $('cp-enabled').checked=true; cpSave(true); };
$('btn-cp-off').onclick=()=>cpSave(false);
$('btn-cp-rename').onclick=()=>cpRename(false);
$('btn-cp-reset').onclick=()=>cpRename(true);

refreshAll();
setTimeout(refreshAll, 2500);
</script>
</body>
</html>
""";
    }
}
