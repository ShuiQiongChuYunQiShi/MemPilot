# v0.75.0 实施计划：项目页强制结束项目进程（显式确认 + 复用安全网关）+ Linux 只读 spike

> 状态：✅ 已发布 v0.75.0（2026-12-21；commit `2d2cb60`，1751 tests，证据 `EV-20261221-004`，审批 `AR-20261221-0004-6965` → job `J-20261221-000176-236b` succeeded，CI `50781970897`，release workflow `50782426935`；本机已替换为 0.75.0）。
> 依据：用户提出「项目里可以强制结束这个项目的进程」并确认 v0.75 优先级；Linux 算力机轨道选择并行只读 spike。
> `projects --json` / `/api/*` / `--metrics` 契约不变。

## A. Core

- `ExternalProjectProcess.StartTimeUtc`（`Observe` 从 `ProcessInfo.StartTime` 取 UTC；MinValue→null；CLI DTO 不映射）。
- 新增 `ProjectKillPlan.cs`（纯函数）：按 PID + 启动时间（±2s）匹配 live 快照 → `DisposalGuard.Check(L4Kill)`
  → `ProjectKillPreview(Killable, Skipped)`；去重、不改状态。
- `DecisionLog.ImportantKinds` 加 `ProjectKill`。

## B/C. App / VM / UI

- `MainViewModel.Projects.cs`：`HasSelectedProcesses`；`BuildProjectKillPreview(id)`；
  `ForceKillProjectAsync(id)`（执行前重新规划、逐项 `Cleanup.Execute(L4ForceKill)`、写 `ProjectKill`
  决策日志、刷新审计/DisposalRecords、返回 `ProjectKillOutcome`；防重入）。
- 项目详情「归属进程」标题行右侧加 `DangerBtn`「强制结束项目进程（L4，需确认）」（仅 HasSelectedProcesses 显示）。
- `MainWindow.ProjectsPage.cs`：`ForceKillProject_Click` 预览 → 两次 MessageBox 确认（Warning + Stop）→ 执行 → 状态摘要。
- `Projects_Note` / `Projects_DetailHint` 更新口径（不再是绝对只读）；新 en/zh 资源键
  （按钮/确认/二次确认/无目标/更多/跳过摘要/结果/忙碌/Decision_project_kill）。

## D. 测试

- 新增 `ProjectKillPlanTests`（匹配/缺失/启动时间不符/null、硬不变式拒绝、ManualOverride 越过偏好性拒绝、
  去重、空输入、null guard）。
- 扩展 `ExternalProjectLedgerTests`（StartTimeUtc 填充与 MinValue→null）；`ProjectsCliTests`（无 startTime/processes）。

## E. 文档与版本

- `CHANGELOG.md` 0.75.0、`PLAN-v0.75.0.md`、`PROJECT-SOURCE(.en)`「项目处置（v0.75.0）」、README(.zh)、
  ROADMAP、RELEASE-READINESS 标题、csproj 0.75.0。

## F. Linux 只读 spike

- 已通过 SSH 只读采集 `compute-160` 事实与一次 `systemd-run --user --scope` 瞬态验证；
  文档 `docs/spike-linux-cgroup-2026-12-21.md`。

## 验证

- 全量测试（预计 1751）、`-warnaserror`、`ps51-smoke`、python 测试、`check-version-identity -Candidate v0.75.0`、
  CLI 契约字段集合对比 0.74。
- 临时数据目录 + dummy 进程端到端：项目页按钮 → 两次确认 → dummy 被结束、审计/`killed.json`/决策日志记录、
  UI 刷新与状态摘要；跳过原因/无目标路径；`diag.log` 无错。（实测：dummy python 被结束；树归属的 conhost
  因「受保护/系统/服务进程」被跳过；决策日志 `ProjectKill` 请求 1 成功 1 跳过 1 失败 0。）
- 发布走码头审批链；发布后替换本机并目视（破坏性操作仅在临时 dummy 项目上验证）。

## 明确不做

不做自动强制结束、不按名字匹配、不碰未归属进程；不改守卫/租约规则；不做优雅关闭/挂起项目；
不改 CLI/API 契约；Linux 只做只读 spike + 文档，不改运行时。
