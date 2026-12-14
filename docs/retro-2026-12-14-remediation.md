# 2026-12-14 复盘整改记录（v0.68.0）

> 依据：2026-12-14 综合复盘（Q01–Q12）与整改执行方案（T01–T15）；评审原文的本地副本
> 在工作区 `reviews/`（评审产出，未入库；本文件是整改结论的唯一入库记录）。
> 基线：`main@50fc70e`，工程 0.62.0，最新 tag v0.59.0，全量测试 **1509/1509**。
> 整改后候选：工程 0.68.0，全量测试 **1548/1548**（+39 项验收测试）。

## 1. 核实结论（整改前）

复盘报告的关键结论逐条直读代码复核，全部属实：

| 结论 | 代码证据（整改前） |
|---|---|
| 确认卡展示 4 条、执行遍历全部 | `MainViewModel.Relief.cs` `Take(4)` + `ConfirmPriorityRelief` 遍历 `advice.Suggestions`，`manualOverride: true` |
| 多租约只保护首项 | `HighestLeaseRequesterPid()` = `List().FirstOrDefault()?.RequesterPid` |
| 预演与 L2 资格不一致 | `LeasePlanner` hard 分支调 `PickSuspendCandidates` 时不传 game/AI/today/minAge |
| 到期记录先删后恢复 | `SuspendRegistry.TakeExpired` 先 `Remove` 再返回；动作后记账、Save 失败不阻断 |
| 更新开关与文档相反 | 默认 `UpdateCheckEnabled = true`，README/UPDATE/PRIVACY/ROADMAP 写关闭；8 秒等待后不复检开关 |
| `/reset` 吞异常报成功 | `App.xaml.cs` 三处 `try { File.Delete } catch { }` 后无条件弹"已重置" |
| 语料分母含非红否定 | `CorpusStats.SupportsOnePercentClaim` 用 `Labeled`（含 Unknown 否定与弱标签）作分母 |
| 净差截负 | `Math.Max(0, after-before)`（Pressure ×2、CleanupEngine ×1） |
| 自身采样不刷新 | `SelfCostRecorder` 复用 `Process` 对象且无 `Refresh()` |
| 版本校验允许开发领先 | `check-version-identity.ps1` 只查"不落后"；严格等值只在公开后 |
| 变异零匹配退出 0、工具故障算命中 | `mutation-check.ps1` `-Changed` 零匹配 `exit 0`；除 `error CS` 外非零退出全算 killed |
| 启动项重入覆盖原值 | `StartupActionLedger.Disable` 先 `RemoveAll(r.Id==...)` 再记当前值 |

## 2. 处置与验收测试

| 问题 | 任务 | 处置 | 验收测试（数量） | 修复前 |
|---|---|---|---|---|
| Q01 | T02 | 确认卡只读；`ConfirmPriorityRelief` 记 `priority.paused` 后返回；中英资源更新 | `PriorityConfirmScopeTests`（3） | 3 红 |
| Q02 | T03 | `LeaseManager.ActiveRequesterPids` 并集；引擎 `LeaseRequesterPids`；自动租约按项目树；MCP 歧义拒绝 | `LeaseProtectionScopeTests`（4） | 2 红（2 为兼容用例） |
| Q03 | T04 | `PickSuspendCandidates` 走 `DisposalGuard.Check(L2Suspend)` + 全量上下文；预演/执行同口径 | `LeasePlanConsistencyTests`（3） | 2 红 |
| Q04 | T05 | `SuspendRecord.State` 四态；`AddIntent` 先落盘；`ClaimExpired` 不删除；`Complete` 才结清；`Unreadable` 不判死；耗尽转待核对 | `SuspendIntentPersistenceTests`（4） | 2 红 |
| Q05 | T07 | 等待后复检开关；`ResetService` 逐项结果；五份文档统一为"默认检查、可关闭" | `ResetAndUpdateSwitchTests`（4） | 与修复同批（结构+行为守卫） |
| Q06 | T08 | 分母改"已复核红级"；CLI/脚本 z=1.959964；`JUNK-CALIBRATION` 口径 | `CorpusClaimDenominatorTests`（4） | 2 红 |
| Q07 | T09 | 带符号净差 + 前后值；四态文案；危急游戏日志后移；托盘/超时独立 code | `FloorTrimOutcomeTests`（5） | 结构守卫 |
| Q08 | T10 | `_self.Refresh()`；Heartbeat 跨日判断修正；文档口径断点 | `SelfCostTruthfulnessTests`（1） | 1 红 |
| Q09 | T11 | `-Candidate` 候选核对（tag 前）；release.yml 内嵌 FileVersion 核对 | `ReleaseGateTests` 新增 2 | 结构守卫 |
| Q10 | T12 | 控制组 + TRX 归因 + 恢复哈希；零匹配显式"未验证" | `ReleaseGateTests` 新增 1；单条变异实测 | 结构守卫 |
| Q12 | T14 | 首次原值不覆盖；恢复回读/冲突/待同步；四态 UI 报告 | `StartupActionReversibilityTests`（8） | 与修复同批 |
| 全体 | T01/T15 | 基线 + 候选回归 | 全量 1548/1548 | — |

**诚实说明**：T02/T03/T04/T05/T06/T08/T10 的验收测试在修复前单独跑过并记录为红；
T07/T09/T11/T12/T14 的守卫在修复同批加入，未单独保存"修复前运行"的失败输出——
它们的可信性由结构锚点（唯一方法边界/step 切分）、行为断言（内存替身/临时目录）
与 mutation 全量共同支撑。

## 3. 变异全量实测（提交 a5dcbaf 后）

`tools/mutation-check.ps1` 全量 **9/9 killed**，每条都归因到具体失败测试名
（旧脚本只认"非零退出"，无法区分工具故障与守卫变红）：

| 变异 | 归因到的测试 |
|---|---|
| network-guard | `NetworkInfraProtectionTests`（19 例） |
| version-provider | `UpdateServiceTests.CurrentVersion_MatchesCsprojVersion` |
| suspend-owner | `SuspendRegistryRobustnessTests.ResumeOrphansOnStartup_UsesOwnerField_NotReasonText` |
| app-startup-window | `EcoQosAndRejectMappingTests.OnStartup_CreatesWindowExplicitly` |
| release-asset-list | `DistributionTests.AssetLists_AreConsistent_AcrossVerifyScriptReadmeAndWorkflow` |
| docs-test-count | `DocsGuardTests.CurrentDocs_DoNotHardcodeTestCounts` |
| notify-rank | `NotificationPolicyTests.Rank_CommitWatchOutranksFloorTrimAndAiSession` |
| clock-injection | `NetworkInfraProtectionTests.BuildSafeTrimSet_ClockIsInjectable_IndependentOfRunnerTimezone` |
| evidence-matrix | `ProtectionEvidenceTests`（12 例） |

## 4. 行为变化（用户可见）

- 优先级让出卡不再有"挂起选中项目"按钮；只展示建议，保留"忽略"。
- 更新检查默认开启（既有决议），关闭立即生效；文档与 UI 一致。
- `/reset` 只删 config/feedback/audit，并逐项报告；其余数据保留。
- 兜底通知显示"可用 A → B MiB，净变化 ±C MiB"，负值不再显示为 0。
- 启动项重复禁用不再覆盖首次原值；恢复冲突/待同步均如实显示。

## 5. 未验证 / 留待

| 项 | 原因 | 重开条件 |
|---|---|---|
| T06 受限确认卡 | 需 T13 证明真实并行需求，且 T03–T05 验收通过 | 两个真实工作流提供重叠任务需求 |
| T13 用户实验 | 需 ≥6 名有压力经历的操作者 | 招募到位 |
| 真机重启/注册表/更新安装 | 本机无隔离测试账户与快照，不伪造 | 可回滚 Windows 测试机 |
| 人工语料复核 400 条 | 需人工逐条标注 | 复核队列建立 |
| 发布 | 需用户在看板批准（码头审批链） | 用户决议 |

## 6. 发布回执（2026-12-14）

- tag `v0.68.0` → `64f5261`；release workflow run `49264330922` **success**；
  四项资产齐全：portable 759,792 B / setup 60,285,158 B / single 65,361,344 B / SHA256SUMS 284 B。
- `verify-release.ps1 -Version v0.68.0` 与 `check-version-identity.ps1 -RequireRelease` 通过；
  winget/scoop manifest 已更新到 0.68.0 并通过 `check-winget-manifest.ps1`（摘要档）。
- 本机安装已替换为 0.68.0（`MemPilot.exe --version` = 0.68.0，旧 exe 备份为
  `MemPilot-0.59.0.0.exe.bak`）。
- 首次发布 job `J-20261214-000167-ad2c` 在看板记为 failed：`publish-release.ps1` 的
  release 等待循环在 PS 5.1 下被 `gh` 的 stderr 终止（当时 tag 已推、CI 绿、workflow
  正常构建并最终成功）。修复见 `f385141`（等待窗口内放松 ErrorActionPreference）；
  **不改写已发布身份，不重跑该 job**。

## 7. 复跑命令

```powershell
dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release
powershell -NoProfile -ExecutionPolicy Bypass -File tools/check-version-identity.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tools/check-version-identity.ps1 -Candidate v0.68.0
powershell -NoProfile -ExecutionPolicy Bypass -File tools/mutation-check.ps1            # 全量
powershell -NoProfile -ExecutionPolicy Bypass -File tools/mutation-check.ps1 -Changed  # 日常
```
