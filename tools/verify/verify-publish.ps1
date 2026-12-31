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
