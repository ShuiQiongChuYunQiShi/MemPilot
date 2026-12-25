# v0.92.0 实施计划：租约 I：并发与排队

> 状态：✅ 已发布（2026-12-25，v0.92.0，tag `v0.92.0` → `0c95a65`；审批 `AR-20261225-0003-710f` → job `J-20261225-000201-3a7f` succeeded；回执见 `docs/RELEASE-READINESS.md` §30）
> 依据：`docs/REVIEW-2026-12-24.md` 版本路线图 v0.92.0；负责人 2026-12-25 确认的 4 个决策点
> （队列复用 `POST /api/lease` + `waitSeconds` 长轮询；优先级/可让位只做排序与只读建议、不自动释放活跃租约；
> 幂等键 body/header 均可、内存 24h/1024 条、失败不锁 key；面板放核心组末尾、只读观测 + 取消排队）。
> 基线：main@`028a044`（v0.91.0 回执）。本版只做租约 API 的并发与排队；不碰 Linux / 对外动作 / 安全不变式。

## 范围

### T01 Core：队列状态机、优先级/可让位、幂等键

**现状（探查）**：
- `LeaseManager` 是多租约账本（按 id），状态只有 `active / reserving / released / expired`；
  `_reservingId` 单槽保证 relief 串行；`TryReserve` 在 `_reservingId != null` 时返回 null。
- `LeaseApiService` 在占位失败时返回 `409 lease_active` + `holder` + `retryAfterSeconds`；
  MCP `mem_lease` 与 `lease run --wait` 在客户端退避重试（不把 wait 放进请求体）；
  没有服务端队列、`/api/queue`、幂等键；文档写明「排队本身不做在服务端」。
- `LeaseRequest/LeaseInfo.Preemptible` 只存不消费（全仓库无读取点）。
- `LeaseApiService` 手写 TcpListener：`MaxConcurrentConnections=32`、`RequestTimeout=15s`、`Route()` 同步。

**改动**：
1. `src/MemPilot.Core/Services/LeaseQueuePolicy.cs`（新，纯函数，便于单测）：
   - 常量：`MaxWaitSeconds = 600`、`MaxQueueLength = 32`、`MaxIdempotencyEntries = 1024`、
     `IdempotencyRetentionHours = 24`；
   - `NormalizeWaitSeconds(int)`（0–600 钳制）；
   - 队列排序键：`Priority` 降序 → 同优先级 `Preemptible=false` 优先 → 入队时间升序（FIFO）；
   - `Fingerprint(LeaseRequest)`：规范化请求指纹（目标/ttl/策略/requester/requesterPid/denyNames 排序/priority/project/preemptible/requesterStartTime），**排除 `WaitSeconds`**；
   - `NormalizeIdempotencyKey(string?)`（trim、≤128 字符、空 = 无）。
2. `LeaseRequest`（`LeaseManager.cs`）：增 `WaitSeconds`（0–600，默认 0）与 `IdempotencyKey`（`string?`）。
3. `LeaseInfo`（`LeaseManager.cs`）：
   - 状态机新增 `queued`（排队中）、终态 `cancelled / timed_out / failed`；保留 `reserving / active / released / expired`；
   - 新字段：`EnqueuedUtc`、`QueueDeadlineUtc`、`TimeoutSeconds`、`WaitedSeconds`、`QueuePosition`（仅队列快照填充，默认 0）、
     `IdempotencyKey`、`IdempotentReplay`（仅重放响应置 true）；
   - `Clone` 深拷贝同步新字段。
4. `LeaseManager`：
   - `TryEnqueue(req, nowUtc)`：创建 `state="queued"` 租约（先按 TTL 规则算 `ExpiresUtc` 占位，实际到期从晋升时起算），
     `QueueDeadlineUtc = now + wait`，入 `_leases`；队满返回 null；触发事件「排队」；
   - `QueueSnapshot(nowUtc)`：先 `ExpireQueued(now)`，按排序返回带 `QueuePosition` 的克隆；
   - `ExpireQueued(nowUtc)`：`state=="queued" && now >= QueueDeadlineUtc` → `state="timed_out"`、`EndUtc=now`、移除、事件「排队超时」；
   - `NextQueued(nowUtc)` / `TryPromoteQueued(id, nowUtc)`：队首且无 `_reservingId` 时 `queued → reserving`，
     设 `_reservingId=id`、`StartUtc=now`、`ExpiresUtc=now+ttl`、`WaitedSeconds=now-EnqueuedUtc`；
   - `CancelQueued(id, nowUtc)`：排队项 → `cancelled`/`EndUtc`、移除、事件「排队取消」；不存在/非 queued 返回 null；
   - `QueueLength(nowUtc)`、`HasQueued(nowUtc)`；
   - 最近排队记录：`RecentQueue` 环形（最近 20 条终态：granted / timed_out / cancelled / failed，含 `ResolvedUtc`/`WaitedSeconds`/`LeaseId`）；
   - `ActiveLeases(nowUtc)`（现 `List`，保持只返回 active/reserving，`/api/leases` 契约不变）；
   - `YieldSuggestions(nowUtc)`：队首（最高优先级排队项）存在时，列出 `active`、`Preemptible=true`、
     `Priority < 队首.Priority` 的租约（只读建议，绝不自动释放）；
   - **公平性**：`TryReserve` 增加「有排队项时返回 null」；`Cancelled/timed_out/failed` 不进入 `List`；
   - `CheckExpirations` 跳过 `queued`（排队等待不计 TTL，由队列超时单独处理）；
   - 幂等表（内存，锁内）：`TryGetIdempotent(key, fingerprint, out leaseSnapshot, out conflict)` 与
     `RememberIdempotent(key, fingerprint, leaseId)`；同 key 同指纹返回记录租约的**当前/终态快照**；
     同 key 不同指纹 → conflict；成功/活跃租约保留 24h（上限 1024，淘汰最旧）；超时/取消/失败不占 key；
   - 自动预留：`AutoLeaseCoordinator.Acquire` 在 `HasQueued(now)` 时返回 `Skipped`（自动预留 P20 可让位，不抢排队请求的腾挪槽）。
5. 事件与日志：`LeaseEvent` 新事件文案「排队」「排队超时」「排队取消」；
   `MainViewModel.cs` 的 `LeaseEvent` switch 增决策日志（`lease.queued` / `lease.queue_timeout` / `lease.queue_cancelled`）；
   `LeaseHttp.Explain` 识别 `queue_timeout / queue_cancelled / idempotency_conflict / queue_full / not_queued` 并按错误码给可行动提示；
   `LeaseHttp` 支持按请求设置超时（长轮询需要超过 60s 默认值；`CallAsync` 增可选 `timeout`，默认 60s）。

### T02 API：服务端等待/超时/取消、`/api/queue`、幂等

1. `LeaseApiService`：
   - 请求读取增 `Idempotency-Key` 头解析（与 body `idempotencyKey` 同时存在且不一致 → 400；超过 128 字符 → 400）；
   - `POST /api/lease`：
     - `waitSeconds=0`（默认）：**与现状一致**（`TryReserve` 失败 → `409 lease_active` + holder/retryAfter）；
     - `waitSeconds>0`：先查幂等表（同 key：重放 → 200 当前快照 + `idempotentReplay:true`；冲突 → `409 idempotency_conflict`）；
       无排队且槽空闲 → 直接 `TryReserve` 执行（旧路径）；否则 `TryEnqueue`（队满 → `429 queue_full`）并保持连接等待
       结果（`TaskCompletionSource` 由队列泵完成）：
       - 授予 → 200（租约 JSON，含 `waitedSeconds`）；
       - 超时 → `409 {"error":"queue_timeout", ... holder, retryAfterSeconds}`；
       - 被取消 → `409 {"error":"queue_cancelled", "queueId":...}`；
       - 腾挪失败 → `500 relief_failed`；
     - 客户端断连检测：等待期间监看 socket EOF，断开自动 `CancelQueued`（不留幽灵租约）；
     - 执行腾挪统一走队列泵（`Start()` 启后台循环 `QueueLoopAsync`，`Stop()` 取消）：
       `NextQueued → TryPromoteQueued → relief executor → CompleteReservation`；异常时 `AbortReservation` +
       `MarkQueueFailed`（非 queued 阶段失败用 `AbortReservation` + 清 `_reservingId`）；
       relief 仍串行，安全语义不变；
     - 等待/写入时限与 15s 读超时解耦：读请求仍 15s；`POST /api/lease` 的响应写超时按 `waitSeconds + 60s` 放宽；
   - 新端点：
     - `GET /api/queue` → `{ entries:[{position,id,state,requester,project,priority,preemptible,policy,
       targetAvailableGb,enqueuedUtc,deadlineUtc,timeoutSeconds,waitedSeconds}], holder:{...}|null,
       yieldSuggestions:[{leaseId,requester,project,priority,preemptible,state,achievedAvailableGb,expiresUtc}],
       recent:[{id,state,requester,priority,preemptible,policy,targetAvailableGb,enqueuedUtc,resolvedUtc,waitedSeconds,leaseId}],
       limits:{maxWaitSeconds,maxQueueLength}, generatedUtc }`；
     - `DELETE /api/queue/{id}` → 取消排队项（200 取消后的条目；404 `not_found_or_not_queued`）；
   - `GET /api/status`：`capabilities` 增 `"lease.queue"`、`"lease.idempotency"`；`queueLength`；`limits` 增
     `maxQueueWaitSeconds`、`maxQueueLength`；`List`/`lease` 语义不变；
   - 连接上限 `32 → 64`（排队长连接占用槽，给 `/api/queue` 等普通请求留余量），队列上限 32；
   - `RequestTimeout` 仅用于读请求；`WriteResponseAsync` 用独立超时；握手/错误路径不变；
   - 429 状态码 `Reason` 增 `Too Many Requests`。

### T03 App：租约与队列面板 + 客户端接入

1. 新可见页「租约」：
   - 核心组末尾（`挂起处置` 之后），`Tag="leases"`，`Nav_Leases` = `🎫  租约` / `🎫  Leases`；
   - 顶部摘要卡：API 状态（监听/关闭/错误）、端口、活跃租约数、排队数、等待上限/队列上限、能力；
     刷新按钮；
   - **活跃租约**表（`LeaseActiveGrid`）：ID / 请求方 / 项目 / 优先级 / 可让位 / 策略 / 目标·达成·缺口 / 状态 / 到期剩余 / 挂起数 / 续期次数；
   - **排队**表（`LeaseQueueGrid`）：位置 / 状态 / 请求方 / 项目 / 优先级 / 可让位 / 策略 / 目标 / 已等待·超时 / 截止；
     选中项可点「取消排队」（调用 `LeaseManager.CancelQueued`，状态栏反馈，不弹模态）；
   - **最近排队记录**表（`LeaseRecentGrid`，最多 20 行）：结果 / 请求方 / 优先级 / 目标 / 等待 / 时间；
   - 让位建议行（只读文本：`YieldSuggestions`）与当前腾挪 holder 行；
   - 显式空态布尔（`HasNoLeaseActiveRows` / `HasNoLeaseQueueRows` / `HasNoLeaseRecentRows`）；
     行按 Id 就地更新保留选中；随 tick（页签可见时）与 `LeaseEvent` 刷新；
   - **只读观测**：不提供释放/续期/处置按钮（v0.93 做详情与证据视图）；取消排队只影响尚未开始的等待项。
2. 路由与刷新：`MainWindow.Tabs.cs` 映射 `leases → "leases"`、进入 `InitLeasesTab`/`RefreshLeasesPage`；
   `MainViewModel.cs` 初始化 `RefreshLeasesPage` 调用点；`MainViewModel.LeasesPage.cs`、`LeasesRows.cs`、`MainWindow.LeasesPage.cs` 新文件。
3. 客户端：
   - MCP `mem_lease`：`waitSeconds`（0–120）放进请求体（新服务端长轮询；旧服务端忽略未知字段仍走客户端退避兜底）；
     可选 `idempotencyKey`；识别 `queue_timeout` / `queue_cancelled` / `idempotency_conflict`；
   - `lease run`：请求体带 `waitSeconds`（0–600，仍保留旧服务端 409 重试兜底）；每次运行自动生成幂等键
     （可选 `--idempotency-key` 覆盖）；识别新错误并给出可行动文案；
   - `skills/mempilot/SKILL.md` 同步服务端排队与幂等键说明。

### T04 测试 / 守卫 / 注毒

- 新增 `LeaseQueueTests`：状态机（queued→reserving→active）、排序（priority/可让位/FIFO）、超时、取消、队满、
  幂等（指纹忽略 waitSeconds/重放/冲突/终态/过期淘汰/失败释放 key）、快照位置、最近记录、让位建议、自动预留让位；
- 新增 `LeaseApiQueueTests`：长轮询授予、`queue_timeout`、`DELETE /api/queue/{id}`、断连自动取消、幂等重放/冲突、
  并发爆发按优先级派发、wait=0 旧 409 不变、`GET /api/queue`、status 能力/limits/queueLength、响应头幂等键；
- 新增 `LeasesPageTests`：活跃/排队/最近行、空态布尔、选中保持、取消排队、摘要文案、只读（无执行入口）；
- 扩展：`LeaseTests`（现有多租约 409 等回归）、`AutoLeaseCoordinatorTests`（排队时跳过）、
  `McpServerTests`（waitSeconds/idempotencyKey 进 body + 新错误）、`LeaseRunOptionTests`（`--idempotency-key` 解析）、
  `UiStructureTests`（`leases` 页签/Tag/路由/只读守卫/空态布尔绑定）；
- 注毒 5–6 条登记 `tools/mutation-registry.json` 并逐条 `mutation-check.ps1` 验证 killed：
  `lease-queue-priority-order`、`lease-queue-timeout`、`lease-queue-cancel`、`lease-idempotency-replay`、
  `lease-mcp-wait-forward`、`leases-xaml-queue-binding`。

### T05 i18n / 文档 / 版本 / 截图 / 发布

- i18n：`Strings.zh-CN.xaml` / `Strings.en.xaml` 新增约 50–70 键；同步 `docs/I18N.md`、`docs/ROADMAP-v0.33-plus{,.en}.md` 键数；
- 文档：`docs/PLAN-v0.92.0.md`（本文件/实施记录）、`docs/LEASE-API.md`（队列/状态机/幂等/新端点/限制/Capabilities/示例）、
  `docs/ARCHITECTURE.md`（14→15 可见页 + Lease 行）、`CHANGELOG.md [0.92.0]`、`README.md` / `docs/README-zh.md`、
  `docs/RELEASE-READINESS{,.en}.md`（§1 + 回执）、`HANDOFF.md`、`skills/mempilot/SKILL.md`；
- 版本：`src/MemPilot.App/MemPilot.App.csproj`、`src/MemPilot.Node/MemPilot.Node.csproj` → `0.92.0`；
- 门禁：全量 `dotnet test`（Release）、App/Node/测试 `-warnaserror`、`tools/ps51-smoke.ps1`、Python tools 测试、
  `tools/check-version-identity.ps1 -Candidate v0.92.0`；
- 截图 zh/en：`leases-active.png` / `leases-queue.png`（临时 `MEMPILOT_DATA_DIR` + 并发软租约/排队，不覆盖真实 `%APPDATA%`），
  重拍含新侧栏的 `home.png`；
- 发布：码头审批链（`wharf version start memorytool --version v0.92.0` → `wharf test` → `wharf release ... --dry-run`
  → 用户看板点「通过并执行」→ verify/本机替换/manifest/回执 → `wharf version complete`）；单日第 2 版。

## 不做 / 约束

- 不自动释放或抢占任何活跃租约；不自动处置进程；`DisposalGuard` / `KillPlan` 安全不变式与顺序不变；
- 不改 `/api/leases`、`/api/lease`、`/api/lease/{id}`、`/api/lease/{id}/renew` 的既有成功/失败契约（只做加法）；
- 幂等表与队列/最近记录只在内存（与内存租约账本一致），不新增 `%APPDATA%` 持久化文件；
- 不碰 Linux 节点、对外动作、v0.93+ 的硬保障/证据链（下一版做）；
- 不覆盖 `%APPDATA%` 真实数据；真实动作只在临时 `MEMPILOT_DATA_DIR` + dummy 目标验证。

## 验收

- `POST /api/lease`（`waitSeconds=0`）保持旧行为；`waitSeconds>0` 在腾挪进行时入队等待，按
  priority → 不可让位优先 → FIFO 派发；超时/取消（`DELETE /api/queue/{id}` 或断连）语义正确；队列满 429；
- 幂等键：同 key 同请求重放同一租约（`idempotentReplay:true`），不同请求 409 冲突，超时/取消/失败可重试；
- `GET /api/queue` 返回位置/等待/截止/holder/让位建议/最近记录；`/api/status` 能力与 limits 更新；
- 应用内「租约」页可见（核心组末尾）：活跃租约、排队、最近记录、摘要、取消排队、空态、中英文可读；
- 未自动释放任何活跃租约/未自动处置进程；旧租约测试全绿；注毒全部 killed；文档守卫绿；截图 zh/en 目视确认；
- 走完码头审批链并完成回执与 `wharf version complete`。

## 实施记录（2026-12-25）

- **T01**：新增 `LeaseQueuePolicy`（纯函数：`NormalizeWaitSeconds` 0–600、幂等键 trim/≤128、队列排序
  priority desc → 同优先级 non-preemptible 优先 → 入队 FIFO、请求指纹排除 `waitSeconds`；常量
  `MaxWaitSeconds=600` / `MaxQueueLength=32` / `MaxIdempotencyEntries=1024` / `IdempotencyRetentionHours=24` /
  `RecentQueueCapacity=20`）。`LeaseRequest` 增 `WaitSeconds` / `IdempotencyKey`；`LeaseInfo` 增
  `EnqueuedUtc` / `QueueDeadlineUtc` / `QueueTimeoutSeconds` / `WaitedSeconds` / `QueuePosition` /
  `IdempotencyKey` / `IdempotentReplay` 与 `[JsonIgnore] TtlSeconds`，状态新增 `queued` / `cancelled` /
  `timed_out` / `failed`。`LeaseManager` 增 `TryEnqueue` / `ExpireQueued` / `QueueSnapshot` / `NextQueued` /
  `TryPromoteQueued` / `CancelQueued` / `FailReservation` / `FindQueueResult` / `RecentQueue` /
  `YieldSuggestions` / `HasQueued` / `QueueLength` 与内存幂等表（`BeginIdempotent` / `BindIdempotent` /
  `ForgetIdempotent`；同 key 同指纹重放当前或终态快照并置 `IdempotentReplay=true`，不同指纹 Conflict，
  超时/取消/失败释放 key，成功租约记录 24h/1024 条淘汰最旧；归还/过期时捕获终态快照）。
  `TryReserve` 在有未超时排队项时返回 null（公平性）；`AutoLeaseCoordinator` 在 `HasQueued` 时 Skipped
  （低优先级让位）。`CheckExpirations` 在归还/过期时捕获幂等终态；`CompleteReservation` 为排队晋升租约记录
  `waitedSeconds` 与 recent `granted`。`LeaseHttp` 改为无限 HttpClient 超时 + 每次调用 CTS（`CallAsync` 增
  `timeout` 可选参数；`ILeaseApi` 同步）、`Explain` 识别 `queue_timeout` / `queue_cancelled` /
  `idempotency_conflict` / 429；`MainViewModel` 的 `LeaseEvent` 开关增 `排队` / `排队超时` / `排队取消` /
  `排队失败` 决策日志（`lease.queued` / `lease.queue_timeout` / `lease.queue_cancelled` / `lease.queue_failed`）。
- **T02**：`LeaseApiService` 长轮询：`POST /api/lease`（`waitSeconds=0` 走旧 `TryReserve` 路径与旧 409 契约；
  `waitSeconds>0` 槽空闲且无队列时直接占位，否则 `TryEnqueue` 保持连接等待）；新增后台队列泵
  `QueueLoopAsync`（`NextQueued → TryPromoteQueued → relief → CompleteReservation`；异常/占位丢失 →
  `FailReservation`）；`GET /api/queue`（entries 位置/截止/已等待、holder、yieldSuggestions、recent、limits、
  generatedUtc）；`DELETE /api/queue/{id}`；`Idempotency-Key` 头与 body `idempotencyKey`（不一致 400
  `idempotency_key_mismatch`、超长 400 `idempotency_key_too_long`）；非阻塞 `TcpClient.Poll` 断连检测自动
  `CancelQueued`；请求读取 15s 与等待/写入 15s 解耦；连接上限 32→64；`/api/status` 增 `lease.queue` /
  `lease.idempotency`、`queueLength`、`limits.maxQueueWaitSeconds/maxQueueLength`；429 `queue_full` +
  `Reason(429)`；`reserving` 失败与队列失败分别返回 500 `relief_failed`。
- **T03**：核心组末尾新增「租约」页签（`Tag="leases"`、`Nav_Leases`、`MainWindow.LeasesPage.cs`、
  `MainViewModel.LeasesPage.cs`、`LeasesRows.cs`、XAML 三表 + 摘要卡）：摘要（API 状态、活跃/排队数、上限）、
  活跃租约表（ID/请求方/项目/优先级/可让位/策略/达成目标/状态/到期/挂起/续期）、服务端队列表（位置/状态/请求方/
  项目/优先级/可让位/策略/目标/已等待上限/截止 + 取消选中排队）、最近排队记录表（最多 20 条）、当前腾挪
  holder 行、只读让位建议行、显式空态布尔；按 Id 保持选中；路由 `leases → "leases"` + 进入刷新 + 可见时随 tick
  刷新；只读（无释放/续期/处置入口）。MCP `mem_lease` 透传 `waitSeconds` 到 body（长超时）、可选
  `idempotencyKey`、识别 queue_timeout/queue_cancelled/idempotency_conflict/idempotency_in_progress、服务端
  `waitedSeconds` 计入等待提示；`lease run` 请求体带 `waitSeconds`、每次生成幂等键/可选
  `--idempotency-key`、更新帮助与错误处理；`skills/mempilot/SKILL.md` 同步。
- **T04**：新增 `LeaseQueueTests`（策略/状态机/超时/取消/失败/队满/让位/最近记录/幂等）、
  `LeaseApiQueueTests`（长轮询授予、排队超时、DELETE 取消、断连取消、优先级+不可让位派发、让位只读、
  幂等 body/头/冲突/终态/排队重放、429 队满、腾挪失败释放 key、status/queue 形状）、`LeasesPageTests`
  （空态/活跃行/排队选中保持与取消/最近记录/让位建议）；扩展 `AutoLeaseCoordinatorTests`（排队让位）、
  `McpServerTests`（wait/idempotency 透传 + 新错误）、`LeaseRunOptionTests`（幂等键解析）、
  `UiStructureTests`（`leases` 页签/只读守卫/空态绑定/路由）；6 条注毒
  （`lease-queue-priority-order`、`lease-queue-timeout`、`lease-queue-cancel`、`lease-idempotency-replay`、
  `lease-mcp-wait-forward`、`leases-xaml-queue-binding`）登记并验证 killed。
- **T05**：App/Node csproj → 0.92.0；i18n 1349 → 1407 键（ja/ko/de/ru 3.1%）；`LEASE-API.md`（队列/幂等/
  新端点/语义）、`ARCHITECTURE.md`（15 可见页 + Lease 行）、`I18N.md`/`ROADMAP` 键数、`CHANGELOG [0.92.0]`、
  `README`/`README-zh`、`skills/mempilot/SKILL.md`、`RELEASE-READINESS` 标题、`PLAN` 状态更新；全量测试
  2112 通过；截图与发布回执见下方发布记录。
- **偏差/发现**：`Preemptible` 此前只存不消费（与 CHANGELOG 0.62「用于建议」不符）→ 本版接入队列排序与
  只读让位建议，未放宽"不自动释放活跃租约/不自动处置进程"边界；`LeaseManager.BeginIdempotent` 先
  `CheckExpirations`，避免重放读到"过期仍 active"的快照；`LeaseHttp` 默认单次请求超时改由 CTS 控制以支持
  0–600s 长轮询。
- **截图后修正**（2026-12-25）：`/api/queue` 与租约页「当前腾挪」改用 `LeaseManager.CurrentReserving`，
  只报告 `state=reserving` 的租约（不再把活跃租约当 holder 展示）；租约页三表列宽与空态遮罩按 zh/en
  实拍重调（ID 92 / Requester `*` / Project 110 / Priority 58 / Memory 162 / Expires 134 等；空态文案下移到
  表头下 `MinHeight=78`）；摘要文案改紧凑（`1.6/8.0 GB（缺口 6.4）` / `1.6/8.0 GB (-6.4)`、到期
  `HH:mm:ss (Ns)`）、英文 `Common_ListSeparator` 改 `, ` 且让位建议拼接补足分隔空格。
- **发布**（2026-12-25）：commit `0c95a65`（含 `56a3a1f` 功能提交 + `0c95a65` 列宽/空态/holder 语义与文案/截图修正），
  tag `v0.92.0` 指向 `0c95a65`；证据 `EV-20261225-002`（2112 tests，绑定 `0c95a65`，工作树干净）；
  审批 `AR-20261225-0003-710f`（看板「通过并执行」由负责人点击）→ job `J-20261225-000201-3a7f` succeeded（exit 0，
  约 339 s）；CI `51779655759` success；release workflow `51780201713` success；winget workflow `51780515354` success；
  `verify-release.ps1 -Version v0.92.0` → `RELEASE VERIFIED (version)`；`check-version-identity.ps1 -RequireRelease` 通过；
  manifest `0.92.0` 四件套 + scoop 更新并通过 `check-winget-manifest.ps1 -Version v0.92.0`；本机替换 0.92.0
  （备份 `MemPilot.exe.0.91.0.bak`，sha256 `ffe6e8b7…afdf16a` 与 release 一致，`ProductVersion=0.92.0+0c95a65…`，
  `--minimized` 运行中）；截图 zh/en 新增 `leases-active / leases-queue` 并重拍 `home / processes`；回执见 §30。
