#requires -Version 7.2
[CmdletBinding()]
param([ValidateSet('主程序','服务端','启动器','入口','客户端组件','全部')][string]$项目='主程序')
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$false
if(!$IsWindows -or ![Environment]::Is64BitProcess){throw '请使用 Windows x64 的 PowerShell 7。'}
$root=$PSScriptRoot
$env:CN100BuildShell=Join-Path $PSHOME 'pwsh.exe'
# cmd.exe 在超长 PATH 下可能丢失整个变量，导致 vcvars64 找不到 Windows SDK。
if($env:Path.Length -gt 5500){
    $bin=@($PSHOME,"$env:SystemRoot\System32",$env:SystemRoot,"$env:SystemRoot\System32\Wbem","$env:SystemRoot\System32\WindowsPowerShell\v1.0")
    foreach($command in 'dotnet.exe','cl.exe','rc.exe'){
        $tool=Get-Command $command -CommandType Application -ErrorAction SilentlyContinue|Select-Object -First 1
        if($tool){$bin+=Split-Path -Parent $tool.Source}
    }
    $env:Path=($bin|Select-Object -Unique) -join ';'
}
$out=Join-Path $root 'artifacts'
$stage=Join-Path $out '程序\服务端'
$cache=Join-Path $out '缓存'
$art=Join-Path $out '中间件'
$server=Join-Path $root 'Server\DNFServer\DNFServer.csproj'
$launcher=Join-Path $root 'ClientLauncher\Client100Launcher.csproj'
$native=Join-Path $root 'ClientTools\NativeClientComponents\build_shortcuts.cmd'
$entry=Join-Path $root 'ClientLauncher\StartupEntry\LaunchSingle.cs'
$icon=Join-Path $root 'ClientLauncher\Launcher.ico'
$main=$项目 -in '主程序','全部'
foreach($dir in @($stage,$cache,$art,"$cache\tmp")){
    [void][IO.Directory]::CreateDirectory($dir)
}
$env:TEMP=$env:TMP="$cache\tmp"
$env:DOTNET_CLI_HOME="$cache\dotnet"
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_NOLOGO='1'
$env:DOTNET_PROCESSOR_COUNT='5'
$env:NUGET_PACKAGES="$cache\packages"
$env:NUGET_HTTP_CACHE_PATH="$cache\http"
$env:NUGET_PLUGINS_CACHE_PATH="$cache\plugins"
$env:NUGET_SCRATCH="$cache\scratch"
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='1'
$common=@('-c','Release','--nologo','-tl:off','-v:m','--artifacts-path',$art,'--configfile',(Join-Path $root 'NuGet.Config'),'-p:NuGetAudit=false','-p:UseSharedCompilation=false','-m:1')
function Confirm-CompileExit([string]$Part){
    if($LASTEXITCODE -ne 0){throw "$Part 编译失败，退出码 $LASTEXITCODE。"}
}
Push-Location -LiteralPath $root
try{
    if($main -or $项目 -in '服务端','启动器'){
        $sdk=& dotnet.exe --version
        if($LASTEXITCODE -or $sdk -notmatch '^10\.'){throw '需要 .NET 10 SDK x64，建议 10.0.403。'}
        Write-Host "使用 .NET SDK $sdk，离线还原。"
    }
    if($main -or $项目 -eq '服务端'){
        Write-Host '正在编译服务端'
        & dotnet.exe build $server @common '-p:CN100Shortcuts=true' -o "$stage\核心"
        Confirm-CompileExit '服务端'
    }
    if($main -or $项目 -eq '启动器'){
        Write-Host '正在编译启动器和通用 MOD 管理代码'
        & dotnet.exe publish $launcher @common '--self-contained' 'false' '-p:AppHostRelativeDotNet=..\运行库' '-p:AppHostDotNetSearch=AppRelative' "-p:ModBuildRoot=$art\内置" -o "$stage\Launcher"
        Confirm-CompileExit '启动器'
    }
    if($main -or $项目 -eq '入口'){
        Write-Host '正在编译启动单机入口'
        $csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
        if(!(Test-Path -LiteralPath $csc -PathType Leaf)){throw '缺少 Windows 的 .NET Framework 4.x x64 编译器。'}
        & $csc /nologo /target:winexe /codepage:65001 /platform:x64 /optimize+ "/out:$stage\LaunchSingle.exe" "/win32icon:$icon" "$entry"
        Confirm-CompileExit '入口'
    }
    if($项目 -in '客户端组件','全部'){
        Write-Host '正在编译两个可选客户端组件'
        [void][IO.Directory]::CreateDirectory("$art\客户端组件")
        [void][IO.Directory]::CreateDirectory("$out\客户端组件")
        Push-Location -LiteralPath "$art\客户端组件"
        try{
            & $native "$art\客户端组件"
            Confirm-CompileExit '客户端组件'
            foreach($n in 'us100_client.dll','us100_shortcuts.dll'){
                [IO.File]::Copy("$art\客户端组件\$n","$out\客户端组件\$n",$true)
            }
        }finally{Pop-Location}
    }
    Write-Host "编译完成，结果保存在 $out 。"
}finally{Pop-Location}
