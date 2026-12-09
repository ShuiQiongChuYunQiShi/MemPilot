# v0.46.0 实施计划：守卫可信性与逻辑键

> 2026-12-09 复盘落地的第 2 个阶段；5 个阶段完成后统一发布 v0.49.0。

## 背景

复盘根因 D/E：字符串承载逻辑；守卫断言替身而不是真实路径。

- v0.17 的重试把说明追加进 `Reason` → v0.24 的孤儿恢复按字符串精确匹配 →
  8 个进程永久挂起（bf30cb6）。
- 守卫恒真：`Assert.False(UpdateLogicPlaceholder())`，其中函数 `=> false`。
- 测试只直调 `DisposalGuard.Check(manual: true)`，测不到 `PerformCleanupAsync` 的真实路径。

## 改动

1. **结构化负责人**
   - `SuspendRecord.Owner`（Models.cs）+ `SuspendOwners`（SuspendRegistry.cs）：
     `lease / manual / scheduled / unknown`，旧 JSON 在加载时由 `Infer` 迁移。
   - `CleanupEngine.ResumeOrphans(string owner)` 与 `ResumeOrphansOnStartup`
     只读 `Owner`，不再读 `Reason` 文本；Reason 仅用于展示与审计。
   - 重试路径 `Add(..., rec.Owner)` 原样带回负责人。
   - 守卫 `ResumeOrphansOnStartup_UsesOwnerField_NotReasonText`：断言方法体含
     `r.Owner`/`SuspendOwners.Lease`，不含 `Reason.StartsWith`。

2. **manualOverride 编译期约束**
   - `PerformCleanupAsync` 的参数去掉默认值 → 3 个调用点必须显式表态
     （自动路径 false，用户确认路径 true）。

3. **SourceGuard 公共基座**
   - 把 `DisposalCoverageTests` 的 `Src/Read/EnumerateSources/FindCalls` 抽到
     `tests/MemPilot.Tests/SourceGuard.cs`，供全部守卫文件复用同一口径。

4. **CLI 零副作用行为测试**
   - `CliZeroSideEffectTests`：真实启动 `MemPilot.exe --version` / `--metrics`，
     APPDATA 指向空目录，断言退出码 0 且**不产生任何数据文件**。
     8499822 当时只有源码守卫，这是端到端证据。

5. **mutation 门禁**
   - `tools/mutation-check.ps1` + 3 条登记（network-guard / version-provider /
     suspend-owner）：要求工作区干净，逐条应用精确 mutation，跑指定测试，必须变红，
     最后 `git checkout --` 恢复。存活（SURVIVED）即失败。

## 验证

- 全量：1389 通过（阶段开始时 1378，+11）。
- 红证：`hasOwner` 改回 `Reason.StartsWith` → owner 守卫红（已实测）。
- mutation 门禁需干净工作区，在阶段五提交后运行。

## 状态

代码与测试完成（2026-12-09）。
