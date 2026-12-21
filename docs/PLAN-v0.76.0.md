# v0.76.0 实施计划：统一占用账本（码头项目 + 主流软件应用族）+ 主页「谁在占内存」升级 + 可展开/一键结束

> 状态：✅ 已发布 v0.76.0（2026-12-21；commit `d46eef4`，1777 tests，证据 `EV-20261221-005`，
> 审批 `AR-20261221-0007-ae0e` → job `J-20261221-000179-af0d` succeeded，CI `50799433586`，release workflow
> `50799941858`；本机已替换为 0.76.0）。
> 依据：用户提出主页「谁在占内存」要提升信息量/展示；项目观测要覆盖主流软件（借助 download-guard
> 的只读身份目录）；并希望后续可以一键结束（显式、用户操作）。v0.76 路线候选。
> `projects --json` / `/api/*` / `--metrics` 契约不变；无新增自动处置；不读写 download-guard 仓库。

## A. Core

- 新增 `AppIdentityCatalog`（`src/MemPilot.Core/Services/AppIdentityCatalog.cs`）+ 生成片段
  `AppIdentityCatalog.Generated.cs`：
  - 复用现有 `MultiProcessApps`（多进程应用族）；对 download-guard 的 `VerifiedWhitelist`
    做**只读拷贝**（仅 `Id / Names / Signers / VerifiedOn / ReviewDue`，不含域名/下载主机）。
  - 生成器 `tools/sync-dg-whitelist.py`：只读解析 C# 源码中的白名单条目，输出 C# 片段；
    `--check` 对比是否漂移；Python 测试 `tools/tests/test_sync_dg_whitelist.py`。
  - 匹配顺序：① 进程名归一到 `MultiProcessApps` 族（规范族键，`WeChat.exe / Weixin.exe /
    WeChatAppEx.exe` 都归并到 `weixin`）；② DG 别名/英文进程名；③ 签名主体/发布者兜底——
    仅当签名主体**唯一对应一个条目**且该条目**不是多进程应用族**（Microsoft / Tencent / Google
    等厂商签名覆盖多个产品，不能仅凭签名归属；`WindowsTerminal.exe` 不会被归到 VS Code）。
  - 过期条目（`ReviewDue` 已过）不参与任何匹配；未知进程返回 null（不猜）。
- 新增 `OccupancyLedger`（`src/MemPilot.Core/Services/OccupancyLedger.cs`，纯函数、无 IO）：
  - 输入：最新进程快照 + 外部项目清单（可空）+ 显存快照（可空）+ 监听端口表（可空）+ 时间 + 是否测了 CPU。
  - 归属顺序：外部项目优先（复用 `ExternalProjectLedger.Observe` 的 `unit → path → cmdline →
    port → tree`）→ 其余进程归应用族 → 其余不入账。一个 PID 只进一行。
  - 行：`Key = project:<id> | app:<family>`、`Kind`、`DisplayName`、进程数、工作集、提交、
    显存（null 语义）、CPU（未测为 null）、归属进程明细（名称/PID/工作集/GPU/CPU/依据/启动时间）。
  - 排序：工作集降序；返回 `OccupancyLedgerSnapshot`。`ToKillCandidates(row)` 给 `KillPlan` 复用。
- 新增 `KillPlan`（`src/MemPilot.Core/Services/KillPlan.cs`，纯函数，泛化自 v0.75 的 `ProjectKillPlan`）：
  - 候选 `KillCandidate(Pid, Name, Basis, StartTimeUtc, ProcessInfo?)`；PID 去重 → 在 live 快照
    按 PID 匹配 → 启动时间 ±2 秒复核（防 PID 复用）→ `DisposalGuard.Check(..., L4Kill, guard)`；
    返回 `ProjectKillPreview(Killable, Skipped)`（跳过保留 Guard 的稳定枚举 + 明细）。
  - `ProjectKillPlan` 保留为向后兼容门面（把 `ExternalProjectProcess` 转成 `KillCandidate`）。
- `DecisionLog.ImportantKinds` 加 `OccupancyKill`。

## B/C. App / VM / UI

- `MainViewModel.Occupancy.cs`：
  - `RebuildOccupancyLedger()`（在 `RebuildActiveTab` 的 Home 分支、UI 线程调用）：取外部项目
    清单 + `ExternalProjectLedger.SnapshotListeningTcpPortsByPid()` + `_lastGpuMem`，构建账本；
    行对象按 Key 复用并**就地更新**（`OccupancyRowViewModel.Update`）——修复每秒刷新整体替换集合
    导致 WPF 按钮按下/抬起跨对象不触发 Click 的真实 bug，同时保留展开状态；仅结构变化时替换集合。
  - `OccupancyRows / OccupancySummaryText / HasOccupancyRows / HasNoOccupancyRows / OccupancyEmptyText`。
  - `ToggleOccupancyExpanded`；`BuildOccupancyKillPreview(rowKey)`；`ForceKillOccupancyAsync(rowKey)`
    （重新规划 → 逐项 `Cleanup.Execute(L4ForceKill)` → `OccupancyKill` 决策日志 →
    `ReloadAudit` + `DisposalRecords` 刷新 → 返回 `OccupancyKillOutcome`；防重入）。
- `MainWindow.xaml` 主页「谁在占内存（项目与主流软件）」卡片：
  - 汇总行/空状态；表头（名称 / 工作集 / 显存 / CPU / 操作）；
  - 每行：展开按钮（▸/▾）+ 名称 + 类型徽章（项目/应用）+ 进程数 + 工作集 + GPU + CPU +
    占整机工作集进度条 + 「一键结束」（`DangerBtn`）；
  - 展开区：进程子行（名称(PID) / 工作集 / 显存 / CPU / 归属依据），最多 60 行 + 「还有 N 个未列出」；
  - `OccupancyRow_Click` 切换展开；`OccupancyKill_Click`：预览（可结束的 PID/名称/依据 + 跳过数/前 5
    条原因）→ 两次 MessageBox 确认（Warning + Stop）→ 执行 → 状态摘要；无可结束项时给出说明。
- 新 en / zh 资源键：`Home_TopGroups` 文案更新 + `Home_Occupancy*`（汇总/空状态/类型/进程数/更多/
  按钮/确认/二次确认/无目标/结果/忙碌/提示）+ `Projects_Basis_family_multi` / `_family_dg` +
  `Decision_occupancy_kill`。

## D. 测试

- 新增 `AppIdentityCatalogTests`：DG 条目存在、多进程族优先、别名映射、微信族合并（WeChat.exe /
  Weixin.exe / WeChatAppEx.exe / WeChatService.exe → `weixin`；WXWork / WeCom → `wxwork`）、
  签名兜底边界（Python 包装器 / Bandisoft 命中；Microsoft / Google / Tencent 不猜）、过期条目、
  未知/null。
- 新增 `OccupancyLedgerTests`：空输入、项目行与应用行分离、项目归属优先、微信合并 + 通用 Microsoft
  签名不入账、工作集降序、CPU/GPU null 语义、`ToKillCandidates` 携带启动时间/依据/引用。
- 新增 `KillPlanTests`：PID 去重、缺启动时间/不符/找不到 → skipped、Guard 硬不变式拒绝、
  `ManualOverride` 越过偏好性拒绝、空输入、null guard、`ProjectKillPlan` 门面兼容。
- 新增 `tools/tests/test_sync_dg_whitelist.py`（离线解析/生成/`--check`）。

## E. 文档与版本

- `CHANGELOG.md` 0.76.0；本文件；`README.md` / `docs/README-zh.md`；`docs/ROADMAP-v0.33-plus.md`；
  `docs/ARCHITECTURE.md`；`docs/RELEASE-READINESS{,.en}.md` 标题；`MemPilot.App.csproj` 0.76.0。

## 验证

- 全量测试 **1777/1777**；App `-warnaserror` 0 警告；`ps51-smoke`、Python 工具测试、
  `check-version-identity -Candidate v0.76.0` 通过。
- 运行态冒烟（临时数据目录 + dummy 项目 `killdemo`）：
  - 主页占用账本显示 10 个对象（合计 26.2 GB，最高 ZCode）；`微信 / WeChat 14 个进程` 单行
    （修复前 `WeChat` / `微信 / WeChat` 拆两行）；无 191 个进程的假 `VSCode` 行（修复前
    Microsoft 签名兜底把所有 MS 签名进程误归到 VS Code）；
  - 展开行看到 Weixin / WeChatAppEx 进程明细与「应用族（多进程）」依据，且跨刷新保持展开；
  - 「一键结束」Kill Demo：预览显示 1 个可结束 python（依据 cmdline）+ 1 个跳过 conhost
    （受保护/系统/服务进程）→ 两次确认 → dummy 进程退出、`OccupancyKill` 决策日志
    （请求 1 / 成功 1 / 跳过 1 / 失败 0）、`killed.json`、`audit.json` 写入、`diag.log` 无错。
