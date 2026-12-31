#requires -Version 5.1
<#
.SYNOPSIS
    从已验收的单文件构建准备本地 Release 附件，不重编译、不上传、不打标签。
.EXAMPLE
    powershell -NoProfile -File tools\publish\stage-release.ps1 -Source dist
#>
[CmdletBinding()]
param(
    [string]$Source = 'dist',
    [string]$ReleaseRoot = 'dist\release'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$project = Join-Path $repo 'src\NetSpeedTest\NetSpeedTest.csproj'
$version = [regex]::Match([IO.File]::ReadAllText($project), '<Version>\s*(\d+\.\d+\.\d+)\s*</Version>').Groups[1].Value
if (-not $version) { throw 'Missing project version.' }

# Relative paths are repository-relative, including when invoked from another working directory.
function Resolve-RepoPath([string]$Path) {
    $full = [IO.Path]::GetFullPath([IO.Path]::Combine($repo, $Path))
    if (-not $full.StartsWith($repo + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw "Path must stay inside the repository: $full"
    }
    return $full
}

$sourceDir = Resolve-RepoPath $Source
$root = Resolve-RepoPath $ReleaseRoot
$target = Join-Path $root "v$version"
if (Test-Path -LiteralPath $target) { throw "Release directory already exists: $target" }

$name = 'NetSpeedTest.exe'
$inputExe = Get-Item -LiteralPath (Join-Path $sourceDir $name)
if ($inputExe.VersionInfo.FileVersion -cne "$version.0" -or $inputExe.Length -lt 150MB -or $inputExe.Length -gt 220MB) {
    throw "Expected the v$version self-contained single-file build."
}

# Never enumerate a live application directory. Write the guide from the tracked template,
# not from a possibly edited local note. Publish all three files together or none at all.
$stage = Join-Path $root ('.stage-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage -Force | Out-Null
try {
    $exe = Join-Path $stage $name
    [IO.File]::Copy($inputExe.FullName, $exe)
    $hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    $expected = [Text.Encoding]::ASCII.GetBytes("$hash  $name`n")
    $actual = [IO.File]::ReadAllBytes((Join-Path $sourceDir "$name.sha256"))
    if ([Convert]::ToBase64String($actual) -cne [Convert]::ToBase64String($expected)) {
        throw 'SHA-256 sidecar does not match the staged executable.'
    }
    [IO.File]::WriteAllBytes("$exe.sha256", $expected)

    $guide = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'startup-guide.txt'))
    $usage = @"
NetSpeedTest 单文件版（v$version）
本次发布仅提供 $name、$name.sha256 和 USAGE.txt。下文的文件夹版说明仅供自行构建时参考。
SHA256：$hash

$guide
"@
    [IO.File]::WriteAllText((Join-Path $stage 'USAGE.txt'), ($usage -replace '\r?\n', "`r`n"), (New-Object Text.UTF8Encoding($true)))
    [IO.Directory]::Move($stage, $target)
    Write-Host "Release assets: $target"
    Write-Host "SHA256: $hash"
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}
