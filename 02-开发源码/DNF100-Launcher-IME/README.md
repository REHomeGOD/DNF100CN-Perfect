# DNF100-Launcher-IME（修復輸入法版登入器）

這是另開的修復輸入法版本，與既有登入器源碼
`../DNF100-Launcher/`（原始版，介面顯示 IP／Port、選 DnfBridge
路徑啟動）並存，互不覆蓋。等 Grok 手上有原始源碼後，
由他決定如何合併／處理本版。

## 與既有版的差異

- 介面照現用版：遊戲位置（自動偵測同資料夾 DNF.exe，可瀏覽）、
  帳號、密碼、記住帳號、註冊帳號、啟動遊戲。
  **不顯示伺服器 IP／Port**，源碼不寫明文 IP。
- 不經 DnfBridge：認證（送出本機所有網卡 MAC，伺服器以 MAC／IP
  綁定帳號）後直接啟動 DNF.exe，票據用成品客戶端令牌方案
  （先前用錯令牌 bootstrap 會立即退出、退出碼 126、無窗口），
  工作目錄＝遊戲目錄，帶配套環境變量；多開開關讀
  `100Plugins\MultiInstance\MultiInstance.ini`。
- app.manifest 強制管理員權限（requireAdministrator），
  遊戲繼承同一權限。
- 自動加掛輸入法插件 DnfIme（`ImePlugin.cs`）：監控 bootstrap
  子進程主窗口出現後，以 WH_GETMESSAGE 鉤子載入
  `DnfDebug\DnfIme.dll`（客戶端目錄優先，不存在時用登入器旁
  的並複製過去），失敗不影響遊戲。狀態欄即時顯示等待秒數，
  60 秒未見窗口或進程全消失會明確報錯（含退出碼）。
- 設定存 launcher-settings.json（遊戲位置、記住的帳號），
  不存密碼、不存伺服器地址。舊版設定的 DnfBridge 路徑
  僅用來推導 DNF.exe 位置。

## 輸入法插件

插件源碼在 `../Plugins/DnfIme/`（移植自 dof100service PR32），
需在 Windows 上用其 BUILD.bat 編譯出 DnfIme.dll，
放到客戶端目錄 `DnfDebug\`（或登入器旁 `DnfDebug\`）。

## 編譯（win-x64 自包含單檔，注入伺服器地址）

地址編碼：UTF-8 位元組與金鑰 `44 4E 46 31 30 30 21 7E` 逐位 XOR 後
Base64（僅避免明文外露的混淆，不是加密）。把編碼值以 MSBuild 屬性
注入，不要把明文 IP 寫進倉庫：

```
dotnet publish DNF100-Launcher.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:ServerHostEncoded=<編碼值>
```

未注入時登入器使用本機佔位地址，僅供開發測試。
bin/obj/out 構建產物未入倉庫。
