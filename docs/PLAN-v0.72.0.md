# v0.72.0 实施计划：复盘加固 + 项目身份统一 + 项目感知租约 + 观测补强

> 状态：✅ 已发布 v0.72.0（2026-12-21；commit `a0d732b`，证据 `EV-20261221-001`，1701 tests；
> 审批 `AR-20261221-0001-b146` → job `J-20261221-000173-0c0a` succeeded）。依据：`docs/retro-2026-12-21.md` 与用户批准的计划。
> 范围：仅 MemPilot 侧；码头侧 W1（`wharf res` 读 `projects --json`）/ W2（任务 lease 包装）/
> W3（`wharf release --version` 规范化）另交码头仓库。

## 前置加固（复盘 B1–B5）

- `tools/publish-release.ps1`：版本入口接受 `X.Y.Z` 或 `vX.Y.Z` → 统一 `vX.Y.Z`；审批版本去前导 `v`
  后等值比较；`Push-WithRetry`（3 次，5 s / 15 s 退避）用于 main 与 tag 推送。
- `tools/check-version-identity.ps1`：已发布态（csproj == latest tag）残留 `## [Unreleased]` → 报错。
- `ReleaseGateTests`：归一化 / 推送重试的结构守卫。
- `DocsGuardTests`：RELEASE-READINESS 中英标题版本 == csproj；ARCHITECTURE 数据布局守卫扩到
  `external-projects.json` / `projects.json` / `startup-actions.json`；`docs/ARCHITECTURE.md` 补齐。
- `CONTRIBUTING.md`：发布清单（v 前缀、失败消耗审批、重发流程、发版后 `wharf version complete`、
  失败留痕、无 `[Unreleased]`、新 GUI 页面目视检查）；Evidence-first 与只读 CLI 守卫规则。

## 项目身份统一 + 项目感知租约（复盘 B7）

- `ExternalProjectStore`（Core）：mtime 缓存、`FindById`（忽略大小写）、`CanonicalizeProject`、
  `IsStale`；「项目」页改用它（与租约 API 共用同一身份源）。
- `LeaseApiService`：可选 `canonicalizeProject` 注入；`POST /api/lease` 与 `POST /api/plan` 规范化
  `project`（命中清单 `id` → 规范 `Id`；未知保留自由字符串）；`/api/status` `capabilities` 增
  `"lease.project-canonical"`。
- `mempilot lease run`：`--project <id>` 可省略 `--gb`（用 `memoryBudgetMb / 1024`，下限 0.5 GB）；
  显式 `--gb` 优先；未知/无预算 exit 2；只读加载清单；本地规范化 `project`。
- 可视化：项目卡片显示活跃租约（`租约 达成/目标 GB · 到期 HH:mm`，多租约折叠为最近到期+条数）。
- 文档：`docs/LEASE-API.md`「项目身份与项目预算（v0.72.0）」；`docs/PROJECT-SOURCE.md` 租约绑定；
  新增 `docs/PROJECT-SOURCE.en.md`；MCP `mem_lease` 的 `project` 描述。

## 观测补强（复盘 B6/B8/B9）

- 清单过期：`ExternalProjectSource.StaleAfterHours = 24`；`source.stale`（bool|null）写入
  `projects --json`；项目页来源状态显示过期提示。
- 项目页实机目视确认（发布替换本机后截图/目视）。
- README / README-zh 补项目观测与项目预算条目；`docs/ARCHITECTURE.md` 数据布局更新。

## 验证

- `dotnet test` 1701/1701（+18）：`ExternalProjectStoreTests`、`LeaseProjectIdentityTests`、
  `LeaseRunOptionTests` 预算推导、`ProjectsCliTests` stale、`ReleaseGateTests`、`DocsGuardTests`。
- `dotnet build src/MemPilot.App -c Release -warnaserror` 0 警告；`tools/ps51-smoke.ps1` 通过；
  `python -m unittest discover -s tools/tests` 14 通过；`check-version-identity.ps1 -Candidate v0.72.0` 通过。
- 端到端：`MemPilot.exe projects --json --sample-ms 0`（source.stale=false）；`lease run --project zhishiku --dry-run`
  打印「using memoryBudgetMb 256 MB -> 0.5 GB」；合成审批 dry-run 验证 `0.72.0 → v0.72.0` 归一化。

## 明确不做

不合并 `ProjectCatalog` 与外部账本的数据结构（统一在身份层）；不按项目名保护、不自动处置；
不改 wharf 仓库；不做项目历史/趋势/告警；不改 `--metrics` v1 与 `/api/*` 既有字段语义。
