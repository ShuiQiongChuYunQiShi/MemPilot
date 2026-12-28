# 租约生命周期事件流（v0.94.0）

> 对应实现：`src/MemPilot.Core/Services/LeaseEvents.cs`、`LeaseEventStore.cs`、`LeaseManager.cs`、
> `LeaseApiService.cs`；统一模型见 [`UNIFIED-SCHEMA.md`](UNIFIED-SCHEMA.md)；HTTP 端点见 [`LEASE-API.md`](LEASE-API.md)。

## 事件模型

每条事件是一个 `schemaVersion: 1` 的 JSON 对象：

| 字段 | 说明 |
|---|---|
| `schemaVersion` | 固定 `1` |
| `seq` | 单调递增序号（从 1 开始；重启接续，不重置） |
| `cursor` | 不透明游标 = `evt-` + 12 位零填充序号（如 `evt-000000000042`），客户端原样保存/回传即可 |
| `type` | 事件类型（下表 16 类） |
| `timeUtc` | 事件时间（UTC ISO-8601） |
| `entity` | `{kind, id}`：租约/排队事件为 `lease` + 租约 id；预算拒绝为 `task` + `taskId`（缺省回退 requester）；影子租约为 `shadow` + `shadow-<kind>-<target>`（v0.99.0） |
| `domain` | 资源域 `system` / `third_party` / `project`（v0.99.0；旧事件缺省视为 `project`） |
| `cpuPercent` / `gpuVramMb` / `gpuMode` / `gpuIndex` / `maxMemoryMb` / `autoRenew` / `service` | 多维资源与服务租约字段（v0.99.0；旧事件/未设置为缺省/null） |
| `taskId` | 可选任务 id（`LeaseRequest.taskId`，trim 后 ≤64 字符） |
| `leaseId` / `queueId` | 租约 id / 排队项 id（同一 id 空间；`queueId` 仅排队阶段事件有值） |
| `requester` / `project` | 申请方与项目 |
| `priority` / `policy` | 优先级与策略 |
| `state` / `verdict` | 事件时刻的状态与验证结论（`active` / `queued` / `released` / `expired` / `failed` / `cancelled` / `timed_out` / `rejected`；`verdict` 见 LEASE-API 验证链） |
| `targetAvailableGb` / `achievedAvailableGb` / `shortfallGb` | 目标/实测/缺口（预算拒绝只有目标） |
| `expiresUtc` / `waitedSeconds` / `renewCount` | 时间与排队/续期字段 |
| `planId` | 关联预演 id（如已关联） |
| `restore` | 终态事件的恢复汇总 `{total,restored,exited,failed,pending,verdict}`（非终态为 `null`） |
| `detail` | 原因/说明（如失败原因、队列终态 code） |
| `node` | `{id, version}`：本机标识与 MemPilot 版本（跨机预留字段） |

### 事件类型

| 类型 | 触发时机 | `state` | 备注 |
|---|---|---|---|
| `lease.queued` | 入队成功（`waitSeconds > 0`） | `queued` | 排队中 |
| `lease.promoted` | 队首晋升 `queued → reserving` | `reserving` | 开始腾挪 |
| `lease.started` | 租约授予生效（直连或晋升完成） | `active` | 含实测达成量与 `verdict` |
| `lease.renewed` | 续期成功 | `active` | `renewCount` 递增 |
| `lease.released` | 主动归还 | `released` | 含 `restore` 汇总 |
| `lease.expired` | TTL 过期 | `expired` | 含 `restore` 汇总 |
| `lease.failed` | 直连占位腾挪失败 | `failed` | 失败原因在 `detail` |
| `lease.restore_incomplete` | 归还/过期后恢复不完整 | 同终态 | 紧跟对应 `released`/`expired` 事件追加一条 |
| `lease.guard_alert` | 占用期守护告警（每租约一次） | `active` | `detail` 为侵蚀说明 |
| `lease.queued_timeout` | 排队超时 | `timed_out` | 未创建租约 |
| `lease.queued_cancelled` | 排队被取消（显式取消或客户端断开） | `cancelled` | 未创建租约 |
| `lease.queued_failed` | 排队晋升后腾挪失败 | `failed` | 未创建租约 |
| `lease.budget_rejected` | 预算超限 409 拒绝 | `rejected` | 实体为 `task`；带 `budget` 评估快照；不创建租约/不写账本 |
| `shadow.registered` | 影子租约首次登记（运行中的外部项目/策略应用） | `active` | 实体 `{kind:"shadow", id:"shadow-<kind>-<target>"}`；`domain`/`priority` 随事件携带 |
| `shadow.exceeded` | 影子由未超预算转为超预算（首次登记即超预算也记一条） | `active` | 同影子只记一次（恢复后再次超预算才重新触发） |
| `shadow.cleared` | 影子对应项目/应用失活或不再匹配策略 | `cleared` | 影子从 `/api/shadows` 移除 |

## 存储与保留

- 文件：`%APPDATA%\MemPilot\lease-events.jsonl`（可用 `MEMPILOT_DATA_DIR` 覆盖）。
- 构造 `LeaseEventStore` **只读**、不创建目录/文件；首次 `Append` 才创建。
- 保留：**最多 2000 条**、**7 天**（追加时裁剪，按 `timeUtc` 与 `seq`）；坏行加载时跳过并在下次追加时重写；
  写失败 fail-soft（记 `diag.log`，不阻断租约状态机）；`/reset` 不删除，彻底清理需删整个数据目录。
- 测试/临时环境可在 `LeaseEventStore.NodeId` 指定节点名（默认机器名；`NodeVersion` 默认当前版本）。

## 拉取：游标 + 长轮询

`GET /api/events?after=<cursor>&limit=N&types=a,b&waitSeconds=W`

1. 首次调用不带 `after`：返回最近 `limit` 条（升序），响应 `cursor` = 最新游标（`latestCursor` 同值）。
2. 之后把 `cursor` 作为 `after` 传入：只返回 `seq > after` 的事件；响应 `cursor` = 本批最后一条的游标
   （无新事件时保持 `after`）；每次都带 `latestCursor`/`earliestCursor`。
3. `waitSeconds`（0–30）长轮询：有新事件或超时后返回；超时返回空 `events` 且 `cursor` 不变。
4. 游标过期（早于保留窗口）→ `410 {"error":"cursor_expired","earliestCursor":...,"latestCursor":...}`：
   客户端应不带 `after` 重新同步，再拿新 `cursor` 继续。坏格式 → `400 bad_cursor`。
5. 并发等待上限 16（超出立即返回）；连接槽仍受 64 总上限约束。

## 推送：SSE

`GET /api/events/stream?after=<cursor>&types=a,b`（`Accept: text/event-stream`）

```
HTTP/1.1 200 OK
Content-Type: text/event-stream; charset=utf-8
Cache-Control: no-cache
X-Accel-Buffering: no

retry: 1000

id: evt-000000000003
event: lease.started
data: {"schemaVersion":1,"seq":3,"cursor":"evt-000000000003","type":"lease.started",...}

: ping 2026-12-26T01:02:03.0000000Z
```

- 游标来源：`Last-Event-ID` 请求头优先于查询参数 `after`；都缺省时从当前最新开始（不重放历史）；
  携带游标时先回放遗漏事件（每批 100 条）。
- 心跳：每 15 秒 `: ping <utc>`；单连接最长 10 分钟（客户端用最后事件游标重连）。
- 并发：独立 8 个订阅槽（不占 64 普通连接槽），超出返回 `503 {"error":"sse_busy","maxSseConnections":8}`。
- 鉴权失败 `401 {"error":"unauthorized"}`；坏游标 `400 bad_cursor`；游标过期 `410 cursor_expired`；
  无事件存储 `503 {"error":"events_unavailable"}`。
- 限制值也在 `/api/status.limits`：`maxSseConnections=8`、`maxEventWaiters=16`、`maxEventWaitSeconds=30`、
  `maxEventLimit=500`、`eventsMaxEntries=2000`、`eventsRetentionDays=7`；`/api/status.sseConnections` 为当前订阅数。

## 客户端接入

- **CLI**：`mempilot lease events [--after C] [--limit N] [--types a,b] [--wait N] [--follow] [--json-lines]`
  ——`--follow` 用游标长轮询循环；`--json-lines` 每行一条事件 JSON。
- **MCP**：`mem_events {after?, limit?, types?, waitSeconds?}`。
- **Python SDK**：`client.events(...)`、`client.iter_events(after=..., follow=True)`（长轮询）、
  `client.iter_sse(after=...)`（SSE 流；`idle_timeout` 默认 45 秒）。
- **curl**：`curl -N -H "Authorization: Bearer <token>" "http://127.0.0.1:52717/api/events/stream?after=evt-000000000000"`。

## 生命周期通知矩阵

| 事件 | 决策日志（`Kind=Lease`） | 主页横幅 | 托盘气泡 | 事件流 |
|---|---|---|---|---|
| `开始`（`lease.started`） | 是（`lease.started`） | 是（现有） | 是（现有） | 是 |
| `归还` / `过期` | 是（`lease.returned` / `lease.expired`） | 是（现有） | 恢复不完整时追加气泡 | 是 + 账本 |
| `失败`（`lease.failed`） | 是 | 否 | **是**（v0.94 新增） | 是 + 账本 |
| `恢复不完整`（`lease.restore_incomplete`） | 是 | 否 | **是**（v0.94 新增） | 追加事件 + 账本 verdict |
| `守护告警` | 是（`lease.eroded`） | 是（现有） | 是（现有） | 是 |
| 排队类（入队/晋升/超时/取消/失败） | 是（现有） | 否 | 否 | 是 |
| 预算拒绝（`lease.budget_rejected`） | 否（无租约对象） | 否 | 否 | 是 |

自动预留（`AutoLeaseCoordinator`）的租约沿用 v0.27 约定：`开始/归还/过期` 仍由 `lease.auto_*` 决策日志统一记录，
事件流照常写入（相当于机器侧完整时间线）。
