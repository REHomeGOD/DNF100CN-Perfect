# poemtry-of-elves ↔ S9A4FullStackProject 服务端 opcode 与处理逻辑对比梳理

> 对比基准：`poemtry-of-elves/src/FreshRoot`（下称 **A**，精灵的诗歌，V34.1.6.0 客户端）与
> `S9A4FullStackProject/Server/DNFServer`（下称 **B**，S9A4 分层迁移版）。
> 两个项目均为 `net10.0` / `LangVersion 14.0` / `AssemblyName=FreshRoot` / `RootNamespace=FreshRoot` / `Npgsql 9.0.3`，
> 均为 SDK 风格默认 `.cs` glob 编译，同属一个客户端前端，仅后端目录结构与分支演进不同。
> B 基线编译已验证：`dotnet build Server/DNFServer/DNFServer.csproj -c Release` → 0 警告 0 错误。

## 1. 总量对比

| 维度 | A（FreshRoot） | B（DNFServer） | 说明 |
| --- | ---: | ---: | --- |
| `.cs` 文件总数 | 351（顶层 343） | 748 | B 多出 Activities03 / Systems 扩展等 553 个独有文件 |
| 同名 `.cs` 文件 | 195 | 195 | 31 完全一致、43 轻微差异(≥0.85)、121 显著差异(<0.85) |
| A 独有 `.cs` | 156 | — | 含 40+ 个 `GameServer.*` 处理器、CharStore 扩展、PVF/目录、资源 |
| 主分发 `DispatchCoreAsync` case | 287 | 285 | 共同 198；**A 独有 89**；B 独有 87 |
| 全局 `case <数字>`（含子命令） | 335 | 368 | A 独有 87；B 独有 120 |
| 嵌入式资源（json/json.gz/html） | 95 | 94 | **A 独有 32 个**（称号簿、徽章、皮肤仓库、自由决斗等依赖） |

**结论**：两边同源但并行演进。B 并非 A 的简化版，而是包含了大量 A 没有的活动/副本模块；
A 则包含大量 B 完全缺失的客户端实际命令（账号好友、公会客户端扩展、皮肤仓库、称号簿、徽章、自由决斗、现代团本路由等）。
因此修复方向是**按模块增量补齐 + 按 A 的协议修正逐项对齐**，不能整体覆盖 B 的文件。

## 2. 主分发结构差异

| 位置 | A | B |
| --- | --- | --- |
| 分发入口 | `GameServer.cs:2589 DispatchAsync` → `DispatchTestSerializedAsync` → `DispatchCoreAsync` | `Game/Systems/GameServer.cs:2199 DispatchAsync` → `DispatchTestSerializedAsync` → `DispatchCoreAsync` |
| 前置路由 | op195 自由决斗、`SpecialObjectiveAsync`、`RouteDuelAsync`、`HandlePendingMiangAsync`、`RouteMiangPartyAsync`、`RouteRaidLinkAsync`(16/39/654)、`RouteSpecialPartyAsync`、`RouteStoryEntryAsync`(16)、op707 `SendShopUsageAsync`、op814/1634/825 团本、op650-662 Anton、op1793/1794/1876 冒险战斗、op31-34 退役任务、装备打造 `EpicSequence` 检查 | `HandleCareerPreviewAsync`、`HandleOculusMovieAsync`、`RouteSpecialPartyAsync`、**`TryGuildAsync`**、Terranium(21/707/885)、op17/416 语音与频道文本、op650-662 Anton |
| 公会分发 | 主 switch 内 `case 67..1762` → `HandleClientGuildAsync` | 前置 `TryGuildAsync` 白名单：`67,68,74,139,140,141,153,154,155,156,158,224,303,339,733,735,1447,1448` |

B 中**完全不存在**的 A 前置路由方法：`SpecialObjectiveAsync`、`RouteDuelAsync`、`RouteMiangPartyAsync`、
`RouteRaidLinkAsync`、`RouteStoryEntryAsync`、`SendShopUsageAsync`、`HandleAdventureBattleAsync`、
`HandleRaidApplicationAsync`、`HandleRaidMarkerAsync`、`RaidSearchAsync`、`HandlePendingMiangAsync`、`HandleClientGuildAsync`。
这 12 个入口是 opcode 差异的根因，优先补齐可一次性带回几十个 opcode。

## 3. A 独有 89 个 opcode 分组清单

> 其中 14 个（`67,68,140,153,154,155,156,158,224,303,339,733,735,1447`）B 已通过 `TryGuildAsync` 白名单覆盖，
> 但语义与 A 的 `HandleClientGuildAsync` 未必完全一致；其余 75 个 B 未处理。

| 分组 | opcode | A 中 handler / 文件 | B 现状 |
| --- | --- | --- | --- |
| **账号好友 / 联系人** | `60,61,118,119,136,290,1676,1431,1432,1433,1434,1435,1675` | `HandleContactAsync`、`HandleFriendRefreshAsync`、`HandleAccountFriendAsync`；`GameServer.AccountFriends.cs`(807) | 完全缺失（`GameServer.Social.cs` 仅现有社交功能） |
| **公会客户端扩展** | `73,126,151,152,247,248,249,261,265,346,348,349,350,351,352,365,731,732,734,736,737,753,1445,1446,1761,1762` | `HandleClientGuildAsync`；`GameServer.Guild.cs`(1476)、`CharStore.GuildClient.cs`(723)、`Guilds.cs`(285) | `TryGuildAsync` 仅覆盖基础 14 个，扩展子命令全部缺失 |
| **装扮 / 徽章 / 皮肤 / 表情** | `201,206,404,405,817,826,880,881,889,890,988,1551,1565,1591,1787,2038,2139` | `HandleAvatarEmblemAsync`、`HandleAvatarDrillAsync`、`HandleTitleBookOpAsync`、`HandleMedalGemAsync`、`HandleEquipmentEmblemAsync`、`SealCreatureAsync`、`HandleSendEmoticonAsync`、`HandleSelectSkinAsync`、`HandleMakeWeaponSkinAsync`、`HandleUniqueAvatarAsync`、`HandleEmoticonShortcutAsync`、`HandleUseSprayAsync`；`GameServer.Emblem.cs`、`GameServer.TitleBook.cs`、`GameServer.VideoAndAvatar.cs`、`CharStore.Emblem.cs`、`CharStore.TitleBook.cs` 等 | 完全缺失对应 handler；B 有 `GameServer.SkinStorage.cs`、`GameServer.MedalDaphne.cs` 但分属不同分支实现 |
| **仓库 / 背包 / 技能树 / 商店** | `24,260,307,308,400,422,467,527,705,706,707,1111` | `HandleTradeStateAsync`、`HandleChangeSkillTreeAsync`、`HandleAccountCargoGoldAsync`、`HandleUpgradeCargoAsync`、`HandleUpgradeInventoryAsync`、`HandleUpgradeAvatarAsync`、`HandleBagSortLockAsync`、`HandleShopPurchaseCountAsync`、`HandleImageCommunicationAsync`、`HandleCrystalSelectionAsync`；`CharStore.SkillTree.cs`、`CharStore.InventoryLock.cs` 等 | 除 707 被 Terranium 占用外，其余未处理 |
| **节日面板 / 剧情房间 / 其他** | `316,379,829,590,591,592,1418,1710,1873,1913,1949` | `HandleFestivalPanelActionAsync`、`ListTownPartiesAsync`、`HandleNativeShopAsync`、`ReturnFromSeriaAsync`；`GameServer.FestivalPanels.cs`(369)、`GameServer.NativeShop.cs` | 完全缺失 |
| **自由决斗（独立频道路由）** | `195` + 频道内 `50..59` | `RouteDuelAsync`、`GameServer.FreeDuel.cs`(807)、`CharStore.DuelSkills.cs`、`DuelSkillRules.cs` | `op195` / `FreeDuel` 完全不存在 |
| **前置路由带来的成组 opcode** | `16,39,654,814,825,1634,1793,1794,1876` 及 316/326/327/33/34/37/38/42 剧情房间分支 | `RouteRaidLinkAsync`、`HandleRaidApplicationAsync`、`RaidSearchAsync`、`HandleRaidMarkerAsync`、`HandleAdventureBattleAsync`、`RouteStoryEntryAsync`、`SpecialObjectiveAsync`；`GameServer.Raid*.cs`、`GameServer.StoryEntry.cs`、`SpecialObjectives.cs`、`AdventureCampaign.cs`、`AdventureConquest.cs`、`AdventureEconomy.cs` | B 有 `GameServer.RaidInvites.cs`、`Game/Systems/AdventureChallenges.cs` 等，但现代团本/冒险团路由与 814/825/1634/1793/1794/1876 缺失 |

B 独有 87 个 opcode 主要是 `Activities03` / `Aeterna` / `Arad` / `Danjin` / `Neo` / `Privilege` / `Expedition` 等 B 分支功能，
**迁移时应保留，不做删除**。

### 同名 opcode 中 handler 不同的重点项（需逐项裁决，不可盲改）

| op | A | B | 说明 |
| --- | --- | --- | --- |
| 21 | `HandleDaphneBuyAsync` | `RouteFestivalShopAsync` | 需确认 B 是否已覆盖 A 的商店购买逻辑 |
| 202 / 256 / 272 | `HandleAvatarDisassemblyAsync` / `HandleEmblemCompoundAsync` / `HandleBeadEnchantAsync` | `DisjointAvatarAsync` / `CompoundEmblemsAsync` / `HandlePetBeadAsync` | 同名不同实现，对照协议体与扣物逻辑 |
| 254 / 1551 / 1565 | `HandleChangeEmotionAsync` / `HandleSendEmoticonAsync` / `HandleSelectSkinAsync` | `HandleMoodSelectionAsync` / `DisplayEmoteAsync` / `SelectSkinAsync` | 语义接近，需核对 A 的修复点 |
| 549 / 780 / 1409-1412 | `HandleEpicAsync` | `UseAttendanceStoneAsync` / `MakeCatalogEpicAsync` / `EpicMachineAsync` | 史诗体系分支差异，A 的 100 级史诗制作器提交较新(12-22) |
| 1421 / 1788 / 1895 / 1920 / 1921 | `HandleSkillSwitchAsync` / `HandleEmblemUpgradeAsync` / `DestinyEquipmentAsync` / `DestinyAsync` | `SetSwitchAsync` / `HandleBrightEmblemAsync` / `WearDestinyAsync` / `PrepareDestinyAsync` + `ReportDestinyAsync` | 双技能栏/徽章升级/命运装备实现不同 |
| 680 / 681 | `TryHandleGrowthBoosterRewardAsync` + `HandleBladeSongRewardAsync` / `AngelAsync`+`JewelAsync` | `HandleEvent03` + `RouteFestivalRequestAsync` | 多活动共用 opcode 的分流优先级不同，冲突风险最高 |

## 4. A 独有模块与资源依赖

A 独有 156 个 `.cs` 可按用途分为：

1. **处理器（优先迁移）**：`GameServer.AccountFriends.cs`、`GameServer.FreeDuel.cs`、`GameServer.Guild.cs`、
   `GameServer.TitleBook.cs`、`GameServer.Emblem.cs`、`GameServer.VideoAndAvatar.cs`、`GameServer.FestivalPanels.cs`、
   `GameServer.NativeShop.cs`、`GameServer.PlayerTrade.cs`(525)、`GameServer.CashShopCart.cs`(547)、
   `GameServer.RaidLink.cs`、`GameServer.RaidClock.cs`、`GameServer.RaidReconnect.cs`、`GameServer.RaidSearch.cs`、
   `GameServer.RaidSettlement.cs`、`GameServer.Season.cs`、`GameServer.Durability.cs`、`GameServer.Epic.cs`、
   `GameServer.Expansion.cs`、`GameServer.GrowthBooster.cs`、`GameServer.Workshop.cs`、`GameServer.MenuOptions.cs`、
   `GameServer.MenuSocial.cs`、`GameServer.SeriaExit.cs`、`GameServer.SiroccoDraw.cs`、`GameServer.SpecialRewards.cs`、
   `GameServer.StoryParty.cs`、`GameServer.StoryQuestObjects.cs`、`GameServer.StorySelector.cs`、`GameServer.WisdomBuff.cs` 等。
2. **存档与规则**：`CharStore.GuildClient.cs`、`CharStore.TitleBook.cs`、`CharStore.Emblem.cs`、`CharStore.SkillTree.cs`、
   `CharStore.InventoryLock.cs`、`CharStore.AccountCera.cs`、`CharStore.DuelSkills.cs`、`CharStore.Season.cs`、
   `CharStore.SkinStorage.cs`、`CharStore.UniqueAvatar.cs`、`Guilds.cs`、`GuildDungeon.cs`、`Professions.cs`、
   `DuelSkillRules.cs`、`DungeonFatigue.cs`、`FatiguePotions.cs`、`GrowthCapsules.cs`、`SettlementExperience.cs` 等。
3. **目录与 PVF 支持**：`TitleBookCatalog.cs`、`EmblemCatalog.cs`、`SkinStorageCatalog.cs`、`UniqueAvatarCatalog.cs`、
   `AbsoluteAvatarCatalog.cs`、`EquipmentCatalog.cs`、`EquipmentEnchant.cs`、`PvfArchive.cs`、`PvfDecryptor.cs`、
   `PvfModuleCache.cs`、`PvfResources.cs`、`ResourceReadCache.cs` 等（注意 B 已有自己的 PVF 体系，不可盲目覆盖）。

A 独有 32 个资源文件需同步迁入 B 的 `Resources/` 并补 `EmbeddedResource` 的 `LogicalName="FreshRoot.<文件名>"`：
`absolute-avatar-cube.json.gz`、`compound-avatar.json`、`emblem-catalog.json.gz`、`enchant-beads.json.gz`、
`guild-workshop.json.gz`、`npc-shops.json.gz`、`professions.json.gz`、`rune-boxes.json.gz`、`skin-catalog.json.gz`、
`unique-avatar.json`、`unique-avatars.json`、`title-beads.json`、`story-cast.json`、`story-selector.json`、
`v34-fatigue.json`、`weapon-job-masks.json.gz` 等。

## 5. 迁移风险与约束

1. **同名分部类/字段冲突**：`GameServer`（分部类）、`GameSession`、`CharStore`、`Packets`、`Program` 两边均有独立演进，
   `GameSession.cs` 相似度 0.614、`CharStore.cs` 0.714、`GameServer.cs` 0.454。A 的处理器可能引用 B 不存在的字段/方法，
   引入前需按 B 的 `GameSession`/`CharStore` 字段做适配，且**禁止整文件覆盖** `GameServer.cs` / `CharStore.cs` / `Packets.cs`。
2. **opcode 复用冲突**：B 的 `op707` 被 Terranium 占用，而 A 的 `op707` 是商店购买数量；`op680/681` 多活动共用，
   B 用 `HandleEvent03`/`RouteFestivalRequestAsync`、A 用 `FestivalPanels`+`GrowthBooster`+`BladeSong`。
   需要先做分流表裁决，避免破坏 B 已有活动。
3. **嵌入式资源逻辑名**：B 的 csproj 已对 `Resources\*.json` 显式设置 `LogicalName="FreshRoot.%(Filename)%(Extension)"`，
   新增 A 资源时沿用该规则即可保持读取路径一致。
4. **存档兼容**：B 使用 PostgreSQL/Npgsql，A 同时支持文件与 PostgreSQL；涉及 `CharStore.*` 的迁移要保留 B 的事务与多人并发校验。
5. **B 独有功能保护**：`Game/Activities03/`(61)、`Game/Systems/`(457) 中 B 独有文件占多数，任何阶段都不得删除或覆盖。

## 6. 分阶段修复计划

按「先补基础设施 → 再补独立模块 → 最后处理高冲突分发」的依赖顺序推进，每阶段结束后执行
`dotnet build Server/DNFServer/DNFServer.csproj -c Release` 并核对 opcode 覆盖表。

| 阶段 | 目标 | 涉及 opcode / 模块 | 主要文件 | 验收 |
| --- | --- | --- | --- | --- |
| **P0 基线与安全网** | 建立 opcode 对账脚本与回归构建，锁定 B 独有功能 | 全量 | 新增对账脚本/清单（可放 `Tools/` 或 `Docs/`），不改业务代码 | 构建 0 错误；A 独有 89 / B 独有 87 基线冻结 |
| **P1 结构/资源底座** | 补齐 A 独有数据结构、目录与 32 个资源，处理 `GameSession`/`CharStore` 字段差 | 无新 opcode，为后续铺路 | `CharStore.*`、`*Catalog.cs`、`Resources/*`、`DNFServer.csproj` | 构建通过；资源逻辑名 `FreshRoot.*` 与 A 一致 |
| **P2 账号好友 + 联系人** | 补齐独立度最高的一组 | `60,61,118,119,136,290,1676,1431-1435,1675` | `GameServer.AccountFriends.cs`、`GameServer.MenuSocial.cs` | 分发命中；好友请求/接受/删除/刷新应答正常 |
| **P3 装扮/徽章/称号/皮肤** | 补齐外观与称号体系 | `201,206,404,405,817,826,880,881,889,890,988,1551,1565,1591,1787,2038,2139`、`254` | `GameServer.Emblem.cs`、`GameServer.TitleBook.cs`、`GameServer.VideoAndAvatar.cs`、对应 `CharStore.*` | 与主分发合流；与 B 现有 `SkinStorage`/`MedalDaphne` 不冲突 |
| **P4 背包/仓库/技能树/商店** | 补齐容器与成长操作 | `24,260,307,308,400,422,467,527,705,706,707,1111` | `CharStore.SkillTree.cs`、`CharStore.InventoryLock.cs`、`GameServer.NativeShop.cs` 等 | 707 与 Terranium 分流明确；其余 case 命中 |
| **P5 公会客户端扩展** | 在 B 的 `TryGuildAsync` 白名单上扩展 A 的子命令 | `73,126,151,152,247-249,261,265,346,348-352,365,731,732,734,736,737,753,1445,1446,1761,1762` | `GameServer.Guild.cs`、`CharStore.GuildClient.cs`、`Guilds.cs` | 保留 B 已有 14 个，补齐扩展子命令，无重复分发 |
| **P6 现代团本 / 剧情 / 自由决斗** | 补齐 12 个前置路由入口及其成组 opcode | `16/39/654,814,825,1634,1793,1794,1876,195,50-59,316,326,327,829` | `GameServer.Raid*.cs`、`GameServer.FreeDuel.cs`、`GameServer.StoryEntry.cs`、`SpecialObjectives.cs`、`Adventure*.cs` | 路由顺序与 A 对齐；团本入场/重连/决斗频道独立验证 |
| **P7 同名 opcode 逻辑对齐与修复** | 对 198 个共同 opcode 中 handler 不同的重点项逐项裁决与合入 | `21,202,254,256,272,549,680,681,780,1409-1412,1421,1551,1565,1788,1895,1920,1921,1953-1955` | 按上表逐项定位 | 以 A 的协议修正为准且不破坏 B 独有活动；全量构建 + 对账表收敛 |

## 7. 结论与建议

- 第一阶段（P1-P3）即可覆盖 A 独有 89 个 opcode 中的 **40+ 个**，且几乎不触碰 B 的独有活动代码，风险最低、收益最高。
- 冲突最集中的是 `op680/681` 活动分流和 `op707` Terranium/商店复用，建议留到 P7 单独裁决。
- 由于 B 基线可稳定编译（30 秒/次），建议采用「按阶段合入 + 每阶段编译 + 对账脚本复核」的节奏推进，而非一次性整体覆盖。

---

## 8. 执行进度（按 A = poemtry-of-elves 为权威源逐步合入）

> 验收口径：`dotnet build Server/DNFServer/DNFServer.csproj -c Release` 0 警告 0 错误；`python Tools/OpcodeAudit/audit_opcodes.py` 复核缺口。
> 对账基线变化：A 独有缺失 opcode **89 → 36 → 10 → 0**（P0 时 89，P1-P4 后 36，P5 后 10，P4b/P3b 后 0）；B 分发 case 285 → 324 → 328 → 334 → 335；共同 opcode 198 → 237 → 241 → 247；P5 的 40 个公会 opcode 由 `TryGuildAsync` 前置路由覆盖；P6 FreeDuel 的 `195/50-59` 等走 `RouteDuelAsync` 前置路由（非 switch case），不改变对账计数；B 独有的 `295`（角色选择展示位置保存）属于 B 新增协议分支，使 B-only 87 → 88。

| 阶段 | 状态 | 结果 |
| --- | --- | --- |
| **P0 基线与安全网** | ✅ 完成 | 新增 `Tools/OpcodeAudit/audit_opcodes.py`，输出 `Docs/ReleaseComparison/opcode-audit.{json,txt}` |
| **P1 结构/资源底座** | ✅ 完成 | A 独有 32 个嵌入资源全部迁入 `Resources/`（`A only resources: 0`）；补 A 的 PVF 子系统（`Pvf/`）、`PvfArchive/PvfResources/PvfAssetCache/PvfModuleCache/PvfParse/ClientPvfKeys/Client100Envelope`、`AppConfig.PvfPath`、`GameSession` 字段（PartyId 等） |
| **P2 账号好友 + 联系人** | ✅ 完成 | 迁入 `GameServer.AccountFriends.cs`、`GameServer.MenuSocial.cs`；接入 `60,61,118,119,136,290,1676,1431-1435,1675`；`NativePartyInfo` 适配 B 字段 |
| **P3 装扮/徽章/称号/皮肤** | ✅ 完成（除 P3b） | 接入 `201,206,404,405,817,826,880,881,889,890,988,1551,1565,1591,1787,2038,2139,254`；迁入 `GameServer.Emblem/TitleBook/SkinStore/AvatarCompound`、`CharStore.Emblem/TitleBook/SkinStorage/ShopItems/InventoryLock/UniqueAvatar/AbsoluteAvatar`、`UniqueAvatars.cs`、`SkinStorageCatalog/Packets`、`EmblemCatalog(.Pvf)`、`TitleBookCatalog`、`Packets.TitleBook`、`CharStore.Vagabond.WeaponMatchesJob`、`WornUpdate14/ItemMain13` 附魔与整理锁参数 |
| **P4 背包/仓库/技能树/商店** | ✅ 完成（除 P4b） | 接入 `24,260,307,308,379,400,422,467,705,706,707,1111,1418`；迁入 `GameServer.Expansion/SeriaExit/VideoAndAvatar/PlayerTrade/InventorySort`、`CharStore.Expansion/SkillTree/AvatarExpansion/PlayerTrade/NpcShop/AccountCargoItems`、`ExpansionCatalog`、`NpcShopCatalog(.Pvf)/NpcShopPackets`、`Packets.Expansion/PlayerTrade`；新增兼容层 `CharStore.InventorySortCompat.cs`（`MoveSortedAttributes`、`SortAccountCargo`）、`CharStore.MedalGrantCompat.cs`（`TryAddMedals`）、`CharStore.AccountCargoGold.cs`；`op707` 保持 Terranium 优先、未命中回落 A 的限购查询 |
| **P3b 节日面板/赛季** | ✅ 完成 | 迁入 A 的 `Festival.cs`（359）、`FestivalWorkshop.cs`（173）、`SeasonCatalog.cs`、`CharStore.Season.cs`、`GameServer.FestivalPanels.cs`（369）；`FileDb` 新增 `Seasons` 字典；接入 `316,829,1710,1873,1913,1949`（316/829 用 `Packets.RetainGateRoom` + `Packets.IsStorm`，1710/1873/1913/1949 走 `FestivalPanelActionAsync`）。为适配 B：`BladeSongGrant` 使用 B 的 4 参数版；`SaveSeason` 省略 `DungeonRewards.IsDropGear/NewQuality` 的 craft 品质 roll；`CommitSeasonState` 去掉 `cost/AccountCera` 分支；`GameServer` 内的 `Festival` 统一写 `global::FreshRoot.Festival`（B 有同名嵌套 record）；`ChargeGuide`/`BuySeason` 的 `DungeonFatigue`、`FestivalNative`、`SeasonRun`、`SeasonPanels` 未迁（本阶段 6 个 opcode 不依赖） |
| **P4b 水晶契约/分解机商店** | ✅ 完成 | 新增 `Persistence/CharStore.Crystal.cs`（`CrystalContract` + `GetCrystalSelection/WithCrystalSelection/SetCrystalSelection/HasCrystal/ConsumeCrystal`）、`Game/Systems/GameServer.CrystalContract.cs`（`HandleCrystalSelectionAsync` + `GetPremiumDeadlines`）、`Game/Systems/GameServer.NativeShop.cs`（`NativeDisassemblyShop` + `HandleNativeShopAsync`）；`PremiumContracts` 增 `CrystalType=97`；`GameSession` 增 `DisassemblyShop/VisitingMachine/CrystalCycleScene/CrystalCycleStartedAt/PremiumDeadlines`；接入 `527` 与 `590,591,592`。适配：`NativeDisassemblyShop.Durability/Rank` 读 B 的 `ExpertJobs.State(row)`（`expert_job.durability/machine_level`），不是 A 的 `ExpertJobs.Info`；`HandleExpertJobAsync` 的 236 保持 B 原协议未替换为 A 的 `HandleMachineRepairAsync` |
| **P5 公会客户端扩展** | ✅ 完成 | 按方向 1 以 A 公会模型整体替换 B  Guild 存储：迁入 `Guilds.cs`、`CharStore.GuildClient.cs`、`GameServer.Guild.cs`；接入 A 的 40 个公会 opcode（`67,68,73,126,140,151-156,158,224,247-249,261,265,303,339,346,348-352,365,731-737,753,1445-1447,1761,1762`）并经 `TryGuildAsync` 前置路由；B 原有 `Guild.Solo` 策略与老聊天指令、`74/139/141/1448` 视图及登录/大厅/通关钩子抽到 `GameServer.GuildCompat.cs` + `GuildCompat.cs` 适配层；`GuildMutate` 增补单机文件模式存储；`FileDb.GuildRegistry` 替代旧 `Guilds`；GM 面板公会读写迁移到新模型 |
| **DungeonFatigue 副本疲劳对齐** | ✅ 完成 | 迁入 A 的 `Game/Systems/DungeonFatigue.cs` 与 `Resources/v34-fatigue.json`；`GameSession` 增 `FatigueRooms`；C16 最低疲劳校验/首图记录、C16 与 C37/op45 新房间扣 1、261 `SettlementOptions` 均改走 `DungeonFatigue.Cost/Minimum/Standard`；保留 B 的 `BlackCrowRun`/`SpecialEntry` 收费并在 `Standard` 中排除避免重复扣；`QuestObjectives.PrepareQuestDungeon` 改走表计价 |
| **P6 现代团本/剧情/自由决斗（FreeDuel 部分）** | ✅ 完成（其余待办） | 迁入 A 的 `DuelSkillRules.cs`、`SkillQuestDiscounts.cs`、`CharStore.DuelSkills.cs`、`CharStore.SkillQuestDiscount.cs`、`GameServer.FreeDuel.cs`；`SkillBranches.Initial/Grant` 加 `bool duel`；`GameServer.SkillTraining.cs` 增 DuelLobby 技能重置/训练分支（保留 B 城镇逻辑）；`GameServer.Relay.cs` 采用 A 版（决斗房间中继/待转发队列）；`ChannelTable` 增 `FreeDuelPort=10068`/`FreeDuelListening`/`SetBoundGamePorts`，`Program.BindGamePorts` 尽力监听 10068 并回填；`GameServer.cs` 接入 `IsDuelChannel`（`AvailableSp/Tp/ActiveSkills/SkillsForClient/SkillList/op28/SelectBurst/op2 UDP/C4/op195/RouteDuelAsync/连接关闭 LeaveDuel`）；`GameSession` 增 `PracticeAuto/PracticeRound`；`BuildNativeEntryState` 增 `skipIntro`；`SetChannelEntryTown` 增决斗大厅出生点（10/0/474/234/5） |
| **实机问题修复（个人金库/主副武器/角色排位/动作外观/冒险团名）** | ✅ 完成 | 见下表与文末「实机问题修复批次」适配说明；对账 B dispatch 335 / B-only 88 / common 247 / MISSING 0 |
| **1.1 定版同步（20261223-070004）** | ✅ 完成（本地） | 同步 212 项源文件变化（服务端/启动器/UI/Home 组件/构建脚本 125 项按路径映射合入，内置修复 87 项进 `BuiltInRepairs.zip`，条目 12802→12888）；保留 B 独有 dispatch 与功能（FreeDuel、公会模型、DungeonFatigue、N343、GM 清空邮箱、独立 manifest 等）。以 1.1 源为 A 对账：A dispatch 292 / B dispatch 342 / common 292 / **MISSING 0** / B-only 50。本机无 dotnet，未做编译验证，待 Windows 构建与游戏内验收 |
| **P6 其余部分** | ⏳ 待办 | 11 个前置路由入口：`RouteRaidLinkAsync`、`RouteStoryEntryAsync`、`HandleClientGuildAsync`、`SendShopUsageAsync`、`SpecialObjectiveAsync`（含练习模式 1262-1264/403 与 `SpecialObjectives.Practice`）、`HandlePendingMiangAsync`、`RouteMiangPartyAsync`、`HandleAdventureBattleAsync`、`HandleRaidApplicationAsync`、`HandleRaidMarkerAsync`、`RaidSearchAsync`；以及 `316,326,327,814,825,1634,1793,1794,1876` 等团本/剧情 opcode 与 `GuildDungeon` 接入 |
| **P7 同名 opcode 对齐** | ⏳ 待办 | 重点 18 项逐项对照：`21,202,254,256,272,549,680,681,780,1409-1412,1421,1551,1565,1788,1895,1920,1921,1953-1955` |
| **默认满级公会自动入会** | ✅ 完成 | 启动加载 `store.json`、创建角色与进城登录时，确保默认公会「阿拉德公会」存在并提升到 S9A4 上限（守护石 5 阶、阶内 10 级、显示等级 50、经验 `GuildCN.Goals[^1]`、资金/晶体上限、公会点 100 万）。仅 `GuildId` 语义上的无公会角色（未出现在任何 `Guild.Members`）自动加入；已有其他公会的角色不强制转会。不改公会 opcode、仓库、聊天与大厅协议。默认公会成员删角时同步移出，避免自动入会后无法删除角色。 |
| **local-file 公会登记读取** | ✅ 完成 | `ReadGuildBook` 在 `PostgresUp=false` / `backend=local-file` 时改为读取 `store.json` 的 `GuildRegistry`，不再连接 PostgreSQL。公会目录 1445、账号公会目录 1446、待处理申请 308、按角色查会、选角与进城 N70 均走同一登记表，避免空书导致客户端显示「尚未加入公会」。公会写入仍经既有 `GuildMutate`/`GuildAction` 落盘 `store.json`。 |

### 已迁入但为适配 B 做的兼容处理（后续 P7 需复核）

- `GameServer.EmblemHandlers.cs`：从 A `GameServer.MedalDaphne.cs` 拆出 `HandleMedalGemAsync`/`HandleEquipmentEmblemAsync`，B 原方法改名为 `Legacy*`。
- `GameServer.Emblem.cs`/`TitleBook.cs`/`SkinStore.cs`：`SendSelfActorAsync` 改为 `SendAsync(0,2,...)`；`CrystalNotice488` 内联到 `GameServer.SkinStore.cs`。
- `GameServer.InventorySort.cs`：使用 B 的 `SendSwitchInventoryAsync` 替代 A 的 `SendSkillSwitchAsync`，`SkillSwitchKey` 改为字面量 `"skill_switch"`。
- `CharStore.AppearanceShop.cs`：原 `AvatarExpansionStage` 改名 `LegacyAvatarExpansionStage` 以让位 A 的实现。
- `GameServer.UniqueBeasts.cs`：保留 B 的 `HandleBeastAsync`，A 的 `UniqueAvatars.cs` 仅迁入静态数据与方法（去掉重复的 `HandleBeastAsync`）。
- `ActivityControl.cs`：新增 `Active(ushort)` 以兼容 A 的 `Activities.Active(...)` 调用。
- **P5** `GameServer.GuildCompat.cs`：保留 B 原有 `Guild.Solo`（10 级建会、无名望门槛、+5 协作点）与老文本聊天指令（创建/加入/成员/公告/留言/发言/转让/移除/解散/退出/捐款/晋阶/帮助/商店），映射到 A 的 `CharStore` 公会 API；补齐老客户端 `74/139/141/1448` 视图回包；`GuildLoginAsync` 改为调用 A 的 `RestoreGuildInTownAsync`，`GuildVisitAsync`/`GuildClearAsync`（B 周常贡献积分体系随旧模型停用）为兼容空实现，`GuildUseAsync` 对旧公会药剂/礼盒返回停用提示，`op21` 旧公会商店返回停用反馈。
- **P5** `GuildCompat.cs`：保留 `GuildCN` 精简常量/判定（`Coin/Potion/Box/Timed/Offer/Eligible/Solo` 等）供 B 现有分类与检测路径引用。
- **P5** `CharStore.GuildClient.cs`：`GuildMutate` 在 `!PostgresUp` 时补单机文件模式（复制 registry、写临时文件并原子替换），与 A 的 `GuildAction` 文件模式一致。
- **P5** `GuildDungeon.cs`：仅迁入 `GuildDungeon` 目录查询与 `CharStore.GuildMembership`（A 公会模块依赖），`UseDoll`/`GuildEntryAllowed`/`CreditGuildClearAsync` 留待 P6 公会副本接入。
- **DungeonFatigue**：`DungeonFatigue.Standard` 以表内 `cost<0` 判定；B 的 `PlanBlackCrowRun/PlanExileRun/PlanSpecialRun` 等已在各自入口扣费，故 `Standard` 排除 Exile/Charged/BlackCrow（daily 522-525 除外）与 Anton，避免 C16/op45 重复扣费；B 的每日疲劳边界与 `GmPanelRates` 等 B-only 机制保留。
- **P6 FreeDuel** `GameServer.SkillTraining.cs`：未整文件替换为 A 版，而是保留 B 城镇分支（`FixedSkillLevels`/`ExpertJobs`/`AwakeningSp`/`PanelSp`/失败回发 `SendLevelUpSkillsAsync`），在 `IsDuelChannel(s)` 时走新增的 `HandleDuelSkillResetAsync`/`HandleDuelSkillTrainingAsync`（A 协议：`DuelSkillRules.LearningLevel=85`、`SpBudget=10770`、`SkillQuestDiscounts` 折扣、`duel_legacy_free_ranks`、`autoAllocation` 记 `PracticeAuto`）。
- **P6 FreeDuel** `SendAsync` 增可选 `CancellationToken`（默认值），`SendDuelAsync` 用 2 秒超时调用；`SendAsync` 其余调用点不变。
- **P6 FreeDuel** `Program.BindGamePorts`：`10068` 属于固定端口段，监听失败仅记录日志并关闭自由决斗（`FreeDuelListening=false` 时从目录过滤），不影响其他频道；监听成功后回填 `SetBoundGamePorts`。
- **P6 FreeDuel** `SelectBurstAsync` 增 `NormalizeSkillQuestDiscount`（非决斗）/`NormalizeDuelSkillQuestDiscount`（决斗）调用；B 原 `DisplaySkills` 仍用于非决斗 `SkillList`，决斗走 `GetDuelSkillsForClient`。未迁 A 的 `ExpireSkillMaster`（B 无该函数，契约回收由 B 现有路径处理）。
- **P6 FreeDuel** 练习模式（op `1262/1263/1264/403`、`SpecialObjectives.Practice` 与 33 的 `PracticeAuto/PracticeRound` 复位）未迁：B 无 `SpecialObjectives` 文件，随 P6 剩余路由一并处理。

### 实机问题修复批次（客户端日志与存档定位）

1. **个人金库内部拖动物品**（op19 `2:X → 2:Y` 原报 `unsupported route 2->2`）：`CharStore.PersonalCargo.cs` 新增 `MovePersonalCargoWithin/PlanPersonalCargoWithin`，校验源/目标物品码与数量、`LockedForCraft(root,131072+slot)`，交换 `personal_cargo_items` 槽位与 `131072+slot` 的 `unsealed/durability/equipment_craft/change_ability`、周标记 `MoveAdventureTimes`；`GameServer.PersonalCargo.cs` `HandlePersonalCargoMoveAsync` 增 `destinationCode` 参数识别金库内部移动，ACK 回 `MoveItemspaceAck(source,sourceSlot,0u,destination,destinationSlot)`，随后刷新 `ItemMain13`/`PersonalCargo13`。
2. **流浪武士点击切换主副武器**（job11/grow4，op19 `3:12 ↔ 3:24`，原报 `unsupported route 3->3`）：`CharStore.SkillSeal.cs` 新增 `SwapEquipment(expected,equipA,equipB,expectA,expectB)`（限定 `11 ↔ OffHandSlot`、`CanPutOn`、非锁定、`TransferEquipmentRecords` 交换 66 键、`NeedsBinding` 时 `MarkWornBinding`、`SkillSwitchCN.Move` 交换技能动作槽位、`CommitCharacterState`）；`GameServer.cs` 新增 `SwapWornItemspace` 与 `WornChanged` 中的 `WornUpdate14(swapActorSlot,...)` 刷新（`DIAG op19-worn14-swap`）。
3. **角色列表拖拽保存排位**（C295，原为 unknown/no handler）：依据 110cn `Docs/Modules/Entry.md` 与 `Docs/Protocol.md`「角色选择展示位置」协议（mode0 12B / mode1 11B：`mode U8, direction U8?, sourceArea U8, sourceIndex U32, destinationArea U8, destinationIndex U32`；area0=普通列表、area1=展示槽+1；成功回 `01`、失败回 `00 00 00`）新增 `Persistence/CharStore.RosterLayout.cs`（`roster_position` 根字段 `{"order":..,"showcase":..}`、`ApplyRosterLayout`、`MoveRosterLayout` 的文件与 PostgreSQL CAS 双后端）与 `Game/Systems/GameServer.RosterLayout.cs`（`HandleRosterLayoutAsync`，限定 `Authed && Phase=="CharacterList"`）；`GameServer.cs` 分发加入 `case 295`；`CharStore.ListCharacters` 文件/数据库分支改用 `OrderRoster` 排序；`Packets.Roster` 的展示位字节改读 `RosterShowcases`；保存后不立即重发 N2，下次 C8/返回选角/重连时投影新顺序。
4. **设置界面修改转职/觉醒动作不生效**（缺 N343）：`GameServer.NativeOptions.cs` 新增 `NativeGameOptions.Word/IsMainUpload`、`Appearance343(CharRow)`（`flags = 4 | stage(3→64,2→32,1→2) | (Word110==0?8:0) | (Word148==0?16:0)`，maxStage 由 `GetGrowType(row)` 推导）与 `RestoreAppearanceAsync(Stream,GameSession)`；`SaveNativeOptionsAsync` 在主选项 C197 上传（`IsMainUpload`）且内容变化时 500ms 节流下发 N173，并下发 N343；`GameSession` 增 `LastMenuApplyTick`，`SelectBurstAsync` 进入时归零；在选角、初始头像摘要、op19 WornChanged、`town-userinfo637`、`dungeon-userinfo637` 后调用 `RestoreAppearanceAsync`。
5. **角色名称上方冒险团名固定显示 123456**：`GameServer.cs` `FillActorName` 改为实例方法，在读取旧长度前把 Mode 0 模板中 55..60 的 `"123456"` 占位替换为 `session.AdventureGroup ?? _store.GetAdventureGroup(AccountId)` 的 GB18030（codepage 54936）编码（最多 16 字节，清空原占位）。
- 备注：C439 角色选项在 B 已有处理链（`case 439 → SaveNativeOptionsAsync`，`NativeCharacterOptions.Values` 存 `NativeOptions` 并随选角 `SendCharacterOptionsAsync` 下发 N376）；本轮未改动该路径。
