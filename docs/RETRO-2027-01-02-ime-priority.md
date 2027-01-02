# 复盘 2027-01-02：微信输入法打字慢（wetype_server 内存优先级 LOW(2)）

> 范围：单次真机事件（MemPilot 0.101.0 运行中的 Windows 主机，2027-01-02）。
> 产出：`InputMethodPriorityGuard`（根除）+ 手动路径安全网关补齐 + 本文档。
> 版本：v0.107.0（候选，未发布）。

## 一句话结论

微信输入法打字慢不是 MemPilot 的限制：`wetype_server` 在开机时从
`wetype_update ← asus_framework`（华硕 Armoury Crate）链继承了内存优先级 LOW(2)，
私有 665 MB 只留 36–120 MB 工作集；MemPilot 此前只防"自己误伤"、不防"外部/继承降级"，
本版新增刷新期守护自动恢复 NORMAL(5)，并把手动降级/挂起路径补进安全网关。

## 现象与数据（2027-01-02 19:xx 实测）

| 进程 | 私有内存 | 工作集 | 内存优先级 | EcoQoS |
|---|---|---|---|---|
| `wetype_server` | 665 MB | 36–120 MB | **LOW(2)** | off |
| `wetype_update` | 105 MB | 13–15 MB | **LOW(2)** | off |
| `wetype_renderer` | 60 MB | 73 MB | NORMAL(5) | off |
| `wetype_service` | 2 MB | 11 MB | NORMAL(5) | off |

- 系统层面同时存在内存压力（可用约 5–6 GB / 32 GB，`Pages/sec` 1.6 万–3.4 万），
  但用户报告**微软拼音正常、只有微信输入法慢** → 指向 wetype 自身的状态问题。
- 输入法进程实时 CPU 很低（renderer 约 1%，其余 0%），不是 CPU 占用。
- `wetype_server` 的工作集被修剪到 36–120 MB（私有 665 MB 的大部分被换出到页面文件）——
  每次击键都要从页面文件读回候选词模型，即 v0.43.0 记录的"打字卡"机理。

## 根因链（证据）

1. **内存优先级会被子进程继承**（实测）：把当前进程内存优先级设为 2 后 `Start-Process`
   启动的子进程读到 2。
2. 开机时间线（`Win32_Process` 创建记录）：
   - 10:52:34 `ArmourySocketServer.exe`（计划任务 `\ASUS\ArmourySocketServer`）
   - 10:52:38 `asus_framework.exe`（Armoury Crate 主进程，父 = ArmourySocketServer）
   - 10:52:41 `wetype_update.exe`（父 = `asus_framework`）
   - 10:52:42 `wetype_server.exe`（父 = `wetype_update`）
   - 10:52:57 `MemPilot.exe`（比 `wetype_server` 晚 15 秒）
3. 全机优先级扫描：20 个 LOW(2) 进程里包括 `ArmourySocketServer`、`asus_framework`×7、
   `ArmourySwAgent`、`ArmouryHtmlDebugServer`、`AcPowerNotification`、`wetype_update`、
   `wetype_server`、`DeviceCensus`、im-bot node、tray.ps1 powershell、conhost×3 等；
   `ArmouryCrate.Service` / `ArmouryCrate.UserSessionHelper` 是 NORMAL(5)。
4. `wetype_update` 由被注入 `wetype_tip.dll` 的 GUI 进程拉起——GitHub issue 875 记录另一台
   机器上其父进程是 `NVIDIA Overlay.exe`（同类现象）。父进程若是低优先级链（如
   `asus_framework`），`wetype_update` 就继承 LOW(2)，再传给 `wetype_server`。
5. **排除 MemPilot**：
   - 代码：0.101.0 的 `SetMemoryPriority` 只存在于右键手动菜单（只能设 1 或 5，设不了 2）；
     v0.69.0 已移除批量隐式 EcoQoS/优先级写入；v0.43.0 起 `DisposalGuard` 拒绝输入法组件
     （连 L1 也拒），`IsEcoQosSafe` 也排除输入法。
   - 审计：当日审计无 `wetype_server` 记录，仅 05:32:55 对 `wetype_update` 做过一次 L1Trim
     （更新器，不改优先级）。
   - 实验：把 `wetype_server` / `wetype_update` 改回 NORMAL(5) 后 30 秒内未被改回（无持续监控）。
6. **重启验证**：结束 `wetype_update` 后 `wetype_service` 重新拉起 `wetype_server`(PID 1392) 与
   `wetype_update`(PID 58864)，两者优先级均为 NORMAL(5)（父进程是 wetype_service）→
   说明 LOW(2) 是开机继承链带来的，不是 wetype 自己设的。

## 全量扫描复盘（以点破面）

从本次事件出发，检查 MemPilot 所有能改变进程状态的入口，发现以下缺口：

| # | 缺口 | 位置 | 状态 |
|---|---|---|---|
| F1 | 输入法被外部/继承降级后无检测/恢复机制 | 无 | **本版修复**：`InputMethodPriorityGuard` 刷新期检查并恢复 NORMAL(5) |
| F2 | 右键「降低内存优先级」直接 `SetMemoryPriority(1)`，未过 `DisposalGuard`、无审计 | `MainWindow.ProcessPage.cs` | **本版修复**：新增 `DisposalKind.LowerMemoryPriority` 硬拒绝输入法，菜单走 `DisposalGuard.Check` |
| F3 | 右键「开启 EcoQoS」直接 `SetEcoMode(true)`，未过 `DisposalGuard`、无审计 | `MainWindow.ProcessPage.cs` | **本版修复**：`DisposalKind.EcoOn` |
| F4 | 线程窗口 `SuspendThread` 直接调用，未过 `DisposalGuard`、无审计 | `ThreadWindow.xaml.cs` | **本版修复**：`DisposalKind.ThreadSuspend` |
| F5 | `CleanupEngine.IsEcoQosSafe` 无任何生产调用点（v0.69.0 移除批量写入后的死代码），测试仍测它给人"有防线"的假象 | `CleanupEngine.cs` | 记录（未删除，避免扩大范围） |
| F6 | 其余处置入口（L1–L4 / 批量 / 租约 / 清扫 / 租约恢复）均走 `CleanupEngine.Execute` + `DisposalGuard`（`ManualOverride` 语义保持不变） | — | 已核对 |
| F7 | 输入法保护名单与 `ProcessFamilyMap` 的 `wetype` 家族一致；`wetype_update` 不在 `InputMethodNames`（有意），守护单独纳入它（继承链源头） | `DisposalGuard.cs` / `InputMethodPriorityGuard.cs` | 已记录 |

## 修复（v0.107.0）

- **`InputMethodPriorityGuard`**（`src/MemPilot.Core/Services/InputMethodPriorityGuard.cs`）：
  - 名单 = `DisposalGuard.InputMethodNames` + `wetype_update`。
  - 每次刷新（`RefreshAsync` 的 Task.Run）检查输入法组件内存优先级；低于 NORMAL(5) 的调用
    `SetMemoryPriority(pid, 5)` 恢复；只动守护名单内进程（不越权）。
  - 写审计 `priority.ime_restored`（Args: repaired/failed；失败按 10 分钟节流）。
- **`DisposalGuard`**：新增 `LowerMemoryPriority` / `EcoOn` / `ThreadSuspend`；
  输入法组件硬拒绝（即使 `ManualOverride`——与"手动结束输入法"不同，这三个动作看起来无害
  但直接造成打字卡）。
- **UI**：右键两个降级菜单与线程窗口挂起改为先 `DisposalGuard.Check`，拒绝时状态栏/弹窗提示。
- **只读接口**：`NativeMethods.GetProcessInformation` + `ProcessService.GetMemoryPriority`。

## 验证

- 负例先红：先写测试（引用 `InputMethodPriorityGuard` 与新 `DisposalKind` 值），
  `dotnet test` 编译失败（CS0103 / CS0117）——旧实现没有这些能力。
- 修复后：目标测试 72 通过；全量 `dotnet test` **2562 通过 / 0 失败 / 3 跳过**（原有跳过）。
- 真机：`wetype_server`/`wetype_update` 恢复 NORMAL(5) 后保持稳定；结束 `wetype_update`
  重启链后 wetype 全部 NORMAL(5)。

## 未解决 / 边界

- `ArmourySocketServer` 链为什么是 LOW(2) 未完全定位（其二进制只导入
  `CreateJobObjectW`/`AssignProcessToJobObject`/`SetInformationJobObject`，信息类 9 为
  ExtendedLimit，未见 `SetProcessInformation` 导入）——可能是华硕自身策略或系统后台机制；
  但输入法侧已由守护兜底。
- 若重启后 `wetype_update` 再次被 `asus_framework` 拉起并继承 LOW(2)，守护会在 MemPilot
  刷新时自动恢复并写审计（预期行为）。
- 守护只覆盖输入法组件；其他关键基础设施（网络内核等）被外部降级的场景尚无同类守护。
