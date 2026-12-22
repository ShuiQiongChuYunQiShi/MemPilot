# Linux 算力机节点（v0.79.0 L1）

> English summary: [LINUX-NODE.en.md](LINUX-NODE.en.md)
>
> v0.79.0 的 Linux 算力机 L1：**用户态托管观测与会话记录**。只提供 CLI + JSON，
> 不提供 Web/TUI 可视化（留待后续版本）。不做 root 级或系统进程管理、不做 GPU 硬限、
> 不做冻结/策略组/自动恢复（v0.80 L2）。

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
mempilot run [--project <name>] [--label <name>] [--memory-mb <N>] [--sample-ms <N>] [--json] [--pretty] -- <command> [args...]
mempilot status [--json] [--pretty]
mempilot sessions [--json] [--pretty] [--days N] [--limit N]
mempilot daemon [--interval-seconds N] [--once] [--json] [--pretty]
mempilot doctor [--json] [--pretty]
mempilot version
```

### `mempilot run`

通过 `systemd-run --user --scope` 在 `mempilot.slice` 下创建瞬态 cgroup v2 scope 运行命令：

```text
--user --scope --quiet --same-dir --expand-environment=no
--unit=mempilot-<yyyyMMddHHmmss>-<pid>-<rand>.scope --slice=mempilot.slice
[--property=MemoryMax=<bytes>] -- <command> [args...]
```

- `--memory-mb N`（可选，1..1048576）：设置 cgroup `memory.max` 上限（**是上限，不是预留/保证**）。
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
把一行快照追加到 `<data dir>/history/scopes-yyyyMMdd.jsonl`。启动时及跨日时清理过期文件
（sessions 保留 30 天，history/scopes 保留 14 天）。`--once` 采样一次后退出（`--json` 输出该快照）。
不依赖 daemon 才能使用 `run` / `status` / `sessions`。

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

## 数据目录与文件

- 目录优先级：`$MEMPILOT_DATA_DIR` → `$XDG_DATA_HOME/mempilot`（仅绝对路径）→ `~/.local/share/mempilot`。
- `sessions-yyyyMMdd.jsonl`：每次 `mempilot run` 一行 `SessionRecord`（JSONL，schemaVersion 1）。
- `history/scopes-yyyyMMdd.jsonl`：daemon 每个 tick 一行 `SliceSnapshot`（JSONL，schemaVersion 1）。
- 不联网、不写 wharf 目录、不修改托管命令以外的进程/文件（除自身数据目录）。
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
| `peakMemoryBytes` | int \| null | 观测到的峰值内存（字节） |
| `avgMemoryBytes` | int \| null | 有效样本均值（字节） |
| `peakPids` | int \| null | 观测到的峰值进程数 |
| `cpuUsageUsec` | int \| null | cgroup `cpu.stat` 的 `usage_usec` |
| `sampleCount` | int | 实际观测到的样本数（0 表示未捕获到 scope） |

`sessions --json` 顶层：`{ "schemaVersion": 1, "count": N, "sessions": [ ... ] }`。

`status --json` 顶层：`schemaVersion`、`supported`、`slice`、`host`（`memTotalBytes` /
`memAvailableBytes` / `swapTotalBytes` / `swapFreeBytes`）、`sliceMemoryCurrentBytes`、
`sliceMemoryPeakBytes`、`scopes[]`（`unit`、`memoryCurrentBytes`、`memoryPeakBytes`、`memoryMaxBytes`、
`pidsCurrent`、`pidsPeak`、`cpuUsageUsec`）、`note`（不支持/缺失原因，可为 null）。

`SliceSnapshot`（history JSONL 每行）：`schemaVersion`、`t`（UTC）、`sliceMemoryCurrentBytes`、
`sliceMemoryPeakBytes`、`scopes[]`（同上）。

## 非目标（v0.79 L1）

- 不管理系统/root 进程，不假设 sudo；不自动纳入未通过 `mempilot run` 启动的进程。
- 不做策略组/优先级/冻结/自动恢复/强杀（v0.80 L2 再立项）。
- 不做 Web/TUI 可视化、不做远程 API/HTTP、不做逐进程流量统计。
- 不承诺 GPU 显存硬限制；GPU 观测留待后续。
- `mempilot run` 的采样是**尽力而为**：极短命令可能在首次采样前退出，此时峰值为 `null`（不伪造 0）。
