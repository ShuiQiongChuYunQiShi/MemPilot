# v0.96.0 实施计划：Linux II：任务提交与限额

> 状态：✅ 已实施（2026-12-26，待发布）。
> 依据：`docs/REVIEW-2026-12-24.md` 路线图 v0.96.0；负责人 2026-12-26 确认计划
> （transient service + jobs exec worker、单元泛化 scope|service、jobs-yyyyMMdd.jsonl 终态不可覆盖、
> `mempilot jobs submit/list/show/logs/cancel/replay`、run/jobs 采样时间线与 `--cpu-percent/--pids-max`、
> `policy.json` 组默认、`node.json` jobs 配置、daemon reconcile lost、只读 `/api/node/jobs` 与节点页任务列表、
> `--timeout-seconds`）。
> 本版只做 Linux 后台作业与限额：后台作业提交/查询/取消/历史/回放、内存/CPU/pids 限额、会话与作业采样时间线、
> 节点页任务列表；不碰 v0.97 多节点、v0.98 GPU。

## 设计摘要

### 1. 后台作业执行模型

- 后台作业用 **systemd transient service**（`systemd-run --user --unit=<unit>.service --slice=mempilot.slice --collect`），
  不再用 scope：scope 随调用者退出，service 独立存活。
- 提交（`mempilot jobs submit`）写入 queued 记录后调用 `systemd-run`，service 主进程是
  `mempilot jobs exec --job-id <id> --data-dir <dir>`（隐藏内部 worker）。
- worker 从 job 存储读取完整记录，启动目标命令（子进程在 service cgroup 内），把 stdout/stderr 合并写入
  `<data>/logs/jobs/<id>.log`（按 `node.json.jobs.logMaxBytes/logMaxFiles` 轮转）；按 `--sample-ms`
  轮询 cgroup（memory.current/pids.current/cpu.stat）写采样时间线；结束后写终态。
- 退出码语义：子进程 exit 0 → `succeeded`；非 0 → `failed`；`--timeout-seconds` 到点杀进程树 → `timed_out`（exitCode 124）；
  收到 SIGTERM / 被取消 → `canceled`（exitCode 143）。
- 取消：`mempilot jobs cancel <id>` 调 `systemctl --user stop <unit>` 并落 canceled 终态（worker 的 SIGTERM
  处理也写 canceled；终态不可覆盖保证先到先得）。

### 2. jobs-yyyyMMdd.jsonl 终态不可覆盖

- 新记录类型 `JobRecord`（`<data>/jobs-yyyyMMdd.jsonl`，schemaVersion 1）——状态变更以**追加行**记录
  （queued → running → succeeded/failed/canceled/timed_out/lost），读取时同一 id 取最后一行。
- 终态集合：`succeeded`、`failed`、`canceled`、`timed_out`、`lost`。写入前检查该 id 最新状态：
  已是终态则**拒绝追加**（幂等 no-op），防止取消后被 worker 的 failed/exit 码覆盖、或重复终态。
- `lost`：daemon 每 tick 对非终态且创建超过宽限期（`jobs.reconcileGraceSeconds`，默认 15s）的作业，
  若 unit 不在 `mempilot.slice`（`--collect` 下已消失）→ 标记 `lost` 终态。

### 3. 单元泛化 scope|service

- `CgroupV2.ListUnits()` 同时识别 `mempilot.slice` 下的 `.scope` 与 `.service` 目录；
  `ListScopeUnits`/`ReadScopes` 委托到它（老调用方不用改）。
- `SystemdRunArgs.IsValidUnitName` 接受 `.scope` / `.service`；`ParseGroupFromUnit` 两种后缀都解析策略组；
  新增 `MakeServiceUnitName`（`mempilot-<group>-<ts>-<pid>-<rand>.service`）。
- 策略引擎随之覆盖后台作业 service（可按组冻结/解冻）。

### 4. 限额与默认值（内存/CPU/pids）

- `SystemdRunArgs.BuildArgs` 新增可选参数 `cpuQuotaPercent`（`CPUQuota=<N>%`）与 `pidsMax`（`TasksMax=<N>`）；
  内存限额（MemoryMax/MemoryHigh/MemorySwapMax）与 CPUWeight 沿用现有映射。
- `policy.json` 的组新增 `cpuQuotaPercent`（1..100000）与 `pidsMax`（1..4194304）默认值，
  与既有 memory 组默认一致：CLI 显式参数 > 组配置 > 内置默认。
- `mempilot run` 新增 `--cpu-percent` / `--pids-max`；`SessionRecord` 增 `cpuQuotaPercent` / `pidsMax`。
- `mempilot jobs submit` 支持同样参数 + `--timeout-seconds` + `--sample-ms`（默认取 `node.json.jobs.sampleIntervalMs`）。

### 5. 采样时间线与回放

- 新 `TimelineSample`（`<data>/timelines-yyyyMMdd.jsonl`，schemaVersion 1）：`{id, kind, t, memoryBytes, pids, cpuUsageUsec}`；
  `run`（kind=session）与 `jobs exec`（kind=job）每个采样点追加一行（fail-soft，写入失败不影响运行）。
- `mempilot jobs replay <id>`：按 id 回放 job（也支持 run 的 session id）采样时间线：
  `--json` 输出 `{schemaVersion, id, kind, count, truncated, timeline[], summary{...}}`；
  文本输出相对时间 + 内存/pids/CPU 列表。`--limit` 默认 1000（1..100000）。

### 6. node.json jobs 配置（`<data>/node.json` 的 `jobs` 段）

```json
"jobs": {
  "retentionDays": 14,
  "defaultTimeoutSeconds": 0,
  "maxTimeoutSeconds": 86400,
  "sampleIntervalMs": 1000,
  "logMaxBytes": 4194304,
  "logMaxFiles": 3,
  "reconcileGraceSeconds": 15
}
```

- 坏文件/缺字段回退默认、范围钳制（`Normalize`）；`mempilot config` 与 `/api/node/status` 输出体现。
- daemon 启动与跨日清理 jobs/timelines（`retentionDays`）与旧 job 日志。

### 7. 只读 Web API 与可视化

- `GET /api/node/jobs?days=7&limit=50[&status=...]`：只读列出作业（按 id 去重后的最新状态，创建时间倒序）；
  非法整数/未知 status → 400。
- 内嵌 Web 看板新增「Jobs」表（id/status/group/project/exit/duration/peak）。
- Windows「算力节点」页新增「后台任务」列表（`NodeJobRows`）：时间、ID、状态、组、任务、退出码、时长、峰值；
  旧节点无 `/api/node/jobs` 时不报错（空表）；刷新失败/未配置时清空（与既有行一致）。
- 新增 zh/en 本地化键；不新增可见页（15 页不变）。

## 范围

### T01 单元泛化与限额参数

- `SystemdRunArgs`：`IsValidUnitName` 接受 `.scope`/`.service`；`MakeServiceUnitName`；`ParseGroupFromUnit` 双后缀；
  `CpuQuotaPercent` 边界（1..100000）/ `PidsMax` 边界（1..4194304）；`BuildArgs` 增 CPUQuota/TasksMax。
- `CgroupV2`：`ListUnits()`（scope+service）与既有 API 兼容；`TryGetScopeDir` 对两者同样适用。
- `PolicyGroup` / `PolicyConfigFile.Normalize`：`cpuQuotaPercent` / `pidsMax` 默认值。
- `RunCommand`：新 `--cpu-percent` / `--pids-max` 解析与 `ResolvePolicy`（CLI > 组 > 默认）；`SessionRecord` 新字段；
  `run` 采样写时间线。

### T02 后台作业核心

- 新 `Models/NodeModels.cs`：`JobRecord`、`TimelineSample`、`JobStatus`（状态常量与终态判定）。
- `SessionStore`：`jobs-yyyyMMdd.jsonl` 的 `TryAppendJob`（终态不可覆盖）、`ReadJobs`（同 id 去重）、
  `FindJob`、`FindSessionById`、`ReadAllJobs`；`timelines-yyyyMMdd.jsonl` 的 `AppendTimeline` / `ReadTimeline`；
  `PruneJobs` / `PruneTimelines` / `PruneJobLogs`；`JobLogPathFor` / id 校验。
- 新 `Jobs/JobWorker.cs`：`exec` 参数构造、启动子进程、日志双流合并与轮转、cgroup 采样 + 时间线、
  超时杀进程树、SIGTERM 取消、终态写入（走终态保护）。
- 新 `Jobs/JobSubmitter.cs`：构造 queued 记录、service 启动参数（`--unit=... --slice=... --collect ... -- mempilot jobs exec ...`）、
  `systemd-run` 失败标 failed。

### T03 jobs 命令

- `mempilot jobs submit|list|show|logs|cancel|replay|exec`：
  - `submit --project/--label/--group/--priority/--memory-mb/--memory-high-mb/--swap-max-mb/--cpu-percent/--pids-max/--sample-ms/--timeout-seconds/--json/--pretty -- cmd...`
  - `list [--days N] [--limit N] [--status S] [--json] [--pretty]`
  - `show <id> [--json]`、`logs <id> [--tail N] [--json]`、`cancel <id> [--json]`、`replay <id> [--limit N] [--json]`
  - `exec` 为内部 worker（不在主 help 突出）；`Program` 注册 `jobs`；退出码约定 0/1/2。
  - `jobs cancel` 注入 `systemctl` runner 便于 Windows 单测；非 Linux 对 submit/cancel 返回 1。

### T04 配置、守护与清理

- `NodeConfig`：`jobs` 段（字段见上）与 `Normalize` 钳制、默认值；`ConfigCommand` 文本输出 jobs 配置行。
- daemon：每 tick `JobReconciler` 把消失 unit 的非终态作业标 `lost`（宽限期可配置、可注入测试）；
  启动/跨日清理 jobs、timelines、job 日志；reconcile 事件写 `mempilotd.log`。

### T05 可视化

- `NodeWebRoutes`：`GET /api/node/jobs`（只读；`days`/`limit`/`status` 校验与 400）；`NodeWebTests` 覆盖。
- `Dashboard.html`：新增 Jobs 表。
- Windows：`NodeApiModels` 新增 `NodeJobsResponse`/`NodeJobInfo`；`MainViewModel.NodePage` 拉取并生成 `NodeJobRows`；
  `MainWindow.xaml` 节点页新增「后台任务」DataGrid；`Strings.zh-CN.xaml`/`Strings.en.xaml` 新增键。
- 截图：新增 `docs/screenshots/{zh,en}/node-jobs.png`（本地 fake 节点 API + 临时数据目录 + Release 构建）。

### T06 测试 / 注毒 / 文档 / 版本 / 发布

- 新测试 `NodeJobsTests`（存储/终态保护/reconcile/worker/CLI/提交参数/回放）；扩展 `NodeCgroupTests`
  （service 泛化、CPUQuota/TasksMax）、`NodePolicyTests`（组默认）、`NodeConfigTests`（jobs 配置）、
  `NodeWebTests`（`/api/node/jobs`）、`NodeClientAndPageTests`（任务列表/旧节点/失败清空）、
  `UiStructureTests`（XAML 绑定）、`NodeCliCommandTests`（run 新参数/配置输出）。
- 注毒（10 条）：`node-service-unit-scan`、`node-job-cpuquota-arg`、`node-job-tasksmax-arg`、
  `node-job-service-collect`、`node-policy-group-cpu-default`、`node-job-terminal-immutable`、
  `node-job-reconcile-lost`、`node-job-timeout-enforced`、`node-api-jobs-endpoint`、
  `node-page-jobs-binding`。
- 文档：新 `docs/PLAN-v0.96.0.md`；更新 `LINUX-NODE{,.en}.md`、`ARCHITECTURE.md`、`DATA-DICTIONARY.md`、
  `I18N.md`、`ROADMAP-v0.33-plus{,.en}.md`、`CHANGELOG.md`、`README.md`/`docs/README-zh.md`、
  `RELEASE-READINESS{,.en}.md`、`HANDOFF.md`；版本号 0.96.0；winget/scoop manifest（发布后）。
- 发布链照旧：`wharf version start memorytool --version 0.96.0` → `wharf test` → `wharf release --dry-run` →
  负责人看板点击 → `verify-release` / 本机替换 / manifest / 回执 / `wharf version complete`。

## 不做 / 约束

- 不做 v0.97 多节点、v0.98 GPU；不改 Windows 既有页面行为；不新增可见页（15 页不变）；
- 不做排队调度器/优先级抢占队列（v0.96 只做提交/查询/取消/历史/回放与资源限额）；
- 不自动开启 linger；不改 `policy.json` 既有字段语义（只增组默认 `cpuQuotaPercent`/`pidsMax`）；
- 本机验证只用 Windows 假 cgroup 树 + 真实子进程（cmd.exe）跑 worker 核心 + 本地 fake 节点 API 截图；
  真实 systemd transient service / CPUQuota / TasksMax 行为留待真实 Linux 机验证；不连 compute-160、不覆盖 `%APPDATA%`。

## 验收

1. `dotnet test` 全绿（`-warnaserror`），新增注毒全部 killed；
2. 临时数据目录验证：`jobs submit/list/show/logs/cancel/replay`（Windows 用注入 runner/真实子进程）、
   jobs 终态不可覆盖、daemon reconcile lost、时间线写入与回放；`config` 显示 jobs 配置；
3. `/api/node/jobs` 返回正确、旧节点/失败清空/节点页任务列表 zh/en 截图可用；
4. 文档/版本/i18n/数据字典/路线图/CHANGELOG/README 同步；发布回执补入 `docs/RELEASE-READINESS.md`。

## 实施记录

- 测试：`dotnet test` **2300 passed**（+40）：新增 `NodeJobsTests`（存储/终态不可覆盖/限额与 node.json jobs 配置/
  submit/cancel/reconcile/worker 真实子进程/Web/CLI 回放）；扩展 `NodeCgroupTests`（service 泛化、CPUQuota/TasksMax）、
  `NodeClientAndPageTests`（任务列表/旧节点 404/失败清空）、`UiStructureTests`（XAML 闭合绑定）；`python -m unittest
  discover -s tools/tests -p "test_*.py"` OK；App/Node Release `-warnaserror` 0 警告；
  `check-version-identity.ps1 -Candidate 0.96.0` 通过。
- 注毒：10 条全部 killed：`node-service-unit-scan`（CgroupV2_ListUnits_IncludesScopesAndServices）、
  `node-job-cpuquota-arg` / `node-job-tasksmax-arg` / `node-job-service-collect`
  （BuildArgs_AddsCpuQuotaAndTasksMax_OnScopeAndService）、`node-policy-group-cpu-default`
  （PolicyGroup_CpuQuotaAndPids_DefaultAndClamp_AndResolvePrecedence）、`node-job-terminal-immutable`
  （TryAppendJob_TerminalRecord_CannotBeOverwritten）、`node-job-reconcile-lost`
  （ReconcileLost_MarksMissingUnitsAfterGrace_AndKeepsTerminalPresentRecent）、`node-job-timeout-enforced`
  （Worker_Timeout_KillsProcessTree_AndMarksTimedOut）、`node-api-jobs-endpoint`（Jobs_Endpoint_* 2 用例）、
  `node-page-jobs-binding`（NodePage_HasJobsListBindings）。
- 截图 zh/en：新增 `docs/screenshots/{zh,en}/node-jobs.png`（1600×975；0.96.0 Release 构建 + 临时数据目录
  `.test-tmp/v096-shot-{zh,en}` + 本地回环假节点 API `127.0.0.1:52796`：2 个托管 scope（含 1 个 `.service`）、
  会话、趋势、后台任务 3 行（running/succeeded/failed）、策略事件；页面下滚 2 格显示会话 + 后台任务表；
  未连真实节点、未触碰真实 `%APPDATA%`；拍摄时暂停本机 0.95.0、拍完恢复 `--minimized`）。
- 偏差/发现：
  - `ReadJobs` 的 `days` 是「含当天在内的最近 N 天」窗口（第 -5 天的记录需 `days=6` 才包含）；测试按此口径。
  - 仓库 44 张截图统一 1600×975（125% DPI 下 1280×780 逻辑窗口）；节点页内容区未向 UIAutomation 暴露
    ScrollPattern（只有 TabControl 的滚动模式），改用鼠标滚轮滚动；滚轮 2 格后顶部从「已连接」开始，标题移出视野。
  - daemon reconcile 写 `mempilotd.log` 的 warn 日志 + stdout；reconcile 异常计入 tickError（连续错误/心跳 degraded）。
- 未验证 / 遗留：真实 Linux 主机（compute-160 未更新、未连接）上的 systemd transient service / `jobs exec` /
  `CPUQuota` / `TasksMax` / 超时杀进程树 / 取消（SIGTERM）/ `--collect` 卸载行为，以及真实 cgroup 采样时间线；
  其余 Windows/租约遗留同 v0.95.0。
