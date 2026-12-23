# GM 工作台（1.1 local-file 部署）

獨立 Web 服務，直接編輯遊戲服的存檔文件。與服務端同棧（.NET 10），
只用 BCL（HttpListener + System.Text.Json），零 NuGet 依賴，離線可構建。
默認監聽 `18081`。

## 為什麼是改文件，不是熱更新

1.1 服務端自帶 GM 通道（`GmApplication`：金幣/點券/等級/疲勞/郵件/任務/
裝備/活動等），但入口 `GmPipeHost` 是 Windows 命名管道，Linux 上直接跳過
（`gm pipe skipped: named pipes are Windows-only`）。不改 FreshRoot 代碼的
前提下，Linux 部署沒有熱更新通道，只能改存檔文件。

服務端啟動時把 `state/store.json`、`state/auction.json` 載入記憶體，
每次存檔整文件重寫。**運行中改文件不會被它看到，且會被它下一次存檔覆蓋。**

正確流程：**停遊戲服 → 工作台修改 → 啟遊戲服**。
工作台用 `state/server.lock`（服務端全程以 FileShare.None 持有）偵測運行
狀態：運行中時頁面紅字警告，寫入必須額外勾選確認（寫後立即重啟、且在
任何遊戲內存檔發生前），否則拒絕。

## 功能

- 帳號/角色列表：等級、職業（job/grow_type）、金幣、點券、疲勞、公會、背包種類數，可搜尋。
- 修改金幣（增加/設定）、點券（帳號錢包 `AccountCera` + 全帳號角色鏡像同步）、
  等級（level+exp+名冊 Level；不補成長技能/副職業階級）、疲勞（設定剩餘）。
- 發放物品：寫郵箱 `auction.json` 的 Mails（寄件人 GM、30 天過期），
  進遊戲開郵箱領取，入包分類/堆疊由服務端處理；可附帶金幣。
  只發 +0 物品——背包/郵件模型沒有強化/增幅實例字段。
  不提供直塞背包：背包分類區間依賴 PVF 派生物品集合，工作台無法複現，
  放錯格子物品會不可見。
- 公會列表（唯讀）：名稱、會長、成員數、階級、經驗、資金、晶體、公告。
- 角色郵箱查看（唯讀，最近 200 封）。

未做：物品名稱搜尋/PVF 目錄、批量發放、任務/裝備/活動編輯、公會修改、
在線狀態（改文件模式下無從得知；以 server.lock 判斷服務是否運行）。

## 存檔寫入安全

- 全程 JsonNode 樹編輯，未知字段原樣保留（不反序列化成類型模型）。
- 進程內鎖 + 跨進程文件鎖（`state/gm-workbench.lock`），每次寫入重新讀文件。
- 寫前備份原文件到 `state/gm-backups/<文件>.<時間戳>.bak`，每文件保留 30 份。
- 序列化後先回解析校驗，再寫同目錄臨時文件、flush 到磁盤、原子 rename 覆蓋。
- 每次寫入追加審計日誌 `state/gm-workbench-audit.log`（時間/IP/動作/前後值，
  不含密碼）。

回滾：停遊戲服，把對應 `.bak` 拷回 `state/store.json`（或 `auction.json`），再啟服。

## 鑑權

- 密碼：環境變量 `GM_WORKBENCH_PASSWORD`，或同目錄 `config.json` 的
  `Password`（見 `config.example.json`；真 config 已 gitignore，不要入庫）。
- 未設密碼拒絕啟動；`GM_WORKBENCH_ALLOW_NO_PASSWORD=1` 時強制只綁
  127.0.0.1 且無鑑權（僅本機調試）。
- 登入後 session cookie（HttpOnly、SameSite=Strict、12 小時），
  密碼固定時間比較，登入失敗限速（5 次鎖 1 分鐘），寫入表單帶 CSRF token。
- 明文 HTTP：公網暴露時請置於 HTTPS 反向代理之後（參考 110cn 的
  GM-PUBLIC 形態：Nginx TLS + Basic Auth 反代回環端口），或只走 SSH 隧道。
  反代 HTTPS 時在 config 設 `CookieSecure: true`。

## 配置

環境變量優先於 config.json：

| 項 | 環境變量 | config 字段 | 默認 |
|---|---|---|---|
| 密碼 | `GM_WORKBENCH_PASSWORD` | `Password` | 無（拒絕啟動） |
| 端口 | `GM_WORKBENCH_PORT` | `Port` | 18081 |
| 綁定 | `GM_WORKBENCH_BIND` | `Bind` | `+`（全部接口） |
| 遊戲目錄 | `GM_WORKBENCH_GAME_ROOT` | `GameRoot` | `/opt/dnf100-cloud/game-11`（存在時） |
| config 路徑 | `GM_WORKBENCH_CONFIG` | — | 二進制同目錄或 cwd 的 `config.json` |

也可用 `--root <遊戲目錄>` 參數。遊戲目錄下須有 `state/store.json`。

## 構建與部署

```bash
cd GMWorkbench
dotnet publish -c Release -o /opt/dnf100-cloud/gm-workbench
# 密碼文件（不入庫）：/etc/dnf100-gm-workbench.env，內容 GM_WORKBENCH_PASSWORD=<長隨機密碼>，chmod 600
# 安裝 systemd unit（改 User/路徑後）：
cp dnf100-gm-workbench.service /etc/systemd/system/
systemctl daemon-reload && systemctl enable --now dnf100-gm-workbench
curl -s http://127.0.0.1:18081/healthz   # ok
```

注意倉庫根 `global.json` 鎖 SDK 10.0.100（rollForward latestFeature），
構建機需 .NET 10 SDK。運行用戶須能讀寫遊戲 `state/` 目錄。

手動啟動：`./start-gm-workbench.sh`（二進制與腳本同目錄時）。

## 自測

```bash
python3 tests/selftest.py
```

用構造的假 store.json/auction.json 驗證工作台依賴的字段路徑
（金幣/點券鏡像/等級經驗/公會/郵件 NextId/未知字段保留）。
C# 本身需在有 dotnet 的機器上構建驗證。
