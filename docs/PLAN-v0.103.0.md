# v0.103.0 实施计划：运行时正确性（自用会疼的 bug）

> 状态：✅ 实施完成（2026-12-29，本地提交；候选未发布）
> 依据：`docs/ROADMAP-v0.102-plus.md`（自用优先）、`docs/REVIEW-2026-12-29.md` D05/D11–D20。
> 原则：每条先写复现测试（旧实现红 → 修复绿）或源码守卫；不改 UI/新功能；只修自用会疼的正确性/可靠性/资源问题。

## 范围与实施记录

- [x] **D11 PolicyStore project id 规范化**：`Normalize` 对 `TargetKind=project` 只 `Trim`（不再走
      `NormalizePath` 把 `/` 改成 `\`）；含 `/` 的项目规则可往返并可被 `PolicyMatcher.MatchProject` 命中。
      测试：`PolicyStoreTests.ProjectRule_WithSlashInId_RoundTripsAndMatches`。
- [x] **D12 PolicyStore 落盘失败回滚**：`Upsert`/`Remove` 失败时恢复上一快照并返回 null/false（不再 UI 误报成功）。
      测试：`PolicyStoreTests.Upsert_AndRemove_SaveFailure_RollBackSnapshot`（把 policies.json 换成目录制造写失败）。
- [x] **D13 ResidentEngine 阶段失败计数按阶段分开**：`_stageFailureStreaks` 字典；其它阶段成功不再清零；
      同一阶段连续 3 次失败触发 `engine_unhealthy`。测试：`ResidentEngineFixesTests.RunStage_FailingStage_AlertsEvenWhenOtherStagesSucceed`（反射调 RunStage）。
- [x] **D14 RequestL3 记录上次动作**：`l3Suggested = true` 参与冷却条件（`if (reliefDelivered || l3Suggested)`），
      不再每个全量 tick 重复建议/写日志。守卫：`ResidentEngineFixesTests.CommitRelief_RequestL3_RecordsLastAction`；
      更新 `Retrospective4Tests` 的冷却分支断言。
- [x] **D15 AutoJunkSweep**：`DisposalContext` 补 `AiActive = IsAiActive(procs)`；L3 不再在 tick 线程同步执行，
      改走 `QueueL3Cleanup`；测试 `ResidentEngineFixesTests.AutoJunkSweep_PassesAiActive_AndRoutesL3ToBoundedAsyncHelper`。
- [x] **D16 AutoCleanup / L3 异步**：统一 `QueueL3Cleanup`（`SemaphoreSlim(2,2)` 有界并发 + `Diag.Record(diagKey, ex)`），
      替换旧的裸 `Task.Run(() => ...)`。
- [x] **D17 LeaseManager 锁外回调/克隆**：`InvokeLeaseEvent` 捕获订阅方异常；`Acquire`/`CompleteReservation`/
      `TryAttachService` 先锁内 `Clone`，锁外发事件后返回快照；`Renew` 返回克隆；`ReadGpuDevices()` 在锁外取 GPU 探测（异常按不可用）；
      `TryReserve`/`TryEnqueue`/`EvaluateAdmission`/`TryPromoteQueued`/`TryAttachService` 全部改用锁外结果。
      测试：`LeaseRuntimeFixesTests.Acquire_ReturnsSnapshot_NotInternalMutableLease`、`Acquire_SubscriberException_IsIsolated_AndLeaseStillCreated`；
      旧 `LeaseTests.Renew_AfterExpiry...` 改用快照断言。
- [x] **D18 LeaseApiService 边界**：`IsAuthorized` 常量时间比较（两处 Bearer 校验）；SSE 分支先释放普通连接槽
      （`slotHeld=false`）不再占 `_slots`；`AbandonClientLease` 在等待方断开/停服时处理 queued→cancelled、
      reserving→failed、active→released；直连 relief 完成后检查 `clientGone` 并释放。守卫：`LeaseRuntimeFixesTests.LeaseRuntimeFixes_CodeGuards`。
- [x] **D19 Node SessionStore.TryAppendJob 原子性**：检查+追加在跨进程 `jobs.lock`（FileShare.None，5s 重试）内完成。
- [x] **D20 Node 冻结账本失败补偿**：`PolicyActions.Apply` 冻结成功但 `AppendPolicyEvent` 失败时回滚 `cgroup.freeze=0`；
      `PolicyRunner.Tick` 的 `TryRecord` 返回 bool，失败时回滚冻结并移除 `_frozenByUs`。
      测试：`NodePolicyTests.Apply_LedgerWriteFailure_ReportsError` 改为断言冻结被回滚（freeze 文件为 `0`）。
- [x] **D05 GPU 租约可靠性与账本**：`GpuLeaseStore` 增加 `OrphanGraceSeconds=60`、`IsOrphaned`/`IsOwnerAlive`
      （Linux `/proc/<pid>`；非 Linux 只看 TTL）、`ExpireStaleLocked` 写 `expired/owner_exited`、
      `List` 隐藏超额孤儿；`AppendLocked` 后超过 256KB 在锁内压缩为每 id 最新一行；
      `RunCommand`/`JobWorker` 续期失败打一次性 warning。测试：`NodeGpuV0103Tests`。
- [x] **文档/版本**：csproj 0.103.0（App/Node）、CHANGELOG `[Unreleased] ### 0.103.0`、README/README-zh、
      RELEASE-READINESS 标题与候选段；注毒锚点更新（`lease-sse-auth`/`lease-promotion-admission`/`gpu-lease-expire`）。
- [x] **注毒新增**：10 条注册并逐条 `mutation-check.ps1 -Name` 验证 **全部 killed**（2026-12-29）：
      `policy-project-slash` / `policy-upsert-rollback` / `res-stage-failure-streak` / `res-junksweep-aiactive` /
      `lease-lock-event-isolation` / `lease-return-snapshot` / `lease-api-abandon-disconnect` / `node-job-lock` /
      `node-freeze-rollback` / `gpu-orphan-reclaim`。

## 验证

- 定向：`PolicyStoreTests`+相关 72/72；`Lease*` 397/397 + `LeaseRuntimeFixesTests`；
  `ResidentEngineFixesTests`+相关 65/65；Node GPU/Policy/Jobs/Session 70/70；
  `Retrospective4Tests.CommitRelief_FailureDoesNotConsumeCooldown`+`MutationRegistryTests` 5/5。
- 全量（`dotnet test -c Release -v q -warnaserror`）：**2500 passed / 0 failed / 0 skipped**（44s）。
- 版本身份：`check-version-identity.ps1 -Candidate 0.103.0` 通过；App/Node Release `-warnaserror` 0 警告 0 错误。
- 注毒新增：10 条注册（policy-project-slash / policy-upsert-rollback / res-stage-failure-streak /
  res-junksweep-aiactive / lease-lock-event-isolation / lease-return-snapshot / lease-api-abandon-disconnect /
  node-job-lock / node-freeze-rollback / gpu-orphan-reclaim）；逐条 `mutation-check.ps1 -Name` 验证全部 killed
  （`res-stage-failure-streak` / `res-junksweep-aiactive` 首跑行尾恢复校验 TOOL ERROR，重跑 killed）。
