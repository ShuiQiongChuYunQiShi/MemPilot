# v0.91.0 实施计划：程序管理 III（策略中心：应用/项目策略、命中说明、自动边界统一、处置前预览）

> 状态：✅ 已发布（2026-12-25，v0.91.0，tag `v0.91.0` → `d48ccf8`；审批 `AR-20261225-0001-c8d3` → job `J-20261225-000200-7b91` succeeded；回执见 `docs/RELEASE-READINESS.md` §29）
> 依据：`docs/REVIEW-2026-12-24.md` 版本路线图 v0.91.0；负责人 2026-12-25 确认的 4 个决策点
> （策略四档语义；核心组新增独立「策略」页签三分区；项目预算本地覆盖 + 应用预算仅提示；顺手修 `UnusedDetector` 未排除 `IsWhitelisted` 的既有缺口）。
> 基线：main@`d6bb648`（v0.90.0 回执）。本版只做程序管理第三段；不碰租约 API / Linux / 对外动作。

## 范围

### T01 策略存储与评估（Core）

**现状（探查）**：
- 保护/白名单/反馈分散在 4 套来源：`config.json`（`Whitelist` 子串 / `Blacklist` / `ProtectedNames`）、
  `feedback.json`（`MarkKeep/MarkCleanable/MarkSystem/MarkOwnProject`）、`ModeProfile.CleanPatterns/KeepPatterns`
  （隐藏模式页）、内置名单（网络基础设施/输入法/多进程应用/系统分类）。没有按应用/项目的策略规则存储。
- 预算只有外部项目清单（`external-projects.json`，只读）的 `memoryBudgetMb/vramBudgetMb`；
  项目页评级、`ProjectAlertPolicy` 超预算告警、趋势线、`lease run --project` 推导都用它。无本地覆盖、无应用预算。
- 守卫是单一网关 `DisposalGuard.Check`，`DisposalReject` 17 项；无「策略」拒绝原因。

**改动**：
1. 新增 `src/MemPilot.Core/Services/PolicyStore.cs`：
   - `PolicyMode` 枚举：`Inherit`（跟随默认）/ `AllowAuto`（允许自动）/ `TrimOnly`（自动仅压缩）/ `Whitelist`（白名单）/ `Protect`（保护）；
   - `PolicyRule`：`Id` / `TargetKind`（`path` / `directory` / `name` / `project`）/ `Target` / `Mode` / `BudgetMb`（int?）/ `Note` / `UpdatedUtc`；
   - `policies.json`（`SchemaVersion=1`）：copy-on-write 快照数组 + 写锁 + 原子写；损坏/旧数据回退空表不抛；
   - 校验（目标非空、模式合法、BudgetMb > 0）；同 `TargetKind + Target` 去重（更新即替换）；
   - 匹配（纯函数 `PolicyMatcher`）：精确路径 > 目录前缀（带路径边界）> 进程名（忽略大小写）；项目按 id（忽略大小写）；
   - 项目预算覆盖读取：`ProjectBudgetOverrides()` → `{ projectId: budgetMb }`。
2. 新增 `src/MemPilot.Core/Services/PolicyEvaluator.cs`（纯函数）：
   - `ResolveApp(rules, name, path)` / `ResolveProject(rules, projectId)` → 命中规则与来源；
   - `Analyze(procs, rules, cfg, profile)` → 逐进程生效策略（含来源、规则目标、`PolicyMode`）；
   - 命中项（`PolicyHit`）结构化列表：策略规则、反馈标记（保留/可清理/系统/自有项目）、
     `Config.Whitelist/ProtectedNames/Blacklist`、`ModeKeep`、`CleanPatterns` 命中、未识别（手动复核队列）、预算（正常/超预算）；
   - `BuildAppGroups(...)`：按 exe 路径（空路径回退进程名）聚合运行中进程 → 应用行（进程数、合计工作集、
     命中项、生效策略、应用预算与占用、超预算）；
   - `PolicyBudget.BudgetState(usedBytes, budgetMb)`：`None / Ok / Over` 与占比。
3. 生效与接线：
   - `ProcessInfo` 增 `PolicyMode` / `PolicySource`；
   - `ClassificationEngine` 增可选 `PolicyStore` 构造参数（默认 null，兼容既有测试），`Classify` 开头（与 `IsOwnProject` 同位置，
     hard-safety early return 也保留）写入；`ApplyFeedbackLabels` 不覆盖；
   - 项目策略：`RefreshExternalProjects()` 之后在 UI/`Engine.AfterRefresh` 之前，按 `_lastExternalObservations` 的归属 PID
     对仍为 `Inherit` 的进程应用项目规则（应用规则优先于项目规则）；
   - `DisposalGuard`（**只加偏好层，不改安全不变式顺序**）：
     - 新增 `DisposalReject.Policy`（`Guard_policy` zh/en）；
     - `!ManualOverride` 时：`Whitelist` / `Protect` 一律拒绝；`TrimOnly` 且 `kind != L1Trim` 拒绝；
     - `DisposalContext` 增 `PolicyOptIn`（默认 false）：为 true（模式自动清理 / 垃圾清扫 / 开机清理）时，
       `AllowAuto` / `TrimOnly` 放宽 `Workload` 与 `RecentlyActive` 两个**偏好性**拒绝；
       租约、批量压缩、项目强制结束等上下文 `PolicyOptIn=false`，不放开；
     - 其余安全不变式（身份/分类/前台/发声/游戏/AI 活跃/多进程应用/网络基础设施/输入法/自有项目/白名单/挂起/模式保留/成长迟滞/忙）原样保留；
   - `TrimSelection.ExplainUnsafe`：`DisposalReject.Policy → TrimReject.Protected`（`/api/plan` 契约不变）；
   - `UnusedDetector`：硬排除 `p.IsWhitelisted` 与策略 `Whitelist/Protect`（修既有缺口：标保留的进程仍进可清理候选）；
   - `ResidentEngine.AutoActions`：`AutoCleanup` 的 `CleanPatterns` 匹配补 `PolicyMode is AllowAuto or TrimOnly`；
     `TrimOnly` 命中且本应 L3 时降为 L1；`autoCtx` / `sweepCtx` 置 `PolicyOptIn = true`。
4. 预算接线：
   - 应用预算：仅提示（策略页徽章/说明/汇总），不触发自动处置、不写告警；
   - 项目预算：`ExternalProjectLedger.Observe` 增可选 `memoryBudgetOverrides`（本地覆盖/补充外部清单 `memoryBudgetMb`，
     在评级前生效，超预算告警/历史样本/趋势线随之使用生效预算）；`RefreshExternalProjectsCore` 与趋势/趋势线、
     `lease run --project` 读取本地覆盖。

### T02 策略页（新可见页签「策略」）

**位置**：核心组，`程序总览` 之后、`可清理` 之前；`Tag="policies"`（文件名 `Nav_Policies`）。
**结构**：顶部摘要卡 + 三分区 ToggleButton（沿用程序总览模式）。

1. **策略规则**（`PolicyRulesPanel`）：规则列表（目标类型/目标/策略/预算/备注/更新时间）+ 编辑表单
   （`PolicyTargetKindCombo` / `PolicyTargetBox` / `PolicyModeCombo` / `PolicyBudgetBox` / `PolicyNoteBox`）+
   「保存规则 / 删除选中 / 清空」；内联校验提示；选中规则回填表单。
2. **生效与命中**（`PolicyHitsPanel`）：按 exe 聚合应用列表（`PolicyAppGrid`：应用名、进程数、工作集、分类、
   生效策略、自动边界、预算、归属）+ 搜索框 + 筛选芯片（全部 / 命中规则 / 自动拦截 / 超预算 / 自有项目）；
   详情面板：路径/发布者/项目、命中来源列表（`PolicyHitList`）、L1–L4 自动边界与手动边界、
   预算占比；「为此应用新建规则」把目标路径与策略预填到规则表单。
3. **处置前预览**（`PolicyPreviewPanel`）：刷新按钮 + 汇总行 + 预览表（`PolicyPreviewGrid`：
   来源 / 开关状态 / 目标 / 动作 / 判定 / 原因）；合并四条路径：
   模式自动清理（`CleanPatterns` + 策略 `AllowAuto/TrimOnly`，L3 需 `AutoCloseCleanMatches` 且有窗口，`TrimOnly` 降 L1）、
   垃圾常驻清扫（`JunkSweeper.BuildPlan`）、开机垃圾清理（`StartupJunkPolicy.Decide`，区分已启用/影子/未启用）、
   未用候选（`_lastUnused` + 建议级别）；**只读不执行**（说明「执行仍走对应页面/按钮，同一安全网关」）；
   每条都经 `DisposalGuard.Check`（自动上下文）给出可执行/拦截与原因。

### T03 自动边界与手动复核统一

- 策略页「生效与命中」统一展示：策略规则 / 反馈标记 / 全局名单 / 模式保留或清理 / 分类与安全不变式 / 人工复核队列（Unknown）/ 预算；
- 自动边界与手动边界分开展示：自动路径给 `DisposalGuard(manualOverride=false)` 结果（L1–L4），
  手动路径给 `manualOverride=true` 结果与「确认框标注」（自有项目 / 策略 Protect）；
- 复核队列继续按 exe 聚合（可清理 / 保留 / 自有项目 / 联网核实），不新增绕过网关的路径；
- 不改 `KillPlan` / `DisposalGuard` 安全不变式；不自动 L4（`StartupJunkPolicy` 原约束不变）；不自动卸载软件、不启停服务。

### T04 测试 / 守卫 / 注毒

- 新增 `PolicyStoreTests`（读写/损坏回退/校验/去重/匹配优先级/目录边界/项目预算覆盖）、
  `PolicyEvaluatorTests`（命中项/应用聚合/预算状态/生效策略来源）、
  `PolicyGuardTests`（四档守卫行为/PolicyOptIn/不变式不被放宽/TrimSelection 映射/AutoCleanup 匹配与降级/
  UnusedDetector 排除/项目预算覆盖评级）、`PoliciesPageTests`（规则编辑/筛选/选择保持/空态/预览行/预填）、
  `PolicyPreviewTests`（四来源、启用状态、拦截原因）；
- 扩展 `UiStructureTests`（新页签 Tag、三分区、编辑表单、只读预览无执行入口、空态布尔绑定）、`UnusedDetectorTests`；
- 注毒 4–6 条登记 `tools/mutation-registry.json`（`policy-whitelist-guard`、`policy-trimonly-l3`、
  `policy-allow-workload-optin`、`policy-unused-whitelist`、`policy-project-budget-override`、
  `policies-xaml-preview-binding`），逐条 `mutation-check.ps1` 验证 killed。

### T05 i18n / 文档 / 版本 / 发布

- i18n：`Strings.zh-CN.xaml` / `Strings.en.xaml` 新增键（约 100–120）；同步 `docs/I18N.md`、
  `docs/ROADMAP-v0.33-plus{,.en}.md` 键数与状态；
- 文档：`CHANGELOG.md` [0.91.0]、`README.md`/`docs/README-zh.md`、`docs/ARCHITECTURE.md` 可见页 13→14、
  `docs/DATA-DICTIONARY.md`（`policies.json`）、`docs/RELEASE-READINESS{,.en}.md`、`HANDOFF.md`、本 PLAN 状态；
- 版本：`src/MemPilot.App/MemPilot.App.csproj`、`src/MemPilot.Node/MemPilot.Node.csproj` → `0.91.0`；
- 门禁：全量 `dotnet test`（Release）、App/Node/测试 `-warnaserror`、`tools/ps51-smoke.ps1`、Python tools 测试、
  `tools/check-version-identity.ps1 -Candidate v0.91.0`；
- 截图：zh/en（策略规则编辑 / 生效与命中 / 处置前预览；临时数据目录 + 种子策略，不覆盖 `%APPDATA%`）；
- 发布：码头审批链（`wharf version start memorytool --version v0.91.0` → `wharf test` → `wharf release --dry-run`
  → 用户看板点「通过并执行」→ verify/本机替换/manifest/回执 → `wharf version complete`）；单日第 1 版。

## 时程/风险与不做

- 不做：不自动卸载软件、不启停/禁用服务；不改安全不变式顺序、不放宽任何硬拒绝；不碰租约 API / Linux / 对外动作；
- 不放宽 `AllowAuto` 到租约/批量压缩/项目强杀（仅 `PolicyOptIn` 上下文放宽两条偏好拒绝）；
- 真实动作只在临时 `MEMPILOT_DATA_DIR` + dummy 目标上验证；不覆盖 `%APPDATA%` 真实数据。

## 验收

- 策略页签可见（核心组，程序总览之后）：三分区（策略规则 / 生效与命中 / 处置前预览）可切换，空态/编辑/校验/筛选/选择保持正常；
- 四档策略语义按确认生效：`whitelist`/`protect` 自动全拦（手动可越过并标注 protect）、`trim` 自动最多 L1、
  `AllowAuto` 参与自动清理且仅在自动清理上下文放宽 Workload/RecentlyActive；安全不变式不放宽；
- 生效与命中说明：每条命中来源、自动边界（L1–L4）、手动边界、预算占比可见且中英文均可读；
- 处置前预览合并四条路径，显示开关状态/动作/判定/原因，只读不执行；
- 项目预算本地覆盖在项目页评级/告警/趋势/`lease run` 生效；应用预算只在策略页提示；
- `UnusedDetector` 不再把 `IsWhitelisted` / 策略白名单进程列为可清理候选；
- 全量测试 + 注毒变红 + 文档守卫 + CI 绿；截图 zh/en 目视确认；wharf 生命周期与回执完成。

## 实施记录（2026-12-25）

- **T01**：`PolicyStore`（`policies.json` SchemaVersion=1，copy-on-write 快照 + 写锁原子写；`PolicyMode` 5 档：
  Inherit/AllowAuto/TrimOnly/Whitelist/Protect；`TargetKind=path|directory|name|project`；`PolicyMatcher`：精确路径 >
  目录（最长优先、路径边界）> 名称（忽略 `.exe`）；同目标去重、按 Id 更新）。`PolicyEvaluator`：`AnalyzeProcess`
  （策略规则/项目规则/自有项目/反馈保留·可清理·系统/全局白名单·受保护·黑名单/模式保留·清理/未识别复核队列）、
  `BuildAppGroups`（按 exe 聚合、应用/项目预算与超预算、项目总工作集）、`IsOverBudget`/`BudgetPercent`；
  `PolicyPreview` 只读纯函数（四来源 + 每来源 20 条上限 + Truncated）。`ProcessInfo` 增 `PolicyMode`/`PolicySource`；
  `ClassificationEngine` 可选 `PolicyStore`（默认 null 兼容）在 `Classify` 开头写入；`RefreshAsync` 在
  `RefreshExternalProjects()` 之后 `ApplyProjectPolicies()`（仅覆盖 Inherit，应用规则优先）。`DisposalGuard`
  偏好层新增 `DisposalReject.Policy` + `DisposalContext.PolicyOptIn`（白名单/保护自动全拒；仅压缩只允许 L1；
  允许自动/仅压缩在 `PolicyOptIn` 放宽 Workload/RecentlyActive；安全不变式顺序不变）；`TrimSelection` 映射 Protected；
  `AutoCleanupPolicy`（`Matches`/`MatchedByPattern`/`WantClose`）供 `ResidentEngine.AutoCleanup` 与预览共用；
  `autoCtx`/`sweepCtx`/开机清理上下文 `PolicyOptIn=true`，租约/批量压缩/项目强杀保持 false；`UnusedDetector`
  排除 `IsWhitelisted` + 策略白名单/保护；`ExternalProjectLedger.Observe` 增 `memoryBudgetOverrides` 在评级前覆盖预算，
  `RefreshExternalProjectsCore`/趋势/`lease run --project` 接本地覆盖；应用预算只提示不自动处置。
- **T02**：核心组新增「策略」页签（`Nav_Policies`、`Tag="policies"`，程序总览之后）：顶部摘要 + 三分区 ToggleButton；
  策略规则表 + 编辑表单（内联校验/同目标更新/选中回填/删除选中/清空）；生效与命中（按 exe 聚合、搜索、筛选芯片
  全部/命中规则/自动拦截/超预算/自有项目、详情 命中来源 `PolicyHitList` + L1–L4 自动边界/手动边界 `PolicyBoundaryList`
  + 「为此应用新建规则」预填）；处置前预览（汇总/四路径开关状态行/预览表/刷新；只读无执行入口）。
- **T03**：手动边界沿用 `DisposalGuard(manualOverride=true)`；自有项目/策略保护在详情与手动边界标注；
  复核队列（可清理/保留/自有项目/联网核实）口径不变；未改 KillPlan/DisposalGuard 安全不变式；未新增自动 L4、
  软件卸载或服务启停路径。`UiStructureTests` 守卫预览区无 `PolicyExecute/PolicyRun/PolicyKill/PolicyApply/PolicyDisable/PolicyUninstall` 入口。
- **T04**：新增 `PolicyStoreTests`、`PolicyEvaluatorTests`（含 `ExternalProjectLedger` 预算覆盖评级）、
  `PolicyGuardTests`（含 `UnusedDetector` 排除与 Theory 档位）、`PolicyPreviewTests`、`PoliciesPageTests`；
  `UiStructureTests` 增策略页结构/只读/空态/路由守卫；6 条注毒（`policy-whitelist-guard`、`policy-trimonly-l3`、
  `policy-allow-workload-optin`、`policy-unused-whitelist`、`policy-project-budget-override`、
  `policies-xaml-preview-binding`）全部 `mutation-check.ps1` 验证 killed。
- **T05**：App/Node csproj → 0.91.0；i18n en/zh 1214 → 1349 键（ja/ko/de/ru 3.3%）；I18N / ROADMAP /
  ARCHITECTURE（14 可见页 + 服务表 + 数据布局）/ DATA-DICTIONARY（`policies.json`）/ CHANGELOG /
  README / README-zh / RELEASE-READINESS（标题 v0.91.0，待发布）更新；全量测试与门禁、截图、发布回执发布后回填。
- **偏差/发现**：`UnusedDetector` 原实现只查 `Config.Whitelist`、未查已写入 `ProcessInfo.IsWhitelisted` 的
  反馈保留/策略白名单（候选列表会出现但执行时被网关拦）→ 已按计划修；`RegressionGuardTests.AutoL3` 依赖
  `AutoCloseCleanMatches` 邻近 `Task.Run`，保留注释锚点后守卫原样通过。
- **发布**（2026-12-25）：commit `d48ccf8`（含 `572ef84` 功能提交 + `63def6f` 注毒登记 + `d48ccf8` 中英列宽/截断与守卫原因文案修正、
  截图与键数同步），tag `v0.91.0` 指向 `d48ccf8`；证据 `EV-20261225-001`（2063 tests，绑定 `d48ccf8`，工作树干净）；
  审批 `AR-20261225-0001-c8d3`（看板「通过并执行」由负责人点击）→ job `J-20261225-000200-7b91` succeeded（exit 0，
  约 256 s）；CI `51731228885` success；release workflow `51731908117` success；winget workflow `51732413428` success；
  `verify-release.ps1 -Version v0.91.0` → `RELEASE VERIFIED (version)`；`check-version-identity.ps1 -RequireRelease` 通过；
  manifest `0.91.0` 四件套 + scoop 更新并通过 `check-winget-manifest.ps1 -Version v0.91.0`；本机替换 0.91.0
  （备份 `MemPilot.exe.0.90.0.bak`，sha256 `04ee96b8…b0389` 与 release 一致，`ProductVersion=0.91.0+d48ccf8…`，
  `--minimized` 运行中）；截图 zh/en 新增 `policies-rules / policies-hits / policies-preview` 并重拍 `home / processes`；回执见 §29。
