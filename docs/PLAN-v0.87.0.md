# v0.87.0 实施计划：止血（通用运行时整族 L4 收口 / 发布与 CI 影子守卫 / 文档事实）

> 状态：✅ 已完成并发布 v0.87.0（2026-12-23；tag `v0.87.0` → `9029bce`，证据 `EV-20261223-006`（1948 tests），审批 `AR-20261223-0007-160e` → job `J-20261223-000194-b419` succeeded）。
> 依据：`2026-12-23 综合复盘`（R23-01 / R23-02 / R23-07）与用户批准的 3 版拆分（v0.87 止血 → v0.88 收尾 → v0.89 价值验证）。
> 本版不新增页面/观测维度；只收口两个新 P0 与事实债。

## 范围

1. **T01 通用运行时整族 L4 收口（R23-01，P0）**
   - `AppIdentityCatalog.IsGenericRuntimeFamily`：`git` / `python` / `nodejs` 视为通用运行时族键；
   - `KillPlan.Build`：`family:*` 候选对应通用运行时族时，即使 `ManualOverride=true` 也一律
     `Skipped`（`DisposalReject.Category`，提示按 PID 单独处理）；硬不变式（Self/Protected/Lease…）
     仍先于该规则返回；普通应用族（chrome / weixin / 7zip 等）与进程页单 PID 候选不受影响；
   - 注毒 `generic-runtime-l4`（`IsGenericRuntimeCandidate` 短路时 `KillPlanTests` 必红）。
2. **T02 影子守卫修复（R23-02，P0）**
   - `release.yml` 签名步骤校验 `PFX_PASSWORD` 与每条 `signtool` 的 `$LASTEXITCODE`；
   - `ci.yml`：不再用 `paths-ignore` 忽略 `**.md` / `docs/**` / `manifests/**`（DocsGuard 读这些文件）；
     `mutation-check -Changed` 加 `-RequireMatch`；
   - `verify-release.ps1`：下载 `SHA256SUMS.txt` 并与 Release 资产的 `digest` 逐个比对（跳过清单自身）；
   - 新增 `ReleaseGateTests` 四条结构守卫。
3. **T03 文档事实修正 + DocsGuard 扩展（R23-07，P0）**
   - ROADMAP 补 v0.84–v0.87 版本行（中英）；I18N 4.1%；ARCHITECTURE 三项目 / 五资产；README 三项目；
     `MEMORY-FOOTPRINT` 43,380 ms 口径；`PLAN-v0.86` 非 Linux 退出码口径；`LINUX-NODE.en.md` 同步中文；
     CHANGELOG / RELEASE-READINESS / HANDOFF 的 v0.85 测试数 +6；README-zh 常驻内存口径；COMMUNITY #9 已关闭；
   - `DocsGuardTests`：ROADMAP 最近 3 个 manifest 版本行、I18N 百分比按 XAML 计算、ARCHITECTURE 三项目、
     `ReadmeBilingual` 不再静默 return。

## 不做

- 不新增页面/功能面；不改处置判定规则（只收紧整族 L4 边界）；不动 Linux 节点功能；不改已发布 tag/Release。

## 验收

- 全量 `dotnet test` 绿；App/Node/测试 `-warnaserror` 0 警告；`ps51-smoke.ps1`、Python tools 单测通过；
- `verify-release.ps1 -Version v0.86.0` 仍通过（含 SHA256SUMS 校验）；改错文档时 DocsGuard 变红（记录输出）；
- 新测试先证明旧代码红（记录 `KillPlanTests` 旧行为）；注毒 `generic-runtime-l4` 在提交后运行记录 killed；
- 走码头审批链发布 v0.87.0，完成回执 / 本机替换 / `wharf version complete`。
