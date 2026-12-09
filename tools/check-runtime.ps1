# Pre-launch .NET Desktop Runtime check (v0.33.0)
#
# Why this exists: on a machine without .NET 10 Desktop Runtime, a framework-dependent
# build fails inside apphost *before any of our code runs* - the user sees a native
# error dialog, not our guidance. So the check has to happen before launch, here.
#
# Usage:
#   pwsh tools/check-runtime.ps1                 # check only; exit 1 if missing
#   pwsh tools/check-runtime.ps1 -OpenDownload   # also open the official download page
#
# Exit codes: 0 = installed; 1 = missing (guidance printed); 2 = script error.
#
# NOTE: this file is intentionally ASCII-only. Windows PowerShell 5.1 reads .ps1 as
# ANSI (GBK on Chinese Windows), so non-ASCII comments break parsing.

[CmdletBinding()]
param(
    [switch]$OpenDownload,
    [string]$RequiredMajor = "10"
)

$ErrorActionPreference = 'Stop'

function Get-InstalledDesktopRuntimes {
    # Documented bookkeeping location for x64 shared frameworks.
    $paths = @(
        'HKLM:\SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App',
        'HKLM:\SOFTWARE\WOW6432Node\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App'
    )
    $found = @()
    foreach ($p in $paths) {
        if (-not (Test-Path $p)) { continue }
        $item = Get-ItemProperty -Path $p -ErrorAction SilentlyContinue
        if (-not $item) { continue }
        foreach ($prop in $item.PSObject.Properties) {
            if ($prop.Name -like 'PS*') { continue }   # skip PS metadata
            $found += $prop.Name                        # value name == installed version
        }
    }

    # Fallback: dotnet --list-runtimes (ignore when dotnet is absent from PATH).
    try {
        $out = & dotnet --list-runtimes 2>$null
        if ($LASTEXITCODE -eq 0 -and $out) {
            foreach ($line in $out) {
                if ($line -match '^Microsoft\.WindowsDesktop\.App\s+(\S+)') {
                    $found += $Matches[1]
                }
            }
        }
    }
    catch { }

    $found | Sort-Object -Unique
}

function Test-MajorPresent {
    param([string[]]$Versions, [string]$Major)
    foreach ($v in $Versions) {
        if ($v -match "^$([regex]::Escape($Major))\.") { return $true }
    }
    return $false
}

try {
    $runtimes = @(Get-InstalledDesktopRuntimes)

    if (Test-MajorPresent -Versions $runtimes -Major $RequiredMajor) {
        $match = $runtimes | Where-Object { $_ -match "^$([regex]::Escape($RequiredMajor))\." }
        Write-Host "[OK] .NET $RequiredMajor Desktop Runtime installed: $($match -join ', ')" -ForegroundColor Green
        exit 0
    }

    Write-Host ""
    Write-Host "[MISSING] .NET $RequiredMajor Desktop Runtime was not found." -ForegroundColor Yellow
    Write-Host ""
    Write-Host "The portable package needs it to start. Two options, pick either:" -ForegroundColor Cyan
    Write-Host ""
    Write-Host "  A) Install the runtime (~55 MB, once; other .NET 10 apps benefit too)"
    Write-Host "     https://dotnet.microsoft.com/download/dotnet/$RequiredMajor"
    Write-Host "     choose '.NET Desktop Runtime $RequiredMajor' -> Windows x64"
    Write-Host ""
    Write-Host "  B) Use the self-contained build instead (no runtime needed, ~62 MB)"
    Write-Host "     https://github.com/ShuiQiongChuYunQiShi/MemPilot/releases/latest"
    Write-Host "     download MemPilot-<version>-win-x64.exe"
    Write-Host ""

    if ($runtimes.Count -gt 0) {
        Write-Host "Desktop Runtimes detected: $($runtimes -join ', ')" -ForegroundColor DarkGray
        Write-Host ""
    }

    if ($OpenDownload) {
        Start-Process "https://dotnet.microsoft.com/download/dotnet/$RequiredMajor"
    }

    exit 1
}
catch {
    Write-Error "runtime check script failed: $_"
    exit 2
}
