#requires -Version 5.1
<#
.SYNOPSIS
    Read-only check used by the installer and uninstaller before touching files.
.DESCRIPTION
    Exit 0: no NetSpeedTest.exe process runs from InstallDir.
    Exit 10: at least one such process exists (including a tray-resident app).
    Exit 20: the process list could not be inspected reliably.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$InstallDir
)

$ErrorActionPreference = 'Stop'
try {
    $target = [IO.Path]::GetFullPath($InstallDir).TrimEnd('\') + '\'
    $processes = @(Get-CimInstance -ClassName Win32_Process -Filter "Name = 'NetSpeedTest.exe'" -ErrorAction Stop)
    foreach ($process in $processes) {
        $path = $process.ExecutablePath
        if ([string]::IsNullOrWhiteSpace($path)) {
            # An elevated process should be able to read the path. If it cannot,
            # do not guess and never terminate another process; report unknown.
            exit 20
        }
        $full = [IO.Path]::GetFullPath($path)
        if ($full.StartsWith($target, [StringComparison]::OrdinalIgnoreCase)) { exit 10 }
    }
    exit 0
}
catch {
    exit 20
}
