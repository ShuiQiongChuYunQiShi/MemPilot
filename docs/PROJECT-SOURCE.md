# 外部项目清单与评级（v0.71.0）

> 第一轮范围：**只读观测 + 评级**。为码头（wharf）管理的项目提供「看到占了多少内存 /
> 显存 / CPU」的能力，不接租约、不做处置、不把项目加入保护名单。

## 数据来源

MemPilot 读取一份**本机 JSON 文件**（外部项目清单）：

1. 设置页 →「项目观测」→「外部项目清单 JSON 路径」（`AppConfig.ExternalProjectsPath`）；或
2. 留空时读数据目录下的 `external-projects.json`（`%APPDATA%\MemPilot\external-projects.json`）；或
3. CLI `MemPilot.exe projects --source <file>`。

生成器：`tools/wharf-projects-export.py`（只读 `~/.wharf/registry.json`、各项目的
`wharf.project.json`、`~/.wharf/instances/<project>-*.json`；v0.101.0 起增加只读
self/extra 描述符来源：默认 `<registry 同目录>/self-project.json`（本机为
`~/.wharf/self-project.json`，用于码头自身纳管）与 `--extra <file>`（可重复）；合并后按 id 排序，
不写 registry、不写外部项目）：

```bash
python tools/wharf-projects-export.py            # 写到 %APPDATA%\MemPilot\external-projects.json
python tools/wharf-projects-export.py -o out.json
python tools/wharf-projects-export.py --self path/to/self-project.json --extra extra.json --stdout
```

自动刷新（v0.78.0）：`tools/wharf-projects-export-task.ps1` 注册当前用户级计划任务
`MemPilot-WharfProjectsExport`，默认每 4 小时无窗口运行一次 exporter（无需管理员）：

```powershell
powershell -ExecutionPolicy Bypass -File tools/wharf-projects-export-task.ps1 -Action install
powershell -ExecutionPolicy Bypass -File tools/wharf-projects-export-task.ps1 -Action status
powershell -ExecutionPolicy Bypass -File tools/wharf-projects-export-task.ps1 -Action uninstall
```

可选参数：`-IntervalHours`（默认 4）、`-OutputPath`（默认
`%APPDATA%\MemPilot\external-projects.json`）、`-PythonExe`（自动探测）。任务只调用
exporter；不修改码头状态、无 on-change hook，码头增删项目最多滞后一个刷新周期。
exporter 输出采用原子写（同目录临时文件 + `os.replace`），读取方不会看到半截文件。

非码头来源同样适用：只要产出同格式 JSON 即可，契约与码头无耦合。

## 格式（schemaVersion 1）

```json
{
  "schemaVersion": 1,
  "generatedAt": "2026-12-20T08:00:00Z",
  "source": "wharf",
  "projects": [
    {
      "id": "zhishiku",
      "name": "zhishiku",
      "kind": "service",
      "root": "D:\\work\\zhishiku",
      "memoryBudgetMb": 2304,
      "vramBudgetMb": null,
      "priority": 60,
      "serviceAttach": true,
      "lease": { "mode": "default", "priority": 60, "serviceAttach": true },
      "ports": [7801],
      "units": [
        { "id": "server", "pids": [{ "pid": 1234, "startTime": "2026-12-20T08:00:00Z" }] }
      ]
    }
  ]
}
```

| 字段 | 说明 |
|---|---|
| `schemaVersion` | 必须为 `1`；否则报 `unsupported_schema: N` |
| `generatedAt` / `source` | 可选，原样回报 |
| `projects[].id` | 必填，非空；缺 id 的条目被跳过 |
| `projects[].name` | 可选，缺省回落 `id` |
| `projects[].kind` | 可选（`service` / `job` 等，仅展示） |
| `projects[].root` | 可选；用于路径/命令行归属（最长 root 优先） |
| `projects[].memoryBudgetMb` | 可选，非正数视为 null。**单位 MB = 1024×1024 bytes**（与码头 `memBudgetMb` / `rssMb` 同口径） |
| `projects[].vramBudgetMb` | 可选，显存预算，单位同上 |
| `projects[].priority` | 可选（v0.99.0，0–100）；项目优先级回退值（本地项目策略规则 `Priority` 优先）；影子租约与租约默认优先级使用；`tools/wharf-projects-export.py` 从 `manifest.resources.lease.priority` 导出 |
| `projects[].serviceAttach` | 可选 bool（v0.99.0，默认 `false`）；为 `true` 且项目运行中时，MemPilot 按导出端口找到本机监听进程自动附着 `Service=true` 观察租约（去重/失活释放）；导出脚本从 `manifest.resources.lease.serviceAttach` 导出 |
| `projects[].lease` | 可选对象（v0.101.0）：`resources.lease` 的白名单清洗副本（`mode`/`enabled`/`gb`/`ttlSeconds`/`policy`/`cpuPercent`/`gpuVramMb`/`gpuMode`/`gpuIndex`/`maxMemoryMb`/`priority`/`autoRenew`/`serviceAttach`；非法值/未知字段丢弃；无有效字段为 null）；供 MemPilot 资源预检/默认租约语义读取 |
| `projects[].ports` | 可选，本机声明端口（1–65535，去重）；`host == "remote"` 的端口不应写入 |
| `projects[].units[].pids[]` | 可选；元素为 `{pid, startTime}` 或纯数字 pid。`startTime` 为 ISO-8601 UTC 或 epoch 毫秒；用于 PID 复用校验（±2 秒）。**v0.106.0 起缺 `startTime` 的条目不再归属**（无法排除 PID 复用，宁可少归属） |

解析容错：未知字段忽略；缺省字段为 null/空；文件上限 4 MiB、项目数上限 2000；
解析失败返回短错误码（`not_found` / `not_configured` / `too_large` / `invalid_json` /
`missing_schema` / `unsupported_schema` / `missing_projects` / `too_many_projects`），不崩溃。

## 归属证据（优先级从强到弱）

| 顺序 | 依据（`basis` 键） | 规则 |
|---|---|---|
| 1 | `unit` | unit 实例 pid（+ startTime 校验，UTC ±2 秒）；startTime 缺失/不符或进程不可读时不归属（防 PID 复用） |
| 2 | `path` | 可执行路径在项目 `root` 下（路径边界匹配；`D:\work\guiyi` 不匹配 `D:\work\guiyi2\...`；最长 root 优先） |
| 3 | `cmdline` | 命令行引用项目 `root`（`/`→`\` 归一、忽略大小写、要求路径边界；最长 root 优先） |
| 4 | `port` | 项目声明的本机端口当前由某 PID 监听（TCP LISTEN，IPv4 + IPv6，`GetExtendedTcpTable`） |
| 5 | `tree` | 父进程已归属则子树继承（子进程有直接证据时以其为准） |

一条进程只归一个项目；都不匹配 = 未归属（不猜、不计入任何项目）。
归组只用于观测与展示，**不改变任何处置/保护/租约判断**。

## 观测口径

| 指标 | 口径 |
|---|---|
| 内存（主） | `workingSetBytes`（工作集，对标码头 `rssMb` / `memoryBudgetMb`）；另给 `privateBytes`（私有提交） |
| 显存 | `gpuBytes`：按 PID 的 dedicated 显存求和；逐进程显存数据不可用时为 **null** |
| CPU | `cpuPercent`：双采样差（`delta / dt * 100 / ProcessorCount`）；未采样为 **null** |
| 进程 | `processCount`；`running = processCount > 0` |

未运行的匹配不到进程 → `running=false`，`workingSetBytes/privateBytes/gpuBytes/cpuPercent` 均为 `null`。

## 评级（`ProjectRating`，纯函数，只读展示）

- 未运行 → `idle`
- 内存观测缺失或无 `memoryBudgetMb`（且显存也不可比） → `unknown`
- `memoryRatio = workingSetBytes / (memoryBudgetMb × 1048576)`；`gpuRatio` 同理用 `vramBudgetMb`
- 取最差比值：`> 1.0 → over`；`≥ 0.7 → high`；否则 `ok`
- 恰好 1.0 算 `high`（`over` 要求严格大于 1.0）
- CPU 只展示，**不参与评级**（阈值是初版试探值，后续可调）

## CLI：`MemPilot.exe projects`

```
MemPilot.exe projects [--source <file>] [--json] [--pretty] [--sample-ms N] [--help]
```

- `--sample-ms`：CPU 采样窗口（0–10000，默认 1000）；`0` 不采样 → `cpuPercent=null`、`cpuSampled=false`。
- 全只读：不建数据目录、不写文件、不联网、不改任何进程；在单实例检查之前拦截。
- 退出码：`0` 完成（清单缺失/不可读是 `source.ok=false`，不是崩溃）；`1` 采集失败；`2` 参数错误。

JSON 输出（camelCase）：

| 字段 | 说明 |
|---|---|
| `schemaVersion` | 1（独立常量） |
| `ts` / `version` / `cpuSampled` | 观测时刻、MemPilot 版本、CPU 是否采样 |
| `source` | `{path, ok, error, generatedAt, declaredSource, projectCount, stale}`（`stale` v0.72.0：清单文件超过 24 小时未更新为 true；无时间戳为 null） |
| `machine` | `{totalMemoryBytes, availableMemoryBytes, gpuAvailable, gpuProcessDataAvailable, gpuUsedBytes}` |
| `projects[]` | `{id, name, kind, running, processCount, budget{memoryBytes, vramBytes}, observed{workingSetBytes, privateBytes, gpuBytes, cpuPercent}, rating{level, memoryRatio, gpuRatio}, basis{...计数}}` |

**不含命令行、进程路径或项目 root 路径**。

清单过期提示（v0.72.0）：`source.stale = true` 表示文件超过 `StaleAfterHours = 24` 小时未更新；
「项目」页来源状态同样会追加「清单已超过 24 小时未更新」提示。只提示，不改变数据。

## 与租约 API 的关系（v0.72.0）

- **项目身份统一**：清单里的 `id` 是项目 id 的权威来源。租约请求（`POST /api/lease`、`POST /api/plan`、
  MCP `mem_lease`、`mempilot lease run --project`）的 `project` 若命中清单 `id`（忽略大小写、去空白），
  会被规范化为清单里的规范 `Id`；未命中的自由字符串保留不变（向后兼容）。`/api/status` 的
  `capabilities` 在宿主注入了清单解析器时包含 `"lease.project-canonical"`。
- **项目预算**：`mempilot lease run --project <id> -- <cmd>` 可省略 `--gb`，默认用该项目的
  `memoryBudgetMb / 1024`（下限 0.5 GB）；显式 `--gb` 优先；未知项目或无预算报错（exit 2）。
- **项目页**显示匹配该规范 `Id` 的活跃租约（「租约 达成/目标 GB · 到期 HH:mm」）。
- 租约保护仍按 `requesterPid` 子树（`lease run` 包装进程自身）；**不**按项目名做模糊保护，
  归组/观测也不改变任何处置或保护判断。

## 占用历史、详情与超预算提示（v0.73.0）

- **历史采样**：`ProjectHistoryRecorder` 每 5 分钟写一条 `history/projects-YYYYMMDD.jsonl`（本地日，
  保留 `UsageRetentionDays`，默认 30 天）。只记录**运行中**项目的 `id`、评级（`ok`/`high`/`over`）
  与聚合数值（工作集/显存/CPU/进程数，不可用为 `null`）；**不记录**进程名、路径或命令行。
  设置页「项目观测」的「记录项目占用历史」（`ProjectHistoryEnabled`，默认开）可关闭。
  第一版不纳入 `projects --json`、`/api/*` 或 `--metrics`（契约保持不变）。
- **项目页（v0.73.0）**：左列项目列表（每卡带 24h 内存 sparkline 与峰值；有预算按预算占比、
  无预算按字节）；右列选中项目详情：当前占用/预算/租约、24h 趋势大图（有预算时画 100% 预算线）、
  24h 概览（峰值/均值/采样点数）、24h 评级变化（最近 5 条）与归属进程明细
  （名称、PID、工作集、GPU、CPU、归属依据；只在内存中展示，最多 50 行）。
- **超预算提示**：`ProjectAlertPolicy` 仅在项目评级为 `over` 且**持续 ≥60 秒**时产生事件；
  同项目 30 分钟内最多再提醒一次；回到非 `over` 即重新武装。事件写决策日志
  （`Kind=ProjectBudget`、`Code=project.over_budget`），并在 `ProjectAlertsEnabled`（默认开）与
  `ShowAlerts` 都开启时发**托盘气泡**（不占主页横幅）。只提示，不处置、不申请租约。

## 与码头 v0.126.0（W1–W3）联调（2026-12-21，MemPilot 0.73.0）

- **W1 `wharf res` 读 `projects --json`**：本机实测 `mempilot.ok=true`、`version=0.73.0`；
  重新运行 `python tools/wharf-projects-export.py` 生成 18 个项目（新增 `yunti`）后，`wharf res --json`
  项目行为 18 行（8 个运行中 `sampledMb` 非空、10 个 idle 为 null），`rating / cpuPercent /
  processCount / observedAt` 字段齐全。**清单需在码头项目增删后重跑导出脚本**，否则新项目在
  `wharf res` 里为 `sampledMb=null`。注意 W1 契约使用 `--sample-ms 0`，因此 `cpuPercent` 按本契约
  恒为 null（若要真实 CPU 占比需码头侧改用 `--sample-ms N`，代价是采样延迟）。
- **W2 `wharf run --lease`**：`wharf run lianghua --lease --confirm --json -- node -e ...` 实测
  运行中 `/api/leases` 可见活动租约（`project=lianghua`、`targetAvailableGb=2`（`memBudgetMb 2048/1024`）、
  `achievedAvailableGb≈10.5`、`requester=cli`）；结束后 `exitCode=0`、`lease.result={childExit:0,
  leaseRelease:ok, restore:ok}`，`/api/leases` 清空。`/api/status` capabilities 含
  `lease.project-canonical`。`~/.wharf/mempilot.json` 已从开发构建路径改为安装路径
  （`%LOCALAPPDATA%\Programs\MemPilot\MemPilot.exe`），`wharf` 侧 `exeSource=config`。
- **W3 `wharf release --version` 规范化**：`--version 0.73.0` 与 `--version v0.73.0` 通过同一校验路径
  （均进入证据门禁；当前 HEAD 为回执提交 `51fe2a3`，证据 `EV-20261221-002` 绑定 `3ba5597`，故 dry-run
  报 `E_NO_EVIDENCE` 属预期，未生成待办）；`--version 0.73` 返回 `E_BAD_VERSION`。

## 总览与告警收敛（v0.74.0）

- **跨项目总览**：`ProjectOverview.Build` 把 `history/projects-*.jsonl` 的 24h 样本聚合为每次样本的
  托管项目总工作集/运行项目数/over 项目数、峰值/均值/最新（每样本总工作集，空样本计入 0）、
  `over` 项次与单项目摘要（峰值/均值/最新/出现样本数/over 样本数；不可用为 `null`）。
  项目页顶部摘要卡新增 24h 托管总工作集曲线与「当前/峰值/样本/超预算项次」；
  历史页新增「项目占用（24h）」卡片（总工作集曲线 + 明细表：项目/均值/峰值/当前/超预算比采样）。
  数据源仍是 v0.73 的 5 分钟历史（只记运行中项目、无进程名/路径/命令行）；**未改变**历史文件格式、
  `projects --json`、`/api/*` 与 `--metrics`。
- **超预算告警收敛**：`ProjectAlertPolicy` 改为**每次超预算只提醒一次**（`over` 持续 ≥60 秒触发一次；
  回到非 `over` 才清除并重新武装；不再每 30 分钟重复）。新增**静默时段**：
  `ProjectAlertsQuietHoursEnabled`（默认关）、`ProjectAlertsQuietStart/End`（默认 `22:00`/`08:00`，
  24 小时制 `HH:mm`，可跨午夜，左闭右开；非法/相等端点 fail-open 不静默）。静默期间仍跟踪 `over`
  起点与清理状态，但**不发事件、不标记已提醒**——静默结束后首个观测补发一次；决策日志写入时机与
  事件一致。设置页「项目观测」新增静默时段勾选与起止输入（保存非法值忽略并沿用旧值）。
  事件/气泡/总开关语义（`ProjectAlertsEnabled` + `ShowAlerts`、仅托盘气泡不占横幅）不变。

## 项目处置（v0.75.0）

- **显式动作**：项目详情「归属进程」区新增「强制结束项目进程（L4，需确认）」。只在选中项目有归属进程时显示；
  必须由用户点击并完成**两次确认**（第一次列出将结束进程的数量/名称/PID/归属依据与将跳过项及原因；
  第二次为 L4 最终确认）。**无自动触发、无定时、无按名字模糊匹配**；不碰未归属进程。
- **安全边界**：`ProjectKillPlan`（Core 纯函数）只把归属明细在**当前进程快照**里按 PID + 启动时间（±2 秒）
  复核通过、且通过 `DisposalGuard.Check(..., L4Kill, guard)` 的进程列为可结束；其余列为跳过并显示原因。
  上下文使用 `ManualOverride=true`（允许越过工作负载/模式保留/多进程应用等偏好性拒绝），但**不越过**硬不变式：
  MemPilot 自身、租约调用方子树、受保护/系统/服务、驱动/安全/未知分类/AI 生成/游戏/容器/前台/发声。
  无安全网关上下文时全部跳过，不执行。
- **执行与留痕**：逐进程调用 `CleanupEngine.Execute(L4ForceKill)`，复用 `OpenVerified(pid, startTime)` 的
  TOCTOU 身份复核、审计日志、Windows 事件日志与 `DisposalRegistry`（可重启记录）；写决策日志
  `Kind=ProjectKill`、`Code=project.kill`。界面状态栏汇总「已结束/请求/跳过/失败」。
- **契约**：`ExternalProjectProcess.StartTimeUtc` 仅用于内存/GUI 身份复核与强制结束；**不进入**
  `projects --json`（字段集合不变），`/api/*`、`--metrics` 与历史文件格式不变。

## 首页统一占用账本（v0.76.0）

主页「谁在占内存（项目与主流软件）」使用统一占用账本（`OccupancyLedger`，只读）：外部项目按
`unit → path → cmdline → port → tree` 证据优先归属；其余进程按应用族聚合（`MultiProcessApps` +
download-guard 只读身份目录 `AppIdentityCatalog`）；未知进程不入账、不猜。行的「一键结束」复用 v0.75 的
L4 双确认 + `DisposalGuard` 安全网关 + 审计/可重启记录，写 `OccupancyKill` 决策日志。
应用身份目录 `AppIdentityCatalog.Generated.cs` 由 `python tools/sync-dg-whitelist.py` 从 download-guard
的 `VerifiedWhitelist` 只读生成（仅 Id / Names / Signers / VerifiedOn / ReviewDue）；白名单更新后重跑同步，
并用 `python tools/sync-dg-whitelist.py --check` 校验无漂移。

## 三域资源治理与预检（v0.100.0）

- **三域归属**：外部项目清单归属的进程为 `project` 域；其余按 `ResourceGovernance.IsSystemDomain`
  判为 `system` 域（系统进程/服务、`SystemCritical`/`SystemService`/`Driver`/`SecuritySoftware`/
  `AntiCheat`/`ContainerVm`）；剩余为 `third_party` 域。未识别进程不猜；`GET /api/resources`
  返回三域汇总（`method: "three-domain-v1"`、`topObjects` 前 10、活跃租约/影子计数；显存/CPU
  不可用为 `null`，宿主未接线 503 `resources_unavailable`）。
- **应用族扩展**：`MultiProcessApps` / `AppIdentityCatalog` 增 QQ 音乐、网易云音乐、腾讯会议、
  抖音、剪映、Bilibili 族（显示名如 `QQ音乐 / QQ Music`）；同名族跨 download-guard/MultiProcess
  清单归并，避免拆行。
- **只读预检与确认落盘**：`mempilot resources precheck [--json] [--apply] [--source <file>]`
  默认只输出报告（不写 `policies.json`）；项目页预检卡片默认刷新也只读；只有显式 `--apply`
  或点「应用建议」才调用 `ResourcePrecheck.Apply`，仅新增缺失规则（`Mode=inherit`、
  `Source=precheck`），已有规则 `Action=keep` **绝不覆盖**。系统域/Unknown 不出规则建议。
  建议优先级：媒体娱乐族 P40、`kind=service` 项目与 DevTool/Game/AI/工作族 P60、后台服务/膨胀
  软件 P30 + `trim`、其余 P50；项目清单 `priority` 优先于默认建议。
- **压力动作与来源**：`PolicyRule` 增 `PressureAction`（`inherit`/`none`/`trim`/`suspend`/`close`）
  与 `Source`（`manual`/`precheck`/`priority`/`import`）；统一 `ResourcePolicyReliefPlanner`
  供 `ResidentEngine.Pressure` 与 `LeaseHardPlanner` 使用；系统域/Unknown/保护/前台/活跃租约根/
  发声/自有项目默认排除，代理/VPN 默认不挂起/不关闭；L4 强杀永不自动。完整口径与接入清单见
  [`RESOURCE-METHODOLOGY.md`](RESOURCE-METHODOLOGY.md)。
