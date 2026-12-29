# 租约 API 参考

MemPilot 的租约（Lease）让 AI 任务在加载模型前**申请**可用内存、结束后**归还**——
返回的是实测达成量而非承诺量。默认关闭：设置 →「租约 API」勾选启用。

- 只绑定 `127.0.0.1`，不监听外网
- 租约 TTL 范围 30–86400 秒（默认 3600）；**TTL 到期立即归还并恢复挂起进程**（任务可能跑得比预期久时
  应在到期前调 `POST /api/lease/{id}/renew`；续期不会重新执行腾挪，也不会重置守护告警）
- 认证：`Authorization: Bearer <token>`；令牌在设置页显示/重新生成，
  落盘 `%APPDATA%\MemPilot\lease-token.txt`（同用户可读的边界，详见 SECURITY.md）
- **多活跃租约**（v0.60.0）：多个项目可同时持有租约；同一时刻只有一个腾挪（relief）在执行。
  多租约**不叠加保证**：每个租约返回的是实测达成量，总可用内存共享。
- **服务端队列与幂等**（v0.92.0）：`POST /api/lease` 带 `waitSeconds` 时在服务端排队（`queued → reserving → active`），
  支持等待/超时/取消/断连取消与 `Idempotency-Key`；`GET /api/queue` 只读查看队列/让位建议/最近记录，
  `DELETE /api/queue/{id}` 取消排队项。`waitSeconds=0`（默认）保持旧的 `409 lease_active` 即时返回。
- **硬保障与证据**（v0.93.0）：可选 `planId` 串联 `/api/plan → 申请实测 → 归还 → 恢复`；响应带结构化 `relief`、
  `plan`、`budget`、`restoreSummary` 与 `verdict`；失败腾挪回滚并返回 `leaseId/rolledBack`；挂起进程已退出
  视为中性；项目/应用预算在服务端准入（`409 lease_budget_exceeded`）；终态证据落盘 `lease-ledger.jsonl`，
  可经 `GET /api/leases/ledger`、`GET /api/lease/{id}/evidence`、`mempilot lease export` 读取。
- 全部响应 JSON camelCase；连接 `Connection: close`

## 语义边界：整机水位、净变化、短缺与快照时间（v0.69.0）

读任何数字前先对齐这四个词：

| 概念 | 字段/含义 | 不要误解成 |
|---|---|---|
| **整机水位** | `availableGb` / `beforeAvailableGb` / `afterAvailableGb` —— 全机可用物理内存的实测水位 | 不是给本任务的独占分配 |
| **净变化** | `afterAvailableGb - beforeAvailableGb`（可正可负；负值**不会**被截成 0） | 不是"承诺释放量" |
| **短缺** | `shortfallGb = max(0, targetAvailableGb - achievedAvailableGb)` | 不是"后续会补上" |
| **快照时间** | `snapshotAgeSeconds`（`-1` = 还没有进程快照）、`samplingWarm` | `false`/过旧时不要据此下结论 |

- **多任务不能累加承诺**：多个活跃租约各自返回实测达成量，它们共享同一整机内存；
  `targetAvailableGb` 相加没有意义，也不会互相预留。`/api/leases` 的排序只影响展示与建议，
  不影响保护（保护是所有租约根进程子树的**并集**）。
- **`projectedAvailableGb` 与 `projectionBasis`**：`current-only` 是当前水位（下界）；
  `hard-upper-bound` 是"当前 + 计划挂起进程的私有提交"的**上界估计**，属于高级信息，
  只用于判断"上限够不够"。它与 `currentAvailableGb` / `beforeAvailableGb` 这类实测水位
  不是一个字段，不要把上界写进 `observed`/`current` 的位置。
- **保护依据**（`protection`，v0.69.0）：`/api/plan` 响应新增匿名数组，每条包含
  `leaseId` / `requesterPid` / `state` / `protectedCount` / `priority`，不含进程名或路径。
  `state` 取值：`verified-root`（根 PID+启动时间均匹配）、`unverified-root`（旧租约无启动时间）、
  `root-exited`、`pid-reused`（PID 被新进程复用，不保护新身份）、`no-root`（无根自动会话，
  **绝不按项目名匹配同名进程**）。无法确认根身份或快照过旧时，租约只观察、不触发腾挪。

## 端点

### GET /api/status

```json
{
  "version": "<current>",
  "availableGb": 16.03, "totalGb": 31.69,
  "commitFreePct": 62.6,
  "leaseActive": false,
  "capabilities": ["lease", "lease.renew", "lease.multi", "lease.priority", "lease.project", "lease.queue", "lease.idempotency", "lease.budget", "lease.evidence", "lease.ledger", "lease.events", "lease.sse", "lease.schema", "lease.task-schema", "lease.plan", "lease.plan-link", "lease.domains", "lease.resources", "lease.service", "resources"],
  "limits": { "minTargetGb": 0.5, "maxTtlSeconds": 86400, "maxSuspendCount": 8, "maxQueueWaitSeconds": 600, "maxQueueLength": 32, "ledgerMaxEntries": 1000, "ledgerRetentionDays": 30, "eventsMaxEntries": 2000, "eventsRetentionDays": 7, "maxEventWaitSeconds": 30, "maxEventLimit": 500, "maxSseConnections": 8, "maxEventWaiters": 16 },
  "schemaVersion": 1,
  "nodeId": "<machine>",
  "eventsLatestCursor": "evt-000000000000",
  "sseConnections": 0,
  "queueLength": 0,
  "ledgerEntries": 0,
  "leases": [],
  "lease": null
}
```

`lease.plan-link` 只在预演能力可用（宿主接入了 `planExecutor`）时出现；`lease.budget` / `lease.evidence` /
`lease.ledger` 为 v0.93.0 新增；`lease.events` / `lease.sse` / `lease.schema` / `lease.task-schema` 为 v0.94.0 新增；
`ledgerEntries` 为账本当前条数（内存缓存，未知/无账本时 0）；`schemaVersion` / `nodeId` /
`eventsLatestCursor` / `sseConnections` 为 v0.94.0 新增；v0.99.0 新增 `lease.domains` / `lease.resources` /
`lease.service`，宿主接入影子租约时增 `lease.shadows`；v0.100.0 宿主接入三域资源治理 provider 时增
`resources`（未接线不出现，接口返回 503，见 `GET /api/resources`）。

`leases` 是全部活跃租约（按优先级降序）；`lease`/`leaseActive` 保留给旧客户端，
其中 `lease` 是**最高优先级**那个，**不保证是你自己的**。多租约客户端请读 `leases`。

`capabilities` 是能力发现（v0.23.0）：先看它再决定调什么，避免"试了才知道不支持"。
`limits` 里的 `maxSuspendCount` 与调度器同一个常量（`LeaseHardPlanner.MaxSuspendCount`），不会漂移。

### POST /api/plan

**零动作预演**（v0.23.0）：问"能不能拿到 N GB"，但不碰任何进程。

请求体同 `POST /api/lease`（`targetAvailableGb` 必填，`policy` / `requester` / `requesterPid` 可选）。

响应（200）：

| 字段 | 说明 |
|---|---|
| `currentAvailableGb` | 实时可用内存（不是快照） |
| `projectedAvailableGb` | 预计能达到的可用量，口径见 `projectionBasis` |
| `projectionBasis` | `current-only`（不动任何进程就有这么多，是下界）或 `hard-upper-bound`（当前 + 将要挂起的私有提交合计，是上界，实际释放 ≤ 此值） |
| `feasible` | `projected >= target` |
| `shortfallGb` | 与目标的缺口 |
| `wouldSuspend` | hard 策略下**将会**挂起的进程（`pid` / `name` / `privateBytes`），最多 `maxSuspendCount` 个 |
| `excluded` | 被安全边界挡住的进程统计：`total` + `byReason`（`caller`/`protected`/`category`/`workload`/`inUse`/`self`/`invalid`） |
| `denied` | 被排除的进程统计：`total`（进程数）+ `names`（去重后的进程名）+ `defaultCount`（内置名单命中）+ `callerCount`（你的 `denyNames` 命中）。与 `excluded` 刻意分开：`excluded` 是"安全边界不让动"，`denied` 是"别动"——混在一起会让调用方误以为这些进程有风险。**调用方不传 `denyNames` 时 `defaultCount` 也可能非零**，这是内置的网络基础设施保护（见下） |
| `snapshotAgeSeconds` | 进程快照年龄；**-1 = 还没有快照**（刚启动）。plan 基于上一次 tick 的列表，不是实时枚举 |
| `samplingWarm` | CPU/IO 采样是否已预热（前两次枚举没有基线，会把大量进程算成"忙"）。**`false` 时应稍后重试**，不要据此判断机器没余量 |
| `protection` | 匿名保护依据数组（v0.69.0）：`leaseId` / `requesterPid` / `state` / `protectedCount` / `priority`；详见上文「语义边界」 |
| `planId` | v0.93.0：本次预演的关联 id（12 位）；可传给 `POST /api/lease` 把 plan 写入租约证据链。内存保留 10 分钟，重启清空 |
| `generatedUtc` | v0.93.0：预演生成时间（UTC） |
| `budget` | v0.93.0：预算评估（无项目/应用预算时为 `null`）；结构见「项目/应用级租约预算」 |
| `taskId` | v0.94.0：可选任务 id（trim 后 ≤64 字符）——进入租约/事件/证据/账本；不参与请求指纹 |

```json
{
  "targetAvailableGb": 28, "currentAvailableGb": 16.03,
  "projectedAvailableGb": 17.9, "shortfallGb": 10.1, "feasible": false,
  "policy": "hard", "projectionBasis": "hard-upper-bound", "snapshotAgeSeconds": 14.3,
  "wouldSuspend": [{ "pid": 8200, "name": "Weixin", "privateBytes": 458797056 }],
  "excluded": { "total": 278, "byReason": { "protected": 247, "category": 29, "self": 1, "inUse": 1 } }
}
```

**怎么读 `excluded`**：它把"L4 永不自动 / Unknown 永不自动"从 README 里的一句话变成数字。
`byReason.category` 包含 Unknown、系统、驱动、安全软件、反作弊、游戏、容器宿主——这些进程
在任何策略下都不会被处置。调用方据此判断"我的余量来自哪里、代价是什么"。

**注意**：soft 策略的 `projectedAvailableGb` 只报下界（清备用列表/压缩工作集的实际收益无法预测），
所以 `feasible: false` 不代表 soft 申请一定失败。要看"刚性可行性"请用 `policy: "hard"`。

错误：`401` · `400` · **`503` `{"error":"plan_unavailable"}`**（宿主没接入预演能力——
老实说"不支持"，而不是返回一个全 0 的假 plan）。

plan 不写 `Kind=Lease`，只写 `Kind=LeasePlan`（同一 requester/目标/策略 30 秒去重），
且**不占用**决策日志的重要记录配额。

### POST /api/lease

请求体：

| 字段 | 类型 | 说明 |
|---|---|---|
| `targetAvailableGb` | number | 任务需要的可用内存（GB） |
| `ttlSeconds` | int | 最长占用（30–86400，到期自动归还） |
| `requester` | string | 调用方标识（写入决策日志，便于追查） |
| `policy` | string | `soft`（默认）或 `hard` |
| `requesterPid` | int | 可选，**建议总是传**。调用方 PID——该进程及其子树永不进入处置候选（v0.23.0）。worker 常是"无窗口 + 空闲"，正是 hard 策略的挂起画像；不传就可能把自己挂起。0 = 未指定（旧行为） |
| `denyNames` | string[] | 可选。调用方点名不想被处置的进程名（**精确名、忽略大小写、自动去空格**）。典型用法：plan 告诉你"会挂起 Weixin"，你传 `["Weixin"]` 再 plan 一次，看换成了谁。它只**缩小**候选集，永远不会扩大 |
| `priority` | int | 可选（v0.60.0），0–100，默认 50。只影响列表排序、队列派发顺序与"谁该让出"的建议，**不改变达成量** |
| `project` | string | 可选（v0.60.0），项目名（≤64 字符）。自家程序声明归属，第三方程序由项目账本推断 |
| `preemptible` | bool | 可选（v0.60.0），默认 true。记录"资源紧张时是否愿意让位"；v0.92.0 起参与队列排序（同优先级不可让位优先）与只读让位建议；**绝不自动释放任何活跃租约** |
| `waitSeconds` | int | 可选（v0.92.0），0–600，默认 0。`0` = 立即返回（槽被占 → 旧 `409 lease_active`）；`>0` = 排服务端队列，保持连接等到授予/超时/取消 |
| `idempotencyKey` | string | 可选（v0.92.0），≤128 字符；也可用 `Idempotency-Key` 请求头（两者同时给必须一致）。同 key 同请求重放同一租约（响应带 `idempotentReplay:true`）；同 key 不同请求 → `409 idempotency_conflict` |
| `planId` | string | 可选（v0.93.0），来自 `POST /api/plan` 的 `planId`。要求请求指纹（目标/TTL/策略/requester/pid/priority/project/preemptible/denyNames，不含 wait/idempotency/planId/taskId）与预演一致；未知/过期 → `400 plan_not_found`，不一致 → `400 plan_mismatch`（均不占幂等键）。匹配写入租约 `plan{planId,status:"matched",...}` |
| `taskId` | string | 可选（v0.94.0），任务 id（trim 后 ≤64 字符）。进入租约响应、事件流、证据与账本；不参与请求指纹 |

响应（200）：

| 字段 | 说明 |
|---|---|
| `id` | 租约 ID（归还时用） |
| `beforeAvailableGb` / `afterAvailableGb` | 动作前后实测可用 |
| `achievedAvailableGb` | **实测达成量**——低于目标时任务方应自行决定是否继续 |
| `shortfallGb` | 与目标的缺口（达标为 0） |
| `suspended` | hard 策略挂起的进程数组（每个含 `restored` 与 v0.93.0 `outcome`: `pending/restored/exited/failed`，以及说明 `restoreNote`）；`exited` 为中性（不算恢复失败） |
| `policy` | 生效策略 |
| `relief` | 动作明细（人类可读 `details` + 计数 + v0.93.0 结构化字段，见「结构化 relief」） |
| `waitedSeconds` | 服务端排队等待秒数（直接授予为 0） |
| `idempotentReplay` | `true` = 本次响应是幂等重放（返回原租约当前/终态快照，不重新腾挪） |
| `plan` | v0.93.0：关联的预演（无 planId 时为 `null`）或 `{planId,status:"matched",feasible,projectedAvailableGb,shortfallGb,projectionBasis,wouldSuspendCount,excludedTotal,generatedUtc}` |
| `budget` | v0.93.0：本次请求的预算作用域快照（无预算为 `null`） |
| `verdict` | v0.93.0：`active`（进行中）/ `verified` / `shortfall` / `observed_only` / `restore_incomplete` / `failed` 等；终态优先级见「验证链」 |
| `restoreSummary` | v0.93.0：`{total,restored,exited,failed,pending,verdict}`（`verdict`: `not-required/ok/incomplete/pending`） |
| `taskId` | v0.94.0：任务 id（未提供为 `null`） |

错误：`401` 令牌错误 · `400` JSON 无效/字段非法/幂等键超长或 body 与头不一致/`plan_not_found`/`plan_mismatch` ·
`409` 见下（含 `lease_budget_exceeded`）· `429` 队列已满（`{"error":"queue_full","queueLength":32,"retryAfterSeconds":5}`）·
`500` 腾挪失败（`{"error":"relief_failed","detail":...,"leaseId":...,"rolledBack":{"restored":N,"failed":M}}`；
执行器异常时可能无 `rolledBack`；占位丢失为 `reservation_lost` + `restored/restoreFailed`）。

`waitSeconds=0`（默认）且腾挪槽被占时返回旧的 `409 lease_active`——它告诉等待方"谁在执行腾挪、还剩多久、该等多久"：

```json
{
  "error": "lease_active",
  "holder": {
    "requester": "comfyui-job-42",
    "expiresUtc": "2026-11-26T12:34:56Z",
    "remainingSeconds": 92.4,
    "achievedAvailableGb": 18.5
  },
  "retryAfterSeconds": 10
}
```

`retryAfterSeconds` 取"剩余时间的 1/4"并封顶 10 秒——不是"还剩多久就等多久"，
因为持有方**随时可能提前归还**。旧客户端可以继续用 409 退避重试；新客户端直接传 `waitSeconds` 即可让服务端排队
（MCP `mem_lease` 与 `mempilot lease run --wait` 已把 `waitSeconds` 放进请求体，旧服务端会忽略该字段并回退到客户端重试）。

### 服务端队列（v0.92.0）

状态机：`queued`（等待中）→ `reserving`（已取得腾挪槽，执行清理/压缩/挂起）→ `active`（已授予）；
终态：`released` / `expired` / `cancelled` / `timed_out` / `failed`。

- **入队与等待**：`POST /api/lease` 带 `waitSeconds`（0–600，钳制）时，若腾挪槽被占或已有排队项，请求进入
  服务端队列并保持连接；授予 → `200`（含 `waitedSeconds`）；超时 → `409`
  `{"error":"queue_timeout","queueId":...,"waitedSeconds":...,"queueTimeoutSeconds":...,"holder":{...},"retryAfterSeconds":5}`；
  被取消 → `409 {"error":"queue_cancelled","queueId":...,"waitedSeconds":...}`；腾挪失败 → `500 relief_failed`。
- **排序**：`priority` 降序 → 同优先级 `preemptible=false` 优先 → 入队时间升序（FIFO）。排队公平：
  队列里有未超时等待项时，`waitSeconds=0` 的新请求不会插队（返回 409），自动预留也会跳过（低优先级可让位）。
- **让位建议（只读）**：`GET /api/queue` 的 `yieldSuggestions` 列出 `priority` 低于队首、`preemptible=true` 的活跃租约。
  **绝不自动释放或抢占任何活跃租约**；是否让位仍由调用方/用户决定。
- **取消**：`DELETE /api/queue/{id}` 取消排队项；客户端断开连接也会自动取消（不会留下"授予了但没人要"的僵尸租约）。
- **队列上限**：32 条（`limits.maxQueueLength`）；连接上限 64，排队的长连接不会占满 `/api/queue` 等普通请求的槽位。
- **超时/失败不占用幂等键**（见下）；最近 20 条终态记录在 `GET /api/queue` 的 `recent` 中（内存环形，重启清空）。

### 幂等键（v0.92.0）

- 位置：body `idempotencyKey` 或请求头 `Idempotency-Key`（同时给出必须一致，否则 400 `idempotency_key_mismatch`）；
  trim 后 ≤128 字符（超长 400 `idempotency_key_too_long`）。比较区分大小写。
- 指纹：目标 GB / TTL / 策略 / requester / requesterPid / priority / project / preemptible / denyNames（排序去重）；
  **不包含 `waitSeconds`**（同一请求换个等待时长仍是同一请求）。
- 同 key 同指纹：返回原租约的当前或终态快照，`idempotentReplay:true`（不重新腾挪、不新建）；
  若原请求仍在排队/腾挪，带 `waitSeconds>0` 的重放会等待同一结果。
- 同 key 不同指纹：`409 {"error":"idempotency_conflict"}`。
- 失败（超时/取消/腾挪失败）**不占用 key**——可用同 key 重试；成功租约的记录在内存保留 24 小时（上限 1024 条，淘汰最旧）。
- 幂等表与最近队列记录只存在内存（与租约账本一致，重启清空）；不落盘。

### GET /api/queue（v0.92.0）

只读查看队列、当前腾挪 holder、让位建议与最近 20 条排队记录（不写决策日志、不改账本）：

```json
{
  "entries": [
    { "position": 1, "id": "a1b2c3d4e5f6", "state": "queued", "requester": "comfyui-job-43",
      "project": "videoai", "priority": 80, "preemptible": false, "policy": "hard",
      "targetAvailableGb": 16, "enqueuedUtc": "2026-12-25T12:00:00Z",
      "deadlineUtc": "2026-12-25T12:01:00Z", "timeoutSeconds": 60, "waitedSeconds": 4.2 }
  ],
  "holder": { "requester": "comfyui-job-42", "state": "reserving", "priority": 50,
              "project": "videoai", "expiresUtc": "2026-12-25T13:00:00Z",
              "remainingSeconds": 3595.8, "achievedAvailableGb": 0 },
  "yieldSuggestions": [
    { "leaseId": "fedcba987654", "requester": "auto:ai-session", "project": "auto:ai-session",
      "priority": 20, "preemptible": true, "state": "active",
      "achievedAvailableGb": 8.1, "expiresUtc": "2026-12-26T00:00:00Z" }
  ],
  "recent": [
    { "id": "001122334455", "state": "granted", "requester": "comfyui-job-41", "project": null,
      "priority": 50, "preemptible": true, "policy": "soft", "targetAvailableGb": 8,
      "enqueuedUtc": "2026-12-25T11:59:00Z", "resolvedUtc": "2026-12-25T11:59:03Z",
      "waitedSeconds": 3.0, "leaseId": "001122334455" }
  ],
  "limits": { "maxWaitSeconds": 600, "maxQueueLength": 32 },
  "generatedUtc": "2026-12-25T12:00:05Z"
}
```

`recent[].state` ∈ `granted` / `timed_out` / `cancelled` / `failed`；`leaseId` 仅在 `granted` 时非空。

### DELETE /api/queue/{id}（v0.92.0）

取消排队项（只影响尚未开始腾挪的 `queued` 项；活跃租约请走 `DELETE /api/lease/{id}`）。
返回 200 取消后的条目（`state:"cancelled"`）；不存在或不是排队项 → `404 {"error":"not_found_or_not_queued"}`。
正在等待该排队项的 `POST /api/lease` 会收到 `409 {"error":"queue_cancelled",...}`。如果客户端直接断开连接，
服务端同样会自动取消该排队项。

### 硬保障与证据（v0.93.0）

#### 验证链与结论（verdict）

一条租约的证据链：**预演（可选）→ 申请与实测 → 归还/过期 → 恢复**。

- `verdict` 终态优先级：`failed` > `restore_incomplete` > `observed_only` > `shortfall` > `verified`；
  活跃/排队/占位分别返回 `active` / `queued` / `reserving`。
  - `observed_only`：识别不到可信根身份/快照不可用或过旧，只观察不腾挪（见 `relief.observeReason`）；
  - `shortfall`：`achievedAvailableGb` 低于 `targetAvailableGb` 超过 0.05 GB 容差；
  - `restore_incomplete`：挂起进程恢复失败（或终态下仍未恢复）；**`exited`（进程已退出，无需恢复）是中性结果**，
    不算失败；`restoreSummary.verdict` 为 `not-required/ok/incomplete/pending`。
- 归还/过期时先同步恢复挂起进程、刷新幂等终态快照，再写账本条目并发事件——幂等重放与证据都能看到恢复结果。

#### 结构化 `relief`

`LeaseInfo.relief` 保留原有计数与 `details`，v0.93.0 追加：

| 字段 | 说明 |
|---|---|
| `action` | `full`（执行了腾挪）/ `observe-only`（仅观察）/ `failed`（失败并回滚） |
| `observeReason` | 仅观察原因（`snapshot-stale` / `root-exited` / `no-trusted-root` 等） |
| `error` | 失败原因（`action=failed` 时） |
| `rollbackRestored` / `rollbackFailed` | 失败时同步回滚的挂起进程数（成功/失败） |
| `trimAttempted` / `trimFreedBytes` / `trimSignedFreedBytes` | 压缩尝试数、释放字节（有符号） |
| `suspendCandidates` / `suspendBytes` | 可挂起候选数、实际挂起进程私有字节合计 |

#### 项目/应用级租约预算（v0.93.0）

- 解析：项目预算 = 策略规则 `TargetKind=project` 的 `BudgetMb`，没有则回退外部项目清单 `memoryBudgetMb`；
  应用预算 = `requesterPid` 对应进程映像命中 `path > directory > name` 策略规则且 `BudgetMb > 0`。
  两者都配置时**都检查**；无预算不设门槛（行为不变）。
- 准入：`TryReserve`/`TryEnqueue` 在锁内计算同一作用域下 live 租约（`active/reserving/queued` 未过期）
  `targetAvailableGb` 合计 + 本次目标；超限不占位、不入队、不锁幂等键，返回：
  `409 {"error":"lease_budget_exceeded","detail":"...","scopes":[{"kind":"project","target":"videoai","budgetMb":8192,"committedBeforeGb":6,"requestedGb":4,"committedAfterGb":10,"availableBeforeGb":2,"remainingAfterGb":0,"exceeded":true}],"retryAfterSeconds":5}`。
- `POST /api/plan` 的 `budget` 同样是 `{scopes:[...],exceeded}` 投影（不拒绝预演）。

#### planId 关联

- `POST /api/plan` 返回 `planId` + `generatedUtc`（内存最近计划保留 10 分钟，重启清空）；
- `POST /api/lease` 携带 `planId`：未知/过期 → `400 {"error":"plan_not_found","planId":...}`；
  请求指纹不一致 → `400 {"error":"plan_mismatch","planId":...}`；匹配后租约 `plan.status="matched"`，
  该 plan 摘要写入账本与详情视图。`planId` 不参与请求指纹。

#### 失败/回滚/过期语义与审计

- 腾挪执行器未预期异常：同步回滚本次已挂起进程；服务端返回 `500 {"error":"relief_failed","detail":...,"leaseId":...}`
  （若能拿到失败结果则带 `rolledBack:{restored,failed}`）；占位/租约记失败账本条目；幂等键释放；
- 占位在腾挪期间丢失：恢复本次孤儿挂起并返回 `500 {"error":"reservation_lost","leaseId":...,"restored":N,"restoreFailed":M}`；
- TTL 过期：立即恢复挂起进程，写 `expired` 账本条目；恢复失败 → `verdict:"restore_incomplete"`，决策日志记
  `lease.restore_incomplete`；失败腾挪决策日志记 `lease.failed`；
- 排队超时/取消/失败：写 `kind:"queue"` 账本条目（`timed_out/cancelled/failed`），不占幂等键。

#### 租约账本与证据端点（v0.93.0）

- 持久化：`%APPDATA%\MemPilot\lease-ledger.jsonl`（首次终态事件才创建；最多 1000 条、保留 30 天；
  坏行容忍；写失败 fail-soft）。条目含 `schemaVersion`、`kind`（`lease`/`queue`）、`outcome`、`verdict`、
  请求方/项目/优先级、目标/实测/缺口、时间与等待/续期、`plan`、`budget`、`relief`、`suspended[].outcome`、
  `restore`、`endReason/detail`、`recordedUtc`。
- `GET /api/leases/ledger?limit=N`（默认 100，钳制 1..1000）→
  `{"schemaVersion":1,"generatedUtc":...,"total":N,"entries":[...]}`（`entries` 新→旧；只读，不写决策日志）。
- `GET /api/lease/{id}/evidence` → 该 id 的活跃/排队实时证据，或账本中该 id 的终态条目；未知 → `404 {"error":"not_found"}`。
- 离线导出：`mempilot lease export [--out <path>] [--format json|csv] [--limit N] [--data-dir <path>]`
  （只读 `lease-ledger.jsonl`；默认 JSON 打印到 stdout；CSV 带 BOM，固定列头；不创建数据目录）。
- 离线周报（v0.102.0）：`mempilot lease report [--days N] [--json] [--data-dir <path>]`（只读
  `lease-ledger.jsonl` + `lease-events.jsonl`，默认近 7 天；汇总 outcome/verdict/policy、短缺/等待/续期、
  挂起/恢复、影子登记/清除/当前未清除、项目与发起方分布；`--json` 机器可读；不创建数据目录）。

#### 事件流与统一 schema（v0.94.0）

生命周期事件覆盖：`lease.queued` / `lease.promoted` / `lease.started` / `lease.renewed` /
`lease.released` / `lease.expired` / `lease.failed` / `lease.restore_incomplete` /
`lease.guard_alert` / `lease.queued_timeout` / `lease.queued_cancelled` / `lease.queued_failed` /
`lease.budget_rejected` / `shadow.registered` / `shadow.exceeded` / `shadow.cleared`
（16 类；字段与语义见 [`EVENTS.md`](EVENTS.md)）。

- 持久化：`%APPDATA%\MemPilot\lease-events.jsonl`（首次事件才创建；最多 **2000 条**、保留 **7 天**；
  坏行容忍、写失败 fail-soft；`seq` 单调递增，重启接续；游标 `evt-NNNNNNNNNNNN`）。
- `GET /api/events?after=<cursor>&limit=N&types=a,b&waitSeconds=W`：
  - 不带 `after` → 返回最近 `limit` 条（时间升序），`cursor`/`latestCursor` 指向最新；
  - 带 `after` → 只返回 `seq > after` 的事件；`limit` 默认 100、钳制 1..500；`types` 逗号分隔过滤；
  - `waitSeconds` 0..30 长轮询：有新事件立即返回，超时返回空列表且 `cursor` 保持；并发等待上限 16
    （满时立即返回，不占住连接槽）；
  - 游标格式错误 → `400 {"error":"bad_cursor"}`；游标早于保留窗口 → `410 {"error":"cursor_expired","earliestCursor":...,"latestCursor":...}`；
  - 响应：`{"schemaVersion":1,"generatedUtc":...,"cursor":...,"latestCursor":...,"earliestCursor":...,"events":[...]}`。
- `GET /api/events/stream?after=<cursor>&types=a,b`（SSE）：
  - `Content-Type: text/event-stream`，每条事件 `id: <cursor>` / `event: <type>` / `data: <json>`；
  - `Last-Event-ID` 请求头优先于 `after`；都缺省时从当前最新开始（不重放历史）；带游标则先回放遗漏事件；
  - 每 15 秒 `: ping` 心跳；单连接最长 10 分钟；独立订阅上限 8（不占 64 普通连接槽），超出 →
    `503 {"error":"sse_busy","maxSseConnections":8}`；
  - 鉴权失败 `401`（普通 JSON）；坏游标 `400 bad_cursor`；游标过期 `410 cursor_expired`。
- `GET /api/schema`：返回 `schemaVersion:1`、`node{id,hostName,version}`、`kinds:[task,lease,resource]`、
  `eventTypes`、`cursorFormat`、`fields`、`endpoints`（见 [`UNIFIED-SCHEMA.md`](UNIFIED-SCHEMA.md)）。
- 预算拒绝（409）同时写入 `lease.budget_rejected` 事件（实体 `{kind:"task", id: taskId|requester}`，带
  `budget` 评估快照；不创建租约、不写账本）。
- 无事件存储（宿主未接入）时 `/api/events` 与 `/api/events/stream` 返回 `503 {"error":"events_unavailable"}`，
  不返回假结果。
- 生命周期通知：`lease.failed` 与 `lease.restore_incomplete` 额外触发托盘气泡（不抢主页横幅）；排队类事件只写
  决策日志/事件流；`/api/events` 与 SSE 是给 agent/脚本的机器通知。

#### 三域与多维准入（v0.99.0）

- **三域**：`LeaseRequest`/`LeaseInfo`/事件/证据/账本/统一 schema/影子租约均带
  `domain ∈ {system, third_party, project}`，缺省 `project`（旧客户端兼容）；非法值 `400 {"error":"invalid_domain"}`。
- **多维请求字段**（`POST /api/lease`、`POST /api/plan` 共用纯函数 `LeaseResourceAdmission`）：
  `cpuPercent`（1–100）、`gpuVramMb`（>0）、`gpuMode`（`shared` 默认 / `exclusive`）、`gpuIndex`（≥0）、
  `maxMemoryMb`（>0，JobObject 硬限提示）、`autoRenew`（bool）、`service`（bool）。
  校验失败返回 `400`：`invalid_cpu_percent` / `invalid_gpu_vram_mb` / `invalid_gpu_mode` /
  `invalid_gpu_index` / `invalid_max_memory_mb` / `gpu_vram_mb_required` / `service_requires_pid`。
- **CPU 准入**：在途（active/reserving/未超时 queued）租约 `cpuPercent` 承诺之和 ≤100；超限
  `409 {"error":"cpu_exceeded","admission":{...}}`。
- **GPU 准入**：宿主通过 GPU 探测提供适配器快照；探测不可用/用量不可读/多卡未指定索引/索引非法/
  容量不足均 fail-closed 拒绝（`gpu_unavailable` / `gpu_usage_unavailable` / `gpu_index_required` /
  `gpu_index_invalid` / `gpu_exceeded` / `gpu_exclusive_conflict`）。
  同项目共享按**项目 max** 计承诺（不是求和）；`exclusive` 跨项目互斥（同项目可共存）；
  容量公式 `used + committed + req ≤ total − 512 MiB reserve`。单卡请求自动解析 `gpuIndex=0`。
  锁内原子校验：`TryReserve` / `TryEnqueue` 立即评估，排队晋升 `TryPromoteQueued` 再复检
  （资源变化后不满足则排队项转 `failed`，`detail` 含 `admission_rejected: <code>`）。
- **`/api/plan`**：新增 `memoryFeasible`（内存预演原判）与 `admission`（`ok/code/detail/cpu/gpu`）；
  任一不满足时整体 `feasible=false`。
- **服务租约**：`service:true` 且 `requesterPid>0` 时直接创建 active 观察租约
  （`state:"active"`, `service:true`, `autoRenew:true`, `relief.action:"observe-only"`,
  `relief.observeReason:"service-attach"`），不占腾挪槽、**不计任务预算**、根进程存活期间过半 TTL
  自动续期，根退出/过期自动释放。宿主每 tick 维护（约 1 秒）。
- **`GET /api/shadows`**（v0.99.0）：未接线返回 `503 {"error":"shadows_unavailable"}`；接线后返回
  `{schemaVersion:1, generatedUtc, count, shadows:[...], yieldSuggestions:[...], limits}`。
  影子 id 形如 `shadow-<kind>-<target>`（kind=project/app），字段含
  `domain/budgetMb/workingSetBytes/privateBytes/gpuBytes/cpuPercent/processCount/
  memoryRatio/gpuRatio/ratio/overBudget/priority/advice/firstSeenUtc/lastSeenUtc`；
  `advice` 稳定码：`ok` / `watch` / `over-budget` / `unbudgeted`。
  `yieldSuggestions` 与 `/api/queue` 同口径（来自 `LeaseManager.YieldSuggestions`）。
- **准入拒绝的 `admission` 结构**：`ok`（bool）、`code`、`detail`、`cpu{requestedPercent,
  committedBeforePercent, committedAfterPercent, limitPercent, exceeded}`、`gpu{requestedMb, mode,
  gpuIndex, gpuName, totalMb, usedMb, reserveMb, capacityMb, freeMb, projectCommittedBeforeMb,
  projectCommittedAfterMb, committedBeforeMb, committedAfterMb, exceeded, reason}`。
- **鉴权/端点顺序**：`/api/shadows` 与其它端点一样要求 Bearer token（401 未授权）。

#### 三域资源治理与预检（v0.100.0）

- **`GET /api/resources`**：只读三域治理快照（schemaVersion 1，`method:"three-domain-v1"`），
  固定顺序 `domains:[system, third_party, project]`，字段含
  `nodeId/capturedUtc/totalPhysicalGb/availablePhysicalGb/commitFreePct/processCount/
  totalWorkingSetBytes/totalPrivateBytes/totalGpuBytes/totalCpuPercent/activeLeaseCount/
  shadowCount/domains/topObjects`（TopObjects 前 10，`key` 形如 `project:<id>`、`app:<family>`、
  `system:system`，含 `priority/activeLeaseCount/overBudget`）。不可用指标为 `null`（不伪造 0）。
  宿主未接线或 provider 返回 null/异常：`503 {"error":"resources_unavailable"}`；未授权 `401`。
  `/api/status` 只在接线后声明 `resources` 能力。归属口径见 `docs/RESOURCE-METHODOLOGY.md`。
- **压力动作与来源**：`PolicyRule.PressureAction ∈ {inherit, none, trim, suspend, close}`（默认
  `inherit`；`trim`=L1 压缩；`suspend`=L1+L2 可恢复；`close`=L1+L2+L3 必须显式配置；
  **L4 强杀永不自动**），`Source ∈ {manual, precheck, priority, import}`（默认 `manual`）。
  `DisposalGuard` 在自动路径偏好层执行动作矩阵；`ResourcePolicyReliefPlanner` 统一默认排除
  （系统域/Unknown/保护/前台/活跃租约根/发声；自有项目由 `DisposalGuard` 排除）、代理/VPN 默认
  不挂起/不关闭、app 规则优先于 project 规则，并供 `ResidentEngine.Pressure` 与
  `LeaseHardPlanner`/`LeasePlanner` 共用。策略仅可放宽到显式动作，不能越过硬不变式。
- **只读预检**：`mempilot resources precheck [--json] [--apply] [--source <file>] [--data-dir <dir>]`
  默认只输出报告、不写盘；只有 `--apply` 才新增缺失规则（`Mode=inherit`、`Source=precheck`），
  已有规则 `Action=keep` 不覆盖（详见下文 CLI 与 `RESOURCE-METHODOLOGY.md`）。
- **策略 CLI**：`mempilot policy set <path|directory|name|app|project> <target> [--mode ...]
  [--priority 0-100] [--budget-mb N|0] [--pressure-action inherit|none|trim|suspend|close]
  [--source manual|precheck|priority|import] [--note <text>] [--data-dir <dir>]` 与
  `mempilot policy list [--json]`；更新时未指定字段保留原值。

### GET /api/leases

全部活跃租约数组，按优先级降序（v0.60.0）。多租约客户端应读这个，而不是 `GET /api/lease`。

### GET /api/lease

返回**最高优先级**的活跃租约（无活跃租约返回 `404`）。兼容旧客户端——
它**不保证是你自己的租约**；不带 id 的归还/续期请先按 `requester` 在 `/api/leases` 里找到自己那条。

### DELETE /api/lease/{id}

归还。hard 策略挂起的进程**全部自动恢复**（响应里逐个带 `restored` / v0.93.0 `outcome` 标记与 `restoreNote`）；
TTL 到期同样自动归还并恢复。响应含 `verdict` / `restoreSummary` / `plan` / `budget` / 结构化 `relief`；
终态写入 `lease-ledger.jsonl`（`outcome:"released"`、`endReason:"released"`）。

### POST /api/lease/{id}/renew

续期（v0.23.0）。请求体：`{"ttlSeconds": 900}`（30–86400，缺省 3600）。

**为什么要有这个端点**：TTL 到期会**立即恢复所有挂起进程**——正好发生在长任务吃满内存、
最需要那块内存的时候。任务跑得比预期久时，续期比"重新申请"安全：重新申请要等旧租约过期
（这段时间内存已经被还回去了），而续期是连续的。

响应（200）：更新后的租约，`expiresUtc` 从**续期时刻**重新计算，并带上
`renewCount`（续期次数）与 `remainingSeconds`（剩余秒数）。

错误：`410 {"error":"expired"}` —— 租约已经过期，挂起进程**已被恢复**，
只能重新申请（这是与 404 的关键区别：`404` 是 id 不对，`410` 是它存在过但已经死了）。

续期不会重新执行腾挪（`beforeAvailableGb`/`achievedAvailableGb` 保持不变），
也**不会重置守护告警**——否则调用方可以用 renew 把"内存已被侵蚀"的真实告警刷掉。

## 内置排除名单：挂起即断网的那一类

`denyNames` 之外，还有一份**总是生效**的默认名单（精确名、忽略大小写）：

| 类别 | 名字 |
|---|---|
| 代理 / 分流内核 | `FlClashCore` `FlClash` `clash` `clash-meta` `mihomo` `verge-mihomo` `sing-box` `v2ray` `xray` `hysteria` `trojan` `naive` |
| VPN / 远程访问 | `tailscaled` `wireguard` `wg` `openvpn` `zerotier-one` `netbird` `cloudflared` |
| 虚拟网卡 / 桥接 | `wintun` `tap-windows` |

**为什么必须默认排除**：这些进程无窗口、空闲、体积够大，完美满足硬租约的挂起条件。
但挂起代理或 VPN 内核会切断**所有**网络——包括调用方自己调 LLM API 的连接。
调用方看到的是"请求超时"，只会去重试，永远不会想到是内存工具干的。

**为什么它不进安全边界**（`TrimSelection`）：安全边界回答"谁绝对不能动"（系统/安全/Unknown），
这份名单回答"默认别动谁"。前者不可配置，后者是默认偏好。实测里 `FlClashCore` 有连接在传数据时
本来就不满足"够闲"，名单只在它真正空闲时兜底——这是保险，不是限制。

名单必然不全（新代理工具层出不穷）。漏了只是回到旧行为，不会更糟；
调用方发现漏网时用 `denyNames` 补。

## 自动预留：AI 任务开始就申请（v0.25.0，默认关）

设置 →「租约 API」→「为 AI 任务自动预留内存」勾选后，检测到 AI 会话开始就申请一个
**soft** 租约（目标 GB 可配，TTL 12 小时），会话结束归还。

| 约束 | 值 | 理由 |
|---|---|---|
| 策略 | **只有 soft** | hard 会挂起进程；"自动挂起"超出"只观察不处置"的设计边界 |
| TTL | 12 小时，不自动续期 | 实测最长 AI 会话 212 分钟；自动续期只多一条要维护的路径 |
| requester | `auto:ai-session` | 固定低优先级（20）、可让位，与手动租约**共存**（v0.60.0 起不再互相挤掉） |
| 冲突 | 仅在"另一个腾挪正在进行"时跳过并记 `lease.auto_skipped` | relief 串行 |
| 检测延迟 | 约 2–2.5 分钟 | 5 个 30 秒样本里 ≥3 个；短脚本请用 `mempilot lease run` |

**已知取舍**：自动预留只能覆盖"长任务"，因为它依赖显存采样检测；3 分钟的脚本在检测到之前
就结束了。短任务的正解是让命令自己申请（CLI 形态，`mempilot lease run`）。

## 项目身份与项目预算（v0.72.0）

- **项目身份规范化**：外部项目清单（`docs/PROJECT-SOURCE.md`；默认
  `%APPDATA%\MemPilot\external-projects.json`，或设置里的 `ExternalProjectsPath`）里的 `id` 是项目 id 的
  权威来源。`POST /api/lease` 与 `POST /api/plan` 的 `project` 若命中清单 `id`（忽略大小写、去空白），
  服务端把它规范化为清单里的规范 `Id` 后再记账；未命中则保留原样（trim、≤64 字符，向后兼容）。
  `/api/status` 的 `capabilities` 在清单解析器可用时包含 `"lease.project-canonical"`。
- **`lease run --project` 的默认预算**：`mempilot lease run --project <id> -- <cmd>` 可以省略 `--gb`——
  用该项目的 `memoryBudgetMb / 1024`（下限 0.5 GB）；显式 `--gb` 始终优先。项目不在清单或无预算时
  退出码 `2` 并提示显式传 `--gb`。实际发请求前会把 `project` 本地规范化。
- **项目页**（GUI）按规范 `project id` 显示活跃租约（租约数、最近到期）。
- **服务端预算准入（v0.93.0）**：同一份项目预算（策略规则覆盖外部清单）现在也是租约准入门槛；
  应用级预算按申请方进程命中策略规则计算；超限返回 `409 lease_budget_exceeded`，详见「硬保障与证据 → 项目/应用级租约预算」。
- 保护范围不变：仍按 `requesterPid` 的进程子树；**不**因为 `project` 命中外部项目就额外保护或处置进程。

## 命令行包装器：`mempilot lease run`

`mempilot lease run --gb 16 [--ttl 3600] [--policy soft|hard] [--wait 0] [--idempotency-key <key>] [--dry-run] -- <command>`
`mempilot lease run --project <id> [--ttl 3600] ... -- <command>`（省略 `--gb`，用项目预算）

- **服务端排队（v0.92.0）**：`--wait <秒>`（0–600）与 `waitSeconds` 一起进请求体；新服务端排队/长轮询，
  旧服务端忽略该字段并回退到客户端 409 退避重试。`409 queue_timeout` 仍按冲突退出 `4` 并打印 holder。
- **幂等键（v0.92.0）**：每次运行自动生成一个幂等键（`cli-<16 hex>`）；可用 `--idempotency-key <key>` 覆盖
  （trim 后 1–128 字符）。重试同一 key + 同一请求返回同一租约而不是新建。
- **验证链（v0.93.0）**：申请前尽力调用 `/api/plan` 并把返回的 `planId` 带入 `POST /api/lease`（旧服务端忽略未知字段，
  不阻断）；`lease_budget_exceeded` 按冲突退出 `4` 并打印预算作用域。
- **短缺默认行为（兼容）**：`achieved < requested` 时只向 stderr 打印警告，**仍然继续运行子进程**
  （目前没有严格模式；`--auto-renew` 可在子进程存活期间按半 TTL 续期，其余场景不要只靠 `lease run` 当全程保护）；结果行/退出码的 `verdict`
  会如实反映 `shortfall` / `verified` / `restore_incomplete` 等。
- **三个独立状态与退出码**：子进程退出码原样透传（非零时不被清理结果覆盖）；子任务成功但
  **租约归还失败** → `5`；归还成功但 hard 挂起进程**恢复不完整** → `6`（`exited` 已退出不算不完整）；
  参数错误 `2`；API 不可用 `3`；冲突 `4`；Ctrl+C `130`。
- 每次结束都在 stderr 输出一行可机读结果，脚本无需解析人类文案：
  `[mempilot] result: {"childExit":0,"leaseRelease":"ok","restore":"ok","verdict":"verified"}`。
- `--dry-run` 只调 `/api/plan`（零动作），不申请租约、不启动子进程。
- **账本导出（v0.93.0）**：`mempilot lease export [--out <path>] [--format json|csv] [--limit N] [--data-dir <path>]`
  （只读 `lease-ledger.jsonl`；默认 JSON 到 stdout；CSV 带 BOM；退出码 0/1/2）。
- **多维资源与硬限（v0.99.0）**：`lease run` 新增 `--cpu-percent <1-100>`、`--gpu-vram-mb <MB>`、
  `--gpu-mode shared|exclusive`、`--gpu-index <n>`、`--max-memory-mb <MB>`、`--auto-renew`。
  硬限经 JobObject 的 `JOB_OBJECT_LIMIT_JOB_MEMORY` 与 CPU rate `ENABLE|HARD_CAP` 施加；设置或绑定失败时
  终止已启动子进程（或不起子进程）并退出 `7`（`E_LEASE_HARD_LIMIT`），结果行
  `{"childExit":null,"leaseRelease":"...","restore":"...","verdict":"...","hardLimit":"E_LEASE_HARD_LIMIT"}`。
  `--auto-renew` 在子进程存活期间按半 TTL 调 `POST /api/lease/{id}/renew`。准入拒绝（`cpu_exceeded`/`gpu_*`）
  按冲突退出 `4`。
- **`lease check`（v0.99.0）**：`mempilot lease check --gb <GB> [--cpu-percent N] [--gpu-vram-mb MB]
  [--gpu-mode shared|exclusive] [--gpu-index N] [--max-memory-mb N] [--project <id>] [--json]`：
  只读调用 `POST /api/plan` 并检查 `feasible && admission.ok`；退出码 `0` 可行 / `4` 拒绝 / `3` 不可达未授权 /
  `2` 参数错误。
- **`lease attach`（v0.99.0）**：`mempilot lease attach --project <id> (--pid N | --port P) [--gb GB]
  [--cpu-percent N] [--gpu-vram-mb MB] [--gpu-mode shared|exclusive] [--gpu-index N] [--max-memory-mb N]
  [--priority N] [--ttl S] [--requester name] [--json]`：按端口在本机 TCP LISTEN 表中解析 PID（或直接用 `--pid`），
  以 `service:true` 建观察租约并立即返回租约 id（不阻塞）；`--gb` 省略时回退项目预算（同 `lease run`）；
  `409` 准入/冲突退出 `4`、`400` 参数退出 `2`、不可达 `3`。
- **`lease release --id <id>`**：释放任意租约（含服务租约）。
- **`policy`（v0.100.0）**：`mempilot policy set <kind> <target> ...` / `mempilot policy list [--json]`，
  写 `policies.json`（原子）；更新时未指定字段保留既有 mode/priority/budget/pressureAction/source/note；
  新建规则默认 `mode=inherit`、`source=manual`。退出码 0/1/2。
- **`resources precheck`（v0.100.0）**：`mempilot resources precheck [--json] [--apply] [--source <file>]
  [--data-dir <dir>]`；默认只读报告（不创建/修改 `policies.json`），`--apply` 只新增
  `Action=add` 的建议（已有规则不覆盖）；退出码 0/1/2。

## 策略

| | soft（默认） | hard |
|---|---|---|
| 清低优先级备用列表 | ✓ | ✓ |
| 压缩"安全子集"工作集 | ✓ | ✓ |
| 挂起"足够闲"的进程（无窗口或空闲 ≥10 分钟，最多 8 个） | ✗ | 额度不够时 |
| 归还时恢复挂起进程 | — | ✓ 自动 |

两种策略都**绝不**碰：工作/游戏/前台/发声/受保护/未识别进程（同一套 `TrimSelection`
排除规则）。占用期可用内存跌破授予下限会触发"守护告警"（决策日志 + 托盘气球）。

## 行为与安全语义

- 申请动作（清缓存/压缩/挂起）发生在**占位成功之后**——并发请求不会产生"无人记账的挂起"
- **调用方自身及其进程树永不处置**（`requesterPid`，v0.23.0）：这是一条硬不变式，先于保护/分类判断。
  即使调用方的 worker 满足 hard 策略的"无窗口 + 空闲"条件，也不会被挂起——
  否则 agent 会把自己冻住然后一直等一个永远不会返回的任务
- 每次租约的开始/归还/过期/失败/守护告警/恢复/排队事件都写决策日志（`Kind=Lease`；v0.93.0 新增
  `lease.failed` / `lease.restore_incomplete`）
- 失败的 relief 不占冷却；401/400/409 会写诊断（`Diag.Record`）供排查；失败/回滚/过期结果同时写入
  `lease-ledger.jsonl` 与 `/api/lease/{id}/evidence`

## 示例

- [`tools/mempilot_sdk.py`](../tools/mempilot_sdk.py) — 零依赖 Python SDK（v0.94.0）：
  `MempilotClient`（status/schema/plan/acquire/renew/release/queue/cancel/evidence/ledger/events/
  `iter_events`/`iter_sse`）与 `with client.lease(...)` 上下文管理器；token/端口从数据目录自动发现。
- [`tools/lease-example.py`](../tools/lease-example.py) — 最小接入（SDK；acquire 放在加载模型前，release 放 finally）
- [`tools/lease-events-demo.py`](../tools/lease-events-demo.py) — 事件时间线（最近事件 / `--follow` / `--sse`；只读）
- [`tools/lease-demo.py`](../tools/lease-demo.py) — 死锁/冲突演示
- [`tools/lease-load-test.py`](../tools/lease-load-test.py) — 整链路自检（达成量核对/归还恢复 100%/决策日志完整）

```python
from mempilot_sdk import MempilotClient

client = MempilotClient()                      # 读取 lease-token.txt / config.json（或环境变量）
with client.lease(gb=12, policy="soft", task_id="gen-42") as lease:
    assert lease["achievedAvailableGb"] >= 0   # 分支看实测达成量，不只看 HTTP 200
    run_generation()
# 退出（含异常）自动 DELETE /api/lease/{id} 并恢复挂起进程

# 跟踪事件时间线（游标长轮询）
for event in client.iter_events(after=client.status()["eventsLatestCursor"], follow=True):
    print(event["cursor"], event["type"], event.get("leaseId"))
```

CLI 等价：

```bash
mempilot lease status --json
mempilot lease plan --gb 12 --task-id gen-42
mempilot lease acquire --gb 12 --task-id gen-42 --wait 60 --json
mempilot lease events --after evt-000000000000 --follow
mempilot lease release --id <leaseId>
curl -N -H "Authorization: Bearer <token>" "http://127.0.0.1:52717/api/events/stream?after=evt-000000000000"
```
