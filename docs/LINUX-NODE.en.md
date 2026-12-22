# Linux compute node (v0.79.0 L1)

> Chinese main version: [LINUX-NODE.md](LINUX-NODE.md).

v0.79.0 Linux compute-node L1: **user-space managed observation and session records**. CLI + JSON only;
no Web/TUI visualization yet. No root/system process management, no GPU hard limits, no
freeze/policy groups/auto-restore (v0.80 L2).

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
mempilot run [--project <name>] [--label <name>] [--memory-mb <N>] [--sample-ms <N>] [--json] [--pretty] -- <command> [args...]
mempilot status [--json] [--pretty]
mempilot sessions [--json] [--pretty] [--days N] [--limit N]
mempilot daemon [--interval-seconds N] [--once] [--json] [--pretty]
mempilot doctor [--json] [--pretty]
mempilot version
```

### `mempilot run`

Creates a transient cgroup v2 scope under `mempilot.slice` via `systemd-run --user --scope`:

```text
--user --scope --quiet --same-dir --expand-environment=no
--unit=mempilot-<yyyyMMddHHmmss>-<pid>-<rand>.scope --slice=mempilot.slice
[--property=MemoryMax=<bytes>] -- <command> [args...]
```

- `--memory-mb N` (1..1048576): optional cgroup `memory.max` cap (a cap, not a reservation/guarantee).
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
line to `<data dir>/history/scopes-yyyyMMdd.jsonl`. Prunes old files on startup and at day rollover
(sessions 30 days, history 14 days). `--once` samples once and exits (`--json` prints the snapshot).
`run` / `status` / `sessions` work without the daemon.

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

## Data directory and files

- Resolution: `$MEMPILOT_DATA_DIR` → `$XDG_DATA_HOME/mempilot` (absolute only) → `~/.local/share/mempilot`.
- `sessions-yyyyMMdd.jsonl`: one `SessionRecord` per `mempilot run` (JSONL, schemaVersion 1).
- `history/scopes-yyyyMMdd.jsonl`: one `SliceSnapshot` per daemon tick (JSONL, schemaVersion 1).
- Local only: no network, no wharf writes; records include `argv` and `cwd`.

## JSON contracts (schemaVersion 1, camelCase, UTC ISO-8601)

Unavailable values are always `null`, never 0. Field names are stable; later versions only add
optional fields.

`SessionRecord` (`sessions[].sessions` / `run --json`): `schemaVersion`, `id`, `project`, `label`,
`argv`, `cwd`, `unit`, `startUtc`, `endUtc`, `durationMs`, `exitCode`, `memoryMaxBytes`,
`peakMemoryBytes`, `avgMemoryBytes`, `peakPids`, `cpuUsageUsec`, `sampleCount`.

`sessions --json` top level: `{ "schemaVersion": 1, "count": N, "sessions": [ ... ] }`.

`status --json` top level: `schemaVersion`, `supported`, `slice`, `host` (`memTotalBytes`,
`memAvailableBytes`, `swapTotalBytes`, `swapFreeBytes`), `sliceMemoryCurrentBytes`,
`sliceMemoryPeakBytes`, `scopes[]` (`unit`, `memoryCurrentBytes`, `memoryPeakBytes`, `memoryMaxBytes`,
`pidsCurrent`, `pidsPeak`, `cpuUsageUsec`), `note`.

`SliceSnapshot` (history JSONL): `schemaVersion`, `t`, `sliceMemoryCurrentBytes`,
`sliceMemoryPeakBytes`, `scopes[]` (same fields as above).

## Non-goals (v0.79 L1)

- No root/system processes, no sudo; unmanaged processes are not added automatically.
- No policy groups/priorities/freeze/auto-restore/kill (v0.80 L2).
- No Web/TUI, remote API/HTTP, or per-process traffic accounting.
- No GPU VRAM hard limits.
- Sampling in `mempilot run` is best-effort: very short commands may exit before the first sample;
  peak fields stay `null` (never a fake 0).
