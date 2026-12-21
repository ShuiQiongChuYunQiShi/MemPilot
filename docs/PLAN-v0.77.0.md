# v0.77.0 实施计划：网络可见性（24h 趋势 + 结构化异常事件 + 按对象连接归属）+ 复盘前置小修

> 状态：✅ 已发布 v0.77.0（2026-12-22；commit `bd758f4`，1794 tests，证据 `EV-20261221-007`，
> 审批 `AR-20261222-0001-5d61` → job `J-20261222-000180-b5aa` 记 failed（发布脚本 verify 竞态，见
> `RELEASE-READINESS.md` §14；release workflow `50855297832` success，复跑 verify 通过），CI `50854572934`；
> 生命周期 `release` 阶段 failed 未归档（已带原因 abandon）；本机已替换为 0.77.0）。
> 依据：用户提出「网络这块继续优化和推进」；v0.77 路线图候选；2026-12-22 复盘前置项。
> 边界：只读；不新增处置动作/权限；不新增持久化字段与文件；**不做逐进程流量字节**（需 ETW，留后续
> spike）；只做 IPv4（与既有采样器一致）。

## A. 复盘前置小修

- `MainViewModel.RefreshAsync`：`_lastGpuMem` 在 `_lastProcs` 附近先赋值，`RefreshExternalProjects()`
  前移到 `await Dispatcher.InvokeAsync(...)` 之前（原在 UI 块之后），使同一 tick 的
  `UpdateCollections → RebuildOccupancyLedger` 与网络页归属读到刷新后的外部项目清单。
  `TabRebuildPolicyTests.RefreshAsync_RefreshesExternalProjects_BeforeUiRebuild` 源码顺序守卫。
- `docs/ROADMAP-v0.33-plus{.md,.en.md}` 事实基线刷新（2026-12-22、manifest 最新 0.76.0）；
  `DocsGuardTests.Roadmap_FactBaseline_MatchesLatestManifest` 从 `manifests/s/.../MemPilot/<ver>`
  目录推导最新版本并断言中英基线包含它。
- `CONTRIBUTING.md` 新增「Generating identity data」（`tools/sync-dg-whitelist.py` / `--check` /
  Python 测试）与发布清单第 3 步的**安装版 L4 冒烟**（`MEMPILOT_DATA_DIR` 临时目录 + dummy 项目）。
- `README.md` / `docs/PROJECT-SOURCE{,.en}.md` 补 `tools/sync-dg-whitelist.py` 的出处与重同步说明。

## B. Core

- 新增 `NetworkConnections`（`src/MemPilot.Core/Services/NetworkConnections.cs`）：
  - `ConnectionEntry(Protocol, State, LocalAddress, LocalPort, RemoteAddress?, RemotePort?, Pid)`。
  - `Snapshot()`：IPv4 `GetExtendedTcpTable(TCP_TABLE_OWNER_PID_ALL)` + `GetExtendedUdpTable(UDP_TABLE_OWNER_PID)`，
    复用 `NativeMethods.MIB_*ROW_OWNER_PID` 与 `NetworkHealthSampler.PortOf`；地址 `BitConverter` → `IPAddress`；
    缓冲不足重试一次；TCP/UDP 各自 fail-soft + `Diag`；无 IO、不落盘、无需管理员。
  - `NetworkHealthSampler.SampleTables` 改为聚合 `NetworkConnections.Snapshot()`（计数口径不变）。
- 新增 `ConnectionAttribution`（纯函数）：输入连接 + `OccupancyLedger` 行 → `NetworkAttributionSnapshot`
  （`Rows` / `TotalConnections` / `AttributedConnections` / `UnattributedConnections`）；一行一个对象，
  未匹配 PID 聚成 `unattributed` 行；TCP 连接/已建立、UDP 端点、去重进程数；按总连接数降序、名称升序。
- 新增 `NetworkHistory`（只读）：`ReadWindow(dataDir, window, now)` 读既有 `history/net-*.jsonl`
  （跨日、坏行跳过、可注入 now）；`Summarize(frames)` → 样本数/时间范围/端口峰值 TCP·UDP/重传率峰值/
  网关 RTT 均值与超时数（`GwRttMs = -1` 不计入均值）。
- `NetworkHealthSampler` / `NetworkHealthRecorder` / `NetworkMonitor` 行为不变（仅复用连接枚举）。

## C. App / UI（可视化交付）

- `MainViewModel.NetworkPage.cs`：
  - `RefreshNetworkPage()`（页签激活/刷新按钮）：`UpdateNetworkLive()` + `RefreshNetworkIncidents()` +
    后台 `LoadNetworkTrendAsync()`（`Task.Run` 读 24h → `Dispatcher.InvokeAsync` 构建/整体替换
    `PointCollection`，序号防旧结果覆盖）。
  - `UpdateNetworkLive()`（每 tick、仅网络页可见时调用）：现有实时指标 + `UpdateNetworkObjects()`。
  - `UpdateNetworkObjects()`：`NetworkConnections.Snapshot()`（同一份连接表里取 TCP LISTEN 作为 port 证据，
    不再重复枚举）→ `OccupancyLedger.Build(...)` → `ConnectionAttribution.Build(...)` → 行集合
    （未归属行显示本地化标签；TCP 显示「N（已建立 M）」；UDP；进程数）+ 汇总。
  - `RefreshNetworkIncidents()`：`Decisions.Recent(500)` 过滤 `Kind == "NetIncident"` 取最近 20 条
    （本地时间/Codes/Summary）+ 既有现场文件名列表。
  - 24h 折线：端口池 TCP/UDP 双折线（y 轴按峰值自适应，最小 1 + 15% 顶空）、重传率折线（最小 0.1% 上限），
    Canvas 700×120；摘要：采样点、时间范围、端口峰值、重传峰值、网关均值/超时。
  - 新公共状态：`NetworkPortTcpPoints` / `NetworkPortUdpPoints` / `NetworkRetransPoints` /
    `NetworkTrendSummaryText` / `NetworkTrendEmptyText` / `HasNetworkTrend` / `HasNoNetworkTrend`、
    `NetworkIncidentRows` + `HasNetworkIncidentRows` / `HasNoNetworkIncidentRows` / `NetworkIncidentEmptyText`、
    `NetworkObjectRows` + `NetworkObjectsSummaryText` / `NetworkObjectsEmptyText` / `HasNetworkObjectRows` /
    `HasNoNetworkObjectRows`；行类型 `NetworkIncidentRow` / `NetworkObjectRow`。
- `MainViewModel.cs`：UI 块 `UpdateCollections(...)` 之后 `if (ActiveTabKey == "network") UpdateNetworkLive();`。
- `MainWindow.Tabs.cs`：页签键映射把 `"network"` 透传为 `"network"`（`TabRebuildPolicy.Parse` 仍落 `Other`）。
- `MainWindow.xaml` 网络页：实时指标卡保留；新增「24h 网络趋势」「按对象连接归属（实时）」两张卡；
  「异常记录」卡加结构化事件列表 + 现场文件两个分区。全部用现有样式/令牌；新 en/zh 资源键
  `Network_Trend*` / `Network_Objects*` / `Network_ObjKind*` / `Network_ObjTcpText` / `Network_IncidentEvents*` /
  `Network_IncidentFilesTitle`，并更新 `Network_IncidentsNote`。

## D. 测试

- 新增 `NetworkConnectionsTests`（真实 `Snapshot()` 不抛 + 字段合法；`FromTcpRow` / `FromUdpRow` / `Ipv4Of`
  精确断言字节序）、`ConnectionAttributionTests`（项目/应用行、同对象多 PID、未归属聚合与 pid 0、排序、
  null/empty）、`NetworkHistoryTests`（24h 跨日窗口与过滤、坏行、缺目录、`Summarize` 峰值与 `-1` 哨兵）。
- 守卫：`TabRebuildPolicyTests.RefreshAsync_RefreshesExternalProjects_BeforeUiRebuild`；
  `DocsGuardTests.Roadmap_FactBaseline_MatchesLatestManifest`。
- `LocalizationParityTests` / `XamlResourceTests` / `ChartCollectionGuardTests` / `MainViewModelGoldenTests` /
  `NetworkHealthSamplerTests` 等现有守卫全绿。

## E. 文档与版本

- 本文件、`CHANGELOG.md` 0.77.0、`README.md` + `docs/README-zh.md`、`docs/ARCHITECTURE.md`、
  `docs/PRIVACY.md`、`docs/DATA-DICTIONARY{,.en}.md`、`docs/ROADMAP-v0.33-plus.md`、
  `docs/RELEASE-READINESS{,.en}.md` 标题、`CONTRIBUTING.md`、`docs/PROJECT-SOURCE{,.en}.md`、`csproj` 0.77.0。

## 验证

- 全量测试 **1794/1794**（+17）；App `-warnaserror` **0 警告**；`ps51-smoke` 通过；Python 工具测试 18 通过。
- 运行态冒烟（开发构建 + `MEMPILOT_DATA_DIR=.test-tmp/smoke-v077/data`；注入 24h `net-*.jsonl`
  145 帧 + dummy TCP 监听/连接 + 合成 `NetIncident` 决策）：
  - 主页占用账本含 `Net Test 项目 2 个进程`（合成项目 `nettest`，root 指向 dummy 目录；验证前置顺序修复）。
  - 网络页实时指标：采样时间随 tick 更新（00:38:07 → 00:39:07 → 00:40:08），TCP 连接/端口数变化。
  - 24h 趋势：`24h 采样 153 点（00:45–00:38）· 端口峰值 TCP 161 / UDP 64 · 重传率峰值 3.00% ·
    网关延迟均值 4 ms（超时 8 次）`；TCP/UDP 双折线与重传率折线渲染正常。
  - 按对象连接归属：`279 个连接/端点 · 已归属 41（4 个对象）· 未归属 238`；`Net Test 项目`
    `2（已建立 1）`（dummy server 的 1 LISTEN + 1 ESTABLISHED）、`Python` / `ZCode` / `NodeJS` 应用行与
    未归属行同屏；每次 tick 计数更新（自动刷新生效）。
  - `diag.log` 无错误。
- 发布：严格按 CONTRIBUTING 顺序（`wharf version start` → `wharf test` → `wharf release` → 看板点击）；
  发布后 `verify-release` / `-RequireRelease` / `check-winget-manifest`、安装版真机目视网络页、
  安装版 `MEMPILOT_DATA_DIR` 临时目录 L4 冒烟、回执与 `wharf version complete`。
