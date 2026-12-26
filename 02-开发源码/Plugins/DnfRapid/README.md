# DnfRapid 按鍵連發插件

抽自 dof100service console-v4.2 分支 DnfDebug 內輔的連發引擎（v24），只保留連發與其設定窗口，
不含秒殺/無CD/拾取等其他內輔功能。`RapidInputHelper.cpp` 為原檔未改。

## 用法

1. 客戶端目錄 `DnfDebug\` 放 `DnfRapid.dll`、`RapidInputHelper.exe`、`dnfrapid.ini`
   （與 DnfIme.dll 同目錄，登入器自動載入該目錄 DLL 的機制相同）。
2. 遊戲內左上角有「連發」按鈕（可拖動），點它或按 End 開設定窗口：
   點鍵位切換（黃色啟用、灰色不可用）、點總開關、間隔 [-]/[+] 調整，
   「保存」寫回 ini 立即生效，「全部關閉」清空選擇，「取消」/X 放棄。
   也可編輯 `dnfrapid.ini`：`Enabled` 總開關、`Keys` 連發鍵虛擬鍵碼逗號分隔
   （X=88、C=67、Z=90、A=65、S=83、D=68、F=70、G=71、H=72）、
   `IntervalMs` 連發間隔（預設 40）、`HoldMs` 按下保持（預設 20）。改完重進遊戲生效。
3. 按住已啟用鍵即連發，松開即停；第一次物理按下先正常生效。

## 原理/邊界

- 物理鍵由 `RapidInputHelper.exe`（獨立小進程，Raw Input）經共享記憶體傳入，
  不能刪或改名；插件啟動自動拉起，遊戲退出助手自動結束。
- 合成鍵回顯過濾，不自己觸發自己。
- 暫停：遊戲非前台、輸入法組字中。設定窗口打開時暫停連發；原版文本框掃描暫停未移植，
  聊天/商店開著時按住連發鍵仍會連發，注意別誤觸。窗口不搶遊戲焦點，失焦自動隱藏。
- 日誌 `DnfDebug\dnfrapid-<PID>.log`。
- 編譯：VS2022 跑 `BUILD.bat`，或 clang mingw 交叉編譯。
