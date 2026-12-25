# DNF100-Launcher（雲端啟動器）

介面：遊戲位置（自動偵測同資料夾 DNF.exe，可瀏覽選擇）、帳號、密碼、
記住帳號、註冊帳號、啟動遊戲。伺服器 IP／Port 不顯示在介面，
源碼不寫明文 IP，編譯時以編碼值注入（見下）。
登入器以管理員權限執行（app.manifest requireAdministrator），
遊戲繼承同一權限。
bin/obj/out 構建產物未入倉庫。

## 啟動方式（自動搜尋橋接組件，介面不需選擇）

- 認證流程：先向驗證 Port（固定 5052）註冊／登入，登入時送出本機
  所有網卡 MAC，伺服器以 MAC／IP 對應遊戲回報綁定帳號。
- 登入成功後自動在遊戲目錄／登入器目錄附近搜尋橋接組件
  （單机通信\DnfBridge.exe），寫其 Config\launcher.json 頻道地址後
  由橋接組件啟動遊戲（成品客戶端需要其 TCLS／協議修補；2026-12-26
  實測直啟 DNF.exe 認證成功但 bootstrap 靜默退出、無窗口）。
  找不到橋接組件才直啟 DNF.exe 作後備（票據格式
  `99?<伺服器地址>?<頻道Port>?0?<token>?01?1?...`＋配套環境變量），
  並監控 bootstrap 退出碼明確報錯；多開開關
  （100Plugins\MultiInstance\MultiInstance.ini）啟用時帶 DNF_MULTI_CLIENT。
- DNF.exe 位置自動偵測：登入器同目錄、鄰近的「客户端」／DNF100 目錄、
  各磁碟根目錄 DNF100\DNF.exe；找不到時按「瀏覽…」手動選。
  舊版設定的 DnfBridge 路徑會用來推導 DNF.exe 位置。
  設定存 launcher-settings.json（遊戲位置、記住的帳號），不存伺服器地址。
- 輸入法插件 DnfIme 自動加掛：監控遊戲本體（bootstrap 子進程）
  主窗口出現後，以 WH_GETMESSAGE 鉤子載入；優先用客戶端目錄
  DnfDebug\DnfIme.dll，不存在時用登入器旁 DnfDebug\DnfIme.dll
  並複製到客戶端目錄，失敗不影響遊戲。DLL 源碼在 ../Plugins/DnfIme，
  需在 Windows 上用 BUILD.bat 編譯。

## 編譯（win-x64 自包含單檔，注入伺服器地址）

地址編碼：UTF-8 位元組與金鑰 `44 4E 46 31 30 30 21 7E` 逐位 XOR 後
Base64（僅避免明文外露的混淆，不是加密）。把編碼值以 MSBuild 屬性
注入，不要把明文 IP 寫進倉庫：

```
dotnet publish DNF100-Launcher.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:ServerHostEncoded=<編碼值>
```

未注入時登入器使用本機佔位地址，僅供開發測試。
