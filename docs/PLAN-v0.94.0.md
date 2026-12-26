# v0.94.0 实施计划：租约 III：Agent 接入与事件

> 状态：✅ 已发布（2026-12-26，v0.94.0，tag `v0.94.0` → `0e96fa8`；审批 `AR-20261226-0001-2f31` →
> job `J-20261226-000203-0188` succeeded；回执见 `docs/RELEASE-READINESS.md` §32）。基线：main@`543198c`（v0.93.0 回执）。
> 依据：`docs/REVIEW-2026-12-24.md` 路线图 v0.94.0；负责人 2026-12-25 确认计划（事件流/统一 schema/SDK/UI/通知/发布时机）。
> 本版只做租约 Agent 接入与事件（游标事件流 + SSE / 生命周期通知 / CLI·MCP·Python SDK 完整化 /
> 统一 Lease·Task·Resource schema）；不碰 Linux 节点、程序管理与跨机。

## 范围

### T01 Core：事件模型/存储、统一 schema、生命周期通知

1. `LeaseEvents.cs`（新）：
   - `LeaseEventTypes` 13 类：`lease.queued` / `promoted` / `started` / `renewed` / `released` /
     `expired` / `failed` / `restore_incomplete` / `guard_alert` / `queued_timeout` /
     `queued_cancelled` / `queued_failed` / `budget_rejected`；
   - `LeaseEventEntry`（schemaVersion 1）：`seq`、`cursor`（`evt-NNNNNNNNNNNN`）、`type`、`timeUtc`、
     `entity{kind,id}`、`taskId`、`leaseId/queueId`、`requester/project/priority/policy`、`state/verdict`、
     目标/实测/缺口、`expiresUtc/waitedSeconds/renewCount`、`planId`、`restore`、`detail`、
     `budget`（预算拒绝）、`node{id,version}`；
   - `FromLease` / `BudgetRejected` 工厂 + `CursorOf` / `TryParseCursor`。
2. `LeaseEventStore.cs`（新）：`lease-events.jsonl`（数据目录），构造只读、Append 才创建；
   `seq` 重启接续；**2000 条 / 7 天**保留；坏行容忍、写失败 fail-soft；`Query(after, limit, types)`、
   `QueryRecent`、`LatestSeq/EarliestSeq/LatestCursor/EarliestCursor`、`CursorExpired`。
3. `LeaseManager`：注入可选 `Events`（fail-soft），状态变化点记录事件：
   `TryEnqueue`→queued、`TryPromoteQueued`→promoted、`CompleteReservation`/`Acquire`→started、
   `Renew`→renewed、`FinishLease`→released/expired + 恢复不完整追加 `restore_incomplete`、
   `CancelQueued`→queued_cancelled、`ExpireQueued`→queued_timeout、`FailReservation`→failed/queued_failed、
   `CheckGuard`→guard_alert；`RecordBudgetRejected` 供 API 记录预算拒绝事件（task 实体）。
4. `UnifiedSchema.cs`（新）：`Version=1`、`CursorFormat`、`Kinds=[task,lease,resource]`；
   `UnifiedTask` / `UnifiedLease` / `UnifiedResource` 规范投影与映射；`Describe(nodeId, version, nowUtc)`
   供 `/api/schema`。
5. `taskId`：`LeaseRequest` / `LeaseInfo` / `LeaseEvidenceEntry` 增可选 `TaskId`（trim、≤64），
   `NewLease`/`Clone`/`CloneRequest` 透传；证据与账本条目包含 `taskId`。
6. 生命周期通知：`lease.failed` / `lease.restore_incomplete` 在 App 事件处理里加托盘气泡（不抢主页横幅）；
   开始/归还/过期/守护告警保持现有横幅+托盘；排队类只写决策日志/事件流；不做外呼 webhook。

### T02 API：游标事件、SSE、schema、status、预算事件

1. `GET /api/events?after=<cursor>&limit=N&types=a,b&waitSeconds=W`：
   - 无 `after` → 最近 `limit` 条（升序），`cursor/latestCursor` 指向最新；有 `after` → `seq > after`；
   - `limit` 默认 100、钳制 1..500；`types` 逗号分隔过滤；`waitSeconds` 0..30 长轮询（有新事件立即返回，
     超时返回空且 `cursor` 保持；并发等待槽 16，满时立即返回）；
   - 坏游标 `400 bad_cursor`；过期游标 `410 cursor_expired` + `earliestCursor/latestCursor`；
   - 响应 `{schemaVersion, generatedUtc, cursor, latestCursor, earliestCursor, events}`。
2. `GET /api/events/stream?after=<cursor>&types=a,b`（SSE）：
   - `HandleClientAsync` 在普通路由前分流；`text/event-stream`，`retry: 1000`，事件 `id/event/data`；
   - `ReadRequestAsync` 解析 `Last-Event-ID`（优先于 `after`）；无游标从最新开始、带游标先回放；
   - 15 秒 `: ping` 心跳、最长 10 分钟、独立 8 个订阅槽（不占 64 普通槽）→ 超出 `503 sse_busy`；
   - 鉴权 `401`、坏游标 `400`、过期 `410`、无事件存储 `503 events_unavailable`。
3. `GET /api/schema`：返回统一 schema 描述（需 Bearer，与其它 `/api/*` 一致）。
4. `/api/status`：caps 增 `lease.events / lease.sse / lease.schema / lease.task-schema`；
   limits 增 `eventsMaxEntries=2000 / eventsRetentionDays=7 / maxEventWaitSeconds=30 / maxEventLimit=500 /
   maxSseConnections=8 / maxEventWaiters=16`；字段增 `schemaVersion / nodeId / eventsLatestCursor / sseConnections`。
5. `/api/plan`、`/api/lease` 接受并规范化 `taskId`（不参与请求指纹）；预算拒绝（409）记录
   `lease.budget_rejected` 事件（`entity.kind=task`、带预算快照；不占位/不入队/不锁幂等键/不写账本）。

### T03 App：事件时间线、CLI/MCP、Python SDK 与示例

1. 租约页（`MainWindow.xaml` / `MainViewModel.LeasesPage.cs` / `LeasesRows.cs`）：
   - 左侧第四块「事件时间线」只读表（最近 50 条，新→旧；列：时间/类型/对象/请求方/项目/摘要），
     空态显式布尔 `HasNoLeaseEventRows`；顶部摘要显示事件条数与最新游标；
   - 右侧详情面板追加第 6 段「事件」：选中租约/账本源中该 id 的事件（最近 200 条过滤，时间升序）；
   - 事件类型本地化（zh/en 键 `Leases_Event_*`，未知类型回退“事件”）；不新增页面（保持 15 可见页）；
     只读边界不变（无释放/续期/处置入口）。
2. `MainViewModel`：构造只读 `LeaseEventStore`（`lease-events.jsonl`）注入 `LeaseManager.Events`；
   刷新时读最近 50 条；`RebuildLeaseDetail` 计算选中对象事件文本；`LeaseEvent` 处理新增失败/恢复不完整托盘气泡。
3. CLI：新 `src/MemPilot.App/Cli/LeaseClient.cs` + `App.xaml.cs` 单实例前拦截：
   `mempilot lease <status|plan|acquire|renew|release|queue|cancel|events|evidence|ledger>`
   （`--json`、通用 `--port/--data-dir/--token`；`events --after/--limit/--types/--wait/--follow/--json-lines`）；
   `lease run` 增 `--task-id` 透传；退出码 0/1/2/3/4。
4. MCP（`McpServer.cs`）：新增 `mem_events`（after/limit/types/waitSeconds）、`mem_queue`（list/cancel）、
   `mem_evidence`（leaseId 或账本）；`mem_plan` / `mem_lease` 接受并透传 `taskId`；工具描述同步。
5. Python SDK / 示例：新 `tools/mempilot_sdk.py`（零依赖：`MempilotClient`、`with client.lease(...)`、
   `iter_events` / `iter_sse`、类型化异常 `MempilotConflict`/`MempilotBudgetExceeded`/`MempilotCursorExpired` 等）；
   `tools/lease-example.py` 改 SDK；新 `tools/lease-events-demo.py`；离线测试 `tools/tests/test_mempilot_sdk.py`。
6. i18n：zh/en 新增 28 键（事件时间线/详情事件段/文案）共 **1506** 键；ja/ko/de/ru 44 键（2.9%）。

### T04 测试 / 守卫 / 注毒

- 新增：`LeaseEventStoreTests`（只读构造/seq 接续/查询/游标过期/坏行/上限与保留期/写失败/工厂）、
  `LeaseSchemaTests`（投影/taskId/事件类型/Describe）、`LeaseManagerEventsTests`（全部事件点/taskId/无存储安全）、
  `LeaseApiEventsTests`（游标/长轮询/410/SSE 回放+实时+Last-Event-ID+鉴权+连接上限/schema/status/预算事件/无存储 503）、
  `LeaseClientCommandTests`（全部子命令/转发/退出码/follow）；
- 扩展：`LeasesPageTests`（时间线/详情事件段/空态/预算拒绝 task 实体/未知类型回退）、`UiStructureTests`
  （时间线表/绑定/空态/详情事件段/只读）、`McpServerTests`（6 工具/taskId/events/queue/evidence）、
  `LeaseRunOptionTests`（`--task-id`）；Python SDK 离线测试 7 例；
- 注毒 12 条：`lease-event-seq-monotonic`、`lease-event-cursor-after`、`lease-event-retention`、
  `lease-event-restore-incomplete`、`lease-sse-auth`、`lease-sse-last-event-id`、`lease-api-schema-version`、
  `lease-taskid-forward`、`lease-budget-event`、`lease-mcp-taskid-forward`、`lease-cli-events-after`、
  `leases-xaml-timeline-binding`，全部验证 killed。

### T05 文档 / 版本 / 截图 / 发布

- 新 `docs/PLAN-v0.94.0.md`、`docs/EVENTS.md`、`docs/UNIFIED-SCHEMA.md`；更新 `docs/LEASE-API.md`、
  `docs/ARCHITECTURE.md`（lease 行 + `lease-events.jsonl` + CLI 分支；15 可见页不变）、
  `docs/DATA-DICTIONARY{,.en}.md`、`docs/I18N.md`、`docs/ROADMAP-v0.33-plus{,.en}.md`、`CHANGELOG.md`、
  `README.md` / `docs/README-zh.md`、`docs/RELEASE-READINESS{,.en}.md`（标题 v0.94.0；发布后 §1 + §32 回执）、
  `HANDOFF.md`、`skills/mempilot/SKILL.md`；
- 版本号 0.94.0（App/Node csproj）；`check-version-identity.ps1 -Candidate 0.94.0`；
- 截图 zh/en：新增 `leases-events.png` 并重拍租约页（临时数据目录 + ObserveOnly 种子/临时代理 API；
  不触碰真实 `%APPDATA%`，不真实腾内存/挂起）；
- 发布（2026-12-26，本日已达单日 2 版上限）：`wharf version start memorytool --version 0.94.0` →
  `wharf test` → `wharf release --dry-run` → 负责人看板点击 → `verify-release.ps1` / 本机替换 /
  winget+scoop manifest / 回执提交 / `wharf version complete`。

## 不做 / 约束

- 不改已发布 tag/Release；不覆盖 `%APPDATA%` 真实数据；不碰 Linux 节点与程序管理；不做跨机控制面；
- 不新增页面（保持 15 可见页）；不提供释放/续期/处置 UI 按钮；
- 不做外呼 webhook/回调（事件流 + 站内通知足够，保持本地自治）；
- 现有端点/字段/幂等/排队/预算/账本契约向后兼容（只增字段与端点）；
- 本机测试只用 ObserveOnly/临时数据目录；真实 L2 硬租约完整实验留待笔记本（`jishi-laptop`）。

## 验收

1. 2208+ 测试全绿（App/Core `-warnaserror`），12 条新注毒全部 killed；Python SDK 离线测试 7 例通过；
2. 临时数据目录端到端：`/api/plan`（taskId）→ `/api/lease`（planId+taskId）→ 事件游标/类型过滤/长轮询 →
   SSE 回放与实时 → 归还后事件与证据 taskId → 预算拒绝事件 → `/api/schema` → `lease events/evidence/ledger`；
3. 租约页 zh/en 事件时间线 + 详情事件段截图可用、空态正确、只读边界不变；
4. 文档/版本/i18n/数据字典/路线图/CHANGELOG/README 同步；发布回执已补（`docs/RELEASE-READINESS.md` §32）。

## 实施记录

- 测试：`dotnet test` **2210 passed**（新增 `LeaseEventStoreTests` / `LeaseSchemaTests` / `LeaseManagerEventsTests` /
  `LeaseApiEventsTests` / `LeaseClientCommandTests`，扩展 `LeasesPageTests` / `UiStructureTests` / `McpServerTests` /
  `LeaseRunOptionTests`）；`python -m unittest discover -s tools/tests -p "test_*.py"` **38 passed**（含新增
  `test_mempilot_sdk.py` 7 例）；注毒 **12 条全部 killed**（`lease-event-seq-monotonic`、
  `lease-event-cursor-after`、`lease-event-retention`、`lease-event-restore-incomplete`、`lease-sse-auth`、
  `lease-sse-last-event-id`、`lease-api-schema-version`、`lease-taskid-forward`、`lease-budget-event`、
  `lease-mcp-taskid-forward`、`lease-cli-events-after`、`leases-xaml-timeline-binding`）。
- 截图：`docs/screenshots/{zh,en}/` 重拍 `leases-active.png` / `leases-detail.png` 并新增 `leases-events.png`；
  临时数据目录（`.test-tmp/v094-shot-{zh,en}`，`MEMPILOT_DATA_DIR`，未触碰真实 `%APPDATA%`）+ 0.94.0 Release
  构建 + `v093_seed.py` 种子（全部 ObserveOnly：`requesterPid=999999`，无任何真实腾内存/压缩/挂起；4 个活跃
  租约 + 2 条 ObserveOnly 证据链 → 8 条事件；zh 端口 52720 / en 端口 52721）；拍摄后已停止开发构建并重启本机
  已安装版（0.93.0 `--minimized`）。
- 发布链：2026-12-26 `wharf version start memorytool --version 0.94.0` → `wharf test` 证据
  `EV-20261226-001`（default 链 pass，2210 tests，绑定 `0e96fa8`，工作树干净）→
  `wharf release memorytool --version v0.94.0 --dry-run` 生成 `AR-20261226-0001-2f31`（负责人看板点击）→
  job `J-20261226-000203-0188` succeeded（exit 0，约 281 s）；CI `51804041391` success；release workflow
  `51877289694` success；winget workflow `51877662594` success；`verify-release.ps1 -Version v0.94.0` →
  `RELEASE VERIFIED (version)`；`check-version-identity.ps1 -RequireRelease` 通过；
  `check-winget-manifest.ps1 -Version v0.94.0` 通过；manifest 0.94.0 与 scoop 已更新；本机安装替换为
  0.94.0（备份 `MemPilot.exe.0.93.0.bak`，sha256 与 release 一致 `ffbdb7e3…e7a942`，`--version`=0.94.0，
  `--minimized` 运行中）；`wharf version complete memorytool --version 0.94.0` 归档。
- 资产：setup 60,485,184 `42966fb3…6a212c`；portable 1,257,660 `b12af905…d952018`；win-x64 65,562,366
  `ffbdb7e3…fe7a942`；linux-x64 39,352,719 `8aa567a8…1decc75`；SHA256SUMS 377 `271f289b…670872d`。
- 偏差/发现：
  - `LeaseEventStore.Load` 的 `_needsRewrite` 首版含恒假条件（`valid.Count != before` 在 AddRange 后恒等），
    已简化为 `nonEmpty != valid.Count || _entries.Count != before`；
  - CLI/MCP 的 `types` 过滤参数经 `Uri.EscapeDataString` 编码为 `%2C`（测试断言按实际编码核对）；
  - SSE 连接使用独立 8 槽，避免长连接占用 64 普通连接槽（队列长轮询同理有 16 个等待槽）。
- 仍遗留：真实 L2 硬租约完整模拟（笔记本）；真实 Linux/cgroup 行为；compute-160 未更新；
  外部用户试用 / winget PR / SignPath 暂缓；SSE 真实浏览器/代理兼容只经原始 TCP 测试覆盖。
