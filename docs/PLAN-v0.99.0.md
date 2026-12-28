# v0.99.0 实施计划：租约核心改革（三域地基）

> 状态：✅ 实施完成并随 v0.101.0 统一发布（2026-12-28；未单独发布/无独立 tag）。
> 依据：负责人 2026-12-28 批准的 v0.98 后专项窗口多计划工作流，计划 A（MemPilot v0.99.0）。
> 本版只做 Windows 租约核心与三域地基：`ResourceDomain`、CPU/GPU 多维准入、`JobObject` 硬限、
> 服务租约、影子租约、优先级；不做第三方应用治理/资源汇总/预检（B）、不做 Linux AMD/算力机（C）、
> 不做码头默认租约（D）、不做 20 项目改造（E）。

## 关键设计决策

1. **三域模型与兼容**：`ResourceDomain` = `system` / `third_party` / `project`，缺省 `project`
   （旧客户端无字段保持兼容）；租约请求/响应、事件、证据、CSV 账本、统一 schema、影子租约均携带域。
2. **多维准入是纯函数**：`LeaseResourceAdmission.Validate/Evaluate` 被 `/api/plan`、`/api/lease`
   与 `lease check/attach` 共用；`LeaseManager` 在锁内同时校验预算 + CPU + GPU
   （`TryReserve`/`TryEnqueue`/`TryPromoteQueued`/`TryAttachService`）。
   - CPU：在途（active/reserving/未超时 queued）租约 `cpuPercent` 之和 ≤ 100。
   - GPU 同一 GPU 索引上：同项目共享按**项目 max** 计承诺（不是求和）；`exclusive` 跨项目互斥
     （同项目可共存）；容量 `used + committed + req ≤ total − 512 MiB reserve`。
   - 探测不可用/用量不可读/多卡未指定索引/索引非法 → fail-closed 拒绝（稳定错误码 `gpu_*`）。
     GPU 快照来自宿主 `GpuInfoService`/`GpuMemoryService`（注入 `LeaseManager.GpuDevicesProvider`），
     单卡自动定位索引，多卡要求显式 `gpuIndex`。
3. **`JobObject` 硬限诚实边界**：`jobMemoryLimitBytes` → `JOB_OBJECT_LIMIT_JOB_MEMORY` +
   `JobMemoryLimit`；`cpuRatePercent` → `JobObjectCpuRateControlInformation` `ENABLE|HARD_CAP`，
   `CpuRate = percent × 100`。设置/绑定失败即**失效**（不静默降级）：`lease run` 杀掉已启动子进程
   （或不起子进程），exit `7`，结果行 `childExit:null` + `hardLimit:"E_LEASE_HARD_LIMIT"`。
   `--auto-renew` 由 CLI 在子进程存活期间按半 TTL 调 `POST /api/lease/{id}/renew`。
4. **服务租约**：`service=true`（必须有根 PID）直接建 active 观察租约（`relief.action=observe-only`，
   `observeReason=service-attach`），不占腾挪槽、**不计任务预算**（`LeaseBudgetPolicy` 跳过
   `Service` 行）；宿主每秒维护：根进程存活（PID+启动时间 ±2s）则过半 TTL 自动续期，根退出/过期释放。
   外部清单 `serviceAttach:true` 的项目由 `ServiceLeaseCoordinator` 按导出端口找监听 PID 自动附着
   （同项目去重；监听者变化/项目失活/数据源不可用释放）。
5. **影子租约**：`ShadowLeaseManager` 由 Projects tick 喂入
   `ExternalProjectLedger.Observe`（运行中外部项目）与策略应用规则匹配出的进程观测；ID 为
   `shadow-<kind>-<target>`，字段含 domain/budgetMb(可空)/observed/gpu/ratio/overBudget/priority/advice；
   状态迁移写 `shadow.registered` / `shadow.exceeded` / `shadow.cleared` 事件
   （`LeaseEventTypes` 13→16），实体 `kind=shadow`。`GET /api/shadows` 未接线 503，接线后返回
   `shadows + yieldSuggestions`；`/api/status` capabilities 增 `lease.shadows`。
6. **优先级**：`PolicyRule.Priority`（0–100，null 未设；新增中性 `inherit` 模式供只设优先级的规则使用；
   目标类型增 `app`，按 `AppIdentityCatalog` 族键/显示名匹配）。租约请求显式 `priority` 优先
   （JSON setter 区分缺省与显式 50），否则按项目规则 → 外部清单 `priority` → 应用规则 → 50 回落；
   影子/服务租约同口径。`TrimSelection` 与 `LeaseHardPlanner` 安全边界过滤后按有效优先级升序，
   再按可回收量/空闲度降序。CLI `mempilot priority set <project|app> <target> <low|normal|high|0-100>`
   与 `priority list [--json]` 原子写 `policies.json`（保留既有模式/预算/备注）。

## 设计摘要

### 1. 数据契约与准入（A1/A2）
- 新 `src/MemPilot.Core/Services/LeaseAdmission.cs`：`ResourceDomain`、`LeaseGpuDevice`、
  `LeaseCpuAdmission` / `LeaseGpuAdmission` / `LeaseAdmissionEvaluation` / `LeaseAdmissionCodes`、
  `LeaseResourceAdmission.Validate/Evaluate`。
- `LeaseRequest` 增 `domain`、`cpuPercent`、`gpuVramMb`、`gpuMode`、`gpuIndex`、`maxMemoryMb`、
  `autoRenew`、`service`；`LeaseInfo`/`Clone`/`CloneRequest` 同步；`PrioritySpecified` 区分显式优先级。
- `LeaseBudgetPolicy.Evaluate` 跳过 `Service` 租约；`LeaseQueuePolicy.Fingerprint` 纳入新字段。
- `LeaseVerification.ToEntry`/`LeaseEvidenceEntry`、`LeaseEvents`/`LeaseEventEntry`、
  `UnifiedLease`/`UnifiedSchema.Describe`、`LeaseLedgerStore.ExportCsv` 增 domain/资源/服务字段。
- `LeasePlan` 增 `memoryFeasible` 与 `admission`；`/api/plan` 在校验后评估准入并合并 `feasible`。
- 准入拒绝返回 `409` + `{error:<code>, detail, admission}`（`cpu_exceeded`、`gpu_exceeded`、
  `gpu_exclusive_conflict`、`gpu_unavailable`、`gpu_usage_unavailable`、`gpu_index_required`、
  `gpu_index_invalid`）；字段校验 `400`（`invalid_*`、`gpu_vram_mb_required`、`service_requires_pid`）。
- `LeaseManager` 增 `GpuDevicesProvider` / `RequesterAlive` / `TryAttachService` /
  `EvaluateAdmission` / `MaintainServiceLeases`；队列晋升失败转 `failed`（`admission_rejected: ...`）。

### 2. JobObject 与 CLI（A3/A4）
- `JobObject`（App/Helpers）：内存与 CPU HARD_CAP 硬限、`LastError`、回读内核限额（测试）与真实子进程绑定。
- `LeaseRun`：新参数与请求体透传、`--auto-renew` 半 TTL 续期、硬限失败 exit 7 与结果行 `hardLimit`；
  `AcquireWithWait` 把准入拒绝按冲突退出 4。
- `LeaseClient`：新子命令 `check`（POST `/api/plan`，exit 0/4/3/2，`--json`）与
  `attach`（POST `/api/lease` `service:true`，`--pid` 或 `--port` 解析本机监听 PID，`--gb` 可回退项目预算），
  所有相关命令支持资源参数；`App.xaml.cs` 入口拦截 `priority`/`check`/`attach`。

### 3. 影子/服务附着与优先级（A5/A6）
- 新 `ShadowLeaseManager`（Core）：`Observe`、`List`、`BuildObservations`（外部项目 + 策略应用，排除已归属外部项目的 PID）。
- 新 `ServiceLeaseCoordinator`（Core）：`Sync`/`Clear`/`Tracked`，按端口找监听 PID、去重、失活释放。
- `ExternalProjectSource.Parse` 增 `priority`（0–100）与 `serviceAttach`（bool）；`wharf-projects-export.py`
  从 `manifest.resources.lease` 导出这两个字段（完整 exporter 扩展留给 D）。
- 新 `LeasePriorityPolicy`（Core）：命名档位（low=20/normal=50/high=80）、请求/进程优先级解析；
  `PolicyStore` 增 `PolicyRule.Priority`、`app` 目标、`inherit` 模式；`PolicyMatcher.MatchApp` 支持 `app` 族匹配。
- 新 `Cli/PriorityCommand`、`mempilot priority set/list`；MainViewModel 接线 GPU 快照、进程存活、
  优先级解析、影子喂入、服务自动附着，并在租约预演/腾挪排序中传入优先级解析器。
- UI：政策/项目/租约页显示优先级（项目/策略表新增 Priority 列，租约表新增 Domain/Resources 列），
  策略与项目页提供 P20/P50/P80 一键调级（中英文新增 9 个键，en/zh 1585）。

### 4. 测试与注毒（A7）
- 新测试：`LeaseAdmissionTests`（校验/CPU/GPU/原子拒绝/晋升复检/服务租约/预算豁免/证据 CSV）、
  `ShadowLeaseTests`、`ServiceLeaseCoordinatorTests`、`LeaseV099ApiTests`（HTTP 集成）、
  `LeaseV099CliTests`（options/exit7/JobObject 内核回读+真实子进程/check/attach/priority CLI/排序/UI 守卫）。
- 更新 `LeaseSchemaTests` 与 `LeaseApiEventsTests`（事件数 13→16、新 capabilities、`/api/shadows`）。
- 新注毒 15 条全部 killed：`lease-domain-default`、`lease-cpu-limit`、`lease-gpu-reserve`、
  `lease-gpu-exclusive`、`lease-gpu-failclosed`、`lease-service-budget-exempt`、
  `lease-promotion-admission`、`lease-service-auto-renew`、`lease-service-reason-endreason`、
  `jobobject-mem-flag`、`jobobject-cpu-hardcap`、`jobobject-cpu-rate`、`lease-hardlimit-exit7`、
  `shadow-exceeded-event`、`shadow-cleared-event`。
- 文档/版本：新增本文件；更新 `LEASE-API.md`、`EVENTS.md`、`UNIFIED-SCHEMA.md`、
  `DATA-DICTIONARY{,.en}.md`、`ARCHITECTURE.md`、`PROJECT-SOURCE{,.en}.md`、`I18N.md`、
  `ROADMAP-v0.33-plus{,.en}.md`、`RELEASE-READINESS{,.en}.md`、`README.md`/`docs/README-zh.md`、
  `CHANGELOG.md`、`HANDOFF.md`；版本号 0.99.0。

### 5. 发布准备（照旧）
- `wharf version start memorytool --version 0.99.0` → `wharf test memorytool`（证据绑 HEAD）→
  `wharf release --dry-run` → 负责人在码头看板点「通过并执行」→ `verify-release.ps1`、本机替换、
  winget/scoop manifest、`RELEASE-READINESS` 回执、`wharf version complete`。

## 不做 / 约束
- 不做第三方应用资源治理/资源预检/方法论（B）、Linux AMD GPU/算力机共管（C）、码头默认租约与接入自动化（D）、
  20 项目逐项改造（E）；不做内核驱动、GPU 硬显存配额、自动 L4 强杀；不碰真实 `%APPDATA%`（测试用临时目录）；
  不改已发布 tag/Release；不 push（只有本地提交 + 码头审批链发布）。

## 实施记录

- 编译：`dotnet build src/MemPilot.App/MemPilot.App.csproj -c Release --nologo` → 0 警告 0 错误；
  `MemPilot.Core` 0 警告。
- 测试：全量 `dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release --nologo`
  → **2444 passed / 0 failed / 0 skipped**（v0.98.0 基线 2366，+78；5 个新测试文件
  `LeaseAdmissionTests` / `ShadowLeaseTests` / `ServiceLeaseCoordinatorTests` / `LeaseV099ApiTests` /
  `LeaseV099CliTests`，并更新 `LeaseSchemaTests` / `LeaseApiEventsTests`）。
- 注毒：15 条新增全部 **killed**（`tools/mutation-check.ps1 -Name <name>` 逐条验证，文件按原哈希恢复）：
  `lease-domain-default`、`lease-cpu-limit`、`lease-gpu-reserve`、`lease-gpu-exclusive`、
  `lease-gpu-failclosed`、`lease-service-budget-exempt`、`lease-promotion-admission`、
  `lease-service-auto-renew`、`lease-service-reason-endreason`、`jobobject-mem-flag`、
  `jobobject-cpu-hardcap`、`jobobject-cpu-rate`、`lease-hardlimit-exit7`、`shadow-exceeded-event`、
  `shadow-cleared-event`。
- Python：`python -m unittest discover -s tools/tests -p "test_*.py"` → **38 tests OK**（含导出脚本
  `priority`/`serviceAttach` 新增断言）。
- 版本/构建：`MemPilot.App.csproj` 与 `MemPilot.Node.csproj` 0.99.0；
  `dotnet build ... -c Release --nologo -warnaserror`（App/Core）0 警告 0 错误；
  `powershell ... tools/check-version-identity.ps1 -Candidate 0.99.0` → `version identity ok: csproj 0.99.0, latest tag v0.98.0`。
