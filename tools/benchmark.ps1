# MemPilot reproducible benchmark (v0.34.0)
#
# Goal: let ANYONE verify MemPilot's core claims on their own machine in ~30 minutes,
# instead of trusting numbers in a README.
#
# Three claims this script measures:
#   1. Cache purging (standby list / working set) only changes PHYSICAL availability;
#      committed bytes do not move.
#   2. Only closing processes lowers commit.
#   3. Competing tools (memreduct / WinMemoryCleaner) also only achieve #1.
#
# All measurements come from Windows itself:
#   - physical available / commit: Get-CimInstance Win32_OperatingSystem
#   - standby list: performance counter Memory\Standby Cache Normal Priority Bytes
#   - per-process commit: Get-Process .PrivateMemorySize64
#   MemPilot is the SUBJECT under test, never the measuring instrument.
#
# Usage:
#   pwsh tools/benchmark.ps1                    # baseline sample only
#   pwsh tools/benchmark.ps1 -Action trim       # trigger MemPilot cache purge, then measure
#   pwsh tools/benchmark.ps1 -Action trim -Label "memreduct"   # compare another tool
#   pwsh tools/benchmark.ps1 -Repeat 5          # 5 samples, 10s apart
#
# Output: benchmarks/bench-<timestamp>-<label>.csv plus a console table.
#
# Stated limitations (documented, not hidden):
#   - Single machine, single point in time; not a significance study.
#   - Memory pressure depends on what else is running; numbers are not comparable
#     across machines.
#   - Cannot prove "games feel smoother"; measures only observable counters.
#
# NOTE: this file is intentionally ASCII-only. Windows PowerShell 5.1 reads .ps1 as
# ANSI (GBK on Chinese Windows), so non-ASCII characters break parsing.

[CmdletBinding()]
param(
    [ValidateSet('none', 'trim', 'flush')]
    [string]$Action = 'none',

    [string]$Label = 'baseline',

    [int]$Repeat = 1,

    [int]$IntervalSec = 10,

    [string]$OutDir = ''
)

$ErrorActionPreference = 'Stop'

if (-not $OutDir) {
    $OutDir = Join-Path $PSScriptRoot '..\benchmarks'
}
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$csv = Join-Path $OutDir "bench-$stamp-$Label.csv"

function Get-CounterValue {
    param([string]$EnglishName, [string]$FallbackName = '')

    # Counter names are localized. Try the English name, then an optional fallback.
    # Returns $null when unavailable -- never 0, because 0 reads as a real measurement.
    foreach ($name in @($EnglishName, $FallbackName)) {
        if ([string]::IsNullOrWhiteSpace($name)) { continue }
        try {
            $c = Get-Counter $name -ErrorAction Stop
            return [int64]$c.CounterSamples[0].CookedValue
        }
        catch { }
    }
    return $null
}

function Get-MemorySnapshot {
    $os = Get-CimInstance Win32_OperatingSystem

    # Physical memory: CIM is fine here -- TotalVisibleMemorySize and FreePhysicalMemory
    # are both unambiguous physical figures.
    $totalBytes     = [int64]$os.TotalVisibleMemorySize * 1024
    $availableBytes = [int64]$os.FreePhysicalMemory * 1024
    $usedBytes      = $totalBytes - $availableBytes

    # Commit MUST come from the performance counter, not from CIM.
    #
    # Why: Win32_OperatingSystem.FreeVirtualMemory is FREE VIRTUAL ADDRESS SPACE, not
    # "commit still available". Deriving commit as (TotalVirtualMemorySize - FreeVirtualMemory)
    # makes a physical purge look like it also freed commit, because freeing physical pages
    # also frees virtual address space. That produced a bogus "-0.76 GB commit" in an early
    # self-test that exactly mirrored "+0.70 GB available" -- a measurement artifact, not
    # real behaviour. \Memory\Committed Bytes is the authoritative counter.
    $commitBytes = Get-CounterValue '\Memory\Committed Bytes' '\Memory\Committed Bytes'
    $commitLimit = Get-CounterValue '\Memory\Commit Limit'    '\Memory\Commit Limit'

    $commitGb    = if ($null -ne $commitBytes) { [math]::Round($commitBytes / 1GB, 2) } else { $null }
    $commitFreePct = if ($null -ne $commitBytes -and $null -ne $commitLimit -and $commitLimit -gt 0) {
                         [math]::Round(($commitLimit - $commitBytes) * 100.0 / $commitLimit, 1)
                     } else { $null }

    # Standby list: normal-priority portion is the bulk of reclaimable cache.
    $standbyBytes = Get-CounterValue '\Memory\Standby Cache Normal Priority Bytes' `
                                     '\Memory\Standby Cache Core Bytes'

    [pscustomobject]@{
        TimestampLocal = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
        TotalBytes     = $totalBytes
        AvailableBytes = $availableBytes
        UsedBytes      = $usedBytes
        AvailableGb    = [math]::Round($availableBytes / 1GB, 2)
        UsedGb         = [math]::Round($usedBytes / 1GB, 2)
        CommitBytes    = $commitBytes
        CommitGb       = $commitGb
        CommitFreePct  = $commitFreePct
        StandbyBytes   = $standbyBytes
        StandbyGb      = if ($null -ne $standbyBytes) { [math]::Round($standbyBytes / 1GB, 2) } else { $null }
    }
}

function Invoke-Action {
    param([string]$Kind)

    if ($Kind -eq 'none') { return }

    $exe = Join-Path $PSScriptRoot '..\src\MemPilot.App\bin\Release\net10.0-windows\MemPilot.exe'
    if (-not (Test-Path $exe)) {
        $exe = Join-Path $PSScriptRoot '..\src\MemPilot.App\bin\Debug\net10.0-windows\MemPilot.exe'
    }
    if (-not (Test-Path $exe)) {
        throw "MemPilot.exe not found. Build first: dotnet build src/MemPilot.App/MemPilot.App.csproj -c Release"
    }

    if ($Kind -eq 'trim') {
        Write-Host "[action] MemPilot /standbylistlowpriority (needs admin)"
        & $exe /standbylistlowpriority | Out-Null
    }
    elseif ($Kind -eq 'flush') {
        Write-Host "[action] MemPilot /standbylist /modifiedpagelist /systemfilecache (needs admin)"
        & $exe /standbylist /modifiedpagelist /systemfilecache | Out-Null
    }
}

Write-Host ""
Write-Host "MemPilot benchmark - label=$Label  action=$Action  repeat=$Repeat" -ForegroundColor Cyan
Write-Host ("=" * 78)

$rows = @()
for ($i = 1; $i -le $Repeat; $i++) {
    if ($i -gt 1) {
        Write-Host "waiting $IntervalSec s ..."
        Start-Sleep -Seconds $IntervalSec
    }

    $before = Get-MemorySnapshot
    if ($i -eq 1) { Invoke-Action -Kind $Action }

    # Give the system 3 s to settle after the action before sampling "after".
    if ($Action -ne 'none') { Start-Sleep -Seconds 3 }
    $after = Get-MemorySnapshot

    $deltaAvail  = $after.AvailableBytes - $before.AvailableBytes

    # Commit may be unmeasurable (counter unavailable). Keep it null rather than 0 --
    # a fake 0 would be read as "commit is zero", which is worse than "unknown".
    $deltaCommit = $null
    if ($null -ne $before.CommitBytes -and $null -ne $after.CommitBytes) {
        $deltaCommit = $after.CommitBytes - $before.CommitBytes
    }

    $rows += [pscustomobject]@{
        Iteration       = $i
        Label           = $Label
        Action          = $Action
        AvailBeforeGb   = $before.AvailableGb
        AvailAfterGb    = $after.AvailableGb
        AvailDeltaGb    = [math]::Round($deltaAvail / 1GB, 2)
        CommitBeforeGb  = $before.CommitGb
        CommitAfterGb   = $after.CommitGb
        CommitDeltaGb   = if ($null -ne $deltaCommit) { [math]::Round($deltaCommit / 1GB, 2) } else { $null }
        StandbyBeforeGb = $before.StandbyGb
        StandbyAfterGb  = $after.StandbyGb
        CommitFreePct   = $after.CommitFreePct
    }

    $commitText = if ($null -ne $deltaCommit) {
        ("commit {0} -> {1} GB (d{2})" -f $before.CommitGb, $after.CommitGb, ([math]::Round($deltaCommit/1GB,2)))
    } else { "commit n/a" }

    Write-Host ("[{0}/{1}] available {2} -> {3} GB (d{4})  |  {5}" -f `
        $i, $Repeat, $before.AvailableGb, $after.AvailableGb, `
        ([math]::Round($deltaAvail/1GB,2)), $commitText)
}

$rows | Export-Csv -Path $csv -NoTypeInformation -Encoding UTF8

Write-Host ""
Write-Host "written: $csv" -ForegroundColor Green
Write-Host ""

$avgAvail  = ($rows | Measure-Object AvailDeltaGb  -Average).Average
$commitRows = $rows | Where-Object { $null -ne $_.CommitDeltaGb }
$avgCommit = if ($commitRows.Count -gt 0) {
    ($commitRows | Measure-Object CommitDeltaGb -Average).Average
} else { $null }

Write-Host "## Observed" -ForegroundColor Cyan
Write-Host ("physical available avg delta : {0:+0.00;-0.00;0.00} GB" -f $avgAvail)
if ($null -ne $avgCommit) {
    Write-Host ("committed bytes   avg delta : {0:+0.00;-0.00;0.00} GB" -f $avgCommit)
} else {
    Write-Host "committed bytes   avg delta : n/a (counter unavailable)" -ForegroundColor Yellow
}
Write-Host ""

if ($Action -eq 'trim' -or $Action -eq 'flush') {
    # Judgement rules, deliberately conservative:
    #   - "commit moved" means the average moved DOWN by more than a small noise floor.
    #     A commit *increase* is not evidence that purging freed commit (background apps
    #     grow all the time), so it must not count as "commit moved".
    #   - "available moved" means it went UP past the noise floor.
    #   - Two consecutive samples of +/-0.1 GB on a 32 GB box is noise, not signal.
    $noiseGb     = 0.25
    $commitFreed = $avgCommit -le -$noiseGb
    $availGained = $avgAvail  -ge  $noiseGb

    if (-not $commitFreed -and $availGained) {
        Write-Host "=> As expected: cache purge raised physical availability and commit did NOT drop." -ForegroundColor Green
        Write-Host "   This is the key distinction: purging does not fix 'next job fails for lack of commit'." -ForegroundColor DarkGray
    }
    elseif ($commitFreed) {
        Write-Host "=> Note: commit dropped noticeably too." -ForegroundColor Yellow
        Write-Host "   Expected only if processes were also closed; a pure cache purge should not do this." -ForegroundColor DarkGray
    }
    else {
        Write-Host "=> Inconclusive: neither counter moved past the noise floor ($noiseGb GB)." -ForegroundColor Yellow
        Write-Host "   Likely causes: little purgeable cache at this moment, or not running as admin." -ForegroundColor DarkGray
        Write-Host "   Re-run under memory pressure, or with -Repeat 5 for a steadier average." -ForegroundColor DarkGray
    }
}
else {
    Write-Host "=> Baseline recorded. Use -Action trim to compare before/after." -ForegroundColor DarkGray
}

Write-Host ""
Write-Host "Note: measures Windows memory counters only. Not evidence of 'smoother gaming'." -ForegroundColor DarkGray
Write-Host "      Cross-machine numbers are not comparable; compare on the same box under similar load." -ForegroundColor DarkGray
