# v0.73.0 实施计划：项目占用历史/趋势 + 项目详情 + 超预算提示

> 状态：✅ 已发布 v0.73.0（2026-12-21；commit `3ba5597`，证据 `EV-20261221-002`，1717 tests；
> 审批 `AR-20261221-0002-ce3c` → job `J-20261221-000174-cc5e` succeeded）。
> 依据：用户确认 v0.73 候选方向（项目占用历史/趋势、评级变化/超预算提示、项目详情），
> 2026-12-21 只读探查（17 项目、8 运行中，`zhishiku` 248% over）。
> 并行前提：码头侧 W1–W3 已开工，两边互不阻塞；本版**不改** `MemPilot.exe projects --json`
> 任何既有字段（CLI DTO 不变），`/api/*` 与 `--metrics` 也不变。

## A. 项目历史采样（Core）

- 新增 `src/MemPilot.Core/Services/ProjectHistory.cs`：
  - `ProjectHistoryItem { P=Id, R=RatingLevel, W=WorkingSetBytes?, G=GpuBytes?, C=CpuPercent?, N=ProcessCount }`
  - `ProjectHistorySample { T=Utc, Items=[...] }`
  - `ProjectHistoryRecorder(dataDir, retentionDays)`：`SampleIntervalMinutes = 5`；
    `RecordIfDue(observations, nowUtc)`（重启从最新文件恢复节流；时间回拨允许写入）；
    只记运行中项目；无运行项目也写空样本保持时间轴连续；`history/projects-YYYYMMDD.jsonl`
    （`DailyJsonl` 本地日）；保留期跟 `UsageRetentionDays`；写失败 `Diag.Record` 不抛。
  - `ReadWindow(window, nowUtc?)`：按时间升序、坏行/空行跳过。
  - 隐私：样本只含项目 id、评级与聚合数值，不含进程名/路径/命令行。

## B. 归属进程明细（Core）

- `ExternalProjectLedger.cs`：新增 `ExternalProjectProcess { Pid, Name, WorkingSetBytes, PrivateBytes,
  GpuBytes?, CpuPercent?, Basis }`；`ExternalProjectObservation.Processes` 按工作集降序填充
  （GPU 仅逐进程可用时取、CPU 仅 `cpuMeasured` 时取）；`Pids` 保留；CLI DTO 不映射 → JSON 契约不变。

## C. 超预算提示（Core + App）

- 新增 `src/MemPilot.Core/Services/ProjectAlertPolicy.cs`：仅 `Over` 触发；持续 ≥60 s 确认；
  同项目 30 分钟重复冷却；回非 over 清除；项目消失清理状态。
- `NotificationPolicy`：`NotifyKind.ProjectBudget`（rank 120）；`Decide` 返回 `Balloon`（不占横幅）；
  仍受 `ShowAlerts` 约束。
- `DecisionLog.ImportantKinds` 加 `"ProjectBudget"`。
- `MainViewModel.Projects.cs`：`RefreshExternalProjectsCore` 调用策略；事件写决策日志
  （`Kind=ProjectBudget`、`Code=project.over_budget`、`Args={name,used,budget,pct,minutes}`），
  `ProjectAlertsEnabled` 且总开关开启时 `AlertRaised?.Invoke`（仅托盘气泡）。
- `AppConfig`：`ProjectHistoryEnabled = true`、`ProjectAlertsEnabled = true`；设置页「项目观测」加两个
  CheckBox（初始化 + 保存）。

## D. 可视化（App）

- 项目页改 master-detail（左列表 500 / 右详情 `*`，总 MaxWidth 1040）：
  - 左：`ListBox`（自定义 `ListBoxItem` 模板，选中用 `AccentBlue` 边框），卡片保留现有信息 + 24h
    sparkline（`Polyline` 120×24）+ `24h 峰值 x%` / 字节；selection 在整组替换后按 id 重绑保持。
  - 右：未选中显示提示；选中显示名称/kind/id、评级徽章、内存/预算条、GPU/CPU/进程/依据/租约、
    24h 趋势 `Canvas` 360×110（有预算画 100% 虚线）、趋势摘要（峰值/均值/采样点数）、
    24h 评级变化（最近 5 条）、归属进程表（名称(PID)/内存/GPU/CPU/依据，最多 50 行 + 还有 N 个）。
- VM：`_projectHistory`（lazy Recorder）+ 24h 样本内存缓存 + `ProjectTrendData` 缓存（样本变化才重建）；
  `SelectedExternalProject` / `HasSelectedProject` / `Selected*` 详情属性；`ExternalProjectRow` 加
  `HasTrend/TrendPeakText/TrendPoints`。
- 资源键（en + zh-CN）：趋势峰值、详情提示/趋势/摘要/变化/进程、告警标题/正文、
  `Decision_project_over_budget`、设置开关与说明。

## E. 文档/守卫/版本

- `ARCHITECTURE.md` 数据布局加 `history/projects-*.jsonl`；`DATA-DICTIONARY.md` history 行补
  `projects-YYYYMMDD.jsonl` 与隐私口径；`NOTIFICATION-POLICY.md` 白名单与总开关更新；
  `PROJECT-SOURCE.md` / `.en.md` 新增 v0.73.0 节；README / README-zh 更新；`CHANGELOG.md` 0.73.0；
  `ROADMAP` 版本表；`MemPilot.App.csproj` → 0.73.0；`DocsGuardTests` 加 `projects-*.jsonl`。

## 验证

- `dotnet test` 1717/1717（+16）；`dotnet build src/MemPilot.App -c Release -warnaserror` 0 警告；
  `tools/ps51-smoke.ps1`；`python -m unittest discover -s tools/tests`；
  `tools/check-version-identity.ps1 -Candidate v0.73.0`。
- 契约：构建版与 0.72 安装版 `projects --json --sample-ms 0` 字段集合一致；`CliZeroSideEffectTests` 全过。
- 历史端到端：运行 ≥5 分钟后 `%APPDATA%\MemPilot\history\projects-YYYYMMDD.jsonl` 生成。
- 运行态冒烟（临时数据目录）：注入 12 条 24h 样本 + 真实进程观测；首次刷新写入第 13 条样本；
  60 秒后产生 `ProjectBudget` 决策记录；重启后从最新样本恢复节流（不提前写点）；
  `diag.log` 无错误。冒烟中发现并修复：后台刷新线程创建/绑定 `PointCollection` 的跨线程异常
  （点集冻结 + UI 状态用 `ApplyOnUi` 提交回 UI 线程）。
- 真机目视（发布替换后）：项目页选中项目，确认 sparkline、详情趋势/预算线/变化/进程表、设置页两个开关。

## 明确不做

不改 `projects --json` / `/api/*` / `--metrics` 契约；不做按项目名保护或处置；不做自动租约包装；
不做跨项目总览曲线/历史页大改；不做告警自定义阈值或静默时段 UI；不动 wharf 仓库。
