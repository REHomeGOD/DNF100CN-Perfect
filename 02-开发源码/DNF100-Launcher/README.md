# DNF100-Launcher（雲端啟動器）

伺服器 /opt/dnf100-launcher-src 的啟動器源碼（MainForm.cs / ImePlugin.cs /
DNF100-Launcher.csproj / app.manifest）。
默認伺服器 IP 已改為 127.0.0.1 佔位，編譯前請改為自己的伺服器地址，
或在登入器介面直接填寫（會存入 launcher-settings.json）。
bin/obj/out 構建產物未入倉庫。

## 啟動方式（不依賴 DnfBridge）

- 認證流程不變：先向驗證 Port（預設 5052）註冊／登入，登入時送出本機
  所有網卡 MAC，伺服器以 MAC／IP 對應遊戲回報綁定帳號。
- 登入成功後直接啟動所選的 DNF.exe（工作目錄為遊戲目錄），啟動票據
  沿用成品客戶端格式 `99?<伺服器IP>?<頻道Port>?0?<token>?01?1?...`
  （明文 codec 方案），並帶配套環境變量；客戶端啟用多開開關
  （100Plugins\MultiInstance\MultiInstance.ini）時一併帶 DNF_MULTI_CLIENT。
- DNF.exe 位置自動偵測：登入器同目錄、鄰近的「客户端」／DNF100 目錄、
  各磁碟根目錄 DNF100\DNF.exe（如 F:\DNF100\DNF.exe）；找不到時按
  「瀏覽…」手動選。舊版設定的 DnfBridge 路徑會用來推導 DNF.exe 位置。
- 輸入法插件 DnfIme 自動加掛：優先用客戶端目錄 DnfDebug\DnfIme.dll，
  不存在時用登入器旁 DnfDebug\DnfIme.dll 並複製到客戶端目錄；
  以 WH_GETMESSAGE 鉤子載入，失敗不影響遊戲。DLL 源碼在
  ../Plugins/DnfIme，需在 Windows 上用 BUILD.bat 編譯。

## 編譯（win-x64 自包含單檔）

```
dotnet publish DNF100-Launcher.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```
