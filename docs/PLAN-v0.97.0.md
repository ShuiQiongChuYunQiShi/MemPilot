# v0.97.0 实施计划：Linux III：多机与远程管理

> 状态：✅ 已实施（2026-12-27，待发布）。
> 依据：`docs/REVIEW-2026-12-24.md` 路线图 v0.97.0；负责人 2026-12-27 确认计划
> （统一 node API `meta`/能力声明、只读作业日志、默认关闭的远程取消、节点身份与 token 轮换、
> Windows 多节点注册/迁移/DPAPI、每节点写开关与 nodeId 绑定、多节点总览看板、设置页节点管理）。
> 本版补齐多机与远程管理：多节点注册/聚合、Windows 多节点看板、手动远程操作（不自动调度）、
> 统一 node API、安全选项；不做远程任意命令提交、自动调度/Coordinator、GPU（v0.98）。

## 关键设计决策

1. **不做远程任意命令提交/强杀/自动调度**：保持 v0.81“不提供远程命令执行或强杀”的安全边界。
   手动远程操作 = 冻结/解冻（已有）+ 远程取消**本工具提交的**后台作业（按 jobId 白名单，只
   `systemctl --user stop` 该作业记录的 unit）+ 只读的 meta/作业日志。远程 submit job 与 Coordinator 不做。
2. **远程取消默认关闭**：`node.json.web.allowRemoteCancel` 默认 `false`；显式开启后
   `/api/node/jobs/cancel` 才可用（仍要求非只读 + token + 既有写请求防护）。
3. **客户端每节点 `AllowWrites` 默认 `true`**（升级后冻结/解冻立即可用），可关闭；关闭后该节点不发
   任何 POST。首次连接自动绑定节点 `nodeId`（存配置），之后 nodeId 变化 → 该节点禁写 + 行内警告，
   需在设置页重新保存该节点确认信任。
4. **旧配置自动迁移**：`nodeApiNodes` 为空且旧 `nodeApiEndpoint` 非空时，迁移为一个 `id=default`、
   `name` 取主机、`allowWrites=true` 的节点；旧字段保留不动作为回退，后续读写以 `nodeApiNodes` 为准。

## 设计摘要

### 1. 统一 node API（节点侧）

- 新 `GET /api/node/meta`（schemaVersion 1，protocolVersion 2）：
  `{schemaVersion, protocolVersion, nodeId, name, version, readOnly, capabilities[], writeCapabilities[], startedUtc, nowUtc}`
  - `nodeId`：`NodeIdStore`（`<data>/node-id.txt`，`n-` + 16 hex，0600，原子创建，幂等，坏内容重建）
  - `name`：`node.json.node.name`；空回退 `Environment.MachineName`，再空 `"node"`；Normalize 去控制字符/限长 64
  - `capabilities`（只读）：`health,status,sessions,jobs,job-logs,history,policy,policy-events`
  - `writeCapabilities`：`readOnly` 时空；否则 `freeze,unfreeze`；`web.allowRemoteCancel=true` 再含 `job-cancel`
- 新 `GET /api/node/jobs/logs?id=<jobId>&tail=N`：复用 `NodeLog.ReadTail` / `SessionStore.JobLogPathFor`，
  形状同 CLI logs `{schemaVersion,id,count,lines}`；`tail` 默认 200（1..2000），非法整数 400；缺/非法 id 400
  （`SessionStore.IsValidJobId` 白名单防路径遍历）；job 不存在 404；无日志 200 空数组。
- 新 `POST /api/node/jobs/cancel` `{"id":"<jobId>"}`：复用 `JobCommands.CancelCore`；`readOnly` → 403
  `read_only`；`allowRemoteCancel=false` → 403 `remote_cancel_disabled`；缺/非法 id → 400；不存在 → 404；
  已终态 → 409 `already_terminal`（带 status，不调 systemctl）；`systemctl --user stop` 失败 → 409
  `cancel_failed`；成功 200 `{schemaVersion,id,status:"canceled",job}`。`NodeWebContext` 增可注入
  `SystemctlRunner`（默认 `SystemdCli.Run`）便于单测。
- 既有 `/api/node/*` 路径与响应字段不变；写请求自动继承 `NodeWebServer.ValidateWriteRequest` 防护。
- `node.json` 增 `node.name` 与 `web.allowRemoteCancel`（默认 false）；`Normalize` 钳制；`mempilot config` 文本/JSON 体现。
- 新 `mempilot token [--rotate] [--json] [--pretty]`（`TokenCommand`，Program 注册）：默认只报路径/是否存在/长度；
  `--rotate` 生成新 64 hex 写回 0600，**不打印 token 值**，提示重启 `mempilot-web.service`。

### 2. 多节点注册与安全（Windows 配置）

- `AppConfig.NodeApiNodes`：`NodeApiNode { Id, Name, Endpoint, Token, Enabled=true, AllowWrites=true, ExpectedNodeId="" }`。
- `ConfigStore`：Load 逐节点 `Dpapi.Unprotect(Token)`，Save 快照逐节点 `Dpapi.Protect`；旧字段照旧处理。
- 新 `Core/Services/NodeRegistry.cs`（纯函数 + 内部锁）：`Normalize`（裁空白/补 id 与 name/去重/剔除空 endpoint）、
  `MigrateLegacy`（幂等迁移旧单节点，变更即 Save；readOnly 模式不落盘）、`Active/Find/Upsert/Remove/BindNodeId`。
- 每节点独立 `NodeApiClient`；`MainViewModel` 保留 `SetNodeApiForTests` 并新增 `SetNodeApiFactoryForTests`。
- nodeId 绑定：首次 `meta.nodeId` 自动写入 `ExpectedNodeId` 并保存；不一致 → `NodeIdMismatch=true`，禁写 + 警告；
  设置页重新保存该节点清空 `ExpectedNodeId` 重新信任。旧节点无 meta → 跳过绑定与 mismatch。

### 3. Windows 多节点看板与设置页

- 节点页：顶部「节点总览」DataGrid（名称/状态/版本/主机可用与总量/Slice 当前/Scope 数/健康/写权限/地址/查看），
  下方「节点详情（选中节点）」保留既有健康/摘要/策略/趋势/sessions/jobs/events；冻结解冻只作用于选中节点；
  后台任务表新增「取消」列（仅选中节点允许写、能力含 `job-cancel`、作业非终态时可点）。
- 并行刷新所有启用节点（每节点 meta+status+health；选中节点再并行拉 sessions/history/events/jobs）；
  单节点失败只影响该行；选中节点失败只清空详情并显示「数据已过期」。总览/scope/job 行按 Id 就地合并，
  按钮跨刷新稳定。
- 写闸：`NodeWritesAllowed(node, mismatch, readOnly)` 单一实现，UI 按钮与动作前守卫两处出口；动作执行前再查
  配置写开关与上次快照（未刷新过按旧行为放行，由节点侧校验）。
- 设置页：节点清单 ItemsControl（名称/地址/写状态/启用状态 + 编辑/删除）+ 表单（名称、地址、Token PasswordBox、
  允许写、启用）+「添加/更新节点」「清空表单」；「保存设置」统一持久化；重新保存清空 `ExpectedNodeId`。
- 新增 zh/en 键 44 个（en/zh 1565；ja/ko/de/ru 44 / 2.8%），15 可见页不变。

## 范围

### T01 节点侧 API/配置/身份/token

- `NodeConfig`（node.name、web.allowRemoteCancel）、`NodeIdStore`、`NodeWebRoutes`（meta/job-logs/job-cancel）、
  `NodeWebContext` 注入、`WebCommand` 传入新字段、`TokenCommand` + `Program`、`ConfigCommands` 输出。

### T02 Windows 配置模型/迁移/安全

- `Models.cs`（`NodeApiNode`/`NodeApiNodes`）、`NodeRegistry`、`ConfigStore` DPAPI、`NodeApiModels`（meta/cancel DTO）。

### T03 Windows 多节点页 + 设置页

- `MainViewModel.NodePage.cs` 重写刷新/选择/写权限/取消；`MainWindow.xaml` 节点页总览+详情+取消按钮；
  `MainWindow.NodePage.cs` 新增 `SelectNode_Click`/`CancelNodeJob_Click`；`MainWindow.SettingsPage.cs` 节点管理；
  `Strings.zh-CN.xaml`/`Strings.en.xaml`；`UiStructureTests`。

### T04 测试与注毒

- 新 `NodeMultiNodeTests`（Web 路由/身份配置/注册表 DPAPI/多节点页面/CLI）+ `UiStructureTests` 两条守卫。
- 注毒 11 条（均验证 killed）：`node-meta-route`、`node-meta-capabilities`、`node-job-cancel-flag`、
  `node-job-cancel-terminal`、`node-job-logs-id-validation`、`node-id-store-stable`、
  `node-registry-legacy-migrate`、`node-client-multi-aggregate`、
  `node-client-nodeid-mismatch-blocks-write`、`node-client-write-toggle`、`node-page-multi-binding`。

### T05 文档/版本/截图

- 新 `docs/PLAN-v0.97.0.md`；更新 `LINUX-NODE{,.en}.md`、`ARCHITECTURE.md`、`DATA-DICTIONARY{,.en}.md`、
  `I18N.md`、`ROADMAP-v0.33-plus{,.en}.md`、`CHANGELOG.md`、`README.md`/`docs/README-zh.md`、
  `RELEASE-READINESS{,.en}.md`（发布后回执）、`HANDOFF.md`；版本 0.97.0；新增
  `docs/screenshots/{zh,en}/node-multi.png`（1600×975，Release 构建 + 临时数据目录 + 双回环假节点 API）。

### T06 发布链

- `wharf version start memorytool --version 0.97.0` → `wharf test memorytool`（证据绑 HEAD）→
  `wharf release --dry-run` 生成 AR → 负责人在码头看板点「通过并执行」→ `verify-release.ps1`、本机替换、
  winget/scoop manifest、`RELEASE-READINESS` 回执、`wharf version complete`、项目记忆记录。

## 不做 / 约束

- 不做远程任意命令提交、远程强杀、自动调度/Coordinator、GPU（v0.98）、HTTPS/用户体系、跨节点聚合趋势图。
- 不新增可见页（仍 15 页）；不改 Windows 其它页面行为；不触碰真实 `%APPDATA%`；不连 compute-160、不做真实
  节点安装/重启/停机；不自动开启 linger；不打印/记录 token。

## 实施记录

- 测试：`dotnet test` **2337 passed**（+37）：新增 `NodeMultiNodeTests`（meta 身份/能力裁剪、job logs 校验、
  cancel 开关/只读/终态/失败/成功/token、NodeIdStore、node.json 新字段、NodeRegistry 迁移/规范化/Upsert/Bind、
  ConfigStore 逐节点 DPAPI 与旧配置迁移、多节点页面聚合/选择/失败隔离/nodeId 不一致/自动绑定/写开关/取消、
  token CLI 与 config 输出），`UiStructureTests` 新增多节点与设置页绑定守卫；DocsGuard 21 通过；
  `check-version-identity.ps1 -Candidate 0.97.0` 通过；App/Node Release `-warnaserror` 0 警告。
- 注毒：11 条全部 killed：
  - `node-meta-route` → `NodeV097WebRouteTests.Meta_*`
  - `node-meta-capabilities` → `NodeV097WebRouteTests.Meta_ReportsIdentityAndCapabilities_AndMasksWrites`
  - `node-job-cancel-flag` → `NodeV097WebRouteTests.JobCancel_RequiresFlagAndNonReadOnly`
  - `node-job-cancel-terminal` → `NodeV097WebRouteTests.JobCancel_ValidatesBodyAndJobState`
  - `node-job-logs-id-validation` → `NodeV097WebRouteTests.JobLogs_ReturnsTailLines_AndValidatesInput`
  - `node-id-store-stable` → `NodeIdentityAndConfigTests.NodeIdStore_GetOrCreate_IsStableValidAndPersisted`
  - `node-registry-legacy-migrate` → `NodeRegistryTests.MigrateLegacy_CreatesDefaultNode_AndIsIdempotent` 等
  - `node-client-multi-aggregate` → `NodeMultiPageTests.Refresh_AggregatesTwoNodes_AndOneFailureDoesNotClearOthers` 等 5 用例
  - `node-client-nodeid-mismatch-blocks-write` → `NodeMultiPageTests.NodeIdMismatch_BlocksWritesAndShowsWarning`
  - `node-client-write-toggle` → `NodeMultiPageTests.AllowWritesOff_BlocksWritesAndWarns`
  - `node-page-multi-binding` → `UiStructureTests.NodePage_HasMultiNodeBindings`
- 截图 zh/en：新增 `docs/screenshots/{zh,en}/node-multi.png`（1600×975；0.97.0 Release 构建 + 临时数据目录
  `.test-tmp/v097-shot-{zh,en}` + 双回环假节点 API `127.0.0.1:52796`（compute-160，健康）与 `127.0.0.1:52797`
  （gpu-mini，降级）；总览 2 行 + 选中节点详情 + 后台任务取消按钮；未连真实节点、未触碰真实 `%APPDATA%`；
  拍摄前暂停本机运行版、拍完恢复 `--minimized`）。
- 偏差：
  - 注毒由计划中的 10 条扩为 11 条（把 nodeId 不一致与写开关拆成独立变异；新增页面绑定守卫）。
  - `NodeStatusText` 移到总览卡片（显示多节点/未配置/选中节点状态），详情卡片标题改为 `NodeDetailTitle`。
  - 旧节点（无 `/api/node/meta`）按旧能力降级：冻结/解冻仍按 `readOnly`，不显示取消按钮。
  - `NodeRegistry` 列表操作加内部锁，避免后台刷新与设置页编辑并发修改。
- 未验证 / 遗留：真实 Linux 主机上的 `/api/node/meta`、`node-id.txt`、`token --rotate`、远程取消
  （`systemctl --user stop`）/作业日志，以及 v0.96 遗留的 transient service/CPUQuota/TasksMax/取消/collect
  行为，真实多节点网络环境；compute-160 未更新、未连接；留待真实 Linux 专项窗口。其余遗留同 v0.96.0。
