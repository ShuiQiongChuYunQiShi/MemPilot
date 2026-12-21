# v0.74.0 实施计划：项目观测二期——跨项目总览 + 超预算告警收敛

> 状态：✅ 已发布 v0.74.0（2026-12-21；commit `da302f0`，证据 `EV-20261221-003`，1742 tests；
> 审批 `AR-20261221-0003-1a4e` → job `J-20261221-000175-28eb` succeeded）。
> 依据：v0.73.0 真实数据缺口（只能逐项目看；`zhishiku` 慢性超预算每 30 分钟重复提醒）。
> 仍只读观测；`projects --json` / `/api/*` / `--metrics` 契约不变。

## A. 跨项目总览（Core）

- 新增 `src/MemPilot.Core/Services/ProjectOverview.cs`：
  - `ProjectOverviewPoint(T, TotalWorkingSetBytes, RunningCount, OverCount)`：每个历史样本一条（空样本也保留，总 0）。
  - `ProjectUsageSummary(Id, PeakBytes?, AvgBytes?, LastBytes?, Samples, OverSamples)`：单项目摘要（均值仅该项目出现样本；null 不写 0）。
  - `ProjectOverviewSnapshot(Points, PeakBytes?, AvgBytes?, LatestBytes?, Samples, OverEntries, Projects)`；
    `ProjectOverview.Build(samples)`：时间排序、over 项次计数、项目按峰值降序。

## B. 可视化

- **项目页顶部摘要卡**：24h 托管总工作集 `Polyline`（320×40，冻结点集）+ 文本
  `当前 · 峰值 · 样本 · 超预算项次`；≥2 样本点才显示。`RebuildProjectTrends` 后台构建 overview +
  冻结 spark 点，`ApplyOnUi` 提交绑定属性（遵守 v0.73 跨线程规则）。
- **历史页「项目占用（24h）」卡片**：总工作集曲线（700×160 + 面积 + 峰值标注）、摘要、明细表
  （项目/均值/峰值/当前/超预算/采样）；`LoadHistory` 后台读 `ProjectHistory.ReadWindow(24h)`，
  UI continuation 构建点集/行/摘要；无样本显示提示。

## C. 告警收敛 + 静默时段

- `ProjectAlertPolicy`：
  - 每次超预算只提醒一次（`Alerted` 状态），回到非 over 清除并重新武装；
  - `Observe(obs, nowUtc, bool quiet = false)`：静默期不发事件、不标记已提醒，但跟踪 OverSince 与清理状态；
  - `ConfirmDelay` 仍为 60 秒。
- 新增 `ProjectQuietHours`：`DefaultStart=22:00` / `DefaultEnd=08:00`；`TryParse`/`Normalize`/
  `IsQuiet(localNow,start,end)`（跨午夜/同日、左闭右开、非法或相等返回 false）。
- `AppConfig`：`ProjectAlertsQuietHoursEnabled=false`、`ProjectAlertsQuietStart="22:00"`、
  `ProjectAlertsQuietEnd="08:00"`；设置页「项目观测」加静默时段勾选 + 起止输入（保存非法值忽略沿用旧值）。
- `MainViewModel.Projects.cs`：`RefreshExternalProjectsCore` 按本地时间计算 quiet 传给 `Observe`。

## D. 测试与文档

- 新增 `ProjectOverviewTests`（空/null/合计/over/单项目摘要/排序）、`ProjectQuietHoursTests`（解析/跨午夜/边界/非法）；
  `ProjectAlertPolicyTests` 改为每次一次 + 静默期延后/清理/重新武装。
- 新 en/zh 资源键（项目总览、历史项目占用、静默时段）。
- 文档：CHANGELOG 0.74.0、PLAN-v0.74.0、PROJECT-SOURCE(.en)「总览与告警收敛（v0.74.0）」、
  NOTIFICATION-POLICY（一次/恢复/静默时段）、README/README-zh、ROADMAP、RELEASE-READINESS 标题、csproj 0.74.0。

## 验证

- `dotnet test`（全量）；`dotnet build -warnaserror` 0 警告；`ps51-smoke`；python 工具测试；
  `check-version-identity -Candidate v0.74.0`；CLI 契约字段集合与 0.73 一致。
- `MEMPILOT_DATA_DIR` 临时目录冒烟：注入 12 条历史样本，检查项目页总览、历史页项目占用卡片、设置静默控件；
  `diag.log` 无错；告警只产生一次（单测 + 真实环境观察）。冒烟中修复：历史页「尚无项目历史样本」提示因
  集合引用不变不重算（改用 `HasNoProjectUsage` 布尔绑定）。
- 发布后真机目视项目页/历史页/设置页；走码头审批链发布。

## 明确不做

不改 `projects --json` / `/api/*` / `--metrics`；不做清单自动刷新；不做告警阈值百分比/评级变化推送；
不做静默外重复周期配置；不动 wharf 仓库。
