# Linux 算力机节点（v0.81.0）

> English summary: [LINUX-NODE.en.md](LINUX-NODE.en.md)
>
> v0.81.0：在 L1 观测 + L2 策略（策略组 / 优先级 / 冻结与自动恢复）之上加入
> **可视化与远程控制**：`mempilot web` 提供内嵌 Web 看板 + 本地 HTTP API，Windows MemPilot
> 的「算力节点」页可远程观测并冻结/解冻策略组。默认只监听 `127.0.0.1`；非回环监听强制
> Bearer token。不做 root 级或系统进程管理、不做 GPU 硬限、不做 Linux 桌面原生 GUI。
> compute-160 本次允许持久化安装（`~/.local/bin` + systemd user units，linger 视授权而定）。

## 前置条件

- Linux x64，统一 cgroup v2 层级（`/sys/fs/cgroup/cgroup.controllers` 存在，`/proc/self/cgroup` 为 `0::...`）。
- systemd 用户管理器可访问，且 `cpu memory pids` 控制器已委托给用户 slice
  （Ubuntu 24.04 默认满足；`systemctl --user show -p ControlGroup --value` 可返回路径）。
- `systemd-run` 在 `PATH` 中，`systemd-run --user --scope --slice=...` 可用；无需 root/sudo。
- 说明：目标机 `Linger=no` 时，`systemd --user` 服务只在有登录会话期间运行；需要登出后继续采样时，
  由用户自行决定是否 `loginctl enable-linger $USER`（可能触发 polkit 授权，本工具不自动开启）。

## 下载与安装

Release 资产 `MemPilot-<ver>-linux-x64` 是自包含单文件 ELF（无需安装 .NET 运行时）：

```bash
chmod +x MemPilot-<ver>-linux-x64
mv MemPilot-<ver>-linux-x64 ~/.local/bin/mempilot
# 可选：把 daemon 也作为独立名字调用（mempilot daemon 等价）
ln -s ~/.local/bin/mempilot ~/.local/bin/mempilotd
```

系统要求不满足时 `mempilot doctor` 会给出明确检查项与失败原因（退出码 1）。
本地从源码交叉发布：`tools/publish-linux-node.ps1 -Action publish`（输出自包含单文件与 sha256）。

## 命令

```text
mempilot run [--project <name>] [--label <name>] [--group <name>] [--priority <N>]
             [--memory-mb <N>] [--memory-high-mb <N>] [--swap-max-mb <N>]
             [--sample-ms <N>] [--json] [--pretty] -- <command> [args...]
mempilot status [--json] [--pretty]
mempilot sessions [--json] [--pretty] [--days N] [--limit N]
mempilot daemon [--interval-seconds N] [--once] [--json] [--pretty]
                [--auto-freeze] [--no-policy] [--policy-dry-run] [--restore-orphans]
mempilot policy [--json] [--pretty]
mempilot freeze --group <name> [--reason R] [--dry-run] [--json] [--pretty]
mempilot unfreeze (--group <name> | --all [--include-orphans]) [--reason R] [--dry-run] [--json] [--pretty]
mempilot web [--port N] [--host ADDR] [--token T] [--read-only] [--open] [--json]
mempilot doctor [--json] [--pretty]
mempilot version
```

### `mempilot run`

通过 `systemd-run --user --scope` 在 `mempilot.slice` 下创建瞬态 cgroup v2 scope 运行命令：

```text
--user --scope --quiet --same-dir --expand-environment=no
--unit=mempilot-<group>-<yyyyMMddHHmmss>-<pid>-<rand>.scope --slice=mempilot.slice
[--property=MemoryMax=<bytes>] [--property=MemoryHigh=<bytes>]
[--property=MemorySwapMax=<bytes>] [--property=CPUWeight=<n>] -- <command> [args...]
```

- `--group N`（默认 `default`）：策略组名，写进 unit 名，daemon 据此识别归属。
- `--priority N`（1..10）：优先级；未指定时取组配置，再退回 5。映射为 `CPUWeight = priority × 100`。
- `--memory-mb N`（可选，1..1048576）：设置 cgroup `memory.max` 上限（**是上限，不是预留/保证**）。
- `--memory-high-mb N`：设置 `memory.high`（软上限，超过时内核节流而非直接 OOM kill）。
- `--swap-max-mb N`：设置 `memory.swap.max`（0 表示禁用该组 swap）。
- `--sample-ms N`（默认 250，范围 50..60000）：命令运行期间轮询 scope 的
  `memory.current` / `memory.peak` / `memory.max` / `pids.current` / `pids.peak` / `cpu.stat`。
- 子命令的退出码原样返回。`--json` 输出本次会话记录 JSON（`--pretty` 缩进）。
- 结束时会话记录追加到 `<data dir>/sessions-yyyyMMdd.jsonl`。
- 采样口径：`peakMemoryBytes` 取观测到的 `memory.peak`/`memory.current` 最大值；
  `avgMemoryBytes` 为有 `memory.current` 样本的均值；`cpuUsageUsec` 取 `cpu.stat` 的 `usage_usec`（微秒）；
  从未观测到 scope（例如极短命令或启动失败）时相关字段为 `null`，**不写 0**；`sampleCount` 为实际观测次数。

### `mempilot status`

只读实时扫描：`/proc/meminfo`（`MemTotal` / `MemAvailable` / `SwapTotal` / `SwapFree`）+ 用户 slice 下的
`mempilot.slice` 与当前活动 `.scope` 目录。不创建/写入任何文件。非 Linux 或无 cgroup v2/systemd 用户管理器时
JSON 中 `supported=false` 并返回退出码 1；不可用字段一律 `null`。

### `mempilot sessions`

读取最近 `--days`（默认 7）天的 `sessions-yyyyMMdd.jsonl`（每次最多 `--limit` 条，默认 50，最新在前）。
缺目录/无记录返回空列表（退出码 0）；坏行跳过。

### `mempilot daemon`（即 `mempilotd` 模式）

常驻守护：每个 tick（`--interval-seconds` 默认 5，范围 1..3600）扫描 `mempilot.slice`，
把一行快照追加到 `<data dir>/history/scopes-yyyyMMdd.jsonl`，并按策略评估冻结/解冻
（动作写入 `history/policy-yyyyMMdd.jsonl`）。启动时及跨日时清理过期文件
（sessions 保留 30 天，history/scopes 与 history/policy 保留 14 天）。`--once` 采样一次后退出
（`--json` 输出该快照，策略事件写 stderr）。`run` / `status` / `sessions` / `freeze` 不依赖 daemon。

策略选项：`--auto-freeze` 显式开启自动冻结（默认关闭；`policy.json` 的 `autoFreeze=true` 同样开启）；
`--no-policy` 完全关闭策略评估；`--policy-dry-run` 只打印决策不写 cgroup；
`--restore-orphans` 启动时连账本之外仍处于冻结的 scope 也解冻。
`policy` 是只读报告：非 Linux 上也输出完整 JSON（`note` 说明原因）并 exit 0；
需要 cgroup 的命令（`status` / `web` / `freeze` / `unfreeze` / `run` / `daemon`）在非 Linux 上 exit 1。
单实例锁：`<data dir>/mempilotd.lock`（长跑模式；`--once` 不取锁）。

systemd 用户单元示例（`~/.config/systemd/user/mempilotd.service`）：

```ini
[Unit]
Description=MemPilot Linux compute node sampler

[Service]
ExecStart=%h/.local/bin/mempilot daemon --interval-seconds 5
Restart=on-failure

[Install]
WantedBy=default.target
```

```bash
systemctl --user daemon-reload
systemctl --user enable --now mempilotd.service
# 查看状态：systemctl --user status mempilotd.service
```

`mempilot.slice` 在 scope 结束后可能作为空 slice 保留（systemd 瞬态 slice 语义，无害）；
需要清空可手动 `systemctl --user stop mempilot.slice`（只影响该 slice 下的托管 scope）。

## 策略组与冻结（L2）

- **组归属**：`run --group <name>` 把组写进 unit 名（`mempilot-<group>-<ts>-<pid>-<rand>.scope`）；
  L1 旧格式的 unit 视为 `default`。组名限 `[a-z0-9][a-z0-9_-]{0,31}`。
- **配置**：`<data dir>/policy.json`（可选；缺失用默认值，坏文件回退默认值并继续运行）：

  ```json
  { "schemaVersion": 1, "autoFreeze": false, "minAvailableMb": 2048,
    "hysteresisMb": 512, "maxFrozenMinutes": 10, "maxFreezePerTick": 2,
    "groups": { "ai-high": { "priority": 8, "memoryMaxMb": null, "memoryHighMb": null, "freezable": true },
                "batch-low": { "priority": 2, "freezable": true } } }
  ```

  | 字段 | 默认 | 含义 |
  |---|---|---|
  | `autoFreeze` | false | 是否允许 daemon 自动冻结 |
  | `minAvailableMb` | 2048 | `MemAvailable` 低于该值时判定为内存压力 |
  | `hysteresisMb` | 512 | 回升到 `minAvailableMb + hysteresisMb` 才解冻（防抖） |
  | `maxFrozenMinutes` | 10 | 单组最长冻结时长，超时强制解冻 |
  | `maxFreezePerTick` | 2 | 每个 tick 最多新冻结的组数 |
  | `groups.<name>.priority` | 5 | 1..10，10 最高 |
  | `groups.<name>.freezable` | false | 只有显式配置为 true 的组才会被自动冻结 |
  | `groups.<name>.memoryMaxMb/memoryHighMb/swapMaxMb` | null | run 未用 CLI 覆盖时的默认限额 |

- **自动冻结规则**：`autoFreeze` 开启且 `MemAvailable < minAvailableMb` 时，按 priority 升序
  （同优先级按当前内存降序）冻结 `freezable=true` 的组，每 tick 最多 `maxFreezePerTick` 个；
  **最高优先级组永不自动冻结**，daemon 永不冻结自身所在 cgroup。
- **解冻规则**：`MemAvailable ≥ minAvailableMb + hysteresisMb`、冻结超过 `maxFrozenMinutes`、
  或组内已无进程（`populated=0`）时解冻。
- **恢复与安全**：daemon 启动时读账本恢复「由本工具冻结且已无压力/已超时」的组（读全部历史账本文件，
  不受 7 天窗口限制；写失败保留所有权并在下一轮重试）；正常退出时解冻本实例冻结的组；崩溃后遗留的冻结
  由下次启动恢复兜底。冻结是**可逆暂停**（`cgroup.freeze`，不是强杀），但被冻结的组在被解冻前不会推进。
- **手动操作**：`mempilot freeze --group G` / `mempilot unfreeze --group G|--all`（写账本，支持
  `--dry-run`）。`unfreeze --all` 默认只解冻本工具自有（账本最后一条有效记录为 freeze）的 scope；
  账本之外仍冻结的 scope 需要显式加 `--include-orphans`（Web 端为 `{"all":true,"includeOrphans":true}`）。
  账本写入失败会让动作报告 `error: ledger_write_failed` 并以非零退出（Web 返回 409）。

## Web 看板与 HTTP API（v0.81.0）

```bash
mempilot web                            # http://127.0.0.1:52718/，回环默认无需 token
mempilot web --open                     # 同时用 xdg-open 打开浏览器
mempilot web --host 0.0.0.0              # 非回环监听：自动生成/读取 <data>/node-token.txt
mempilot web --host 0.0.0.0 --token <T>  # 或显式指定 token
mempilot web --read-only                # 禁止 freeze/unfreeze POST
```

- **认证**：默认回环监听不要求 token；`--host` 为非回环地址时**强制**非空 Bearer token：
  未给 `--token` 时自动生成并写入 `<data>/node-token.txt`（类 Unix 上 0600）；`--token ""` 直接拒绝启动，
  非回环监听下 token 为空时所有 `/api` 请求一律 401。
- **端点**（camelCase，schemaVersion 1，错误体 `{"error":"..."}`）：

  | 方法 | 路径 | 说明 |
  |---|---|---|
  | GET | `/` | 内嵌看板（单文件，无 CDN） |
  | GET | `/api/node/health` | `{ok, version, readOnly}` |
  | GET | `/api/node/status` | 节点版本/只读/时间 + `StatusReport` + 生效 `PolicyConfig` |
  | GET | `/api/node/sessions?days=7&limit=50` | `SessionsReport` |
  | GET | `/api/node/history?hours=1&limit=240` | `{schemaVersion,count,snapshots[]}`（slice 历史） |
  | GET | `/api/node/policy` | 策略配置 + 活动 scope 的组/优先级/冻结状态 |
  | GET | `/api/node/policy/events?days=7&limit=100` | 策略账本事件 |
  | POST | `/api/node/freeze` `{"group":"G","reason":"..."}` | 冻结该组全部 scope |
  | POST | `/api/node/unfreeze` `{"group":"G"}`、`{"all":true}` 或 `{"all":true,"includeOrphans":true}` | 解冻（`all` 默认只自有） |

  401 缺/错 token；403 只读模式下写操作 / `forbidden_origin` / `forbidden_host`；404 未知路径；
  405 方法不符；400 坏 JSON/参数（含缺少 Host）；409 `apply_failed`（cgroup 写失败或账本写失败）；
  413 超过 64 KB；415 写请求 Content-Type 不是 `application/json`。
- **写请求防护**：所有 `/api` 写方法（POST/PUT/PATCH/DELETE）都在**读取 body 之前**无条件校验
  `Content-Type: application/json`、`Origin` 与 `Host` **完整同源（含端口）**、回环监听时 `Host`
  必须是回环名；空 body / 缺 `Content-Length` 的请求同样受校验。
- **安全边界**：默认只听 `127.0.0.1`，不需要 token；把端口暴露到局域网才需要 `--host 0.0.0.0`
  并强制 token，仍建议用 SSH 隧道而不是直接暴露。服务不做 HTTPS、没有用户体系，只提供冻结/解冻与只读数据，
  不提供远程命令执行或强杀。
- **systemd user unit 示例**（`~/.config/systemd/user/mempilot-web.service`）：

  ```ini
  [Unit]
  Description=MemPilot Linux compute node web dashboard

  [Service]
  ExecStart=%h/.local/bin/mempilot web --host 127.0.0.1 --port 52718
  Restart=on-failure

  [Install]
  WantedBy=default.target
  ```

  ```bash
  systemctl --user daemon-reload
  systemctl --user enable --now mempilot-web.service
  ```

## 数据目录与文件

- 目录优先级：`$MEMPILOT_DATA_DIR` → `$XDG_DATA_HOME/mempilot`（仅绝对路径）→ `~/.local/share/mempilot`。
- `sessions-yyyyMMdd.jsonl`：每次 `mempilot run` 一行 `SessionRecord`（JSONL，schemaVersion 1）。
- `history/scopes-yyyyMMdd.jsonl`：daemon 每个 tick 一行 `SliceSnapshot`（JSONL，schemaVersion 1）。
- `history/policy-yyyyMMdd.jsonl`：策略动作账本（freeze/unfreeze/restore，每行一个 `PolicyEvent`）。
- `policy.json`（可选）：策略组配置。
- `node-token.txt`：Web 服务在非回环监听时自动生成的 Bearer token（类 Unix 上 0600）。
- `mempilotd.lock`：daemon 单实例锁。
- 不联网、不写 wharf 目录、不修改托管命令以外的进程/文件（除自身数据目录与显式冻结/限额的托管 scope）。
- 记录包含 `argv` 与 `cwd`（便于审计）；数据只留在本机。

## JSON 契约（schemaVersion 1，camelCase，UTC ISO-8601）

不可用值一律 `null`，不写 0。字段名稳定；后续版本只允许新增可选字段。

`SessionRecord`（`sessions --json` 的 `sessions[]` 与 `run --json`）：

| 字段 | 类型 | 含义 |
|---|---|---|
| `schemaVersion` | int | 常量 1 |
| `id` | string | 会话短 id |
| `project` / `label` | string \| null | 可选标签 |
| `argv` | string[] | 实际执行的命令与参数 |
| `cwd` | string \| null | 启动时工作目录 |
| `unit` | string | cgroup scope 单元名 |
| `startUtc` / `endUtc` | string | UTC 时间戳 |
| `durationMs` | int | 耗时（毫秒） |
| `exitCode` | int | 子命令退出码 |
| `memoryMaxBytes` | int \| null | cgroup `memory.max` 上限；未设置或为 `max` 时 null |
| `memoryHighBytes` | int \| null | cgroup `memory.high` 软上限 |
| `swapMaxBytes` | int \| null | cgroup `memory.swap.max` |
| `policyGroup` | string \| null | 策略组名 |
| `priority` | int \| null | 优先级 1..10 |
| `peakMemoryBytes` | int \| null | 观测到的峰值内存（字节） |
| `avgMemoryBytes` | int \| null | 有效样本均值（字节） |
| `peakPids` | int \| null | 观测到的峰值进程数 |
| `cpuUsageUsec` | int \| null | cgroup `cpu.stat` 的 `usage_usec` |
| `sampleCount` | int | 实际观测到的样本数（0 表示未捕获到 scope） |

`sessions --json` 顶层：`{ "schemaVersion": 1, "count": N, "sessions": [ ... ] }`。

`status --json` 顶层：`schemaVersion`、`supported`、`slice`、`host`（`memTotalBytes` /
`memAvailableBytes` / `swapTotalBytes` / `swapFreeBytes`）、`sliceMemoryCurrentBytes`、
`sliceMemoryPeakBytes`、`scopes[]`（`unit`、`group`、`priority`、`memoryCurrentBytes`、`memoryPeakBytes`、
`memoryMaxBytes`、`memoryHighBytes`、`swapMaxBytes`、`cpuWeight`、`pidsCurrent`、`pidsPeak`、
`cpuUsageUsec`、`frozen`、`populated`、`oomKills`）、`note`（不支持/缺失原因，可为 null）。
`group`/`priority` 由 Web 层按 unit 名与 `policy.json` 解析后填写（CLI `status` 不填）。

`SliceSnapshot`（history JSONL 每行）：`schemaVersion`、`t`（UTC）、`sliceMemoryCurrentBytes`、
`sliceMemoryPeakBytes`、`scopes[]`（同上）。

`PolicyEvent`（history/policy JSONL 每行）：`schemaVersion`、`t`（UTC）、`action`
（`freeze` / `unfreeze` / `restore`）、`unit`、`group`、`priority`、`reason`、`availableMb`、
`result`（`ok` / `dry-run` / `error:...`）。

## 非目标（v0.81 范围）

- 不管理系统/root 进程，不假设 sudo；不自动纳入未通过 `mempilot run` 启动的进程。
- 不做 Linux 桌面原生 GUI（用内嵌 Web 看板替代）；不做 HTTPS/用户体系（token + SSH 隧道/内网）；
  不做逐进程流量统计。
- 不做强杀（只做可逆冻结）；不做 GPU 显存硬限制。
- 持久化安装用 `~/.local/bin` + systemd user unit（见上节示例）；linger 由用户自行决定
  （`loginctl enable-linger`，可能需要 polkit 授权）。
- `mempilot run` 的采样是**尽力而为**：极短命令可能在首次采样前退出，此时峰值为 `null`（不伪造 0）。
