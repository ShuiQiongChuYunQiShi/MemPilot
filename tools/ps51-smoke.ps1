# PowerShell 5.1 smoke gate (v0.65.0).
#
# Why: the release chain runs under Windows PowerShell 5.1 (wharf test chains
# invoke verify-release.ps1 with `powershell`, and publish-release.ps1 runs in the
# wharf job), while day-to-day development uses pwsh 7. Within the last 20 commits
# this mismatch bit three times: a UTF-8 file without BOM was decoded as GBK, and
# `2>&1` turned native stderr into a terminating error under
# $ErrorActionPreference = 'Stop'.
#
# CI runs this with `shell: powershell` (5.1). It:
#   1. enforces "no BOM => ASCII only" and 0 parser errors for every tools/*.ps1
#   2. smoke-runs safe paths and asserts their documented exit codes
# It never mutates the repository (the smoke paths exit before doing any work).
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

if ($PSVersionTable.PSVersion.Major -ne 5) {
    Write-Warning "ps51-smoke is running under PowerShell $($PSVersionTable.PSVersion); CI must use 'powershell' (5.1)"
}

$failures = @()

# 1. encoding + parser
Get-ChildItem tools/*.ps1 | ForEach-Object {
    $bytes = [IO.File]::ReadAllBytes($_.FullName)
    $hasBom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
    $text = [IO.File]::ReadAllText($_.FullName, [Text.Encoding]::UTF8)
    if (-not $hasBom -and ($text.ToCharArray() | Where-Object { [int]$_ -gt 127 })) {
        $failures += "$($_.Name): no BOM but contains non-ASCII (PS 5.1 decodes it as ANSI)"
    }
    $tokens = $null; $errors = $null
    [System.Management.Automation.Language.Parser]::ParseFile($_.FullName, [ref]$tokens, [ref]$errors) | Out-Null
    if ($errors.Count -gt 0) { $failures += "$($_.Name): parser error - $($errors[0].Message)" }
}

# 2. safe smoke runs. Each runs in a child process: `exit` inside a called
# script would end THIS session, so we must observe it via $LASTEXITCODE.
function Invoke-Smoke([string]$Label, [string[]]$CmdArgs, [int[]]$Expected) {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & powershell -NoProfile -ExecutionPolicy Bypass @CmdArgs 2>&1 | Out-Null
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $prev }
    if ($Expected -notcontains $code) { $script:failures += "$Label : exit $code (expected $($Expected -join '/'))" }
}

Invoke-Smoke 'mutation-check -Name __none__' @('-File', 'tools/mutation-check.ps1', '-Name', '__none__') @(2)
Invoke-Smoke 'check-ci-status -Commit 0000000' @('-File', 'tools/check-ci-status.ps1', '-Commit', '0000000') @(2)
Invoke-Smoke 'sign -Check' @('-File', 'tools/sign.ps1', '-Check') @(0, 3)
Invoke-Smoke 'wharf-projects-export-task -Action status' @('-File', 'tools/wharf-projects-export-task.ps1', '-Action', 'status') @(0)
Invoke-Smoke 'publish-linux-node -Action status' @('-File', 'tools/publish-linux-node.ps1', '-Action', 'status') @(0)

if ($failures) { $failures | ForEach-Object { Write-Error $_ }; exit 1 }
Write-Output "ps51 smoke ok (PowerShell $($PSVersionTable.PSVersion))"
# Explicit: the last child process above may have left $LASTEXITCODE at 2/3,
# and the host would inherit it. The script's contract is 0 here.
exit 0
