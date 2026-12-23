# 迁移与构建说明

本文件记录从 `DNF100CN-Perfect`（100CN 典藏单机版 1.0 修复源码）迁移至本仓库后的目录映射、英文命名对照、构建入口与已知边界；2026-12-23 已在此映射基础上同步 1.1 定版修复源码（20261223-070004），新增 UI 文件英文化为 `GmConsole.js` / `GmActivities.js` / `QuestNames.js`，服务端与启动器版本升至 1.1，B 版独有功能与公会模型保留。

## 构建环境

- Windows x64
- .NET 10 SDK x64（`global.json` 指定 10.0.100，rollForward latestFeature；本机已验证 10.0.401）
- PowerShell 7.2+（本机已验证 7.7.0）
- 离线 NuGet 源：`Tools/NuGetOfflinePackages/`（Npgsql 9.0.3、Microsoft.Web.WebView2 1.0.3179.45、Microsoft.Extensions.Logging.Abstractions 8.0.2、Microsoft.Extensions.DependencyInjection.Abstractions 8.0.2）

## 构建命令

在仓库根目录执行：

```powershell
pwsh -NoProfile -File .\build.ps1
# 或双击 Build.cmd
```

可指定目标：

```powershell
pwsh -NoProfile -File .\build.ps1 -项目 服务端
pwsh -NoProfile -File .\build.ps1 -项目 启动器
pwsh -NoProfile -File .\build.ps1 -项目 入口
pwsh -NoProfile -File .\build.ps1 -项目 客户端组件   # 需 VS 2022 C++ x64 工具与 Windows SDK
pwsh -NoProfile -File .\build.ps1 -项目 全部
```

默认目标「主程序」编译服务端、启动器与独立启动入口。编译输出统一位于 `artifacts/`（已被 `.gitignore` 忽略）：

- `artifacts/程序/服务端/核心/FreshRoot.dll`：服务端主程序
- `artifacts/程序/服务端/Launcher/`：启动器发布目录
- `artifacts/程序/服务端/LaunchSingle.exe`：.NET Framework 4.x 启动入口
- `artifacts/内置/`：启动器内嵌资源（`CN100.ModRuntime.zip`、`CN100.Repairs.zip`、`CN100.Items.gz`）

解决方案入口位于 `Server/S9A4.slnx`（包含服务端与启动器两个项目），服务端独立入口为 `Server/DNFServer/DNFServer.slnx`。

## 原项目 → 新项目路径映射

| 原路径（DNF100CN-Perfect） | 新路径 | 说明 |
| --- | --- | --- |
| `02-开发源码/精灵的诗歌/src/FreshRoot/*.cs` | `Server/DNFServer/` 各分层目录 | 747 个 C# 文件按主类职责归类，命名空间保持 `FreshRoot` |
| `02-开发源码/精灵的诗歌/src/FreshRoot/*.json*` | `Server/DNFServer/Resources/` | 74 个静态资源表，嵌入式逻辑名保持 `FreshRoot.<文件名>` |
| `02-开发源码/精灵的诗歌/服务端规则/ModRules.cs` | `Server/DNFServer/Resources/ModRules.cs` | 服务端专用规则，与合并器版本分离 |
| `02-开发源码/100CN启动器/*.cs` | `ClientLauncher/{Entry,Solo,Launcher,GmPanel}/`；`Program.cs` 保留在根 | 启动器本体源码按模块拆分 |
| `02-开发源码/100CN启动器/界面/` | `ClientLauncher/UI/` | 运行期按相对路径读取，代码中已同步更新 |
| `02-开发源码/100CN启动器/内置修复/` | `ClientPatchs/Mods/BuiltInRepairs.zip` | 12881 份修复数据（1.1 新增 86、更新 1），按原相对路径打包，减少入库文件数 |
| `02-开发源码/100CN启动器/100CN启动器.csproj` | `ClientLauncher/Client100Launcher.csproj` | 移除外部索引重建与重复打包目标，统一由 `Directory.Build.targets` 驱动 |
| `02-开发源码/MOD管理核心/*.cs` | `ClientLauncher/ModManagement/` | 直接编入启动器的 15 个通用 MOD 管理源码 |
| `02-开发源码/MOD管理核心/PVF合并/` | `ClientTools/PvfMerge/` | 制作期辅助工程，依赖外部 PVF-Utility |
| `02-开发源码/MOD管理核心/物品检索/` | `ClientTools/ItemCatalog/` | 制作期辅助工程，依赖外部 PVF-Utility |
| `02-开发源码/客户端组件/native/client_runtime/` | `ClientTools/NativeClientComponents/` | 两个 C++ 客户端组件源码 |
| `02-开发源码/独立运行/启动单机.cs` | `ClientLauncher/StartupEntry/LaunchSingle.cs` | 独立 .NET Framework 入口，已从启动器项目排除 |
| `03-MOD开发/作品/真宽屏/房间补边/` | `ClientPatchs/Mods/WideRoomBorders.zip` | 启动器内嵌的两份补边动画，打包存放 |
| `构建支持/离线包/`、`内嵌资源/`、`准备内置.ps1` | `Tools/` 下对应子目录 | 构建依赖与脚本 |
| `发行对照/`、`编译说明.txt`、`源码校验.csv`、原 `README.md` | `Docs/` 下对应英文子目录 | 参考资料 |

## 英文命名对照

所有当前项目中的中文目录与文件名均已改为英文，并同步更新代码与配置引用：

| 原中文名称 | 英文名称 |
| --- | --- |
| `一键编译.cmd` | `Build.cmd` |
| `准备内置.ps1` | `Tools/BuildScripts/PrepareEmbeddedResources.ps1` |
| `启动器.ico` / `活动周期.json` | `ClientLauncher/Launcher.ico` / `ActivityPeriods.json` |
| `启动单机.cs` | `ClientLauncher/StartupEntry/LaunchSingle.cs` |
| `界面/` | `ClientLauncher/UI/` |
| `启动器.html` / `启动器.html` 引用 | `UI/Launcher.html` |
| `GM管理.html` / `GM管理.js` / `GM操作.js` / `GM拓展.css` | `UI/GmPanel.html` / `GmPanel.js` / `GmOperations.js` / `GmExtension.css` |
| `MOD管理.js` | `UI/ModManagement.js` |
| `构建合并器.ps1` / `打包通用组件.ps1` | `ClientTools/PvfMerge/BuildMerger.ps1` / `PackageCommonComponents.ps1` |
| `生成索引.ps1` | `ClientTools/ItemCatalog/GenerateCatalogIndex.ps1` |
| `Docs/构建/` / `Docs/发行对照/` / `Docs/参考/` | `Docs/Build/` / `ReleaseComparison/` / `Reference/` |
| `迁移与构建说明.md` / `原版编译说明.txt` | `Docs/Build/MigrationAndBuildGuide.md` / `OriginalBuildInstructions.txt` |
| `1.0增量修复.txt` / `9项发行文件.csv` 等 7 份核对表 | `Docs/ReleaseComparison/` 下对应英文文件名 |
| `1.1增量修复.txt` / `1.1增量文件.csv` / `本次修复源文件.csv` | `Docs/ReleaseComparison/1.1-IncrementalFixes.txt` / `1.1-IncrementalFiles.csv` / `1.1-SourceFileChanges.csv` |

> `ClientLauncher/UI/` 中的 HTML 仍引用部分发行包提供的中文资源文件名（如 `共用.css`、`启动器.css`、`冒险工具.js` 等），这些文件不在源码仓库中、也未重命名，以保持与发行包资源一致；实际存在的 6 个页面文件及其引用均已英文化。

## 构建入口优化点

1. **统一入口位置**：`Server/S9A4.slnx` 集中引用服务端与启动器；根目录的 `Directory.Build.props`、`Directory.Build.targets`、`build.ps1`、`Build.cmd` 集中管理离线源、缓存路径、内嵌资源准备与分目标构建。原 `Directory.Build.targets` 跨目录替换 `ModRules.cs` 的技巧改为物理分离，两份规则各自独立。
2. **服务端分层与构建解耦**：747 个源码按 `Application`、`Infrastructure`、`Network`、`Persistence`、`GmWeb`、`GameWorld`、`Resources`、`Game/`（`GameServer`、`Activities03`、`Systems`）归类；`DNFServer.csproj` 用通配符与统一逻辑名声明嵌入式资源，同时保留 `FreshRoot` 程序集名与 `CN100Shortcuts` 条件编译。
3. **启动器模块化与构建简化**：`ClientLauncher` 根目录仅保留入口与构建入口文件，源码按 `Entry`、`Solo`、`Launcher`、`GmPanel`、`ModManagement`、`UI`、`StartupEntry` 拆分；移除原启动器项目中依赖外部 PVF-Utility 的索引重建与重复打包目标，改由 `Tools/BuildScripts/PrepareEmbeddedResources.ps1` 按条目内容哈希核对并同步 `ClientPatchs/Mods/BuiltInRepairs.zip`；宽屏补边以 `CN100.WideRoomBorders.zip` 逻辑名内嵌，由 `LauncherWideRoom.cs` 解压读取。
4. **独立入口隔离**：`ClientLauncher/Client100Launcher.csproj` 显式排除 `StartupEntry/**`，避免 .NET Framework 入口的程序集特性与启动器自动生成的 `AssemblyInfo` 冲突。
5. **串行与分析器保护**：`Directory.Build.props` 设置 `BuildInParallel=false`，`build.ps1` 以 `-m:1`、`-p:UseSharedCompilation=false` 分目标顺序编译；`DNFServer.csproj` 设置 `EnableNETAnalyzers=false`、`RunAnalyzersDuringBuild=false`。服务端是单一大型编译单元（747 个源码文件），Roslyn 5.9 的 `AnalyzerDriver` / `NullableWalker` 在大型初始化器上偶发 CLR 内部错误，串行 + 关闭内置分析器可稳定全量编译。

## 已知边界与待办

- **运行数据不包含**：`Script.pvf`、`sk.dat`、`DNF.exe`、完整客户端与运行库、账号/存档数据库均不在仓库中；服务端运行布局为程序旁 `Data/Pvf/Script.pvf`，详见 `Server/DNFServer/Data/Pvf/README.md`。
- **GM 归属**：GM 能力保留在启动器（`ClientLauncher/GmPanel/`、`ClientLauncher/UI/`）和服务端（`Server/DNFServer/GmWeb/`），不设独立 GM 目录。
- **数据库**：原服务端使用 PostgreSQL（Npgsql），未包含 SQLite schema；已移除预留的 `Sqlite/` 目录。
- **制作期辅助工程**：`ClientTools/PvfMerge/` 与 `ClientTools/ItemCatalog/` 依赖外部 `PVF-Utility-60-115-重建版`，不参与常规主程序构建；可通过 `-p:Tool=<路径>` 指定外部工具目录。
- **C++ 客户端组件**：需 Visual Studio 2022 Build Tools（C++ x64）与 Windows SDK，仅 `-项目 客户端组件` 或 `-项目 全部` 时编译。
