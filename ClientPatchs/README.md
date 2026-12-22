# ClientPatchs

客户端补丁源码与数据目录。每个补丁独占一个独立单元，补丁之间互不引用、互不干扰，均不直接改动客户端本体或登录器本体源码。沿用历史目录名 `ClientPatchs`，所有目录与文件名统一使用英文。

为减少版本库文件数量，原本拆散的 12795+ 份补丁文件已按启动器内嵌结构打包为 zip，集中存放在 `Mods/` 下。

## 目录结构

```text
ClientPatchs/
├── README.md                 # 本说明
└── Mods/                     # 构建期 zip 资源包（源码侧真源）
    ├── BuiltInRepairs.zip    # 12795 份内置修复数据（原 BuiltInRepairs/）
    └── WideRoomBorders.zip   # 2 份真宽屏房间补边动画（原 WideRoomBorders/）
```

| 资源包 | 条目数 | 原始来源 | ZIP 内路径 | 构建期 / 运行期消费方 |
| --- | --- | --- | --- | --- |
| `BuiltInRepairs.zip` | 12795 个文件 | 原项目 `02-开发源码/100CN启动器/内置修复/` | 根层直接为原相对路径，如 `2107/pvf/...`、`elf-jewel-enchant-v1/...` | `Tools/BuildScripts/PrepareEmbeddedResources.ps1` 同步为 `CN100.Repairs.zip` → `ClientLauncher/Client100Launcher.csproj` 以 `CN100.Repairs.zip` 逻辑名内嵌 → `ClientLauncher/ModManagement/BuiltInRepairs.cs` 读取 |
| `WideRoomBorders.zip` | 2 个文件 | 原项目 `03-MOD开发/作品/真宽屏/房间补边/` | `pvf/map/common/seria_room/wide_side.ani`、`wide_side_40.ani` | `ClientLauncher/Client100Launcher.csproj` 以 `CN100.WideRoomBorders.zip` 逻辑名内嵌 → `ClientLauncher/Launcher/LauncherWideRoom.cs` 解压读取 |

`Tools/EmbeddedResources/CN100.Repairs.zip` 为发行版基线副本；`ClientPatchs/Mods/BuiltInRepairs.zip` 是源码侧真源，当前与发行基线逐字节一致。构建脚本按条目内容哈希比对两者，不一致时以源码侧资源包为准并给出提示。

> `_variants/` 下的 33 个变体目录（927 个文件）被 `ClientLauncher/ModManagement/ActivityRepairSchedule.cs` 与 `BuiltInRepairs.cs` 按固定路径或目录前缀直接引用，属于活动开关与裂缝/美罐等修复的必要数据，**不可删除**。

## 与 MOD 使用指南的关系

`artifacts/MOD使用指南.md`（被 `.gitignore` 忽略，仅作本地参考）定义的是**玩家可导入的作者作品**格式：`pack.json` + 资源子目录，单个 ZIP 至多 12,000 个条目。本目录的两个包与之不同：

- 它们是**启动器构建期内嵌资源**，不是通过「添加 MOD」导入的作品；对应运行期位置是 `客户端/extend/100CN管理/内置修复/` 与启动器内嵌资源，而非 `客户端/extend/100CN管理/作品/`。
- `BuiltInRepairs.zip` 含 12795 个文件，超过指南 12,000 条目上限；且加 `pack.json` 或改写路径会破坏与发行版逐文件 SHA256 比对及 `BuiltInRepairs.cs` 的读取约定。因此**保持原始相对路径、不加 `pack.json`**。
- 后续若要新增玩家可导入的作品 MOD，请单独建立带 `pack.json` 且符合指南限制的目录/压缩包，不要与这两个内嵌资源包混放。

## 更新补丁的操作步骤

1. 解压目标 zip 到临时目录，只修改需要变更的文件，保持原有相对路径与 UTF-8 编码。
2. 重新打包时以原目录为根，条目使用正斜杠相对路径，不添加 `pack.json`、父目录路径或无关文件。
3. 逐条目校验新旧文件 SHA256，确认变更范围符合预期。
4. 执行 `pwsh -NoProfile -File .\build.ps1`，确认启动器构建通过且 `PrepareEmbeddedResources.ps1` 输出核对信息。

PowerShell 重新打包示例（以 `BuiltInRepairs` 为例，在临时解压目录中执行）：

```powershell
$src = '.\BuiltInRepairs'
$dst = '.\ClientPatchs\Mods\BuiltInRepairs.zip'
if (Test-Path -LiteralPath $dst) { Remove-Item -LiteralPath $dst }
[IO.Compression.ZipFile]::CreateFromDirectory(
    (Resolve-Path $src).Path, (Join-Path (Get-Location) $dst),
    [IO.Compression.CompressionLevel]::Optimal, $false, [Text.Encoding]::UTF8)
```

## 放置边界

- **本目录放什么**：面向客户端的补丁资源包、补丁专属源码与说明；每个补丁保持独立，不跨包引用。
- **不放什么**：
  - 登录器本体源码与 MOD 管理框架 → `ClientLauncher/`（`Entry/`、`Solo/`、`Launcher/`、`GmPanel/`、`ModManagement/`、`UI/` 等）
  - 客户端周边工具与制作期辅助工程（C++ 组件、PVF 合并器、物品索引）→ `ClientTools/`
  - 构建期离线 NuGet 包、内嵌资源成品与构建脚本 → `Tools/`
  - 可插拔业务插件源码 → `Plugins/`
  - 编译产物与运行期生成物 → `artifacts/`（已忽略）
- **入库规则**：`.gitignore` 默认忽略 `*.zip`，仅显式放行 `ClientPatchs/Mods/BuiltInRepairs.zip` 与 `ClientPatchs/Mods/WideRoomBorders.zip`；新增资源包需同步添加放行规则。不要提交 `.exe`、`.dll`、`.pdb`、完整 `Script.pvf` 或玩家存档。

相关文档：[项目总说明](../README.md)、[迁移与构建说明](../Docs/Build/MigrationAndBuildGuide.md)。
