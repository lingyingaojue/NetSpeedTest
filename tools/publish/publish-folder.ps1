#requires -Version 5.1
<#
.SYNOPSIS
    Publish NetSpeedTest as a self-contained, non-single-file folder.
.DESCRIPTION
    Writes a double-clickable apphost and every runtime/native file to
    程序\NetSpeedTest. It does not extract anything into %TEMP% at startup.
    Existing portable user data in <output>\data and the .portable-data marker
    are preserved when the runtime files are refreshed.
.PARAMETER Archive
    Add startup instructions and create a clean ZIP next to the output directory.
    Omit when building the runtime-only installer stage.
#>
[CmdletBinding()]
param(
    [ValidateSet('win-x64')]
    [string]$Runtime = 'win-x64',
    [string]$Output = '',
    [switch]$Archive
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

# Inventory and archive ONLY the fresh stage. Never enumerate or package a live data directory.
$files = @(Get-ChildItem -LiteralPath $stage -Recurse -File -Force)
foreach ($file in $files) {
    if ($file.Extension -notin @('.exe', '.dll') -and $file.Name -notin @('NetSpeedTest.deps.json', 'NetSpeedTest.runtimeconfig.json')) {
        throw "Unexpected non-runtime file: $($file.Name)"
    }
}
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
$manifestPath = Join-Path $stage 'publish-manifest.json'
[IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 4), (New-Object Text.UTF8Encoding($false)))

New-Item -ItemType Directory -Path $Output -Force | Out-Null
if ($Archive) {
    # Use code points for the Chinese guide name under Windows PowerShell 5.1.
    $guideName = (-join [char[]](0x4F7F,0x7528,0x8BF4,0x660E)) + '.txt'
    $guide = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'startup-guide.txt'))
    [IO.File]::WriteAllText((Join-Path $stage $guideName), "NetSpeedTest v$declared`r`n`r`n$guide", (New-Object Text.UTF8Encoding($true)))
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archivePath = Join-Path (Split-Path -Parent $Output) "NetSpeedTest-$Runtime-folder.zip"
    $tempZip = "$stage.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $tempZip)
    Copy-Item -LiteralPath $tempZip -Destination $archivePath -Force
    Remove-Item -LiteralPath $tempZip -Force
    Write-Host "Archive: $archivePath"
    Write-Host "Archive SHA256: $((Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash)"
}

# Refresh only files built in this run. Do not remove portable data, logs or unrelated files.
foreach ($item in @(Get-ChildItem -LiteralPath $stage -Force)) {
    Copy-Item -LiteralPath $item.FullName -Destination $Output -Recurse -Force
}
$manifestPath = Join-Path $Output 'publish-manifest.json'
Remove-Item -LiteralPath $stage -Recurse -Force

Write-Host 'Folder publish OK' -ForegroundColor Green
Write-Host ("Output: {0}" -f $Output)
Write-Host ("Files: {0}, size: {1:N1} MB (runtime files, excluding data)" -f ($files.Count + 1), (($bytes + (Get-Item -LiteralPath $manifestPath).Length) / 1MB))
Write-Host ("Version: {0} / {1}" -f $version.FileVersion, $version.ProductVersion)
Write-Host ("Assembly SHA256: {0}" -f $exeHash)
Write-Host 'Run NetSpeedTest.exe inside the output folder; keep the whole folder together.'
