# v0.53.0 实施计划：召回与语料闭环

> 垃圾识别优化 4 个版本的第 4 个（最后一个）。

## 背景

- 证据判红不进语料：`AutoRedUnconfirmed` 只在每天 19 点后的建议通道写。
- `UserDisposed` 生产代码从不写 → `CorpusStats.Labeled == UserRejected`
  → Wilson 上界恒 1.0 → `SupportsOnePercentClaim` 永远 false。
- 用户点「保留」时的快照用**空规则重算**，与那次判红无关。
- 真正长期占内存的是"工作已结束仍活着"的进程（构建 daemon、编译器服务器、
  孤儿语言服务器、Jupyter kernel、无窗口 javaw），而身份判据抓不到它们。

## 改动

1. **快照修复**：`MainWindow.ProcessPage` 记 `UserRejected` 时直接用 ProcessInfo 上
   *当时写回*的分数/等级/依据，不再用空规则重算。
2. **正样本入语料**：用户接受挂起（`SuspendJunk`）或确认结束（`FinishJunkCleanupAsync`）
   时写 `UserDisposed`；辅助方法 `RecordCorpusSample` 统一构造快照。
3. **每轮评估采样**：`ApplyJunkEvidence` 对判红进程按「同名每日一次」落
   `AutoRedUnconfirmed`，避免刷爆语料。
4. **遗留守护进程**（`OrphanDaemonRules.cs`）
   - 数据驱动规则表：Gradle/Kotlin daemon、MSBuild node、VBCSCompiler、
     孤儿语言服务器、Jupyter kernel、无窗口 javaw（后者 AutoSafe=false，只留表不产生证据）。
   - 判据全部满足才命中：规则 + 无窗口 + CPU<1% + 寿命≥15min + 无活跃子进程
     +（OrphanOnly 规则）父进程已退出或 PID 复用。
   - 接入关系轴 `REL-ORPHAN-DAEMON`（Tier B，weight 35）：单独不足以判红。
5. **Wilson 可达性测试**：证明旧闭环恒不可达、修复后 n≥400 才可达。

## 验证

- `OrphanDaemonTests` 8 通过；`JunkEvidenceConsistencyTests` / `EvidenceCorpusStoreTests`
  等 41 通过；`WilsonClaimReachabilityTests` 3 通过（其中 2/600 的上界仍约 10%，
  说明样本量门槛之外误报计数才是硬约束）。
- 全量测试见 CHANGELOG。

## 诚实边界

- 规则表只覆盖常见工具链，不是穷举；画像是"组合证据"，不是确证。
- 未做阈值拟合（需要真实标注样本积累）；只把数据来源修通。
- `.lnk` 解析依赖 WScript.Shell COM，失败时回退到快捷方式路径。
