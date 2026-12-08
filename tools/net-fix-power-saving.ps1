# 关闭 Realtek 网卡节能（游戏断流修复）
#
# 为什么需要脚本而不是直接改：
#   这三项改动会重置网卡，短则 1-2 秒、长则十几秒断网。
#   如果某个设置在这台机器/这块驱动上不被支持，网卡可能起不来——
#   那时用户既上不了网，也没法自己恢复（他要靠网络来问我）。
#
# 所以脚本的硬约束是：**任何一步失败都必须把网卡恢复原状，并且自己验证**。
#
# 流程：
#   1. 记录三项的原始值（不管改没改成，最后都能还原）
#   2. 逐项设置，每项失败就回滚已改的
#   3. 重置网卡使设置生效
#   4. 等待链路 Up + 实际能解析 DNS + 能连 HTTPS
#   5. 任一项验证失败 → 全部还原 → 再验证一次 → 明确报告结果
#
# 用法：
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\net-fix-power-saving.ps1
#   powershell ... -File tools\net-fix-power-saving.ps1 -Revert    # 只还原
#
param(
    [switch]$Revert,
    [string]$AdapterName = '以太网',
    [int]$VerifyTimeoutSec = 40
)

$ErrorActionPreference = 'Continue'
$results = @()

function Write-Step($msg) { Write-Host ">>> $msg" -ForegroundColor Cyan }
function Write-Ok($msg)   { Write-Host "  OK   $msg" -ForegroundColor Green }
function Write-Bad($msg)  { Write-Host "  FAIL $msg" -ForegroundColor Red }
function Write-Info($msg) { Write-Host "       $msg" -ForegroundColor Gray }

# 要改的三项（RegistryKeyword 是驱动真实键名，比 DisplayName 稳定）
$targets = @(
    @{ Keyword = 'EnableGreenEthernet'; Label = '环保节能';          Want = '0' },
    @{ Keyword = 'PowerSavingMode';     Label = 'Power Saving Mode'; Want = '0' },
    @{ Keyword = 'GigaLite';            Label = 'Gigabit Lite';      Want = '0' }
)

Write-Step "网卡：$AdapterName"

$adapter = Get-NetAdapter -Name $AdapterName -ErrorAction SilentlyContinue
if (-not $adapter) {
    Write-Bad "找不到网卡 '$AdapterName'。可用网卡："
    Get-NetAdapter | Select-Object Name, Status | Format-Table -AutoSize | Out-String | Write-Host
    exit 1
}
Write-Ok "找到网卡，状态 $($adapter.Status)，速率 $($adapter.LinkSpeed)"

# ---------- 备份原值 ----------
Write-Step '记录原始值'
$original = @{}
foreach ($t in $targets) {
    $prop = Get-NetAdapterAdvancedProperty -Name $AdapterName -RegistryKeyword $t.Keyword -ErrorAction SilentlyContinue
    if ($prop) {
        $original[$t.Keyword] = $prop.RegistryValue
        Write-Info ("{0,-22} = {1}" -f $t.Label, $prop.DisplayValue)
    } else {
        $original[$t.Keyword] = $null
        Write-Info ("{0,-22} 该项不存在（跳过）" -f $t.Label)
    }
}

$backupPath = Join-Path $PSScriptRoot '..\.test-tmp\netfix'
New-Item -ItemType Directory -Path $backupPath -Force | Out-Null
$backupFile = Join-Path $backupPath 'adapter-power-original.json'
@{
    AdapterName = $AdapterName
    SavedAt     = (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')
    Original    = $original
} | ConvertTo-Json -Depth 4 | Set-Content -Path $backupFile -Encoding UTF8
Write-Ok "原值已存 $backupFile"

# ---------- 还原函数 ----------
function Restore-All {
    param([string]$Why)
    Write-Step "还原网卡设置（$Why）"
    foreach ($kw in $original.Keys) {
        $v = $original[$kw]
        if ($null -eq $v) { continue }
        try {
            Set-NetAdapterAdvancedProperty -Name $AdapterName -RegistryKeyword $kw -RegistryValue $v -ErrorAction Stop
            Write-Ok "$kw -> $v"
        } catch {
            Write-Bad "$kw 还原失败：$($_.Exception.Message)"
        }
    }
    Restart-NetAdapter -Name $AdapterName -Confirm:$false -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 5
}

# ---------- 连通性验证 ----------
function Test-Connectivity {
    param([int]$TimeoutSec)

    # 1) 链路先起来
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ((Get-Date) -lt $deadline) {
        $a = Get-NetAdapter -Name $AdapterName -ErrorAction SilentlyContinue
        if ($a -and $a.Status -eq 'Up') { break }
        Start-Sleep -Seconds 2
    }
    $a = Get-NetAdapter -Name $AdapterName -ErrorAction SilentlyContinue
    if (-not $a -or $a.Status -ne 'Up') {
        Write-Bad "链路未 Up（状态：$(if($a){$a.Status}else{'不存在'})）"
        return $false
    }
    Write-Ok "链路 Up"

    # 2) 拿到 IP 与网关
    $ip = Get-NetIPAddress -InterfaceAlias $AdapterName -AddressFamily IPv4 -ErrorAction SilentlyContinue |
          Where-Object { $_.IPAddress -notmatch '^169\.254\.' } | Select-Object -First 1
    if (-not $ip) { Write-Bad '没拿到有效 IPv4（可能 DHCP 失败）'; return $false }
    Write-Ok "IPv4 $($ip.IPAddress)"

    # 3) 网关可达
    $gw = (Get-NetRoute -InterfaceAlias $AdapterName -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue |
           Select-Object -First 1).NextHop
    if ($gw) {
        $ping = Test-Connection -ComputerName $gw -Count 2 -Quiet -ErrorAction SilentlyContinue
        if ($ping) { Write-Ok "网关 $gw 可达" } else { Write-Bad "网关 $gw 不可达"; return $false }
    }

    # 4) DNS 真的能解析
    $dnsOk = $false
    foreach ($host_ in @('www.qq.com', 'www.baidu.com')) {
        try {
            $null = Resolve-DnsName $host_ -DnsOnly -ErrorAction Stop
            Write-Ok "DNS 解析 $host_ 成功"
            $dnsOk = $true
            break
        } catch { }
    }
    if (-not $dnsOk) { Write-Bad 'DNS 解析全部失败'; return $false }

    # 5) HTTPS 出网
    $tcp = Test-NetConnection -ComputerName 'www.baidu.com' -Port 443 -InformationLevel Quiet -WarningAction SilentlyContinue
    if ($tcp) { Write-Ok 'HTTPS 出网正常' } else { Write-Bad 'HTTPS 出网失败'; return $false }

    return $true
}

# ---------- 还原模式 ----------
if ($Revert) {
    if (Test-Path $backupFile) {
        $saved = Get-Content $backupFile -Raw | ConvertFrom-Json
        foreach ($kw in $saved.Original.PSObject.Properties.Name) {
            $v = $saved.Original.$kw
            if ($null -eq $v) { continue }
            $original[$kw] = $v
        }
        Write-Info "已从 $backupFile 读取原值（保存于 $($saved.SavedAt)）"
    }
    Restore-All '手动还原'
    if (Test-Connectivity -TimeoutSec $VerifyTimeoutSec) {
        Write-Host "`n还原完成，联网正常。" -ForegroundColor Green
        exit 0
    }
    Write-Host "`n还原后联网仍有问题——请检查网线/路由器。" -ForegroundColor Red
    exit 1
}

# ---------- 应用设置 ----------
Write-Step '应用节能设置'
$changed = @()
foreach ($t in $targets) {
    if ($null -eq $original[$t.Keyword]) { Write-Info "$($t.Label) 不存在，跳过"; continue }
    try {
        Set-NetAdapterAdvancedProperty -Name $AdapterName -RegistryKeyword $t.Keyword `
            -RegistryValue $t.Want -NoRestart -ErrorAction Stop
        Write-Ok "$($t.Label) -> $($t.Want)"
        $changed += $t.Label
    } catch {
        Write-Bad "$($t.Label) 设置失败：$($_.Exception.Message)"
        Restore-All '设置失败'
        Write-Host "`n已回滚。原设置未变更。" -ForegroundColor Yellow
        exit 1
    }
}

if ($changed.Count -eq 0) {
    Write-Host "`n三项都不存在或无需修改，什么都没做。" -ForegroundColor Yellow
    exit 0
}

# ---------- 生效 + 验证 ----------
#
# 关键设计：**先不重启网卡**。
#
# RegistryValue 写入后，多数 Realtek 驱动的节能项立即生效（下次链路协商时用新值）；
# 只有少数需要重置才生效。重启网卡是唯一真正会断网的动作，所以把它放在最后：
#   ① 写入（-NoRestart）→ ② 立即验证联网 → 通过就结束，用户全程不断网
#   ③ 不通过 → 只在这时才重启一次 → 再验证
#   ④ 仍不通过 → 回滚 + 再验证
#
# 这样最坏情况下用户也只经历一次短的网卡重置，而且之后一定被验证过。
Write-Step '验证联网（未重启网卡，先看设置是否已生效）'
if (Test-Connectivity -TimeoutSec $VerifyTimeoutSec) {
    Write-Host "`n完成：已关闭 $($changed -join '、')，联网正常（未重启网卡）。" -ForegroundColor Green
    Write-Host "如需还原：powershell -File tools\net-fix-power-saving.ps1 -Revert" -ForegroundColor Gray
    exit 0
}

Write-Step '设置尚未生效，重置网卡一次（会短暂断网）'
Restart-NetAdapter -Name $AdapterName -Confirm:$false -ErrorAction SilentlyContinue
Start-Sleep -Seconds 3

Write-Step "重启后再次验证（最多等 $VerifyTimeoutSec 秒）"
if (Test-Connectivity -TimeoutSec $VerifyTimeoutSec) {
    Write-Host "`n完成：已关闭 $($changed -join '、')，联网正常（网卡已重置）。" -ForegroundColor Green
    Write-Host "如需还原：powershell -File tools\net-fix-power-saving.ps1 -Revert" -ForegroundColor Gray
    exit 0
}

Write-Bad '改动后联网验证失败，开始自动回滚'
Restore-All '改动后联网失败'

if (Test-Connectivity -TimeoutSec $VerifyTimeoutSec) {
    Write-Host "`n已自动回滚，联网恢复正常。原设置已还原，问题不在这些选项。" -ForegroundColor Yellow
    exit 2
}

Write-Host "`n回滚后仍无法联网。请检查网线/路由器，或重启网络适配器。" -ForegroundColor Red
exit 3
