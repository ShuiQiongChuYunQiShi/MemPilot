# v0.88.0 实施计划：收尾（执行时刻快照 / Node 写防护与策略失败路径 / 脱敏与 i18n 守卫 / 数据目录清理 / 截图与 L4 重放 / winget 级联 / 状态收敛）

> 状态：✅ 已完成并发布 v0.88.0（2026-12-24；tag `v0.88.0` → `46db682`，证据 `EV-20261224-001`（1976 tests），审批 `AR-20261224-0002-0674` → job `J-20261224-000196-c7e2` succeeded）；T08 安装版 L4 重放发现执行快照未分类回归 → v0.88.1 修复。
> 依据：`2026-12-23 综合复盘`的 R23-03–R23-13、R23-18/R23-19，以及用户批准的 3 版拆分（v0.87 止血 → **v0.88 收尾** → v0.89 价值验证）。
> 本版不新增页面/观测维度；不新增 Linux 节点功能；只收口安全/语义/体验/证据债。

## 范围

1. **T04 `KillExecution` 执行时刻 live 快照 + 容差口径 + 共享执行 + UI 逐项 Lines（R23-03/R23-12，P1）**
   - `KillExecution.Run` 增加 `Func<IReadOnlyList<ProcessInfo>>? liveSnapshot = null` 参数：提供时在执行开始时
     重新枚举（App 传 `ProcessService.EnumerateProcesses`），不再用调用时的 `_lastProcs`；缺失/已变化/新出现
     只按「确认时的计划集合」处理，逐项 `跳过：确认后进程已退出或已变化，请重新确认`；
   - 两层口径写清楚并补边界测试：`KillPlan.StartMatches`（规划层 ±2s，容忍跨来源启动时间抖动）与
     `ProcessService.HandleMatchesStartTime`（执行原语精确相等，同一句柄的 TOCTOU 复检）——两层都在，
     不是重复；`KillPlanTests` 补 1.5s 通过 / 3s 拒绝；
   - 抽共享执行核：`MainViewModel` 新增 `Kill.cs`（`RunConfirmedKillAsync(ProjectKillPreview, DisposalContext)`），
     `ExecuteProjectKillAsync` / `ExecuteOccupancyKillAsync` 仅做目标解析、决策日志与结果记录，处置逻辑不再复制；
   - UI 可视化交付：`LastKillLinesText` / `HasLastKillLines` 绑定到主页「谁在占内存」卡与项目页顶部卡片
     的折叠 `Expander`（默认收起，逐项结果行，最多 20 行，超出注明）；动作结果仍显示状态栏摘要。
2. **T05 Node 写防护边界 + policy 失败路径（R23-04/R23-05，P1）**
   - `NodeWebServer.HandleConnectionAsync`：`/api` 写方法（POST/PUT/PATCH/DELETE）的
     `ValidateWriteRequest` 移到读取 body **之前**、无条件执行（即使 `Content-Length` 缺失/为 0）；
     `Content-Length` 缺失且是写方法时也先过校验，再回 411；
   - `ValidateWriteRequest`：Origin 与 Host 比较**完整 authority（含端口）**，不再 `HostOnly` 去端口；
     Host 归一化（小写主机名 + 端口）；回环监听时 Host 必须回环名（可带端口）；`HostOnly` 仅用于回环名判断；
   - 非回环 token：`WebCommand.Run` 非回环且 `--token ""`/空/空白 → 报错退出（不自动生成/不降级）；
     `--host ::` 等 IPv6 字面量解析校验；`NodeWebRoutes.IsAuthorized` 增加 `requireToken` 上下文
     （`NodeWebContext.RequireToken`）——非回环时 token 为空一律 401；
   - `PolicyRunner.RestoreFromLedger`：写失败保留 ownership（不 `Remove`）并记录 `error: ...` 事件；
     读账本不再只看最近 7 天（`SessionStore.ReadPolicyEvents` 增加「按存在的文件读取」或 `days=0` 全量），
     保证超过 7 天的旧冻结仍可重建所有权；
   - `PolicyActions.Apply`：账本写失败不再吞掉——`result.Result = "error: ledger_write_failed"`（或保留 ok 写
     同时报告 error），Web 因此走 409；抽 `AppendLedgerOrError`；
   - CLI `unfreeze --all`：默认只解冻本工具自有（账本中最后 freeze/ok）；新增 `--include-orphans` 显式解冻
     账本之外仍冻结的 scope；`NodeWebRoutes.Unfreeze` 的 `all=true` 同样只自有（新增请求字段 `includeOrphans`）；
   - `docs/LINUX-NODE.md`（+en）同步写清新语义；新增/更新 `NodeWebTests`（空 Content-Length 写、跨端口
     Origin、非回环空 token、ledger 写失败 409）与 `NodePolicyTests`（restore 跨越 7 天、写失败保留所有权、
     `--all` 只自有、`--include-orphans`）。
3. **T06 `RedactedReport` 显式映射 + 决策/审计 Args 守卫（R23-06/R23-10，P1）**
   - `RedactedReport.OutcomeOfAuditCode` 改为显式 `code → outcome` 表（含 `resume.blocked → failed`、
     `resume.retry/gave_up → failed`、`cleanup.resume_skipped/resume.cancelled → skipped` 等），
     未命中走 `unknown`（不回退模糊前缀猜测；可在 `diag` 记录一次未映射 code）；补 `RedactedReportTests`
     覆盖 ProjectKill / OccupancyKill / ProjectBudget / retry / gave_up / blocked；
   - `AuditTextTests.AuditArgs_HaveNoChineseLiterals` 扩展到 `new DecisionEntry`（同样允许 `#Key`/名称/数字，
     禁 CJK 字面量；`i18n-exempt` 注释可豁免）；清掉 `AutoActions.cs:526`、`JunkAdvice.cs`、`Collections.cs`、
     `Relief.cs` 等处的决策 Args 中文（改用稳定值/`#Key` 或省略 Args 并让 Reason 作旧回退）；
   - `AuditText.Render`：模板存在但 `string.Format` 异常时回退 `entry.Result`（不是返回模板原文），
     记 `Diag`/不抛；补模板 Args 数量匹配测试（`Audit`/`Decision` 键占位符数量，中英一致已有，补
     「调用点 Args 数量 ≤ 占位符数量或相等」守卫：允许少于占位符的半渲染由调用方负责，但要求 Args 数
     不小于模板占位符数）。
4. **T07 数据目录清理按文件名日期 + 当天保护 + 异步 + 不可读显式（R23-09，P1）**
   - `DataMaintenance.CleanHistory`：只处理 `history/` 顶层、文件名匹配 `*-yyyyMMdd.jsonl` 的文件；按文件名
     日期（`DateOnly.TryParseExact`）判断是否早于 `nowUtc` 的 `keepDays` 天；日期 >= cutoff（含今天）保留；
     非匹配文件一律保留；解析/删除失败计入 `FailedFiles`（`DataCleanupResult` 增加字段）；不递归、不跟随子目录；
   - `DataMaintenance.Measure` / `MeasureHistory` 增加可区分「不可读」的结果（或新增 `MeasureResult` 重载）：
     目录存在但枚举异常 → 标记 `Unreadable = true`，UI 显示「部分不可读」而非静默 0；
   - `MainWindow.SettingsPage.CleanHistory_Click`：确认后 `await Task.Run(() => CleanHistory(...))`（按钮禁用防重入），
     完成后显示删除数/释放/失败数；`RefreshDataUsage` 显示不可读提示；
   - `DataMaintenanceTests`：文件名日期解析（早于/等于/晚于 cutoff）、当天保护、非匹配文件保留、删除失败
     计入 Failed、不可读区分；真实数据路径验证（只读统计：用临时目录构造 45 天前 history 文件可删到）。
5. **T08 截图重拍 + 安装版 L4 重放（R23-08，P1；compute-160 未验证如实登记）**
   - 用安装版（当前 0.87.0+，临时数据目录 `MEMPILOT_DATA_DIR`）重拍 `docs/screenshots/zh|en` 至少 4 张：
     主页（含当前版本号/数据目录占用卡）、项目页、设置页「数据目录」卡（当前滚动位置）；
   - 安装版 L4 重放：临时数据目录 + 真实「dummy」测试进程（非系统/非受保护，如独立 `timeout`/`ping` 或测试
     可执行文件），走 UI 双确认或 CLI 等价路径，核对决策/审计/DisposalRecord；**不碰真实进程与 `%APPDATA%`**；
   - compute-160 停在 0.81 且无 SSH 授权：回执与 HANDOFF 明确写「未验证/未更新」，不补造；
   - `docs/RELEASE-READINESS.md`（+en）/`HANDOFF.md` 更新截图版本与 L4 重放记录。
6. **T09 winget workflow 级联修复 + release locked-mode（R23-11，P1）**
   - `release.yml`：`permissions` 加 `actions: write`；在创建 release 并校验通过后新增步骤
     `gh workflow run winget.yml --ref main -f version=$env:VERSION`（失败只 warning，不阻塞已发布资产）；
     `winget.yml` 已有 `workflow_dispatch` 输入 version，保留 `release: published` 兼容；
   - `release.yml` Restore (locked) 改为四项目逐个 `dotnet restore ... --locked-mode`（与 ci.yml 一致）；
   - `ReleaseGateTests`：断言 release.yml 调用 `winget.yml` 且 permissions 含 `actions: write`；四项目 locked-mode。
7. **T13 UI 状态收敛（R23-13，P2）**
   - 项目总览：`HasProjectsOverview` 改为 `Samples > 0`（1 个点也显示文字与一条水平/单点线，不再整卡消失）；
   - 网络 1 点：`ApplyNetworkTrend` 在 `frames.Count == 1` 时画两个同值点（水平线）；
   - 节点失败：`RefreshNodePageCoreAsync` 失败/坏响应时清旧行/旧趋势（scope/session/event/trend 清空）、
     `NodeCanWrite=false`，状态文案追加「数据已过期」；去掉 `MainWindow.Tabs.cs:99` 重复
     `RefreshNodePageAsync(force: true)`（保留 123 的主刷新，避免 8+8 API）；
   - 补页面状态单测（`NodeClientAndPageTests` 等）：1 点总览/网络、节点失败清旧行。
8. **T14 主页归因一句结论（R23-19 可做部分，P2）**
   - 新增 `MemoryAttribution`（Core 纯函数）：输入可用/总内存、占用账本最高行、近 24h 决策计数（GrowthWatch /
     ProjectBudget / CommitRelief 等），输出归因结构；App 用 `UiStrings` 渲染一行；
   - 主页内存卡下方新增 `Home_Attribution` 文本（无数据时显示「暂无足够数据」不猜）；单测覆盖归因分支。
9. **T15 术语外露修正（R23-18 可做部分，P2）**
   - `Projects_Basis_family_dg` 等用户可见文案去除 `download-guard` 内部代号（改为「应用族（身份已核验）」，
     英文同步）；`OccupancyLedger.BasisLabelKey` 相关文案检查；R-22 死路径（PriorityAdvisor 实验标注）
     记录到 HANDOFF/回执，不在本版删代码。

## 不做

- 不新增页面、观测维度、Linux 新功能（节点 L3/多节点）；不做暗色模式/换 UI 框架/内核驱动/商业证书；
- 不做外部动作（T10 用户招募/T11 winget 提交/SignPath/干净机演练/T12 outcome 闭环）——v0.89.0 且需用户授权；
- 不改已发布 tag/Release、不删历史复盘报告、不覆盖 `%APPDATA%` 真实数据；不把未验证项写成已验证。

## 验收

- 全量 `dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release` 绿；App/Node/测试 `-warnaserror` 0 警告；
- `tools/ps51-smoke.ps1`、`python -m unittest discover -s tools/tests -p "test_*.py"`、
  `tools/check-version-identity.ps1 -Candidate v0.88.0` 通过；
- 新守卫先证明旧代码红/新代码绿（记录输出）；涉及 `src/` 的改动若需注毒，登记 `tools/mutation-registry.json`；
- T04：确认后 PID 复用/新增 → 跳过并提示重新确认；`KillPlanTests`/`KillExecutionTests` 绿；UI Expander 可见；
- T05：空 Content-Length 写、跨端口 Origin、非回环空 token、ledger 写失败 409、跨 7 天 restore、`--all` 语义单测；
- T06：`resume.blocked` → failed；决策/审计 Args 全仓无 CJK 字面量；`Render` 异常回退 Result；
- T07：文件名日期清理/当天保护/非匹配保留/不可读区分单测；设置页清理不阻塞 UI；
- T08：截图与版本一致（含数据目录卡）；回执含安装版 L4 重放记录与未验证清单（compute-160 等）；
- 版本号 0.88.0（App/Node csproj）+ 文档同步（CHANGELOG/README/ROADMAP/RELEASE-READINESS/HANDOFF）+ 走码头审批链发布。
