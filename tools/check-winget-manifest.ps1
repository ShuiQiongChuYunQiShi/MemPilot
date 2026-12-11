# Verify a winget manifest against the published release (v0.66.0).
#
# Why: manifests are committed by hand after a release ("hash copied from the
# published asset") and CI ignores manifests/**, so a wrong hash is never caught.
#
# Default: downloads only SHA256SUMS.txt (small) and compares it with the
# manifest's InstallerSha256. -Full additionally downloads the exe and hashes it
# (62 MB - use it when you want to prove the checksum file itself).
#
# Usage: powershell tools/check-winget-manifest.ps1 [-Version v0.59.0] [-Full]
#        (default version: the latest tag)
# Exit codes: 0 = match; 1 = mismatch/missing; 2 = bad input or network/tool failure.
param([string]$Version = '', [switch]$Full)
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

if (-not $Version) {
  $prev = $ErrorActionPreference
  $ErrorActionPreference = 'Continue'
  try { $Version = (git describe --tags --abbrev=0 2>$null); $gitExit = $LASTEXITCODE }
  finally { $ErrorActionPreference = $prev }
  if ($gitExit -ne 0 -or -not $Version) { Write-Output 'winget-check: cannot determine latest tag'; exit 2 }
}
if ($Version -notmatch '^v\d+\.\d+\.\d+$') { Write-Output "winget-check: version must look like v0.59.0 (got '$Version')"; exit 2 }
$ver = $Version -replace '^v', ''

$dir = "manifests/s/ShuiQiongChuYunQiShi/MemPilot/$ver"
if (-not (Test-Path $dir)) { Write-Output "winget-check: no manifest directory $dir"; exit 1 }
$installer = Get-ChildItem $dir -Filter '*.installer.yaml' | Select-Object -First 1
if (-not $installer) { Write-Output "winget-check: no *.installer.yaml in $dir"; exit 1 }
$declared = [regex]::Match((Get-Content $installer.FullName -Raw), 'InstallerSha256:\s*([0-9a-fA-F]{64})').Groups[1].Value
if (-not $declared) { Write-Output "winget-check: InstallerSha256 not found in $($installer.Name)"; exit 1 }
$declared = $declared.ToLower()

$assetName = "MemPilot-$ver-win-x64.exe"
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("mempilot-winget-" + $ver)
New-Item -ItemType Directory -Path $tmp -Force | Out-Null
try {
  $patterns = if ($Full) { @('SHA256SUMS.txt', $assetName) } else { @('SHA256SUMS.txt') }
  foreach ($pattern in $patterns) {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { gh release download $Version --pattern $pattern --dir $tmp --clobber 2>$null; $ghExit = $LASTEXITCODE }
    finally { $ErrorActionPreference = $prev }
    if ($ghExit -ne 0) { Write-Output "winget-check: gh release download $pattern failed (exit $ghExit)"; exit 2 }
  }

  $sumLine = Get-Content (Join-Path $tmp 'SHA256SUMS.txt') |
    Where-Object { $_ -match [regex]::Escape($assetName) } | Select-Object -First 1
  if (-not $sumLine) { Write-Output "winget-check: $assetName not listed in SHA256SUMS.txt"; exit 1 }
  $fromSums = ($sumLine -split '\s+')[0].ToLower()

  if ($declared -ne $fromSums) {
    Write-Output "winget-check: MISMATCH manifest=$declared SHA256SUMS=$fromSums"
    exit 1
  }

  if ($Full) {
    $actual = (Get-FileHash (Join-Path $tmp $assetName) -Algorithm SHA256).Hash.ToLower()
    if ($actual -ne $declared) {
      Write-Output "winget-check: MISMATCH manifest=$declared actual=$actual"
      exit 1
    }
    Write-Output "winget-check ok (full): $Version $assetName $actual"
  } else {
    Write-Output "winget-check ok: $Version $assetName $fromSums (manifest matches SHA256SUMS; use -Full to hash the asset)"
  }
}
finally { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
