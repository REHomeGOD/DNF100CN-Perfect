# DnfVending 售貨機插件

DNF.exe 把「點哪一隻售貨機 NPC、開哪一個獎池」寫死在程式裡，只認 NPC 80、81／88、112。
本插件在記憶體裡換掉那一小段（RVA `0x372CA2E`，139 位元組），多認三隻：

- NPC 9051 → 4 號獎池 `etc/pcroom_pet.vm`（寵物蛋）
- NPC 9052 → 5 號獎池 `etc/pcroom_petbead.vm`（寵物附魔寶珠）
- NPC 9053 → 6 號獎池 `etc/pcroom_gift.vm`（下架的整套裝扮禮包）

點擊處理另有一份寫死的「點了直接開」NPC 名單，本插件同時把這三隻加進去（RVA `0x371E99A`，5 位元組）。

6 號獎池在客戶端裡寫死成舊活動機台（換標題、換投幣提示、不開背包），本插件把視窗裡 10 個比對值改掉，讓它和 4、5 號一樣。

6 號機的獎品清單只列目前職業能用的禮包：名單在 `GiftJobs.inc`，與伺服器同一份資料產生，改獎池時兩邊要一起更新。

原本三台的對應不變。DNF.exe 版本或內容不符時完全不動。需要搭配含這三隻 NPC 的 PVF 與伺服器。
沒有本插件時點這三台，伺服器會拒絕並保留硬幣。

日誌：`DnfDebug\dnfvending-<PID>.log`，成功時為 `installed vending=1 click=1 slot6=1 jobs=1`。

## 商城閃退修正

- 商城點「內含自選盒」的禮包會開預覽視窗，視窗只有 10 格；自選項目超過 10 個時客戶端會寫到格子外面而閃退。
  插件讓它放滿 10 格就停，只影響預覽，購買與開盒照舊。日誌會多一行 `shop preview limit=1`。
- 有 94 件下裝引用了 `Skill/AbilityDatas.dat` 裡沒有的技能加成編號，客戶端讀到就閃退（商城、背包、看到別人穿都會）。
  插件讓它查不到就略過，下裝外觀與屬性照舊。日誌會多一行 `avatar missing case=1`。
- 客戶端自行判定資料越界而結束時，`client.log` 不會有錯誤位址；插件把呼叫位置記在 `DnfDebug\dnfvending-<PID>.log`
  （`client invalid parameter`／`client exception` 開頭）。回報閃退時請一併附上。
