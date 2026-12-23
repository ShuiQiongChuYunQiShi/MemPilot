# v0.82.0 实施计划：综合复盘整改（文档债 / 守卫 / 技术债）

> 状态：✅ 已完成并发布 v0.82.0（2026-12-22；tag `v0.82.0` → `3ef0809`，证据 `EV-20261222-009`（1901 tests），
> 审批 `AR-20261222-0007-5673` → job `J-20261222-000186-ef15` succeeded）。
> 依据：`docs/retro-2026-12-22-v079-081.md`（v0.79–v0.81 复盘）。
> 用户决定（2026-12-22）：同意整改方向并立项；本版**不新增功能**。

## Context

v0.81.0 已发布归档。复盘确认三类欠账：文档漂移（回执缺节、非目标与事实相反、版本/体积/键数过期、
社区任务表过期）、经验没固化（发布收尾靠人工、版本断言硬编码、Dashboard/413/图表守卫缺失、CI 不查版本）、
技术债（分组解析三套、节点页行对象整体替换、CLI 选项解析六份、无编辑器配置）。本版只整改与固化。

## 整改项

1. **文档债**
   - `RELEASE-READINESS{,.en}.md`：补 v0.79 回执（zh/en）与 EN v0.69 回执，回执节统一为 §6–§18 连续编号。
   - `LINUX-NODE{,.en}.md`：非目标改 v0.81 口径，删除「不持久化安装/不开 linger」的相反描述。
   - `README.md`/`docs/README-zh.md`/`CONTRIBUTING.md`：Linux 行与体积更新，去掉 v0.79 硬编码。
   - `ROADMAP-v0.33-plus{,.en}.md`：事实基线（体积、1022 键、资源来源）与开放问题复核更新。
   - `COMMUNITY-TASKS{,.en}.md`：按 2026-12-22 实际 Issue/PR 状态复核，未创建样例标注「待补」。
   - `CHANGELOG.md`：补 0.80/0.81 测试总数，新增 0.82.0。
   - 新增 `docs/retro-2026-12-22-v079-081.md`。
2. **守卫固化**
   - `DocsGuardTests`：回执每个已发布版本齐全且中英编号一致连续；ROADMAP 事实基线无陈旧字面；
     近期 PLAN 有状态行；README Linux 行当前。
   - Node 版本断言读 csproj（不再硬编码）。
   - `DashboardResource.Load()` 内容、64 KB 上限（413，原始 TCP）、`NodeTrendPoints` 图表守卫。
   - CI：`fetch-depth: 0` + `check-version-identity.ps1` 步骤。
3. **技术债**
   - `/api/node/status` 的 scope 直接带 `group`/`priority`，删除 Node/WPF/Dashboard 三套解析。
   - 节点页 `NodeScopeRow` 按 unit 复用并 `Update`（防按钮 Click 丢失）。
   - `CliCommon` 统一 `--json/--pretty/--help` 解析。
   - `.gitattributes` / `.editorconfig`。

## 验证

1. `dotnet build src/MemPilot.Node -c Release -warnaserror`；全量 `dotnet test`；
   `tools/ps51-smoke.ps1`；`python -m unittest discover -s tools/tests -p "test_*.py"`；
   `tools/check-version-identity.ps1 -Candidate v0.82.0` 与无参模式。
2. 新守卫在正常树上通过（并确认其断言指向真实内容而非恒真）。
3. 发布链照旧；compute-160 用 Release 的 `linux-x64` 资产覆盖安装并验证 scope 的 `group`/`priority`。

## 不做

- 不新增功能（#9 余项、多节点、HTTPS 等在 v0.83+ 再立项）。
- 不改 Node API 既有字段语义（只增可选 `group`/`priority`）。
- 不动 Windows 既有页面行为。
- 不引入 `Directory.Build.props`/`global.json`。
