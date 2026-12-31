#requires -Version 5.1
# Real publish regression: refresh two existing outputs without losing data or shipping it in the ZIP.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$root = Join-Path $repo ('.dsh-dev\verify-publish-' + [guid]::NewGuid().ToString('N'))
$single = Join-Path $root 'dist'
$folder = Join-Path $root 'NetSpeedTest'
$guideName = (-join [char[]](0x4F7F,0x7528,0x8BF4,0x660E)) + '.txt'
$sentinels = @('data\NetSpeedTest.db', 'data\theme.json', '.portable-data', 'startup.log', 'unrelated.txt')

try {
    foreach ($outputDir in @($single, $folder)) {
        New-Item -ItemType Directory -Path (Join-Path $outputDir 'data') -Force | Out-Null
        foreach ($name in ($sentinels + @('NetSpeedTest.exe', $guideName))) {
            [IO.File]::WriteAllText((Join-Path $outputDir $name), "keep:$name")
        }
    }

    $summary = Join-Path $single 'NetSpeedTest.exe.sha256'
    [IO.File]::WriteAllText($summary, 'stale checksum')
    & (Join-Path $repo 'tools\publish\publish-singlefile.ps1') -Output $single
    $check = Join-Path $root 'check'
    & dotnet build (Join-Path $PSScriptRoot 'SingleFileCheck') -c Release --artifacts-path (Join-Path $root 'build') -o $check
    if ($LASTEXITCODE -ne 0) { throw 'Could not build the bundle verifier.' }
    & dotnet (Join-Path $check 'SingleFileCheck.dll') (Join-Path $single 'NetSpeedTest.exe')
    if ($LASTEXITCODE -ne 0) { throw 'Single-file startup requirements not met.' }

    & (Join-Path $repo 'tools\publish\publish-folder.ps1') -Output $folder -Archive
    foreach ($outputDir in @($single, $folder)) {
        foreach ($name in $sentinels) {
            if ([IO.File]::ReadAllText((Join-Path $outputDir $name)) -cne "keep:$name") { throw "Changed: $name" }
        }
        $guide = [IO.File]::ReadAllText((Join-Path $outputDir $guideName))
        foreach ($term in @('startup.log', '%TEMP%', 'UAC', 'NetSpeedTest-win-x64-folder.zip', '.portable-data',
                            '%LOCALAPPDATA%\NetSpeedTest.Runtime', '.NetSpeedTest.Runtime')) {
            if (-not $guide.Contains($term)) { throw "Guide missing: $term" }
        }
    }
    $exeHash = (Get-FileHash -LiteralPath (Join-Path $single 'NetSpeedTest.exe') -Algorithm SHA256).Hash
    if (-not [IO.File]::ReadAllText((Join-Path $single $guideName)).Contains($exeHash)) { throw 'Wrong single-file checksum' }

    $expected = [Text.Encoding]::ASCII.GetBytes("$exeHash  NetSpeedTest.exe`n")
    if ([Convert]::ToBase64String([IO.File]::ReadAllBytes($summary)) -cne [Convert]::ToBase64String($expected)) {
        throw 'Wrong SHA-256 sidecar content, filename or encoding'
    }

    # Staging must exclude the ZIP, user data and any local edits to the generated guide.
    $stageRelease = Join-Path $repo 'tools\publish\stage-release.ps1'
    $releaseRoot = Join-Path $root 'release'
    $version = ([version](Get-Item -LiteralPath (Join-Path $single 'NetSpeedTest.exe')).VersionInfo.FileVersion).ToString(3)
    $release = Join-Path $releaseRoot "v$version"
    [IO.File]::AppendAllText((Join-Path $single $guideName), 'private-note')
    [IO.File]::WriteAllText((Join-Path $single 'NetSpeedTest-win-x64-folder.zip'), 'not a release asset')
    [IO.File]::WriteAllText($summary, 'stale checksum')
    try {
        & $stageRelease -Source $single -ReleaseRoot $releaseRoot
        throw 'Accepted a stale checksum.'
    } catch { if ($_.Exception.Message -notlike 'SHA-256 sidecar*') { throw } }
    if (@(Get-ChildItem -LiteralPath $releaseRoot -Force).Count) { throw 'Partial release after failure.' }

    [IO.File]::WriteAllBytes($summary, $expected)
    & $stageRelease -Source $single -ReleaseRoot $releaseRoot
    try {
        & $stageRelease -Source $single -ReleaseRoot $releaseRoot
        throw 'Overwrote an existing release.'
    } catch { if ($_.Exception.Message -notlike 'Release directory already exists:*') { throw } }
    $assets = @(Get-ChildItem -LiteralPath $release -Force | ForEach-Object { $_.Name } | Sort-Object)
    if (($assets -join ',') -cne 'NetSpeedTest.exe,NetSpeedTest.exe.sha256,USAGE.txt') { throw "Unexpected assets: $assets" }
    if ((Get-FileHash -LiteralPath (Join-Path $release 'NetSpeedTest.exe')).Hash -cne $exeHash -or
        (Get-FileHash -LiteralPath (Join-Path $release 'NetSpeedTest.exe.sha256')).Hash -cne (Get-FileHash -LiteralPath $summary).Hash) {
        throw 'Release files differ from the verified build.'
    }
    $usage = [IO.File]::ReadAllText((Join-Path $release 'USAGE.txt'))
    if ($usage.Contains('private-note') -or -not $usage.Contains("v$version") -or -not $usage.Contains($exeHash) -or
        -not $usage.Contains('NetSpeedTest.exe.sha256') -or -not $usage.Contains('.portable-data')) { throw 'Wrong release guide.' }
    Write-Host 'PASS: exactly three verified release assets; rejected stale checksum and existing target.'

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $root 'NetSpeedTest-win-x64-folder.zip'))
    try {
        $names = @($zip.Entries | ForEach-Object { $_.FullName.Replace('/', '\') })
        foreach ($name in $sentinels) {
            if ($names -contains $name) { throw "Private file in ZIP: $name" }
        }
        foreach ($name in @('NetSpeedTest.exe', 'NetSpeedTest.dll', 'coreclr.dll', 'e_sqlite3.dll', 'publish-manifest.json', $guideName)) {
            if ($names -notcontains $name) { throw "ZIP missing: $name" }
        }
        $manifest = [IO.File]::ReadAllText((Join-Path $folder 'publish-manifest.json')) | ConvertFrom-Json
        if ($names.Count -ne ($manifest.runtimeFiles + 2)) { throw 'ZIP content disagrees with the runtime manifest' }
        if ($manifest.assemblySha256 -ne (Get-FileHash -LiteralPath (Join-Path $folder 'NetSpeedTest.dll')).Hash) {
            throw 'Folder assembly checksum mismatch'
        }
    } finally { $zip.Dispose() }
    Write-Host 'PASS: both packages validated; existing data preserved and excluded from distribution.'
} finally {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
