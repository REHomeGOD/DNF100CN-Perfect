# GM 工作台

此目錄提供 DNF 100 級服務端的 HTTP GM 營運工作台源碼，以及把它整合進 `FreshRoot` 的補丁與 Linux 建置腳本。

本模組**不會**改動倉庫裡原本的 `02-开发源码/精灵的诗歌/src/FreshRoot`。補丁只會套用在建置用的複本上。

## 檔案

| 檔案 | 說明 |
| --- | --- |
| `GmHttpHost.cs` | 內建 HTTP GM 工作台（繁體中文介面、6 個分頁、100 級 PVF 物品目錄搜尋） |
| `apply-patches.py` | 把工作台接入 `FreshRoot`，並加上自動跳過新手教學、Lv.50 滿級公會自動入會、區網／遠端 MAC 綁定登入 |
| `build-server.sh` | Linux 建置／發佈腳本：對乾淨源碼複本套用補丁後編譯 `FreshRoot` |

## 工作台功能

服務啟動後，GM HTTP 預設只監聽本機迴環位址，埠號取自 `config.json` 的 `gmPort`（預設 `18081`）。

- 介面：`http://127.0.0.1:18081/` 或 `/gm100`
- 健康檢查：`GET /api/health`

六個分頁：

1. 發送郵件與物品搜尋（支援繁體／簡體名稱或物品 ID）
2. 角色屬性與貨幣（等級、金幣、點券、疲勞、新手教學）
3. 任務與副本次數
4. 裝備強化打造
5. 滿級公會管理
6. 活動、帳號與系統

物品目錄會讀取 `state/CN100.Items.gz`，或倉庫內的 `构建支持/内嵌资源/CN100.Items.gz`。

## 手動套用補丁

在乾淨的 `FreshRoot` 複本上執行（請勿直接改倉庫原檔）：

```bash
FR_DIR="/path/to/FreshRoot-copy"
cp -f gm-workbench/GmHttpHost.cs "$FR_DIR/GmHttpHost.cs"
python3 gm-workbench/apply-patches.py "$FR_DIR"
```

`apply-patches.py` 會：

- 讓 `Program.cs` 接受 `--game-ip`、改為監聽 `IPAddress.Any`，並啟動 `GmHttpHost`
- 讓驗證埠 `5052` 監聽 `IPAddress.Any`
- 新角色預設跳過新手教學；啟動時補齊既有角色並自動加入滿級公會
- 允許區網／遠端玩家以帳號、密碼與 MAC 登入後綁定連線
- 寫入 `CharStore.Enhancements.cs`（教學、公會與 GM 輔助方法）

## Linux 建置腳本

`build-server.sh` 預設路徑如下，部署前請依實際環境修改：

- 源碼：`/opt/dnf100-src`（需能看到 `02-开发源码` 與 `构建支持`）
- 補丁：`/opt/dnf100-cloud/patches`（放入 `GmHttpHost.cs` 與 `apply-patches.py`）
- 輸出：`/opt/dnf100-cloud/game`

```bash
# 先把本目錄兩個補丁檔放到 PATCH_DIR
sudo mkdir -p /opt/dnf100-cloud/patches
sudo cp gm-workbench/GmHttpHost.cs gm-workbench/apply-patches.py /opt/dnf100-cloud/patches/
sudo bash gm-workbench/build-server.sh
```

腳本需要 Linux、Python 3、.NET 10 SDK，以及 `rsync`。發佈時會保留目標目錄既有的 `config.json`、`channel_info.etc`、`state/` 與 `log/`。

GM 介面本身只綁本機。若要從區網開啟，請另外用反向代理限制來源，不要把 GM 埠直接暴露到公網。
