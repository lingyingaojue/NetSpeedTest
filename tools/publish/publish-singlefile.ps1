#requires -Version 5.1
<#
.SYNOPSIS
    发布 NetSpeedTest 单文件自包含版本。
.DESCRIPTION
    发布到仓库根目录的 dist\，产物必须是单个 NetSpeedTest.exe（无 dll/pdb/json），
    并校验大小、文件版本与 SHA256；同时生成中文使用说明。
    只允许写入仓库内的 dist 目录，避免误删其它路径。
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

# 清理旧产物（路径已校验在仓库 dist 内）
if (Test-Path $Output) {
    Get-ChildItem $Output -Force | Remove-Item -Recurse -Force
} else {
    New-Item -ItemType Directory -Path $Output -Force | Out-Null
}

Write-Host "开始发布单文件版（$Runtime）..." -ForegroundColor Cyan
$publishArgs = @(
    'publish', $project,
    '-c', 'Release',
    '-r', $Runtime,
    '--self-contained', 'true',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:DebugType=None',
    '-p:DebugSymbols=false',
    '-p:PublishTrimmed=false',
    '-p:EnableCompressionInSingleFile=false',
    '-o', $Output
)
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "发布失败，dotnet publish 退出码 $LASTEXITCODE"
}

$files = @(Get-ChildItem $Output -File -Force)
$exeName = 'NetSpeedTest.exe'
$exe = Join-Path $Output $exeName
if (-not (Test-Path $exe)) { throw "发布目录里没有 $exeName" }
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

$hash = (Get-FileHash $exe -Algorithm SHA256).Hash

# 使用说明（给非技术用户）
$note = @"
NetSpeedTest 单文件版（v$declared）
================================

怎么打开
  双击 NetSpeedTest.exe。程序需要管理员权限，弹出用户账户控制时点“是”。
  首次运行如果出现 Windows 安全提示（SmartScreen）：
  点“更多信息”→“仍要运行”（本程序未做代码签名）。

数据在哪
  C:\Users\<你的用户名>\AppData\Local\NetSpeedTest
  里面是历史记录数据库（NetSpeedTest.db）和设置文件。

怎么备份
  完全退出程序后，把上面整个 NetSpeedTest 文件夹复制到别处即可。
  恢复时同样先退出程序，再用备份覆盖回去。

说明
  - 这是一个自包含的单文件版本，目标电脑不需要安装 .NET。
  - 文件约 170 MB；首次启动会稍慢（运行时把内置组件释放到临时目录）。
  - 程序每次启动都会请求管理员权限，这是当前版本的既有设计。

发布信息
  文件大小：{0:N0} 字节（约 {1:N1} MB）
  SHA256：{2}
"@ -f $size, ($size / 1MB), $hash
$notePath = Join-Path $Output '使用说明.txt'
[System.IO.File]::WriteAllText($notePath, $note.Replace("`r`n", "`n").Replace("`n", "`r`n"), (New-Object System.Text.UTF8Encoding($true)))

Write-Host ''
Write-Host '发布成功' -ForegroundColor Green
Write-Host ("  产物：{0}" -f $exe)
Write-Host ("  大小：{0:N1} MB" -f ($size / 1MB))
Write-Host ("  版本：{0} / {1}" -f $version.FileVersion, $version.ProductVersion)
Write-Host ("  SHA256：{0}" -f $hash)
Write-Host ("  说明：{0}" -f $notePath)
