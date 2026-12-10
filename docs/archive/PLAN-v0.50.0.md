# v0.50.0 实施计划：判定统一与既有缺陷修复

> 垃圾识别优化 4 个版本的第 1 个（见 RETRO 之后的路线）。

## 背景

勘探确认的 5 个结构性薄弱点里，4 个是本版修：

1. 两套垃圾判定并存：`ClassificationEngine` 把 WPS 主程序判 Bloatware，`JunkSweeper` 随后可能 L3 关闭它；旗舰保护只在证据引擎。
2. `BuildGuardContext` 漏填 `AiActive` / `TodayActiveNames`。
3. `ScheduledTaskService` 的 `exeName[..^4]` 在长度检查前执行。
4. 过期规则 tier 降为 Stale 但权重不变，仍能让 identity 轴 Fail。

## 改动

- `ClassificationEngine`：`JunkNames`/`JunkVendors` 与 publisher/程序清单两条 Bloatware 路径都排除 `ProcessFamilyMap.IsFlagship`；`JunkSweeper` 再排除一次（双保险）。
- `MainViewModel.CleanupPage.BuildGuardContext`：补 `AiActive = Engine.IsAiActive(procs)`、`TodayActiveNames = Behaviors.TodayActiveNames()`，与 `ResidentEngine.AutoActions` 同口径。
- `ScheduledTaskService.IsScheduledTaskProcess`：`Path.GetFileNameWithoutExtension` + `stem.Length >= 3`。
- `JunkEvidenceEngine.EffectiveWeight`：过期规则权重压到 ≤20（C 级加分项）。
- `README.md` 的"zero false positives"改为 Wilson 上界口径（中文版 v0.38.0 已改过，英文版落后）。

## 验证

- 全量 **1415 通过**（此前 1409，+6）。
- 红证：`EffectiveWeight` 改回原权重 → `StaleRule_IsDowngradedToAdditive_NotARedPillar` 红。
- 旧测试 `KingsoftOfficeSignature_IsBloatware` 被改写为 `KingsoftOfficeFlagship_IsNotBloatware`：
  旧断言把错误行为钉死了。

## 状态

完成（2026-12-09）。
