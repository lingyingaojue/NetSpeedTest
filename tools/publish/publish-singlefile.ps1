#requires -Version 5.1
<#
.SYNOPSIS
    发布 NetSpeedTest 单文件自包含版本。
.DESCRIPTION
    发布到仓库根目录的 dist\，产物必须是单个 NetSpeedTest.exe（无 dll/pdb/json），
    校验大小与文件版本，生成 NetSpeedTest.exe.sha256 和中文使用说明。
    仅从独立暂存目录更新 exe、校验文件和使用说明，不清空 dist 中的便携数据或其他发布文件。
.EXAMPLE
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\publish\publish-singlefile.ps1
#>
[CmdletBinding()]
param(
    [ValidateSet('win-x64')]
    [string]$Runtime = 'win-x64',

    [string]$Output = ''
)

$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not (Test-Path (Join-Path $repo 'NetSpeedTest.sln'))) {
    throw "找不到仓库根目录（NetSpeedTest.sln）：$repo"
}

if ([string]::IsNullOrWhiteSpace($Output)) {
    $Output = Join-Path $repo 'dist'
}
$Output = [System.IO.Path]::GetFullPath($Output)
$repoFull = [System.IO.Path]::GetFullPath($repo).TrimEnd('\') + '\'
if (-not $Output.StartsWith($repoFull, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "输出目录必须位于仓库内：$Output"
}
if (-not ($Output.TrimEnd('\').Split('\')[-1] -ieq 'dist')) {
    throw "输出目录必须以 dist 结尾：$Output"
}

$project = Join-Path $repo 'src\NetSpeedTest\NetSpeedTest.csproj'
if (-not (Test-Path $project)) { throw "找不到项目文件：$project" }

# 磁盘空间：至少 5 GB 可用
$root = [System.IO.Path]::GetPathRoot($Output)
$fs = Get-PSDrive -Name $root.Substring(0, 1) -ErrorAction SilentlyContinue
if ($fs -and ($fs.Free -lt 5GB)) {
    throw ("磁盘可用空间不足 5 GB（当前约 {0:N1} GB）" -f ($fs.Free / 1GB))
}

# 暂存目录与目标同盘；即使发布或校验失败，也不碰旧版本和用户的便携数据。
$stage = Join-Path $repo ('.dsh-dev\publish-single-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage -Force | Out-Null
try {

Write-Host "开始发布单文件版（$Runtime）..." -ForegroundColor Cyan
$publishArgs = @(
    'publish', $project,
    '-c', 'Release',
    '-r', $Runtime,
    '--self-contained', 'true',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=false',
    '-p:DebugType=None',
    '-p:DebugSymbols=false',
    '-p:PublishTrimmed=false',
    '-p:EnableCompressionInSingleFile=false',
    '-o', $stage
)
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "发布失败，dotnet publish 退出码 $LASTEXITCODE"
}

$files = @(Get-ChildItem -LiteralPath $stage -Force)
$exeName = 'NetSpeedTest.exe'
$exe = Join-Path $stage $exeName
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "发布目录里没有 $exeName" }
if ($files.Count -ne 1 -or $files[0].Name -ne $exeName) {
    throw ("发布目录不是单文件：{0}" -f (($files | ForEach-Object { $_.Name }) -join ', '))
}

$size = (Get-Item $exe).Length
if ($size -lt 150MB -or $size -gt 220MB) {
    throw ("产物大小异常：{0:N1} MB（预期 150–220 MB）" -f ($size / 1MB))
}

$version = (Get-Item $exe).VersionInfo
$declared = [regex]::Match([System.IO.File]::ReadAllText($project), '<Version>\s*([^<\s]+)\s*</Version>').Groups[1].Value
if ([string]::IsNullOrWhiteSpace($declared)) { throw "csproj 中找不到 <Version>$project" }
if ($version.FileVersion -ne "$declared.0") {
    throw ("文件版本异常：{0}（预期 {1}.0）" -f $version.FileVersion, $declared)
}
if ($version.ProductVersion -notlike "$declared*") {
    throw ("产品版本异常：{0}（预期以 {1} 开头）" -f $version.ProductVersion, $declared)
}

$hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
$checksumPath = "$exe.sha256"
# sha256sum 格式，使用 ASCII 与 LF，兼容 Windows 和其他平台的校验工具。
[IO.File]::WriteAllText($checksumPath, "$hash  $exeName`n", [Text.Encoding]::ASCII)

# 两种免安装包共用同一份故障排查说明。
$guide = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'startup-guide.txt'))
$note = @"
NetSpeedTest 单文件版（v$declared）
================================

$guide

发布信息
  文件大小：{0:N0} 字节（约 {1:N1} MB）
  SHA256：{2}
"@ -f $size, ($size / 1MB), $hash
$notePath = Join-Path $stage '使用说明.txt'
[System.IO.File]::WriteAllText($notePath, $note.Replace("`r`n", "`n").Replace("`n", "`r`n"), (New-Object System.Text.UTF8Encoding($true)))

New-Item -ItemType Directory -Path $Output -Force | Out-Null
foreach ($file in @($exe, $checksumPath, $notePath)) {
    $target = Join-Path $Output ([IO.Path]::GetFileName($file))
    if ([IO.File]::Exists($target)) { [IO.File]::Replace($file, $target, [NullString]::Value) }
    else { [IO.File]::Move($file, $target) }
}
$exe = Join-Path $Output $exeName
$notePath = Join-Path $Output '使用说明.txt'
} finally {
    Remove-Item -LiteralPath $stage -Recurse -Force
}

Write-Host ''
Write-Host '发布成功' -ForegroundColor Green
Write-Host ("  产物：{0}" -f $exe)
Write-Host ("  大小：{0:N1} MB" -f ($size / 1MB))
Write-Host ("  版本：{0} / {1}" -f $version.FileVersion, $version.ProductVersion)
Write-Host ("  SHA256：{0}" -f $hash)
Write-Host ("  校验文件：{0}.sha256" -f $exe)
Write-Host ("  说明：{0}" -f $notePath)
