# v0.88.1 补丁计划：修复执行时刻重新枚举快照未分类导致的 L4 拒绝

> 状态：✅ 已完成并发布 v0.88.1（2026-12-24；tag `v0.88.1` → `fc9f86f`，证据 `EV-20261224-002`（1979 tests），审批 `AR-20261224-0003-81ab` → job `J-20261224-000197-4c97` succeeded）；安装版 L4 重放已复测通过。
> 依据：`PLAN-v0.88.0.md` T04 / T08；`RELEASE-READINESS.md` §25 现场记录。

## 问题（真机现场）

- 安装版 0.88.0 + 临时数据目录 `MEMPILOT_DATA_DIR` + `DummyL4` 项目 + `mpdummy.exe`（ping 副本）走 UI 双确认：
  - 审计：`L4ForceKill` → `拒绝：分类 Unknown（手动操作仍未越过安全不变式）`（`guard.rejected_manual` / `#Guard_category`）；
  - 决策：`ProjectKill` 请求 1 / 成功 0 / 跳过 1 / 失败 1；dummy 进程存活。
- 原因：v0.88.0 T04 让 `KillExecution.Run` 使用执行时刻重新枚举的 `ProcessInfo`（`ProcessService.EnumerateProcesses`），
  但该枚举结果**未经分类**（`Category` 默认 `Unknown`）；`CleanupEngine.Execute` 会再次过 `DisposalGuard`，
  对 `Unknown` 直接以 `Category` 拒绝。此前用 `_lastProcs`（已分类）所以未暴露。

## 修复

- `MainViewModel.WithClassification(fresh, classified)`：按 PID + 启动时间 ±2s 从上一 tick 已分类快照匹配同身份记录，
  把分类/保护字段（Category/CategoryReason/Workload/IsProtected/ProtectionBasis/UserProtected/IsSystemProcess/
  IsService/IsWhitelisted/IsSuspended/ModeKeep/AudioActive/HasVisibleWindow）补到 fresh 进程；
  **身份/路径/启动时间保留 fresh 的**。找不到匹配（新进程 / PID 复用）保持原样，仍由 Guard 拒绝。
- `RunConfirmedKillAsync` 在执行回调里 `WithClassification(p, classified)` 后再 `Cleanup.Execute`。
- 测试：`tests/MemPilot.Tests/KillSnapshotTests.cs`（3 条）；注毒 `kill-snapshot-classification`
  （`fresh.Category = old.Category` → `fresh.Category = ProcessCategory.Unknown`，filter `KillSnapshotTests`）。

## 不做

- 不改 v0.88.0 已发布 tag/Release；不重做其他功能；不改 Linux 节点；不删历史回执。

## 验收

- 开发构建临时数据目录 + dummy 进程实测：审计 `cleanup.l4_kill`「已强制结束」、决策 请求1/成功1/跳过1/失败0、
  dummy 进程退出（已记录于 HANDOFF / §26）。
- 全量测试 1979 passed；App/Node `-warnaserror` 0 警告；`check-version-identity -Candidate v0.88.1` 通过。
- 走码头审批链发布 v0.88.1（`wharf version start` → `wharf test` → `wharf release` → 看板点击 → 验证 → 本机替换 → complete）；
  发布后用安装版 0.88.1 重复 L4 重放并记录。
