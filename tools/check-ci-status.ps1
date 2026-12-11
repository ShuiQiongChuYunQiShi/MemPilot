# Read-only CI status gate (v0.63.0).
#
# Why: the two most recent main commits (f402179, 08aad19) had a red CI run, yet
# v0.54.0 and v0.59.0 were released anyway - release.yml never looked at CI and
# publish-release.ps1 only ran the local test suite. A gate whose red has no
# consequence is not a gate.
#
# PS 5.1 note: `gh ... --json` emits UTF-8 JSON whose commit titles are Chinese.
# Windows PowerShell 5.1 decodes native output with the ANSI code page (GBK here),
# which corrupts the JSON ("ConvertFrom-Json: invalid object"). So we never parse
# JSON here: --jq reduces the run to ASCII-only TSV fields.
#
# Usage:
#   powershell tools/check-ci-status.ps1 -Commit 704b64b          # green -> 0
#   powershell tools/check-ci-status.ps1 -Commit 08aad19          # red   -> 1
#   powershell tools/check-ci-status.ps1 -Commit HEAD -Wait       # poll until done
#
# Exit codes: 0 = latest CI run succeeded; 1 = red / missing / timed out;
#             2 = bad input or gh/git failure (cannot decide).
param(
  [Parameter(Mandatory = $true)][string]$Commit,
  [string]$Workflow = 'ci',
  [switch]$Wait,
  [int]$TimeoutSeconds = 900,
  [int]$PollSeconds = 15
)
$ErrorActionPreference = 'Stop'

# PS 5.1: with $ErrorActionPreference='Stop', a native command writing to stderr
# (git does, on an unknown revision) becomes a terminating error even with 2>$null.
# Relax it around the call and observe $LASTEXITCODE instead.
$prev = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
try {
  $sha = (git rev-parse --verify "$Commit^{commit}" 2>$null)
  $gitExit = $LASTEXITCODE
} finally { $ErrorActionPreference = $prev }
if ($gitExit -ne 0 -or -not $sha) { Write-Output "check-ci-status: unknown commit '$Commit'"; exit 2 }
$sha = $sha.Trim()

function Get-LatestCiRun([string]$sha) {
  $line = gh run list --commit $sha --workflow $Workflow -L 1 --json status,conclusion,url --jq '.[0] | [.status, .conclusion, .url] | @tsv' 2>$null
  if ($LASTEXITCODE -ne 0) { return $null }
  $line = @($line)[0]
  if (-not $line -or $line.Trim() -eq '' -or $line.Trim() -eq 'null') { return $null }
  $parts = $line -split "`t"
  if ($parts.Count -lt 2) { return $null }
  return [pscustomobject]@{
    status     = $parts[0]
    conclusion = $parts[1]
    url        = if ($parts.Count -ge 3) { $parts[2] } else { '' }
  }
}

$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
while ($true) {
  $run = Get-LatestCiRun $sha
  if ($run) {
    Write-Output ("check-ci-status: {0} {1}/{2} {3}" -f $Workflow, $run.status, $run.conclusion, $run.url)
    if ($run.status -eq 'completed') {
      if ($run.conclusion -eq 'success') { exit 0 }
      Write-Output 'check-ci-status: CI is not green - refusing to continue'
      exit 1
    }
  } else {
    Write-Output "check-ci-status: no '$Workflow' run found for $sha yet"
  }
  if (-not $Wait) { exit 1 }
  if ((Get-Date) -gt $deadline) { Write-Output "check-ci-status: timed out after $TimeoutSeconds s"; exit 1 }
  Start-Sleep -Seconds $PollSeconds
}
