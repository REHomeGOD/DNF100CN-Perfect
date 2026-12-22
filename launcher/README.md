# DNF100 登入器

輕量 Windows WinForms 登入器（.NET）。可自行填寫伺服器 IP、頻道 Port、驗證 Port，登入後直接啟動 `DNF.exe`，不需要 `DnfBridge.exe`，也不需要原版「100CN启动器」。

預設伺服器 IP 為 `127.0.0.1`。

## 檔案

| 檔案 | 說明 |
| --- | --- |
| `DNF100-Launcher.csproj` | 專案檔（`net10.0-windows`、WinForms） |
| `MainForm.cs` | 登入器介面、註冊／登入、啟動 `DNF.exe` |
| `app.manifest` | 應用程式資訊清單 |
| `使用說明.txt` | 給玩家的放置與操作說明 |

## 從源碼編譯

需求：Windows x64、.NET 10 SDK。

```powershell
dotnet publish .\launcher\DNF100-Launcher.csproj -c Release -r win-x64 --self-contained true -o .\launcher-out
```

產出的 `DNF100-Launcher.exe` 放到 `DNF.exe` 旁邊即可。自行發佈成獨立執行檔後，玩家端不必另外安裝 .NET。

## 使用

1. 將登入器放到 `DNF.exe` 旁邊。
2. 確認伺服器 IP（預設 `127.0.0.1`）、頻道 Port（預設 `7001`）、驗證 Port（預設 `5052`）。
3. 新帳號先按「註冊帳號」，再按「登入並啟動遊戲」。
4. 登入器會記住 IP、Port、帳號與遊戲路徑（同資料夾的 `launcher-settings.json`），**不會儲存密碼**。

更完整的玩家說明見 [`使用說明.txt`](使用說明.txt)。

遠端登入需要服務端已套用 `gm-workbench/apply-patches.py`（驗證埠與遊戲埠改為對外監聽，並允許 MAC 綁定）。遊戲客戶端 `DNF.exe` 不包含在本倉庫內，請自行放在本機遊戲目錄。
