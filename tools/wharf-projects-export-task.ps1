# MemPilot external project manifest refresh task (v0.78.0, B7).
#
# Registers a per-user Windows scheduled task (no admin required) that runs
# tools/wharf-projects-export.py every N hours. The exporter is read-only with
# respect to wharf; this script only creates/queries/removes the task.
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File tools/wharf-projects-export-task.ps1 -Action install
#   powershell -ExecutionPolicy Bypass -File tools/wharf-projects-export-task.ps1 -Action status
#   powershell -ExecutionPolicy Bypass -File tools/wharf-projects-export-task.ps1 -Action uninstall
#
# Exit codes: 0 ok, 2 bad arguments or missing Python.
param(
    [ValidateSet('install', 'uninstall', 'status')]
    [string]$Action = 'status',
    [int]$IntervalHours = 4,
    [string]$OutputPath = '',
    [string]$PythonExe = ''
)

$ErrorActionPreference = 'Stop'
$TaskName = 'MemPilot-WharfProjectsExport'
$Exporter = Join-Path $PSScriptRoot 'wharf-projects-export.py'

if ($IntervalHours -lt 1 -or $IntervalHours -gt 24) {
    Write-Error 'IntervalHours must be between 1 and 24'
    exit 2
}

function Resolve-DefaultOutputPath {
    $base = $env:APPDATA
    if ([string]::IsNullOrWhiteSpace($base)) {
        $base = Join-Path $env:USERPROFILE '.config'
    }
    return (Join-Path (Join-Path $base 'MemPilot') 'external-projects.json')
}

function Resolve-Python {
    param([string]$Requested)
    if (-not [string]::IsNullOrWhiteSpace($Requested)) {
        if (-not (Test-Path -LiteralPath $Requested)) {
            Write-Error ("PythonExe not found: " + $Requested)
            exit 2
        }
        return (Resolve-Path -LiteralPath $Requested).Path
    }
    foreach ($name in @('python.exe', 'pythonw.exe')) {
        $cmd = Get-Command $name -ErrorAction SilentlyContinue
        if ($cmd -and $cmd.Source -and (Test-Path -LiteralPath $cmd.Source)) {
            return $cmd.Source
        }
    }
    $py = Get-Command 'py.exe' -ErrorAction SilentlyContinue
    if ($py -and $py.Source) {
        try {
            $candidate = & $py.Source -3 -c "import sys; print(sys.executable)" 2>$null
            if ($LASTEXITCODE -eq 0 -and $candidate) {
                $candidate = ($candidate | Select-Object -First 1).ToString().Trim()
                if (Test-Path -LiteralPath $candidate) { return $candidate }
            }
        } catch { }
    }
    Write-Error 'python.exe not found on PATH. Pass -PythonExe <path>.'
    exit 2
}

function Invoke-Schtasks {
    param([string[]]$TaskArgs)
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $out = & schtasks.exe @TaskArgs 2>&1
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $prev
    }
    return @{ Code = $code; Output = (($out | Out-String).Trim()) }
}

function Test-TaskInstalled {
    $r = Invoke-Schtasks -TaskArgs @('/Query', '/TN', $TaskName)
    return ($r.Code -eq 0)
}

if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Resolve-DefaultOutputPath
}
$OutputPath = [IO.Path]::GetFullPath($OutputPath)

if ($Action -eq 'install') {
    if (-not (Test-Path -LiteralPath $Exporter)) {
        Write-Error ("exporter not found: " + $Exporter)
        exit 2
    }
    $python = Resolve-Python -Requested $PythonExe
    $taskExe = $python
    $pythonw = Join-Path (Split-Path -Parent $python) 'pythonw.exe'
    if (Test-Path -LiteralPath $pythonw) {
        $taskExe = $pythonw
    }
    $outDir = Split-Path -Parent $OutputPath
    if ($outDir -and -not (Test-Path -LiteralPath $outDir)) {
        New-Item -ItemType Directory -Path $outDir -Force | Out-Null
    }
    $start = (Get-Date).AddMinutes(1).ToString('HH:mm')
    $taskRun = '"' + $taskExe + '" "' + $Exporter + '" -o "' + $OutputPath + '"'
    $r = Invoke-Schtasks -TaskArgs @('/Create', '/F', '/TN', $TaskName, '/SC', 'HOURLY',
        '/MO', "$IntervalHours", '/ST', $start, '/TR', $taskRun)
    if ($r.Code -ne 0) {
        Write-Error ("schtasks /Create failed (exit {0}): {1}" -f $r.Code, $r.Output)
        exit $r.Code
    }
    Write-Output ("installed task {0}: every {1} h -> {2}" -f $TaskName, $IntervalHours, $OutputPath)
    Write-Output ("command: " + $taskRun)
    exit 0
}

if ($Action -eq 'uninstall') {
    if (-not (Test-TaskInstalled)) {
        Write-Output ("task {0} is not installed" -f $TaskName)
        exit 0
    }
    $r = Invoke-Schtasks -TaskArgs @('/Delete', '/F', '/TN', $TaskName)
    if ($r.Code -ne 0) {
        Write-Error ("schtasks /Delete failed (exit {0}): {1}" -f $r.Code, $r.Output)
        exit $r.Code
    }
    Write-Output ("removed task {0}" -f $TaskName)
    exit 0
}

# status (default): task existence, last run result, and the manifest state.
$installed = Test-TaskInstalled
$state = 'not installed'
if ($installed) { $state = 'installed' }
Write-Output ("task: {0} ({1})" -f $TaskName, $state)

if ($installed) {
    try {
        $info = Get-ScheduledTaskInfo -TaskName $TaskName -ErrorAction Stop
        if ($info.LastRunTime -and $info.LastRunTime.Year -gt 2000) {
            Write-Output ("lastRun: {0:yyyy-MM-dd HH:mm:ss}, lastResult: {1}" -f $info.LastRunTime, $info.LastTaskResult)
        }
        else {
            Write-Output 'lastRun: never'
        }
        $task = Get-ScheduledTask -TaskName $TaskName -ErrorAction Stop
        $act = $task.Actions | Select-Object -First 1
        if ($act) {
            Write-Output ("action: {0} {1}" -f $act.Execute, $act.Arguments)
        }
    }
    catch {
        $r = Invoke-Schtasks -TaskArgs @('/Query', '/TN', $TaskName, '/FO', 'LIST', '/V')
        if ($r.Code -eq 0) {
            Write-Output ($r.Output -split "`r?`n" | Select-Object -First 12 | Out-String).Trim()
        }
    }
}

if (Test-Path -LiteralPath $OutputPath) {
    $item = Get-Item -LiteralPath $OutputPath
    Write-Output ("manifest: {0} ({1} bytes, modified {2:yyyy-MM-dd HH:mm:ss})" -f $OutputPath, $item.Length, $item.LastWriteTime)
    try {
        $m = Get-Content -LiteralPath $OutputPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $count = 0
        if ($m.projects) { $count = @($m.projects).Count }
        Write-Output ("generatedAt: {0}, source: {1}, projects: {2}" -f $m.generatedAt, $m.source, $count)
    }
    catch {
        Write-Output ("manifest parse error: " + $_.Exception.Message)
    }
}
else {
    Write-Output ("manifest: missing ({0})" -f $OutputPath)
}
exit 0
