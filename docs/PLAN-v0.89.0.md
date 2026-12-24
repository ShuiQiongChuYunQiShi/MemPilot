# v0.89.0 实施计划：程序管理 I（可清理空态修复 / 自有项目 / 项目页双分区）

> 状态：✅ 已发布（2026-12-24，v0.89.0，tag `v0.89.0` → `8229990`；审批 `AR-20261224-0004-78d1` → job `J-20261224-000198-1d26` succeeded；回执见 `docs/RELEASE-READINESS.md` §27）
> 依据：`docs/REVIEW-2026-12-24.md`、负责人 2026-12-24 截图反馈与问答确认。
> 本版只做程序管理第一段：不碰租约 API / Linux 节点 / 外部动作（v0.89.0 T10–T12 暂缓）。
> 每个任务要求可视化交付；实现前先只读探查相关代码并核对本计划，有偏差先记录再动手。

## 范围

### T01 「可清理」页空状态遮挡修复 + `CollEmpty` 审计（bug，P0）

**现象**：`UnusedGrid` 已有候选行时，居中仍显示「当前没有可清理候选——观察期……」文案（负责人截图，v0.88.1）。

**根因（已确认）**：
- `src/MemPilot.App/MainWindow.xaml:1413-1416` 把 `CleanupEmptyText` 的 `Visibility` 绑到
  `UnusedCandidates` + `CollectionEmptyToVisibility`（`src/MemPilot.App/Helpers/CollectionEmptyToVisibility.cs`）；
- `UnusedCandidates` 是只读 `ObservableCollection`，`MainViewModel.CleanupPage.cs:15-24` 的 `RebuildUnused`
  每次 `Clear()` + `Add()` 原地修改；绑定只在属性变化时求值，启动为空 → `Visible` 后不再刷新。

**改动**：
1. VM 增加显式空状态布尔属性（如 `HasNoUnusedCandidates` / `HasUnusedCandidates`），在 `RebuildUnused` 末尾
   `OnPropertyChanged`；XAML 改绑布尔（`BoolToVis`），不再让转换器绑原地修改的集合。
2. 审计全部 `CollEmpty` 绑定（`MainWindow.xaml` 搜索 `CollEmpty`）：
   - `AuditEntries`（`MainViewModel.cs:39` 只读集合；`MainViewModel.Collections.cs:238-239` 原地 `Clear+Add`；
     XAML `1614,2064`）→ 同一 bug 风险，改成布尔属性或整体替换集合并通知；
   - `FilteredProcesses` / `DecisionEntries` / `ExternalProjectRows` 已是整体替换属性（`OnPropertyChanged`）→ 核对保持，
     必要时统一改为布尔空状态；
3. 守卫：`UiStructureTests` 增加结构断言（`CleanupEmptyText` 不得直接绑 `UnusedCandidates`+`CollEmpty`；
   空状态可见性来自 VM 布尔属性）；`MainViewModelGoldenTests`/可单测的纯逻辑覆盖空→非空状态切换；
   如改动 `src/` 守卫逻辑，按惯例登记 `tools/mutation-registry.json`。

**可视化**：修复后「可清理」页截图（有候选时不显示空状态文案；空候选项时正常显示）。

### T02 「自有项目」第三种状态（独立归属状态，P0）

**语义**（负责人确认：独立归属状态，不是垃圾、不是普通保留）：
- 按**可执行文件路径**登记（一次标记覆盖同路径全部进程；支持**目录级**标记，目录前缀覆盖其下 exe）；
- 自有项目进程：不进复核队列；不进可清理候选；不参与任何自动处置（自动清理/垃圾清扫/驻留引擎自动动作/租约腾挪候选）；
- 展示为独立归属（进程页/复核队列徽章或类别），可取消标记；后续可接到项目页/占用账本。

**数据与分类（建议实现，实施时按探查结果调整）**：
- 扩展 `FeedbackEntry`（`src/MemPilot.Core/Models/Models.cs:310-340`）增加 `MarkOwnProject`（或独立
  `OwnProjectStore` + `own-projects.json`，若与 `FeedbackEntry.Scope="software"` 目录语义冲突则用独立 store）；
  支持 exe 级（`Scope="process"`，`ExecutablePath` 精确）与目录级前缀匹配；提供添加/删除/列表；
- `ProcessInfo` 增加 `IsOwnProject`（或 `OwnProjectPath`）；分类阶段写入（`ClassificationEngine.cs`）；
  自有项目与已有 `MarkCleanable/MarkKeep/MarkSystem` 冲突时自有项目优先（或标记自有项目时清理冲突标记）；
- 排除点逐处确认：`UnusedDetector.cs`（硬排除，参照白名单/黑名单段）、`JunkAdvisor`/`JunkSweep`
  （`ResidentEngine.AutoActions.cs`）、`LeasePlanner`/`LeaseHardPlanner` 候选、`OccupancyLedger`/占用账本候选（如适用）。
  **手动单 PID 处置仍可用**（用户在进程页明确选择 + 确认框），但确认框需标注「自有项目」。
- 持久化：沿用现有 JSON 原子写/损坏回退；写测试覆盖保存/读取/迁移（旧数据无字段）。

**UI**：
1. 复核队列（`MainWindow.xaml:1348-1368`、`MainWindow.CleanupPage.cs:121-168`）：
   - 按**可执行文件路径聚合**（空路径退回进程名）：同一 exe 多进程合成一行，显示 `名称 ×N`、合计工作集、
     路径、发行者；选择行操作覆盖该路径全部进程（`guiyi` 4 行 → 1 行）；
   - 按钮改为四个：**标记为垃圾（可清理） / 标记为保留 / 标记为自有项目 / 联网核实**；
     新增文案（中英；同步 ja/ko 计数与 `docs/I18N.md`）；
   - 选中自有项目/保留时 `SelectionHint` 文案与入库行为；标记后下一轮刷新从队列消失；
   - 取消自有项目标记的入口：进程页右键菜单或设置页管理列表（必须可撤销，避免"一标永藏"）。
2. 进程页：自有项目徽章/列（或类别文本）+ 一个筛选芯片「自有项目」；现有分类/搜索/树/线程不受破坏。
3. 测试：FeedbackStore/分类/候选排除/复核队列聚合/路径与目录匹配/取消标记/非法路径；XAML 结构守卫；
   注毒条目（至少「自有项目被排除出候选」或「复核队列排除自有项目」被短路时测试变红）。

**可视化**：复核队列聚合行（含四个按钮）、自有项目徽章/筛选、标记前后对比截图（zh/en）。

### T03 项目页双分区「本地项目 / 第三方应用」（P1）

**现状**：项目页只绑 `ExternalProjectRows`（`MainViewModel.Projects.cs`，来源 `external-projects.json`）；
微信/Chrome/Node 等第三方应用只在主页 `OccupancyRows`（`MainViewModel.Occupancy.cs`，来源 `OccupancyLedger.Build`）展示。

**改动**：
1. 数据：把占用账本的应用族行（`OccupancyRow.Kind == OccupancyLedger.KindApp`）接入项目页
   （复用同一快照/构建，避免主页与项目页数字漂移；行对象按 Key 复用就地更新，避免 v0.76 的点击跨对象问题）；
2. XAML（`MainWindow.xaml` 项目 Tab）：顶部总览卡保留；下方双分区/tab：
   - **本地项目**：现有列表 + 详情（`ExternalProjectRows` / `SelectedExternalProject`），行为不变；
   - **第三方应用**：列表（名称、进程数、内存/提交/GPU/CPU、展开进程明细）+ 详情（进程列表：名称/pid/内存/GPU/CPU/归属依据）；
   - 空状态用布尔属性（见 T01），不要 `CollEmpty` 绑原地集合；
3. 操作：展开/收起进程；若提供「结束进程」动作，必须复用现有
   `BuildOccupancyKillPreview` / `ExecuteOccupancyKillAsync` + 双确认 + `KillPlan`/`DisposalGuard`（含 R23-01：
   `family:*` 通用运行时族拒整族 L4），不新增绕过网关的路径；按钮可用性按 preview 计算；
4. 测试：应用行构建/筛除项目行/空状态/选择保持；XAML 结构守卫；必要时注毒；
5. 文档/截图：README/README-zh、项目页说明（若有）、zh/en 截图（项目页双分区 + 第三方应用列表）。

**可视化**：项目页「第三方应用」分区截图（含微信/Chrome 等真实应用族，展开进程明细），本地项目分区截图，zh/en。

### T04 文档、版本与发布（所有版本通用）

- 文档：`CHANGELOG.md` [0.89.0]、`README.md`/`docs/README-zh.md` 当前版本摘要（不要写测试数）、
  `docs/ROADMAP-v0.33-plus{,.en}.md` 状态、`docs/RELEASE-READINESS{,.en}.md`（标题/§1 待发布 → 发布后回填实测 + §27 回执）、
  `docs/I18N.md`（若新增文案键，按 XAML 实际键数更新百分比，`DocsGuardTests` 会校验）、`HANDOFF.md`（本地）。
- 版本号：`src/MemPilot.App/MemPilot.App.csproj`、`src/MemPilot.Node/MemPilot.Node.csproj` → `0.89.0`；
  `docs/PLAN-v0.89.0.md` 发布后状态改 ✅。
- 测试/门禁：全量 `dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release`；
  App/Node/测试 `-warnaserror`；`tools/ps51-smoke.ps1`；`python -m unittest discover -s tools/tests -p "test_*.py"`；
  `tools/check-version-identity.ps1 -Candidate v0.89.0`；改 `src/` 的守卫按 `tools/mutation-registry.json` 注毒。
- 发布：走码头审批链 `wharf version start memorytool --version v0.89.0` → `wharf test memorytool` →
  `wharf release memorytool --version v0.89.0`（dry-run 生成 AR）→ **用户在码头看板点「通过并执行」（AI 不可代点）** →
  `verify-release.ps1` → 本机替换 0.89.0（默认授权）→ manifest/scoop 生成 → 回执提交（含截图）→ `wharf version complete`；
  单日最多 2 版；真实 L4/安装动作只用临时 `MEMPILOT_DATA_DIR` + dummy 目标。

## 不做

- 不做 v0.90+ 的已安装软件/服务/启动项总览、资源策略（v0.90/v0.91）；不碰租约 API（v0.92+）与 Linux（v0.95+）；
- 不做任何对外动作（T10–T12：真实用户招募/winget 提交/SignPath/干净机演练），需负责人另行授权；
- 不改已发布 tag/Release、不删历史报告、不覆盖 `%APPDATA%` 真实数据；不改 KillPlan/DisposalGuard 的安全不变式
  （自有项目只加「候选排除」与展示，不放宽任何处置规则）；
- 不做内核驱动/UI 框架更换/暗色模式/商业证书；不自动卸载软件、不自动禁用服务。

## 验收

- 「可清理」页有候选时不显示空状态文案；空候选时正常显示；`AuditEntries` 等同类绑定已审计修复；
- 复核队列同路径多进程聚合为一行；四按钮齐全；标记「自有项目」后：从复核队列消失、不进可清理候选、
  不参与自动处置与租约腾挪候选，进程页有徽章/筛选，可取消标记并恢复原状；全量测试与注毒通过；
- 项目页显示「本地项目 / 第三方应用」双分区；应用族数据与主页一致；展开/详情/安全操作正常；空状态正确；
- 截图（zh/en）已更新且目视确认；文档/版本/回执/wharf 生命周期完成；CI 绿。

## 实施记录（2026-12-24）

- **T01**：6 处 `CollEmpty` 绑定全部改为显式布尔属性（`HasNoUnusedCandidates` / `HasNoAuditEntries` /
  `HasNoFilteredProcesses` / `HasNoDecisionEntries` / `HasNoExternalProjects` / `HasNoThirdPartyAppRows`），
  在集合重建/属性赋值后 `OnPropertyChanged`；移除 `CollEmpty` 资源与 `CollectionEmptyToVisibility.cs`；
  `ReloadAudit` 改为 `Application.Current?.Dispatcher` 安全提交（无 Application 可测）；真机截图发现
  `Projects.cs` 直接字段赋值漏通知（「清单里没有项目」遮罩盖在列表）→ 补 `HasNoExternalProjects` 通知并加测试。
  `EmptyStateTests`（3）覆盖空→非空翻转与事件通知；`UiStructureTests` 逐属性断言。
- **T02**：复用 `FeedbackStore`：`FeedbackEntry.MarkOwnProject`（`Scope="process"` / `"directory"`）、
  `FindOwnProject` / `SetOwnProject` / `ClearOwnProject` / `OwnProjects`；目录前缀带路径边界；
  `ClassificationEngine.Classify` 开头写入 `ProcessInfo.IsOwnProject`（硬安全 early return 同样保留标记）；
  `DisposalGuard` 偏好层新增 `DisposalReject.OwnProject`（仅 `!ManualOverride` 拒绝，手动单 PID 可越过；
  既有安全不变式顺序不变），`TrimSelection` 映射回 `TrimReject.Protected`（`/api/plan` 粒度不变），
  `UnusedDetector` 与 `ReviewQueueBuilder` 显式排除；复核队列改为 `ReviewQueueRow` 路径聚合 + 四按钮；
  进程页徽章/「自有项目」筛选芯片/右键标记程序·目录·取消；设置页「自有项目登记」卡片逐条移除；
  `RunCleanup` 确认框对自有项目加注；`WithClassification` 保留 `IsOwnProject`。`OwnProjectTests`（14）+ 3 条注毒。
- **T03**：`RebuildOccupancyLedger` 同轮构建 `ThirdPartyAppRows`（仅 `Kind==app`，独立行对象按 Key 复用）；
  项目页总览卡下加互斥 ToggleButton「本地项目 / 第三方应用」+ 两个面板；应用左列卡片可展开进程明细，
  右列详情（内存/提交/GPU/CPU、进程表、结束进程按钮复用 `OccupancyKill_Click` 双确认 + kill plan/guard）；
  空状态布尔属性；`MainWindow.Tabs.cs` 增加 `"projects" => "projects"`，`RebuildActiveTab` 在 projects 页
  同样重建占用账本。`ProjectsAppsTests`（4）。
- **T04**：App/Node csproj → 0.89.0；i18n en/zh 1096 → 1119 键（含 `Guard_own_project`），I18N.md / ROADMAP
  计数与 ja 百分比（3.9%）更新；CHANGELOG/README/README-zh/RELEASE-READINESS/ROADMAP/HANDOFF 更新；
  全量 2004 tests；App/Node `-warnaserror`；`ps51-smoke.ps1`；Python tools 31 tests；
  `check-version-identity.ps1 -Candidate v0.89.0`；开发构建临时数据目录真机冒烟（中英文）。
- **偏差/发现**：`MainWindow.Tabs.cs` 把 `node` 映射为 `"other"` 而 `RefreshAsync` 用 `ActiveTabKey == "node"`，
  节点页自动轮询条件疑似永不成立（既有问题，本版未修，已记 HANDOFF）。
- **发布**（2026-12-24）：commit `8229990`，tag `v0.89.0`；证据 `EV-20261224-003`（2004 tests）；审批
  `AR-20261224-0004-78d1` → job `J-20261224-000198-1d26` succeeded；CI `51572250168`、release `51573360602`、
  winget `51573815382` success；`verify-release -Version v0.89.0` / `check-version-identity -RequireRelease` /
  `check-winget-manifest -Version v0.89.0` 通过；本机替换 0.89.0（备份 `MemPilot.exe.0.88.1.bak`，
  sha256 `acfb73fa…dc9c3`、`--minimized` 运行中）；截图 `docs/screenshots/{zh,en}` 新增/更新 10 张（安装版 0.89.0 +
  临时数据目录）；回执 `docs/RELEASE-READINESS.md` §1/§27。
