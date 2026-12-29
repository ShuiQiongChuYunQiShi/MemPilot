# Release rhythm gate (v0.105.0, D10/S10): at most two version tags per local day.
# Usage: check-release-rhythm.ps1 -Version v0.105.0 [-Date yyyy-MM-dd] [-Root <repo>]
param(
  [string]$Version = '',
  [string]$Date = '',
  [string]$Root = ''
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
if (-not $gitExe -or -not $gitExe.Source) { Write-Output 'release-rhythm: git not found'; exit 2 }
Set-Alias -Name git -Value ([string]$gitExe.Source) -Scope Script

$day = if ($Date) { $Date } else { (Get-Date).ToString('yyyy-MM-dd') }
$target = if ($Version) { 'v' + ($Version -replace '^[vV]', '') } else { '' }
$lines = @(& git for-each-ref --format='%(refname:short)|%(creatordate:short)' refs/tags 2>$null)
$sameDay = @($lines | Where-Object {
  $parts = $_ -split '\|', 2
  $parts.Count -eq 2 -and $parts[1] -eq $day -and $parts[0] -ne $target
})
if ($sameDay.Count -ge 2) {
  Write-Output ("release-rhythm: {0} tag(s) already created on {1} (limit 2/day); refusing to add {2}" -f $sameDay.Count, $day, $target)
  exit 1
}
Write-Output ("release rhythm ok: {0} existing tag(s) on {1}, limit 2/day ({2})" -f $sameDay.Count, $day, $target)
exit 0
