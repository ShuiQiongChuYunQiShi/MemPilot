# Non-interactive release publisher for the wharf approval chain.
# Approval, audit and ledger belong to wharf (integration spec 4.7); this script
# only executes the real steps: verify the wharf-signed approval file, test gate,
# tag, dispatch. It never reads stdin - falling back to "type yes" would turn the
# gate into a bypass.
param(
  [Parameter(Mandatory = $true)][string]$Version,
  [string]$ApprovalFile,
  [switch]$DryRun,
  # Environment self-check (no approval, no tag, no push): verifies tool
  # resolution, credentials and network from inside the wharf job environment.
  [switch]$Probe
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
# does not need PATHEXT to be found. Take the FIRST match: adding both Git\cmd
# and Git\mingw64\bin makes Get-Command return an array, and Set-Alias needs a
# scalar path.
foreach ($tool in @('git', 'dotnet', 'gh')) {
  $exe = @(Get-Command "$tool.exe" -CommandType Application -ErrorAction SilentlyContinue) | Select-Object -First 1
  if (-not $exe) {
    $exe = @(Get-Command $tool -CommandType Application -ErrorAction SilentlyContinue) | Select-Object -First 1
  }
  if (-not $exe -or -not $exe.Source) {
    Fail "$tool not found (PATH=[$env:Path] PATHEXT=[$env:PATHEXT])"
  }
  Set-Alias -Name $tool -Value ([string]$exe.Source) -Scope Script
}

# ---- non-interactive git credentials (job env has no tty) ----
# The job PATH only had Git\cmd, so git could not find git-credential-manager
# and fell back to an interactive username prompt ("/dev/tty: No such device").
# Prefer the gh token (non-interactive by construction) and never prompt.
$env:GIT_TERMINAL_PROMPT = '0'
$ghToken = $null
try { $ghToken = (& gh auth token 2>$null) } catch { }
if ($ghToken) {
  $basic = [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes("x-access-token:$ghToken"))
  $env:GIT_CONFIG_COUNT = '1'
  $env:GIT_CONFIG_KEY_0 = 'http.https://github.com/.extraheader'
  $env:GIT_CONFIG_VALUE_0 = "AUTHORIZATION: basic $basic"
}

# v0.72.0：入口接受 `0.71.0` 与 `v0.71.0` 两种形态，统一归一化为 vX.Y.Z。
# 两次事故（2026-12-04 的 0.33.0、2026-12-20 的 0.71.0）都是 `wharf release --version`
# 不带 v 传进来：`wharf version start` 会归一化，但 `wharf release` 把原样传给 provider。
# 失败发生在人已在看板点过批准之后——一次无效的人工往返 + 审批被消耗。
# v0.33.0 时的选择是"拒收、不自动补 v"（怕审批 version 与实际 tag 漂移）；实测这代价
# 更高。现在：
#   - 入口只做形态归一化（vX.Y.Z），不改版本数字；
#   - 审批校验用「去前导 v 后相等」比较（见下方 approval version 检查），
#     审批里写 0.71.0 还是 v0.71.0 都能对上；
#   - tag / workflow ref / verify-release 一律用 vX.Y.Z。
$rawVersion = [string]$Version
if ($rawVersion -notmatch '^[vV]?\d+\.\d+\.\d+$') {
  Fail ("Version must be like v0.33.0 (got '{0}'). Re-run: wharf release memorytool --version v{0}" -f $rawVersion)
}
$Version = 'v' + ($rawVersion -replace '^[vV]', '')
if ($Version -ne $rawVersion) { Write-Host "version normalized: $rawVersion -> $Version" }
if (-not (Test-Path (Join-Path (Join-Path $PSScriptRoot '..') 'wharf.project.json'))) { Fail "run from the repo" }

# v0.72.0：发布 job 的 git push 增加有限重试。
# 2026-12-20 代理 7890 到 GitHub 瞬时 TLS EOF（"TLS connect error: ... unexpected eof"）让
# 85.8s 的 job 在 git push main 失败、审批被消耗。push 是幂等的：第一次其实已成功时，
# 重试只会得到 "Everything up-to-date"（exit 0），不会重复建 tag / 重复提交。
function Push-WithRetry([string[]]$GitArgs, [string]$Label) {
  $backoff = @(5, 15)
  for ($attempt = 1; $attempt -le 3; $attempt++) {
    Write-Host ("  git push {0} (attempt {1}/3)..." -f $Label, $attempt)
    & git @GitArgs
    if ($LASTEXITCODE -eq 0) { return $true }
    if ($attempt -lt 3) {
      $wait = $backoff[$attempt - 1]
      Write-Host ("  git push {0} failed (exit {1}); retrying in {2}s" -f $Label, $LASTEXITCODE, $wait)
      Start-Sleep -Seconds $wait
    }
  }
  return $false
}

# ---- environment self-check (no approval needed) ----
# Run this from the wharf job environment before asking a human to approve:
# it exercises exactly the same tool/credential/network path the real release uses.
if ($Probe) {
  Write-Host "PROBE - environment self-check (no approval, no tag, no push)."
  git push --dry-run origin main
  if ($LASTEXITCODE -ne 0) { Fail "probe: git push --dry-run failed (exit $LASTEXITCODE)" }
  Write-Host "  [ok] git push --dry-run (credentials + network)"
  gh auth status > $null 2> $null
  if ($LASTEXITCODE -ne 0) { Fail "probe: gh auth status failed (exit $LASTEXITCODE)" }
  Write-Host "  [ok] gh auth status"
  # v0.63.0: the release gate reads CI status; prove gh can read it from here.
  # origin/main is the commit CI has actually run on (HEAD may be unpushed).
  powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'check-ci-status.ps1') -Commit origin/main
  if ($LASTEXITCODE -ne 0) { Fail "probe: CI is not green for origin/main (or gh cannot read it)" }
  Write-Host "  [ok] CI green on origin/main"
  Write-Output "probe ok"
  exit 0
}
if (-not $ApprovalFile) { Fail "ApprovalFile is required for a release (or use -Probe)" }

# ---- wharf approval file (issued and consumed by wharf; this script only reads) ----
if (-not (Test-Path -LiteralPath $ApprovalFile)) { Fail "approval file not found: $ApprovalFile" }
# Get-Content defaults to ANSI on PowerShell 5.1; wharf approval files are UTF-8
# (confirmedBy is a person's name, often non-ASCII), so force UTF-8 or the JSON breaks.
try { $doc = Get-Content -LiteralPath $ApprovalFile -Raw -Encoding UTF8 | ConvertFrom-Json }
catch { Fail "approval file is not valid JSON: $ApprovalFile" }

if ($doc.confirmed -ne $true) { Fail "approval not confirmed" }
if ([string]$doc.kind -ne 'release') { Fail "approval kind mismatch: $($doc.kind)" }
# v0.72.0：审批里的 version 可能是 0.71.0 或 v0.71.0（取决于 wharf release 收到的形态）。
# 去前导 v 后做等值比较——只比形态，不比数字；tag/workflow 始终用归一化后的 $Version。
$approvalVersionNorm = (([string]$doc.version).Trim() -replace '^[vV]', '')
if ($approvalVersionNorm -ne ($Version -replace '^v', '')) {
  Fail "approval version mismatch: $($doc.version) != $Version"
}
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
# v0.105.0 (D08): fail-closed. Older approvals without commit/service used to be
# accepted (fail-open); an approval must bind the exact HEAD and cover memorytool.
if ([string]::IsNullOrWhiteSpace($approvalCommit)) {
  Fail "approval missing commit (fail-closed: approval must bind the exact HEAD)"
}
if ($approvalCommit.Length -le $head.Length) { $short = $approvalCommit; $long = $head }
else { $short = $head; $long = $approvalCommit }
$prefixOk = $short.Length -ge 7 -and $long.StartsWith($short, [StringComparison]::OrdinalIgnoreCase)
if (-not $prefixOk) { Fail "approval commit mismatch: $approvalCommit vs HEAD $head" }

$approvalService = $doc.service
if ([string]::IsNullOrWhiteSpace([string]$approvalService) -or @($approvalService).Count -eq 0) {
  Fail "approval missing service (fail-closed: approval must name memorytool or all)"
}
$services = @($approvalService) | ForEach-Object { [string]$_ }
if (-not ($services -contains 'memorytool' -or $services -contains 'all')) {
  Fail ("approval service does not cover memorytool: {0}" -f ($services -join ','))
}
# env: this script has no environment axis - env binding is enforced by wharf itself.

# v0.68.0（Q09）：候选核对必须在任何 tag 动作之前。
# 旧链只在公开后跑 -RequireRelease —— 版本错配时"先公开、后失败"。
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'check-version-identity.ps1') -Candidate $Version
if ($LASTEXITCODE -ne 0) {
  Fail "candidate version identity check failed for $Version (csproj/CHANGELOG mismatch); nothing was tagged"
}
Write-Host "  [ok] candidate version identity: $Version"

# v0.105.0 (D09/D21/D10): published-doc consistency + single-day release rhythm.
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'check-release-consistency.ps1')
if ($LASTEXITCODE -ne 0) {
  Fail "release consistency check failed for $Version; nothing was tagged"
}
Write-Host "  [ok] release consistency"
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'check-release-rhythm.ps1') -Version $Version
if ($LASTEXITCODE -ne 0) {
  Fail "release rhythm check failed for $Version; nothing was tagged"
}
Write-Host "  [ok] release rhythm ($Version)"

if ($DryRun) {
  Write-Host "DRY RUN - full environment rehearsal (no tag, no real push, no dispatch)."
  Write-Host "Would release $Version at HEAD ${head}:"
  # Exercise the same dependencies the real run uses, so environment gaps show
  # up here instead of after a human has approved a real release.
  # NOTE: do not capture native stderr with 2>&1 - under $ErrorActionPreference
  # = 'Stop' PowerShell 5.1 turns it into a terminating NativeCommandError even
  # when the command succeeded.
  git push --dry-run origin main
  if ($LASTEXITCODE -ne 0) { Fail "dry-run git push failed (exit $LASTEXITCODE)" }
  Write-Host "  [ok] git push --dry-run (credentials + network)"
  # Silent: gh auth status prints a token prefix, which must not land in job logs.
  gh auth status > $null 2> $null
  if ($LASTEXITCODE -ne 0) { Fail "gh auth status failed (exit $LASTEXITCODE)" }
  Write-Host "  [ok] gh auth status"
  Write-Host "  1. working tree clean check"
  Write-Host "  2. dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release"
  Write-Host "  3. git push (main) && wait for CI green on HEAD"
  Write-Host "  4. git tag -f $Version && git push origin $Version"
  Write-Host "  5. gh workflow run release --ref $Version"
  Write-Host "  6. wait for release assets && verify-release.ps1 -Version $Version"
  Write-Output "dry run ok"
  exit 0
}

# ---- real steps ----
$dirty = git status --porcelain
if ($dirty) { Fail "working tree is dirty - commit first (uncommitted evidence is not deployable)" }

Write-Host "Running test gate..."
dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release -v q
if ($LASTEXITCODE -ne 0) { Fail "tests failed" }

# v0.105.0 (S7): full mutation gate (anchors unique + control green + mutated red).
Write-Host "Running mutation gate (full registry)..."
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'mutation-check.ps1')
if ($LASTEXITCODE -ne 0) { Fail "mutation gate failed - refusing to tag" }
Write-Host "  [ok] mutation gate (full)"

Write-Host ""
Write-Host "Approval verified. Tagging $Version at HEAD and pushing (main + tag)."
Write-Host "Tag push triggers .github/workflows/release.yml which publishes:"
Write-Host "  portable zip + self-contained exe + SHA256SUMS to GitHub Releases."

# v0.43.1：**推送时不能盲信全局 git 代理配置**。
#
# 缺陷现场（2026-12-07，连续两次发布失败）：
#   第一次  fatal: ... over proxy 127.0.0.1 ... Could not connect to server
#   第二次  fatal: ... TLS connect error: unexpected eof while reading
# 两次都是 `git push origin <tag>` 挂掉，而 `gh run list` / `gh api` 同时是通的。
# 根因：全局 git config 里写着 http.proxy=127.0.0.1:7890，而 FlClash 时开时关。
# 代理开着时走它没问题；关掉的瞬间 git 报连接拒绝，半开时 TLS 被掐断。
#
# 修法：先探测 7890 是否真的在监听。
#   · 在听 → 走代理（用户配置有效，别篡改）
#   · 不在听 → 本轮 push 用 `-c http.proxy=` / `-c https.proxy=` 显式绕过
# 只在本次命令生效，**不改用户的全局配置**——那是用户的东西。
$proxyLive = $false
try {
    $tcp = New-Object System.Net.Sockets.TcpClient
    $tcp.Connect('127.0.0.1', 7890)
    $proxyLive = $tcp.Connected
    $tcp.Close()
} catch { $proxyLive = $false }

$gitProxyArgs = @()
if ($proxyLive) {
    Write-Host "git proxy: 127.0.0.1:7890 在监听，沿用全局配置"
} else {
    Write-Host "git proxy: 127.0.0.1:7890 未监听，本次推送显式直连（不改全局配置）"
    $gitProxyArgs = @('-c', 'http.proxy=', '-c', 'https.proxy=')
}

# v0.63.0：先推 main、等 CI 绿，再打 tag。CI 门禁必须作用于将被发布的那个 commit；
# 旧顺序（tag -> push tag -> push main -> dispatch）会在 CI 还没跑完时就 dispatch release。
if (-not (Push-WithRetry ($gitProxyArgs + @('push')) 'main')) {
  Fail "git push main failed after 3 attempts"
}
Write-Host "waiting for CI to finish on HEAD..."
powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'check-ci-status.ps1') -Commit HEAD -Wait
if ($LASTEXITCODE -ne 0) { Fail "CI is not green for HEAD - refusing to tag or release" }

git tag -f $Version
if (-not (Push-WithRetry ($gitProxyArgs + @('push', 'origin', $Version)) 'tag')) {
  Fail "git push tag failed after 3 attempts"
}

# publishing is manual-gated: the workflow runs only on explicit dispatch.
#
# `gh workflow run <file>` 会先 GET /actions/workflows 解析文件名，实测在弱网下
# 返回 "unexpected EOF" 直接失败（2026-12-07）。直接打 dispatch 端点少一次往返，
# 也少一个会坏的中间步骤。
$repo = (git remote get-url origin) -replace '.*github\.com[/:]', '' -replace '\.git$', ''
if (-not $repo) { Fail "cannot derive owner/repo from git remote" }
gh api -X POST "repos/$repo/actions/workflows/release.yml/dispatches" -f "ref=$Version" | Out-Null
if ($LASTEXITCODE -ne 0) { Fail "gh workflow dispatch failed (exit $LASTEXITCODE)" }
Write-Output "release workflow dispatched - waiting for assets..."

# v0.63.0：发布后立刻校验产物。v0.43.0 的 verifier 自己解析失败，却因为没人跑它而
# 无人知道；现在资产不齐发布会在这里失败。
#
# v0.68.0（2026-12-14 真实现场）：PS 5.1 + $ErrorActionPreference='Stop' 下，`gh` 在
# release 还没建好时写 stderr 会被当成终止错误——job 在 dispatch 后立刻 exit 1（tag 已推、
# workflow 仍在正常构建），看板显示 failed 而发布其实正在进行。等待窗口内必须放松偏好、
# 显式读 $LASTEXITCODE，超时用 exit 1 而不是 Write-Error。
$deadline = (Get-Date).AddMinutes(20)
$prevEap = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
try {
  # v0.77.1 (2026-12-22 real incident): the v0.77.0 job passed this wait the second the
  # assets appeared while the release was still a draft; verify-release then saw
  # isDraft=true and reported "no published release" -> job recorded failed although the
  # release was in fact published and verified. Wait for a PUBLISHED (non-draft) release,
  # not merely for assets being visible.
  while ($true) {
    $isDraft = gh release view $Version --json isDraft --jq '.isDraft' 2>$null
    if ($LASTEXITCODE -eq 0 -and "$isDraft".Trim() -eq 'false') { break }
    if ((Get-Date) -gt $deadline) {
      Write-Output "FAIL: timed out waiting for release $Version"
      exit 1
    }
    Start-Sleep -Seconds 20
  }
}
finally { $ErrorActionPreference = $prevEap }
powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'verify-release.ps1') -Version $Version
if ($LASTEXITCODE -ne 0) { Fail "release verification failed for $Version" }

# v0.66.0：版本身份核对（csproj == 最新 tag，且 release 存在）。
powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'check-version-identity.ps1') -RequireRelease
if ($LASTEXITCODE -ne 0) { Fail "version identity check failed for $Version" }
Write-Output "release $Version verified"
