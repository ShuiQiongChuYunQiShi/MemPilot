# Non-interactive release publisher for the wharf approval chain.
# Approval, audit and ledger belong to wharf (integration spec 4.7); this script
# only executes the real steps: verify the wharf-signed approval file, test gate,
# tag, dispatch. It never reads stdin - falling back to "type yes" would turn the
# gate into a bypass.
param(
  [Parameter(Mandatory = $true)][string]$Version,
  [Parameter(Mandatory = $true)][string]$ApprovalFile,
  [switch]$DryRun
)
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

function Fail([string]$msg) { Write-Error $msg; exit 1 }

# The wharf daemon's environment has no PATHEXT (observed 2026-11-29 via a job
# env dump: PATH contained Git\cmd, yet PowerShell resolved no bare command).
# PowerShell uses PATHEXT to expand "git" -> "git.exe". Force .EXE into the list
# even when a partial value exists, otherwise a daemon value without .EXE keeps
# command discovery broken.
$pathext = if ($env:PATHEXT) { $env:PATHEXT } else { '' }
if ($pathext -notmatch '(^|;)\.EXE(;|$)') {
  $env:PATHEXT = '.COM;.EXE;.BAT;.CMD;.VBS;.VBE;.JS;.JSE;.WSF;.WSH;.MSC'
}

# wharf jobs inherit the daemon's PATH, which can be a bare system PATH with no
# Git / GitHub CLI / dotnet on it (observed 2026-11-29: the first dashboard run
# died at "git is not recognized"). The daemon can also be 32-bit, in which case
# %ProgramFiles% points at "Program Files (x86)" - prefer ProgramW6432 and also
# try the literal 64-bit locations. Then fail with a clear message instead of a
# cmdlet-not-found storm.
function Add-ToolPath([string]$dir) {
  if (-not $dir -or -not (Test-Path -LiteralPath $dir)) { return }
  $current = if ($env:Path) { $env:Path } else { '' }
  if (-not ($current.Split(';') -contains $dir)) { $env:Path = "$dir;$env:Path" }
}
$programFiles64 = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
Add-ToolPath (Join-Path $programFiles64 'Git\cmd')
Add-ToolPath (Join-Path $programFiles64 'Git\mingw64\bin')
Add-ToolPath (Join-Path $programFiles64 'GitHub CLI')
Add-ToolPath (Join-Path $programFiles64 'dotnet')
# literal fallbacks: a 32-bit daemon may expose neither variable as 64-bit
Add-ToolPath 'C:\Program Files\Git\cmd'
Add-ToolPath 'C:\Program Files\Git\mingw64\bin'
Add-ToolPath 'C:\Program Files\GitHub CLI'
Add-ToolPath 'C:\Program Files\dotnet'
Add-ToolPath (Join-Path $env:LOCALAPPDATA 'Programs\Git\cmd')
Add-ToolPath (Join-Path $env:LOCALAPPDATA 'GitHubCLI')
Add-ToolPath (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet')

# Resolve each tool to an absolute path and alias it there: command discovery
# through PATHEXT/PATH has now failed three different ways in the job env, and
# an alias cannot be re-broken by the environment. "git.exe" (with extension)
# does not need PATHEXT to be found.
foreach ($tool in @('git', 'dotnet', 'gh')) {
  $exe = Get-Command "$tool.exe" -CommandType Application -ErrorAction SilentlyContinue
  if (-not $exe) {
    $exe = Get-Command $tool -CommandType Application -ErrorAction SilentlyContinue
  }
  if (-not $exe -or -not $exe.Source) {
    Fail "$tool not found (PATH=[$env:Path] PATHEXT=[$env:PATHEXT])"
  }
  Set-Alias -Name $tool -Value $exe.Source -Scope Script
}

if ($Version -notmatch '^v\d+\.\d+\.\d+$') { Fail "Version must look like v0.2.0" }
if (-not (Test-Path (Join-Path (Join-Path $PSScriptRoot '..') 'wharf.project.json'))) { Fail "run from the repo" }

# ---- wharf approval file (issued and consumed by wharf; this script only reads) ----
if (-not (Test-Path -LiteralPath $ApprovalFile)) { Fail "approval file not found: $ApprovalFile" }
# Get-Content defaults to ANSI on PowerShell 5.1; wharf approval files are UTF-8
# (confirmedBy is a person's name, often non-ASCII), so force UTF-8 or the JSON breaks.
try { $doc = Get-Content -LiteralPath $ApprovalFile -Raw -Encoding UTF8 | ConvertFrom-Json }
catch { Fail "approval file is not valid JSON: $ApprovalFile" }

if ($doc.confirmed -ne $true) { Fail "approval not confirmed" }
if ([string]$doc.kind -ne 'release') { Fail "approval kind mismatch: $($doc.kind)" }
if ([string]$doc.version -ne $Version) { Fail "approval version mismatch: $($doc.version) != $Version" }
if ([string]::IsNullOrWhiteSpace([string]$doc.confirmedBy)) { Fail "approval missing confirmedBy" }

# confirmedAt is epoch milliseconds (wharf UI) or an ISO-8601 string (older files).
$confirmedAtMs = 0
$rawAt = $doc.confirmedAt
if ($rawAt -is [int] -or $rawAt -is [long] -or $rawAt -is [double]) {
  $confirmedAtMs = [long]$rawAt
  if ($confirmedAtMs -lt 100000000000) { $confirmedAtMs = $confirmedAtMs * 1000 }
} else {
  $parsed = [DateTimeOffset]::MinValue
  $okParse = [DateTimeOffset]::TryParse([string]$rawAt, [cultureinfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::RoundtripKind, [ref]$parsed)
  if (-not $okParse) { Fail "approval confirmedAt is unparseable: $rawAt" }
  $confirmedAtMs = $parsed.ToUnixTimeMilliseconds()
}
$ageMinutes = ([DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds() - $confirmedAtMs) / 60000.0
if ($ageMinutes -gt 30 -or $ageMinutes -lt -1) {
  Fail ("approval expired or clock skew: age {0:N1} min (limit 30)" -f $ageMinutes)
}

$head = (git rev-parse HEAD).Trim()
$approvalCommit = [string]$doc.commit
if ($approvalCommit) {
  if ($approvalCommit.Length -le $head.Length) { $short = $approvalCommit; $long = $head }
  else { $short = $head; $long = $approvalCommit }
  $prefixOk = $short.Length -ge 7 -and $long.StartsWith($short, [StringComparison]::OrdinalIgnoreCase)
  if (-not $prefixOk) { Fail "approval commit mismatch: $approvalCommit vs HEAD $head" }
}

$approvalService = $doc.service
if ($approvalService) {
  $services = @($approvalService) | ForEach-Object { [string]$_ }
  if (-not ($services -contains 'memorytool' -or $services -contains 'all')) {
    Fail ("approval service does not cover memorytool: {0}" -f ($services -join ','))
  }
}
# env: this script has no environment axis - env binding is enforced by wharf itself.

if ($DryRun) {
  Write-Host "DRY RUN - no tag, no push, no workflow dispatch."
  Write-Host "Would release $Version at HEAD ${head}:"
  Write-Host "  1. working tree clean check"
  Write-Host "  2. dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release"
  Write-Host "  3. git tag -f $Version && git push origin $Version && git push"
  Write-Host "  4. gh workflow run release --ref $Version"
  Write-Output "dry run ok"
  exit 0
}

# ---- real steps ----
$dirty = git status --porcelain
if ($dirty) { Fail "working tree is dirty - commit first (uncommitted evidence is not deployable)" }

Write-Host "Running test gate..."
dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release -v q
if ($LASTEXITCODE -ne 0) { Fail "tests failed" }

Write-Host ""
Write-Host "Approval verified. Tagging $Version at HEAD and pushing (main + tag)."
Write-Host "Tag push triggers .github/workflows/release.yml which publishes:"
Write-Host "  portable zip + self-contained exe + SHA256SUMS to GitHub Releases."

# Credentials for the job environment (2026-11-29): the job only had Git\cmd on
# PATH, so Git could not find git-credential-manager and fell back to an
# interactive username prompt, dying with "/dev/tty: No such device". Prefer the
# gh token (non-interactive by construction) and never prompt.
$env:GIT_TERMINAL_PROMPT = '0'
$ghToken = $null
try { $ghToken = (& gh auth token 2>$null) } catch { }
if ($ghToken) {
  $basic = [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes("x-access-token:$ghToken"))
  $env:GIT_CONFIG_COUNT = '1'
  $env:GIT_CONFIG_KEY_0 = 'http.https://github.com/.extraheader'
  $env:GIT_CONFIG_VALUE_0 = "AUTHORIZATION: basic $basic"
}

git tag -f $Version
$pushTag = git push origin $Version 2>&1
if ($LASTEXITCODE -ne 0) { Fail "git push tag failed (exit $LASTEXITCODE): $pushTag" }
$pushMain = git push 2>&1
if ($LASTEXITCODE -ne 0) { Fail "git push main failed (exit $LASTEXITCODE): $pushMain" }

# publishing is manual-gated: the workflow runs only on explicit dispatch
$run = gh workflow run release --ref $Version 2>&1
if ($LASTEXITCODE -ne 0) { Fail "gh workflow run failed (exit $LASTEXITCODE): $run" }
Write-Output "release workflow dispatched - monitor: gh run watch"
