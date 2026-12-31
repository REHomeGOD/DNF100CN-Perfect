<# :
@echo off
setlocal
chcp 65001 >nul
title DNF100 Launcher Build
set "DNF_SELF=%~f0"
set "DNF_ROOT=%~dp0"
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -Command "& ([ScriptBlock]::Create([IO.File]::ReadAllText($env:DNF_SELF,[Text.Encoding]::UTF8)))"
set "rc=%errorlevel%"
echo.
pause
exit /b %rc%
#>
# DNF100 登入器一鍵編譯（Windows）：檢查環境 → 輸入伺服器 IP → 編譯插件與登入器 → 打包。
# 直接雙擊即可。IP 只寫進暫存副本，不會改到倉庫裡的源碼。
# 只使用 Windows 內建的 PowerShell 5.1 語法。
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }

$Root = $env:DNF_ROOT
$Src = Join-Path $Root '02-开发源码\DNF100-Launcher'
$Out = Join-Path $Root '构建输出\DNF100-Launcher'
$SdkUrl = 'https://dotnet.microsoft.com/download/dotnet/10.0'
$CxxId = 'MartinStorsjo.LLVM-MinGW.UCRT'
$CxxUrl = 'https://github.com/mstorsjo/llvm-mingw/releases'
$CxxName = 'x86_64-w64-mingw32-clang++.exe'

function Say([string]$Text) { Write-Host ''; Write-Host $Text -ForegroundColor Cyan }

function Find-Dotnet {
    $list = @((Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'))
    $cmd = Get-Command dotnet.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd) { $list += $cmd.Source }
    foreach ($exe in $list) {
        if ((Test-Path -LiteralPath $exe) -and (@(& $exe --list-sdks) -match '^10\.0\.\d+ ')) { return $exe }
    }
    return ''
}
function Find-Cxx {
    $cmd = Get-Command $CxxName -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd) { return $cmd.Source }
    # winget 裝完後，這個視窗的 PATH 還沒更新，直接到安裝位置找。
    foreach ($base in $env:LOCALAPPDATA, $env:ProgramFiles) {
        if (!$base) { continue }
        $packages = Join-Path $base $(if ($base -eq $env:LOCALAPPDATA) { 'Microsoft\WinGet\Packages' } else { 'WinGet\Packages' })
        if (!(Test-Path -LiteralPath $packages)) { continue }
        $found = Get-ChildItem -LiteralPath $packages -Directory -Filter "$CxxId*" | Get-ChildItem -Directory |
            ForEach-Object { Join-Path $_.FullName "bin\$CxxName" } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -Last 1
        if ($found) { return $found }
    }
    return ''
}
function Install-Tool([string]$Name, [string]$Id) {
    Write-Host "缺少 $Name，嘗試用 winget 下載安裝..."
    if (Get-Command winget.exe -ErrorAction SilentlyContinue) {
        & winget.exe install --id $Id --exact --source winget --accept-package-agreements --accept-source-agreements | Out-Host
    } else { Write-Host '這台電腦沒有 winget。' -ForegroundColor Yellow }
}
function Test-Server([string]$Text) {
    if ($Text -match '^[0-9.]+$') {
        if ($Text -notmatch '^(0|[1-9]\d{0,2})(\.(0|[1-9]\d{0,2})){3}$') { return $false }
        foreach ($part in $Text.Split('.')) { if ([int]$part -gt 255) { return $false } }
        return $Text -ne '0.0.0.0'
    }
    return $Text -match '^(?=.{1,253}$)([A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z]([A-Za-z0-9-]{0,61}[A-Za-z0-9])$'
}
function Invoke-Cxx([string]$Name, [string[]]$Arguments) {
    Write-Host "編譯 $Name..."
    & $Cxx -O2 -static -o $Name @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$Name 編譯失敗。" }
}

$work = $null
$code = 1
try {
    if (!(Test-Path -LiteralPath (Join-Path $Src 'DNF100-Launcher.csproj'))) {
        throw '找不到登入器源碼。請先完整解壓，並把這個檔案留在源碼根目錄。'
    }

    Say '[1/4] 檢查編譯環境'
    if (![Environment]::Is64BitOperatingSystem -or [Environment]::OSVersion.Version.Major -lt 10) {
        throw '需要 64 位元的 Windows 10 或更新版本。'
    }
    $Dotnet = Find-Dotnet
    if (!$Dotnet) { Install-Tool '.NET 10 SDK' 'Microsoft.DotNet.SDK.10'; $Dotnet = Find-Dotnet }
    $Cxx = Find-Cxx
    if (!$Cxx) { Install-Tool 'LLVM-MinGW（編譯插件用的 C++ 工具）' $CxxId; $Cxx = Find-Cxx }
    $missing = @()
    if (!$Dotnet) { $missing += "  - .NET 10 SDK x64　$SdkUrl" }
    if (!$Cxx) { $missing += "  - LLVM-MinGW（下載 ucrt-x86_64.zip，解壓後把 bin 加入 PATH）　$CxxUrl" }
    if ($missing) { throw "仍缺少下列工具，請手動安裝後重新執行：`n$($missing -join "`n")" }
    Write-Host '環境符合。'

    Say '[2/4] 設定伺服器'
    Write-Host '登入器會連到這個位址，要和部署伺服器時填的伺服器 IP 相同，也可以填網域。'
    while ($true) {
        $server = "$(Read-Host '伺服器 IP [127.0.0.1]')".Trim()
        if (!$server) { $server = '127.0.0.1' }
        if (Test-Server $server) { break }
        Write-Host '格式不對，請輸入 IPv4 或網域，例如 127.0.0.1、203.0.113.10、game.example.com。' -ForegroundColor Yellow
    }

    Say '[3/4] 編譯（第一次要下載元件，約需幾分鐘）'
    $work = Join-Path ([IO.Path]::GetTempPath()) ('dnf100-launcher-' + [Guid]::NewGuid().ToString('N'))
    $null = [IO.Directory]::CreateDirectory($work)
    Get-ChildItem -LiteralPath $Src -Force |
        Where-Object { @('bin', 'obj', 'out') -notcontains $_.Name -and @('.dll', '.exe') -notcontains $_.Extension } |
        Copy-Item -Destination $work -Recurse
    $form = Join-Path $work 'MainForm.cs'
    $text = [IO.File]::ReadAllText($form)
    $pattern = '(?<=DefaultServerIp = ")[^"]*(?=";)'
    if ([regex]::Matches($text, $pattern).Count -ne 1) { throw 'MainForm.cs 裡找不到 DefaultServerIp，無法寫入伺服器位址。' }
    [IO.File]::WriteAllText($form, [regex]::Replace($text, $pattern, $server), (New-Object Text.UTF8Encoding($false)))

    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'; $env:MSBUILDDISABLENODEREUSE = '1'
    Push-Location -LiteralPath $work
    try {
        $common = @('-std=c++17', '-fms-extensions', '-municode', '-DUNICODE', '-D_UNICODE', '-Wno-sync-alignment')
        Invoke-Cxx 'DnfIme.dll' ($common + @('-shared', 'plugins/DnfIme/DnfIme.cpp', '-limm32', '-luser32'))
        Invoke-Cxx 'DnfRapid.dll' ($common + @('-shared', 'plugins/DnfRapid/DnfRapid.cpp', 'plugins/DnfRapid/RapidInputHelper.cpp', '-limm32', '-luser32', '-lgdi32'))
        Invoke-Cxx 'DnfNoWeb.dll' ($common + @('-shared', 'plugins/DnfNoWeb/DnfNoWeb.cpp', '-luser32'))
        Invoke-Cxx 'DnfVending.dll' ($common + @('-shared', 'plugins/DnfVending/DnfVending.cpp', '-luser32'))
        Invoke-Cxx 'DnfAntonRaid.dll' ($common + @('-shared', 'plugins/DnfAntonRaid/DnfAntonRaid.cpp', '-luser32'))
        Invoke-Cxx 'RapidInputHelper.exe' ($common + @('plugins/DnfRapid/RapidInputHelper.cpp', '-luser32', '-Wl,--subsystem,windows'))
        Invoke-Cxx 'DnfCompanion.dll' @('-shared', '-Wl,--image-base,0x202600000', 'plugins/DnfCompanion/DnfCompanion.cpp', 'plugins/DnfCompanion/DnfCompanion.def')
        Write-Host '編譯登入器...'
        & $Dotnet publish DNF100-Launcher.csproj -c Release -r win-x64 --self-contained true --nologo -v minimal -o publish `
            --source https://api.nuget.org/v3/index.json -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:UseSharedCompilation=false | Out-Host
        if ($LASTEXITCODE -ne 0) { throw '登入器編譯失敗。若是下載元件失敗，請確認網路後再試。' }
    } finally { Pop-Location }

    Say '[4/4] 整理成品'
    $debug = Join-Path $Out 'DnfDebug'
    if (Test-Path -LiteralPath $Out) {
        try { Remove-Item -LiteralPath $Out -Recurse -Force } catch { throw "無法更新 $Out，請先關閉正在執行的登入器。" }
    }
    $null = [IO.Directory]::CreateDirectory($debug)
    Copy-Item -LiteralPath (Join-Path $work 'publish/DNF100-Launcher.exe') -Destination $Out
    foreach ($name in '使用說明.txt', '插件說明.txt') { Copy-Item -LiteralPath (Join-Path $work $name) -Destination $Out }
    foreach ($name in 'DnfIme.dll', 'DnfRapid.dll', 'DnfNoWeb.dll', 'DnfVending.dll', 'DnfAntonRaid.dll', 'DnfCompanion.dll', 'RapidInputHelper.exe', 'plugins/DnfRapid/dnfrapid.ini') {
        Copy-Item -LiteralPath (Join-Path $work $name) -Destination $debug
    }
    $zip = "$Out.zip"
    Compress-Archive -LiteralPath $Out -DestinationPath $zip -Force

    $usage = @"
伺服器：$server
成品資料夾：$Out
給玩家的壓縮檔：$zip

【簡單使用說明】
1. 把壓縮檔裡的 DNF100-Launcher.exe 和 DnfDebug 資料夾放到 DNF.exe 旁邊。
2. 開啟登入器，先註冊帳號，再按「啟動遊戲」。
3. 伺服器 IP 有變時，重新執行本檔再發給玩家。
"@
    Write-Host ''
    Write-Host '════════ 登入器編譯成功 ════════' -ForegroundColor Green
    Write-Host $usage
    $code = 0
    try {
        Add-Type -AssemblyName System.Windows.Forms
        $null = [Windows.Forms.MessageBox]::Show($usage, '登入器編譯成功', 'OK', 'Information')
        Start-Process explorer.exe "/select,`"$zip`""
    } catch { }     # 沒有桌面的環境只顯示文字
} catch {
    Write-Host ''
    Write-Host "[失敗] $($_.Exception.Message)" -ForegroundColor Red
} finally {
    if ($work -and (Test-Path -LiteralPath $work)) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
}
exit $code
