# v0.100.0 实施计划：三域资源治理 + 第三方监管 + 方法论

> 状态：✅ 实施完成并随 v0.101.0 统一发布（2026-12-28；未单独发布/无独立 tag）。
> 依据：负责人 2026-12-28 批准的 v0.98 后专项窗口多计划工作流，计划 B（MemPilot v0.100.0）。
> 本版在三域地基（A）之上做资源治理汇总/预检/压力动作与第三方应用监管；不做 Linux AMD/算力机（C）、
> 不做码头默认租约/接入自动化（D）、不做 20 项目逐项改造（E）。

## 关键设计决策

1. **三域治理是纯函数只读快照**：`ResourceGovernance.Build` 汇总 `system`/`third_party`/`project`
   三域（固定顺序），项目归属复用 `ExternalProjectLedger`（unit → path → cmdline → port → tree），
   应用族经 `AppIdentityCatalog`（`MultiProcessApps` + download-guard 目录）识别，系统域判定
   `IsSystemDomain` 与预检/规划器同源。不可用指标（GPU/CPU/内存提交余量）保持 `null`，**不伪造 0**。
   `GET /api/resources` 由宿主 provider 提供；未接线/异常返回 `503 {"error":"resources_unavailable"}`，
   `/api/status` 只在接线后声明 `resources` 能力。
2. **第三方应用覆盖扩展**：`MultiProcessApps`/`AppIdentityCatalog` 增 QQ 音乐、网易云音乐、腾讯会议、
   抖音、剪映、Bilibili 族与显示名（`qqmusic`/`netease_music`/`wemeet`/`douyin`/`jianying`/`bilibili`），
   同名族与 download-guard 清单归并。
3. **策略规则增压力动作与来源**：`PolicyRule.PressureAction`（默认 `inherit`；`none`/`trim`=L1/
   `suspend`=L1+L2/`close`=L1+L2+L3 显式）与 `Source`（manual/precheck/priority/import）；旧
   `policies.json` 无字段时规范化回落 `inherit`/`manual`，未知动作在写入/加载时拒绝。`PolicyStore.AddOrUpdate`
   更新既有规则时未指定的 priority/pressureAction/source 保留原值。
4. **统一压力规划器**：`ResourcePolicyReliefPlanner.Resolve` 同时供 `ResidentEngine.Pressure`
   （CommitRelief/FloorTrim）与 `LeaseHardPlanner`/`LeasePlanner` 使用：
   - 默认排除（系统域/Unknown/保护/白名单/策略保护/前台/活跃租约根/发声；自有项目由 `DisposalGuard` 排除）；
   - 代理/VPN 名单（`LeaseHardPlanner.DefaultDenyNames`）默认不挂起/不关闭；
   - app 规则动作/优先级优先于 project 规则；
   - `DisposalGuard` 偏好层强制动作矩阵（`ManualOverride` 可越过偏好层，硬不变式不放宽）；
   - **L4 强杀永不自动**，保留手动双确认；`close` 必须显式配置，旧全局开关只影响 `inherit`。
5. **预检“只读建议 + 显式确认落盘”**：`ResourcePrecheck.Build` 只读生成项目/第三方应用族建议；
   `mempilot resources precheck` 默认不写盘；`Apply`（CLI `--apply` 或项目页确认按钮）只新增缺失规则
   （`Action=add`；`Mode=inherit`、`Source=precheck`），已有规则 `Action=keep` **绝不覆盖**。
   系统域与 Unknown 不出建议。建议优先级：媒体娱乐族 P40、`kind=service` 项目与 DevTool/Game/AI/工作族 P60、
   后台服务/膨胀软件 P30+`trim`、其余 P50；项目清单 `priority` 优先于默认建议。

## 设计摘要

### 1. 三域治理与 API（B1）
- 新 `src/MemPilot.Core/Services/ResourceGovernance.cs`：`ResourceGovernanceObject`、
  `ResourceDomainSummary`、`ResourceGovernanceSnapshot`（SchemaVersion=1、Method=`three-domain-v1`、
  NodeId/CapturedUtc/TotalPhysicalGb/AvailablePhysicalGb/CommitFreePct/ProcessCount/总工作集/私有/
  GPU/CPU/ActiveLeaseCount/ShadowCount/Domains 3 项/TopObjects 前 10）；`IsSystemDomain`/`DomainOf`/`Build`。
- `LeaseApiService` 增可选末尾 `resourceProvider`；`GET /api/resources` 200/503；caps 增 `resources`；
  `UnifiedSchema.Describe` 端点表增 `/api/resources`。

### 2. 应用身份、策略字段与统一规划器（B2）
- `MultiProcessApps`/`AppIdentityCatalog` 扩展 6 个中文应用族及显示名；`ProcessInfo.PolicyPressureAction`；
  `ClassificationEngine.ApplyAppPolicy` 同步压力动作。
- `PolicyStore`：`PolicyPressureActions`、`PolicySources`、规则字段、`AddOrUpdate` 支持/保留新字段、
  `Normalize` 兼容旧文件、`NormalizePath/Name` public。
- `DisposalGuard` 自动偏好层按动作矩阵拒绝（`DisposalReject.Policy`）；`ResourcePolicyReliefPlanner`
  `Resolve/ResolveMap/Filter/PriorityResolver`；`LeaseHardPlanner.PickSuspendCandidates` 与
  `LeasePlanner.Build` 接入 `pressureRules/projectByPid/priorityOf`；`ResidentEngine.Pressure`
  在 CommitRelief/FloorTrim 使用统一决策与优先级排序（保留 `safeSet.Where(p => p.HasVisibleWindow)`
  源码守卫子串）；MainViewModel 接线 `Engine.PressureRules`/`ProjectByPid` 与租约规划参数。
- `PriorityCommand` 保留 pressureAction/source；`MainViewModel.PoliciesPage`/`MainWindow.PoliciesPage`
  表单与表格增 PressureAction/Source；`MainWindow.xaml` + 中英字符串（+23 键，en/zh 1608）。

### 3. 预检 CLI/UI 与策略 CLI（B3）
- 新 `src/MemPilot.Core/Services/ResourcePrecheck.cs`：`ResourcePrecheckSuggestion`/`Report`/
  `ResourcePrecheckReasons`（常量避免 DecisionCodeCoverage 正则误抓）/`Build`/`Apply`。
- 新 `src/MemPilot.App/Cli/ResourcesCommand.cs`：`mempilot resources precheck [--json] [--apply]
  [--source <file>] [--data-dir <dir>]`；默认只读；真实采集 read-only config/ExternalProjectSource/
  ProcessService/ServiceService/FeedbackStore/ProgramCatalogService/PolicyStore/ClassificationEngine。
- 新 `src/MemPilot.App/Cli/PolicyCommand.cs`：`policy set <kind> <target> ...` / `policy list [--json]`。
- `App.xaml.cs` 单实例前路由 `policy`/`resources`。
- 新 `ViewModels/MainViewModel.Resources.cs`（预检行/只读刷新/确认应用）+ Projects 页预检卡片
  （`ResourcePrecheckCard`、刷新/应用按钮、摘要与列表）+ `MainViewModel.Projects.cs` 计算治理快照/预检；
  `MainWindow.ProjectsPage.cs` 两个 Click 处理。
- 文档新增 `docs/RESOURCE-METHODOLOGY.md`（+en）固化三域、生命周期、优先级/动作矩阵、预算校准、
  新项目/第三方/算力机接入清单与边界。

### 4. 测试、注毒与文档（B4）
- 新测试：`ResourceGovernanceTests`（三域汇总/GPU/超预算、应用族扩展、PolicyStore 往返/拒绝/默认、
  能力矩阵、DisposalGuard 矩阵、Planner 默认排除/动作/优先级、LeaseHardPlanner 集成、预检 Build/
  Apply 不覆盖/幂等、policy/resources CLI 与只读默认）、`ResourceApiTests`（/api/resources 200/503/
  capabilities）、`ResourceV0100UiTests`（XAML/表单绑定、刷新只读、保存保留动作）。
- 更新 `SuspendLifecycleTests`（`qqmusic` 变为已知应用族 → 测试数据改 `qqmusic_driver`）。
- 新注毒 20 条（`resource-domain-system`、`resource-gpu-null`、`resource-app-overbudget`、
  `resource-api-capability`、`resource-api-missing-provider-503`、`policy-store-preserve-pressure`、
  `policy-store-reject-pressure`、`policy-store-default-pressure`、`disposal-pressure-none`、
  `disposal-pressure-trim`、`disposal-pressure-suspend`、`planner-system-exclude`、
  `planner-proxy-exclude`、`planner-inherit-no-close`、`planner-app-priority-wins`、
  `lease-planner-allowsuspend-filter`、`precheck-apply-no-overwrite`、`precheck-apply-source`、
  `policy-cli-preserve-pressure`、`resources-cli-readonly`）逐条验证 killed。
- 文档/版本：新增本文件、`RESOURCE-METHODOLOGY{,.en}.md`；更新 `LEASE-API.md`、`UNIFIED-SCHEMA.md`、
  `DATA-DICTIONARY{,.en}.md`、`ARCHITECTURE.md`、`PROJECT-SOURCE{,.en}.md`、`I18N.md`、
  `ROADMAP-v0.33-plus{,.en}.md`、`RELEASE-READINESS{,.en}.md`、`README.md`/`docs/README-zh.md`、
  `CHANGELOG.md`、`HANDOFF.md`；版本号 0.100.0；CHANGELOG 中未发布的 0.99.0 标注 `not released`。

### 5. 发布准备（按负责人新指示延后）
- 负责人在 B 执行期间指示：全部专项计划开发完成前不走码头审批/发布，只本地开发提交；
  等最后一个版本开发完成后再统一走发布。因此本版**只做本地 commit，不 push、不建 tag、不调用
  `wharf version start/release`**。后续统一发布时再处理未发布的 v0.99.0/v0.100.0 候选与发布链。

## 不做 / 约束
- 不做 Linux AMD GPU/算力机共管（C）、码头默认租约/接入自动化（D）、20 项目改造（E）；
  不做内核驱动、GPU 硬显存配额、自动 L4 强杀；测试用临时数据目录，不碰真实 `%APPDATA%`；
  不改已发布 tag/Release；不 push。

## 实施记录
- 编译：`dotnet build src/MemPilot.App/MemPilot.App.csproj -c Release --nologo` → 0 警告 0 错误；
  `MemPilot.Core` 0 警告。
- 测试：全量 `dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -v q --nologo`
  → **2470 passed / 0 failed / 0 skipped**（v0.99.0 基线 2444，+26；3 个新测试文件并更新
  `SuspendLifecycleTests`）。
- 注毒：20 条新增全部 **killed**（`tools/mutation-check.ps1 -Name <name>` 逐条验证，文件按原哈希恢复）：
  `resource-domain-system`、`resource-gpu-null`、`resource-app-overbudget`、
  `resource-api-capability`、`resource-api-missing-provider-503`、`policy-store-preserve-pressure`、
  `policy-store-reject-pressure`、`policy-store-default-pressure`、`disposal-pressure-none`、
  `disposal-pressure-trim`、`disposal-pressure-suspend`、`planner-system-exclude`、
  `planner-proxy-exclude`、`planner-inherit-no-close`、`planner-app-priority-wins`、
  `lease-planner-allowsuspend-filter`、`precheck-apply-no-overwrite`、`precheck-apply-source`、
  `policy-cli-preserve-pressure`、`resources-cli-readonly`。
- 版本/构建：`MemPilot.App.csproj` 与 `MemPilot.Node.csproj` 0.100.0；
  `dotnet build src/MemPilot.App/MemPilot.App.csproj -c Release --nologo -warnaserror`（含 Core）
  0 警告 0 错误；`powershell -File tools/check-version-identity.ps1 -Candidate 0.100.0` →
  `version identity ok: csproj 0.100.0, latest tag v0.98.0`；Python
  `python -m unittest discover -s tools/tests -p "test_*.py"` → 38 tests OK。
- 发布：按负责人指示延后；本版仅本地提交，未 push、未建 tag、未调用码头审批/发布。
