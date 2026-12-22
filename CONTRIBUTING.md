# 协作开发指南（S9A4FullStackProject）

第一次编译或运行前请读 [README.md](README.md)；开发者和 AI 先读 [AGENTS.md](AGENTS.md) 了解执行入口与约束，再按所属模块阅读相关代码与文档。本指南适用于整个 S9A4FullStackProject 主仓库、任务分支、fork 与后续贡献。

## 第一次开始开发

确认当前分支与已有修改，按 README 准备 Windows x64、.NET 10 SDK（`global.json` 锁定版本）、PowerShell 7.2+。离线 NuGet 源位于 `Tools/NuGetOfflinePackages/`（`NuGet.Config` 已配置），无需联网还原。

```powershell
# 整库构建（服务端 + 启动器）
pwsh -NoProfile -File .\build.ps1
# 或双击 Build.cmd
# 仅服务端快速验证（0 警告 0 错误口径）
dotnet build Server/DNFServer/DNFServer.csproj -c Release -v q --nologo -m:1 -p:UseSharedCompilation=false
# opcode 对账
python Tools/OpcodeAudit/audit_opcodes.py
```

- 服务端运行需自备客户端与 `Data/Pvf/Script.pvf` 等私有资源，仓库不含客户端、PVF、密钥或玩家库。
- 构建输出位于 `artifacts/`，已被 `.gitignore` 忽略，不要提交构建产物。
- 构建注意：`.NET 10 + Roslyn 5.9` 在大型单编译单元并行构建时可能触发 CLR 崩溃，`Directory.Build.props`/`DNFServer.csproj` 已关闭并行编译与内置分析器，命令行务必保留 `-m:1 -p:UseSharedCompilation=false`。
- 目标链路：`Server/DNFServer/` 为主要开发对象；相邻 `poemtry-of-elves/src/FreshRoot`（A）仅作为首轮对齐参考，后续修复由人工提供修复源与校验；进度与兼容适配记录在 `Docs/ReleaseComparison/OpcodeAndLogicGapAnalysis.md` 第 8 节。

## 任务与分支

简单本地修复先明确目标、范围和必要验证，通过后提交并交付，不要求先建 Issue、WIP PR 或填写大型交接模板。较大功能、多人协作或远端合入按需采用 Issue 登记 → 范围与认领 → 任务分支/WIP PR → 验证与审阅 → 合入。

允许已有功能修复、模块内小功能、A 参考实现已有而 B 缺失的功能（首轮对齐范围）以及有明确设计的新规则；不要求先迁移整个模块。较大功能拆分为可独立验收的阶段（参考已执行的 P0~P7 计划）。首轮对齐之后的功能修复以人工提供的修复源与校验为准。

从目标仓库最新默认分支建立任务分支；默认分支以实际仓库为准，不预设 main/master。保留他人改动，未经授权不强推、不重写历史、不清理未知目录。共享能力由一个任务负责，其余任务声明依赖并复用，不并行创建第二套合同。

## 全项目兼容与合入合同

本节维护跨贡献者的兼容声明、依赖分类与合入检查。作者负责说明变更和专项验证，合入维护者核对最终主线与必要组合。字段、协议字节、资源格式与业务数值以所属模块代码和 `Docs/ReleaseComparison/` 记录为准。

### 兼容影响声明

每项修复说明目标仓库/分支、基线提交、实际触发条件和前后行为，再按下表核对受影响项。小修复在交付说明中简写即可，删除不适用项或说明原因。

| 检查面 | 必须核对的语义边界 | 依据 |
| --- | --- | --- |
| 分层与状态 owner | 保留 `Application`/`Game`/`Persistence`/`Network`/`Resources` 分工；同一业务状态唯一 owner；角色存档经 `CharStore` 提交（CAS/事务）；会话集合在既有锁内更新 | `AGENTS.md`、`Persistence/CharStore*.cs`、`Game/Systems/GameServer*.cs` |
| 公共接口与默认实现 | 修改 `CharStore`/`Packets`/`GameServer` 方法签名时核对全部调用方；新增可选参数/默认分支不得静默跳过新规则或改变 B 原有频道行为 | 代码检索 + 编译 0 警告 |
| 协议与路由 | class/opcode、完整长度/条件尾、成功与失败包序、匹配的客户端消费者；前置路由（`RouteDuelAsync`、`TryGuildAsync` 等）与主 switch 的优先级 | `Network/Wire.cs`、`Network/Packets.cs`、`Game/Systems/GameServer*.cs` |
| 存档与旧数据兼容 | 读取旧 `StateJson` 后再次保存不得丢失未知字段；新增字段有缺省语义（如 `duel_skills`/`duel_sp_spent`/`skill_quest_discount` 标记）；兼容 PostgreSQL 与文件两种后端 | `Persistence/CharStore*.cs` |
| 事务、重复与恢复 | 重复请求、回滚、未知提交、发送失败的处理；新增持久化字段需能幂等初始化（如 `EnsureDuelSkillProfile`） | `Persistence/*`、`GameServer.*` |
| 资源与嵌入 | 新增 `Resources/*.json(.gz)` 使用 `LogicalName="FreshRoot.<文件名>"`，经 `PvfAssetCache.Open` 或程序集清单资源读取；资源只读 | `Server/DNFServer/DNFServer.csproj`、`Game/Systems/PvfAssetCache.cs` |
| 配置、端口与启动 | 频道表/端口绑定（如 `ChannelTable.FreeDuelPort=10068`、`SetBoundGamePorts`）失败降级不影响其他频道；不写死本机路径 | `Network/ChannelTable.cs`、`Application/Program.cs` |
| 对账与文档 | 改动后 `audit_opcodes.py` 的 `MISSING` 数量、A-only/B-only/common 基线，以及第 8 节记录与实际一致 | `Tools/OpcodeAudit/`、`Docs/ReleaseComparison/OpcodeAndLogicGapAnalysis.md` |

### 合入依赖与顺序

依赖必须指向具体接口、字段、资源、事务或行为，并列出负责方及必要提交/源码摘要；同文件、同目录或同时开发不单独构成依赖或兼容证明。按下表分类：

| 分类 | 判定与合入要求 |
| --- | --- |
| 可独立合入 | 不依赖未合入能力，在目标基线上保持其他模块合同并完成自身必要验证 |
| 必须先后合入 | 消费者依赖新增接口、字段或资源能力，写明前置提交及顺序，前置后续变化需复核 |
| 必须配套合入 | 拆开会形成半套事务、协议、数据或启动配置；声明最小配套范围并组成完整候选统一验证 |
| 方案互斥 | 同一 owner、路由、字段或业务规则存在不同解释；先确定统一合同，不通过整文件覆盖或直接取并集解决 |

从 A 迁入功能时，按「资源文件 → 数据/规则类 → `CharStore` 持久化 → `GameServer` 处理器与路由 → 嵌入/端口绑定 → 对账与文档」顺序组装；每个中间可独立合入的提交都须保持编译通过与对账不退化。

### 合入检查清单

- [ ] 已记录目标主线、候选及必要依赖的真实提交或源码摘要，保留已有未提交修改，明确本轮行为与范围。
- [ ] 已检查接口、路由、状态 owner、配置、资源与业务规则的语义冲突；依赖分类与最小配套范围明确。
- [ ] 涉及存档时已核对旧数据读取、修改、保存、重开及新增字段缺省值；未破坏 B 原有字段与后端兼容。
- [ ] 涉及共享状态/事务时已覆盖关键允许、拒绝、重复与失败路径；新锁/队列有释放与退出路径。
- [ ] 涉及协议、资源或启动时已核对包长/包序、资源嵌入命名、端口绑定与失败降级，以及相关功能组合。
- [ ] 冲突解决或依赖变化后已重新编译（0 警告 0 错误）并复跑 `audit_opcodes.py`（`MISSING 0`）。
- [ ] 已更新 `Docs/ReleaseComparison/OpcodeAndLogicGapAnalysis.md` 第 8 节；未验项与客户端待验项分别列明。

纯文档改动只做内容、路径与链接检查，不构建或重启业务。

### 通用规则与具体案例

本指南约束整个项目；具体冲突、本机路径、任务范围与逐轮结果写任务说明或本地材料，不写成全项目规则。单次任务的「只改服务端」「暂缓某功能」等边界按该任务授权执行，不禁止其他独立任务。案例中证实的公共问题提炼为通用规则并更新唯一归属文档；未核实结论保留推断/待证标记。

## 效率优先的修复流程

以尽快完成用户目标并交付可用结果为第一目标，在保证正确性、数据安全与可回滚的前提下选择耗时最少、依赖最少的方法。

1. **快速定位并及时实施。** 从复现、最近日志、实际输入与所属代码开始，批量读取；已有结论与新复现冲突时先查当前事实与请求时序。证据足够即实施，疑点仅在影响正确性时继续追查。
2. **缩小交付范围。** 先做最小正确修复，复用现有 owner、接口与提交方法；无关优化记为后续事项，不先建设通用平台或重构整模块。
3. **减少补测返工。** 先检索 API 签名、空值边界、既有辅助函数与包体/包序预期；优先扩展已有处理器或诊断；先通过编译并核对故障路径与关键失败路径。
4. **按变化补测并复用结果。** 编译、对账与日志核对围绕实际改动面选择一次；生产代码、资源与输入未变化的结果可复用，不因无关改动重复全量操作。
5. **并行用于缩短关键路径。** 简单任务单 agent 完成；可独立的任务（如协议调研与数据表核对）再并行，明确文件责任；主任务收齐后统一编译与对账一次。
6. **复用构建与部署入口。** 优先使用 `build.ps1`/`Build.cmd` 与既有启动方式，不复制整套私有脚本；确需改动入口时只补必要接点，并验证 PowerShell 版本与 BOM 约定。
7. **及时收尾。** 满足目标与必要验证后更新文档与工作日志、执行本地提交（若任务要求）并交付；只保留支持恢复的必要证据，不反复读写未变输入。客户端实际验收由用户负责。

## 从参考实现对齐/迁入的专门约定

- `poemtry-of-elves/src/FreshRoot`（A，扁平目录）仅作为首轮对齐参考；后续修复以人工提供的修复源与校验为依据。迁入前核对 B 是否已有同名文件或同名符号，优先复用 B 现有实现（如 `CharStore` 提交方法、`Packets`、`GmPanelRates`、`AwakeningSp`）并做显式适配。
- 不得整文件覆盖 B 的大文件（`GameServer.cs`、`CharStore.cs`、`Packets.cs`、`GameSession.cs`）；使用最小片段合入并保留 B 独有逻辑（如 B 的 `Activities03`、每日疲劳、`DisplaySkills`、`FixedSkillLevels`、`GuildCompat` 等）。
- A 的资源迁入 B 时复制到 `Server/DNFServer/Resources/`，确认 csproj 通配 `Resources/*.json`/`*.json.gz` 已嵌入为 `FreshRoot.<文件名>`；需要经 `PvfAssetCache.Open` 读取时同步确认 `ModuleOfResource` 映射存在。
- A 依赖而 B 缺失的子系统（如 `SpecialObjectives`、`ExpireSkillMaster`、`AwakeningFreeSkills`）不得以空实现冒充；若本阶段不迁，记入 `Docs/ReleaseComparison/OpcodeAndLogicGapAnalysis.md` 的第 8 节待办与兼容说明。
- 每阶段完成后：编译 0 警告 0 错误 → `audit_opcodes.py` 输出 `MISSING 0` → 更新第 8 节进度行/兼容说明 → 追加 `.workbuddy/memory/YYYY-MM-DD.md` 工作日志。

## 执行范围与联合交付

默认一个任务独立完成目标所需的实现、验证与本地提交。当前任务的子任务属于内部分工，由当前任务汇总，不另设跨任务协调。其他任务在同一仓库、修改同一文件或同时提交，本身不构成业务依赖；保留其修改，不主动并入未完成功能，也不等待无关交付。

跨任务联合验证仅用于用户明确要求的联合验收，或有具体证据证明当前任务依赖另一任务正在变更且无法独立验证的共同接口、数据合同或行为。说明阻断与最小依赖范围后，明确一位协调负责人，各依赖任务冻结必要文件/产物并提供提交或源码摘要、资源身份与真实验证结果；协调负责人组装一次候选并执行必要联合验证，其余任务复用。

排查或等待没有有效推进时检查方法，记录阻断、责任方、已排除项与下一步；不设固定时间/存储/进程上限中断正常工作，保留归属核对与退出回收。

## Worktree 生命周期与清理

允许按任务需要创建隔离 worktree 用于实现、构建与验证。创建者负责收尾：完成验证、本地提交与已授权部署后，及时移除本任务无用途的 worktree 及其中的构建输出、临时库与重复资源副本。

清理前核对绝对路径、任务归属、Git 状态与进程占用，确认成果可恢复；未提交及未跟踪文件逐项确认，不因任务结束强制删除未知内容。普通 Git worktree 使用 `git worktree remove <已核对路径>`；仅在确认无保留价值后使用强制移除。不处理其他进行中任务或归属不明的检出，不以全仓 `reset`/`clean` 代替清理。

## 实现与验证

- 处理器入口：`Game/Systems/GameServer.cs` 的 `DispatchCoreAsync`/`DispatchTestSerializedAsync` 负责前置路由与主 switch；新增或对齐 opcode 时同步核对前置路由（如 `RouteDuelAsync`、`TryGuildAsync`、`HandleCareerPreviewAsync`）与 `Game/Systems` 中的处理器。
- 存储：`Persistence/CharStore*.cs` 通过 partial class 提供各功能域方法；提交统一走 `CommitCharacterState`/`CommitSkillPlan`/`MutateState` 等既有 CAS 路径；PostgreSQL 与本地文件模式都要保持语义一致。
- 封包：统一在 `Network/Packets.cs`、`Network/Wire.cs`、`Network/PartyUdp.cs` 构造；避免在处理器内重复拼装已有包型。
- 诊断：沿用 `_log.Write("DIAG ...")` 风格并在关键分支记录可核对字段（char id、opcode、请求体长度等），不打印敏感数据。
- 验证口径：`dotnet build Server/DNFServer/DNFServer.csproj -c Release -v q --nologo -m:1 -p:UseSharedCompilation=false`（0 警告 0 错误）+ `python Tools/OpcodeAudit/audit_opcodes.py`（`MISSING 0`）；必要时以源码检索核对全部调用方与包体分支。自动检查不能替代客户端/游戏内验收，后者由用户负责并单独列出待验项。
- 构建/运行入口改动按实际调用的 PowerShell 版本验证；`.ps1` 需 UTF-8 BOM。

## PR、冲突与交接

创建 PR 时说明实际被测提交、修改文件、执行的命令与结果、未验证项及客户端待验项。解决冲突时比较双方规则、包序、接口、资源与持久化字段，完成后重新编译并复跑对账，不套用解决冲突前的报告。

审阅意见关联具体代码、依据与复现；缺客户端/资源观察时如实列为待验。未获用户授权不推送、不发布、不合入。简单交付写明修改、行为、验证结果与待验项即可；复杂交接再列已完成、未完成、运行命令与外部输入要求。

## 文档与工作记录

- `README.md`：项目目录与入口说明；结构或入口变化时更新。
- `AGENTS.md` / `CONTRIBUTING.md`：agent 执行入口与协作合同；两者共同维护，避免重复并保持链接有效。
- `Docs/ReleaseComparison/OpcodeAndLogicGapAnalysis.md`：A↔B 对账基线、阶段计划与第 8 节执行进度/兼容处理；每次阶段完成后更新并与 `audit_opcodes.py` 实际输出一致。
- `Docs/Build/MigrationAndBuildGuide.md`、`ClientPatchs/README.md`、`Plugins/README.md`：按各自主题维护。
- `.workbuddy/memory/YYYY-MM-DD.md`：项目工作日志（仅记有长期价值的结果、决策与待办，不记临时输出与日志路径）。
