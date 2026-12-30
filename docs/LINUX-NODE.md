# Linux 算力机节点（v0.101.0）

> English summary: [LINUX-NODE.en.md](LINUX-NODE.en.md)
>
> v0.101.0：**AMD GPU 观测 + 节点本地 GPU 租约 + 算力机共管**——`GpuProbe` 在 NVIDIA 不可用时回退
> AMD sysfs（`vendor=0x1002`、`mem_info_vram_total|used`、`unique_id`、`hwmon`/`gpu_busy_percent` 可选读取，
> `tool=amd-sysfs` / `vendor=amd`），进程列表可选调用 `rocm-smi --showpids`（不可用/无进程时 `processes=[]`
> 并写 `processNote`）；`GpuLeaseStore` 节点本地 GPU 租约（`run`/`jobs` 新增 `--gpu-mode shared|exclusive`、
> `--gpu-index N`，与 `--gpu-memory-mb`/`--project` 组合；shared 同项目按 max、exclusive 跨项目互斥、
> 512 MiB 预留、探测/用量不可读 fail-closed；TTL 3600s 半 TTL 续期，结束/终态/lost/过期释放）；
> `mempilot gpu leases` 与只读 `GET /api/node/gpu/leases`（meta 能力增 `gpu-leases`）；videoai
> `tela_remote.py` 与 model-hub `data/start_engine.sh` 提供显式开关包装（默认关闭，不改手动用法）。
> 真实机验证：WSL2（无 GPU → 显式不可用 + GPU 请求 fail-closed + dummy `run`）与 compute-160
> （AMD RX 7900 XTX `amd-sysfs`、dummy `run`/exclusive 冲突拦截/租约释放、隔离安装→真实 upgrade→
> uninstall 恢复 0.82.0）；真实 Linux NVIDIA 仍记为未验证。
>
> v0.98.0：**GPU 与深度隔离**——`nvidia-smi` GPU 观测（设备/显存/利用率/温度/功耗 + 进程→托管 unit 归属）、
> `GET /api/node/gpu`、`mempilot gpu`、`/api/node/meta` 增 `gpu` 能力与 `controllers[]`、提交时 GPU 设备可见性
> （`--gpu-devices` → `CUDA_VISIBLE_DEVICES`，软隔离）与显存准入（`--gpu-memory-mb`，fail-closed；无硬 VRAM 配额）、
> 深层 cgroup 限额（`--cpus`/`--memory-min-mb`/`--io-weight`）与更深的 scope 统计（throttled/oom/max 事件）；
> Windows 节点页新增只读 GPU 卡片。
> v0.97.0：**多机与远程管理**——Windows 多节点清单（每节点独立 token/写开关/nodeId 绑定）、多节点总览看板、
> 统一 `GET /api/node/meta`（nodeId/name/能力声明）、只读 `GET /api/node/jobs/logs`、默认关闭的
> `POST /api/node/jobs/cancel`（`node.json.web.allowRemoteCancel`）、`node.json.node.name`、
> `node-id.txt`、`mempilot token [--rotate]`、设置页节点管理。不做远程任意命令提交/自动调度。
> v0.96.0：**任务提交与限额**——transient service 后台作业（`mempilot jobs submit/list/show/logs/cancel/replay`）、
> `jobs-yyyyMMdd.jsonl` 终态不可覆盖、`logs/jobs/<id>.log` 轮转、`--timeout-seconds`、内存/CPU/pids 限额
> （`--cpu-percent`/`--pids-max` 与 `policy.json` 组默认）、`run`/jobs 采样时间线与回放、daemon reconcile lost、
> 只读 `/api/node/jobs` 与 Windows 节点页后台任务列表。
> v0.95.0：**单机可靠**——`node.json` 运行配置与热重载、运行日志与 JSONL 大小轮转、daemon 心跳/自恢复/
> `mempilot health`、doctor 增强、安装/升级/卸载脚本、Windows 节点页与 Web 看板健康状态。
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

Release 资产 `MemPilot-<ver>-linux-x64` 是自包含单文件 ELF（无需安装 .NET 运行时）。

**推荐：安装/升级/卸载脚本（v0.95.0，`tools/` 下，无需 root/sudo）**

```bash
# 安装：复制到 ~/.local/bin/mempilot（+ mempilotd 链接），写 systemd 用户单元并启动
bash tools/install-linux-node.sh --bin ./MemPilot-<ver>-linux-x64
# 可选参数：--prefix DIR / --unit-dir DIR / --data-dir DIR（写入 unit 的 MEMPILOT_DATA_DIR）
#           --web-host ADDR / --web-port N / --no-web / --no-daemon / --dry-run
# 升级：备份 mempilot.prev → 替换 → 重启已装单元 → is-active 校验；失败自动回滚并退出 1
bash tools/upgrade-linux-node.sh --bin ./MemPilot-<new>-linux-x64
# 卸载：停用并删除 unit 与二进制；默认保留数据目录，--purge-data 才删除数据
bash tools/uninstall-linux-node.sh [--purge-data]
```

- 生成的 `mempilotd.service` / `mempilot-web.service` 带 `Restart=always`、`RestartSec=3`、
  `KillSignal=SIGTERM`、`TimeoutStopSec=15`；默认 `ExecStart=<prefix>/mempilot daemon` 与
  `ExecStart=<prefix>/mempilot web`（参数走 `node.json`；传 `--web-host/--web-port` 时写进 web unit）。
- 脚本可重复执行（幂等重装）；`--dry-run` 只打印计划不落盘；测试可用 `--systemctl <cmd>` 注入与 `--allow-non-linux`。
- 真实 systemd/linger/cgroup 行为仍需在 Linux 主机上验证（本机 Windows 单测 + Git Bash 脚本实跑只覆盖文件与调用序列）。

**手动方式**：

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
             [--cpu-percent <N>] [--pids-max <N>]
             [--memory-min-mb <N>] [--cpus <list>] [--io-weight <N>]
             [--gpu-devices <list>] [--gpu-memory-mb <N>] [--gpu-mode shared|exclusive] [--gpu-index <N>]
             [--sample-ms <N>] [--json] [--pretty] -- <command> [args...]
mempilot status [--json] [--pretty]
mempilot sessions [--json] [--pretty] [--days N] [--limit N]
mempilot jobs submit [options] -- <command> [args...]
mempilot jobs list [--days N] [--limit N] [--status S] [--json] [--pretty]
mempilot jobs show <id> [--json] [--pretty]
mempilot jobs logs <id> [--tail N] [--json] [--pretty]
mempilot jobs cancel <id> [--json] [--pretty]
mempilot jobs replay <id> [--limit N] [--json] [--pretty]
mempilot daemon [--interval-seconds N] [--once] [--json] [--pretty]
                [--auto-freeze] [--no-policy] [--policy-dry-run] [--restore-orphans]
mempilot policy [--json] [--pretty]
mempilot freeze --group <name> [--reason R] [--dry-run] [--json] [--pretty]
mempilot unfreeze (--group <name> | --all [--include-orphans]) [--reason R] [--dry-run] [--json] [--pretty]
mempilot web [--port N] [--host ADDR] [--token T] [--read-only] [--open] [--json]
mempilot config [--json] [--pretty]
mempilot token [--rotate] [--json] [--pretty]
mempilot gpu [--json] [--pretty]
mempilot gpu leases [--json] [--pretty] [--data-dir <dir>]
mempilot health [--json] [--pretty]
mempilot logs [--tail N] [--json] [--pretty]
mempilot doctor [--json] [--pretty]
mempilot version
```

### `mempilot run`

通过 `systemd-run --user --scope` 在 `mempilot.slice` 下创建瞬态 cgroup v2 scope 运行命令：

```text
--user --scope --quiet --same-dir --expand-environment=no
--unit=mempilot-<group>-<yyyyMMddHHmmss>-<pid>-<rand>.scope --slice=mempilot.slice
[--property=MemoryMax=<bytes>] [--property=MemoryHigh=<bytes>]
[--property=MemorySwapMax=<bytes>] [--property=CPUWeight=<n>]
[--property=CPUQuota=<N>%] [--property=TasksMax=<N>]
[--property=MemoryMin=<bytes>] [--property=AllowedCPUs=<list>] [--property=IOWeight=<n>]
[--setenv=CUDA_VISIBLE_DEVICES=<list>] -- <command> [args...]
```

- `--group N`（默认 `default`）：策略组名，写进 unit 名，daemon 据此识别归属。
- `--priority N`（1..10）：优先级；未指定时取组配置，再退回 5。映射为 `CPUWeight = priority × 100`。
- `--memory-mb N`（可选，1..1048576）：设置 cgroup `memory.max` 上限（**是上限，不是预留/保证**）。
- `--memory-high-mb N`：设置 `memory.high`（软上限，超过时内核节流而非直接 OOM kill）。
- `--swap-max-mb N`：设置 `memory.swap.max`（0 表示禁用该组 swap）。
- `--sample-ms N`（默认 250，范围 50..60000）：命令运行期间轮询 scope 的
  `memory.current` / `memory.peak` / `memory.max` / `pids.current` / `pids.peak` / `cpu.stat`。
- `--cpu-percent N`（v0.96.0，1..100000）：设置 `CPUQuota=<N>%`（例如 50 = 半核）；`--pids-max N`
  （1..4194304）：设置 `TasksMax`（pids 上限）；均可由 `policy.json` 组默认提供，CLI 优先。
- `--memory-min-mb N`（v0.98.0，1..1048576）：设置 `MemoryMin=<bytes>`（`memory.min` 保护）。
- `--cpus <list>`（v0.98.0，如 `0-3,8`）：规范化后设置 `AllowedCPUs`（`cpuset.cpus`；需委托 cpuset 控制器）。
- `--io-weight N`（v0.98.0，1..10000）：设置 `IOWeight`（`io.weight`；需委托 io 控制器）。
- `--gpu-devices <list>`（v0.98.0，如 `0,1`）：仅暴露指定 GPU 给子命令（`CUDA_VISIBLE_DEVICES`；**软隔离，
  不是安全边界**，子进程可自行改写）；同时校验设备索引存在（探测不可用/不存在则拒绝）。
- `--gpu-memory-mb N`（v0.101.0，1..1048576）：获取节点本地 GPU 租约（`GpuLeaseStore`）：探测不可用、用量不可读、
  多卡未指定 `--gpu-index`、容量不足或 exclusive 跨项目冲突 → 拒绝启动（exit 1，fail-closed）；
  **不是运行时硬显存配额**。`--gpu-mode`（`shared` 默认 / `exclusive`）与 `--gpu-index N`
  （多卡必须显式；单卡自动；给 `--gpu-devices` 时必须属于其中之一）配合使用。
  shared 同项目按项目 max 计承诺、跨项目求和；exclusive 跨项目互斥（同项目可共存）；
  容量公式 `used + committed + req ≤ total − 512 MiB reserve`。租约默认 TTL 3600s，进程存活期间半 TTL
  续期；run 结束（含异常/启动失败）释放，jobs 终态/取消/超时/lost 释放；过期由 `ExpireStale` 回收。
  GPU 租约 id/模式/索引写入 `SessionRecord`/`JobRecord` 的 `gpuLeaseId`/`gpuMode`/`gpuIndex`。
  v0.98 旧的按所选设备空闲显存求和校验由上述租约准入取代；`--gpu-devices` 仍只做 `CUDA_VISIBLE_DEVICES`
  软隔离（不指定 `--gpu-index` 且多卡时按租约 fail-closed 拒绝）。
- 每个采样点还会追加到 `<data>/timelines-yyyyMMdd.jsonl`（`TimelineSample`，kind=session），供 `jobs replay <session-id>` 回放。
- 子命令的退出码原样返回。`--json` 输出本次会话记录 JSON（`--pretty` 缩进）。
- 结束时会话记录追加到 `<data dir>/sessions-yyyyMMdd.jsonl`。
- 采样口径：`peakMemoryBytes` 取观测到的 `memory.peak`/`memory.current` 最大值；
  `avgMemoryBytes` 为有 `memory.current` 样本的均值；`cpuUsageUsec` 取 `cpu.stat` 的 `usage_usec`（微秒）；
  从未观测到 scope（例如极短命令或启动失败）时相关字段为 `null`，**不写 0**；`sampleCount` 为实际观测次数。
  v0.98.0 起还会观测 `cpu.stat` 的 `throttled_usec`/`nr_throttled` 与 `memory.events` 的 `oom_kill`/`max`
  （记录 `cpuThrottledUsec`/`oomKills`/`memoryMaxEvents`），scope 状态额外输出 `cpus`/`memoryMinBytes`/
  `ioWeight`/`cpuThrottledCount`。

### `mempilot status`

只读实时扫描：`/proc/meminfo`（`MemTotal` / `MemAvailable` / `SwapTotal` / `SwapFree`）+ 用户 slice 下的
`mempilot.slice` 与当前活动 `.scope` 目录。不创建/写入任何文件。非 Linux 或无 cgroup v2/systemd 用户管理器时
JSON 中 `supported=false` 并返回退出码 1；不可用字段一律 `null`。

### `mempilot sessions`

读取最近 `--days`（默认 7）天的 `sessions-yyyyMMdd.jsonl`（每次最多 `--limit` 条，默认 50，最新在前）。
缺目录/无记录返回空列表（退出码 0）；坏行跳过；合并 `.1..N` 大小轮转文件。

### `mempilot jobs`（v0.96.0）

后台作业使用 **transient service**（`systemd-run --user --quiet --collect --unit=<unit>.service --slice=mempilot.slice`），
独立于提交者存活。unit 名与 scope 同规则（`mempilot-<group>-<ts>-<pid>-<rand>.service`），策略组同样适用。

- `jobs submit [--project/--label/--group/--priority/--memory-mb/--memory-high-mb/--swap-max-mb/
  --cpu-percent/--pids-max/--memory-min-mb/--cpus/--io-weight/--gpu-devices/--gpu-memory-mb/
  --gpu-mode/--gpu-index/--timeout-seconds/--sample-ms/--json/--pretty] -- <command> [args...]`：
  写 queued 记录前先做 GPU 租约准入（若显式请求显存；拒绝时不写 job、不写租约、不调用 systemd-run）；
  租约 id 记入 `JobRecord.gpuLeaseId`，worker 存活期间续期、任何终态/lost 释放；
  然后写 queued 记录并调用 systemd-run；service 主进程是 `mempilot jobs exec --job-id <id> --data-dir <dir>`
  worker，负责在 service cgroup 内启动命令、合并 stdout/stderr 到 `<data>/logs/jobs/<id>.log`
  （按 `node.json.jobs.logMaxBytes/logMaxFiles` 轮转）、采样写时间线、超时（`--timeout-seconds`，0=不限，
  默认取 `node.json.jobs.defaultTimeoutSeconds`，上限 `maxTimeoutSeconds`）杀进程树标 `timed_out`
  （exitCode 124）、SIGTERM 取消标 `canceled`（143）、正常结束标 `succeeded`/`failed`。
- 状态：`queued → running → succeeded|failed|canceled|timed_out|lost`；追加写入
  `<data>/jobs-yyyyMMdd.jsonl`（同一 id 读取最后一行）；**终态不可覆盖**（`TryAppendJob` 拒绝终态后的任何写入）。
- `jobs list [--days N] [--limit N] [--status S] [--json] [--pretty]`：按 id 去重的最新状态，创建时间倒序。
- `jobs show <id> [--json]`：单条作业详情；`jobs logs <id> [--tail N] [--json]`：合并日志尾部（默认 200 行）。
- `jobs cancel <id> [--json]`：`systemctl --user stop <unit>` 后落 `canceled` 终态（已是终态时拒绝并返回非零）。
- `jobs replay <id> [--limit N] [--json]`：回放该作业（或 run 会话 id）的采样时间线
  （`timelines-yyyyMMdd.jsonl`，`{id,kind,t,memoryBytes,pids,cpuUsageUsec}`）；`--limit` 默认 1000（取最后 N 条）。
- daemon 每 tick 对非终态且创建超过 `jobs.reconcileGraceSeconds`（默认 15s）、unit 已不在 `mempilot.slice`
  的作业标 `lost`（终态）；启动与跨日清理 jobs/timelines（`jobs.retentionDays`，默认 14 天）与旧 job 日志。

### `mempilot gpu`（v0.98.0；v0.101.0 增 AMD 与租约）

`mempilot gpu [--json] [--pretty]`：只读探测 GPU 快照。优先调用 `nvidia-smi` 查询 GPU 设备（索引/名称/UUID/显存
total/used/free/utilization/temperature/power）与计算进程；NVIDIA 不可用/无设备时回退 **AMD sysfs**
（`/sys/class/drm/cardN/device`：vendor `0x1002`、`mem_info_vram_total`/`mem_info_vram_used`、`unique_id`、
名称取 `product_name` 或 `uevent` 的 `PCI_SLOT_NAME`；`hwmon` 温度/功耗与 `gpu_busy_percent` 为可选读取，
不可读为 null），标识 `tool:"amd-sysfs"`、`vendor:"amd"`。AMD 进程列表可选调用 `rocm-smi --showpids`，
不可用/无进程时 `processes=[]` 并在 `processNote` 如实注明（如 `rocm-smi --showpids: no KFD processes`）。
进程 PID 仍按 `cgroup.procs` 映射到托管 unit。JSON 契约见下文 `GpuSnapshot`。两条探测路径都不可用时输出
`available=false` + `error`（不伪造 0），退出码 1；可用时退出码 0。

`mempilot gpu leases [--json] [--pretty] [--data-dir <dir>]`：只读列出节点本地未过期 active GPU 租约
（`gpu-leases.jsonl` 最新快照；不写盘、不回收过期项；回收由 run/jobs/reconciler 的 `ExpireStale` 完成）。

### `mempilot token`（v0.97.0）

`mempilot token [--rotate] [--json] [--pretty]`：查看 `<data>/node-token.txt` 的状态（路径/是否存在/长度），
或 `--rotate` 生成新的 64 位十六进制 token 并写回（0600）。**任何输出都不打印 token 值**；轮换后需重启
`mempilot-web.service` 生效。回环监听无需 token；非回环监听才需要。

### `mempilot config`（v0.95.0）

只读展示生效的 `node.json`（运行配置）与 `policy.json`（策略配置）、路径与来源（`default` / `file` / `invalid`）。
`--json` 输出 `{schemaVersion, dataDir, nodeConfigPath, nodeConfigSource, node, policyPath, policySource, policy}`。

### `mempilot health`（v0.95.0）

聚合 doctor 检查与 daemon 心跳（`<data>/health.json`）：`{schemaVersion, ok, status, generatedUtc, dataDir,
daemon, checks[]}`。`status`：`down`（doctor critical 失败）、`degraded`（守护未运行/心跳过期/连续错误/配置错误/
任一非 critical 检查失败）、`ok`（其余）。退出码只有 `ok` 为 0，`degraded`/`down` 为 1，参数错 2。

### `mempilot logs`（v0.95.0）

只读查看运行日志尾部（`<data>/logs/mempilotd.log` 与 `<data>/logs/web.log`，合并轮转文件，旧→新）：
`--tail N`（默认 50，1..2000）、`--json` 输出 `{schemaVersion, count, daemon[], web[]}`。

### `mempilot daemon`（即 `mempilotd` 模式）

常驻守护：每个 tick（`--interval-seconds` 默认取 `node.json` 的 `daemon.intervalSeconds`，否则 5，范围 1..3600）
扫描 `mempilot.slice`，把一行快照追加到 `<data dir>/history/scopes-yyyyMMdd.jsonl`，并按策略评估冻结/解冻
（动作写入 `history/policy-yyyyMMdd.jsonl`）。启动时及跨日时清理过期文件（sessions / history 天数来自
`node.json.retention`，默认 30 / 14 天）。`--once` 采样一次后退出（`--json` 输出该快照，策略事件写 stderr）。
`run` / `status` / `sessions` / `freeze` 不依赖 daemon。

**可靠性（v0.95.0）**：

- **心跳**：启动即写 `<data>/health.json`，每 tick 原子更新（临时文件 + rename，0600）：`pid`、`version`、
  `startedUtc`、`lastTickUtc`、`running`、`ticks`、`intervalSeconds`、`lastTickDurationMs`、`consecutiveErrors`、
  `lastError`、`configError`、`managerCgroup`、`policyMode`、`uncleanRestarts`、`updatedUtc`；正常退出写
  `running=false`；启动时若上次心跳 `running=true` 且旧 PID 不在 `/proc` 则 `uncleanRestarts+1`。
- **自恢复**：每 12 tick 或连续错误时重解析 systemd user manager cgroup，路径变化时原地更新（保留冻结所有权）；
  连续错误累计、成功归零，≥3 次写 degraded 日志；tick/策略/恢复异常只记录不退出；心跳/日志写失败 fail-soft。
- **配置热重载**：每 tick 检查 `policy.json` 与 `node.json` 变化（存在/长度/修改时间）→ 重新解析并生效
  （间隔、轮转参数、策略）；**坏文件保留上次有效配置**并写 `configError`/warn 日志，不静默回退默认。
- **运行日志**：`<data>/logs/mempilotd.log`（启动/停止/配置重载/恢复/错误/降级），按 1 MB × 3 份轮转。
- **systemd 自拉起**：安装脚本生成的 unit 使用 `Restart=always` + `RestartSec=3`；崩溃后由 systemd 拉起，
  启动恢复再按账本解冻/重建所有权。

策略选项：`--auto-freeze` 显式开启自动冻结（默认关闭；`policy.json` 的 `autoFreeze=true` 同样开启）；
`--no-policy` 完全关闭策略评估；`--policy-dry-run` 只打印决策不写 cgroup；
`--restore-orphans` 启动时连账本之外仍处于冻结的 scope 也解冻。
`policy` 是只读报告：非 Linux 上也输出完整 JSON（`note` 说明原因）并 exit 0；
需要 cgroup 的命令（`status` / `web` / `freeze` / `unfreeze` / `run` / `daemon`）在非 Linux 上 exit 1。
单实例锁：`<data dir>/mempilotd.lock`（长跑模式；`--once` 不取锁）。

systemd 用户单元示例（`~/.config/systemd/user/mempilotd.service`；v0.95.0 起推荐用
`tools/install-linux-node.sh` 自动生成，带 `Restart=always`）：

```ini
[Unit]
Description=MemPilot Linux compute node daemon

[Service]
ExecStart=%h/.local/bin/mempilot daemon
Restart=always
RestartSec=3
KillSignal=SIGTERM
TimeoutStopSec=15

[Install]
WantedBy=default.target
```

```bash
systemctl --user daemon-reload
systemctl --user enable --now mempilotd.service
# 查看状态：systemctl --user status mempilotd.service
```

## 运行配置（node.json，v0.95.0）

`<data dir>/node.json`（可选；缺失/坏文件回退默认值，缺字段用默认；范围在读取时钳制）：

```json
{
  "schemaVersion": 1,
  "node": { "name": "" },
  "daemon": { "intervalSeconds": 5 },
  "retention": { "sessionsDays": 30, "historyDays": 14, "maxJsonlBytes": 16777216, "maxJsonlFiles": 3 },
  "logging": { "maxBytes": 1048576, "maxFiles": 3 },
  "web": { "host": "127.0.0.1", "port": 52718, "readOnly": false, "allowRemoteCancel": false },
  "jobs": { "retentionDays": 14, "defaultTimeoutSeconds": 0, "maxTimeoutSeconds": 86400,
            "sampleIntervalMs": 1000, "logMaxBytes": 4194304, "logMaxFiles": 3,
            "reconcileGraceSeconds": 15 }
}
```

| 字段 | 默认 | 含义 |
|---|---|---|
| `node.name` | 空（回退主机名） | 节点展示名（去控制字符，最长 64）；`/api/node/meta` 的 `name`；空时回退主机名，再空 `"node"` |
| `daemon.intervalSeconds` | 5 | daemon 采样间隔（1..3600）；显式 `--interval-seconds` 优先 |
| `retention.sessionsDays` | 30 | `sessions-*.jsonl` 保留天数（1..3650） |
| `retention.historyDays` | 14 | `history/scopes-*` 与 `history/policy-*` 保留天数（1..3650） |
| `retention.maxJsonlBytes` | 16 MB | 单个 JSONL 超过此大小先轮转到 `.1`（16 KB..512 MB） |
| `retention.maxJsonlFiles` | 3 | JSONL 保留的轮转旧文件份数（1..20；加当前文件最多 4 份） |
| `logging.maxBytes` | 1 MB | 运行日志 `logs/*.log` 轮转阈值 |
| `logging.maxFiles` | 3 | 运行日志保留的轮转旧文件份数 |
| `web.host` / `web.port` / `web.readOnly` | `127.0.0.1` / 52718 / false | `mempilot web` 默认值；显式 `--host/--port/--read-only` 优先 |
| `web.allowRemoteCancel` | false | 允许 `POST /api/node/jobs/cancel` 远程取消本工具提交的作业；仍要求非只读 + token + 写请求防护 |
| `jobs.retentionDays` | 14 | `jobs-*.jsonl` / `timelines-*.jsonl` 保留天数与 job 日志清理（1..3650） |
| `jobs.defaultTimeoutSeconds` | 0 | `jobs submit` 未给 `--timeout-seconds` 时的默认超时（0=不限，≤ maxTimeoutSeconds） |
| `jobs.maxTimeoutSeconds` | 86400 | `jobs submit --timeout-seconds` 的上限（1..2592000） |
| `jobs.sampleIntervalMs` | 1000 | `jobs submit` 未给 `--sample-ms` 时的采样间隔（50..60000） |
| `jobs.logMaxBytes` / `jobs.logMaxFiles` | 4 MB / 3 | `logs/jobs/<id>.log` 大小轮转阈值与保留份数 |
| `jobs.reconcileGraceSeconds` | 15 | daemon 把消失 unit 的作业标 `lost` 前的宽限期（0..3600） |

- 职责分工：`policy.json` 管策略（autoFreeze/阈值/组），`node.json` 管运行参数；`mempilot config` 一次看清两者与来源。
- **热重载**：daemon 每 tick 检测两个文件的变化并自动生效；**坏文件保留上次有效配置**（`health.json` 的
  `configError` 与运行日志会记录），不会静默回退默认把自动冻结关掉；删除文件 = 回到默认（有效）。
- **轮转**：运行日志与 JSONL 都按大小轮转（旧→新 `.N` ... `.1`、当前文件）；读取合并轮转文件，保留期清理
  同时删除旧日期的轮转文件。`<data dir>/logs/{mempilotd,web}.log` 用 `mempilot logs` 查看。

`mempilot.slice` 在 scope 结束后可能作为空 slice 保留（systemd 瞬态 slice 语义，无害）；
需要清空可手动 `systemctl --user stop mempilot.slice`（只影响该 slice 下的托管 scope）。

## 策略组与冻结（L2）

- **组归属**：`run --group <name>` 把组写进 unit 名（`mempilot-<group>-<ts>-<pid>-<rand>.scope`）；
  v0.96.0 起后台作业是 `.service`，同一套命名与解析规则；L1 旧格式的 unit 视为 `default`。
  组名限 `[a-z0-9][a-z0-9_-]{0,31}`。
- **配置**：`<data dir>/policy.json`（可选；缺失或启动时坏文件用默认值并继续运行；v0.95.0 起运行中热重载，
  坏编辑保留上一次有效配置）：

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
  | `groups.<name>.memoryMaxMb/memoryHighMb/swapMaxMb` | null | run/jobs 未用 CLI 覆盖时的默认限额 |
  | `groups.<name>.cpuQuotaPercent` / `pidsMax` | null | v0.96.0：CPU 限额（CPUQuota 百分比 1..100000）与 pids 上限（TasksMax 1..4194304）默认值 |
  | `groups.<name>.memoryMinMb` / `cpus` / `ioWeight` | null | v0.98.0：深层隔离默认（memory.min MB / CPU 列表如 `"0-3,8"` / IOWeight 1..10000） |
  | `groups.<name>.gpuDevices` / `gpuMemoryMb` | null | v0.98.0：GPU 设备索引数组（如 `[0,1]`）与提交时显存准入 MB 默认值 |

- **自动冻结规则**：`autoFreeze` 开启且 `MemAvailable < minAvailableMb` 时，按 priority 升序
  （同优先级按当前内存降序）冻结 `freezable=true` 的组，每 tick 最多 `maxFreezePerTick` 个；
  **最高优先级组永不自动冻结**，daemon 永不冻结自身所在 cgroup。
  **v0.106.0 备注**：因此只配置一个组（它必然是最高优先级组）时 `autoFreeze` 永不生效——这是保留的安全语义；
  doctor 的 `policy-autofreeze` 检查会显式告警提示至少配置一个更低优先级的 `freezable` 组。
- **解冻规则**：`MemAvailable ≥ minAvailableMb + hysteresisMb`、冻结超过 `maxFrozenMinutes`、
  或组内已无进程（`populated=0`）时解冻。
- **恢复与安全**：daemon 启动时读账本恢复「由本工具冻结且已无压力/已超时」的组（读全部历史账本文件，
  不受 7 天窗口限制；写失败保留所有权并在下一轮重试）；正常退出时解冻本实例冻结的组；崩溃后遗留的冻结
  由下次启动恢复兜底。冻结是**可逆暂停**（`cgroup.freeze`，不是强杀），但被冻结的组在被解冻前不会推进。
- **手动操作**：`mempilot freeze --group G` / `mempilot unfreeze --group G|--all`（写账本，支持
  `--dry-run`）。`unfreeze --all` 默认只解冻本工具自有（账本最后一条有效记录为 freeze）的 scope；
  账本之外仍冻结的 scope 需要显式加 `--include-orphans`（Web 端为 `{"all":true,"includeOrphans":true}`）。
  账本写入失败会让动作报告 `error: ledger_write_failed` 并以非零退出（Web 返回 409）。

## Web 看板与 HTTP API（v0.81.0；v0.95.0 起默认值可配置 + 健康状态；v0.97.0 起统一 meta/作业日志/受控远程取消；v0.98.0 起 GPU 快照）

```bash
mempilot web                            # http://127.0.0.1:52718/，回环默认无需 token
mempilot web --open                     # 同时用 xdg-open 打开浏览器
mempilot web --host 0.0.0.0              # 非回环监听：自动生成/读取 <data>/node-token.txt
mempilot web --host 0.0.0.0 --token <T>  # 或显式指定 token
mempilot web --read-only                # 禁止 freeze/unfreeze POST
```

- 默认 host/port/readOnly 亦可写在 `node.json` 的 `web` 段；显式命令行参数优先。
- **认证**：默认回环监听不要求 token；`--host` 为非回环地址时**强制**非空 Bearer token：
  未给 `--token` 时自动生成并写入 `<data>/node-token.txt`（类 Unix 上 0600）；`--token ""` 直接拒绝启动，
  非回环监听下 token 为空时所有 `/api` 请求一律 401。
- **端点**（camelCase，schemaVersion 1，错误体 `{"error":"..."}`）：

  | 方法 | 路径 | 说明 |
  |---|---|---|
  | GET | `/` | 内嵌看板（单文件，无 CDN；v0.95.0 增健康 pill 与守护/心跳/运行时长/错误卡；v0.96.0 增后台任务表） |
  | GET | `/api/node/health` | 兼容 `{ok, version, readOnly}`；v0.95.0 增 `schemaVersion`、`nodeStatus`（ok/degraded/down）、`nowUtc`、`uptimeSeconds`、`daemon`（心跳评估视图；无心跳 `present=false`） |
  | GET | `/api/node/status` | 节点版本/只读/时间 + `StatusReport` + 生效 `PolicyConfig` |
  | GET | `/api/node/sessions?days=7&limit=50` | `SessionsReport` |
  | GET | `/api/node/jobs?days=7&limit=50[&status=S]` | v0.96.0：只读后台作业列表（按 id 去重最新状态，创建时间倒序；未知 status → 400） |
  | GET | `/api/node/meta` | v0.97.0：节点身份与能力声明（protocolVersion 2：`nodeId`/`name`/`version`/`readOnly`/`capabilities[]`/`writeCapabilities[]`/`startedUtc`/`nowUtc`）；v0.98.0 增 `gpu` 能力与 `controllers[]`（根 `cgroup.controllers`，排序去重）；v0.101.0 增 `gpu-leases` 能力 |
  | GET | `/api/node/gpu` | v0.98.0：只读 GPU 快照（设备 + 进程归属；`GpuSnapshot`；探测不可用返回 200 + `available=false`/`error`）；v0.101.0 支持 AMD sysfs 与 `processNote` |
  | GET | `/api/node/gpu/leases` | v0.101.0：只读节点本地 active GPU 租约（`{schemaVersion,count,leases[]}`，含 project/mode/gpuIndex/memoryMb/owner/startUtc/expiresUtc；过期项不返回、不写盘） |
  | GET | `/api/node/jobs/logs?id=<jobId>&tail=N` | v0.97.0：只读作业日志尾部（id 白名单；tail 默认 200，1..2000；`{schemaVersion,id,count,lines[]}`；未知 id 404） |
  | POST | `/api/node/jobs/cancel` `{"id":"<jobId>"}` | v0.97.0：远程取消本工具提交的作业（只 `systemctl --user stop` 该作业记录的 unit；需非只读 + `web.allowRemoteCancel=true`；403 `read_only`/`remote_cancel_disabled`；409 `already_terminal`/`cancel_failed`） |
  | GET | `/api/node/history?hours=1&limit=240` | `{schemaVersion,count,snapshots[]}`（slice 历史） |
  | GET | `/api/node/policy` | 策略配置 + 活动 scope 的组/优先级/冻结状态 |
  | GET | `/api/node/policy/events?days=7&limit=100` | 策略账本事件 |
  | POST | `/api/node/freeze` `{"group":"G","reason":"..."}` | 冻结该组全部 scope |
  | POST | `/api/node/unfreeze` `{"group":"G"}`、`{"all":true}` 或 `{"all":true,"includeOrphans":true}` | 解冻（`all` 默认只自有） |

  401 缺/错 token；403 只读模式下写操作 / `remote_cancel_disabled` / `forbidden_origin` / `forbidden_host`；404 未知路径；
  405 方法不符；400 坏 JSON/参数（含缺少 Host）；409 `apply_failed`（cgroup 写失败或账本写失败）/ `already_terminal` / `cancel_failed`；
  413 超过 64 KB；415 写请求 Content-Type 不是 `application/json`。
- **写请求防护**：所有 `/api` 写方法（POST/PUT/PATCH/DELETE）都在**读取 body 之前**无条件校验
  `Content-Type: application/json`、`Origin` 与 `Host` **完整同源（含端口）**、回环监听时 `Host`
  必须是回环名；空 body / 缺 `Content-Length` 的请求同样受校验。
- **安全边界**：默认只听 `127.0.0.1`，不需要 token；把端口暴露到局域网才需要 `--host 0.0.0.0`
  并强制 token，仍建议用 SSH 隧道而不是直接暴露。服务不做 HTTPS、没有用户体系，只提供冻结/解冻与只读数据，
  不提供远程命令执行或强杀。v0.97.0：`web.allowRemoteCancel` 默认关闭；开启后只允许按 jobId 停止本工具记录的作业
  unit（不接受任意命令/unit），并提供只读作业日志；token 可用 `mempilot token --rotate` 轮换（不打印 token 值）；
  `node-id.txt` 的 nodeId 供客户端防错连（不是凭据）。多节点注册/看板在 Windows 客户端，节点自身仍是单节点看板。
  v0.98.0：`CUDA_VISIBLE_DEVICES` 为**软隔离**（子进程可自行改写，不是安全边界）；GPU 显存准入只是提交前检查，
  不是运行时强制；GPU 观测只调用 `nvidia-smi`，无 root/MIG 时不做硬显存配额。v0.101.0：GPU 观测增 AMD sysfs
  （可选 `rocm-smi --showpids` 只读）；节点本地 GPU 租约仍是**节点内准入协调**，不是内核/设备级显存强制；
  `/api/node/gpu/leases` 只读（不提供远程租约写接口）。
- **systemd user unit 示例**（`~/.config/systemd/user/mempilot-web.service`；推荐用安装脚本生成）：

  ```ini
  [Unit]
  Description=MemPilot Linux compute node web dashboard

  [Service]
  ExecStart=%h/.local/bin/mempilot web --host 127.0.0.1 --port 52718
  Restart=always
  RestartSec=3

  [Install]
  WantedBy=default.target
  ```

  ```bash
  systemctl --user daemon-reload
  systemctl --user enable --now mempilot-web.service
  ```

## doctor 检查项（v0.95.0 增强；v0.98.0 增 gpu）

除原有 8 项（`os-linux`、`cgroup-v2`、`user-manager`、`delegated-controllers`、`cgroup-freeze`、
`systemd-run`、`data-dir`、`policy-config`）外新增（均非 critical，不改变 doctor 总 `Ok` 口径）：

| 检查 | 说明 |
|---|---|
| `node-config` | `node.json` 是否存在/可解析（坏文件提示回退默认） |
| `data-dir-writable` | 数据目录已存在时做临时写探针并删除 |
| `disk-space` | 数据目录所在文件系统剩余空间（< 100 MB 提示） |
| `daemon-heartbeat` | `health.json` 状态：运行中/已停止/心跳过期（含阈值）/PID 不在/连续错误/配置错误/上次异常退出 |
| `systemd-units` | 用户 unit 文件是否存在 + `systemctl --user is-active`；未安装提示运行安装脚本 |
| `linger` | `loginctl show-user <user> -p Linger --value`；`no` 时提示 `loginctl enable-linger <user>` |
| `gpu`（v0.98.0；v0.101.0 增 AMD） | `nvidia-smi` 或 AMD sysfs 可探测的设备数（detail 形如 `1 device(s) via amd-sysfs`），或不可用原因（非 critical，不改变 doctor 总 Ok） |
| `policy-autofreeze`（v0.106.0） | `autoFreeze=true` 但没有任何可冻结候选组（如单组配置）时告警；非 critical，不改变 doctor 总 Ok |
| `node-config` 等 | 非 Linux 上 `systemd-units`/`linger` 标记 `not checked (not Linux)` |

## 运行日志与数据文件

- 目录优先级：`$MEMPILOT_DATA_DIR` → `$XDG_DATA_HOME/mempilot`（仅绝对路径）→ `~/.local/share/mempilot`。
- `sessions-yyyyMMdd.jsonl`：每次 `mempilot run` 一行 `SessionRecord`（JSONL，schemaVersion 1）；
  超过 `retention.maxJsonlBytes` 轮转 `.1`..`.N`。
- `jobs-yyyyMMdd.jsonl`（v0.96.0）：后台作业 `JobRecord`（状态追加行，同 id 取最后一行；终态不可覆盖）；
  按 `jobs.retentionDays`（默认 14 天）清理，JSONL 大小轮转。
- `timelines-yyyyMMdd.jsonl`（v0.96.0）：run/jobs 采样时间线 `TimelineSample`；同上保留/轮转。
- `logs/jobs/<id>.log`（v0.96.0）：后台作业合并 stdout/stderr；按 `jobs.logMaxBytes`（默认 4 MB）× `logMaxFiles`（默认 3）轮转。
- `history/scopes-yyyyMMdd.jsonl`：daemon 每个 tick 一行 `SliceSnapshot`（JSONL，schemaVersion 1）；同上轮转。
- `history/policy-yyyyMMdd.jsonl`：策略动作账本（freeze/unfreeze/restore，每行一个 `PolicyEvent`）；同上轮转。
- `policy.json`（可选）：策略组配置。
- `node.json`（可选，v0.95.0）：运行配置（采样间隔/保留期/日志轮转/web 默认/jobs；v0.96.0 起含 jobs，v0.97.0 起含 `node.name` 与 `web.allowRemoteCancel`）。
- `health.json`（v0.95.0）：daemon 心跳快照（原子写，0600）。
- `logs/mempilotd.log` / `logs/web.log`（v0.95.0）：运行日志，按 `logging.*` 轮转（`.1`..`.N`，0600）。
- `node-token.txt`：Web 服务在非回环监听时自动生成的 Bearer token（类 Unix 上 0600）；可用 `mempilot token --rotate` 轮换（不打印 token 值）。
- `node-id.txt`（v0.97.0）：稳定节点身份（`n-` + 16 位小写十六进制，0600，自动生成，不随 `node.json` 改动）；用于客户端 nodeId 绑定与错连检测。
- 无新增持久化文件（v0.98.0）：GPU 快照按需从 `nvidia-smi` 查询、不落盘；会话/作业记录新增深层限额与观测字段（见 JSON 契约）。
- `gpu-leases.jsonl`（v0.101.0）：节点本地 GPU 租约账本（追加行、同 id 取最后一行；active/released/expired；
  含 project/mode/gpuIndex/memoryMb/ownerKind/ownerId/ownerPid/unit/startUtc/expiresUtc/endUtc/endReason；0600）；
  `gpu-leases.lock` 为跨进程互斥锁文件（不存数据）。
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
| `cpuQuotaPercent` | int \| null | v0.96.0：CPU 限额（`CPUQuota` 百分比） |
| `pidsMax` | int \| null | v0.96.0：pids 上限（`TasksMax`） |
| `memoryMinBytes` | int \| null | v0.98.0：`memory.min` 保护（`MemoryMin`） |
| `cpus` | string \| null | v0.98.0：CPU 列表（`AllowedCPUs` / `cpuset.cpus`） |
| `ioWeight` | int \| null | v0.98.0：IOWeight（`io.weight`） |
| `gpuDevices` | int[] \| null | v0.98.0：GPU 设备索引（`CUDA_VISIBLE_DEVICES` 软隔离） |
| `gpuMemoryMb` | int \| null | v0.98.0：提交时 GPU 显存准入请求（v0.101.0 起为 GPU 租约显存 MB） |
| `gpuMode` / `gpuIndex` / `gpuLeaseId` | string/int/string \| null | v0.101.0：GPU 租约模式（shared/exclusive）、目标索引、租约 id |
| `policyGroup` | string \| null | 策略组名 |
| `priority` | int \| null | 优先级 1..10 |
| `peakMemoryBytes` | int \| null | 观测到的峰值内存（字节） |
| `avgMemoryBytes` | int \| null | 有效样本均值（字节） |
| `peakPids` | int \| null | 观测到的峰值进程数 |
| `cpuUsageUsec` | int \| null | cgroup `cpu.stat` 的 `usage_usec` |
| `sampleCount` | int | 实际观测到的样本数（0 表示未捕获到 scope） |
| `cpuThrottledUsec` / `oomKills` / `memoryMaxEvents` | int \| null | v0.98.0：观测到的 `cpu.stat` `throttled_usec`、`memory.events` `oom_kill`/`max` 最大值 |

`sessions --json` 顶层：`{ "schemaVersion": 1, "count": N, "sessions": [ ... ] }`。

`status --json` 顶层：`schemaVersion`、`supported`、`slice`、`host`（`memTotalBytes` /
`memAvailableBytes` / `swapTotalBytes` / `swapFreeBytes`）、`sliceMemoryCurrentBytes`、
`sliceMemoryPeakBytes`、`scopes[]`（`unit`、`group`、`priority`、`memoryCurrentBytes`、`memoryPeakBytes`、
`memoryMaxBytes`、`memoryHighBytes`、`swapMaxBytes`、`cpuWeight`、`pidsCurrent`、`pidsPeak`、
`cpuUsageUsec`、`frozen`、`populated`、`oomKills`、`memoryMinBytes`、`cpus`、`ioWeight`、`cpuThrottledUsec`、
`cpuThrottledCount`、`memoryMaxEvents`）、`note`（不支持/缺失原因，可为 null）。
`group`/`priority` 由 Web 层按 unit 名与 `policy.json` 解析后填写（CLI `status` 不填）。

`SliceSnapshot`（history JSONL 每行）：`schemaVersion`、`t`（UTC）、`sliceMemoryCurrentBytes`、
`sliceMemoryPeakBytes`、`scopes[]`（同上）。

`PolicyEvent`（history/policy JSONL 每行）：`schemaVersion`、`t`（UTC）、`action`
（`freeze` / `unfreeze` / `restore`）、`unit`、`group`、`priority`、`reason`、`availableMb`、
`result`（`ok` / `dry-run` / `error:...`）。

`JobRecord`（jobs JSONL 每行、`jobs list/show --json` 的 `jobs[]` / `job`）：`schemaVersion`、`id`、
`project` / `label`、`argv`、`cwd`、`unit`、`policyGroup`、`priority`、`status`
（`queued`/`running`/`succeeded`/`failed`/`canceled`/`timed_out`/`lost`）、`createdUtc`、`startedUtc`、
`endedUtc`、`durationMs`、`exitCode`、`workerPid`、`memoryMaxBytes`/`memoryHighBytes`/`swapMaxBytes`、
`cpuQuotaPercent`、`pidsMax`、`memoryMinBytes`、`cpus`、`ioWeight`、`gpuDevices`、`gpuMemoryMb`、
`gpuMode`、`gpuIndex`、`gpuLeaseId`、`timeoutSeconds`、
`sampleIntervalMs`、`peakMemoryBytes`、`avgMemoryBytes`、`peakPids`、`cpuUsageUsec`、`sampleCount`、
`cpuThrottledUsec`、`oomKills`、`memoryMaxEvents`、`error`。`jobs list --json` 顶层：
`{schemaVersion, count, jobs[]}`；`jobs show --json`：`{schemaVersion, job}`。

`TimelineSample`（timelines JSONL 每行）：`schemaVersion`、`id`（job 或 session id）、`kind`
（`job`/`session`）、`t`（UTC）、`memoryBytes`、`pids`、`cpuUsageUsec`。`jobs replay --json` 顶层：
`{schemaVersion, id, kind, count, truncated, timeline[], summary{status?, exitCode, durationMs,
peakMemoryBytes, avgMemoryBytes, peakPids, cpuUsageUsec, sampleCount}}`。

`/api/node/jobs` 顶层：`{schemaVersion, count, jobs[]}`（`JobRecord` 最新状态，创建时间倒序）。

`/api/node/meta` 顶层：`{schemaVersion, protocolVersion, nodeId, name, version, readOnly, capabilities[],
writeCapabilities[], controllers[], startedUtc, nowUtc}`。`capabilities` 列只读端点（health/status/sessions/jobs/
job-logs/history/policy/policy-events/gpu/gpu-leases）；`writeCapabilities` 在非只读时含 `freeze`/`unfreeze`，
`web.allowRemoteCancel=true` 时再含 `job-cancel`；只读节点为空；`controllers` 为根 `cgroup.controllers`（排序去重，v0.98.0）。

`/api/node/jobs/logs` 顶层：`{schemaVersion, id, count, lines[]}`（同 CLI `jobs logs --json`）。

`/api/node/jobs/cancel` 成功：`{schemaVersion, id, status:"canceled", job}`（`job` 为 `JobRecord` 最新终态）。

`GpuSnapshot`（`mempilot gpu --json` 与 `/api/node/gpu`）：`{schemaVersion, available, tool, vendor, t, devices[],
processes[], processNote?, error}`（`tool` 为 `nvidia-smi` 或 `amd-sysfs`，`vendor` 为 `nvidia`/`amd`；`processNote`
在 AMD 进程列表缺失时给出原因，省略/null 表示无备注）。`devices[]`：`index`、`name`、`uuid`、`memoryTotalBytes`/`memoryUsedBytes`/`memoryFreeBytes`、
`utilizationGpuPercent`、`utilizationMemoryPercent`、`temperatureC`、`powerDrawW`、`powerLimitW`；`processes[]`：
`pid`、`gpuIndex`、`gpuUuid`、`usedMemoryBytes`、`unit`（归属托管单元，非托管为 null）。探测不可用时
`available=false` 且 `error` 给出原因（`devices`/`processes` 为空数组）。

`GpuLeaseRecord`（`gpu-leases.jsonl` 每行 / `/api/node/gpu/leases` 的 `leases[]`）：`schemaVersion`、`id`、
`project`、`mode`（`shared`/`exclusive`）、`gpuIndex`、`memoryMb`、`ownerKind`（`run`/`job`）、`ownerId`、
`ownerPid`、`unit`、`status`（`active`/`released`/`expired`）、`startUtc`、`expiresUtc`、`endUtc`、`endReason`。
`/api/node/gpu/leases` 顶层：`{schemaVersion, count, leases[]}`（只含 active 且未过期）。

## GPU 租约与算力机接入（v0.101.0）

- **准入规则**：与 Windows 租约对齐——shared 同项目按项目 max 计承诺（匿名项目各自独立键）、跨项目求和；
  exclusive 跨项目互斥（同项目可共存）；容量 `used + committed + req ≤ total − 512 MiB reserve`；
  探测不可用/用量不可读/多卡未指定 `--gpu-index`/索引不存在 → fail-closed。跨进程用 `gpu-leases.lock` 串行化。
- **生命周期**：`run` 启动子进程前获取；`jobs submit` 写 job 前获取（失败不落 job）；worker/run 存活期间
  每 30 秒检查并在剩余 ≤ 半 TTL 时续期；run 退出（含异常/启动失败）、job 任意终态、reconciler 标 lost、
  卸载/取消后释放；过期租约由 `ExpireStale`（acquire/release/renew/reconciler 触发）写 `expired` 终态。
- **只读观测**：`mempilot gpu leases` 与 `GET /api/node/gpu/leases`；`/api/node/meta` 能力 `gpu-leases`。
- **videoai 接入**（`vops/src/vops/produce/tela_remote.py`）：默认关闭；设 `VOPS_TELA_GPU_LEASE=1` 或
  `engine.tela.gpuLease=true/对象` 启用，显存必填（`engine.tela.gpuLeaseMb` / `gpuLease.memoryMb` /
  `VOPS_TELA_GPU_LEASE_MB`），可选 `gpuLeaseMode`（默认 exclusive）、`gpuLeaseIndex`（默认 0）、
  `project`（默认 videoai）、`mempilotBin`（默认 mempilot）；远端命令变为
  `mempilot run --project ... --gpu-memory-mb ... --gpu-mode ... --gpu-index ... -- <tela>`。
- **model-hub 接入**（`data/start_engine.sh`）：默认关闭；设 `MEMPILOT_GPU_LEASE=1` +
  `MEMPILOT_GPU_MEMORY_MB=<MB>` 启用（可选 `MEMPILOT_GPU_MODE`/`MEMPILOT_GPU_INDEX`/`MEMPILOT_PROJECT`/
  `MEMPILOT_BIN`），start 的引擎命令经 `setsid --fork mempilot run ... -- <引擎>` 包装；
  引擎退出/被 stop 时释放租约；未设置环境变量时行为与旧版完全一致。
- **边界**：租约是节点内提交前协调，不是内核/设备级 VRAM 硬上限；不管理未通过本工具启动的进程；
  `/api/node/gpu/leases` 只读，无远程租约写接口。

## 非目标（v0.101 范围）

- v0.101 不增加 GPU 显存硬配额（无 root/MIG 无法强制）、不做 Intel 探测/ROCm 指标持久化、
  不做 GPU 历史持久化/远程 GPU 限额 POST；GPU 设备可见性为软隔离；不做跨机控制面/Coordinator 实现；
  真实 Linux NVIDIA 路径未在本轮验证（单测覆盖解析/准入；AMD sysfs 已在 compute-160 实测）。
- v0.98 不做 GPU 显存硬配额（无 root/MIG 无法强制）、不做 AMD/ROCm/Intel 探测（`tool`/`vendor` 已预留）、
  不做 GPU 历史持久化/远程 GPU 限额 POST；GPU 设备可见性为软隔离；不做跨机控制面/Coordinator 实现。
- v0.97 不做远程任意命令提交（保持 v0.81「不提供远程命令执行」边界）、不做自动调度/Coordinator、
  不做 HTTPS/用户体系；多节点看板只在 Windows 客户端，节点 Web 看板仍是单节点本地看板。
- 不管理系统/root 进程，不假设 sudo；不自动纳入未通过 `mempilot run` 启动的进程。
- 不做 Linux 桌面原生 GUI（用内嵌 Web 看板替代）；不做 HTTPS/用户体系（token + SSH 隧道/内网）；
  不做逐进程流量统计。
- 不做强杀（只做可逆冻结）；不做 GPU 显存硬限制。
- 持久化安装用 `~/.local/bin` + systemd user unit（见上节示例）；linger 由用户自行决定
  （`loginctl enable-linger`，可能需要 polkit 授权）。
- `mempilot run` 的采样是**尽力而为**：极短命令可能在首次采样前退出，此时峰值为 `null`（不伪造 0）。
- v0.96 不做服务端排队调度器/优先级抢占队列：`jobs submit` 直接启动 transient service；CPU/pids 限额依赖
  systemd `CPUQuota`/`TasksMax`，不做实时硬隔离；真实 systemd 的 transient service/超时/取消行为待真实 Linux 机验证。
