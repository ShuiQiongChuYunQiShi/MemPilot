# v0.105.0 实施计划：质量门禁与发布一致性

> 状态：✅ 实施完成（2026-12-30，本地提交；候选未发布）
> 依据：`docs/ROADMAP-v0.102-plus.md`（自用优先）、`docs/REVIEW-2026-12-29.md` D07–D10、D21、D27 与 S1–S7/S10/S12/S14。
> 原则：门禁脚本先红后绿、负例可验证；不做新功能。

## 范围与实施记录

- [x] **D07 CI/发布门禁**：
  - `ci.yml`：Test 改 `-c Release -v q -warnaserror` 并设 `MEMTEST_BASH=C:\Program Files\Git\bin\bash.exe`；
    新增 `Python tool tests`（`python -m unittest discover -s tools/tests -p "test_*.py"`，39 tests）；
    新增 `linux-node` job（ubuntu-latest：locked restore Node、`dotnet build MemPilot.Node -c Release -warnaserror`、
    `bash -n` 三个节点脚本、Python 工具测试）；覆盖率门槛补 `MemPilot.Node`（60%）与 `MemPilot` App（35%），
    Core 保持 60%（实测 Core 83.0% / Node 77.4% / App 49.5%），缺条目即红。
  - `release.yml`：Test gate 改 `-c Release -v q -warnaserror`、设 `MEMTEST_BASH`；新增 Python 工具测试步骤。
  - `wharf.project.json`：`default`/`test` 链新增 `check-release-consistency.ps1` 与 Python 工具测试。
- [x] **D08 审批 fail-closed**：`publish-release.ps1` 强制要求 `commit`（非空且匹配 HEAD 前缀）与 `service`
  （非空且覆盖 memorytool/all），缺字段直接失败；README/README-zh 与 `release.yml` 头部明确
  「直接 `gh workflow run release.yml` 不是审批路径」及 workflow 门禁边界；`ReleaseGateTests` 断言。
- [x] **D09 修文档矛盾**：CHANGELOG 0.101.0 发布态；PLAN-E §7 完成/发布态与 wharf.project.json 入库说明；
  ROADMAP 中英审批表述与 manifest 基线（0.101.0）；RELEASE-READINESS 中英 compute-160 验证/恢复状态、
  隐私待办清理；PLAN-v0.101.0 测试数 2486；ARCHITECTURE 13→16 事件类型归属；COMMUNITY-TASKS Task B 文案；
  本地 HANDOFF 标题/数字。
- [x] **D21/S6/S12/S14 发布单一数据源与一致性门禁**：
  - 新增 `docs/release-facts.json`（latestReleased 0.101.0；0.101.0 含 tag/date/commit/tests/verified[4]/unverified[2]；
    候选 0.102.0–0.105.0 列出）；新增 `tools/check-release-consistency.ps1`（校验 tag、CHANGELOG 发布段、
    RELEASE-READINESS 最新段（标题/测试数/compute-160）、PLAN 状态与测试数、ROADMAP manifest/最新 tag、
    PLAN-E 陈旧状态、verified/unverified 字段、候选不得已有 tag）。
  - 在修复前运行脚本红（7 条 MISMATCH：CHANGELOG 0.101.0、RR.en、PLAN-v0.101.0 2486、ROADMAP 审批/manifest、
    PLAN-E），修复后绿（`release consistency ok: latest released v0.101.0; verified 4, unverified 2`）。
  - 测试：`V0105ReleaseToolingTests` 正向夹具、当前仓库绿灯、CHANGELOG 陈旧/缺 tag/缺 verified 负例。
- [x] **D10/S10 版本节奏**：新增 `tools/check-release-rhythm.ps1`（同日已有 ≥2 个 tag 时拒绝再打 tag；
  支持 `-Root`/`-Date`）；`publish-release.ps1` 打 tag 前调用；测试用临时 git 仓库构造同日两 tag → 拒绝；
  不同日期 → 通过。
- [x] **D27 测试卫生**：新增 `[EnvironmentFact]`（发现期按环境条件设置静态 Skip 原因；xunit 2.9 运行器不支持
  动态 SkipException，已实测后改为静态属性）；改造 GPU 使用/适配器、真实 behavior 回放、反作弊路径、系统进程保护、
  svchost 验签、白名单条目、非 Linux/Windows 平台、bash 脚本共 10+ 处静默 `return`；本地全量 3 skipped 显式原因。
  `GUARD-GUIDE.md` 类别表按注册表全量 50 类重生成（含条目数与示例），`MutationRegistryTests.GuardGuide_ListsEveryCategoryInRegistry` 守卫。
- [x] **S1/S4/S5/S7**：
  - S1：新增注毒 `lease-run-redirect`（`LeaseRun.cs` 重定向转发块）→ killed（`LeaseV099CliTests`，真实子进程输出透传测试）。
  - S4：`OnlineLookupService` 的 `_cache`/`_cachePath`/`_cacheLock` 改实例字段，`LoadCache` 改实例方法；
    `MainViewModel` 改 `OnlineLookup.LoadCache(...)`；`NetworkHardeningTests` 移除 `DisableParallelization` 集合；
    新增 `Lookup_CacheIsPerInstance_NotProcessWide`。
  - S5：`NodeInstallScriptTests` 与 `TestEnvironment` 支持 `MEMTEST_BASH` 显式路径；找不到 bash 时 `[EnvironmentFact("bash")]`
    显式 Skip（报告原因）；CI/release 的 Test 步骤设置该变量。
  - S7：`mutation-check.ps1` 优化为 baseline 一次构建 + 增量 `dotnet build` + `dotnet test --no-build`，control 结果按 filter 缓存，
    支持 `-ShardIndex/-ShardCount` 分片（隔离 git worktree 并行）并输出总耗时；
    `publish-release.ps1` 在打 tag 前运行全量注毒门禁（锚点 + control + mutated）。
  - S2/S3（码头侧跨仓 manifest 预检、rollout 真实 default 租约完成判据）属于 `D:\tool-yunwei` 码头仓库，
    本轮未改跨仓代码，记录为跨仓待办。
- [x] **版本/文档/测试/注毒**：csproj 0.105.0、CHANGELOG `[Unreleased] ### 0.105.0`、README/README-zh、
  RELEASE-READINESS 标题与候选段、release-facts 候选；新增 4 条注毒全部 killed；本地提交（不 push、不发布）。

## 验证

- 全量（`dotnet test -c Release -v q -warnaserror`）：**2528 passed / 3 skipped（显式环境跳过）/ 0 failed**（43s）。
- Python 工具测试：`python -m unittest discover -s tools/tests -p "test_*.py"` → **Ran 39 tests OK**。
- App/Node Release `-warnaserror`：**0 警告 0 错误**。
- 版本身份：`check-version-identity.ps1 -Candidate 0.105.0` 通过（csproj 0.105.0，最新 tag v0.101.0）。
- 发布一致性：`check-release-consistency.ps1` 通过（修复前红 7 项，修复后绿）。
- 新增注毒（逐条 `mutation-check.ps1 -Name` 全部 killed）：`lease-run-redirect` /
  `release-approval-commit-fail-closed` / `release-consistency-released-changelog` / `release-rhythm-limit`。
- 全量注毒（183 条）：4 个隔离 git worktree 分片并行（shard 46/46/46/45）实测 **11.3 分钟**；
  **183/183 killed**（0 SURVIVED / 0 TOOL ERROR / 0 COMPILE ERROR），各分片 exit 0；
  单进程顺序约 40–45 分钟（按分片实测 ~14s/条估算，未单独实测），发布预检 provider timeout 3600s 覆盖。
