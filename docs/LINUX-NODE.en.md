# Linux compute node (v0.101.0)

> Chinese main version: [LINUX-NODE.md](LINUX-NODE.md).

v0.101.0: **AMD GPU observation + node-local GPU leases + compute-host co-management** — `GpuProbe`
falls back to AMD sysfs when NVIDIA is unavailable (`vendor=0x1002`, `mem_info_vram_total|used`,
`unique_id`, optional `hwmon`/`gpu_busy_percent`; `tool=amd-sysfs` / `vendor=amd`), with optional
`rocm-smi --showpids` process list (`processes=[]` + `processNote` when unavailable/empty);
`GpuLeaseStore` holds node-local GPU leases (`run`/`jobs` add `--gpu-mode shared|exclusive` and
`--gpu-index N` alongside `--gpu-memory-mb`/`--project`; shared same-project max, cross-project
`exclusive` mutex, 512 MiB reserve, fail-closed on probe/usage/multi-GPU ambiguity; 3600 s TTL,
half-TTL renewal, released on end/terminal/lost/expiry); `mempilot gpu leases` and read-only
`GET /api/node/gpu/leases` (meta capability `gpu-leases`); explicit opt-in wrappers in videoai
`tela_remote.py` and model-hub `data/start_engine.sh` (off by default; manual usage unchanged).
Real-host verification: WSL2 (no GPU → explicit unavailable + GPU request fail-closed + dummy `run`)
and compute-160 (AMD RX 7900 XTX via `amd-sysfs`, dummy `run`, exclusive conflict rejection, lease
release, isolated install → real upgrade → uninstall restoring 0.82.0); real Linux NVIDIA remains
unverified.
v0.98.0: **GPU and deep isolation** — read-only `nvidia-smi` GPU observation (devices / memory / utilization /
temperature / power + process attribution to managed units), `GET /api/node/gpu`, `mempilot gpu`, `gpu` capability
and `controllers[]` in `/api/node/meta`, submit-time GPU device visibility (`--gpu-devices` -> `CUDA_VISIBLE_DEVICES`,
soft isolation) and VRAM admission (`--gpu-memory-mb`, fail-closed; no hard VRAM quota), deeper cgroup limits
(`--cpus`/`--memory-min-mb`/`--io-weight`) with extra scope stats (throttled/oom/max events), and a read-only GPU
card on the Windows node page.
v0.97.0: **multi-node and remote management** — Windows multi-node registry (per-node token / write
switch / nodeId binding), multi-node overview dashboard, unified `GET /api/node/meta` (nodeId / name /
capabilities), read-only `GET /api/node/jobs/logs`, opt-in `POST /api/node/jobs/cancel`
(`node.json.web.allowRemoteCancel`), `node.json.node.name`, `node-id.txt`, `mempilot token [--rotate]`,
and node management in Settings. No remote arbitrary command submission or auto scheduling.
v0.96.0: **background jobs and limits** — transient-service jobs (`mempilot jobs
submit/list/show/logs/cancel/replay`), immutable terminal job records in `jobs-yyyyMMdd.jsonl`,
`logs/jobs/<id>.log` rotation, `--timeout-seconds`, memory/CPU/pids limits (`--cpu-percent` /
`--pids-max` and `policy.json` group defaults), sampled timeline replay, daemon lost reconciliation,
read-only `/api/node/jobs`, and a background-jobs table on the Windows compute-node page.
v0.95.0: **single-node reliability** — `node.json` runtime configuration with hot reload, run logs and
JSONL size rotation, daemon heartbeat / self-recovery / `mempilot health`, enhanced doctor, install /
upgrade / uninstall scripts, and health status on the Windows compute-node page and web dashboard.
v0.81.0: **visualization and remote control** on top of L1 observation and L2 policy
(policy groups / priorities / freeze and auto-restore). `mempilot web` serves an embedded web
dashboard plus a local HTTP API, and the Windows MemPilot "Compute node" page can observe a node
remotely and freeze/unfreeze policy groups. Binds `127.0.0.1` by default; a non-loopback listener
requires a Bearer token. No root/system process management, no GPU hard limits, no native Linux
desktop GUI. compute-160 may now be installed persistently (`~/.local/bin` + systemd user units;
linger depends on authorization).

## Requirements

- Linux x64 with unified cgroup v2 (`/sys/fs/cgroup/cgroup.controllers`, `/proc/self/cgroup` `0::...`).
- Reachable systemd user manager with `cpu memory pids` delegated to the user slice
  (`systemctl --user show -p ControlGroup --value` returns a path).
- `systemd-run` on `PATH`; `systemd-run --user --scope --slice=...` works without root/sudo.
- With `Linger=no`, user services stop after logout; enabling linger (`loginctl enable-linger $USER`)
  is optional and may require polkit authorization — MemPilot never enables it automatically.

## Download and install

Release asset `MemPilot-<ver>-linux-x64` is a self-contained single-file ELF (no .NET runtime needed).

**Recommended: install / upgrade / uninstall scripts (v0.95.0, under `tools/`, no root/sudo)**

```bash
# install: copy to ~/.local/bin/mempilot (+ mempilotd link), write systemd user units and start them
bash tools/install-linux-node.sh --bin ./MemPilot-<ver>-linux-x64
# options: --prefix DIR / --unit-dir DIR / --data-dir DIR (writes MEMPILOT_DATA_DIR into the units)
#          --web-host ADDR / --web-port N / --no-web / --no-daemon / --dry-run
# upgrade: back up mempilot.prev -> replace -> restart installed units -> is-active check; rolls back on failure
bash tools/upgrade-linux-node.sh --bin ./MemPilot-<new>-linux-x64
# uninstall: stop/disable and remove units and binaries; keeps the data dir unless --purge-data is given
bash tools/uninstall-linux-node.sh [--purge-data]
```

- Generated `mempilotd.service` / `mempilot-web.service` use `Restart=always`, `RestartSec=3`,
  `KillSignal=SIGTERM`, `TimeoutStopSec=15`; default `ExecStart=<prefix>/mempilot daemon` and
  `ExecStart=<prefix>/mempilot web` (options come from `node.json`; `--web-host/--web-port` are written
  into the web unit when given).
- The scripts are idempotent; `--dry-run` prints the plan without writing; tests can inject
  `--systemctl <cmd>` and `--allow-non-linux`. Real systemd/linger/cgroup behaviour still needs a Linux host
  (local Windows unit tests + Git Bash script runs cover files and call sequences only).

**Manual install**:

```bash
chmod +x MemPilot-<ver>-linux-x64
mv MemPilot-<ver>-linux-x64 ~/.local/bin/mempilot
# optional alias for daemon mode (equivalent to `mempilot daemon`)
ln -s ~/.local/bin/mempilot ~/.local/bin/mempilotd
```

`mempilot doctor` lists failing prerequisites with exit code 1. Local cross-publish from source:
`tools/publish-linux-node.ps1 -Action publish` (prints the binary path and sha256).

## Commands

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

Creates a transient cgroup v2 scope under `mempilot.slice` via `systemd-run --user --scope`:

```text
--user --scope --quiet --same-dir --expand-environment=no
--unit=mempilot-<group>-<yyyyMMddHHmmss>-<pid>-<rand>.scope --slice=mempilot.slice
[--property=MemoryMax=<bytes>] [--property=MemoryHigh=<bytes>]
[--property=MemorySwapMax=<bytes>] [--property=CPUWeight=<n>]
[--property=CPUQuota=<N>%] [--property=TasksMax=<N>]
[--property=MemoryMin=<bytes>] [--property=AllowedCPUs=<list>] [--property=IOWeight=<n>]
[--setenv=CUDA_VISIBLE_DEVICES=<list>] -- <command> [args...]
```

- `--group <name>` (default `default`): policy group embedded in the unit name; the daemon uses it
  to attribute scopes.
- `--priority N` (1..10): priority; falls back to the group config, then 5. Maps to
  `CPUWeight = priority x 100`.
- `--memory-mb N` (1..1048576): optional cgroup `memory.max` cap (a cap, not a reservation/guarantee).
- `--memory-high-mb N`: sets `memory.high` (soft limit; the kernel throttles instead of OOM-killing).
- `--swap-max-mb N`: sets `memory.swap.max` (0 disables swap for the group).
- `--sample-ms N` (default 250, 50..60000): poll the scope's `memory.current` / `memory.peak` /
  `memory.max` / `pids.current` / `pids.peak` / `cpu.stat` while the command runs.
- `--cpu-percent N` (v0.96.0, 1..100000): sets `CPUQuota=<N>%` (50 = half a core); `--pids-max N`
  (1..4194304): sets `TasksMax`; both may come from `policy.json` group defaults (CLI wins).
- `--memory-min-mb N` (v0.98.0, 1..1048576): sets `MemoryMin=<bytes>` (`memory.min` protection).
- `--cpus <list>` (v0.98.0, e.g. `0-3,8`): normalized and mapped to `AllowedCPUs` (`cpuset.cpus`; needs delegated cpuset).
- `--io-weight N` (v0.98.0, 1..10000): sets `IOWeight` (`io.weight`; needs delegated io).
- `--gpu-devices <list>` (v0.98.0, e.g. `0,1`): exposes only those GPUs to the child (`CUDA_VISIBLE_DEVICES`;
  **soft isolation, not a security boundary** — a child can override it); device indices are validated (missing
  device or unavailable probe → rejected).
- `--gpu-memory-mb N` (v0.101.0, 1..1048576): acquires a node-local GPU lease (`GpuLeaseStore`):
  unavailable probe, unreadable usage, multiple GPUs without `--gpu-index`, insufficient capacity or a
  cross-project exclusive conflict → rejected with exit 1 (fail-closed); **not a runtime hard VRAM quota**.
  `--gpu-mode` (`shared` default / `exclusive`) and `--gpu-index N` (required on multi-GPU hosts; auto on
  single GPU; must be one of `--gpu-devices` when given) accompany it. Shared leases commit by project
  **max** (summed across projects); exclusive is a cross-project mutex (same project coexists); capacity is
  `used + committed + req <= total - 512 MiB reserve`. Default TTL 3600 s; lease is renewed near half TTL
  while the process lives; released when `run` ends (including errors/start failure) or when a job reaches
  any terminal state / cancel / timeout / lost; `ExpireStale` marks expired leases. Lease id/mode/index are
  recorded on `SessionRecord`/`JobRecord` as `gpuLeaseId`/`gpuMode`/`gpuIndex`. This supersedes v0.98's
  free-sum admission; `--gpu-devices` remains soft `CUDA_VISIBLE_DEVICES` isolation.
- Each sample is also appended to `<data>/timelines-yyyyMMdd.jsonl` (`TimelineSample`, kind=session)
  for `jobs replay <session-id>`.
- The child exit code is passed through. `--json` prints the session record (`--pretty` indents).
- One record per run is appended to `<data dir>/sessions-yyyyMMdd.jsonl`.
- Sampling semantics: `peakMemoryBytes` is the max observed `memory.peak`/`memory.current`;
  `avgMemoryBytes` averages samples with `memory.current`; `cpuUsageUsec` is `cpu.stat` `usage_usec`;
  if the scope was never observed (very short command or launch failure) those fields are `null`
  (never 0); `sampleCount` counts actual observations. Since v0.98.0 `cpu.stat` `throttled_usec`/`nr_throttled`
  and `memory.events` `oom_kill`/`max` are recorded too (`cpuThrottledUsec`/`oomKills`/`memoryMaxEvents`), and
  scope stats include `cpus`/`memoryMinBytes`/`ioWeight`/`cpuThrottledCount`.

### `mempilot status`

Read-only live scan of `/proc/meminfo` + `mempilot.slice` scopes under the user manager cgroup.
Writes no files. On non-Linux or without cgroup v2/systemd user manager, JSON has `supported=false`
and exit code is 1; unavailable fields stay `null`.

### `mempilot sessions`

Reads `sessions-yyyyMMdd.jsonl` for the last `--days` days (default 7), newest first, up to
`--limit` (default 50). Missing dir/records return an empty list (exit 0); bad lines are skipped;
size-rotated `.1..N` files are merged.

### `mempilot jobs` (v0.96.0)

Background jobs run as **transient services** (`systemd-run --user --quiet --collect
--unit=<unit>.service --slice=mempilot.slice`) and survive the submitter. Unit names follow the
same pattern as scopes (`mempilot-<group>-<ts>-<pid>-<rand>.service`) and policy groups apply.

- `jobs submit [...] -- <command> [args...]` (v0.98.0 adds `--memory-min-mb`, `--cpus`, `--io-weight`,
  `--gpu-devices`, `--gpu-memory-mb`; v0.101.0 adds `--gpu-mode`, `--gpu-index`): acquires the GPU lease
  before recording `queued` (a rejection records no job, no lease and never calls systemd-run); the lease
  id is stored in `JobRecord.gpuLeaseId`, renewed by the worker, and released on every terminal state/lost.
  It starts the service whose main
  process is `mempilot jobs exec --job-id <id> --data-dir <dir>`. The worker runs the command in
  the service cgroup, merges stdout/stderr into `<data>/logs/jobs/<id>.log` (rotated by
  `node.json.jobs.logMaxBytes/logMaxFiles`), samples the timeline, enforces `--timeout-seconds`
  (`timed_out`, exit 124), maps SIGTERM to `canceled` (exit 143), and writes `succeeded`/`failed`.
- States: `queued -> running -> succeeded|failed|canceled|timed_out|lost`; records are appended to
  `<data>/jobs-yyyyMMdd.jsonl` (latest line per id wins); **terminal states can never be
  overwritten** (`TryAppendJob` rejects later writes).
- `jobs list [--days N] [--limit N] [--status S] [--json]`, `jobs show <id> [--json]`,
  `jobs logs <id> [--tail N] [--json]`, `jobs cancel <id> [--json]` (`systemctl --user stop`,
  marks `canceled`), `jobs replay <id> [--limit N] [--json]` (timeline of a job or run session id;
  `--limit` default 1000, last N samples).
- Every daemon tick marks non-terminal jobs older than `jobs.reconcileGraceSeconds` (default 15 s)
  whose unit is gone from `mempilot.slice` as `lost`; startup/day rollover prunes jobs/timelines
  (`jobs.retentionDays`, default 14 days) and old job logs.

### `mempilot gpu` (v0.98.0; AMD and leases in v0.101.0)

`mempilot gpu [--json] [--pretty]` probes GPU snapshots read-only. It queries NVIDIA
`nvidia-smi` first (devices / memory / utilization / temperature / power and compute processes); when
NVIDIA is unavailable/reports zero devices it falls back to **AMD sysfs**
(`/sys/class/drm/cardN/device`: vendor `0x1002`, `mem_info_vram_total`/`mem_info_vram_used`,
`unique_id`, name from `product_name` or `uevent` `PCI_SLOT_NAME`; optional `hwmon` temp/power and
`gpu_busy_percent`, null when unreadable), with `tool:"amd-sysfs"` / `vendor:"amd"`. AMD processes are
optional via `rocm-smi --showpids`; when unavailable/empty `processes=[]` and `processNote` states why
(e.g. `rocm-smi --showpids: no KFD processes`). See `GpuSnapshot` below. When neither path is available
the output is `available=false` + `error` (never fake zeros) and exit code 1; exit 0 only when available.

`mempilot gpu leases [--json] [--pretty] [--data-dir <dir>]` lists node-local active, unexpired GPU
leases (read-only view over `gpu-leases.jsonl`; does not prune expired entries).

### `mempilot token` (v0.97.0)

`mempilot token [--rotate] [--json] [--pretty]` shows `<data>/node-token.txt` state (path/exists/length)
or with `--rotate` generates a new 64-hex token and rewrites it (0600). **The token value is never
printed**; restart `mempilot-web.service` to apply it. Loopback listeners need no token; only
non-loopback listeners require one.

### `mempilot config` (v0.95.0)

Read-only view of the effective `node.json` (runtime config) and `policy.json` (policy config), paths
and sources (`default` / `file` / `invalid`). `--json` prints `{schemaVersion, dataDir, nodeConfigPath,
nodeConfigSource, node, policyPath, policySource, policy}`.

### `mempilot health` (v0.95.0)

Aggregates doctor checks and the daemon heartbeat (`<data>/health.json`): `{schemaVersion, ok, status,
generatedUtc, dataDir, daemon, checks[]}`. `status`: `down` (critical doctor check failed), `degraded`
(daemon not running / heartbeat stale / repeated errors / config error / any non-critical check failed),
`ok` otherwise. Exit code 0 only for `ok`; 1 for `degraded`/`down`; 2 for bad arguments.

### `mempilot logs` (v0.95.0)

Read-only tail of the run logs (`<data>/logs/mempilotd.log` and `<data>/logs/web.log`, rotated files
merged oldest to newest): `--tail N` (default 50, 1..2000), `--json` prints
`{schemaVersion, count, daemon[], web[]}`.

### `mempilot daemon` (mempilotd mode)

Long-running sampler: every tick (`--interval-seconds` defaults to `node.json` `daemon.intervalSeconds`,
else 5, range 1..3600) it appends one slice snapshot line to `<data dir>/history/scopes-yyyyMMdd.jsonl`
and evaluates the freeze/unfreeze policy (actions go to `history/policy-yyyyMMdd.jsonl`). Prunes old files
on startup and at day rollover (retention days from `node.json.retention`, defaults 30 / 14 days).
`--once` samples once and exits (`--json` prints the snapshot; policy events go to stderr). `run` /
`status` / `sessions` / `freeze` work without the daemon.

**Reliability (v0.95.0)**:

- **Heartbeat**: writes `<data>/health.json` at startup and atomically every tick (temp file + rename,
  0600): `pid`, `version`, `startedUtc`, `lastTickUtc`, `running`, `ticks`, `intervalSeconds`,
  `lastTickDurationMs`, `consecutiveErrors`, `lastError`, `configError`, `managerCgroup`, `policyMode`,
  `uncleanRestarts`, `updatedUtc`; a clean exit writes `running=false`; if the previous heartbeat was
  `running=true` and its PID is gone from `/proc`, `uncleanRestarts` increments.
- **Self-recovery**: re-resolves the systemd user manager cgroup every 12 ticks or after consecutive
  errors and updates it in place (keeping freeze ownership); consecutive errors accumulate and reset on
  success, ≥3 logs a degraded error; tick/policy/restore exceptions are logged, never fatal; heartbeat
  and log write failures are fail-soft.
- **Config hot reload**: every tick checks `policy.json` and `node.json` for changes (exists/size/mtime)
  and applies them (interval, rotation settings, policy); **a malformed edit keeps the last valid
  configuration** and records `configError` + a warn log instead of silently falling back to defaults.
- **Run log**: `<data>/logs/mempilotd.log` (start/stop/config reload/restore/errors/degraded), size-rotated
  at 1 MB × 3 files.
- **systemd self-restart**: units generated by the install script use `Restart=always` + `RestartSec=3`;
  after a crash systemd restarts the daemon and startup recovery unfreezes / rebuilds ownership from the ledger.

Policy options: `--auto-freeze` explicitly enables automatic freezing (off by default;
`autoFreeze=true` in `policy.json` also enables it); `--no-policy` disables policy evaluation;
`--policy-dry-run` prints decisions without writing cgroups; `--restore-orphans` also unfreezes
frozen scopes that are not in this tool's ledger on startup.
`policy` is a read-only report: on non-Linux it still prints the full JSON (with a `note` explaining
why) and exits 0; commands that need cgroup (`status` / `web` / `freeze` / `unfreeze` / `run` /
`daemon`) exit 1 on non-Linux.
Single-instance lock: `<data dir>/mempilotd.lock` (long-running mode; `--once` takes no lock).

systemd user unit example (`~/.config/systemd/user/mempilotd.service`; since v0.95.0 prefer
`tools/install-linux-node.sh`, which generates `Restart=always` units):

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
```

## Runtime configuration (node.json, v0.95.0)

`<data dir>/node.json` (optional; missing/malformed files fall back to defaults, missing fields use
defaults; ranges are clamped on read):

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

| Field | Default | Meaning |
|---|---|---|
| `node.name` | empty (hostname fallback) | Display name (control chars stripped, max 64); `/api/node/meta` `name`; empty falls back to hostname, then `"node"` |
| `daemon.intervalSeconds` | 5 | daemon sampling interval (1..3600); explicit `--interval-seconds` wins |
| `retention.sessionsDays` | 30 | `sessions-*.jsonl` retention days (1..3650) |
| `retention.historyDays` | 14 | `history/scopes-*` and `history/policy-*` retention days (1..3650) |
| `retention.maxJsonlBytes` | 16 MB | rotate a JSONL to `.1` once it exceeds this (16 KB..512 MB) |
| `retention.maxJsonlFiles` | 3 | rotated JSONL files kept (1..20; up to 4 files incl. current) |
| `logging.maxBytes` | 1 MB | run log rotation threshold (`logs/*.log`) |
| `logging.maxFiles` | 3 | rotated run-log files kept |
| `web.host` / `web.port` / `web.readOnly` | `127.0.0.1` / 52718 / false | `mempilot web` defaults; explicit `--host/--port/--read-only` win |
| `web.allowRemoteCancel` | false | Allow `POST /api/node/jobs/cancel` to cancel jobs submitted by this tool; still requires non-read-only + token + write-request guards |
| `jobs.retentionDays` | 14 | `jobs-*.jsonl` / `timelines-*.jsonl` retention days and job-log cleanup (1..3650) |
| `jobs.defaultTimeoutSeconds` | 0 | default `jobs submit --timeout-seconds` when omitted (0 = none, <= maxTimeoutSeconds) |
| `jobs.maxTimeoutSeconds` | 86400 | ceiling for `jobs submit --timeout-seconds` (1..2592000) |
| `jobs.sampleIntervalMs` | 1000 | default sampling interval for `jobs submit` (50..60000) |
| `jobs.logMaxBytes` / `jobs.logMaxFiles` | 4 MB / 3 | `logs/jobs/<id>.log` rotation threshold and kept files |
| `jobs.reconcileGraceSeconds` | 15 | grace before the daemon marks a vanished unit's job `lost` (0..3600) |

- Split of duties: `policy.json` holds the policy (autoFreeze/thresholds/groups); `node.json` holds runtime
  settings; `mempilot config` shows both with sources.
- **Hot reload**: the daemon checks both files every tick and applies changes live; **a malformed edit
  keeps the last valid configuration** (recorded in `health.json` `configError` and the run log) instead of
  silently resetting autoFreeze to off; deleting a file returns to defaults (valid).
- **Rotation**: run logs and JSONL both rotate by size (oldest → newest `.N` ... `.1`, current); readers
  merge rotated files and retention pruning also removes rotated files of expired days. View
  `<data dir>/logs/{mempilotd,web}.log` with `mempilot logs`.

An empty `mempilot.slice` may remain after scopes exit (systemd transient slice semantics; harmless).
Manual cleanup: `systemctl --user stop mempilot.slice` (only affects scopes under that slice).

## Policy groups and freezing (L2)

- **Group attribution**: `run --group <name>` embeds the group in the unit name
  (`mempilot-<group>-<ts>-<pid>-<rand>.scope`); since v0.96.0 background jobs are `.service` units
  with the same naming/parsing rules; L1-format units count as `default`.
  Group names match `[a-z0-9][a-z0-9_-]{0,31}`.
- **Configuration**: `<data dir>/policy.json` (optional; defaults when missing or malformed at startup;
  since v0.95.0 hot-reloaded at runtime, keeping the last valid config on a malformed edit):

  ```json
  { "schemaVersion": 1, "autoFreeze": false, "minAvailableMb": 2048,
    "hysteresisMb": 512, "maxFrozenMinutes": 10, "maxFreezePerTick": 2,
    "groups": { "ai-high": { "priority": 8, "memoryMaxMb": null, "memoryHighMb": null, "freezable": true },
                "batch-low": { "priority": 2, "freezable": true } } }
  ```

  | Field | Default | Meaning |
  |---|---|---|
  | `autoFreeze` | false | allow the daemon to freeze automatically |
  | `minAvailableMb` | 2048 | `MemAvailable` below this means memory pressure |
  | `hysteresisMb` | 512 | unfreeze only once back at `minAvailableMb + hysteresisMb` |
  | `maxFrozenMinutes` | 10 | maximum freeze time per group, then forced unfreeze |
  | `maxFreezePerTick` | 2 | at most this many new freezes per tick |
  | `groups.<name>.priority` | 5 | 1..10, 10 highest |
  | `groups.<name>.freezable` | false | only groups explicitly set to true are auto-frozen |
  | `groups.<name>.memoryMaxMb/memoryHighMb/swapMaxMb` | null | default limits for run/jobs unless overridden |
  | `groups.<name>.cpuQuotaPercent` / `pidsMax` | null | v0.96.0: default CPU quota percent (1..100000) and pids limit (TasksMax 1..4194304) |
  | `groups.<name>.memoryMinMb` / `cpus` / `ioWeight` | null | v0.98.0: deep-isolation defaults (memory.min MB / CPU list like `"0-3,8"` / IOWeight 1..10000) |
  | `groups.<name>.gpuDevices` / `gpuMemoryMb` | null | v0.98.0: GPU index array default (e.g. `[0,1]`) and submit-time VRAM admission MB default |

- **Auto-freeze rules**: with `autoFreeze` on and `MemAvailable < minAvailableMb`, freeze
  `freezable=true` groups in ascending priority order (ties: larger current memory first), at most
  `maxFreezePerTick` per tick. The highest-priority group is never auto-frozen, and the daemon never
  freezes its own cgroup.
- **Unfreeze rules**: `MemAvailable >= minAvailableMb + hysteresisMb`, frozen longer than
  `maxFrozenMinutes`, or the group has no processes (`populated=0`).
- **Restore and safety**: on startup the daemon restores groups it froze that are no longer needed
  (pressure gone or timed out) from the ledger (reads all ledger files, not just the last 7 days;
  a failed write keeps ownership and is retried on the next round); on a clean exit it unfreezes
  everything it froze; leftover freezes after a crash are recovered on the next start. Freezing is
  a reversible pause (`cgroup.freeze`, not a kill), but a frozen group makes no progress until unfrozen.
- **Manual**: `mempilot freeze --group G` / `mempilot unfreeze --group G|--all` (writes the ledger,
  supports `--dry-run`). `unfreeze --all` only touches scopes owned by this tool by default (last
  effective ledger entry is freeze); frozen scopes outside the ledger require `--include-orphans`
  (web: `{"all":true,"includeOrphans":true}`). A ledger write failure makes the action report
  `error: ledger_write_failed`, exits non-zero (web returns 409).

## Web dashboard and HTTP API (v0.81.0; config defaults + health since v0.95.0; unified meta/job logs/gated cancel since v0.97.0; GPU snapshot since v0.98.0)

```bash
mempilot web                            # http://127.0.0.1:52718/ (loopback needs no token)
mempilot web --open                     # also open a browser with xdg-open
mempilot web --host 0.0.0.0              # non-loopback: creates/reads <data>/node-token.txt
mempilot web --host 0.0.0.0 --token <T>  # or an explicit token
mempilot web --read-only                # disable freeze/unfreeze POSTs
```

- Default host/port/readOnly may also be set in the `web` section of `node.json`; explicit CLI options win.
- **Auth**: loopback listeners need no token by default; a non-loopback `--host` **requires** a
  non-empty Bearer token (auto-generated into `<data>/node-token.txt`, mode 0600 on Unix, unless
  `--token`); `--token ""` is rejected at startup, and an empty token on a non-loopback listener
  returns 401 for every `/api` request.
- **Endpoints** (camelCase, schemaVersion 1, error body `{"error":"..."}`):

  | Method | Path | Description |
  |---|---|---|
  | GET | `/` | embedded dashboard (single file, no CDN; v0.95.0 adds health pill and daemon/heartbeat/uptime/error cards; v0.96.0 adds a background-jobs table) |
  | GET | `/api/node/health` | keeps `{ok, version, readOnly}`; v0.95.0 adds `schemaVersion`, `nodeStatus` (ok/degraded/down), `nowUtc`, `uptimeSeconds`, `daemon` (heartbeat view; `present=false` when absent) |
  | GET | `/api/node/status` | node version/read-only/time + `StatusReport` + effective `PolicyConfig` |
  | GET | `/api/node/sessions?days=7&limit=50` | `SessionsReport` |
  | GET | `/api/node/jobs?days=7&limit=50[&status=S]` | v0.96.0: read-only background jobs (latest state per id, newest first; unknown status -> 400) |
  | GET | `/api/node/meta` | v0.97.0: node identity and capabilities (protocolVersion 2: `nodeId`/`name`/`version`/`readOnly`/`capabilities[]`/`writeCapabilities[]`/`startedUtc`/`nowUtc`); v0.98.0 adds the `gpu` capability and `controllers[]` (sorted root `cgroup.controllers`); v0.101.0 adds `gpu-leases` |
  | GET | `/api/node/gpu` | v0.98.0: read-only GPU snapshot (devices + process attribution; `GpuSnapshot`; unavailable returns 200 + `available=false`/`error`); v0.101.0 adds AMD sysfs and `processNote` |
  | GET | `/api/node/gpu/leases` | v0.101.0: read-only node-local active GPU leases (`{schemaVersion,count,leases[]}` with project/mode/gpuIndex/memoryMb/owner/startUtc/expiresUtc; expired entries omitted, no writes) |
  | GET | `/api/node/jobs/logs?id=<jobId>&tail=N` | v0.97.0: read-only job log tail (id whitelist; tail default 200, 1..2000; `{schemaVersion,id,count,lines[]}`; unknown id 404) |
  | POST | `/api/node/jobs/cancel` `{"id":"<jobId>"}` | v0.97.0: remotely cancel a job submitted by this tool (only `systemctl --user stop` on that job's recorded unit; requires non-read-only + `web.allowRemoteCancel=true`; 403 `read_only`/`remote_cancel_disabled`; 409 `already_terminal`/`cancel_failed`) |
  | GET | `/api/node/history?hours=1&limit=240` | `{schemaVersion,count,snapshots[]}` (slice history) |
  | GET | `/api/node/policy` | policy config + live scope group/priority/frozen state |
  | GET | `/api/node/policy/events?days=7&limit=100` | policy ledger events |
  | POST | `/api/node/freeze` `{"group":"G","reason":"..."}` | freeze every scope of the group |
  | POST | `/api/node/unfreeze` `{"group":"G"}`, `{"all":true}` or `{"all":true,"includeOrphans":true}` | unfreeze (`all` = own scopes only) |

  401 missing/wrong token; 403 write in read-only mode / `remote_cancel_disabled` / `forbidden_origin` / `forbidden_host`;
  404 unknown path; 405 wrong method; 400 bad JSON/args (including missing Host); 409 `apply_failed`
  (cgroup or ledger write failure) / `already_terminal` / `cancel_failed`; 413 body over 64 KB; 415 write Content-Type is not `application/json`.
- **Write-request guard**: every `/api` write method (POST/PUT/PATCH/DELETE) is validated **before**
  the body is read: `Content-Type: application/json`, `Origin` matching the full `Host` authority
  **including port**, and a loopback `Host` name when bound to loopback; empty-body requests and
  requests without `Content-Length` are checked as well.
- **Security boundary**: listens on `127.0.0.1` by default with no token; exposing the port to the
  LAN requires `--host 0.0.0.0` and then a token, and an SSH tunnel is still preferable. No HTTPS and
  no user system; only freeze/unfreeze and read-only data are exposed - no remote command execution
  or force-kill. Since v0.97.0, `web.allowRemoteCancel` (default off) additionally allows cancelling
  only a job recorded by this tool (by job id; `systemctl --user stop` on that unit), read-only job
  logs are exposed, `mempilot token --rotate` rotates the token without printing it, and
  `node-id.txt` provides a stable node identity for client mismatch detection. The multi-node
  registry/dashboard lives in the Windows client; the node's web dashboard remains single-node.
  Since v0.98.0, `CUDA_VISIBLE_DEVICES` is **soft isolation** (a child can override it; not a security
  boundary), GPU memory admission is a submit-time check (not runtime enforcement), and GPU observation
  only calls `nvidia-smi` — no hard VRAM quota without root/MIG. Since v0.101.0 GPU observation adds AMD
  sysfs (optional read-only `rocm-smi --showpids`); node-local GPU leases remain **in-node admission
  coordination**, not kernel/device VRAM enforcement; `/api/node/gpu/leases` is read-only (no remote lease writes).
- **systemd user unit example** (`~/.config/systemd/user/mempilot-web.service`; prefer the install script):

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

## Doctor checks (enhanced in v0.95.0; gpu added in v0.98.0)

Beyond the original 8 (`os-linux`, `cgroup-v2`, `user-manager`, `delegated-controllers`, `cgroup-freeze`,
`systemd-run`, `data-dir`, `policy-config`), all non-critical so doctor's overall `Ok` stays unchanged:

| Check | Meaning |
|---|---|
| `node-config` | `node.json` present/parseable (malformed → falls back to defaults) |
| `data-dir-writable` | temporary write probe in the existing data dir (removed afterwards) |
| `disk-space` | free space on the data dir filesystem (< 100 MB warns) |
| `daemon-heartbeat` | `health.json` state: running/stopped/stale (with threshold)/dead pid/consecutive errors/config error/unclean exits |
| `systemd-units` | user unit files present + `systemctl --user is-active`; not installed mentions the install script |
| `linger` | `loginctl show-user <user> -p Linger --value`; `no` suggests `loginctl enable-linger <user>` |
| `gpu` (v0.98.0; AMD added v0.101.0) | device count observable via `nvidia-smi` or AMD sysfs (detail like `1 device(s) via amd-sysfs`), or the unavailable reason (non-critical) |
| non-Linux | `systemd-units` / `linger` report `not checked (not Linux)` |

## Run logs and data files

- Resolution: `$MEMPILOT_DATA_DIR` → `$XDG_DATA_HOME/mempilot` (absolute only) → `~/.local/share/mempilot`.
- `sessions-yyyyMMdd.jsonl`: one `SessionRecord` per `mempilot run` (JSONL, schemaVersion 1); size-rotated to `.1`..`.N`.
- `jobs-yyyyMMdd.jsonl` (v0.96.0): background `JobRecord`s (status lines appended, latest per id wins; terminal states immutable); pruned by `jobs.retentionDays` (default 14), size-rotated.
- `timelines-yyyyMMdd.jsonl` (v0.96.0): run/jobs `TimelineSample`s; same retention/rotation.
- `logs/jobs/<id>.log` (v0.96.0): merged job stdout/stderr, rotated by `jobs.logMaxBytes` (default 4 MB) x `logMaxFiles` (default 3).
- `history/scopes-yyyyMMdd.jsonl`: one `SliceSnapshot` per daemon tick (JSONL, schemaVersion 1); same rotation.
- `history/policy-yyyyMMdd.jsonl`: policy action ledger (freeze/unfreeze/restore, one `PolicyEvent` per line); same rotation.
- `policy.json` (optional): policy group configuration.
- `node.json` (optional, v0.95.0): runtime configuration (interval/retention/log rotation/web defaults; v0.96.0 adds `jobs`; v0.97.0 adds `node.name` and `web.allowRemoteCancel`).
- `health.json` (v0.95.0): daemon heartbeat snapshot (atomic write, 0600).
- `logs/mempilotd.log` / `logs/web.log` (v0.95.0): run logs rotated per `logging.*` (`.1`..`.N`, 0600).
- `node-token.txt`: Bearer token auto-generated by the web server for non-loopback listeners (0600 on Unix); rotatable with `mempilot token --rotate` (never prints the token value).
- `node-id.txt` (v0.97.0): stable node identity (`n-` + 16 lowercase hex, 0600, auto-generated, never rewritten by `node.json`); used for client nodeId binding and mismatch detection.
- No new persisted files (v0.98.0): GPU snapshots are queried from `nvidia-smi` on demand and not stored; session/job records gain deep-limit and observed fields (see JSON contracts).
- `gpu-leases.jsonl` (v0.101.0): node-local GPU lease ledger (append lines, latest per id wins; `active`/`released`/`expired`; project/mode/gpuIndex/memoryMb/ownerKind/ownerId/ownerPid/unit/startUtc/expiresUtc/endUtc/endReason; 0600); `gpu-leases.lock` is the cross-process lock file (no payload).
- `mempilotd.lock`: daemon single-instance lock.
- Local only: no network, no wharf writes; records include `argv` and `cwd`. Only managed scopes
  explicitly frozen/limited are touched outside the data dir.

## JSON contracts (schemaVersion 1, camelCase, UTC ISO-8601)

Unavailable values are always `null`, never 0. Field names are stable; later versions only add
optional fields.

`SessionRecord` (`sessions[].sessions` / `run --json`): `schemaVersion`, `id`, `project`, `label`,
`argv`, `cwd`, `unit`, `startUtc`, `endUtc`, `durationMs`, `exitCode`, `memoryMaxBytes`,
`memoryHighBytes`, `swapMaxBytes`, `cpuQuotaPercent`, `pidsMax`, `memoryMinBytes`, `cpus`, `ioWeight`,
`gpuDevices`, `gpuMemoryMb`, `gpuMode`, `gpuIndex`, `gpuLeaseId`, `peakMemoryBytes`, `avgMemoryBytes`, `peakPids`, `cpuUsageUsec`,
`sampleCount`, `cpuThrottledUsec`, `oomKills`, `memoryMaxEvents`, `policyGroup`, `priority`.

`sessions --json` top level: `{ "schemaVersion": 1, "count": N, "sessions": [ ... ] }`.

`status --json` top level: `schemaVersion`, `supported`, `slice`, `host` (`memTotalBytes`,
`memAvailableBytes`, `swapTotalBytes`, `swapFreeBytes`), `sliceMemoryCurrentBytes`,
`sliceMemoryPeakBytes`, `scopes[]` (`unit`, `group`, `priority`, `memoryCurrentBytes`, `memoryPeakBytes`,
`memoryMaxBytes`, `memoryHighBytes`, `swapMaxBytes`, `cpuWeight`, `pidsCurrent`, `pidsPeak`,
`cpuUsageUsec`, `frozen`, `populated`, `oomKills`, `memoryMinBytes`, `cpus`, `ioWeight`,
`cpuThrottledUsec`, `cpuThrottledCount`, `memoryMaxEvents`), `note`.
`group`/`priority` are filled by the web layer from the unit name and `policy.json` (CLI `status` leaves them null).

`SliceSnapshot` (history JSONL): `schemaVersion`, `t`, `sliceMemoryCurrentBytes`,
`sliceMemoryPeakBytes`, `scopes[]` (same fields as above).

`PolicyEvent` (history/policy JSONL): `schemaVersion`, `t`, `action` (`freeze` / `unfreeze` /
`restore`), `unit`, `group`, `priority`, `reason`, `availableMb`, `result`
(`ok` / `dry-run` / `error:...`).

`JobRecord` (jobs JSONL; `jobs list --json` `jobs[]`, `jobs show --json` `job`): `schemaVersion`,
`id`, `project`, `label`, `argv`, `cwd`, `unit`, `policyGroup`, `priority`, `status`
(`queued`/`running`/`succeeded`/`failed`/`canceled`/`timed_out`/`lost`), `createdUtc`, `startedUtc`,
`endedUtc`, `durationMs`, `exitCode`, `workerPid`, `memoryMaxBytes`, `memoryHighBytes`,
`swapMaxBytes`, `cpuQuotaPercent`, `pidsMax`, `memoryMinBytes`, `cpus`, `ioWeight`, `gpuDevices`,
`gpuMemoryMb`, `gpuMode`, `gpuIndex`, `gpuLeaseId`, `timeoutSeconds`, `sampleIntervalMs`, `peakMemoryBytes`, `avgMemoryBytes`, `peakPids`,
`cpuUsageUsec`, `sampleCount`, `cpuThrottledUsec`, `oomKills`, `memoryMaxEvents`, `error`.
`jobs list --json`: `{schemaVersion, count, jobs[]}`; `jobs show --json`: `{schemaVersion, job}`.

`TimelineSample` (timelines JSONL): `schemaVersion`, `id` (job or session id), `kind`
(`job`/`session`), `t`, `memoryBytes`, `pids`, `cpuUsageUsec`. `jobs replay --json`: `{schemaVersion,
id, kind, count, truncated, timeline[], summary{status?, exitCode, durationMs, peakMemoryBytes,
avgMemoryBytes, peakPids, cpuUsageUsec, sampleCount}}`.

`/api/node/jobs` top level: `{schemaVersion, count, jobs[]}` (`JobRecord` latest state, newest first).

`/api/node/meta` top level: `{schemaVersion, protocolVersion, nodeId, name, version, readOnly,
capabilities[], writeCapabilities[], controllers[], startedUtc, nowUtc}`. `capabilities` lists read-only
endpoints (health/status/sessions/jobs/job-logs/history/policy/policy-events/gpu/gpu-leases); `writeCapabilities`
contains `freeze`/`unfreeze` when not read-only plus `job-cancel` when `web.allowRemoteCancel=true`; it is
empty for read-only nodes; `controllers` is the sorted/deduped root `cgroup.controllers` (v0.98.0).

`/api/node/jobs/logs` top level: `{schemaVersion, id, count, lines[]}` (same as CLI `jobs logs --json`).

`/api/node/jobs/cancel` success: `{schemaVersion, id, status:"canceled", job}` (`job` is the latest
terminal `JobRecord`).

`GpuSnapshot` (`mempilot gpu --json` and `/api/node/gpu`): `{schemaVersion, available, tool, vendor, t,
devices[], processes[], processNote?, error}` (`tool` is `nvidia-smi` or `amd-sysfs`, `vendor` is
`nvidia`/`amd`; `processNote` explains missing AMD process lists and is omitted/null when absent).
`devices[]`: `index`, `name`, `uuid`, `memoryTotalBytes`/`memoryUsedBytes`/
`memoryFreeBytes`, `utilizationGpuPercent`, `utilizationMemoryPercent`, `temperatureC`, `powerDrawW`,
`powerLimitW`; `processes[]`: `pid`, `gpuIndex`, `gpuUuid`, `usedMemoryBytes`, `unit` (managed cgroup unit or
null). When unavailable: `available=false` + `error` and empty arrays.

`GpuLeaseRecord` (each `gpu-leases.jsonl` line / `/api/node/gpu/leases` `leases[]`): `schemaVersion`, `id`,
`project`, `mode` (`shared`/`exclusive`), `gpuIndex`, `memoryMb`, `ownerKind` (`run`/`job`), `ownerId`,
`ownerPid`, `unit`, `status` (`active`/`released`/`expired`), `startUtc`, `expiresUtc`, `endUtc`, `endReason`.
`/api/node/gpu/leases` top level: `{schemaVersion, count, leases[]}` (active and unexpired only).

## GPU leases and compute-host integration (v0.101.0)

- **Admission**: aligned with Windows leases — shared commits by same-project max per GPU (anonymous
  projects get independent keys), summed across projects; exclusive is a cross-project mutex (same project
  coexists); capacity `used + committed + req <= total - 512 MiB reserve`; unavailable probe/unreadable
  usage/multi-GPU without `--gpu-index`/missing index → fail-closed. Cross-process serialization via
  `gpu-leases.lock`.
- **Lifecycle**: acquired before `run` starts the child and before `jobs submit` records the job (rejection
  writes neither); renewed near half TTL (checked every 30 s) while run/worker lives; released on run exit
  (including error/start failure), any job terminal state, reconciler lost, cancel/timeout; `ExpireStale`
  writes terminal `expired` rows (triggered by acquire/release/renew/reconciler).
- **Read-only observation**: `mempilot gpu leases` and `GET /api/node/gpu/leases`; meta capability `gpu-leases`.
- **videoai** (`vops/src/vops/produce/tela_remote.py`): off by default; enable with
  `VOPS_TELA_GPU_LEASE=1` or `engine.tela.gpuLease=true/object`; memory is required
  (`engine.tela.gpuLeaseMb` / `gpuLease.memoryMb` / `VOPS_TELA_GPU_LEASE_MB`); optional `gpuLeaseMode`
  (default exclusive), `gpuLeaseIndex` (default 0), `project` (default videoai), `mempilotBin` (default
  mempilot); remote command becomes
  `mempilot run --project ... --gpu-memory-mb ... --gpu-mode ... --gpu-index ... -- <tela>`.
- **model-hub** (`data/start_engine.sh`): off by default; enable with `MEMPILOT_GPU_LEASE=1` +
  `MEMPILOT_GPU_MEMORY_MB=<MB>` (optional `MEMPILOT_GPU_MODE`/`MEMPILOT_GPU_INDEX`/`MEMPILOT_PROJECT`/
  `MEMPILOT_BIN`); `start` launches the engine via `setsid --fork mempilot run ... -- <engine>`, releasing
  the lease when the engine exits or is stopped; unset environment = identical old behavior.
- **Boundary**: admission coordination inside the node, not a kernel/device VRAM hard limit; unmanaged
  processes are not tracked; `/api/node/gpu/leases` is read-only with no remote lease-write API.

## Non-goals (v0.101 scope)

- v0.101 adds no hard GPU VRAM quotas (impossible without root/MIG), no Intel probing or ROCm metric
  persistence, no GPU history persistence or remote GPU limit POSTs; GPU device visibility is soft
  isolation; no cross-machine control plane/Coordinator implementation; real Linux NVIDIA remains
  unverified this round (unit tests cover parsing/admission; AMD sysfs was measured on compute-160).
- v0.98 does not add hard GPU VRAM quotas (impossible without root/MIG), AMD/ROCm/Intel probing
  (`tool`/`vendor` reserved), GPU history persistence or remote GPU limit POSTs; GPU device visibility
  is soft isolation; no cross-machine control plane/Coordinator implementation.
- v0.97 does not add remote arbitrary command submission (keeping the v0.81 "no remote command
  execution" boundary), auto scheduling/Coordinator, HTTPS/user system; the multi-node dashboard
  lives only in the Windows client while the node web dashboard remains single-node.
- No root/system processes, no sudo; unmanaged processes are not added automatically.
- No native Linux desktop GUI (the embedded web dashboard replaces it); no HTTPS/user system
  (token + SSH tunnel/LAN); no per-process traffic accounting.
- No kill (reversible freeze only); no GPU VRAM hard limits.
- Persistent install uses `~/.local/bin` + systemd user units (example above); linger is the user's
  decision (`loginctl enable-linger`, may need polkit authorization).
- Sampling in `mempilot run` is best-effort: very short commands may exit before the first sample;
  peak fields stay `null` (never a fake 0).
- v0.96 has no server-side queue/scheduler: `jobs submit` starts the transient service directly;
  CPU/pids limits rely on systemd `CPUQuota`/`TasksMax` (no real-time hard isolation); real systemd
  transient-service/timeout/cancel behavior still needs a real Linux host for verification.
