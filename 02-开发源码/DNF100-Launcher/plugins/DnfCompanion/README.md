# DnfCompanion

連線伺服器用的智能隊友（假人）控制插件，對應客戶端 `DNF.exe` 38.9.12.0。

伺服器在遠端時，客戶端沒有本機管道可確認隊友名單，隊伍欄會顯示紅色電腦圖示，
假人進副本也不會跟隨。本插件直接從隊伍資料認出伺服器派出的假人，並把它們登記為本機隊友。
載入時會先核對遊戲版本與函式內容，不符就不啟用。

## 使用

1. 關閉遊戲，把 `DnfCompanion.dll` 放進客戶端的 `DnfDebug` 資料夾。
2. 用 DNF100 登入器啟動，會自動載入。
3. 在城鎮聊天輸入 `ai on` 召喚隊友。

不要同時使用 `100Plugins\us100_shortcuts.dll`，新版登入器會自動停用它。
日誌是 `DnfDebug\dnfcompanion-<PID>.log`。

## 編譯（mingw-w64）

```bash
x86_64-w64-mingw32-g++ -shared -O2 -static -Wl,--image-base,0x202600000 -o DnfCompanion.dll DnfCompanion.cpp DnfCompanion.def
```

登入器的 `build.sh` 會自動執行這個指令，並把 DLL 放進成品的 `DnfDebug` 資料夾。
