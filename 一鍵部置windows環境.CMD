<# :
@echo off
setlocal
chcp 65001 >nul
title DNF100CN Deploy
set "DNF_SELF=%~f0"
set "DNF_ROOT=%~dp0"
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -Command "& ([ScriptBlock]::Create([IO.File]::ReadAllText($env:DNF_SELF,[Text.Encoding]::UTF8)))"
set "rc=%errorlevel%"
echo.
pause
exit /b %rc%
#>
# DNF100CN 一鍵部署（Windows）：檢查環境 → 輸入 IP → 編譯 → 部署並啟動。
# 直接雙擊即可。重新執行就是更新：只換程式，角色存檔（server\state）與設定保留。
# 只使用 Windows 內建的 PowerShell 5.1 語法。部署位置可用環境變數 DNF100_DIR 指定。
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }

$Root = $env:DNF_ROOT
$Dir = $env:DNF100_DIR
if (!$Dir) { $Dir = Join-Path "$env:SystemDrive\" 'DNF100Server' }
$ServerDir = Join-Path $Dir 'server'
$GmDir = Join-Path $Dir 'gm'
$ServerExe = Join-Path $ServerDir 'FreshRoot.exe'
$GmExe = Join-Path $GmDir 'GMWorkbench.exe'
$GamePorts = 5052, 7001, 10019, 20181
$GameRange = '20000-20999'      # 其他頻道從 20000 起依序使用
$GmPort = 18081
$ChannelPort = 18082            # 遊戲服與工作台之間，只綁本機
$SdkUrl = 'https://dotnet.microsoft.com/download/dotnet/10.0'
$Src = Join-Path $Root '02-开发源码\精灵的诗歌\src\FreshRoot\FreshRoot.csproj'
$GmSrc = Join-Path $Root 'GMWorkbench\GMWorkbench.csproj'

function Say([string]$Text) { Write-Host ''; Write-Host $Text -ForegroundColor Cyan }
function Write-Utf8([string]$Path, [string]$Text) {
    [IO.File]::WriteAllText($Path, $Text, (New-Object Text.UTF8Encoding($false)))
}

# ---------- 1. 環境 ----------
function Find-Dotnet {
    $list = @((Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'))
    $cmd = Get-Command dotnet.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd) { $list += $cmd.Source }
    foreach ($exe in $list) {
        if (!(Test-Path -LiteralPath $exe)) { continue }
        $sdk = @(& $exe --list-sdks) -match '^10\.0\.\d+ ' | Select-Object -Last 1
        if ($sdk) { return [pscustomobject]@{ Exe = $exe; Version = ($sdk -split ' ')[0] } }
    }
    return $null
}

# ---------- IP ----------
function Test-IPv4([string]$Ip) {
    if ($Ip -notmatch '^(0|[1-9]\d{0,2})(\.(0|[1-9]\d{0,2})){3}$') { return $false }
    foreach ($part in $Ip.Split('.')) { if ([int]$part -gt 255) { return $false } }
    return $true
}
function Test-ServerIp([string]$Ip) {
    if (!(Test-IPv4 $Ip)) { return '格式不對，請輸入 IPv4，例如 127.0.0.1 或 203.0.113.10。' }
    $first = [int]$Ip.Split('.')[0]
    if ($Ip -ne '127.0.0.1' -and ($first -eq 0 -or $first -eq 127 -or $first -ge 224)) { return '這個 IP 不能用來部署。' }
    return ''
}
function Get-LocalIPv4 {
    Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
        Where-Object { $_.IPAddress -notlike '169.254.*' }
}
function Test-GmIp([string]$Ip) {
    if (!(Test-IPv4 $Ip)) { return '格式不對，請輸入 IPv4，例如 127.0.0.1 或 192.168.1.10。' }
    if ($Ip -eq '127.0.0.1') { return '' }
    if ($Ip -notmatch '^(10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.)') {
        return '工作台沒有密碼，只能用 127.0.0.1 或區網 IP（10.x、172.16-31.x、192.168.x）。'
    }
    if (!(Get-LocalIPv4 | Where-Object { $_.IPAddress -eq $Ip })) { return "這台電腦沒有 $Ip 這個 IP。" }
    return ''
}
function Read-Ip([string]$Prompt, [string]$Check) {
    while ($true) {
        $ip = "$(Read-Host "$Prompt [127.0.0.1]")".Trim()
        if (!$ip) { $ip = '127.0.0.1' }
        $problem = & $Check $ip
        if (!$problem) { return $ip }
        Write-Host $problem -ForegroundColor Yellow
    }
}

# ---------- 執行中的程式 ----------
function Get-Deployed([string]$Exe) {
    Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($Exe)) -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -eq $Exe }
}
function Get-BusyPort {
    $check = @()
    if (!(Get-Deployed $ServerExe)) { $check += $GamePorts + $ChannelPort }
    if (!(Get-Deployed $GmExe)) { $check += $GmPort }
    if (!$check) { return @() }
    @(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue |
        Where-Object { $check -contains $_.LocalPort } | Select-Object -ExpandProperty LocalPort -Unique)
}
function Invoke-Program([string]$Exe, [string]$Arguments) {
    # 不用 -Wait：它會連同背景留下的伺服器一起等。
    $p = Start-Process -FilePath $Exe -ArgumentList $Arguments -WindowStyle Hidden -PassThru
    $null = $p.Handle
    $p.WaitForExit()
    return $p.ExitCode
}
function Stop-Deployed {
    $gm = @(Get-Deployed $GmExe)
    if ($gm) { $gm | Stop-Process -Force; $gm | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue }
    if (Get-Deployed $ServerExe) {
        # 走伺服器自己的停止流程，確保存檔寫完。
        $code = Invoke-Program $ServerExe "stop --root `"$ServerDir`""
        for ($i = 0; $i -lt 20 -and (Get-Deployed $ServerExe); $i++) { Start-Sleep -Milliseconds 500 }
        if ($code -ne 0 -or (Get-Deployed $ServerExe)) { throw '舊的伺服器沒有正常停止，為避免存檔受損先中止。請關閉後再執行。' }
    }
}
function Test-Gm([string]$Ip) {
    try {
        $request = [Net.WebRequest]::Create("http://${Ip}:$GmPort/healthz")
        $request.Proxy = $null; $request.Timeout = 3000
        $response = $request.GetResponse(); $response.Close()
        return $true
    } catch { return $false }
}
function Start-Gm([string]$Ip) {
    if (!(Get-Deployed $GmExe)) { Start-Process -FilePath $GmExe -WorkingDirectory $GmDir -WindowStyle Hidden }
    for ($i = 0; $i -lt 15; $i++) {
        if (Test-Gm $Ip) { return $true }
        Start-Sleep -Seconds 1
    }
    return $false
}

# 需要系統管理員的部分：防火牆與工作台網址授權。伺服器本身不用管理員身分執行。
function Set-Network([string]$ServerIp, [string]$GmIp) {
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $values = "`$ServerIp='$ServerIp';`$GmIp='$GmIp';`$GmPort=$GmPort;`$Sid='$sid';" +
        "`$GamePorts='$(($GamePorts + $GameRange) -join ',')'.Split(',');" +
        "`$Exes=@('$($ServerExe.Replace("'", "''"))','$($GmExe.Replace("'", "''"))')`n"
    $work = $values + @'
$ErrorActionPreference = 'Stop'
Get-NetFirewallRule -Name 'DNF100CN-*' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
# 之前若在 Windows 詢問視窗按過「取消」，會留下封鎖本程式的規則，一併清掉。
foreach ($exe in $Exes) {
    foreach ($filter in @(Get-NetFirewallApplicationFilter -Program $exe -ErrorAction SilentlyContinue)) {
        if (!$filter) { continue }
        foreach ($rule in @(Get-NetFirewallRule -AssociatedNetFirewallApplicationFilter $filter)) {
            if ($rule -and $rule.Direction -eq 'Inbound' -and $rule.Action -eq 'Block') { $rule | Remove-NetFirewallRule }
        }
    }
}
if ($ServerIp -ne '127.0.0.1') {
    New-NetFirewallRule -Name 'DNF100CN-Game' -DisplayName 'DNF100CN 遊戲伺服器' -Direction Inbound -Action Allow -Protocol TCP -LocalPort $GamePorts | Out-Null
}
if ($GmIp -ne '127.0.0.1') {
    New-NetFirewallRule -Name 'DNF100CN-GM-LAN' -DisplayName 'DNF100CN GM 工作台（區網）' -Direction Inbound -Action Allow -Protocol TCP -LocalPort $GmPort -LocalAddress $GmIp -RemoteAddress LocalSubnet | Out-Null
}
$public = '1.0.0.0-9.255.255.255','11.0.0.0-126.255.255.255','128.0.0.0-172.15.255.255','172.32.0.0-192.167.255.255','192.169.0.0-223.255.255.255'
New-NetFirewallRule -Name 'DNF100CN-GM-Block' -DisplayName 'DNF100CN GM 工作台（封鎖外部）' -Direction Inbound -Action Block -Protocol TCP -LocalPort $GmPort -RemoteAddress $public | Out-Null
foreach ($ip in @('127.0.0.1', $GmIp) | Select-Object -Unique) {
    $url = "http://${ip}:$GmPort/"
    & netsh.exe http delete urlacl "url=$url" | Out-Null
    & netsh.exe http add urlacl "url=$url" "sddl=D:(A;;GX;;;$Sid)" | Out-Null
}
'@
    $identity = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if ($identity.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        & ([ScriptBlock]::Create($work))
    } else {
        Write-Host '接下來 Windows 會要求系統管理員權限，用來設定防火牆，請按「是」。'
        # 內容較長，超過提權啟動的參數長度限制，所以寫成暫存檔（5.1 需要 BOM 才認得中文）。
        $file = Join-Path $stage 'network.ps1'
        [IO.File]::WriteAllText($file, $work, (New-Object Text.UTF8Encoding($true)))
        try {
            $p = Start-Process powershell.exe -Verb RunAs -WindowStyle Hidden -PassThru -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$file`""
            $null = $p.Handle
            $p.WaitForExit()
        } catch { throw '沒有取得系統管理員權限，無法設定防火牆，部署中止。' }
        if ($p.ExitCode) { throw '防火牆設定失敗，部署中止。' }
    }
    $need = @('DNF100CN-GM-Block')
    if ($ServerIp -ne '127.0.0.1') { $need += 'DNF100CN-Game' }
    if ($GmIp -ne '127.0.0.1') { $need += 'DNF100CN-GM-LAN' }
    foreach ($name in $need) {
        if (!(Get-NetFirewallRule -Name $name -ErrorAction SilentlyContinue)) { throw "防火牆規則 $name 沒有設定成功，部署中止。" }
    }
}

function Invoke-Publish([string]$Project, [string]$Output, [string]$Name, [string[]]$Extra) {
    Write-Host "編譯$Name..."
    $arguments = @('publish', $Project, '-c', 'Release', '-o', $Output, '--nologo', '-v', 'minimal',
        '-p:NuGetAudit=false', '-p:UseSharedCompilation=false') + $Extra
    & $Dotnet.Exe @arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$Name 編譯失敗，尚未改動已部署的版本。" }
}

$stage = $null
$code = 1
try {
    if (!(Test-Path -LiteralPath $Src) -or !(Test-Path -LiteralPath $GmSrc)) {
        throw '找不到源碼。請先完整解壓，並把這個檔案留在源碼根目錄。'
    }

    Say '[1/4] 檢查編譯環境'
    if (![Environment]::Is64BitOperatingSystem -or [Environment]::OSVersion.Version.Major -lt 10) {
        throw '需要 64 位元的 Windows 10、Windows Server 2016 或更新版本。'
    }
    $Dotnet = Find-Dotnet
    if (!$Dotnet) {
        Write-Host '缺少 .NET 10 SDK，嘗試用 winget 下載安裝...'
        if (Get-Command winget.exe -ErrorAction SilentlyContinue) {
            & winget.exe install --id Microsoft.DotNet.SDK.10 --exact --source winget --accept-package-agreements --accept-source-agreements | Out-Host
        } else {
            Write-Host '這台電腦沒有 winget。' -ForegroundColor Yellow
        }
        $Dotnet = Find-Dotnet
    }
    if (!$Dotnet) {
        throw "仍缺少下列工具，請手動安裝後重新執行：`n  - .NET 10 SDK x64　$SdkUrl"
    }
    $env:DOTNET_ROOT = Split-Path -Parent $Dotnet.Exe
    Write-Host "環境符合，.NET SDK：$($Dotnet.Version)"
    $busy = @(Get-BusyPort)
    if ($busy) { throw "這些埠已被其他程式占用：$($busy -join '、')。請先關閉原本的伺服器再執行。" }

    Say '[2/4] 設定 IP'
    Write-Host '本機 IPv4：'
    Get-LocalIPv4 | ForEach-Object { Write-Host "  $($_.IPAddress)（$($_.InterfaceAlias)）" }
    Write-Host ''
    Write-Host '伺服器 IP 是玩家連線用的位址。只在本機玩填 127.0.0.1；開放外網填對外 IP。'
    $ServerIp = Read-Ip '伺服器 IP' 'Test-ServerIp'
    Write-Host ''
    Write-Host 'GM 工作台沒有密碼，只開放本機與同網段，外部連線會封鎖。'
    $GmIp = Read-Ip 'GM 工作台區網 IP' 'Test-GmIp'

    Say '[3/4] 編譯（第一次約需幾分鐘）'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'; $env:MSBUILDDISABLENODEREUSE = '1'
    $stage = Join-Path ([IO.Path]::GetTempPath()) ('dnf100-' + [Guid]::NewGuid().ToString('N'))
    Push-Location -LiteralPath $Root
    try {
        Invoke-Publish $Src (Join-Path $stage 'server') '伺服器' @('-p:CN100Shortcuts=true')
        Invoke-Publish $GmSrc (Join-Path $stage 'gm') 'GM 工作台' @()
    } finally { Pop-Location }

    Say "[4/4] 部署到 $Dir"
    Stop-Deployed
    $state = Join-Path $ServerDir 'state'
    foreach ($path in $state, (Join-Path $ServerDir 'log'), $GmDir) { $null = [IO.Directory]::CreateDirectory($path) }
    if (Test-Path -LiteralPath (Join-Path $state 'store.json')) {   # 更新前的存檔，只留最近一份
        $backup = Join-Path $Dir 'state-backup'
        if (Test-Path -LiteralPath $backup) { Remove-Item -LiteralPath $backup -Recurse -Force }
        Copy-Item -LiteralPath $state -Destination $backup -Recurse
        Write-Host "更新前存檔已備份到 $backup"
    }
    foreach ($pair in @('server', $ServerDir), @('gm', $GmDir)) {
        Get-ChildItem -LiteralPath (Join-Path $stage $pair[0]) -Force | Where-Object { $_.Name -ne 'config.json' } |
            Copy-Item -Destination $pair[1] -Recurse -Force
    }
    $channel = Join-Path $ServerDir 'channel_info.etc'
    if (!(Test-Path -LiteralPath $channel)) { Copy-Item -LiteralPath (Join-Path $Root '构建支持\部署\channel_info.etc') -Destination $channel }
    $manifest = Join-Path $state 'mod-manifest.json'
    if (!(Test-Path -LiteralPath $manifest)) { Copy-Item -LiteralPath (Join-Path $Root '构建支持\部署\mod-manifest.json') -Destination $manifest }
    $items = Join-Path $ServerDir 'CN100.Items.gz'
    if (!(Test-Path -LiteralPath $items)) { Copy-Item -LiteralPath (Join-Path $Root '构建支持\内嵌资源\CN100.Items.gz') -Destination $items }

    $configPath = Join-Path $ServerDir 'config.json'
    if (Test-Path -LiteralPath $configPath) {
        $config = [IO.File]::ReadAllText($configPath) | ConvertFrom-Json
        $config | Add-Member -NotePropertyName PublicAddress -NotePropertyValue $ServerIp -Force
    } else { $config = [pscustomobject]@{ PublicAddress = $ServerIp } }
    Write-Utf8 $configPath ($config | ConvertTo-Json -Depth 10)
    Write-Utf8 (Join-Path $GmDir 'config.json') ([pscustomobject]@{ GameRoot = $ServerDir; Port = $GmPort; Bind = $GmIp } | ConvertTo-Json)

    $startCmd = Join-Path $Dir '啟動伺服器.cmd'
    $stopCmd = Join-Path $Dir '停止伺服器.cmd'
    Write-Utf8 $startCmd (@('@echo off', "set `"DOTNET_ROOT=$env:DOTNET_ROOT`"", 'set "DNF_GM_HTTP=1"',
        '"%~dp0server\FreshRoot.exe" start --root "%~dp0server"', 'if errorlevel 1 (echo Start failed, see server\log & pause & exit /b 1)',
        'powershell -NoProfile -Command "Start-Process -FilePath ''%~dp0gm\GMWorkbench.exe'' -WorkingDirectory ''%~dp0gm'' -WindowStyle Hidden"',
        'echo OK', 'timeout /t 3 >nul', '') -join "`r`n")
    Write-Utf8 $stopCmd (@('@echo off',
        'powershell -NoProfile -Command "Get-Process GMWorkbench -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq ''%~dp0gm\GMWorkbench.exe'' } | Stop-Process -Force"',
        '"%~dp0server\FreshRoot.exe" stop --root "%~dp0server"', 'if errorlevel 1 (echo Stop failed or not running & pause & exit /b 1)',
        'echo OK', 'timeout /t 3 >nul', '') -join "`r`n")

    Set-Network $ServerIp $GmIp

    # GM 工作台靠這個本機通道即時保存；Windows 版伺服器預設不開。
    $env:DNF_GM_HTTP = '1'
    Write-Host '啟動伺服器...'
    if ((Invoke-Program $ServerExe "start --root `"$ServerDir`"") -ne 0) {
        throw "伺服器沒有正常啟動，請看 $(Join-Path $ServerDir 'log')。"
    }
    if (!(Start-Gm $GmIp)) { throw "伺服器已啟動，但 GM 工作台打不開（http://${GmIp}:$GmPort）。" }

    $usage = @"
伺服器 IP：$ServerIp
GM 工作台：http://${GmIp}:$GmPort
部署位置：$Dir

【簡單使用說明】
1. 執行源碼根目錄的「一鍵編譯明文登入器.cmd」，伺服器 IP 填 $ServerIp，把產生的登入器發給玩家。
2. 在登入器註冊帳號，或在 GM 工作台「快速建立帳號」。
3. GM 工作台沒有密碼，只有本機與同網段能開，不要在路由器轉發 $GmPort。
4. 電腦重開後執行部署位置的「啟動伺服器.cmd」；關機前先執行「停止伺服器.cmd」。
5. 角色存檔在 server\state，請定期備份。重新執行本檔就是更新，存檔會保留。
"@
    if ($ServerIp -ne '127.0.0.1') {
        $usage += "`n6. 外網連線：路由器或雲端安全群組要放行 TCP $($GamePorts -join '、') 與 $GameRange。"
    }
    Write-Host ''
    Write-Host '════════ 已部署成功 ════════' -ForegroundColor Green
    Write-Host $usage
    $code = 0
    try {
        Add-Type -AssemblyName System.Windows.Forms
        $null = [Windows.Forms.MessageBox]::Show($usage, '已部署成功', 'OK', 'Information')
    } catch { }     # 沒有桌面的環境只顯示文字
} catch {
    Write-Host ''
    Write-Host "[失敗] $($_.Exception.Message)" -ForegroundColor Red
} finally {
    if ($stage -and (Test-Path -LiteralPath $stage)) { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
}
exit $code
