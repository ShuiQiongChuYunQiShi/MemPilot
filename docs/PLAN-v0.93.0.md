# v0.93.0 实施计划：租约 II：硬保障与证据

> 状态：✅ 已发布（2026-12-25，v0.93.0，tag `v0.93.0` → `d9efabe`；审批 `AR-20261225-0004-e41c` → job `J-20261225-000202-72bd` succeeded；回执见 `docs/RELEASE-READINESS.md` §31）。基线：main@`8ae3019`（v0.92.0 回执）。
> 依据：`docs/REVIEW-2026-12-24.md` 路线图 v0.93.0；负责人 2026-12-25 确认继续。
> 本版只做租约硬保障与证据（验证链 / 失败回滚过期语义与审计 / 结构化 relief / 账本导出 /
> 项目与应用级预算 / 详情与证据视图）；不碰 Linux、程序管理、跨机与对外动作。

## 范围

### T01 Core：验证链、结构化 relief、预算、账本

1. `LeaseEvidence.cs`（新）：
   - `LeaseRestoreSummary`（total/restored/exited/failed/pending/verdict）与 `LeasePlanLink`；
   - `LeaseEvidenceEntry`（schemaVersion 1）：一次租约/排队请求的完整终态证据——请求与归属、目标/前后/实测/缺口、
     排队与时间、plan/预算/结构化 relief、挂起进程与恢复结果、结论（`verdict`）、原因与记录时间；
   - `LeaseVerification`（纯函数）：
     - `OutcomeOf`：挂起进程归一化为 `pending / restored / exited / failed`（旧数据无 outcome 时回退 `Restored` 布尔）；
     - `SummarizeRestore`：**exited（进程已退出）是中性结果**，不算失败；有 failed 或终态仍 pending → `incomplete`；
     - `VerdictOf`：终态优先级 `failed > restore_incomplete > observed_only > shortfall > verified`，
       活跃/排队/占位返回各自状态；
     - `ToEntry` / `ToLiveEntry`：把租约快照转为账本/证据条目（深拷贝挂起列表与预算）。
2. `LeaseHardPlanner.cs`：`LeaseSuspendedProcess.Outcome`（稳定字符串）；
   `LeaseManager.Clone` 深拷贝 `Relief / Plan / Budget / Suspended.Outcome`（旧实现 FindById/List 丢结构化证据）。
3. `LeaseBudgetPolicy.cs`（新，纯函数）：
   - `LeaseBudgetScope`（project/app 作用域）与 `LeaseBudgetEvaluation`（逐作用域 committedBefore/requested/
     committedAfter/availableBefore/remainingAfter/exceeded）；
   - `NormalizeScopes`（去重、忽略非法、同 key 取更小预算）；`Evaluate`（同作用域 live 租约 target 合计 +
     本次 target；`queued` 无 deadline 或未到期计入，过期不计）；
   - `ResolveScopes`：项目预算 = 项目策略规则 `BudgetMb` 优先于外部清单 `memoryBudgetMb`；
     应用预算 = requester 进程映像命中 `path > directory > name` 策略规则且 `BudgetMb > 0`（两者都配置时都检查）。
4. `LeaseLedgerStore.cs`（新）：`lease-ledger.jsonl`（数据目录），构造只读不建文件；`Append` 才创建目录/文件；
   追加即按保留期（30 天）与上限（1000 条）裁剪；坏行容忍并在下次追加时重写；写失败 fail-soft；
   `Query`（默认新→旧）、`Find`、`ExportJson`（envelope + 时间升序，支持 limit）、`ExportCsv`（固定列头、
   引号/逗号/换行转义）。
5. `LeaseManager`：
   - `LeaseRequest` 增 `PlanId`（外部 JSON）与 `BudgetScopes/PlanLink`（`[JsonIgnore]`，仅宿主/API 注入）；
   - `LeaseInfo` 增 `Plan / Budget` 与只读 `RestoreSummary / Verdict`（序列化给客户端）；
   - `TryReserve / TryEnqueue` 增 `out LeaseBudgetEvaluation? budgetRejected` 重载：锁内先评估预算，
     超限直接拒绝且不占位/不入队；成功把预算快照写入租约；
   - `EvaluateBudget(req, now)` 供 `/api/plan` 输出预算可行性；
   - `FinishLease` 顺序：先同步 `RestoreHook`（写回 restored/exited/failed）→ 锁内刷新幂等终态快照 →
     写账本终态条目 → 发事件（修复旧实现"先捕获幂等终态快照再恢复"导致重放看不到恢复结果）；
   - `Release / 过期` 记录 `kind=lease` 条目；`CancelQueued / ExpireQueued` 记录 `kind=queue` 条目；
     `FailReservation` 记录 `failed`（直接占位失败发「失败」事件；排队晋升后失败仍发「排队失败」），
     可携带失败 relief + 未解决挂起列表供账本/证据展示；排队失败/超时/取消不占幂等键不变；
   - `Ledger` 属性（可选注入，接口 fail-soft）。
6. 结构化 relief：`LeaseReliefResult` 追加（向后兼容默认值）
   `Action`（`full/observe-only/failed`）、`ObserveReason`、`Error`、`RollbackRestored`、`RollbackFailed`、
   `TrimAttempted`、`TrimFreedBytes`、`TrimSignedFreedBytes`、`SuspendCandidates`、`SuspendBytes`；
   `LeasePlanner.LeasePlan` 追加 `PlanId / GeneratedUtc / Budget`。
7. 失败/回滚语义：
   - 腾挪执行器未预期异常：同步回滚本次已挂起进程，返回 `Action=failed` + 回滚计数；
   - 服务端收到失败结果：`FailReservation`（500 `relief_failed` + `leaseId` + `rolledBack`），防御性再恢复残余；
   - 占位丢失：恢复孤儿挂起 + 500 `reservation_lost` + `leaseId/restored/restoreFailed`；
   - 归还/过期恢复失败：`restore_incomplete` 结论写账本；决策日志新增 `lease.failed` / `lease.restore_incomplete`。

### T02 API：planId 关联、预算门槛、证据与账本端点

1. `LeaseApiService`：
   - `POST /api/plan`：生成 `planId`（12 位）与 `generatedUtc`，写入内存最近计划（指纹 = 现有请求指纹，
     保留 10 分钟/上限；重启清空）；响应带 `budget` 评估；
   - `POST /api/lease`：可选 `planId`——未知/过期 → `400 plan_not_found`；指纹不一致 → `400 plan_mismatch`
     （均释放幂等占位；失败不锁 key）；匹配 → 租约响应含 `plan{planId,status:"matched",feasible,projectedAvailableGb,...}`；
   - 预算超限 → `409 {"error":"lease_budget_exceeded","detail":...,"scopes":[...],"retryAfterSeconds":5}`
     （`waitSeconds>0` 也不入队；释放幂等键）；
   - `/api/status`：capabilities 增 `lease.budget` / `lease.evidence` / `lease.ledger`，`lease.plan-link`
     仅预演能力存在时出现；limits 增 `ledgerMaxEntries=1000` / `ledgerRetentionDays=30`；新增 `ledgerEntries`；
   - 新端点：
     - `GET /api/leases/ledger?limit=N`（默认 100，1..1000）→ `{schemaVersion, generatedUtc, total, entries}`
       （entries 新→旧）；
     - `GET /api/lease/{id}/evidence` → 活跃/排队中的实时证据，或账本中该 id 的终态条目；未知 404 `not_found`；
   - 租约 JSON 追加 `relief` 新字段、`plan`、`budget`、`verdict`、`restoreSummary`；归还/过期响应含恢复后的
     `suspended[].outcome/restored/restoreNote`；直接失败响应带 `leaseId`；
   - 失败结果（`IsFailedRelief`）走 `FailReservation` 并带 `rolledBack`。

### T03 App：详情与证据视图、宿主预算解析、CLI/MCP

1. 租约页改为 master-detail：
   - 顶部摘要卡增加「导出租约账本」（SaveFileDialog JSON/CSV）；
   - 左侧三表：活跃租约（可选中）、服务端队列（可选中取消）、租约账本（终态 lease/queue，选中看证据）；
   - 右侧「租约详情与证据」面板：标题/元信息/结论 + 五段验证链：1 预演（planId/可行/预计/将挂起/排除）→
     2 申请与实测 + 结构化腾挪（动作、清理、压缩/释放字节、挂起/候选/字节、排除/点名排除；observe-only 原因；
     失败与回滚计数）→ 3 归还与生命周期 → 4 项目/应用预算逐作用域 → 5 恢复验证 + 挂起进程行
     （PID/名称/占用/outcome/说明）；
   - 选择保持：刷新时活跃租约终止若进入账本，自动选中同 Id 账本行；空态显式布尔；
   - 只读约束不变：无释放/续期/处置入口（导出仅写账本副本）。
2. `MainViewModel`：
   - `LeaseLedgerStore`（数据目录）注入 `LeaseManager.Ledger` 与 VM（构造只读，不破坏默认关闭租约 API 的启动无副作用）；
   - `ResolveLeaseBudgets`：策略规则 + 外部项目清单 + `_lastProcs` 查 requester 进程，委托 `LeaseBudgetPolicy.ResolveScopes`；
   - `ExecuteLeaseRelief` 拆外层异常回滚 + `ExecuteLeaseReliefCore`，填充结构化字段、observe-only 原因；
   - `RestoreLeaseSuspended` 写 `Outcome`（restored/exited/failed），失败时额外记 `lease.restore_incomplete`；
   - `LeaseEvent` 处理「失败」→ `lease.failed` 决策日志；
   - `RefreshLeasesPage` 读账本最近 50 条；`RebuildLeaseDetail`、`ExportLeaseLedger`。
3. CLI：
   - 新命令 `mempilot lease export [--out path] [--format json|csv] [--limit N] [--data-dir dir]`
     （只读 `lease-ledger.jsonl`；无 `--out` 打 stdout；CSV 带 BOM；退出码 0/1/2）；`App.xaml.cs` 单实例前拦截；
   - `lease run`：申请前尽力 `/api/plan` 并把 `planId` 带进申请（旧服务端忽略，不阻断）；归还后结果行追加
     `verdict`（读响应 verdict，旧服务端按 relief/缺口/恢复推导）；恢复判定按 `outcome`（exited 中性）；
     `lease_budget_exceeded` 按冲突退出 4 并给可行动文案；usage 更新；
   - `LeaseHttp.Explain` 识别 `lease_budget_exceeded` / `plan_not_found` / `plan_mismatch`。
4. MCP：`mem_lease` 接受并透传 `planId`，识别 `lease_budget_exceeded`（不重试），归还摘要包含 exited 与 verdict；
   工具描述同步。
5. i18n：zh/en 各新增 70+ 租约证据/详情/账本/决策文案键（共 1478）；`skills/mempilot/SKILL.md` 同步。

### T04 测试 / 守卫 / 注毒

- 新增：`LeaseEvidenceTests`（恢复分类/verdict 优先级/条目映射）、`LeaseLedgerTests`（按需创建/上限/保留期/
  坏行/JSON/CSV/写失败）、`LeaseBudgetTests`（规范化/评估/解析/Manager 原子准入）、
  `LeaseApiEvidenceTests`（planId 匹配/未知/不匹配、预算 409、异常/失败结果回滚、幂等终态快照、队列账本、
  evidence/ledger/status）、`LeaseManagerEvidenceTests`（归还/过期/失败/排队终态/Clone）、
  `LeaseExportCommandTests`（export CLI、结果行 verdict、恢复 outcome、旧服务端回退、Explain）；
- 扩展：`LeasesPageTests`（详情面板/选中转移/挂起行/导出）、`UiStructureTests`（新表/面板/按钮/只读）、
  `McpServerTests`（planId/预算错误/归还摘要）、`OpenSourceReadinessTests`（Core 方法定位）；
- 注毒新增 10 条：`lease-verdict-precedence`、`lease-restore-exited-neutral`、`lease-ledger-cap`、
  `lease-ledger-expired-ignore`、`lease-plan-mismatch`、`lease-budget-reject`、`lease-budget-policy-override`、
  `lease-run-exited-neutral`、`lease-mcp-planid-forward`、`leases-xaml-detail-binding`，全部验证 killed。

### T05 文档 / 版本 / 截图 / 发布

- `docs/LEASE-API.md`、`docs/ARCHITECTURE.md`（15 可见页不变 + `lease-ledger.jsonl`）、`docs/DATA-DICTIONARY{,.en}.md`、
  `docs/I18N.md`、`docs/ROADMAP-v0.33-plus{,.en}.md`、`CHANGELOG.md`、`README.md` / `docs/README-zh.md`、
  `docs/RELEASE-READINESS{,.en}.md`（§1 + §31 回执）、`HANDOFF.md`、`skills/mempilot/SKILL.md`、`MANIFEST`；
- 版本号 0.93.0（App/Node csproj），`check-version-identity.ps1 -Candidate 0.93.0` / `-RequireRelease`；
- 截图 zh/en：`leases-active.png` / `leases-queue.png` / `leases-detail.png`（临时数据目录 + 临时代理 API；
  observe-only + 真实软租约链路产生 plan/预算/relief/ledger 证据；不碰 `%APPDATA%` 真实数据）；
- 发布：`wharf version start memorytool --version 0.93.0` → `wharf test` → `wharf release --dry-run` →
  等待负责人看板点击 → `verify-release.ps1` / 本机替换 / winget+scoop manifest / 回执提交 / `wharf version complete`。
  本日为第 2 版（单日上限 2 版）。

## 不做 / 约束

- 不改已发布 tag/Release；不覆盖 `%APPDATA%` 真实数据；真实 L2/L4/安装动作只在临时数据目录 + dummy 目标上做；
- 不做释放/续期/处置的 UI 按钮（仍走 API/CLI/MCP）；不自动释放活跃租约；不启动 v0.94 事件流/SDK/跨机；
  不碰 Linux 节点与程序管理；不做外部动作（T10–T12 继续暂缓）；
- 现有 `/api/leases`、`/api/lease`、`/api/queue` 契约保持向后兼容（只增字段/端点）。

## 验收

1. 2162+ 测试全绿（App/Core `-warnaserror`），新增 10 条注毒全部 killed；
2. 临时数据目录端到端：`/api/plan` → planId → `/api/lease` → 证据 → 归还 → 账本/证据端点；预算 409；
   失败回滚与幂等重放终态；`lease export` JSON/CSV；`lease run` 结果行 verdict；
3. 租约页 zh/en 截图可用：三表 + 验证链详情（预演/实测/腾挪/归还/预算/恢复）无截断；只读边界不变；
4. 文档/版本/i18n/数据字典/路线图/CHANGELOG/README 与发布回执同步。

## 实施记录

- 提交：`beca085`（feat：租约 II——验证链/结构化 relief/预算门槛/账本与证据视图）+ `d9efabe`（test：强化详情绑定
  守卫与账本保留期注毒锚点）；tag `v0.93.0` 指向 `d9efabe`；回执/manifest 提交随后 push main。
- 测试/注毒：`dotnet test` 2162 passed；`wharf test memorytool` 证据 `EV-20261225-003`（default 链 pass，绑定
  `d9efabe`，工作树干净）；10 条新注毒全部 killed（初跑 `lease-ledger-expired-ignore` 与 `leases-xaml-detail-binding`
  survived → 修正锚点/精确断言后复测 killed）。
- 发布链：CI `51795677134` success；审批 `AR-20261225-0004-e41c`（负责人看板点击）→ job
  `J-20261225-000202-72bd` succeeded（exit 0，约 264 s）；release workflow `51796340246` success；winget
  workflow `51796715519` success；`verify-release.ps1 -Version v0.93.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` 通过；`check-winget-manifest.ps1 -Version v0.93.0` 通过。
- 资产：setup 60,456,017 `4814c5f3…d52a02`；portable 1,215,612 `373eef40…f5e5c1`；win-x64 65,528,591
  `eab2a74e…1f227a`；linux-x64 39,352,718 `a85b81ed…5abb02ee`；SHA256SUMS 377 `5b30ac1f…f2e2444`。
- 本机安装替换为 0.93.0（备份 `MemPilot.exe.0.92.0.bak`；sha256 与 release 一致；`FileVersion=0.93.0.0`、
  `ProductVersion=0.93.0+d9efabe…`；`--minimized` 运行中，crash.log 无增量）。
- 截图：`docs/screenshots/{zh,en}/` 重拍 `leases-active.png`/`leases-queue.png` 并新增 `leases-detail.png`；
  临时数据目录 + 临时代理 API 种子（`requesterPid=999999` ObserveOnly，无真实腾内存/挂起；zh active/detail 的
  证据链条目来自负责人反馈前的一次临时 soft 请求，仅 L1 安全子集压缩，无 L2/L3/L4；反馈后所有复拍改为
  ObserveOnly 并验证选中保持）。真实 L2 硬租约模拟留待笔记本（`jishi-laptop`）。
- 仍遗留：真实 Linux/cgroup 行为；compute-160 未更新；真实外部用户试用 / winget PR / SignPath 暂缓；
  真实 L2 挂起/恢复端到端与真实业务进程策略放宽未在本机验证；`lease run` 真实端到端仅单测 + mock 覆盖。
