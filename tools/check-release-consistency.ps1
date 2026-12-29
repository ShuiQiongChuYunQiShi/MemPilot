# Release consistency gate (v0.105.0, D09/D21/S6/S12/S14).
#
# Validates that the structured release facts (docs/release-facts.json),
# git tags, CHANGELOG, RELEASE-READINESS, PLAN and ROADMAP baselines agree.
# Exit codes: 0 = consistent; 1 = mismatch; 2 = cannot read inputs.
param(
  [string]$Root = '',
  [string]$Tags = ''
)
$ErrorActionPreference = 'Stop'
if ($Root) { Set-Location $Root } else { Set-Location (Join-Path $PSScriptRoot '..') }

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
Add-ToolPath 'C:\Program Files\Git\cmd'
Add-ToolPath (Join-Path $env:LOCALAPPDATA 'Programs\Git\cmd')
$gitExe = @(Get-Command 'git.exe' -CommandType Application -ErrorAction SilentlyContinue) | Select-Object -First 1
if (-not $gitExe) { $gitExe = @(Get-Command 'git' -CommandType Application -ErrorAction SilentlyContinue) | Select-Object -First 1 }
if ($gitExe -and $gitExe.Source) { Set-Alias -Name git -Value ([string]$gitExe.Source) -Scope Script }

function Read-Text([string]$path) {
  if (-not (Test-Path -LiteralPath $path)) { return $null }
  return [IO.File]::ReadAllText((Resolve-Path -LiteralPath $path).Path, [Text.Encoding]::UTF8)
}

function Get-VersionSection([string]$text, [string]$headingPattern) {
  $lines = $text -replace "`r`n", "`n" -split "`n"
  $start = -1
  for ($i = 0; $i -lt $lines.Length; $i++) {
    if ($lines[$i] -match $headingPattern) { $start = $i; break }
  }
  if ($start -lt 0) { return $null }
  $end = $lines.Length
  for ($i = $start + 1; $i -lt $lines.Length; $i++) {
    if ($lines[$i] -match '^##\s') { $end = $i; break }
  }
  return ($lines[$start..($end - 1)] -join "`n")
}

function Test-NonEmptyList($obj, [string]$name) {
  if ($null -eq $obj) { return $false }
  if (-not ($obj.PSObject.Properties.Name -contains $name)) { return $false }
  $v = $obj.$name
  if ($null -eq $v) { return $false }
  $items = @($v) | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) }
  return (@($items).Count -gt 0)
}

$problems = @()
$factsPath = 'docs/release-facts.json'
$factsText = Read-Text $factsPath
if (-not $factsText) { Write-Output "release-consistency: missing $factsPath"; exit 2 }
try { $facts = $factsText | ConvertFrom-Json }
catch { Write-Output "release-consistency: invalid JSON in $factsPath"; exit 2 }

if ($Tags) {
  $tagList = @($Tags.Split(',') | ForEach-Object { $_.Trim() -replace '^[vV]', '' } | Where-Object { $_ })
} else {
  $tagList = @(& git tag --list 'v*' 2>$null | ForEach-Object { $_ -replace '^v', '' } | Where-Object { $_ -match '^\d+\.\d+\.\d+$' })
}

$changelog = Read-Text 'CHANGELOG.md'
$rrZh = Read-Text 'docs/RELEASE-READINESS.md'
$rrEn = Read-Text 'docs/RELEASE-READINESS.en.md'
$roadZh = Read-Text 'docs/ROADMAP-v0.33-plus.md'
$roadEn = Read-Text 'docs/ROADMAP-v0.33-plus.en.md'
foreach ($pair in @(@('CHANGELOG.md', $changelog), @('docs/RELEASE-READINESS.md', $rrZh), @('docs/RELEASE-READINESS.en.md', $rrEn),
                    @('docs/ROADMAP-v0.33-plus.md', $roadZh), @('docs/ROADMAP-v0.33-plus.en.md', $roadEn))) {
  if (-not $pair[1]) { $problems += ("missing required document: " + $pair[0]) }
}

$releases = @($facts.releases)
$released = @($releases | Where-Object { $_.status -eq 'released' })
$candidates = @($releases | Where-Object { $_.status -eq 'candidate' })
if ($released.Count -eq 0) { $problems += 'release-facts.json has no released entries' }
$latest = [string]$facts.latestReleased
if (-not $latest) { $problems += 'release-facts.json missing latestReleased' }

$maxReleased = $released | ForEach-Object { [version]$_.version } | Sort-Object -Descending | Select-Object -First 1
if ($maxReleased -and $latest -and ([version]$latest -ne $maxReleased)) {
  $problems += "latestReleased $latest != max released entry $maxReleased"
}
$tagVersions = $tagList | Sort-Object { [version]$_ } -Descending
$maxTag = $tagVersions | Select-Object -First 1
if ($tagVersions -and $latest -and $maxTag -ne $latest) {
  $problems += "latestReleased $latest != latest tag v$maxTag"
}

foreach ($r in $released) {
  $ver = [string]$r.version
  if (-not $ver) { $problems += 'released entry missing version'; continue }
  if ([string]$r.tag -ne "v$ver") { $problems += "release $ver tag field must be v$ver (got $($r.tag))" }
  if (@($tagList) -notcontains $ver) { $problems += "release $ver has no git tag v$ver" }
  if ([int]$r.tests -le 0) { $problems += "release $ver tests must be a positive number" }

  if ($changelog) {
    $sec = Get-VersionSection $changelog ("^##\s+\[" + [regex]::Escape($ver) + "\](.*)$")
    if (-not $sec) { $problems += "CHANGELOG has no ## [$ver] section" }
    else {
      $body = $sec -replace "(?m)^##\s+\[[^\]]+\].*$", ''
      if ($body -match '(?i)release preparation only|release approval deferred|not released|candidate') {
        $problems += "CHANGELOG $ver is marked as released but its section still says deferred/not released/candidate"
      }
    }
  }

  if ($ver -eq $latest) {
    foreach ($pair in @(@('RELEASE-READINESS.md', $rrZh, '未发布'), @('RELEASE-READINESS.en.md', $rrEn, 'not released'))) {
      if (-not $pair[1]) { continue }
      $secRr = Get-VersionSection $pair[1] ("^##\s+v?" + [regex]::Escape($ver) + "\b")
      if (-not $secRr) { $problems += ($pair[0] + " has no section for latest release v$ver") }
      else {
        $headingRr = (($secRr -replace "`r`n", "`n") -split "`n")[0]
        if ($headingRr -match ('(?i)' + [regex]::Escape($pair[2]) + '|candidate')) {
          $problems += ($pair[0] + " latest release v$ver heading still marked candidate/not released")
        }
        if ($secRr -notmatch [string]$r.tests) {
          $problems += ($pair[0] + " does not mention the release test count $($r.tests)")
        }
        if ($secRr -match '本次发布\*\*未\*\*更新|本次未更新|not updated this release') {
          $problems += ($pair[0] + " latest release section still says compute-160 was not updated")
        }
      }
    }

    $planPath = "docs/PLAN-v$ver.md"
    $plan = Read-Text $planPath
    if (-not $plan) { $problems += "missing PLAN for latest release: $planPath" }
    else {
      $head = (($plan -replace "`r`n", "`n" -split "`n") | Select-Object -First 8) -join "`n"
      if ($head -notmatch '状态') { $problems += "$planPath missing 状态 line" }
      if ($head -match '🚧') { $problems += "$planPath still in progress for released version $ver" }
      if ($plan -notmatch ([regex]::Escape([string]$r.tests) + '\s*passed')) {
        $problems += "$planPath does not match release test count $($r.tests) passed"
      }
    }

    if (-not (Test-NonEmptyList $r 'verified')) { $problems += "release $ver missing verified[] evidence" }
    if (-not (Test-NonEmptyList $r 'unverified')) { $problems += "release $ver missing unverified[] evidence" }
  }

  if (-not (Test-NonEmptyList $r 'verified') -and $ver -ne $latest) {
    $problems += "release $ver missing verified[] evidence"
  }
}

foreach ($c in $candidates) {
  $ver = [string]$c.version
  if (-not $ver) { continue }
  if (@($tagList) -contains $ver) { $problems += "candidate $ver already has tag v$ver; mark it released in release-facts.json" }
  if ($changelog) {
    $milestone = Get-VersionSection $changelog ("^##\s+\[" + [regex]::Escape($ver) + "\]|^###\s+" + [regex]::Escape($ver) + "\b")
    if (-not $milestone) { $problems += "candidate $ver has no CHANGELOG section (## [$ver] or ### $ver)" }
  }
}

if ($roadZh) {
  if ($latest -and $roadZh -notmatch ('v' + [regex]::Escape($latest))) {
    $problems += "ROADMAP (zh) does not mention latest release v$latest"
  }
  if ($roadZh -match '后续统一进入发布审批') { $problems += 'ROADMAP (zh) still says 后续统一进入发布审批' }
}
if ($roadEn) {
  if ($latest -and $roadEn -notmatch ('v' + [regex]::Escape($latest))) {
    $problems += "ROADMAP (en) does not mention latest release v$latest"
  }
}

$manifestDir = 'manifests/s/ShuiQiongChuYunQiShi/MemPilot'
if (Test-Path $manifestDir) {
  $manifestLatest = Get-ChildItem $manifestDir -Directory | ForEach-Object Name |
    Where-Object { $_ -match '^\d+\.\d+\.\d+$' } |
    Sort-Object { [version]$_ } -Descending | Select-Object -First 1
  if ($roadZh -and $roadZh -match '最新\s*`?(\d+\.\d+\.\d+)`?') {
    $docManifest = $Matches[1]
    if ($docManifest -ne $manifestLatest) {
      $problems += "ROADMAP (zh) says latest manifest $docManifest, actual is $manifestLatest"
    }
  } elseif ($roadZh) { $problems += 'ROADMAP (zh) fact baseline does not state latest manifest version' }
  if ($roadEn -and $roadEn -match 'newest\s*`?(\d+\.\d+\.\d+)`?') {
    $docManifestEn = $Matches[1]
    if ($docManifestEn -ne $manifestLatest) {
      $problems += "ROADMAP (en) says newest manifest $docManifestEn, actual is $manifestLatest"
    }
  } elseif ($roadEn) { $problems += 'ROADMAP (en) fact baseline does not state newest manifest version' }
}

$planE = Read-Text 'docs/PLAN-E-LEASE-ROLLOUT.md'
if ($planE -and $planE -match '未 push、未打 tag、未发布') {
  $problems += 'PLAN-E-LEASE-ROLLOUT.md still says 未 push、未打 tag、未发布 for a completed release'
}

if ($problems.Count -gt 0) {
  $problems | ForEach-Object { Write-Output ("MISMATCH: " + $_) }
  Write-Output ("release consistency FAILED: " + $problems.Count + " problem(s)")
  exit 1
}
$latestEntry = $released | Where-Object { $_.version -eq $latest } | Select-Object -First 1
Write-Output ("release consistency ok: latest released v$latest; verified " + @($latestEntry.verified).Count + ", unverified " + @($latestEntry.unverified).Count)
