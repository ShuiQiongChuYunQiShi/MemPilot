# Data dictionary and cleanup boundaries (v0.70.0 / A06)

> 中文主版本：[DATA-DICTIONARY.md](DATA-DICTIONARY.md)

Sources: `ResetService.DefaultFiles`, the store/recorder implementations, and `docs/PRIVACY.md`.
All paths are under `%APPDATA%\MemPilot\` on this machine (override with `MEMPILOT_DATA_DIR`;
resolution order in `MemPilotPaths`). **Before deleting any data, check for unresolved process
restore obligations** (see the end of this file).

## 1. What `/reset` actually deletes

`ResetService.DefaultFiles` is only: `config.json`, `feedback.json`, `audit.json`. Each is
deleted independently and the result is reported truthfully (missing file is not a failure).
Nothing else is deleted.

> v0.100.0 governance snapshots (`GET /api/resources`) and `resources precheck` reports are produced in
> memory/stdout only and are **not persisted**; only explicit `--apply` or the Projects page confirm
> button writes missing suggestions into `policies.json`.

## 2. Per-item dictionary

| File/dir | Content & creation | Location | Retention | `/reset` result | Full-cleanup precondition / note |
|---|---|---|---|---|---|
| `config.json` | Created on first settings save: thresholds, whitelist, mode profiles, `UpdateCheckEnabled`, `LeaseApiEnabled`, …; optional API key encrypted with DPAPI; v0.97.0 adds the compute-node registry `NodeApiNodes` (per-node tokens DPAPI-encrypted) | `%APPDATA%\MemPilot\` | Until changed or reset | **Deleted** (reported item by item) | Removal returns defaults (update check on, lease API off) |
| `feedback.json` | Created when the user marks keep/cleanable/workload | same | Until reset or manual delete | **Deleted** | Marks revert to automatic classification |
| `policies.json` | Policy rules (v0.91.0): per-app/project protect/whitelist/trim-only/allow-auto + memory budget (edited on the Policies page); v0.99.0 adds `Priority`; v0.100.0 adds `PressureAction` (inherit/none/trim/suspend/close) and `Source` (manual/precheck/priority/import) | same | Until manual delete | **Not deleted** | Contains local exe paths/directories/project ids and budgets; v0.100.0 resource precheck only **adds missing rules** after explicit `--apply` or Projects page confirmation (never overwrites existing rules); deleting it reverts to the default global lists and does not touch `config.json` |
| `audit.json` | Created on first audit (action/resume/rejection); ring of 2,000 | same | Hot file 2,000 entries; evicted entries go to `archive/audit-YYYYMM.jsonl`, kept **12 months** | **Deleted** (`archive/audit-*.jsonl` **not** deleted) | Archives survive `/reset` |
| `decisions.json` | Created on first decision log; ring of 5,000 | same | Hot file 5,000 entries; `archive/decisions-YYYYMM.jsonl` kept **12 months** | **Not deleted** | Evidence of what happened; share only via `report export` (redacted) |
| `behavior.json` | Behavior profile from observed presence/idle/audio | same | Until manual delete | **Not deleted** | Old `PRIVACY.md` wording saying reset clears it was corrected |
| `programs.json` | Program catalog cache (uninstall registry / Start Menu / install roots) | same | Refreshed by scans | **Not deleted** | Contains local program path index — do not copy out |
| `projects.json` | User project preferences / manual groups / dismissals / lease declarations | same | Until manual delete | **Not deleted** | Request priorities and user preference are stored separately (v0.69.0) |
| `external-projects.json` (optional, externally generated) | External project manifest (v0.71.0): project id/name/root/budgets/local ports/unit pids; v0.99.0 optional `priority` (0-100) and `serviceAttach` (bool, auto-attach a service lease to the exported local listening port); written by an external tool (`tools/wharf-projects-export.py`), **read-only** in MemPilot (configured path or data-dir default) | default `%APPDATA%\MemPilot\external-projects.json` | Updated by the external tool; MemPilot never modifies it | **Not deleted** (external file) | Contains project roots and ports; attribution stays in memory only; the `projects` CLI output excludes command lines and paths |
| `suspended.json` | `intent` before suspend, `suspended` after confirm; `restore-claimed` / `pending-verify` during restore | same | Until settled or manually reconciled | **Not deleted** | **Do not delete while recovery obligations are open**; contains process names/PID/start time |
| `lease-token.txt` | Written when lease API is enabled or token regenerated (v0.70.0: default-off startup does not create it) | same | Until regenerated or directory delete | **Not deleted** | Bearer token — never share; disabling the API does not delete the token |
| `lease-ledger.jsonl` | Lease terminal-evidence ledger (v0.93.0): released/expired/failed leases and cancelled/timed_out/failed queue entries with plan/budget/structured relief/restore results/verdict; v0.99.0 adds domain/CPU/GPU/hard-limit/auto-renew/service fields; created on the first terminal event | same | Max **1000 entries**, **30-day** retention (trimmed on append) | **Not deleted** | Contains requester/project, suspended process names/PID/start time and restore notes, failure detail; `mempilot lease export` reads it read-only (JSON/CSV); `/reset` does not delete it — remove the whole data directory for full cleanup |
| `lease-events.jsonl` | Lease lifecycle event stream (v0.94.0 / v0.99.0): **16 event types** (queued/promoted/started/renewed/released/expired/failed/restore_incomplete/guard_alert/queue terminal/budget_rejected + shadow `shadow.registered/exceeded/cleared`) with monotonic seq, cursor `evt-NNNNNNNNNNNN`, taskId/leaseId/state/verdict/budget/domain/resource attribution; created on the first event | same | Max **2000 entries**, **7-day** retention (trimmed on append) | **Not deleted** | Contains requester/project/taskId, lease id, suspended-process restore summary and failure detail; shadow events use `entity.kind="shadow"`; read by `/api/events`, the SSE stream and the Leases page event timeline; `/reset` does not delete it — remove the whole data directory for full cleanup |
| `history/` | `samples-YYYYMMDD.jsonl`, `gpu-YYYYMMDD.jsonl`, `self-YYYYMMDD.jsonl`, `net-YYYYMMDD.jsonl` | `%APPDATA%\MemPilot\history\` | Default **30 days** (`UsageRetentionDays`) | **Not deleted** | Contains process names/memory/GPU/network samples |
| `archive/` | `decisions-YYYYMM.jsonl` / `audit-YYYYMM.jsonl` | `%APPDATA%\MemPilot\archive\` | Default **12 months** | **Not deleted** | Same as above |
| `junk-advice.json`, `junk-rules.json`, `workload-rules.json`, `junk-corpus.jsonl` | Advice read/dismiss state, rules and evidence corpus | same | Until manual delete | **Not deleted** | Rule files are machine-specific evidence; read-only CLI must not migrate them |
| `killed.json`, `startup-actions.json` | Attempted close/kill records; startup-item original-value ledger | same | Until manual delete | **Not deleted** | Deleting `startup-actions.json` loses originals needed to restore user-changed startup values |
| `ai-session.json`, `lookups.json`, `trim-feedback.json` | AI session state, online lookup cache (7 days), trim release observations | same | Per policy | **Not deleted** | `lookups.json` is keyed by SHA-256 of the process path (no raw path or process name); caches remote status/summary; legacy plaintext-path keys are dropped on load |
| `diag.log`, `crash.log` | Diagnostics/crash logs | same | Append-only until manual clean | **Not deleted** | May contain paths/process names — do not paste publicly |
| `exports/` | User-invoked `audit export --out` / `network export` / `lease export --out` | user-chosen path | User-managed | **Not deleted** | Local full export is for local authorized staff; use `report export` for sharing |

### Linux node data directory (v0.96.0, separate from `%APPDATA%`)

The Linux compute node uses its own data dir: `$MEMPILOT_DATA_DIR` → `$XDG_DATA_HOME/mempilot` →
`~/.local/share/mempilot` (see `docs/LINUX-NODE.en.md`). It never touches Windows `%APPDATA%\MemPilot`.

| File/dir | Content & creation | Retention | Note |
|---|---|---|---|
| `sessions-yyyyMMdd.jsonl` | One `SessionRecord` per `mempilot run` (argv/cwd included; v0.98.0 adds deep-limit and GPU/throttled/oom observed fields) | Default 30 days (`node.json.retention.sessionsDays`) | Rotates to `.1`..`.N` (default 3) above `maxJsonlBytes` (default 16 MB); 0600 |
| `history/scopes-yyyyMMdd.jsonl` | One `SliceSnapshot` per daemon tick | Default 14 days (`historyDays`) | Same size rotation |
| `history/policy-yyyyMMdd.jsonl` | Policy action ledger `PolicyEvent` (freeze/unfreeze/restore) | Default 14 days | Startup recovery reads all history (rotated files and old days included) |
| `policy.json` (optional) | Policy groups/thresholds/autoFreeze (v0.98.0 adds group defaults `memoryMinMb`/`cpus`/`ioWeight`/`gpuDevices`/`gpuMemoryMb`) | Until manual delete | Hot-reloaded since v0.95.0; a malformed edit keeps the last valid config |
| `node.json` (optional, v0.95.0) | Runtime config: interval, retention, log rotation, web host/port/readOnly/`allowRemoteCancel`, `node.name` (v0.97.0); v0.96.0 adds `jobs` (retention/timeout/sample/log rotation/reconcile grace) | Until manual delete | Hot-reloaded; malformed edit keeps the last valid config |
| `jobs-yyyyMMdd.jsonl` (v0.96.0) | Background `JobRecord`s (status lines appended, latest per id wins; terminal states immutable; v0.98.0 adds deep-limit and GPU/throttled/oom observed fields) | Default 14 days (`node.json.jobs.retentionDays`) | JSONL size rotation; read by `mempilot jobs list/show`, `/api/node/jobs` |
| `timelines-yyyyMMdd.jsonl` (v0.96.0) | run/jobs `TimelineSample`s (id/kind/t/memoryBytes/pids/cpuUsageUsec) | Default 14 days (`jobs.retentionDays`) | JSONL size rotation; read by `jobs replay <id>` |
| `logs/jobs/<id>.log` (v0.96.0) | Merged job stdout/stderr | Pruned with jobs (by mtime); rotates per `jobs.logMaxBytes` (default 4 MB) x `logMaxFiles` (default 3) | Tail with `mempilot jobs logs <id>` |
| `health.json` (v0.95.0) | Daemon heartbeat snapshot (pid/version/ticks/errors/configError/uncleanRestarts, …) | Overwritten every tick (atomic write, 0600) | Clean exit writes `running=false`; read by `/api/node/health`, `mempilot health`, doctor |
| `logs/mempilotd.log` / `logs/web.log` (v0.95.0) | Run logs (start/stop/config reload/restore/errors/degraded) | Rotates at `logging.maxBytes` (default 1 MB) × `maxFiles` (default 3) | 0600; tail with `mempilot logs` |
| `node-token.txt` | Bearer token generated for non-loopback web listeners | Until rotated (`mempilot token --rotate`) or deleted | 0600; the token value is never printed |
| `node-id.txt` (v0.97.0) | Stable node identity `n-` + 16 lowercase hex (auto-generated; used for client nodeId binding/mismatch detection) | Until manually deleted or the data dir is cleared | 0600; not a credential, never rewritten by node.json |
| `mempilotd.lock` | Daemon single-instance lock | While the process lives | Released by the OS after a crash |
| `gpu-leases.jsonl` (v0.101.0) | Node-local GPU lease ledger (append lines, latest per id wins; `active`/`released`/`expired` with project/mode/gpuIndex/memoryMb/owner/unit/times/endReason) | No automatic deletion (expired entries get terminal `expired` rows; manual cleanup) | 0600; acquired/renewed/released by `mempilot run`/`jobs`, expired by reconciler `ExpireStale`; read-only via `gpu leases` and `/api/node/gpu/leases` |
| `gpu-leases.lock` (v0.101.0) | Cross-process GPU lease mutex lock file (no payload) | While processes live | Empty file kept; can be deleted manually when nothing is running |

> The node uninstall script **keeps** the data dir by default; only an explicit `--purge-data` deletes it; `/reset` does not touch the node dir.

## 3. Version check and optional network

| Behaviour | Default | What it sends | How to disable |
|---|---|---|---|
| Update check | **On** (`UpdateCheckEnabled = true`) | At most one `GET api.github.com/.../releases/latest` per 24 h, `User-Agent: MemPilot/<version>` only; check is not install | Toggle off in Settings; takes effect immediately; then no update request |
| Online lookup (optional) | **Off** (`OnlineLookupEnabled = false`) | Only when explicitly enabled and an endpoint/key is configured: VirusTotal sends only the path SHA-256; a custom endpoint sends `{hash}` plus `{name}`/`{publisher}`/`{product}` if present in the template (optional `x-api-key`) | Leave off/unconfigured = zero requests |
| Network health sampling | **On** (`NetworkSamplingEnabled = true`, ~15 s) | reads system connection tables/NIC stats and sends one ICMP ping to the **local default gateway** (LAN only); writes top process names, NIC name, port/retransmit/gateway RTT to `history/net-*.jsonl` (and `netinc-*.jsonl` on anomalies). v0.77.0's Network page "connections by object" reads the live IPv4 connection table in memory only (**not persisted**) | Turn off "Network health sampling" in Settings; no sampling/ping afterwards |
| Lease API | Off (`LeaseApiEnabled = false`) | Listens on `127.0.0.1` only (inbound, not outbound) | Toggle off in Settings |

For a customer that forbids network: turn update check off, do not enable/configure online lookup,
turn network health sampling off, and verify on an **isolated test network / test machine**
(the maintainer's daily machine is not customer-environment evidence; mark as 待试机 / pending test machine).

## 4. Preconditions for a full cleanup

1. **Check unresolved restore obligations first**: inspect `suspended.json` (or the "已挂起" page).
   Any `suspended` / `restore-claimed` / `pending-verify` / `intent` record means a process may
   still be suspended or its restore outcome is unknown. Restore/reconcile first; deleting
   `suspended.json` makes those obligations disappear and is not "cleaned up".
2. Export evidence first if needed: for sharing use `MemPilot.exe report export --preview`
   (then `--out`); local full report via `audit export`.
3. Exit MemPilot (confirm tray exit), then delete `%APPDATA%\MemPilot\` (or the
   `MEMPILOT_DATA_DIR` directory).
4. Uninstalling the app is **not** deleting data; `/reset` is **not** full cleanup (only 3 files).
5. After deletion, first launch recreates defaults (update check on, lease API off).

## 5. Redacted export (`report export`) vs full report

- `audit export`: local full diagnostics with raw process names/reasons/details — **do not send publicly**.
- `report export`: allow-listed fields (version, time range, fixed-enum counts, resource byte ranges,
  anonymous events); excludes process names, paths, usernames, command lines, tokens, free text,
  prompts, or customer material. Without `--out` or with `--preview` it only previews. With `--out`
  it previews, asks for confirmation, and writes nothing (including creating no directory) on cancel;
  write failure returns non-zero and never prints a success message. See `--help` and
  `tests/MemPilot.Tests/RedactedReportTests.cs`.
