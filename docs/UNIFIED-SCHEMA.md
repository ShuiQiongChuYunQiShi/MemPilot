# 统一 Lease / Task / Resource schema（v0.94.0，schemaVersion 1）

> 目的：为跨机控制面（v0.99+ 可选）先统一单机协议——同一条事件/证据里能看清
> **谁（task）→ 占用了什么（lease）→ 在哪台机器/什么资源上（resource/node）**。
> 本版只做规范投影与发现端点（`GET /api/schema`），**不**新增任务调度/提交队列。
> 实现：`src/MemPilot.Core/Services/UnifiedSchema.cs`、`LeaseEvents.cs`；文档：`docs/EVENTS.md`。

## 三个实体

### `task`（任务）

任务是一次作业的意图标识。单机阶段任务由请求方自报：

- `LeaseRequest.taskId`（字符串，trim 后 ≤64 字符；空 → `null`）；
- 可选的 `requester` / `project` / `priority` 保留原有语义。

规范投影 `UnifiedTask`（`UnifiedSchema.FromLeaseToTask(lease, nodeId)`）：

| 字段 | 说明 |
|---|---|
| `schemaVersion` | `1` |
| `kind` | `"task"` |
| `taskId` | 请求的 `taskId`；未提供时回退为租约 id（单机可追溯） |
| `requester` / `project` / `priority` | 申请方、项目、优先级 |
| `leaseId` | 当前关联租约 id |
| `state` | 租约状态（`active`/`released`/…） |
| `nodeId` | 执行节点标识（本机为机器名或 `LeaseEventStore.NodeId`） |

### `lease`（租约）

规范投影 `UnifiedLease`（`UnifiedSchema.FromLease(lease, nodeId)`）：

| 字段 | 说明 |
|---|---|
| `schemaVersion` | `1` |
| `kind` | `"lease"` |
| `id` / `taskId` | 租约 id、任务 id |
| `requester` / `project` | 申请方、项目 |
| `state` / `verdict` | 状态与验证结论（`verified`/`shortfall`/`observed_only`/`restore_incomplete`/`failed`/`active`/…） |
| `policy` / `priority` / `preemptible` | 策略、优先级、可让位 |
| `domain` | 资源域 `system` / `third_party` / `project`（v0.99.0；缺省 `project`） |
| `cpuPercent` / `gpuVramMb` / `gpuMode` / `gpuIndex` / `maxMemoryMb` | 多维资源与硬限字段（v0.99.0；未设置/旧记录为 `null`） |
| `autoRenew` / `service` | 自动续期与服务租约标记（v0.99.0；旧记录默认 `false`） |
| `targetAvailableGb` / `achievedAvailableGb` / `shortfallGb` | 目标、实测、缺口 |
| `startUtc` / `expiresUtc` / `endUtc` | 生命周期时间 |
| `planId` | 关联预演（可空） |
| `restore` | 恢复汇总（可空） |
| `nodeId` | 执行节点标识 |

完整租约 JSON 仍是 `LeaseInfo`（向后兼容，只增 `taskId` 字段）；本投影用于跨机协议/对照。

### `resource`（资源）

规范投影 `UnifiedResource`（`UnifiedSchema.FromResource(mem, activeLeases, queueLength, nodeId, version, nowUtc)`）：

| 字段 | 说明 |
|---|---|
| `schemaVersion` | `1` |
| `kind` | `"resource"` |
| `nodeId` / `hostName` / `version` | 节点标识、主机名、MemPilot 版本 |
| `capturedUtc` | 采样时间（UTC） |
| `totalGb` / `availableGb` | 物理内存总量 / 可用量（整数 GB 换算保留 2 位） |
| `commitFreePct` | 提交余量百分比（无提交上限信息时为 `null`） |
| `leasesActive` / `queueLength` | 当前活跃租约数、排队数 |

> 注：`GET /api/resources`（v0.100.0）返回的是**三域治理快照**（`method:"three-domain-v1"`），
> 不是本节的 `kind=resource` 统一投影；两者都使用 schemaVersion 1、camelCase、UTC 时间。

## 事件与证据中的统一字段

- 所有事件（`lease-events.jsonl` / `/api/events` / SSE）都带：
  - `schemaVersion: 1`、`entity: {kind, id}`、`taskId`、`node: {id, version}`、`cursor` / `seq` / `type` / `timeUtc`；
  - 预算拒绝事件的 `entity.kind = "task"`；租约/排队事件为 `entity.kind = "lease"`；影子事件（v0.99.0）为 `entity.kind = "shadow"`。
- 证据与账本条目（`lease-ledger.jsonl`、`/api/lease/{id}/evidence`）同样带 `taskId`（v0.94.0 新增，旧记录为 `null`）
  与 `domain`/多维资源/服务字段（v0.99.0 新增，旧记录默认 `project`/`null`/`false`）。
- `GET /api/schema` 返回：
  `{schemaVersion:1, generatedUtc, node:{id,hostName,version}, kinds:["task","lease","resource"],
  eventTypes:[...16], cursorFormat:"evt-{seq:D12}", fields:{task,lease,resource}, endpoints:[{method,path,summary}]}`。
  v0.99.0 另增 `GET /api/shadows` 到 `endpoints`，`lease` 字段表追加新字段；v0.100.0 增
  `GET /api/resources`（三域资源治理快照，provider 未接线 503）。

## 为跨机预留的字段（本版不消费）

- `node.id` / `node.version`（事件与 schema）；`UnifiedTask.nodeId` / `UnifiedLease.nodeId`（投影参数）。
- 游标是每节点本地序号（`evt-N`）；跨机聚合时控制面应把 `(node.id, cursor)` 作为全局游标的一部分——
  单机 API 不假设全局序号。
- 事件传输不依赖连接状态：重连用最后一个 `id`/`cursor` 即可续传；未来 Coordinator 可复用同一事件模型做派发/聚合。

## 兼容性

- 现有 `/api/plan`、`/api/lease`、`/api/leases`、`/api/queue`、`/api/leases/ledger`、`/api/lease/{id}/evidence`
  契约不变；仅新增可选 `taskId` 与响应字段。
- `taskId` 不参与请求指纹/plan 匹配；`planId`、`idempotencyKey` 语义不变。
