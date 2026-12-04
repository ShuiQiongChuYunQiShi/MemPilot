# 生成 winget manifest（三件套）。发版之后再跑一次即可。
#
# 为什么需要脚本：InstallerSha256 必须来自**已发布**的真实资产，手抄 64 位 hash
# 极易出错，而 winget-pkgs 的审核会因为一个字符不匹配直接拒绝。
#
# 用法（发布 v0.33.0 之后）：
#   pwsh tools/gen-winget-manifest.ps1 -Version 0.33.0
#   pwsh tools/gen-winget-manifest.ps1 -Version 0.33.0 -Sha256 <hex>   # 已算好 hash
#
# 产出：manifests/s/ShuiQiongChuYunQiShi/MemPilot/<ver>/ 下的四个文件
#   <id>.yaml                 version
#   <id>.installer.yaml       installer（portable）
#   <id>.locale.en-US.yaml    defaultLocale
#   <id>.locale.zh-CN.yaml    第二语言
#
# 提交到 microsoft/winget-pkgs 时，把整个 <ver>/ 目录复制到对应路径即可。

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Sha256 = "",
    [string]$Repo = "ShuiQiongChuYunQiShi/MemPilot",
    [string]$PackageId = "ShuiQiongChuYunQiShi.MemPilot",
    [string]$SchemaVersion = "1.10.0"
)

$ErrorActionPreference = 'Stop'

$tag = "v$Version"
$assetName = "MemPilot-$Version-win-x64.exe"
$assetUrl = "https://github.com/$Repo/releases/download/$tag/$assetName"
$releaseNotesUrl = "https://github.com/$Repo/releases/tag/$tag"
$repoUrl = "https://github.com/$Repo"

# ---- hash：要么显式传入，要么从已发布资产下载计算 ----
if (-not $Sha256) {
    Write-Host "未提供 -Sha256，从 $assetUrl 下载计算…"
    $tmp = Join-Path ([IO.Path]::GetTempPath()) $assetName
    try {
        # 走 TLS1.2，避免老 PowerShell 默认协议被拒
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $assetUrl -OutFile $tmp -UseBasicParsing
        $Sha256 = (Get-FileHash -Path $tmp -Algorithm SHA256).Hash.ToLowerInvariant()
        Write-Host "SHA256 = $Sha256"
    }
    finally {
        if (Test-Path $tmp) { Remove-Item $tmp -Force -ErrorAction SilentlyContinue }
    }
}

$Sha256 = $Sha256.ToLowerInvariant()
if ($Sha256 -notmatch '^[0-9a-f]{64}$') {
    throw "SHA256 格式不对（需要 64 位小写 hex）：$Sha256"
}

$outDir = Join-Path $PSScriptRoot "..\manifests\s\ShuiQiongChuYunQiShi\MemPilot\$Version"

# 保护：已存在的版本目录绝不覆盖。历史 manifest 是已提交给 winget-pkgs 的记录，
# 用它重新生成会改掉 schema 版本与措辞，等于篡改历史（2026-12-04 踩过一次：
# 用 0.26.0 做回归验证，把已提交的三个文件全改了）。
if (Test-Path $outDir) {
    $existing = @(Get-ChildItem -Path $outDir -Filter '*.yaml' -ErrorAction SilentlyContinue)
    if ($existing.Count -gt 0) {
        throw "目录已存在且有 $($existing.Count) 个 manifest，拒绝覆盖：$outDir`n" +
              "如果要重新生成某个版本，先手动删除该目录。"
    }
}
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$enc = New-Object System.Text.UTF8Encoding($false)   # 无 BOM：winget-pkgs 的 lint 不接受 BOM

function Write-Manifest([string]$name, [string]$content) {
    $path = Join-Path $outDir $name
    [IO.File]::WriteAllText($path, $content, $enc)
    Write-Host "  → $name"
}

# ---- 1) version ----
Write-Manifest "${PackageId}.yaml" @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.version.$SchemaVersion.schema.json
PackageIdentifier: $PackageId
PackageVersion: $Version
DefaultLocale: en-US
ManifestType: version
ManifestVersion: $SchemaVersion
"@

# ---- 2) installer（portable：解出一个 exe 并把 moniker 放进 PATH）----
Write-Manifest "${PackageId}.installer.yaml" @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.installer.$SchemaVersion.schema.json
PackageIdentifier: $PackageId
PackageVersion: $Version
InstallerType: portable
MinimumOSVersion: 10.0.17763.0
Installers:
  - Architecture: x64
    InstallerUrl: $assetUrl
    InstallerSha256: $Sha256
    Commands:
      - mempilot
    # 单文件 exe：winget 直接放到 Links 目录，不需要安装流程
    InstallerSwitches:
      Silent: ""
      SilentWithProgress: ""
ManifestType: installer
ManifestVersion: $SchemaVersion
"@

# ---- 3) defaultLocale（en-US）----
Write-Manifest "${PackageId}.locale.en-US.yaml" @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.defaultLocale.$SchemaVersion.schema.json
PackageIdentifier: $PackageId
PackageVersion: $Version
PackageLocale: en-US
Publisher: ShuiQiongChuYunQiShi
PublisherUrl: $repoUrl
PublisherSupportUrl: $repoUrl/issues
PackageName: MemPilot
PackageUrl: $repoUrl
License: Apache-2.0
LicenseUrl: $repoUrl/blob/main/LICENSE
Copyright: Copyright (c) 2026 ShuiQiongChuYunQiShi
Moniker: mempilot
ShortDescription: Process-level memory scheduling for Windows, with a measured lease API and an MCP server for AI tasks.
Description: >-
  MemPilot keeps physical memory and commit charge apart. Cache purging changes physical
  occupancy only; freeing commit requires closing idle background processes, and the app says
  which of the two it changed. AI tasks can reserve memory before loading a model through
  `mempilot lease run --gb N -- <command>`, over the lease HTTP API, over MCP, or automatically
  when a generation session starts, and the response reports what was actually freed rather
  than what was requested. Every disposal decision goes through one safety gateway: force-kill
  is never automatic, unrecognised processes are never touched, games and anti-cheat are
  protected, and a lease never suspends its own caller.
Tags:
  - memory
  - process-manager
  - ai
  - agent
  - lease
  - mcp
  - cli
  - windows
ReleaseNotesUrl: $releaseNotesUrl
Documentations:
  - DocumentLabel: Lease API reference
    DocumentUrl: $repoUrl/blob/main/docs/LEASE-API.md
  - DocumentLabel: Agent skill (for MCP clients)
    DocumentUrl: $repoUrl/blob/main/skills/mempilot/SKILL.md
ManifestType: defaultLocale
ManifestVersion: $SchemaVersion
"@

# ---- 4) zh-CN ----
Write-Manifest "${PackageId}.locale.zh-CN.yaml" @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.locale.$SchemaVersion.schema.json
PackageIdentifier: $PackageId
PackageVersion: $Version
PackageLocale: zh-CN
Publisher: 水琼出云气使
PackageName: MemPilot
ShortDescription: Windows 进程级内存调度：带实测租约 API 与面向 AI 任务的 MCP server。
Description: >-
  MemPilot 把物理内存和提交量（commit）分开处理：清缓存只改变物理占用，要让下一次 AI
  任务不失败必须降低提交量，只能通过优雅关闭闲置后台进程。每个自动决策都会写入可审计的
  决策日志，并说明它改的是哪一项。AI 任务可以在加载模型前通过
  `mempilot lease run --gb N -- <命令>`、租约 HTTP API、MCP，或生成会话自动识别来预留
  内存，返回的是**实测腾出量**而不是承诺值。所有处置都经过同一道安全网关：强制结束永不
  自动、未识别进程永不处置、游戏与反作弊受保护、租约永不挂起调用方自身。
Tags:
  - 内存
  - 进程管理
  - AI
  - 智能体
  - 租约
  - mcp
  - cli
  - windows
ManifestType: locale
ManifestVersion: $SchemaVersion
"@

Write-Host ""
Write-Host "完成。目录：$outDir"
Write-Host "提交 winget-pkgs 时复制整个目录到 manifests\s\ShuiQiongChuYunQiShi\MemPilot\$Version\"
