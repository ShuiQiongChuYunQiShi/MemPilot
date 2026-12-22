# v0.78.0 实施计划：本体收口（v0.77 遗留修复 + 隐藏页开关 + issue #9/#10 清理 + 依赖升级 + 清单自动刷新）

> 状态：✅ 已完成并发布 v0.78.0（2026-12-22；tag `v0.78.0` → `0e62583`，证据 `EV-20261222-001`，审批 `AR-20261222-0002-9363` → job `J-20261222-000181-3099` succeeded）。v0.77.0 已发布 `bd758f4` / 回执 `170efd2`。
> 依据：`docs/retro-2026-12-22.md` 遗留项与 2026-12-22 用户讨论（先做本体收口，再进 Linux 大版本；外部事项暂缓；
> ETW 流量 spike 留待后续并行只读探索、本版不改产品）。
> 边界：不引入新的产品大功能；不改 `projects --json` / `/api/*` / `--metrics` / 历史文件格式；无新处置动作。

## A. v0.77 遗留修复与体验补齐

1. **24h 摘要跨日时间显示**（`src/MemPilot.Core/Services/NetworkHistory.cs` + `src/MemPilot.App/ViewModels/MainViewModel.NetworkPage.cs`）
   - 新增纯函数 `NetworkHistory.FormatRangeLabels(DateTime? first, DateTime? last)`：同日 `HH:mm`；跨日（日期不同）
     `MM-dd HH:mm`；null 回退 `--`（InvariantCulture）。
   - `ApplyNetworkTrend` 的 `Network_TrendSummary` 参数 `{1}/{2}` 改用 helper（修复真实数据 `01:19–01:19`）。
   - `NetworkHistoryTests` 增加同日 / 跨午夜 / 跨年 / null 用例。
2. **重传率口径说明**：`Network_TrendNote`（en/zh）补「重传率为 delta 口径 `Retrans/SegSent`，重传突发时可超过 100%」。
3. **发布后补完的验证**（不要漏）：安装版 + `MEMPILOT_DATA_DIR` 临时数据目录重放「一键结束」L4 双确认（dummy 项目）；
   真机目视网络页「异常记录」卡片的结构化事件 + 现场文件完整显示。

## B. Issue #11：隐藏页默认隐藏 + 设置开关（HiddenPages）

- `AppConfig`（`src/MemPilot.Core/Models/Models.cs`）加 `public bool ShowHiddenPages { get; set; } = false;`。
- `src/MemPilot.App/MainWindow.xaml`：去掉 `Tag="audit"/"feedback"/"mode"` 三个 TabItem 硬编码的 `Visibility="Collapsed"`
  （保留 Header 紧跟 Tag 的顺序，避免破坏 `UiStructureTests` 正则）；新增 `ApplyHiddenPages(bool show)`（`MainWindow.Tabs.cs`
  或 `MainWindow.xaml.cs`）：按 Tag 找到三个 TabItem 设 Visible/Collapsed；关闭时若当前选中是隐藏页则 `SwitchToTab("home")`；
  启动（Loaded/构造）调用一次，设置切换时立即调用。
- 设置页（`MainWindow.xaml` + `MainWindow.SettingsPage.cs`）：复选框 `SetShowHiddenPages`（模式同 `SetStartMinimized` 等），
  文案键 `Settings_ShowHiddenPages` en/zh（如「显示高级页面（操作审计 / 反馈记录 / 模式档案）」）；`InitSettingsTab` 读、
  `Checked/Unchecked` 即时写配置并 `ApplyHiddenPages`。
- 守卫：`tests/MemPilot.Tests/UiStructureTests.cs` 更新：三个 Tag 仍在且**不再有硬编码 `Visibility="Collapsed"`**、
  `ShowHiddenPages`/`ApplyHiddenPages` 存在；保留 `FeedbackPage_IsRecordsTableOnly_NoManualForm`；`ConfigSemanticsTests`
  对新配置属性的「必须在 Models.cs 外被引用」由设置页处理器满足；`LocalizationGuardTests` 双语键一致。
- 不删除隐藏页：模式档案编辑（`ModeList`/`KeepPatternsEditor`/`CleanPatternsEditor`）与反馈撤销（`FeedbackGrid`/
  `DeleteFeedback_Click`）能力保留。

## C. Issue #10：`DailyJsonl` 与 `SelfCostRecorder` 测试

- 新增 `tests/MemPilot.Tests/DailyJsonlTests.cs`：`PathFor`（`prefix-yyyyMMdd.jsonl`）、`Append`（自动建目录、多行追加、
  泛型序列化）、`ReadRecent`（跨 `days+1` 天、跳过空行/坏 JSON/null、缺目录返回空）、`Prune`（只删严格早于 cutoff、
  保留今天/cutoff、忽略其他前缀与非法文件名、返回删除数、缺目录返回 0）。用 `TestTmp.Dir` + GUID 子目录 + `IDisposable`，
  日期基于 `DateTime.Now.Date`。
- 扩展 `tests/MemPilot.Tests/SelfCostRecorderTests.cs`：`FlushForTests` 实际写入 `history/self-yyyyMMdd.jsonl` 且新
  recorder 预加载 `Latest()`/`Recent()`（新→旧）；`P50/P95/Max` 与零样本默认；失败增量只累计正数并在 flush 后清零；
  `Heartbeat` 同一分钟不重复写样本；构造时按 `UsageRetentionDays` 清理旧 `self-*.jsonl`。
- 完成后关闭 issue #10。

## D. Issue #9：引擎日志 i18n 第一切片（审计日志 Code/Args 模板化）

- `Models.cs`：`AuditEntry` 增 `string? Code` + `string[]? Args`（向后兼容，旧记录无 code 回退原文 `Result`）。
- Core 新增 `AuditText`（镜像 `DecisionText`）：`KeyOf(code) => "Audit_" + code.Replace('.', '_').Replace('-', '_')`；
  `Render(AuditEntry, resolver = UiStrings.Resolver)` 有 code 且模板存在 → 当前语言格式化 Args，否则返回 `Result`。
- App/导出：新增 `AuditResultConverter`（镜像 `DecisionReasonConverter`）用于「决策日志」页审计展开区与隐藏审计页 Result 列；
  `src/MemPilot.App/Cli/AuditExport.cs` CSV/JSON 输出改用 `AuditText.Render`。
- 迁移高价值写入点：
  - `AuditLogger.LogDailyBaseline` → code `session.baseline`；
  - `MainViewModel` 模式切换审计 → code `mode.switch`（带 args）；
  - `CleanupEngine` 的 L1/L2/L3/L4 动作结果 → code `cleanup.l1_trim` / `cleanup.l2_suspend` / `cleanup.l3_close` /
    `cleanup.l4_kill`（按现有中文文案抽模板；变量拼接的复杂结果保留原 `Result` 回退并记录）。
- 模板：`Strings.en.xaml` / `Strings.zh-CN.xaml` 新增 `Audit_*` 键；`AuditBaselineTests` 若断言旧中文基线文本则改为断言
  `Code` 或渲染结果；新增 `AuditTextTests`（命中/回退/格式化/双语 resolver）。
- issue #9 保持开放，发布后评论落地进度与剩余（其余 Audit 写入点 + 嵌套 Guard/清理消息）。

## E. 复盘 B7：外部项目清单自动刷新

- `tools/wharf-projects-export.py`：输出改**原子写**（同目录临时文件 + `os.replace`）；补 Python 测试。
- 新增 `tools/wharf-projects-export-task.ps1`（**纯 ASCII**、PS 5.1/pwsh 兼容）：`-Action install|uninstall|status`、
  `-IntervalHours`（默认 4）、`-OutputPath`（默认 `%APPDATA%\MemPilot\external-projects.json`）、`-PythonExe`（自动探测）；
  当前用户级计划任务 `MemPilot-WharfProjectsExport` 每隔 N 小时执行 exporter（无窗口、无需管理员）；`status` 打印存在与上次结果。
- 文档：`docs/PROJECT-SOURCE{,.en}.md` 自动刷新节；`CONTRIBUTING.md` 手工/自动两选；`README.md` / `docs/README-zh.md` 各一句。
- 发布后在本机跑 exporter 刷新清单，并 `-Action install` 注册每 4 小时任务（`status` 验证；可 uninstall）。

## F. 依赖升级与维护批次（8 个 Dependabot PR）

- **Actions（先做）**：对 #1 触发 `@dependabot rebase`；按 #2（checkout 4→7）→ #3（setup-dotnet 4→6）→ #1
  （upload-artifact 4→7）顺序 `gh pr merge --squash`；合并后等主分支 CI 绿（ci.yml 实际执行三个新版本；
  release.yml/winget.yml 输入已静态核对，v0.78 发布时首次实际运行）。
- **NuGet 栈（一个维护提交）**：
  - `tests/MemPilot.Tests/MemPilot.Tests.csproj`：`Microsoft.NET.Test.Sdk` 17.8.0→18.13.0、`xunit` 2.5.3→2.9.3、
    `xunit.runner.visualstudio` 2.5.3→4.0.2、`coverlet.collector` 6.0.0→10.1.1；
  - `src/MemPilot.Core/MemPilot.Core.csproj`：`System.Diagnostics.EventLog` 9.0.0→11.0.1；
  - `dotnet restore`（`--force-evaluate`）重生成三个项目 `packages.lock.json`；
  - 全量测试 + App `-warnaserror` + 一次 `--collect:"XPlat Code Coverage"` 确认 collector 产出与 Core ≥60% 门禁；
  - 通过后 `gh pr close 7 13 14 15 16 --comment "Handled together in v0.78 dependency maintenance commit <sha>"`。
- 应急：某升级导致失败则回退该项单独跟进；**main CI 全绿前不开始 v0.78 发布**。

## G. 文档、版本与发布

- `CHANGELOG.md` 0.78.0、`README.md` / `docs/README-zh.md`、`docs/ROADMAP-v0.33-plus{,.en}.md`
  （v0.78 行 + v0.79 Linux L1 / v0.80 L2 候选；baseline 发布后更新 0.78.0）、`CONTRIBUTING.md`、
  `docs/PROJECT-SOURCE{,.en}.md`、`docs/RELEASE-READINESS{,.en}.md` 标题、`MemPilot.App.csproj` 0.78.0。
- 发布顺序：`wharf version start memorytool --version v0.78.0` → `wharf test memorytool` →
  `wharf release memorytool --version v0.78.0` → 看板「通过并执行」→ 核实 CI/release workflow/资产 →
  `gen-winget-manifest` + scoop manifest → 回执 + 依赖 PR 处理说明 → 本机替换 0.78.0 → 安装版验证 →
  `wharf version complete`（`isDraft` 竞态已在 v0.77 后修掉，本次应正常归档）。
- 发布后：关闭 #10、#11；在 #9 评论进度；引用 `docs/PLAN-v0.78.0.md` 状态更新；HANDOFF / 记忆同步。

## 不做

- Linux 大版本（v0.79 起另立项）；ETW 流量产品功能（仅后续并行 spike）；SignPath / winget PR / A05-C3 / A07–A10（暂缓）；
  issue #9 其余 Audit 写入点与嵌套消息；不改 `DecisionLogFilter` 等既有中文 Decision 逻辑。

## 验证

1. `dotnet build src/MemPilot.App/MemPilot.App.csproj -c Release -warnaserror`（0 警告）；`dotnet test` 全量（目标 ~1815+）；
   `tools/ps51-smoke.ps1`；`python -m unittest discover -s tools/tests -p "test_*.py"`；`check-version-identity -Candidate v0.78.0`。
2. 依赖升级后跑 `--collect:"XPlat Code Coverage"` 确认 coverlet 10 与 Core ≥60%；3 个 actions 合并后主分支 CI 绿。
3. 运行态冒烟（开发构建 + 临时数据）：设置页「显示高级页面」开关显示/隐藏三个 Tab、隐藏当前页回落主页；网络页 24h 摘要跨日
   显示 `MM-dd HH:mm`；审计日志 Result 列中英渲染（旧记录回退中文）；`diag.log` 无新错误。
4. 发布后：安装版 0.78.0 真机目视网络页「异常记录」完整列表 + 设置页开关生效；安装版 `MEMPILOT_DATA_DIR` 临时目录 L4
   双确认重放通过；运行 exporter + 注册计划任务后 `projects --json` `source.stale=false`。
