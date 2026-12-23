# v0.83.0 实施计划：issue #9 收口（审计与引擎自由文本 i18n）

> 状态：✅ 已完成并发布 v0.83.0（2026-12-23；tag `v0.83.0` → `e8e7bad`，证据 `EV-20261222-011`（1906 tests），
> 审批 `AR-20261223-0001-b464` → job `J-20261223-000188-f339` succeeded）。附带修复两处时间依赖测试与并行串台（见 HANDOFF / RELEASE-READINESS §20）。
> 依据：`docs/I18N.md`、`docs/COMMUNITY-TASKS.md`、issue #9。

## Context

v0.78 的审计 i18n 第一切片只迁移了 6 个模板键。探查确认生产中 18 处 `new AuditEntry` 里约 15 处
仍无 `Code`，且 `Args` 会塞入中文内层文本（安全网关 detail、恢复消息、挂起原因、触发描述）；
`RedactedReport.OutcomeOfAudit` 仍靠中文前缀判定。#9 是唯一仍开放的 issue，本版收口后关闭。

## 交付

1. `AuditText` 支持 `#Key` 二级解析（`Args` 元素以 `#` 开头时再查一次模板）。
2. `ResumeClassification` 增稳定 `Code`；安全网关拒绝复用既有 `DisposalReject` 枚举
   （`AuditText.GuardKey` → `Guard_*`）。
3. `CleanupEngine`（批量压缩、拒绝、身份跳过、定时挂起、恢复、孤儿、MakeRoom）、
   `ResidentEngine.Pressure`（L0 清理、CommitRelief、FloorTrim）、`ResidentEngine.AutoActions`
   （恢复阻塞、自动恢复结果）全部挂 `Code` + `Args`；变量/异常保留 `Result` 回退。
4. `RedactedReport` 的审计结果改为 Code 优先，旧记录回退中文文本。
5. 中英新增 `Audit_*`、`Guard_*`、`Resume_*` 模板（先中文后英文、键集合一致）。
6. 守卫：每个生产 Audit 写入点必须有 `Code`（或 `i18n-exempt` 注释），并校验
   `Guard_*` 覆盖全部枚举值、`Resume_*` 覆盖全部恢复分类。
7. 文档：`I18N.md` 更新剩余项、`COMMUNITY-TASKS` #9 收口说明、`CHANGELOG` 0.83.0、
   `ROADMAP` v0.83 行。

## 验证

1. 全量 `dotnet test`（现有安全/清理/挂起测试不回归）。
2. `AuditTextTests`：二级键、全部 Audit 写入点有 Code、Guard/Resume 键齐全。
3. `RedactedReportTests`：Code 优先于中文文本。
4. `tools/ps51-smoke.ps1`；`python -m unittest discover -s tools/tests -p "test_*.py"`；
   `check-version-identity -Candidate v0.83.0`。
5. 发布链照旧；发布后本机替换、compute-160 随 Release 资产更新、`wharf version complete`，
   并关闭 issue #9（发布后在 GitHub 上关闭，需维护者操作）。

## 不做

- 不改处置判定逻辑（安全网关只复用既有枚举）。
- 不做通知正文、`HabitHintText` 等非审计自由文本（`I18N.md` 记录，留后续）。
- 不改审计 JSON 导出字段；不新增页面或 Node 功能。
