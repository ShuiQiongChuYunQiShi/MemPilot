# Architecture

MemPilot is four .NET 10 projects: a shared Contracts library, the Windows shell/engine pair
with a one-way dependency, plus a standalone Linux compute-node console project (v0.79.0, `net10.0`, no UI):

```
MemPilot.App  (WPF shell, tray, 16 visible pages + 2 hidden-but-retained)
     │  only references
     ▼
MemPilot.Core (engine: classification, detection, disposition, observation)
     │  references
     ▼
MemPilot.Contracts (v0.106.0 shared net10.0 library: GPU DTOs/admission, Bearer auth, rotation primitives)

MemPilot.Node (Linux compute node CLI/JSON + `mempilot web`; net10.0 console, zero NuGet, references Contracts)
```

`MemPilot.Core` has **zero UI dependencies** — it could be driven from a
console host, a service, or tests. That is deliberate: the engine's rules are
the dangerous part, and rules you cannot run headless are rules you cannot test.

There is no `.sln` in this repository. Every command names its `.csproj`
explicitly. This is intentional — it keeps the dependency graph honest
(`App → Core` and nothing else; `Node` does not reference `Core`, because
`Core` targets `net10.0-windows`).

## Core services (the ones that matter)

| Service | Responsibility | Notable constraint |
|---|---|---|
| `ClassificationEngine` | Identity: exact-name rules, path fragments, WinVerifyTrust publisher rules, Steam library, program-catalog evidence | Hard-safety blocks (service/driver/anti-cheat/system-critical/security) run **before** user feedback, so a user mark can never strip protection. v0.31.0: `ProtectedNames` is enforced globally, not only inside the system-shell branch |
| `DisposalGuard` | **The single safety gateway** (v0.30.0): may this process be trimmed/suspended/closed/killed? | One pure function, fixed order: identity → category → workload → mode → game activity → in-use → lease caller → growth hysteresis. Every disposal entry point must go through it |
| `UnusedDetector` | "Is this actually unused?" — age, N observations, window, CPU, IO, audio | Idle state is keyed by `(pid, startTime)`; enumeration failure is fail-safe (treated as "has window / has audio") |
| `TrimSelection` | Thin wrapper over `DisposalGuard` for the trim path | v0.31.0: passes `GameActive` and `LastPostTrimBytes` — before that the batch paths neither saw game state nor did growth hysteresis |
| `CleanupEngine` | Executes L1 trim / L2 suspend / L3 graceful close / L4 kill | `guard` is a **required** parameter (v0.31.0) — a missing one is a compile error. Re-checks `(pid, startTime)` before any state change |
| `ResidentEngine` | The tick: scene scoring, auto actions, commit pressure, growth watch | Automatic paths never reach L4; game/AI-session gates |
| `AutoMemoryScheduler` | Scheduled standby-list housekeeping (v0.31.0) | Pure decision function; the only action is purging the low-priority standby list — no trimming, so no soft-fault cost |
| `CommitReliefPolicy` | Pure function deciding the commit-pressure response | v0.13: a failed purge escalates to the trim immediately (no cooldown for failures), plus the independent `FloorTrim` trigger (avail < 3 GB or commit margin < 10% → batch trim). v0.31.0: the veto condition is `AiSceneConfirmed`, not `AiSessionActive` — a misread game must not disable relief |
| `LeaseManager` / `LeaseApiService` / `LeaseEvents` / `LeaseEventStore` / `UnifiedSchema` / `LeaseEvidence` / `LeaseBudgetPolicy` / `LeaseLedgerStore` (v0.94.0) | The lease contract over local HTTP | Multi-lease ledger with serial relief (`TryReserve` → relief → `CompleteReservation`); server-side queue state machine `queued → reserving → active` (priority → non-preemptible → FIFO, wait/timeout/cancel via `/api/queue`, client-disconnect auto-cancel) with one pump task; idempotency keys (in-memory 24 h, replay/conflict; failed/timeout/cancelled release the key); `Preemptible` feeds ordering and read-only yield suggestions — active leases are **never** auto-released; restore happens before the HTTP response. v0.93.0 adds the verifiable chain: optional `planId` links `/api/plan` → lease; structured relief (action/observe reason/rollback/trim bytes/suspend bytes) + `plan`/`budget`/`restoreSummary`/`verdict` on responses; project/app budgets enforced in `TryReserve`/`TryEnqueue` (`409 lease_budget_exceeded`); failed relief rolls back suspended processes; restore treats already-exited processes as neutral; terminal evidence persisted to `lease-ledger.jsonl` (30 d / 1000) with `/api/leases/ledger` and `/api/lease/{id}/evidence`. v0.94.0 adds lifecycle events: `lease-events.jsonl` (2000 / 7 d, monotonic `seq` + opaque cursor), 13 event types recorded at every transition (v0.99.0 adds 3 `shadow.*` types → 16 total), `GET /api/events` (cursor + long-poll), `GET /api/events/stream` (SSE, 15 s heartbeat, `Last-Event-ID`, 8 independent slots), `GET /api/schema`, and optional `taskId` threaded through plan/lease/events/evidence/ledger with unified `task`/`lease`/`resource` projections |
| `LeaseAdmission` / `ShadowLeaseManager` / `ServiceLeaseCoordinator` / `LeasePriorityPolicy` (v0.99.0) | Three-domain lease foundation (Windows) | `ResourceDomain` (`system`/`third_party`/`project`) + pure CPU/GPU admission (CPU sum ≤ 100; GPU same-project max commitment, cross-project `exclusive` mutex, shared `used + committed + req ≤ total − 512 MiB`, fail-closed on probe/usage/ambiguous multi-GPU); `LeaseManager` validates budget+CPU+GPU atomically inside its lock (reserve/enqueue/promotion); observe-only `Service` leases (root pid required, excluded from task budgets, auto-renew half-TTL while root alive, released on exit/expiry); `JobObject` hard limits (`JOB_OBJECT_LIMIT_JOB_MEMORY`, CPU rate `ENABLE\|HARD_CAP`) with `lease run` exit 7 `E_LEASE_HARD_LIMIT` and `--auto-renew`; `lease check`/`lease attach`; shadow leases (`shadow-<kind>-<target>`, `/api/shadows`, `shadow.registered/exceeded/cleared`); project/app priority rules (`PolicyRule.Priority`, `inherit` mode, `app` kind, `mempilot priority set/list`) feeding lease/shadow defaults and trim/suspend candidate order, plus UI alert/quick P20/P50/P80 controls |
| `ResourceGovernance` / `ResourcePolicyReliefPlanner` / `ResourcePrecheck` (v0.100.0) | Three-domain resource governance and unified pressure policy | `ResourceGovernance.Build` is a pure snapshot (`system`/`third_party`/`project`; project via `ExternalProjectLedger`, app families via `AppIdentityCatalog`; unavailable GPU/CPU stay `null`) served read-only by `GET /api/resources` (503 when the host has not wired a provider). `ResourcePolicyReliefPlanner.Resolve` is shared by `ResidentEngine.Pressure` (CommitRelief/FloorTrim) and `LeaseHardPlanner`/`LeasePlanner`: default exclusions (system domain/Unknown/protected/foreground/active lease roots/audio; own projects via `DisposalGuard`), proxy/VPN names never suspended/closed, action matrix `inherit/none/trim(L1)/suspend(L1+L2)/close(L1+L2+L3 explicit)`, app rule priority over project; L4 is never automatic. `ResourcePrecheck.Build` is read-only; `Apply` (CLI `--apply` or UI confirm) creates only missing rules (`Mode=inherit`, `Source=precheck`) and never overwrites existing rules; targets are `project`/`app` only (system/Unknown are excluded). |
| `JobStore` / `JobWorker` / `JobSubmitter` / `JobReconciler` / `JobCommands` (v0.96.0) | Linux node background jobs and limits | Unit generalization: `.scope` and `.service` under `mempilot.slice` (policy applies to both); `mempilot jobs submit` writes a queued `JobRecord` (`jobs-yyyyMMdd.jsonl`) and starts a transient service (`systemd-run --user --quiet --collect --unit=... --slice=mempilot.slice`) whose main process is `mempilot jobs exec --job-id <id> --data-dir <dir>`; worker runs the command in the service cgroup, merges stdout/stderr to `logs/jobs/<id>.log` (size-rotated), samples `timelines-yyyyMMdd.jsonl`, enforces `--timeout-seconds` (`timed_out`, exit 124), SIGTERM cancel (`canceled`, 143); `TryAppendJob` makes terminal states (`succeeded/failed/canceled/timed_out/lost`) immutable; limits `--cpu-percent` (`CPUQuota`) and `--pids-max` (`TasksMax`) with `policy.json` group defaults; `jobs list/show/logs/cancel/replay`; daemon reconciles vanished units to `lost` after `jobs.reconcileGraceSeconds` and prunes jobs/timelines/logs; read-only `GET /api/node/jobs`; Windows compute-node page adds a background-jobs table |
| `NodeRegistry` / multi-node compute-node page / node meta API (v0.97.0) | Linux III: multi-node and remote management | `AppConfig.NodeApiNodes` (per-node endpoint/token/allowWrites/expectedNodeId; tokens DPAPI-encrypted; legacy single-node fields auto-migrated to a `default` node); the Windows compute-node page lists all enabled nodes, refreshes meta+status+health in parallel with per-node failure isolation, renders details for the selected node only, merges overview/scope/job rows in place by Id, and gates all POSTs on a per-node write switch + nodeId binding match; node side adds `GET /api/node/meta` (stable `node-id.txt`, `node.json.node.name`, capabilities/writeCapabilities), read-only `GET /api/node/jobs/logs`, opt-in `POST /api/node/jobs/cancel` (`web.allowRemoteCancel`, default off; stops only the job unit via `systemctl --user stop`), and `mempilot token --rotate` |
| `GpuProbe` / `GpuAdmission` / `GpuLeaseStore` / deep cgroup isolation (v0.98.0; AMD + leases v0.101.0) | Linux V: GPU, deep isolation and node-local leases | Read-only GPU probe (`GET /api/node/gpu`, `mempilot gpu`, doctor `gpu`): NVIDIA `nvidia-smi`, falling back to AMD sysfs (`vendor=0x1002`, `mem_info_vram_total|used`, `tool=amd-sysfs`/`vendor=amd`) with optional `rocm-smi --showpids` (`processNote` when absent), process attribution via `cgroup.procs`; node meta adds `gpu`/`gpu-leases` capabilities and `controllers[]`; submit-time GPU admission + soft device visibility (`CUDA_VISIBLE_DEVICES`); new limits `--cpus`/`--memory-min-mb`/`--io-weight` mapped to `AllowedCPUs`/`MemoryMin`/`IOWeight`; `ScopeStats`/records add cpus/memoryMin/ioWeight/cpu-throttled/oom/max-event fields; v0.101.0 adds `GpuLeaseStore` (`gpu-leases.jsonl` + cross-process lock): `run`/`jobs` `--gpu-memory-mb --gpu-mode shared\|exclusive --gpu-index --project`, shared same-project max, cross-project exclusive mutex, 512 MiB reserve, fail-closed, 3600 s TTL with half-TTL renewal, release on run end/job terminal/lost/expiry, read-only `mempilot gpu leases` + `GET /api/node/gpu/leases`; Windows node page adds a read-only GPU card (unavailable/legacy explicit) |
| `NodeConfig` / `PolicyConfigWatcher` / `FileRotation` / `NodeLog` / `NodeHealth` / `DaemonHeartbeat` / `NodeHealthEvaluator` (v0.95.0) | Linux node single-node reliability | `node.json` runtime config (interval/retention/log rotation/web defaults; hot-reloaded, malformed edit keeps the last valid config) alongside `policy.json`; size-based rotation for run logs and daily JSONL (readers merge `.1..N`, prune removes rotated files); daemon `health.json` heartbeat (atomic write, stale threshold `max(3 × interval, 30 s)`, consecutive-error degraded, unclean-restart count, manager-cgroup re-resolve); `/api/node/health` adds `nodeStatus`/`daemon`/`uptimeSeconds`; `mempilot config/health/logs`; `tools/{install,upgrade,uninstall}-linux-node.sh` (Restart=always units, upgrade rollback); doctor adds `node-config`, `data-dir-writable`, `disk-space`, `daemon-heartbeat`, `systemd-units`, `linger` (all non-critical) |
| `GpuMonitor` / `GpuMemoryService` | VRAM observation and AI-session detection | Adapter usage comes **only** from PDH — DXGI's `QueryVideoMemoryInfo` is per-process and is stored separately as a diagnostic |
| `JunkEvidenceEngine` | Four-axis junk evidence: identity / behaviour / relation / lifecycle | v0.31.0: actually consulted by `JunkAdvisor`. Red needs ≥2 failing axes, Tier A/B identity evidence, and a usable identity axis |
| `ProcessFamilyMap` / `VerifiedProcessWhitelist` | Process-family collapsing and verified-normal-background list | Both have review dates; a hit on the whitelist is a hard `Pass`, not a score deduction |
| `AppIdentityCatalog` / `OccupancyLedger` (v0.76.0) | App-family identity (MultiProcessApps + a read-only download-guard identity copy generated by `tools/sync-dg-whitelist.py`) and the pure unified occupancy ledger (external projects first, then app families, everything else left out) | Signer/publisher fallback only when the signer is unique to one non-multi-process entry; generic vendor signatures are never used to attribute a process to an app. One PID belongs to one row |
| `KillPlan` / `ProjectKillPlan` (v0.75–v0.76) | Pure L4 kill planning over attributed process candidates | PID de-dup → ±2 s start-time identity check → `DisposalGuard.Check(L4Kill)`; `ProjectKillPlan` is a compatibility facade over `KillPlan` |
| `NetworkHealthSampler` / `NetworkHealthRecorder` | 15 s network-health sampling + incident windows in `history/net-*.jsonl` / `netinc-*.jsonl` | Fail-soft per sub-sample; `GwRttMs = -1` is the "timeout / not measurable" sentinel (never 0, never loss) |
| `NetworkConnections` / `ConnectionAttribution` / `NetworkHistory` (v0.77.0) | Live IPv4 TCP/UDP connection snapshot; pure per-object attribution over `OccupancyLedger` rows; 24h reader + summary over existing `net-*.jsonl` | Read-only; the live snapshot is never persisted and no traffic-byte claim is made; unknown PIDs aggregate as `unattributed` (no guessing) |
| `AiSessionDetector` | VRAM session state machine | v0.31.0: takes a non-AI process set (games/launchers/anti-cheat) and scales thresholds with total VRAM |
| `DecisionLog` | Every automatic decision, with reasons | Kind-bucketed quotas so `Lease`/`AiSession` records cannot be evicted by noise |
| `PolicyStore` / `PolicyEvaluator` / `PolicyPreview` (v0.91.0; v0.100.0 adds `PressureAction`/`Source`) | Per-app/project policy rules (`policies.json`: protect / whitelist / trim-only / allow-auto + memory budgets + priority + pressure action + source), pure policy evaluation (effective mode, hit explanations, app groups, budgets) and the read-only pre-disposal preview over auto-clean, junk sweep, startup junk and unused candidates | Rules only act in `DisposalGuard`'s preference layer via `PolicyOptIn`; hard invariants are never relaxed; project budgets override the external manifest's `memoryBudgetMb`; app budgets are advisory only. `PressureAction` (`inherit`/`none`/`trim`/`suspend`/`close`) is enforced by `DisposalGuard` and `ResourcePolicyReliefPlanner`; `Source` records origin (`manual`/`precheck`/`priority`/`import`); precheck rules are `Mode=inherit` and never overwrite existing rules |
| `ConfigStore` | JSON config with DPAPI-protected API key | Saves a deep-copied snapshot under a lock; persisted keys use stable ids (`PersistedIds`); user-visible strings go through `UiTerms` |

## The action ladder

```
L1 trim working set      EmptyWorkingSet          safe, reversible by OS
L2 suspend process       NtSuspendProcess         atomic, registered, restorable
L3 graceful close        WM_CLOSE → wait          may escalate to L4 on timeout (manual paths only)
L4 force kill            TerminateProcess         manual only, double confirmation
```

Automatic paths cap at L1/L2. L3 requires per-item confirmation. L4 is automatic
in exactly one place: the startup-cleanup policy (`StartupJunkPolicy`, v0.52.0),
which is off by default, starts in shadow mode, and still passes every check in
`DisposalGuard` before acting (user decision 2026-12-09). Everywhere else L4 is
never automatic, and a source-level test fails the build if `JunkSweeper` ever
emits an L4 again.

Since v0.30.0 the decision of *whether* an action may happen is not made at the ladder level
but in `DisposalGuard`, a single pure function. `TrimSelection` and `JunkSafetyFilter` are thin
wrappers over it. v0.31.0 made `CleanupEngine.Execute`'s `guard` parameter required, so a new
entry point cannot silently bypass it — the compiler rejects it.

## Entry points that must run before the single-instance mutex

`App.xaml.cs` branches on `--mcp`, `lease run`, `lease export` (v0.93.0), `lease report` (v0.102.0), `lease <status|plan|check|acquire|attach|renew|release|queue|cancel|events|evidence|ledger>` (v0.94.0/v0.99.0), `priority set|list` (v0.99.0), `policy set|list` and `resources precheck` (v0.100.0), and (v0.31.0) `--metrics` **before** creating the
single-instance mutex. All are headless, short-lived processes that must be able to run
while the GUI is up; behind the mutex they would be treated as "a second instance", try to
raise the existing window, and exit. Each branch wraps its work in `Task.Run` because
`OnStartup` runs on the Dispatcher thread — a synchronous `GetAwaiter().GetResult()` there
deadlocks.

`--metrics --json` is a **read-only** snapshot producer for external tools. It must not
construct `UsageRecorder` / `GpuRecorder` / `GpuMonitor` (their constructors prune and their
writes append JSONL), and it loads the program catalog with `TryLoad`, never `LoadOrBuild`.

## Why some tests read source code

`tests/MemPilot.Tests/RegressionGuardTests.cs` contains assertions like
"this file must contain `IsStillSameProcess`". This is not elegant; it exists
because several real incidents shipped with green unit tests — the code
compiled, the tests passed, and the feature was broken in a way only visible
on a real machine (a route key that no longer matched a tab tag, a silently
swallowed enumeration failure, a purge whose result was discarded). Where a
behaviour cannot be triggered deterministically in CI, the guard asserts the
pattern that caused the incident cannot come back.

## Data layout

Everything lives under `%APPDATA%\MemPilot`:

```
config.json            settings (API key DPAPI-protected, stable-id keys)
decisions.json         decision log (5,000 cap, kind quotas)
audit.json             action audit with before/after measurements
archive/               evicted decision/audit entries (12-month retention)
history/samples-*.jsonl  5-minute system snapshots, 30-day retention
history/gpu-*.jsonl    30-second VRAM snapshots, 30-day retention
history/self-*.jsonl   self-cost minute aggregates (v0.18.0)
history/net-*.jsonl    network health frames (v0.44.0), 15 s default, same retention
history/netinc-*.jsonl incident captures: 60 frames before + 30 after an anomaly, 1 s granularity
history/projects-*.jsonl 5-minute project observations (v0.73.0): project id, rating and aggregate
                       numbers for running external projects only; no process names, paths or
                       command lines; 30-day retention
ai-session.json        open AI session state (survives restart; deleted on session end)
behavior.json          per-process behaviour ledger (capped at 1,000 names)
feedback.json          user marks (keep/cleanable/workload) — copy-on-write store
killed.json            recently disposed processes (for one-click relaunch)
lease-token.txt        lease API bearer token (same-user boundary, documented)
lease-ledger.jsonl     lease terminal evidence ledger (v0.93.0): released/expired/failed leases and
                       cancelled/timed_out/failed queue entries with plan/budget/relief/restore
                       evidence and verdict; 1000-entry cap, 30-day retention; read-only CLI export
                       (`mempilot lease export`), fail-soft writes
lease-events.jsonl     lease lifecycle event stream (v0.94.0; v0.99.0 adds 3 shadow.* types): 16 event
                       types with monotonic seq and opaque cursor (evt-NNNNNNNNNNNN),
                       taskId/leaseId/state/verdict/plan/restore/domain/resources/node;
                       2000-entry cap, 7-day retention; cursor API + SSE; fail-soft writes
programs.json          program catalog cache (24 h TTL)
suspended.json         currently suspended processes (survives restart;
                       v0.15 adds ResumeAtUtc for timed suspend with auto-resume)
junk-advice.json       junk-suggestion learning ledger (dismiss/accept counts)
projects.json          user project preferences (manual groups / priority overrides / dismissals)
policies.json          per-app/project policy rules (v0.91.0): protect / whitelist / trim-only /
                       allow-auto + memory budgets; v0.99.0 priority; v0.100.0 PressureAction
                       (inherit/none/trim/suspend/close) + Source (manual/precheck/priority/import)
                       (project rules override external budgets; precheck --apply adds missing rules only)
external-projects.json read-only external project manifest (v0.71.0; written by an external
                       tool such as tools/wharf-projects-export.py — MemPilot never writes it;
                       configured path or this default location)
startup-actions.json   startup disable/restore ledger with original registry values
lookups.json           online lookup cache (7 days; path SHA-256 keys, no raw path/name)
trim-feedback.json     trim release-rate observations
junk-rules.json        user-confirmed junk rules (also read by read-only CLI entries)
workload-rules.json    user-confirmed workload rules
junk-corpus.jsonl      labelled evidence corpus (junk decision calibration)
diag.log / crash.log   diagnostics and crash log (not auto-deleted)
```

Nothing is written outside that directory (the exception is the optional
Windows event log audit).

Linux compute-node data lives in its own data dir (`$MEMPILOT_DATA_DIR` / `$XDG_DATA_HOME/mempilot` /
`~/.local/share/mempilot`), never in `%APPDATA%`: `sessions-yyyyMMdd.jsonl`,
`history/{scopes,policy}-yyyyMMdd.jsonl` (size-rotated `.1..N` since v0.95.0), `policy.json`,
`node.json` (v0.95.0 runtime config, hot-reloaded; v0.96.0 adds `jobs`), `health.json` (v0.95.0 daemon heartbeat),
`logs/{mempilotd,web}.log` (v0.95.0, size-rotated), `jobs-yyyyMMdd.jsonl` + `timelines-yyyyMMdd.jsonl`
(size-rotated, v0.96.0), `logs/jobs/<id>.log` (v0.96.0), `node-token.txt` (rotatable since v0.97.0),
`node-id.txt` (v0.97.0 stable node identity), `mempilotd.lock`, `gpu-leases.jsonl` + `gpu-leases.lock` (v0.101.0 node-local GPU leases).

Windows stores the multi-node compute-node registry (`NodeApiNodes` with per-node DPAPI tokens,
write switch and bound `expectedNodeId`) in `%APPDATA%\MemPilot\config.json`; legacy single-node
`nodeApiEndpoint`/`nodeApiToken` values migrate to a `default` node (v0.97.0).

## Release pipeline

Release goes through the **wharf approval chain**, not a terminal prompt:
`wharf version start` → `wharf test` (evidence bound to HEAD) → `wharf release --dry-run`
(creates an approval request) → **a human clicks approve in the wharf dashboard** → the job
calls `tools/publish-release.ps1 -ApprovalFile <json>`, which verifies the approval file, runs
the test gate, tags, pushes, and dispatches the workflow.

The script never reads stdin. Falling back to "type yes" would turn the gate into a bypass, and
the approval file is issued and consumed by wharf — the script only reads it. There is no
`-Yes` / `-Force` flag and no way to skip `dotnet test`. Tag pushes alone never publish.

`release.yml` builds all five assets (portable zip, self-contained Windows exe, per-user installer, Linux node ELF, `SHA256SUMS.txt`), optionally signs, and appends
verification instructions to the release notes.
