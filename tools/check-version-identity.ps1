# Read-only version identity check (v0.66.0).
#
# Why: version numbers used to mean two things at once - a working milestone
# (PLAN-v0.45.0.md ...) and a shipped artifact. Result: v0.45-v0.52 and
# v0.55-v0.58 were never tagged, and CHANGELOG has a 0.49.0 section with no
# release. This script makes the two meanings explicit and checkable.
#
# Rules:
#   1. the csproj <Version> must appear in CHANGELOG
#   2. every CHANGELOG version except the pending csproj version must have a tag,
#      unless its heading is marked as not released ("not released", "merged into")
#   3. csproj version must not be older than the latest tag
#   4. winget/scoop manifests must not claim a version newer than the latest tag
#      (lagging behind is a note, not a failure: the manifest commit comes later)
#   5. -RequireRelease: csproj == latest tag and the GitHub release exists
#   6. -Candidate X.Y.Z (v0.68.0): pre-tag check - csproj == candidate and
#      CHANGELOG has a section for it (## [x.y.z] or ### x.y.z); no tag required yet
#
# Exit codes: 0 = consistent; 1 = mismatch; 2 = cannot determine (bad repo state).
param(
  [switch]$RequireRelease,
  [switch]$Remote,
  [string]$Candidate = ''
)
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

# v0.68.0: wharf's env whitelist rebuilds PATH; under it PowerShell could not resolve
# bare `git`/`gh` (reproduced 2026-12-14: the test-chain gate step exited 1 with
# "git is not recognized" while the same script passed in an interactive shell).
# Same contract as publish-release.ps1: force PATHEXT and alias tools to absolute paths.
$pathext = if ($env:PATHEXT) { $env:PATHEXT } else { '' }
if ($pathext -notmatch '(^|;)\.EXE(;|$)') {
  $env:PATHEXT = '.COM;.EXE;.BAT;.CMD;.VBS;.VBE;.JS;.JSE;.WSF;.WSH;.MSC'
}
function Add-ToolPath([string]$dir) {
  if (-not $dir -or -not (Test-Path -LiteralPath $dir)) { return }
  $current = if ($env:Path) { $env:Path } else { '' }
  if (-not ($current.Split(';') -contains $dir)) { $env:Path = "$dir;$env:Path" }
}
$programFiles64 = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
Add-ToolPath (Join-Path $programFiles64 'Git\cmd')
Add-ToolPath (Join-Path $programFiles64 'GitHub CLI')
Add-ToolPath 'C:\Program Files\Git\cmd'
Add-ToolPath 'C:\Program Files\GitHub CLI'
Add-ToolPath (Join-Path $env:LOCALAPPDATA 'Programs\Git\cmd')
foreach ($toolName in @('git', 'gh')) {
  $exe = @(Get-Command "$toolName.exe" -CommandType Application -ErrorAction SilentlyContinue) | Select-Object -First 1
  if (-not $exe) {
    $exe = @(Get-Command $toolName -CommandType Application -ErrorAction SilentlyContinue) | Select-Object -First 1
  }
  if ($exe -and $exe.Source) { Set-Alias -Name $toolName -Value ([string]$exe.Source) -Scope Script }
}
if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
  Write-Output "version-identity: git not found (PATH=[$env:Path] PATHEXT=[$env:PATHEXT])"
  exit 2
}

$problems = @()
$notes = @()

$csproj = Get-Content 'src/MemPilot.App/MemPilot.App.csproj' -Raw
$m = [regex]::Match($csproj, '<Version>([\d.]+)</Version>')
if (-not $m.Success) { Write-Output 'version-identity: no <Version> in MemPilot.App.csproj'; exit 2 }
$csprojVersion = $m.Groups[1].Value

# v0.79.0: Linux node project is released as the fifth asset and must share the same version.
$nodeCsprojPath = 'src/MemPilot.Node/MemPilot.Node.csproj'
if (Test-Path $nodeCsprojPath) {
  $nodeMatch = [regex]::Match((Get-Content $nodeCsprojPath -Raw), '<Version>([\d.]+)</Version>')
  if (-not $nodeMatch.Success) {
    $problems += "no <Version> in $nodeCsprojPath"
  } elseif ($nodeMatch.Groups[1].Value -ne $csprojVersion) {
    $problems += "MemPilot.Node.csproj version $($nodeMatch.Groups[1].Value) != MemPilot.App.csproj version $csprojVersion"
  }
}

$tags = @(git tag --list 'v*' |
  ForEach-Object { $_ -replace '^v', '' } |
  Where-Object { $_ -match '^\d+\.\d+\.\d+$' })
$latestTag = $tags | Sort-Object { [version]$_ } -Descending | Select-Object -First 1

$sections = @()
foreach ($line in (Get-Content 'CHANGELOG.md')) {
  $mm = [regex]::Match($line, '^##\s+\[(\d+\.\d+\.\d+)\](.*)$')
  if ($mm.Success) {
    $sections += [pscustomobject]@{
      Version = $mm.Groups[1].Value
      Exempt  = $mm.Groups[2].Value -match 'not released|merged into'
    }
  }
}

# 1. csproj version is documented (accept a milestone heading `### x.y.z` too:
#    during the candidate phase the release section may still sit under [Unreleased])
if (-not ($sections | Where-Object { $_.Version -eq $csprojVersion })) {
  $milestone = Select-String -Path 'CHANGELOG.md' -Pattern ("^###\s+" + [regex]::Escape($csprojVersion) + "\b") -Quiet
  if (-not $milestone) {
    $problems += "csproj version $csprojVersion has no CHANGELOG section"
  }
}

# 1b. -Candidate: the version about to be tagged must equal the csproj and have a section.
if ($Candidate) {
  $cand = $Candidate.TrimStart('v')
  if ($cand -notmatch '^\d+\.\d+\.\d+$') {
    Write-Output "version-identity: -Candidate must be x.y.z (got '$Candidate')"
    exit 2
  }
  if ($csprojVersion -ne $cand) {
    $problems += "candidate $cand != csproj $csprojVersion (bump the csproj before tagging)"
  }
  $released = $sections | Where-Object { $_.Version -eq $cand }
  $milestone = Select-String -Path 'CHANGELOG.md' -Pattern ("^###\s+" + [regex]::Escape($cand) + "\b") -Quiet
  if (-not $released -and -not $milestone) {
    $problems += "candidate $cand has no CHANGELOG section (## [$cand] or ### $cand)"
  }
  if ($tags -contains $cand) {
    $notes += "tag v$cand already exists; a re-release must not move a published identity"
  }
}

# 2. shipped CHANGELOG versions have tags
foreach ($s in $sections) {
  if ($s.Exempt -or $s.Version -eq $csprojVersion) { continue }
  if ($tags -notcontains $s.Version) {
    $problems += "CHANGELOG has $($s.Version) but no tag v$($s.Version) exists (mark the heading 'not released' if it shipped inside a later release)"
  }
}

# 2b. No leftover `## [Unreleased]` after release (v0.72.0)
# 2026-12-20 retro: 0.63-0.67 sat under [Unreleased] for two releases until fixed by hand.
# When csproj == latest tag the tree is the latest released state; a remaining [Unreleased]
# heading is drift. During development (csproj > latest tag) it stays allowed as a candidate section.
if ($latestTag -and ($csprojVersion -eq $latestTag)) {
  if (Select-String -Path 'CHANGELOG.md' -Pattern '^##\s+\[Unreleased\]' -Quiet) {
    $problems += "CHANGELOG still has a [Unreleased] section after v$latestTag was released (move those entries under the released version)"
  }
}

# 3. csproj is not behind the latest tag
if ($latestTag -and ([version]$csprojVersion -lt [version]$latestTag)) {
  $problems += "csproj $csprojVersion is older than the latest tag v$latestTag"
}

# 4. manifests do not claim a future release
$wingetDir = 'manifests/s/ShuiQiongChuYunQiShi/MemPilot'
$winget = if (Test-Path $wingetDir) {
  Get-ChildItem $wingetDir -Directory | ForEach-Object Name |
    Where-Object { $_ -match '^\d+\.\d+\.\d+$' } |
    Sort-Object { [version]$_ } -Descending | Select-Object -First 1
}
$scoop = if (Test-Path 'manifests/scoop/mempilot.json') {
  (Get-Content 'manifests/scoop/mempilot.json' -Raw | ConvertFrom-Json).version
}
foreach ($pair in @(@('winget', $winget), @('scoop', $scoop))) {
  $name = $pair[0]; $v = $pair[1]
  if (-not $v -or -not $latestTag) { continue }
  if ([version]$v -gt [version]$latestTag) {
    $problems += "$name manifest claims $v, newer than the latest tag v$latestTag"
  } elseif ([version]$v -lt [version]$latestTag) {
    $notes += "$name manifest $v lags the latest tag v$latestTag (expected until the manifest commit)"
  }
}

# 5. release existence (network) and strict equality
if ($Remote -or $RequireRelease) {
  if (-not $latestTag) { $problems += 'no tag to check on GitHub' }
  else {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
      gh release view "v$latestTag" --json tagName --jq '.tagName' 2>$null | Out-Null
      $ghExit = $LASTEXITCODE
    } finally { $ErrorActionPreference = $prev }
    if ($ghExit -ne 0) { $problems += "no GitHub release for v$latestTag" }
  }
}
if ($RequireRelease -and $latestTag -ne $csprojVersion) {
  $problems += "-RequireRelease: csproj $csprojVersion != latest tag v$latestTag"
}

$notes | ForEach-Object { Write-Host "note: $_" }
if ($problems) {
  $problems | ForEach-Object { Write-Host "MISMATCH: $_" }
  exit 1
}
Write-Output "version identity ok: csproj $csprojVersion, latest tag v$latestTag"
