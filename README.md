源碼來自貼吧"甘之克少"分享的100CN 典藏单机版 我只是上傳倉庫方便整理

# 100CN 典藏单机版 1.0 修复源码（GitHub 整理版）

本倉庫內容來自 NAS `ISO/DNF100/100CN典藏单机版-1.0修复源码`，已去掉外層包裝資料夾，
並**排除**遊戲客戶端與 PVF 等專有執行檔。原始目錄 `ISO/DNF100` 未被修改。

作者原本的編譯說明請看 [`编译说明.txt`](编译说明.txt)。

## 目錄結構

```
.
├── 一键编译.cmd              雙擊即可編譯（呼叫 build.ps1）
├── build.ps1                 主要建置腳本（Windows x64、PowerShell 7.2+、.NET 10 SDK）
├── Directory.Build.props     全域建置設定（NuGet 設定檔位置、快取路徑）
├── Directory.Build.targets   服務端 / 合併器的 ModRules.cs 分流、啟動器內嵌資源準備
├── NuGet.Config              只使用本機離線 NuGet 來源「构建支持\离线包」
├── global.json               指定 .NET SDK 10.0.100（latestFeature）
├── .gitignore
├── 编译说明.txt              作者原始編譯說明
├── 源码校验.csv              作者提供的全部檔案 SHA256 清單
├── 02-开发源码/
│   ├── 100CN启动器/          啟動器（net10.0-windows，WinForms + WebView2）
│   │   ├── 界面/             啟動器、GM、MOD 管理頁面
│   │   └── 内置修复/         本版內建修復資料（PVF 片段）
│   ├── MOD管理核心/          MOD 管理、PVF合并、物品检索 子工程
│   ├── 客户端组件/native/    兩個 C++ 客戶端元件原始碼（us100_client / us100_shortcuts）
│   ├── 独立运行/启动单机.cs  單機啟動入口（.NET Framework 4.x csc）
│   └── 精灵的诗歌/
│       ├── src/FreshRoot/    服務端（net10.0）
│       └── 服务端规则/       服務端實際編入的 ModRules.cs
├── 03-MOD开发/               啟動器直接嵌入的兩份房間補邊動畫
├── 发行对照/                 發行差異與核對表
└── 构建支持/
    ├── 内嵌资源/             CN100.ModRuntime.zip、CN100.Repairs.zip、CN100.Items.gz（建置必要）
    ├── 离线包/               4 個 NuGet 離線套件（建置必要）
    └── 准备内置.ps1
```

> 請**不要**單獨移動 `FreshRoot` 或啟動器專案資料夾；根目錄的建置檔負責選擇版本與相依關係。
> 目錄內部相對路徑都維持作者原樣。

## 編譯

需求：Windows x64、.NET 10 SDK x64、PowerShell 7.2+。

```powershell
pwsh -NoProfile -File .\build.ps1
# 或雙擊 一键编译.cmd
```

編譯結果在 `构建输出\程序\服务端`。編譯 C++ 客戶端元件（`-项目 全部`）另外需要
Visual Studio 2022 Build Tools 的 C++ x64 工具與 Windows SDK。

## 未包含在倉庫內的執行檔（請自行在本機放置）

以下檔案**不會**上傳 GitHub：`Script.pvf`、`sk.dat`、`DNF.exe` 屬於遊戲客戶端 / PVF 專有檔案，
且 `Script.pvf`（約 294 MB）與 `DNF.exe`（約 185 MB）超過 GitHub 單檔 100 MB 上限。
它們原本放在 NAS 的 `ISO/DNF100/pvf/`。

- 本源碼包本身**不含**遊戲客戶端，編譯也不需要這些檔案。
- 要在遊戲裡驗證時，請另外準備 1.0 測試用的完整遊戲副本，保留原本的
  `服务端\运行库`、`服务端\单机通信` 與 `客户端`，再把編譯輸出依
  `发行对照\9项发行文件.csv` 的相對路徑覆蓋進去。
- `Script.pvf`、`sk.dat`、`DNF.exe` 放在該遊戲副本的 `客户端` 目錄（與原本 1.0 發行版相同位置），
  **不要**放進這個原始碼倉庫資料夾。若仍放進來，`.gitignore` 也會自動忽略 `*.pvf`、`sk.dat`、`dnf.exe`。

## 上傳到 GitHub

在本資料夾開啟終端機（建議先安裝 [Git](https://git-scm.com/)）：

```bash
git init
git add .
git commit -m "100CN 典藏单机版 1.0 修复源码"
git branch -M main
git remote add origin https://github.com/<你的帳號>/<倉庫名稱>.git
git push -u origin main
```

上傳前可確認沒有誤加入大型或專有檔案：

```bash
git status --ignored
git ls-files | grep -iE '\.(pvf|exe|dll)$|sk\.dat'   # 應只看到倉庫內原本的建置資源（若有）
```
