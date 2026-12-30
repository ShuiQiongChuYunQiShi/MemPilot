# 守卫指南（GUARD-GUIDE）

> v0.64.0。来源：2026-12-11 复盘。本仓库的守卫大多是“对源码/配置文本做断言”的测试，
> 它们最容易的失败方式不是报错，而是**永远绿**。本文记录已实际踩过的反模式与验证方法。

## 为什么需要它

`HEAD~20..HEAD` 的 20 个提交里，至少有 4 次提交自己写明“守卫一开始是假绿/假红”：

- `bf30cb6`：`Assert.False(UpdateLogicPlaceholder())`，被断言函数恒返回 false；
  以及测试只直调 `DisposalGuard.Check(manual: true)`，真实路径传的是 false。
- `704b64b`：资产清单守卫用 N 字符窗口匹配，窗口里恰好有正确片段 → 假绿。
- `07446df`：“发现并修掉一处窗口式断言假绿”。
- `08aad19`：“两条源码守卫先因窗口/未锚定假红”。

结论：**守卫必须被验证“会红”**，否则它只是增加了测试数。

## 四类反模式

### 1. 文件级 `Assert.Contains`

```csharp
// 反例：文件里任何一处出现都算过，包括注释、旧代码、别的调用点
Assert.Contains("manualOverride: true", File.ReadAllText(path));
```

为什么错：多调用点文件上，只要有一处正确就绿；删掉真正要守的那处也不会红。

正例：定位到唯一锚点，或解析出具体调用点逐个断言（参考
`tests/MemPilot.Tests/DistributionTests.cs` 的 `RequiredAssetFragments` 与
`SourceGuard.FindCalls`）。

### 2. 窗口式断言

```csharp
// 反例：取 Create 之后 200 字符，正确片段恰好落在窗口里
var window = text.Substring(text.IndexOf("gh release create"), 200);
Assert.Contains("setup.exe", window);
```

为什么错：窗口大小是猜的；无关内容变长/变短都会让断言时绿时红。

正例：按结构切分（`ReleaseGateTests.StepBlock` 按 yml step 切块），或只取目标行
（`DistributionTests` 的“只取 `gh release create` 那一行”）。

### 3. 直调内部函数，绕过真实路径

```csharp
// 反例：只测了守卫函数，没测调用点传的参数
DisposalGuard.Check(process, manual: true);
```

为什么错：`bf30cb6` 的缺陷正是调用点硬编码 `manualOverride: false`，守卫函数本身是对的。

正例：从真实入口驱动（行为级测试），或对调用点做结构断言
（`SourceGuard.FindCalls` + 逐调用点断言参数）。

### 4. 守卫命中注释里的旧代码

```csharp
// 反例：本文件注释里引用了旧写法 `rec.Reason + ...`，Contains 会命中它
Assert.DoesNotContain("rec.Reason +", source);
```

为什么错：注释是文档，不是行为；`bf30cb6` 的一条守卫就命中了作者自己注释里的旧代码（假红）。

正例：先剥注释再断言（`DistributionTests.StripComments`、`EcoQosAndRejectMappingTests`
里对 `App.xaml` 先剥 `<!-- -->`），或只对非注释行做解析。

## 如何验证一条守卫

1. **打回**：临时把被守护的接线改回旧写法，跑这条测试，必须红；再恢复并核对 sha256。
2. **注毒**：把该场景登记进 `tools/mutation-registry.json`，跑
   `pwsh tools/mutation-check.ps1 -Name <name>`，必须输出 `killed`。
3. **唯一性**：注毒锚点必须在目标文件中恰好出现一次（`MutationRegistryTests` 会检查）。

## 注册表类别

`tools/mutation-registry.json` 的 `category` 与
`tests/MemPilot.Tests/MutationRegistryTests.cs` 的 `RequiredCategories` 同源；下表由注册表全量生成
（`GuardGuide_ListsEveryCategoryInRegistry` 守卫每个类别都已列出，含条目数与示例注毒）：

| 类别 | 条目数 | 示例注毒 |
|---|---|---|
| asset-list | 1 | `release-asset-list` |
| budget | 1 | `policy-project-budget-override` |
| client-events | 2 | `lease-mcp-taskid-forward` |
| client-plan-link | 1 | `lease-mcp-planid-forward` |
| client-wait | 1 | `lease-mcp-wait-forward` |
| clock | 1 | `clock-injection` |
| docs | 4 | `docs-test-count` |
| evidence | 1 | `evidence-matrix` |
| filter | 1 | `policy-unused-whitelist` |
| i18n | 1 | `habit-describe-i18n` |
| idempotency | 1 | `lease-idempotency-replay` |
| identity | 6 | `kill-plan-live-snapshot` |
| job-object | 3 | `jobobject-mem-flag` |
| lease-admission | 6 | `lease-domain-default` |
| lease-budget | 2 | `lease-budget-reject` |
| lease-events | 10 | `lease-event-seq-monotonic` |
| lease-evidence | 3 | `lease-verdict-precedence` |
| lease-ledger | 2 | `lease-ledger-cap` |
| lease-plan-link | 1 | `lease-plan-mismatch` |
| lease-run | 3 | `lease-hardlimit-exit7` |
| lease-schema | 2 | `lease-api-schema-version` |
| lease-service | 5 | `lease-service-budget-exempt` |
| node-config | 3 | `node-config-cli-override` |
| node-gpu | 8 | `node-gpu-csv-mib` |
| node-gpu-amd | 6 | `gpu-amd-fallback` |
| node-gpu-lease | 14 | `gpu-lease-shared-max` |
| node-health | 5 | `node-health-stale-threshold` |
| node-install | 1 | `node-install-units` |
| node-isolation | 4 | `node-cpus-arg` |
| node-jobs | 10 | `node-service-unit-scan` |
| node-log | 3 | `node-log-rotate-size` |
| node-multi | 10 | `node-meta-route` |
| node-page | 1 | `node-gpu-leases-endpoint` |
| node-policy | 2 | `node-freeze-rollback` |
| node-web | 1 | `node-web-get-host-check` |
| notify-rank | 1 | `notify-rank` |
| owner | 7 | `suspend-owner` |
| protection-list | 9 | `network-guard` |
| queue-cancel | 1 | `lease-queue-cancel` |
| queue-order | 1 | `lease-queue-priority-order` |
| queue-timeout | 1 | `lease-queue-timeout` |
| release-gate | 3 | `release-approval-commit-fail-closed` |
| resource-governance | 23 | `resource-domain-system` |
| shadow-lease | 2 | `shadow-exceeded-event` |
| source-guard | 19 | `app-startup-window` |
| ui-confirm | 1 | `confirm-batch-l4-second` |
| ui-contrast | 1 | `app-contrast-textmuted` |
| ui-nav | 1 | `feedback-page-visible` |
| ui-settings | 1 | `settings-leave-prompt` |
| version | 1 | `version-provider` |

新增类别（或给核心 9 类加守卫）时：注册表加一条 + `RequiredCategories` 加一项（核心类）+ 本表同步。

## CI 接线

`.github/workflows/ci.yml` 的 `Mutation check` 步骤：push 跑 `-Changed`
（只跑本次改动文件对应的项，`-Max` 默认 6），`workflow_dispatch` 跑全量。
