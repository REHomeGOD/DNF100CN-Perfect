#requires -Version 7.2
param([Parameter(Mandatory)][string]$Output)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$cache=Join-Path (Split-Path -Parent $PSScriptRoot) 'EmbeddedResources'
$src=Join-Path $root 'ClientPatchs\Mods\BuiltInRepairs.zip'
$dest=[IO.Directory]::CreateDirectory($Output).FullName
if($dest -eq [IO.Path]::GetFullPath($cache)){throw '构建输出不能指向原始资源。'}
if(!(Test-Path -LiteralPath $src -PathType Leaf)){throw "缺少内置修复资源包：$src"}
function Get-InputStreamHash([IO.Stream]$Stream){
    try{return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($Stream))}
    finally{$Stream.Dispose()}
}
function Copy-BuildResource([string]$Name){
    $a=Join-Path $cache $Name
    $b=Join-Path $dest $Name
    if(!(Test-Path -LiteralPath $b) -or (Get-FileHash -LiteralPath $a).Hash -ne (Get-FileHash -LiteralPath $b).Hash){
        [IO.File]::Copy($a,$b,$true)
    }
}
function Test-SameRepairZip([string]$Path,[string]$Reference){
    if(!(Test-Path -LiteralPath $Path -PathType Leaf) -or !(Test-Path -LiteralPath $Reference -PathType Leaf)){return $false}
    $a=[IO.Compression.ZipFile]::OpenRead($Path)
    $b=[IO.Compression.ZipFile]::OpenRead($Reference)
    try{
        $map=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
        foreach($e in $b.Entries){
            if(!$e.Name){continue}
            $map[$e.FullName.Replace('\','/')]=Get-InputStreamHash $e.Open()
        }
        $count=0
        foreach($e in $a.Entries){
            if(!$e.Name){continue}
            $k=$e.FullName.Replace('\','/')
            if(!$map.ContainsKey($k) -or $map[$k] -ne (Get-InputStreamHash $e.Open())){return $false}
            $count++
        }
        return ($count -eq $map.Count)
    }finally{$a.Dispose();$b.Dispose()}
}
Copy-BuildResource 'CN100.Items.gz'
Copy-BuildResource 'CN100.ModRuntime.zip'
$zip='CN100.Repairs.zip'
$target=Join-Path $dest $zip
$baseline=Join-Path $cache $zip
$sameBaseline=Test-SameRepairZip $src $baseline
if(!$sameBaseline){
    Write-Host '提示：ClientPatchs/Mods/BuiltInRepairs.zip 内容与发行基线不同，以源码侧资源包为准。'
}
if(!(Test-SameRepairZip $target $src)){
    [IO.File]::Copy($src,$target,$true)
    Write-Host "已同步内置修复资源包（与发行基线一致：$sameBaseline）。"
}else{
    Write-Host "内置修复资源包已核对一致（与发行基线一致：$sameBaseline）。"
}
