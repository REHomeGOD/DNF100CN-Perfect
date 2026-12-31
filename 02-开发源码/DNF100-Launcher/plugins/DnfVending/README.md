# DnfVending 售貨機插件

DNF.exe 把「點哪一隻售貨機 NPC、開哪一個獎池」寫死在程式裡，只認 NPC 80、81／88、112。
本插件在記憶體裡換掉那一小段（RVA `0x372CA2E`，139 位元組），多認兩隻：

- NPC 9051 → 4 號獎池 `etc/pcroom_pet.vm`（寵物蛋）
- NPC 9052 → 5 號獎池 `etc/pcroom_petbead.vm`（寵物附魔寶珠）

點擊處理另有一份寫死的「點了直接開」NPC 名單，本插件同時把這兩隻加進去（RVA `0x371E99A`，5 位元組）。

原本三台的對應不變。DNF.exe 版本或內容不符時完全不動。需要搭配含這兩隻 NPC 的 PVF 與伺服器。
沒有本插件時點這兩台，伺服器會拒絕並保留硬幣。

日誌：`DnfDebug\dnfvending-<PID>.log`，成功時為 `installed vending=1 click=1`。
