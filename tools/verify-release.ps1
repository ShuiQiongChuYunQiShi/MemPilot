# Non-interactive release verification (wharf release chain)
#
# Three modes:
#   -Version <vX.Y.Z>  (release assert)  verify the GIVEN version's release -- used by
#                                        wharf flows.release.assert
#   -Mode latest       (daily gate)      take the LATEST v* tag and verify its release
#   -Mode head         (post-release)    require HEAD to be exactly on a v* tag, then verify
#
# Why three modes: after a release there are usually more commits (docs/CI/notes), so HEAD
# is no longer the tag and a strict mode would be permanently red. The daily gate needs to
# be "stably green", otherwise people learn to ignore it.
# The release assert must verify "the version we just released" and must not guess with
# latest -- when re-releasing an older version, or when a newer tag appeared right after,
# latest would verify the wrong object.
param(
    [string]$Version = '',
    [ValidateSet('head', 'latest')]
    [string]$Mode = 'head'
)
# NOTE (2026-12-05): must be 'Continue', not 'Stop'.
# With 'Stop', a native command (gh/git) writing to stderr raises a terminating error and
# the script dies BEFORE any explicit `exit 1` -- and the process then reports exit code 0.
# Measured twice: `-Version v9.9.9` (release does not exist) printed the gh error and the
# caller saw EXIT=0, i.e. a missing release looked like success. That is exactly the
# "exit code != result" failure this script exists to prevent.
# With 'Continue' we keep going, then check $LASTEXITCODE explicitly and fail closed.
$ErrorActionPreference = 'Continue'
Set-Location (Join-Path $PSScriptRoot '..')

if ($Version) {
    # Explicit version wins: shape check only, never fall back to latest.
    if ($Version -notmatch '^v\d+\.\d+\.\d+$') {
        Write-Output "FAIL: -Version must be a semver tag like v1.2.3 (got: $Version)"
        exit 1
    }
    $tag = $Version
    Write-Output "target tag: $tag"
} elseif ($Mode -eq 'latest') {
    $tag = git describe --tags --abbrev=0 2>$null
    if (-not $tag -or $tag -notmatch '^v\d+\.\d+\.\d+$') { Write-Output "FAIL: no version tag found"; exit 1 }
    Write-Output "latest tag: $tag"
} else {
    $tag = git describe --tags --exact-match HEAD 2>$null
    if (-not $tag -or $tag -notmatch '^v\d+\.\d+\.\d+$') { Write-Output "FAIL: HEAD is not at a version tag"; exit 1 }
    Write-Output "HEAD tag: $tag"
}

$repo = (git remote get-url origin) -replace '.*github.com[/:]', '' -replace '\.git$', ''
# NOTE (2026-12-05): `gh release view` on a missing release writes to stderr and exits
# non-zero. With $ErrorActionPreference='Stop', PowerShell turns that native stderr into a
# terminating error BEFORE the `if (-not $release)` check runs -- and the process then exits
# with 0 (no explicit exit code), i.e. "release not found" would look like success.
# Measured: `-Version v9.9.9` printed the error and returned EXIT=0.
# Fix: capture exit code explicitly and fail closed on it.
$releaseJson = gh release view $tag -R $repo --json tagName,assets,isDraft 2>$null
$ghExit = $LASTEXITCODE
if ($ghExit -ne 0) { Write-Output "FAIL: no published release for $tag (gh exit $ghExit)"; exit 1 }
$release = $releaseJson | ConvertFrom-Json
if (-not $release -or $release.isDraft) { Write-Output "FAIL: no published release for $tag"; exit 1 }
Write-Output "release: $($release.tagName) published, assets:"
foreach ($a in $release.assets) { Write-Output ("  - " + $a.name + "  (" + [math]::Round($a.size / 1MB, 1) + " MB)") }

# v0.42.0：从"至少 3 个"改成**逐个断言必需资产**。
#
# 旧断言 `-lt 3` 是个下界：少了 setup.exe 但总数仍有 3（zip + exe + SHA256SUMS）时会
# 照样通过——而 README 把安装器列为 recommended，缺了它就是对外承诺落空。
# 断言具体文件名才能守住"用户点进去真的有东西下"。
$required = @(
  ('MemPilot-' + $tag.TrimStart('v') + '-portable.zip'),
  ('MemPilot-' + $tag.TrimStart('v') + '-win-x64.exe'),
  ('MemPilot-' + $tag.TrimStart('v') + '-setup.exe'),
  ('MemPilot-' + $tag.TrimStart('v') + '-linux-x64'),
  'SHA256SUMS.txt'
)
$names = @($release.assets | ForEach-Object { $_.name })
$missing = @($required | Where-Object { $names -notcontains $_ })
if ($missing.Count -gt 0) {
  Write-Output ("FAIL: missing asset(s): " + ($missing -join ', '))
  exit 1
}
Write-Output "all 5 required assets present"
$modeLabel = if ($Version) { 'version' } else { $Mode }
Write-Output "RELEASE VERIFIED ($modeLabel)"
