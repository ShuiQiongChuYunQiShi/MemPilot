# v0.90.0 实施计划：程序管理 II（程序总览：已安装软件 / 服务只读盘点 / 启动项增强 / 归属统一）

> 状态：✅ 已发布（2026-12-24，v0.90.0，tag `v0.90.0` → `9737863`；审批 `AR-20261224-0005-fb74` → job `J-20261224-000199-9184` succeeded；回执见 `docs/RELEASE-READINESS.md` §28）
> 依据：`docs/REVIEW-2026-12-24.md` 版本路线图 v0.90.0；负责人 2026-12-24 确认的 4 个决策点
> （新页放核心组「项目」之后；启动项面板从「可清理」页迁入程序总览；顺手修 `node` 轮询映射；服务严格只读、软件不执行卸载）。
> 基线：main@`21fcd88`（v0.89.0 回执）。本版只做程序管理第二段；不碰租约 API / Linux / 对外动作。

## 范围

### T01 已安装软件清单（programs.json 正式成页）

**现状（探查）**：`ProgramCatalogService` 只有分类证据用途（`FindByPath`），三源（注册表 Uninstall / 开始菜单 / 安装根扫描），
`SchemaVersion=1`，24h TTL；字段仅 Base 字段；`Index()` 丢弃无 `ExecutablePath` 的注册表条目；
设置页只显示条数/构建时间/重建按钮，无页面；`ProgramFromValues` 没读 `EstimatedSize/InstallDate/QuietUninstallString/注册表键`。

**改动**：
1. `InstalledProgram` 增 `EstimatedSizeBytes` / `InstallDate` / `UninstallString` / `QuietUninstallString` / `RegistryKey`；
   `ProgramFromValues` 解析注册表字段（EstimatedSize KB→bytes；InstallDate 保留原始串，UI 格式化）；`FromRegistry` 写 `RegistryKey`。
2. 保留无 exe 的注册表条目：`ProgramCatalogService` 新增全量列表 `_all`（按 exe / 安装位置+名称 / 名称+发布者去重）；
   `All()` 返回全部；`Count` 改为全量条数；`_byExe` / `_byDir` 的 `FindByPath` 语义不变。
3. `SchemaVersion` 1→2：旧缓存 `TryLoad` 返回 null → 自动后台重建（新字段齐全）；设置页「重建程序清单」照旧可用。
4. 程序总览行（纯函数 `ProgramInventory`）：匹配运行中进程（exe 精确优先，其次安装目录前缀带边界）、
   计算工作集合计、统一归属（自有项目 > 保留 > 可清理 > 系统 > 未分类）；搜索 + 筛选（全部/运行中/自有项目/保留/可清理）。
5. 详情面板：安装位置、可执行文件、卸载命令（只读文本，可复制）+「打开系统卸载入口」（`ms-settings:appsfeatures`）；
   **不执行卸载命令**；支持「标记为自有项目 / 取消自有项目」（复用 `FeedbackStore.SetOwnProject/ClearOwnProject`）。
6. 设置页程序清单信息与程序总览同源（`Count` 为全量条数）。

**可视化**：程序总览·已安装软件列表 + 详情（zh/en）。

### T02 Windows 服务只读盘点

**现状**：`ServiceService.EnumerateServices()` 已能读 `Name/DisplayName/State/Type/Pid/BinaryPath/IsDriver/StartType`，
每 tick 已在 `RefreshAsync` 枚举但只喂给分类；无 UI、无状态/启动类型文本映射、无筛选。

**改动**：
1. `RefreshAsync` 把每轮服务快照带到 UI 线程（`_lastServices`），供程序总览直接使用，不额外重复枚举。
2. 纯函数 `ServiceInventory`：SCM 状态 → 本地化键（停止/启动挂起/停止挂起/运行中/继续挂起/暂停挂起/暂停）、
   启动类型 → 本地化键（引导/系统/自动/手动/禁用）、`IsRunning/IsAutoStart/IsManual/IsDisabled`、
   BinaryPath 解析（引号/参数）；关联程序名（`ProgramCatalog.FindByPath`）与统一归属。
3. UI：服务列表（显示名、服务名、状态、启动类型、PID、进程名、驱动、所属程序、归属、路径）+ 筛选芯片
   （全部/运行中/自动/手动/禁用/驱动）；只读提示；**不提供启动/停止/禁用按钮**。

**可视化**：程序总览·服务列表（含运行中/自动/驱动筛选）。

### T03 启动项增强（来源 / 影响 / 恢复账本）

**现状**：启动项 UI 在可清理页折叠 `Expander`（`StartupGrid`）；`RefreshStartupEntries()` 只传 `_lastProcs`，
`EnumerateDetailed` 的计划任务/自动服务分支从不进入 UI；`StartupActionLedger` 的 `List()`/`Restore(id)` 已有但
UI 只有「恢复全部」；无「影响」说明与所属程序。

**改动**：
1. `RefreshStartupEntries` 补传 `ScheduledTaskService.Enumerate()` 与 `ServiceService.EnumerateServices()` 的结果；
   进入程序总览页/点刷新/动作后刷新；计划任务枚举异步（Task.Run）不阻塞 UI；`_lastTasks` 缓存。
2. 纯函数 `StartupImpact`：影响级别（可逆禁用 / 一次性 RunOnce / 只读计划任务 / 只读自动服务）、是否系统项；VM 生成本地化文案。
3. 行数据扩展：来源（SourceLabel + Hive\KeyPath\ValueName 详情）、影响、启用/已禁用、运行 PID、所属程序、统一归属、命令行。
4. 恢复账本区：列出 `StartupActionLedger.List()`（名称/来源/禁用时间），支持**逐条恢复选中**（`Restore(id)` 结果分成功/冲突/待同步/失败/无记录）
   与「恢复全部」；禁用选中入口照旧（`StartupActionLedger.Disable` 不变式不动）。
5. 启动项面板从「可清理」页迁到「程序总览」页（原 `StartupGrid` 移走；清理页不再保留重复入口）。

**可视化**：程序总览·启动项列表 + 影响说明 + 恢复账本与逐条恢复（zh/en）。

### T04 跨页分类 / 归属统一

1. Core `ProgramInventory.ResolveOwnership`：自有项目（`FeedbackStore.FindOwnProject`，v0.89） > 保留 > 可清理 > 系统路径
   （Windows 目录 / WindowsApps） > 未分类；程序/服务/启动项三列表同源计算。
2. 进程页/项目页/清理页既有口径不变；程序总览按 exe 路径与 `ProgramCatalog.FindByPath` / `FeedbackStore` 关联，不另建库。
3. 归属徽章/列在三列表统一展示；已安装软件详情可登记/取消自有项目（与进程页/设置页同一份 `feedback.json`）。

### T05 测试 / 守卫 / i18n / 文档 / 版本 / 发布

- 测试：`ProgramCatalogServiceTests` 扩展（新字段/无 exe 保留/SchemaVersion 2 旧缓存失效）；
  新增 `ProgramOverviewTests`（行构建/归属/进程匹配/筛选/VM 通知与选择保持/服务映射/启动项影响/账本行/逐条恢复）；
  `UiStructureTests`（新页签 Tag、三分区、只读无服务禁停按钮、账本逐条恢复按钮、空态布尔属性）；
  注毒 2–3 条登记 `tools/mutation-registry.json` 并验证变红。
- i18n：en/zh 键集一致；同步 `docs/I18N.md`、`docs/ROADMAP-v0.33-plus{,.en}.md` 键数。
- 文档：`CHANGELOG.md` [0.90.0]、`README.md`/`docs/README-zh.md` 当前版本摘要、`docs/ARCHITECTURE.md` 可见页数 12→13、
  `docs/RELEASE-READINESS{,.en}.md`、`HANDOFF.md`、`docs/PLAN-v0.90.0.md` 状态。
- 版本：`src/MemPilot.App/MemPilot.App.csproj`、`src/MemPilot.Node/MemPilot.Node.csproj` → `0.90.0`。
- 门禁：全量 `dotnet test`（Release）、App/Node `-warnaserror`、`tools/ps51-smoke.ps1`、Python tools 测试、
  `tools/check-version-identity.ps1 -Candidate v0.90.0`。
- 发布：码头审批链（`wharf version start memorytool --version v0.90.0` → `wharf test` → `wharf release --dry-run`
  → 用户看板点「通过并执行」→ verify/本机替换/manifest/截图/回执 → `wharf version complete`）；单日第 2 版。

## 顺手修（既有问题）

- `MainWindow.Tabs.cs` 把 `node` 映射为 `"other"`，而 `RefreshAsync` 用 `ActiveTabKey == "node"` 触发节点页轮询——
  改为 `"node" => "node"`，使既有自动轮询条件真正生效（不改变其它页行为）。

## 不做

- 不自动卸载软件、不自动禁用/启停服务（服务严格只读；软件仅展示卸载命令与系统卸载入口）；
- 不碰租约 API / Linux 节点 / v0.91+ 的策略编辑；不做外部动作（T10–T12 仍暂缓）；
- 不改 `StartupActionLedger` 的可逆安全不变式；不改 KillPlan/DisposalGuard；不覆盖 `%APPDATA%` 真实数据。

## 验收

- 程序总览页签可见（核心组，项目之后）；三分区：已安装软件 / 服务（只读）/ 启动项（来源/影响/恢复账本）；
- 已安装软件清单显示注册表+开始菜单+安装根程序（含无 exe 条目的保留），字段/搜索/筛选/详情/归属正确；
- 服务列表含状态/启动类型/进程/驱动/关联程序，筛选可用，无禁停按钮；
- 启动项显示计划任务/自动服务（修复后）、影响列、账本列表与逐条恢复；禁用/恢复可逆不变式不变；
- 归属统一：三列表徽章与 `feedback.json`/自有项目登记同源；已安装软件可标记/取消自有项目；
- 全量测试 + 注毒变红 + 文档守卫 + CI 绿；截图 zh/en 更新并目视确认；wharf 生命周期与回执完成。

## 实施记录（2026-12-24）

- **T01**：`InstalledProgram` 补 `EstimatedSizeBytes/InstallDate/UninstallString/QuietUninstallString/RegistryKey`；
  `ProgramFromValues` 解析（EstimatedSize KB→bytes、InstallDate 原串）、`FromRegistry` 写来源卸载键；`SchemaVersion`
  1→2（旧缓存自动失效重建）；新增全量列表 `_all`（`All()`/`Count` 为全量，含无 exe 注册表条目；`_byExe`/`_byDir`
  的 `FindByPath` 语义不变但不对共享根目录做前缀匹配）；开始菜单/安装根扫描按 exe 与安装目录覆盖去重
  （347 → 301 行）；程序总览「已安装软件」分区（搜索、筛选 全部/运行中/自有项目/保留/可清理、详情面板
  安装位置/路径/运行进程/卸载命令 + 复制命令/打开系统卸载入口、标记/取消自有项目；不执行卸载）。
- **T02**：`RefreshAsync` 把每轮服务快照带到 `_lastServices`；`ServiceInventory` 状态/启动类型映射与 `BinaryPath`
  解析；服务分区（筛选 全部/运行中/自动/手动/禁用/驱动；列：显示名/服务名/状态/启动类型/PID/进程/驱动/
  所属程序/归属/路径；只读无启停/禁用按钮）。**修既有缺陷**：`EnumServicesStatusEx` 的 SERVICE_TYPE/STATE
  原传 `0xFFFFFFFF`（非法 → ERROR_INVALID_PARAMETER=87，needed 恒 0 → 服务枚举永远为空、分类 `svcByPid`
  一直为空）；改用 `SERVICE_TYPE_ALL=0x3F` / `SERVICE_STATE_ALL=0x03` + ERROR_MORE_DATA 重试；实测 840 服务
  （运行中 318 · 自动 127）。`FindOwningProgram`：服务/启动项所属程序先 exe 精确，再非共享目录前缀
  （System32/Program Files 根/WindowsApps/盘符根不猜，修 svchost→LiveCaptions 误关联）。
- **T03**：`RefreshStartupEntries` 补传 `_lastTasks`/`_lastServices`（计划任务异步枚举 `Task.Run`）；`StartupImpact`
  影响级别 + 系统项；启动项分区（筛选 全部/已启用/已禁用/可逆/只读；按 可逆→RunOnce→计划任务→自动服务 排序；
  来源标签本地化；恢复账本区列表 + 逐条「恢复选中」+「恢复全部」+ 禁用选中）；自「可清理」页迁入并删除旧入口。
  **修既有缺陷**：`ScheduledTaskService.Parse` 跳过周期性重复表头（实测 534 行中 134 行表头）与重复任务行
  （100+ 行），并过滤 `\Microsoft\Windows\*` 内置任务（341 条）与启动文件夹 `desktop.ini`/隐藏系统文件；
  实测启动项 197（启用 193 · 已禁用 4）。
- **T04**：`ProgramInventory.ResolveOwnership`（自有项目 > 保留 > 可清理 > 系统 > 未分类）三列表共用；
  `MatchRunning` 共享目录不猜进程（修开始菜单 System32 条目把 166 个进程算成运行中）；`UiStructureTests`
  新增程序总览分区/只读/空态/账本守卫。
- **T05**：i18n en/zh 1119 → 1214 键；`docs/I18N.md` 百分比（ja 等 3.6%）、ROADMAP 键数、ARCHITECTURE 13 可见页、
  CHANGELOG/README/README-zh/RELEASE-READINESS 更新；全量 2024 tests；6 条新注毒（`programs-catalog-keeps-no-exe`、
  `programs-ownership-priority`、`programs-startup-impact-service`、`programs-startup-enum-tasks-services`、
  `services-scm-flags`、`programs-xaml-ledger-binding`，均验证 killed）。
- **偏差/发现**：除上述 5 个既有 bug 外，未偏离确认的 4 个决策点；`node` 轮询映射已按确认顺手修复。
- **发布**（2026-12-24）：commit `9737863`（含 `ee7a836` 功能提交 + `396467f` 列宽/描述修正 + 注毒登记），
  tag `v0.90.0` 指向 `9737863`；证据 `EV-20261224-004`（2024 tests，绑定 `9737863`，工作树干净）；
  审批 `AR-20261224-0005-fb74`（看板「通过并执行」由负责人点击）→ job `J-20261224-000199-9184` succeeded（exit 0，
  约 262 s）；CI `51590707535` success；release workflow `51594932877` success；winget workflow `51595477611` success；
  `verify-release.ps1 -Version v0.90.0` → `RELEASE VERIFIED (version)`；manifest `0.90.0` 四件套 + scoop 更新并通过
  `check-winget-manifest.ps1 -Version v0.90.0`；本机替换 0.90.0（备份 `MemPilot.exe.0.89.0.bak`，sha256
  `cee2e8bf…de1c7` 与 release 一致，`ProductVersion=0.90.0+9737863…`，`--minimized` 运行中）；截图 zh/en 新增
  `programs-apps / programs-apps-own / programs-services / programs-startup` 并重拍 `home / processes`；回执见 §28。
