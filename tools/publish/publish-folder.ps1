#requires -Version 5.1
<#
.SYNOPSIS
    Publish NetSpeedTest as a self-contained, non-single-file folder.
.DESCRIPTION
    Writes a double-clickable apphost and every runtime/native file to
    程序\NetSpeedTest. It does not extract anything into %TEMP% at startup.
    Existing portable user data in <output>\data and the .portable-data marker
    are preserved when the runtime files are refreshed.
#>
[CmdletBinding()]
param(
    [ValidateSet('win-x64')]
    [string]$Runtime = 'win-x64',
    [string]$Output = ''
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$project = Join-Path $repo 'src\NetSpeedTest\NetSpeedTest.csproj'
if (-not (Test-Path -LiteralPath $project)) { throw "Project not found: $project" }

if ([string]::IsNullOrWhiteSpace($Output)) {
    # Keep this script ASCII-only for Windows PowerShell 5.1; build the Chinese folder name from code points.
    $programFolder = ([string][char]0x7A0B) + [char]0x5E8F
    $Output = Join-Path $repo ($programFolder + '\NetSpeedTest')
}
$Output = [IO.Path]::GetFullPath($Output)
$repoFull = [IO.Path]::GetFullPath($repo).TrimEnd('\') + '\'
if (-not $Output.StartsWith($repoFull, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Output must stay inside the repository: $Output"
}
if ((Split-Path -Leaf $Output) -ine 'NetSpeedTest') {
    throw "Output folder must end with NetSpeedTest: $Output"
}

$stageRoot = Join-Path $repo '.dsh-dev'
New-Item -ItemType Directory -Path $stageRoot -Force | Out-Null
$stage = Join-Path $stageRoot ('publish-folder-stage-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage -Force | Out-Null

Write-Host "Publishing self-contained folder ($Runtime)..." -ForegroundColor Cyan
$publishArgs = @(
    'publish', $project,
    '-c', 'Release',
    '-r', $Runtime,
    '--self-contained', 'true',
    '-p:PublishSingleFile=false',
    '-p:PublishTrimmed=false',
    '-p:DebugType=None',
    '-p:DebugSymbols=false',
    '-o', $stage
)
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

$required = @('NetSpeedTest.exe', 'NetSpeedTest.dll', 'NetSpeedTest.runtimeconfig.json', 'NetSpeedTest.deps.json', 'coreclr.dll', 'PresentationFramework.dll', 'e_sqlite3.dll')
foreach ($name in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $stage $name))) { throw "Published folder is missing: $name" }
}
$stageFiles = @(Get-ChildItem -LiteralPath $stage -File -Force)
$stageBytes = ($stageFiles | Measure-Object -Property Length -Sum).Sum
if ($stageFiles.Count -lt 100 -or $stageBytes -lt 100MB) {
    throw ("Published folder looks incomplete: {0} files, {1:N1} MB" -f $stageFiles.Count, ($stageBytes / 1MB))
}

$exe = Join-Path $stage 'NetSpeedTest.exe'
$version = (Get-Item -LiteralPath $exe).VersionInfo
$declared = [regex]::Match([IO.File]::ReadAllText($project), '<Version>\s*([^<\s]+)\s*</Version>').Groups[1].Value
if ($version.FileVersion -ne "$declared.0") { throw "Unexpected FileVersion: $($version.FileVersion)" }
$exeHash = (Get-FileHash -LiteralPath (Join-Path $stage 'NetSpeedTest.dll') -Algorithm SHA256).Hash

$preserveNames = @('data', '.portable-data')
if (Test-Path -LiteralPath $Output) {
    foreach ($item in @(Get-ChildItem -LiteralPath $Output -Force)) {
        if ($preserveNames -contains $item.Name) { continue }
        Remove-Item -LiteralPath $item.FullName -Recurse -Force
    }
} else {
    New-Item -ItemType Directory -Path $Output -Force | Out-Null
}

# Copy from the already validated staging folder. Existing portable data is never touched.
foreach ($item in @(Get-ChildItem -LiteralPath $stage -Force)) {
    Copy-Item -LiteralPath $item.FullName -Destination (Join-Path $Output $item.Name) -Recurse -Force
}
if (-not (Test-Path -LiteralPath (Join-Path $Output 'data'))) {
    # No user data is created by publishing; the app creates it only when portable mode is needed.
}
Remove-Item -LiteralPath $stage -Recurse -Force

$files = @(Get-ChildItem -LiteralPath $Output -Recurse -File -Force | Where-Object { $_.FullName -notmatch '\\data(\\|$)' })
$bytes = ($files | Measure-Object -Property Length -Sum).Sum
$manifest = [ordered]@{
    product = 'NetSpeedTest'
    version = $declared
    runtime = $Runtime
    package = 'self-contained-folder'
    executable = 'NetSpeedTest.exe'
    publishedAtUtc = [DateTime]::UtcNow.ToString('o')
    runtimeFiles = $files.Count
    runtimeBytes = [int64]$bytes
    assemblySha256 = $exeHash
    productVersion = $version.ProductVersion
}
$manifestPath = Join-Path $Output 'publish-manifest.json'
[IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 4), (New-Object Text.UTF8Encoding($false)))

Write-Host 'Folder publish OK' -ForegroundColor Green
Write-Host ("Output: {0}" -f $Output)
Write-Host ("Files: {0}, size: {1:N1} MB (runtime files, excluding data)" -f ($files.Count + 1), (($bytes + (Get-Item -LiteralPath $manifestPath).Length) / 1MB))
Write-Host ("Version: {0} / {1}" -f $version.FileVersion, $version.ProductVersion)
Write-Host ("Assembly SHA256: {0}" -f $exeHash)
Write-Host 'Run NetSpeedTest.exe inside the output folder; keep the whole folder together.'
