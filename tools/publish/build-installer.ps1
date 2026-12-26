#requires -Version 5.1
<#
.SYNOPSIS
    Publish the original WPF app and build a protected per-machine NSIS installer.
.DESCRIPTION
    Publishes into a brand-new private staging directory, rejects user data/logs
    in that stage, generates the complete runtime-file whitelist used by both
    install and uninstall, compiles tools\publish\installer.nsi, and records the
    SHA-256 of the resulting installer. All generated files stay in the repo.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$project = Join-Path $repo 'src\NetSpeedTest\NetSpeedTest.csproj'
$publishScript = Join-Path $PSScriptRoot 'publish-folder.ps1'
$nsi = Join-Path $PSScriptRoot 'installer.nsi'
$helper = Join-Path $PSScriptRoot 'installer-process-check.ps1'
$icon = Join-Path $repo 'src\NetSpeedTest\Resources\app.ico'

foreach ($path in @($project, $publishScript, $nsi, $helper, $icon)) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Required file not found: $path" }
}

$makensis = Join-Path ${env:ProgramFiles(x86)} 'NSIS\makensis.exe'
if (-not (Test-Path -LiteralPath $makensis -PathType Leaf)) {
    $command = Get-Command 'makensis.exe' -ErrorAction SilentlyContinue
    if ($null -eq $command) { throw 'NSIS 3 makensis.exe was not found.' }
    $makensis = $command.Source
}

$version = ([xml](Get-Content -LiteralPath $project -Raw -Encoding UTF8)).Project.PropertyGroup.Version
if ([string]::IsNullOrWhiteSpace($version) -or $version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Unexpected project version: $version"
}

$devRoot = Join-Path $repo '.dsh-dev'
New-Item -ItemType Directory -Path $devRoot -Force | Out-Null
$stageRoot = Join-Path $devRoot ('installer-stage-' + [Guid]::NewGuid().ToString('N'))
$stage = Join-Path $stageRoot 'NetSpeedTest'
$fileList = Join-Path $stageRoot 'runtime-files.nsh'
$dist = Join-Path $repo 'dist'
New-Item -ItemType Directory -Path $dist -Force | Out-Null
$outFile = Join-Path $dist ("NetSpeedTest-$version-Setup.exe")
$hashFile = Join-Path $dist ("NetSpeedTest-$version-Setup.sha256.txt")
$manifestFile = Join-Path $devRoot 'installer-manifest.json'
$utf8 = New-Object Text.UTF8Encoding($false)

try {
    Write-Host "Fresh private stage: $stage"
    & $publishScript -Runtime 'win-x64' -Output $stage
    if ($LASTEXITCODE -ne 0) { throw "Fresh folder publish failed with exit code $LASTEXITCODE" }

    $required = @('NetSpeedTest.exe', 'NetSpeedTest.dll', 'NetSpeedTest.runtimeconfig.json', 'coreclr.dll', 'PresentationFramework.dll', 'e_sqlite3.dll')
    foreach ($name in $required) {
        if (-not (Test-Path -LiteralPath (Join-Path $stage $name) -PathType Leaf)) { throw "Published stage is missing $name" }
    }

    # Hard gate: the private stage must be runtime files only. Remove the publish
    # metadata (it contains no paths and is not needed at runtime), then inspect
    # every remaining file before any of them can enter the installer.
    foreach ($forbidden in @('data', '.portable-data', 'logs', 'debug.log', 'publish-manifest.json')) {
        $candidate = Join-Path $stage $forbidden
        if ($forbidden -eq 'publish-manifest.json' -and (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            Remove-Item -LiteralPath $candidate -Force
            continue
        }
        if (Test-Path -LiteralPath $candidate) { throw "Refusing to package non-runtime content: $forbidden" }
    }
    $runtimeFiles = @(Get-ChildItem -LiteralPath $stage -Recurse -Force -File | Sort-Object FullName)
    $accidental = @($runtimeFiles | Where-Object {
        $_.Extension -in @('.log', '.db', '.db-wal', '.db-shm', '.db-journal', '.sqlite', '.sqlite3') -or
        $_.Name -eq '.portable-data' -or
        ($_.DirectoryName -ieq $stage -and $_.Name -in @('theme.json', 'language.json', 'web.json', 'appsettings.json'))
    })
    if ($accidental.Count -gt 0) { throw "Refusing to package apparent user data/log: $($accidental[0].FullName)" }
    if ($runtimeFiles.Count -lt 100) { throw "Published stage has too few runtime files: $($runtimeFiles.Count)" }

    $runtimeBytes = [int64](($runtimeFiles | Measure-Object -Property Length -Sum).Sum)
    if ($runtimeBytes -lt 100MB) { throw ("Published stage looks incomplete: {0:N1} MB" -f ($runtimeBytes / 1MB)) }
    $estimatedSizeKb = 0
    foreach ($file in $runtimeFiles) { $estimatedSizeKb += [int][math]::Ceiling($file.Length / 1024.0) }

    $exeInfo = (Get-Item -LiteralPath (Join-Path $stage 'NetSpeedTest.exe')).VersionInfo
    if ($exeInfo.FileVersion -ne "$version.0") { throw "Unexpected staged exe version: $($exeInfo.FileVersion)" }

    # Freeze the whitelist at build time. The same exact file set is installed
    # and is the only runtime set the uninstaller deletes. No recursive delete
    # is ever generated.
    $relativeFiles = @($runtimeFiles | ForEach-Object { $_.FullName.Substring($stage.Length + 1) } | Sort-Object)
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add('; Generated by build-installer.ps1 from the verified clean stage. Do not edit.')
    $lines.Add('!macro NST_INSTALL_FILES')
    $seenDirectories = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $runtimeDirectories = New-Object System.Collections.Generic.List[string]
    foreach ($relative in $relativeFiles) {
        $directory = Split-Path -Parent $relative
        if (-not [string]::IsNullOrEmpty($directory) -and $seenDirectories.Add($directory)) {
            # NSIS File /oname does not create intermediate directories itself.
            $runtimeDirectories.Add($directory)
            $lines.Add(('  CreateDirectory "$INSTDIR\{0}"' -f $directory))
        }
        $lines.Add(('  File "/oname={0}" "${{APP_STAGE}}\{0}"' -f $relative))
    }
    $lines.Add('!macroend')
    $lines.Add('!macro NST_DELETE_FILES')
    foreach ($relative in $relativeFiles) {
        $lines.Add(('  Delete "$INSTDIR\{0}"' -f $relative))
    }
    foreach ($directory in @($runtimeDirectories | Sort-Object Length -Descending)) {
        $lines.Add(('  RMDir "$INSTDIR\{0}"' -f $directory))
    }
    $lines.Add('!macroend')
    [IO.File]::WriteAllLines($fileList, $lines, $utf8)

    Write-Host ("Compiling installer from {0} verified runtime files..." -f $runtimeFiles.Count)
    $defineArgs = @("/DAPP_STAGE=$stage", "/DOUT_FILE=$outFile", "/DPRODUCT_VERSION=$version", "/DFILE_LIST=$fileList", "/DHELPER_FILE=$helper", "/DAPP_ICON=$icon", "/DESTIMATED_SIZE_KB=$estimatedSizeKb")
    & $makensis /V2 /INPUTCHARSET UTF8 @defineArgs $nsi
    if ($LASTEXITCODE -ne 0) { throw "makensis failed with exit code $LASTEXITCODE" }
    if (-not (Test-Path -LiteralPath $outFile -PathType Leaf)) { throw "Installer was not produced: $outFile" }

    $info = (Get-Item -LiteralPath $outFile).VersionInfo
    if ($info.FileVersion -ne "$version.0") { throw "Unexpected installer FileVersion: $($info.FileVersion)" }
    $hash = (Get-FileHash -LiteralPath $outFile -Algorithm SHA256).Hash
    $size = (Get-Item -LiteralPath $outFile).Length
    [IO.File]::WriteAllText($hashFile, "$hash *$(Split-Path -Leaf $outFile)`r`n", $utf8)
    $manifest = [ordered]@{
        product = 'NetSpeedTest'
        version = $version
        runtime = 'win-x64'
        package = 'nsis-per-machine-admin-installer'
        installScope = 'all-users'
        installDir = '${PROGRAMFILES64}\NetSpeedTest'
        installer = (Split-Path -Leaf $outFile)
        installerBytes = $size
        installerSha256 = $hash
        productVersion = $info.ProductVersion
        fileVersion = $info.FileVersion
        runtimeFiles = $runtimeFiles.Count
        runtimeBytes = $runtimeBytes
        estimatedInstalledKb = $estimatedSizeKb
        whitelist = 'runtime-files.nsh generated from stage file names at build time'
        builtAtUtc = [DateTime]::UtcNow.ToString('o')
    }
    [IO.File]::WriteAllText($manifestFile, ($manifest | ConvertTo-Json -Depth 4), $utf8)

    Write-Host 'Installer build OK' -ForegroundColor Green
    Write-Host ("Installer: {0}" -f $outFile)
    Write-Host ("Size: {0:N1} MB" -f ($size / 1MB))
    Write-Host ("SHA256: {0}" -f $hash)
    Write-Host ("Runtime files: {0}; version: {1}" -f $runtimeFiles.Count, $info.FileVersion)
}
finally {
    if (Test-Path -LiteralPath $stageRoot) {
        Remove-Item -LiteralPath $stageRoot -Recurse -Force
    }
}
