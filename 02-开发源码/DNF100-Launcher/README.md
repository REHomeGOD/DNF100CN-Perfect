# DNF100-Launcher（明文版登入器源碼）

DNF100 登入器（插件版）的公開源碼。伺服器 IP 與 Port 以**明文**寫在
`MainForm.cs` 的 `Endpoint` 類別，直接修改即可：

```csharp
internal const string DefaultServerIp = "127.0.0.1"; // 改成自己的伺服器 IP 或網域
internal const int DefaultChannelPort = 7001;        // 遊戲頻道 Port
internal const int DefaultAuthPort = 5052;           // 登入／註冊驗證 HTTP Port
```

公開版本的 `DefaultServerIp` 預設為 `127.0.0.1` 佔位，編譯前請改成自己的伺服器地址。

## 功能

- 介面：遊戲位置（自動帶入同資料夾的 `DNF.exe`，可瀏覽）、帳號、密碼、記住帳號、註冊帳號、啟動遊戲。
- 不經 DnfBridge：先向伺服器 `http://<IP>:<DefaultAuthPort>/auth/register`、`/auth/login` 驗證帳號密碼
  （登入時送出本機所有網卡 MAC），成功後直接啟動 `DNF.exe`，並帶入頻道位址與配套環境變數。
- 遊戲啟動後自動載入插件（`PluginLoader.cs`）：
  - `plugins/DnfIme/`：輸入法修復（繁體中文輸入、候選字殘留清理等）。
  - `plugins/DnfRapid/`：按鍵連發（設定檔 `dnfrapid.ini`）。
  - `plugins/DnfNoWeb/`：擋官網頁面（12 點廣告視窗、小醬油與幸運勇士的網頁）。
  - `plugins/DnfVending/`：讓客戶端認得寵物蛋、寵物寶珠兩台黑鑽售貨機。
  - `plugins/DnfAntonRaid/`：安徒恩攻堅可單人開始，並換上專用圖。
  - `plugins/DnfCompanion/`：智能隊友（`ai on`）控制。
- 設定存於登入器旁的 `launcher-settings.json`（遊戲位置、記住的帳號），不存密碼。

## 編譯（Windows）

雙擊倉庫根目錄的 `一鍵編譯明文登入器.cmd`，輸入伺服器 IP 即可，不必改 `MainForm.cs`。

## 編譯（Linux + .NET SDK + clang + mingw-w64 + zip）

```bash
bash build.sh
```

會依序重編插件、`dotnet publish`（win-x64 自包含單檔），產生
`out/DNF100-Launcher/` 與 `out/DNF100-Launcher.zip`。

`build.sh` 預設不上傳。若要編譯後用 scp 複製 zip，請自行設定環境變數
`LAUNCHER_UPLOAD_DEST`（可選 `LAUNCHER_UPLOAD_KEY`）。

在 Windows 上編譯插件請參考 `plugins/DnfIme/README.md`、`plugins/DnfRapid/README.md`；
插件 DLL 需先產生在本目錄（`DnfIme.dll`、`DnfRapid.dll`、`DnfNoWeb.dll`、`DnfVending.dll`、`DnfAntonRaid.dll`、`RapidInputHelper.exe`），
因為登入器會把它們內嵌進去。`DnfCompanion.dll` 不內嵌，由 `build.sh` 放進成品的 `DnfDebug`。

使用方式見 `使用說明.txt`、`插件說明.txt`。
