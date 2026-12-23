# Linux compute node (v0.81.0)

> Chinese main version: [LINUX-NODE.md](LINUX-NODE.md).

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

Release asset `MemPilot-<ver>-linux-x64` is a self-contained single-file ELF (no .NET runtime needed):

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

Creates a transient cgroup v2 scope under `mempilot.slice` via `systemd-run --user --scope`:

```text
--user --scope --quiet --same-dir --expand-environment=no
--unit=mempilot-<group>-<yyyyMMddHHmmss>-<pid>-<rand>.scope --slice=mempilot.slice
[--property=MemoryMax=<bytes>] [--property=MemoryHigh=<bytes>]
[--property=MemorySwapMax=<bytes>] [--property=CPUWeight=<n>] -- <command> [args...]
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
- The child exit code is passed through. `--json` prints the session record (`--pretty` indents).
- One record per run is appended to `<data dir>/sessions-yyyyMMdd.jsonl`.
- Sampling semantics: `peakMemoryBytes` is the max observed `memory.peak`/`memory.current`;
  `avgMemoryBytes` averages samples with `memory.current`; `cpuUsageUsec` is `cpu.stat` `usage_usec`;
  if the scope was never observed (very short command or launch failure) those fields are `null`
  (never 0); `sampleCount` counts actual observations.

### `mempilot status`

Read-only live scan of `/proc/meminfo` + `mempilot.slice` scopes under the user manager cgroup.
Writes no files. On non-Linux or without cgroup v2/systemd user manager, JSON has `supported=false`
and exit code is 1; unavailable fields stay `null`.

### `mempilot sessions`

Reads `sessions-yyyyMMdd.jsonl` for the last `--days` days (default 7), newest first, up to
`--limit` (default 50). Missing dir/records return an empty list (exit 0); bad lines are skipped.

### `mempilot daemon` (mempilotd mode)

Long-running sampler: every `--interval-seconds` (default 5, 1..3600) it appends one slice snapshot
line to `<data dir>/history/scopes-yyyyMMdd.jsonl` and evaluates the freeze/unfreeze policy
(actions go to `history/policy-yyyyMMdd.jsonl`). Prunes old files on startup and at day rollover
(sessions 30 days, history/scopes and history/policy 14 days). `--once` samples once and exits
(`--json` prints the snapshot; policy events go to stderr). `run` / `status` / `sessions` / `freeze`
work without the daemon.

Policy options: `--auto-freeze` explicitly enables automatic freezing (off by default;
`autoFreeze=true` in `policy.json` also enables it); `--no-policy` disables policy evaluation;
`--policy-dry-run` prints decisions without writing cgroups; `--restore-orphans` also unfreezes
frozen scopes that are not in this tool's ledger on startup.
`policy` is a read-only report: on non-Linux it still prints the full JSON (with a `note` explaining
why) and exits 0; commands that need cgroup (`status` / `web` / `freeze` / `unfreeze` / `run` /
`daemon`) exit 1 on non-Linux.
Single-instance lock: `<data dir>/mempilotd.lock` (long-running mode; `--once` takes no lock).

systemd user unit example (`~/.config/systemd/user/mempilotd.service`):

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
```

An empty `mempilot.slice` may remain after scopes exit (systemd transient slice semantics; harmless).
Manual cleanup: `systemctl --user stop mempilot.slice` (only affects scopes under that slice).

## Policy groups and freezing (L2)

- **Group attribution**: `run --group <name>` embeds the group in the unit name
  (`mempilot-<group>-<ts>-<pid>-<rand>.scope`); L1-format units count as `default`.
  Group names match `[a-z0-9][a-z0-9_-]{0,31}`.
- **Configuration**: `<data dir>/policy.json` (optional; defaults when missing, defaults again on a
  malformed file):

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
  | `groups.<name>.memoryMaxMb/memoryHighMb/swapMaxMb` | null | default limits for run unless overridden |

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

## Web dashboard and HTTP API (v0.81.0)

```bash
mempilot web                            # http://127.0.0.1:52718/ (loopback needs no token)
mempilot web --open                     # also open a browser with xdg-open
mempilot web --host 0.0.0.0              # non-loopback: creates/reads <data>/node-token.txt
mempilot web --host 0.0.0.0 --token <T>  # or an explicit token
mempilot web --read-only                # disable freeze/unfreeze POSTs
```

- **Auth**: loopback listeners need no token by default; a non-loopback `--host` **requires** a
  non-empty Bearer token (auto-generated into `<data>/node-token.txt`, mode 0600 on Unix, unless
  `--token`); `--token ""` is rejected at startup, and an empty token on a non-loopback listener
  returns 401 for every `/api` request.
- **Endpoints** (camelCase, schemaVersion 1, error body `{"error":"..."}`):

  | Method | Path | Description |
  |---|---|---|
  | GET | `/` | embedded dashboard (single file, no CDN) |
  | GET | `/api/node/health` | `{ok, version, readOnly}` |
  | GET | `/api/node/status` | node version/read-only/time + `StatusReport` + effective `PolicyConfig` |
  | GET | `/api/node/sessions?days=7&limit=50` | `SessionsReport` |
  | GET | `/api/node/history?hours=1&limit=240` | `{schemaVersion,count,snapshots[]}` (slice history) |
  | GET | `/api/node/policy` | policy config + live scope group/priority/frozen state |
  | GET | `/api/node/policy/events?days=7&limit=100` | policy ledger events |
  | POST | `/api/node/freeze` `{"group":"G","reason":"..."}` | freeze every scope of the group |
  | POST | `/api/node/unfreeze` `{"group":"G"}`, `{"all":true}` or `{"all":true,"includeOrphans":true}` | unfreeze (`all` = own scopes only) |

  401 missing/wrong token; 403 write in read-only mode / `forbidden_origin` / `forbidden_host`;
  404 unknown path; 405 wrong method; 400 bad JSON/args (including missing Host); 409 `apply_failed`
  (cgroup or ledger write failure); 413 body over 64 KB; 415 write Content-Type is not `application/json`.
- **Write-request guard**: every `/api` write method (POST/PUT/PATCH/DELETE) is validated **before**
  the body is read: `Content-Type: application/json`, `Origin` matching the full `Host` authority
  **including port**, and a loopback `Host` name when bound to loopback; empty-body requests and
  requests without `Content-Length` are checked as well.
- **Security boundary**: listens on `127.0.0.1` by default with no token; exposing the port to the
  LAN requires `--host 0.0.0.0` and then a token, and an SSH tunnel is still preferable. No HTTPS and
  no user system; only freeze/unfreeze and read-only data are exposed - no remote command execution
  or force-kill.
- **systemd user unit example** (`~/.config/systemd/user/mempilot-web.service`):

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

## Data directory and files

- Resolution: `$MEMPILOT_DATA_DIR` → `$XDG_DATA_HOME/mempilot` (absolute only) → `~/.local/share/mempilot`.
- `sessions-yyyyMMdd.jsonl`: one `SessionRecord` per `mempilot run` (JSONL, schemaVersion 1).
- `history/scopes-yyyyMMdd.jsonl`: one `SliceSnapshot` per daemon tick (JSONL, schemaVersion 1).
- `history/policy-yyyyMMdd.jsonl`: policy action ledger (freeze/unfreeze/restore, one `PolicyEvent` per line).
- `policy.json` (optional): policy group configuration.
- `node-token.txt`: Bearer token auto-generated by the web server for non-loopback listeners (0600 on Unix).
- `mempilotd.lock`: daemon single-instance lock.
- Local only: no network, no wharf writes; records include `argv` and `cwd`. Only managed scopes
  explicitly frozen/limited are touched outside the data dir.

## JSON contracts (schemaVersion 1, camelCase, UTC ISO-8601)

Unavailable values are always `null`, never 0. Field names are stable; later versions only add
optional fields.

`SessionRecord` (`sessions[].sessions` / `run --json`): `schemaVersion`, `id`, `project`, `label`,
`argv`, `cwd`, `unit`, `startUtc`, `endUtc`, `durationMs`, `exitCode`, `memoryMaxBytes`,
`memoryHighBytes`, `swapMaxBytes`, `peakMemoryBytes`, `avgMemoryBytes`, `peakPids`, `cpuUsageUsec`,
`sampleCount`, `policyGroup`, `priority`.

`sessions --json` top level: `{ "schemaVersion": 1, "count": N, "sessions": [ ... ] }`.

`status --json` top level: `schemaVersion`, `supported`, `slice`, `host` (`memTotalBytes`,
`memAvailableBytes`, `swapTotalBytes`, `swapFreeBytes`), `sliceMemoryCurrentBytes`,
`sliceMemoryPeakBytes`, `scopes[]` (`unit`, `group`, `priority`, `memoryCurrentBytes`, `memoryPeakBytes`,
`memoryMaxBytes`, `memoryHighBytes`, `swapMaxBytes`, `cpuWeight`, `pidsCurrent`, `pidsPeak`,
`cpuUsageUsec`, `frozen`, `populated`, `oomKills`), `note`.
`group`/`priority` are filled by the web layer from the unit name and `policy.json` (CLI `status` leaves them null).

`SliceSnapshot` (history JSONL): `schemaVersion`, `t`, `sliceMemoryCurrentBytes`,
`sliceMemoryPeakBytes`, `scopes[]` (same fields as above).

`PolicyEvent` (history/policy JSONL): `schemaVersion`, `t`, `action` (`freeze` / `unfreeze` /
`restore`), `unit`, `group`, `priority`, `reason`, `availableMb`, `result`
(`ok` / `dry-run` / `error:...`).

## Non-goals (v0.81 scope)

- No root/system processes, no sudo; unmanaged processes are not added automatically.
- No native Linux desktop GUI (the embedded web dashboard replaces it); no HTTPS/user system
  (token + SSH tunnel/LAN); no per-process traffic accounting.
- No kill (reversible freeze only); no GPU VRAM hard limits.
- Persistent install uses `~/.local/bin` + systemd user units (example above); linger is the user's
  decision (`loginctl enable-linger`, may need polkit authorization).
- Sampling in `mempilot run` is best-effort: very short commands may exit before the first sample;
  peak fields stay `null` (never a fake 0).
