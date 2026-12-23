# v0.85.0 实施计划：工程与事实修复（文档 / i18n / 测试门禁 / 注毒 / 发布恢复）

> 状态：✅ 已完成并发布 v0.85.0（2026-12-23；tag `v0.85.0` → `512c01f`，证据 `EV-20261223-002`（1928 tests），
> 审批 `AR-20261223-0003-3851` → job `J-20261223-000190-ccf9` succeeded）。
> 依据：`2026-12-22 综合复盘`（R-07/R-09/R-10/R-11/R-12）与用户批准的 5 版渐进计划。
> 不新增用户功能；全部是让文档与代码对齐、让门禁更可信。

## 范围

1. **R-07 文档事实 + 计算式 DocsGuard**
   - 修：ROADMAP/I18N 的资源键数（1022/833 → 实际 1070）、MEMORY-FOOTPRINT 的常驻内存、
     ARCHITECTURE 的可见页数、README-zh 的旧体积、README 英文版本摘要、PLAN-v0.82 状态、
     ROADMAP 陈旧 winget 备注、过期截图。
   - DocsGuard 改为**从源码/产物推导**再比对：键数从 `Strings.en.xaml` 计数、Tab 数从
     `MainWindow.xaml`、体积从最新 Release 资产（或只校验量级）、近期 PLAN 状态不得是 🚧（已发布版本）、
     README 中英版本摘要对称。
2. **R-09 i18n 残留**：`DecisionEntry` 两处无 Code；审计 `Args` 内层的 reason/message/trigger/detail
   结构化；`RedactedReport` 补 `ProjectKill`/`OccupancyKill`/`ProjectBudget` 与 `resume.retry/gave_up`；
   守卫改为「Args 不允许 CJK 字面量（除 #Key）」+ 模板占位符数与参数数匹配（至少对新模板显式断言）。
3. **R-10 测试与 CI 门禁**：修 5 条 xUnit analyzer 警告并为测试项目加 `-warnaserror`；
   `NetworkMonitor` 时钟可注入（去掉 29–45 秒真实等待）；CI 对所有 csproj `--locked-mode`；
   CI 增加 `pull_request`；文档化 `cancelled`；`release.yml` 签名配置缺失时硬失败。
4. **R-11 注毒加固**：`mutation-check.ps1` 锚点行尾归一化；为 v0.83/v0.84 新守卫加注毒条目；
   `-Changed` 无匹配时 warning，候选发布用 `-RequireMatch`。
5. **R-12 发布失败恢复文档**：CONTRIBUTING 增加失败恢复清单；回执模板加失败/重试字段；
   评估 release.yml 重复测试（保留 CI gate 双保险，记录结论）。

## 不做

- 不新增页面/观测维度；不再扩 Linux 功能（冻结线）；不做暗色模式、换 UI 框架、内核驱动。
- 不为了通过守卫而放宽守卫；不为凑数改测试。

## 验收

- 全量 `dotnet test` 绿；App/Node `-warnaserror` 0 警告；测试项目 `-warnaserror` 绿。
- 故意改错文档数值时，新的计算式 DocsGuard 会红（记录输出）。
- 注毒新条目 `mutation-check -Name <name>` 输出 killed。
- 走码头审批链发布 v0.85.0，完成回执/本机替换/`wharf version complete`。
