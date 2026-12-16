# 社区协作任务（2026-12 草案）

> English version: [COMMUNITY-TASKS.en.md](COMMUNITY-TASKS.en.md)
>
> 状态：**草稿，尚未在 GitHub 发布或修改任何 Issue/PR 状态**；公开回复与提交需维护者授权。

## 现有 Issue / PR 复核（2026-12-15 只读查看）

| 编号 | 状态 | 结论 |
|---|---|---|
| Issue #9 | 开放，`good first issue` | 引擎日志自由文本本地化。已有 `DecisionEntry.Code/Args` + `DecisionText` 渲染框架与新决策码模板守卫；**剩余**：`AuditEntry.Result` 仍是中文自由文本、部分旧决策原因未迁移。仍适合分步贡献。 |
| Issue #10 | 开放，`good first issue` | `SelfCostRecorder` / `DailyJsonl` 测试。`SelfCostRecorderTests` / `SelfCostTruthfulnessTests` 现已存在并覆盖分钟聚合、刷新、自刷新等；**DailyJsonl 仍缺专门用例**（PathFor 命名、Prune 保留期、ReadRecent 坏行跳过）。 |
| Issue #11 | 开放 | 三个隐藏页（审计/反馈/模式）去留。XAML 仍保留 `audit`/`feedback`/`mode` 页签，`UiStructureTests` 断言当前隐藏状态；需维护者先拍板"删除或文档化保留"，不宜由外部贡献者单方面决定。 |
| PR #12 | 已关闭、未合并 | 作者为 #10 提交 8 个测试（当时 471 passed），未合并关闭；其 `SelfCostRecorder` 场景现已有仓库内测试覆盖，但 `DailyJsonl` 场景仍未单独覆盖（即 #10 未完成部分）。 |
| Dependabot PR #1/#2/#3/#7/#13/#14/#15/#16 | 开放 | 依赖升级（GitHub Actions / xUnit / coverlet / EventLog / Test.Sdk），待维护者按 CI 结果处理；不是新手任务。 |

## 任务 A：补一个双卡/单卡边界样例

- **受益用户**：使用双显卡或显存用量不可读机器的 Windows 本地 AI 用户。
- **示例**：`docs/samples/sample-02-device-unknown` 已覆盖"两张卡都可用 → 目标单卡不可定位 → unknown"；
  还缺"单卡但用量计数器不可读（`target_gpu_usage_unavailable`）"与"单卡容量不可读"的公开样例。
- **涉及文件**：新增 `docs/samples/sample-04-single-gpu-usage-unavailable/input.json` 与 `expected.json`；
  `tests/MemPilot.Tests/PreflightSampleTests.cs` 的 `[InlineData]` 列表；`docs/samples/README.md` 与 `README.en.md`。
- **运行办法**：
  `dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release --filter "FullyQualifiedName~PreflightSampleTests"`
- **预期失败**：只加目录未登记 `InlineData` 时新样例不被测试；登记后若 `expected.json` 缺少/写错，
  样例测试在对应维度断言上失败（`Assert.Equal` 指出 observed/required/shortfall/state 差异）。
- **验收结果**：新增样例与 `Preflight.Evaluate` 一致；`PreflightSampleTests` 全绿；两份样例 README 列出：输入、参照答案、不能下的结论、复现方法。
- **预计审阅**：2026-12-29 前。

## 任务 B：修一次双语结果误读

- **受益用户**：只读中英文文档的首次使用者。
- **示例**：样例 1 的 `assessment: insufficient` 与 `targetGpu: unknown` 很容易被读成"任务一定失败 / 没有显卡"。
  中英文 README 第一屏已写明"unknown 不是 0、不是没有显卡""退出 0 只表示检查完成"；
  需要有人把这条口径补成可失败的守卫，避免后续改文案时再次丢掉。
- **涉及文件**：`tests/MemPilot.Tests/PreflightTests.cs`（新增文档/文案守卫），必要时同步
  `README.md`、`docs/README-zh.md`、`docs/LEASE-API.md`。
- **运行办法**：
  `dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release --filter "FullyQualifiedName~PreflightTests|FullyQualifiedName~DocsGuardTests"`
- **预期失败**：先写断言（例如要求 README/README-zh 的 preflight 段同时包含
  "unknown 不是 0/没有显卡"与"退出 0 不等于通过"的等价表述，并断言 `FormatText` 含
  "本次未修改"）；在补齐文案前测试应为红，补齐后转绿。
- **验收结果**：守卫测试存在且能解释原始误读；中英文同义；`DocsGuardTests` 全绿（不得写死测试数量）。
- **预计审阅**：2026-12-29 前。

## 任务 C：为一次失败补匿名材料

- **受益用户**：愿意在 Issue 里反馈"内存看起来够但任务失败"的用户与维护者。
- **示例**：`docs/samples/sample-03-meets-but-job-failed` 展示了"声明条件满足但插件报错"的合成样例；
  缺一份**匿名化的失败记录样例**，示范如何只提供必要字段而不泄露进程名、路径、用户名、命令行、令牌或客户素材。
- **涉及文件**：新增 `docs/samples/sample-05-anonymized-failure/`（`input.json`/`expected.json` 或 `failure-report.md`）；
  `.github/ISSUE_TEMPLATE/bug_report.yml` 的红线提醒；可在 `tests/MemPilot.Tests/` 加一条扫描守卫，
  断言这些样例不含 `C:\Users\`、`token`、`Bearer `、`api_key` 等标记值。
- **运行办法**：
  `dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release --filter "FullyQualifiedName~PreflightSampleTests|FullyQualifiedName~DocsGuardTests"`
- **预期失败**：样例或模板里出现合成敏感标记时守卫失败；缺样例/未登记时样例测试失败。
- **验收结果**：样例只含合成数据且通过敏感标记检查；模板明确"不要上传原始日志、客户材料或令牌"；不改变任何判定逻辑。
- **预计审阅**：2026-12-29 前。
