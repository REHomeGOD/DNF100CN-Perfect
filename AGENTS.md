# AI 开发约定（S9A4FullStackProject）

本仓库是 DNF 全栈项目工作区：服务端源码位于 `Server/DNFServer/`（单一项目 `DNFServer.csproj`，`AssemblyName=FreshRoot`），启动器位于 `ClientLauncher/`，客户端工具位于 `ClientTools/`，补丁数据位于 `ClientPatchs/`，构建与依赖工具位于 `Tools/`，文档位于 `Docs/`。本文件告诉 agent 如何阅读、修改与交付；具体协作合同以 [CONTRIBUTING.md](CONTRIBUTING.md) 为唯一来源。

## 对齐参考与对账

- `D:/MySpace/DNFProject/poemtry-of-elves/src/FreshRoot`（下称 **A**）仅作为首轮功能与协议对齐的参考实现，后续修复均由人工提供修复源与校验依据；本仓库目标为 `S9A4FullStackProject`（下称 **B**）。A 的目录为扁平结构，B 的分层目录（`Application/`、`Game/{Activities03,Systems}/`、`Persistence/`、`Network/`、`Resources/`、`Pvf/` 等）不得整体覆盖，只按文件与符号参考迁入并适配。
- 每次改动前后以 `python Tools/OpcodeAudit/audit_opcodes.py` 对账，要求 `MISSING 0`（当前基线：A dispatch 287 / B dispatch 335 / common 247 / A-only 40 全由前置路由守卫覆盖 / B-only 88）；进度与适配说明写入 `Docs/ReleaseComparison/OpcodeAndLogicGapAnalysis.md` 第 8 节。
- 保留 B 独立功能与已有实现：不得删除 `Game/Activities03/`、`Game/Systems/` 中的 B 独有文件，不得用 A 文件整文件覆盖 `GameServer.cs`、`CharStore.cs`、`Packets.cs`、`GameSession.cs` 等大文件；同名冲突先确认归属与依赖再改。
- B 运行在 .NET 10，`Resources/*.json` / `*.json.gz` 以 `LogicalName="FreshRoot.<文件名>"` 嵌入，读取经 `PvfAssetCache.Open("FreshRoot.xxx.json")` 或程序集清单资源；A 的资源新增到 B 时沿用同一命名。

## 全项目兼容与合入

主仓库、任务分支、fork 及后续贡献共同遵守 [全项目兼容与合入合同](CONTRIBUTING.md#全项目兼容与合入合同)。本页是 agent 执行入口，检查清单以 CONTRIBUTING 为唯一来源。

- 开始时核对目标仓库、分支、基线提交与工作树已有修改，按实际影响追踪接口、调用方、共享状态、协议、配置、资源与存档。编译通过或文本无冲突不能代替语义兼容。
- 接入共享能力前明确唯一 owner；按[依赖分类](CONTRIBUTING.md#合入依赖与顺序)说明可独立合入、必须先后、必须配套或方案互斥，并给出具体接口、字段或行为依据。
- 提交及准备合入时按[合入检查清单](CONTRIBUTING.md#合入检查清单)核对受影响边界；冲突解决或依赖变化后更新必要验证。
- 本机路径、临时开关、任务范围与逐轮结果属于任务材料，不得写进可分发运行代码或推广为全项目规则。

## 效率优先

以尽快完成用户目标并交付可用结果为第一执行目标，采用[效率优先的修复流程](CONTRIBUTING.md#效率优先的修复流程)：先复用证据定位，尽快实现最小正确修复，先验证故障路径再覆盖必要调用方，复用已通过的结果与构建入口，完成后立即交付。没有新输入或反证时，不反复分析同一结论或重复执行已通过检查。

玩家数据保护、单 owner、事务合同、必要失败验证及可回滚变更继续适用；纯规则或文档改动只做对应静态检查，不构建或重启服务端。

## 本项目操作约定

- 构建命令：在 `S9A4FullStackProject` 根目录执行
  `dotnet build Server/DNFServer/DNFServer.csproj -c Release -v q --nologo -m:1 -p:UseSharedCompilation=false`，要求 **0 警告 0 错误**。整库构建用 `pwsh -NoProfile -File .\build.ps1` 或 `Build.cmd`，统一解决方案入口 `Server/S9A4.slnx`。
- 重要构建坑（勿回退）：`.NET 10 + Roslyn 5.9` 在大型单编译单元并行构建时会偶发 CLR 崩溃（`AnalyzerDriver`/`NullableWalker`）。`Directory.Build.props` 与 `DNFServer.csproj` 已设置 `BuildInParallel=false`、关闭内置分析器；命令行构建必须带 `-m:1 -p:UseSharedCompilation=false`。
- 离线 NuGet 源为 `Tools/NuGetOfflinePackages/`（`NuGet.Config` 已指向）；构建资源在 `Tools/EmbeddedResources/`；输出到 `artifacts/`（已被 `.gitignore` 忽略），不得把构建产物提交入库。
- 服务端分层：`Application/`（启动与入口）、`Game/Systems/` 与 `Game/Activities03/`（业务处理器，`GameServer` 分部类）、`Persistence/`（`CharStore` 分部类与存储）、`Network/`（`Packets`、`ChannelTable`、`Wire`、`PartyUdp`）、`Resources/`（嵌入 JSON 与静态表）、`Pvf/`（PVF 解析与缓存）、`Infrastructure/`、`GmWeb/`、`Development/`、`SelfTests/`。修改优先落在所属层，不另起并行状态或绕过既有入口。
- 服务端运行需要自备 `Data/Pvf/Script.pvf` 与客户端，仓库不含客户端与 PVF；不要向仓库添加密钥、玩家库、原始抓包或本机绝对路径。
- 脚本：供 Windows PowerShell 5.1 执行的 `.ps1` 使用 UTF-8 BOM；入口按实际调用的 PowerShell 版本验证。
- Git 提交标题使用 `[模块名] 中文改动描述`；正文用中文说明。仅提交本次任务负责的改动；远端推送必须获得用户明确指令。
- 任务阶段完成后必须同步：`Docs/ReleaseComparison/OpcodeAndLogicGapAnalysis.md` 第 8 节（进度与适配说明）与 `.workbuddy/memory/YYYY-MM-DD.md` 工作日志（如存在项目记忆目录）。
- 不设置项目总存储量或进程数量的人为上限；按实际资源余量与任务需要推进，保留证据与可回滚状态。

## 修复与验收分工

- 默认由用户负责客户端与游戏内实际验收；AI/agent 负责修复、构建与代码层面的自动验证（编译、对账脚本、必要的日志/命令检查）。
- 除非用户明确要求，不自行启动或操作客户端进行游戏流程验收，不伪造测试账号或测试服；不以等待客户端验收为由延迟交付。
- 交付时说明代码验证结果与交给用户的游戏内验收项；未观察到的客户端行为不得报告为通过。

## 开始任务的阅读顺序

1. 首次进入仓库读 [README.md](README.md) 了解目录结构、构建入口与当前状态；每轮检查分支、基线与工作树，保留已有修改。
2. 读 [CONTRIBUTING.md](CONTRIBUTING.md) 中本次适用的章节；涉及首轮对齐参考时对照 `poemtry-of-elves/src/FreshRoot` 对应文件，后续修复以人工提供的修复源与校验为准，并核对 `Docs/ReleaseComparison/OpcodeAndLogicGapAnalysis.md` 第 8 节已有进度与兼容说明。
3. 涉及协议/包序时读源 `GameServer.*.cs`、`Network/Packets.cs`、`Network/Wire.cs` 与 A 的对应实现；涉及存储时读 `Persistence/CharStore*.cs`（B 支持 PostgreSQL 与本地文件两种后端，保留事务与 CAS 语义）；涉及资源时读 `Resources/*` 与 `Game/Systems/PvfAssetCache.cs`。
4. 历史迁移说明见 `Docs/Build/MigrationAndBuildGuide.md`；补丁与插件约定见 `ClientPatchs/README.md`、`Plugins/README.md`。
5. 修改请求处理、并发刷包、定时/后台任务时核对 `GameSession` 锁与发送串行（`SendLock`、`_duelGate` 等既有机制）；不要另建第二套在线状态或写队列。

## 分层与状态约束

- `GameServer` 为分部类，业务处理按模块分布在各 `Game/Systems/*.cs`；状态保存在 `GameSession`（`Application/GameSession.cs`）与 `Persistence/CharStore*.cs`；网络封包构造统一走 `Network/Packets.cs` 与 `Wire`。
- 同一业务状态只有一个 owner；角色存档写入必须经 `CharStore` 的提交方法（`CommitCharacterState`/`CommitSkillPlan`/`MutateState` 等 CAS 语义），不得绕过直接写文件或数据库。
- 对局/队伍/决斗等互斥会话状态（如 `_duelGate`、`_parties`）在既有锁内更新；发布给多个客户端时使用现有广播辅助方法，不在锁外修改共享集合。
- 新增缓存、队列或后台工作时明确 owner、容量上限、失效/过期、取消与退出等待；算法替换先核对行为与同输入成本。
- 保留 B 的公共入口与默认行为（如 `GmPanelRates`、每日疲劳边界、`DisplaySkills`、`AwakeningSp`、`SkillBranches` 的 B 版分支语义）；从 A 迁入的新逻辑通过显式分支接入（如 `IsDuelChannel(s)`、`DuelSkillRules`、`DungeonFatigue.Standard`），不改变无关频道行为。

## 协议、资源与实现依据

- 确认方向、class/opcode、字段宽度/编码、完整长度、条件尾、成功/失败与通知顺序，并追到匹配的客户端消费者；区分线上完整帧与内部包体，不凭旧版编号直接实现。
- 新功能或对齐改动优先查人工提供的修复源；首轮对齐时可参考 A 的实现与资源（`v34-fatigue.json`、`pvp-awakening-grants.json`、`awakening-profiles.json` 等），在两侧命名、加载方式一致的前提下迁入；资源只读，不修改源 PVF 或客户端资源。
- 参考实现中存在而 B 缺少的函数/字段（如 `SpecialObjectives`、`ExpireSkillMaster`、`AwakeningFreeSkills`）不得假造同名空实现；如确实需要，按所属模块补齐并在对账文档登记。
- 未知字段保留并登记；不发通用成功包、不跳过失败检查制造通过。日志诊断统一使用现有 `DIAG ...` 前缀与 `_log.Write`，避免打印敏感数据（密码、令牌、完整账号等）。
- 本机绝对路径（如 `D:/MySpace/...`）不得写入运行时代码或可分发配置。

## 验证与文档维护

- 每阶段最低验证：`dotnet build ... -c Release -v q --nologo -m:1 -p:UseSharedCompilation=false` 0 警告 0 错误；`python Tools/OpcodeAudit/audit_opcodes.py` 输出 `MISSING 0`；涉及具体处理器时结合日志字段与既有诊断核对触发、拒绝与回包。
- 共享状态/接口改动扩展检查实际受影响的调用方与组合边界；纯文档或模板修改仅做静态检查与路径/链接核对，不重新构建或重启服务端。
- 正式文档记录最终行为与边界，不逐轮追加测试计数与现场日志路径；任务进度与适配说明写入 `Docs/ReleaseComparison/OpcodeAndLogicGapAnalysis.md` 第 8 节，工作日志写入 `.workbuddy/memory/`。
- 修改 `Docs/ReleaseComparison` 时保持基线数字与 `audit_opcodes.py` 实际输出一致；不要把未迁功能列为已完成。

## 交付与授权

- 交付说明最终行为、修改/新增文件、实际执行的命令与结果、未验证项及风险；简单本地修复简短报告即可。
- 不结束其他实例、不覆盖在线输出、不用玩家库做测试；不执行 `reset`/`clean` 等破坏性 Git 操作，除非用户明确授权并已核对内容。
- 未获用户授权不推送、不发布、不合入他人分支；跨任务协作按 [CONTRIBUTING.md](CONTRIBUTING.md#执行范围与联合交付) 处理。
