# 社区协作任务（2026-12-22 复核）

> English version: [COMMUNITY-TASKS.en.md](COMMUNITY-TASKS.en.md)
>
> 状态：2026-12-22 复核；**2026-12-30（v0.106.0）任务 A/B/C 已全部完成**（sample-04/05 已补、
> PreflightSampleTests 登记与敏感标记扫描、Task B 文档口径守卫测试）。公开回复与提交需维护者授权；下表是当日只读快照，Issue/PR 状态可能再变。

## 现有 Issue / PR 复核（2026-12-22 只读查看）

| 编号 | 状态 | 结论 |
|---|---|---|
| Issue #9 | 已关闭（v0.83.0 发布后） | 引擎日志自由文本本地化。v0.78 交付审计双语第一切片；v0.83.0 已把全部生产 Audit 写入点挂上 `Code/Args` 并加 `#Key` 二级模板（v0.83.0 已发布，issue 已关闭）。**剩余**：Args 内层的 trigger/reason 等引擎原文仍待结构化。 |
| Issue #10 | 已关闭（2026-12-22） | `SelfCostRecorder` / `DailyJsonl` 测试；v0.78 补齐后关闭。 |
| Issue #11 | 已关闭（2026-12-22） | 三个隐藏页去留；v0.78 决定保留能力 + 设置「显示高级页面」开关后关闭。 |
| PR #12 | 已关闭、未合并 | 作者为 #10 提交 8 个测试（当时 471 passed），未合并关闭；其场景现已有仓库内测试覆盖。 |
| Dependabot PR #1/#2/#3 | 已合并 | GitHub Actions 依赖升级。 |
| Dependabot PR #7/#13/#14/#15/#16 | 已关闭 | NuGet 测试栈 / EventLog 升级，由维护提交 `86fe95a` 一并处理。 |

## 任务 A：补一个双卡/单卡边界样例（已完成 v0.106.0：`sample-04` 已创建并登记）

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

## 任务 B：修一次双语结果误读（已完成 v0.106.0：守卫测试 `PreflightTests.Docs_PreflightSemantics_UnknownIsNotZero_AndExitZeroIsNotSuccess` 已补）

- **受益用户**：只读中英文文档的首次使用者。
- **示例**：样例 1 的 `assessment: insufficient` 与 `targetGpu: unknown` 很容易被读成"任务一定失败 / 没有显卡"。
  README 的 preflight 段已写明 "target VRAM is **unknown** — that is neither zero nor 'no GPU'" 与
  "Exit code `0` means the check **ran**, not that your job will succeed"；中文说明写的是
  "目标显存**未知**（既不是 0，也不是'没有显卡'）"与"退出码 `0` 只表示检查完成，**不代表任务会成功**"。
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

## 任务 C：为一次失败补匿名材料（已完成 v0.106.0：`sample-05` 已创建并登记扫描守卫）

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
