# Suspend ledger pairing (v0.48.0): make the "how many were never resumed" question
# answerable by a rerunnable command instead of a hand count.
#
# Why: two commits disagreed about the same history:
#   - v0.41.0 said "3 were never resumed, not 11" (per-entry pairing)
#   - v0.42.0 said "v0.41.0's number was wrong: 8 processes stayed suspended"
# Without a script, each recount is a fresh chance to make a different mistake.
#
# This pairs L2Suspend with the next Resume for the same PID, in time order, and
# prints every unmatched suspend. Exit 1 when anything is unmatched.
#
# Usage:
#   pwsh tools/suspend-pairing.ps1                          # %APPDATA%\MemPilot\audit.json
#   pwsh tools/suspend-pairing.ps1 -AuditPath D:\x\audit.json -Csv out.csv

param(
    [string]$AuditPath = (Join-Path $env:APPDATA 'MemPilot\audit.json'),
    [string]$Csv = ''
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path $AuditPath)) { Write-Error "audit not found: $AuditPath"; exit 2 }
$entries = Get-Content -Raw -Encoding UTF8 $AuditPath | ConvertFrom-Json
if ($null -eq $entries) { Write-Error "empty audit: $AuditPath"; exit 2 }

$open = @{}      # procId -> queue of suspend entries
$pairs = New-Object System.Collections.Generic.List[object]

foreach ($e in ($entries | Sort-Object TimestampUtc)) {
    if ($e.Target -notmatch 'PID\s+(\d+)') { continue }
    $procId = [int]$Matches[1]

    if ($e.Action -match '^L2Suspend') {
        if (-not $open.ContainsKey($procId)) { $open[$procId] = New-Object System.Collections.Generic.Queue[object] }
        $open[$procId].Enqueue($e)
    }
    elseif ($e.Action -match '^(Resume|L2Resume)') {
        if ($open.ContainsKey($procId) -and $open[$procId].Count -gt 0) {
            $s = $open[$procId].Dequeue()
            $pairs.Add([pscustomobject]@{
                Pid       = $procId
                Name      = ($e.Target -replace '\s*\(PID.*$', '')
                Suspended = [datetime]$s.TimestampUtc
                Resumed   = [datetime]$e.TimestampUtc
                Seconds   = [math]::Round((([datetime]$e.TimestampUtc) - ([datetime]$s.TimestampUtc)).TotalSeconds, 1)
            })
        }
    }
}

$unmatched = New-Object System.Collections.Generic.List[object]
foreach ($k in $open.Keys) {
    foreach ($s in $open[$k]) {
        $unmatched.Add([pscustomobject]@{
            Pid = $k; Name = ($s.Target -replace '\s*\(PID.*$', '')
            Suspended = [datetime]$s.TimestampUtc; Resumed = $null; Seconds = $null
        })
    }
}

# PS 5.1: List[object] + List[object] goes through op_Addition and throws a
# parameter-type-mismatch error; materialize both as arrays first.
$all = @($pairs.ToArray()) + @($unmatched.ToArray())
$all | Sort-Object Suspended | Format-Table -AutoSize Pid, Name, Suspended, Resumed, Seconds | Out-String | Write-Host
Write-Host ("paired={0} unpaired={1}" -f $pairs.Count, $unmatched.Count)

if ($Csv) {
    $all | Sort-Object Suspended | Export-Csv -NoTypeInformation -Encoding UTF8 $Csv
    Write-Host "csv: $Csv"
}

if ($unmatched.Count -gt 0) { exit 1 } else { exit 0 }
