# External project manifest and rating (English summary)

> Chinese main version: [PROJECT-SOURCE.md](PROJECT-SOURCE.md). This is a concise mirror of the
> contract; the Chinese file is authoritative when they differ.

**Scope (v0.71.0, extended in v0.72.0)**: read-only observation and rating of externally managed
projects (first provider: wharf). MemPilot never touches processes, never requests leases for
projects, and never adds them to protection/disposal rules.

## Source

A local JSON file (read-only, no network, no writes):

1. Settings → "Project observation" → `AppConfig.ExternalProjectsPath`; or
2. when empty, `<data dir>/external-projects.json` (`%APPDATA%\MemPilot\external-projects.json`); or
3. `MemPilot.exe projects --source <file>`.

`tools/wharf-projects-export.py` builds the file from `~/.wharf/registry.json`, each project's
`wharf.project.json` and `~/.wharf/instances/<project>-*.json` (read-only for wharf). Since
v0.101.0 it also reads optional read-only self/extra descriptors: `<registry dir>/self-project.json`
(on this machine `~/.wharf/self-project.json`, used to include wharf itself) by default, plus
`--extra <file>` (repeatable); entries are merged and sorted by id without writing the registry or
any external project. Any other tool that emits the same format works too.

Auto-refresh (v0.78.0): `tools/wharf-projects-export-task.ps1` registers a per-user scheduled
task `MemPilot-WharfProjectsExport` that runs the exporter every 4 hours by default (no window,
no admin required):

```powershell
powershell -ExecutionPolicy Bypass -File tools/wharf-projects-export-task.ps1 -Action install
powershell -ExecutionPolicy Bypass -File tools/wharf-projects-export-task.ps1 -Action status
powershell -ExecutionPolicy Bypass -File tools/wharf-projects-export-task.ps1 -Action uninstall
```

Optional parameters: `-IntervalHours` (default 4), `-OutputPath` (default
`%APPDATA%\MemPilot\external-projects.json`), `-PythonExe` (auto-detected). The task only calls
the exporter; it never modifies wharf state and there is no on-change hook, so wharf project
changes lag by at most one refresh interval. The exporter writes atomically (same-directory
temp file + `os.replace`), so readers never observe a partial file.

## Format (schemaVersion 1)

```json
{
  "schemaVersion": 1,
  "generatedAt": "2026-12-20T08:00:00Z",
  "source": "wharf",
  "projects": [{
    "id": "zhishiku", "name": "zhishiku", "kind": "service",
    "root": "D:\\work\\zhishiku",
    "memoryBudgetMb": 2304, "vramBudgetMb": null,
    "priority": 60, "serviceAttach": true,
    "lease": { "mode": "default", "priority": 60, "serviceAttach": true },
    "ports": [7801],
    "units": [{ "id": "server", "pids": [{ "pid": 1234, "startTime": "2026-12-20T08:00:00Z" }] }]
  }]
}
```

- Budgets are MB = 1024×1024 bytes (same unit as wharf's `memBudgetMb` / `rssMb`).
- `priority` (optional, v0.99.0, 0-100) is the project's fallback priority (local policy rule
  `Priority` wins) used for shadow leases and default lease priority; the exporter reads it from
  `manifest.resources.lease.priority`.
- `serviceAttach` (optional bool, v0.99.0, default false): when true and the project is running,
  MemPilot auto-attaches an observe-only `Service=true` lease to the local listening pid on the
  exported port (deduped, released when inactive); the exporter reads it from
  `manifest.resources.lease.serviceAttach`.
- `lease` (optional object, v0.101.0): sanitized whitelist copy of `resources.lease` (`mode`,
  `enabled`, `gb`, `ttlSeconds`, `policy`, `cpuPercent`, `gpuVramMb`, `gpuMode`, `gpuIndex`,
  `maxMemoryMb`, `priority`, `autoRenew`, `serviceAttach`; invalid values/unknown fields dropped;
  null when no valid field exists), consumed by MemPilot resource precheck/default lease logic.
- `root`, `ports`, `units` are optional; only local ports should be listed (`host == "remote"`
  is skipped by the exporter). `units[].pids[]` accepts `{pid, startTime}` (ISO-8601 UTC or epoch
  ms; ±2 s tolerance for PID-reuse checks) or a bare pid. Since v0.106.0 a bare pid / missing
  `startTime` is **not attributed** (PID reuse cannot be excluded; prefer fewer attributions).
- Unknown fields are ignored; defaults are null/empty. Limits: 4 MiB, 2000 projects. Parse
  errors are short codes, never crashes: `not_configured`, `not_found`, `too_large`,
  `empty`, `invalid_root`, `invalid_json`, `missing_schema`, `unsupported_schema: N`,
  `missing_projects`, `too_many_projects`, `read_failed: <Type>`.

## Attribution evidence (strong → weak)

| # | `basis` | Rule |
|---|---|---|
| 1 | `unit` | unit instance pid + start time (±2 s); missing/mismatching start time or unreadable process → not attributed |
| 2 | `path` | executable path under `root` (path boundary; longest root wins) |
| 3 | `cmdline` | command line mentions `root` (slashes normalised, case-insensitive, boundary; longest root wins) |
| 4 | `port` | declared local port is listened on by a pid (TCP LISTEN, IPv4 + IPv6) |
| 5 | `tree` | parent already attributed → child inherits (direct evidence for the child wins) |

One process maps to at most one project; unmatched processes are not counted (no guessing).
Attribution is for observation only; it grants no disposal or protection rights.

## Observation

| Metric | Definition |
|---|---|
| `workingSetBytes` (main) | summed working set (comparable with wharf `rssMb` / `memoryBudgetMb`); `privateBytes` also reported |
| `gpuBytes` | summed per-PID dedicated VRAM; `null` when per-process GPU data is unavailable |
| `cpuPercent` | two-sample delta (`delta / dt * 100 / ProcessorCount`); `null` when not sampled |
| `processCount` / `running` | matched processes; `running = processCount > 0` |

Unavailable values are always `null`, never `0`. When no process matches: `running=false` and all
observed values are `null`.

## Rating (`ProjectRating`, pure, display only)

`idle` (not running) · `unknown` (memory observation or budget missing) · `ok` · `high`
(ratio ≥ 0.7) · `over` (ratio > 1.0). Ratio = observed / budget, worst of memory and GPU; a ratio
of exactly 1.0 is `high`. CPU is displayed only and does not affect the rating.

## CLI

```
MemPilot.exe projects [--source <file>] [--json] [--pretty] [--sample-ms N] [--help]
```

Read-only (intercepted before the single-instance lock; no data-directory creation, no writes,
no network). Exit codes: `0` completed (a missing/unreadable manifest is `source.ok=false`),
`1` collection failure, `2` bad arguments. `--sample-ms` 0–10000 (default 1000); `0` → CPU null.

JSON: `schemaVersion`, `ts`, `version`, `cpuSampled`,
`source{path, ok, error, generatedAt, declaredSource, projectCount, stale}`, `machine{...}`,
`projects[]{id, name, kind, running, processCount, budget{memoryBytes, vramBytes},
observed{workingSetBytes, privateBytes, gpuBytes, cpuPercent}, rating{level, memoryRatio, gpuRatio},
basis{...counts}}`. **No command lines, process paths or project roots.**

`source.stale` (v0.72.0): `true` when the manifest file has not been updated for more than
`StaleAfterHours = 24` h; `null` when there is no timestamp. The Projects page shows the same
staleness hint.

## Relation to the lease API (v0.72.0)

- Manifest `id` is the canonical project identity. A lease `project` matching a manifest id
  (case-insensitive, trimmed) is canonicalised to the manifest `Id` by `POST /api/lease` and
  `POST /api/plan`; unknown strings are kept unchanged (free-string compatibility). When the
  host wires the manifest resolver, `/api/status` `capabilities` includes
  `"lease.project-canonical"`.
- `mempilot lease run --project <id> -- <cmd>` may omit `--gb`: the target is
  `memoryBudgetMb / 1024` (minimum 0.5 GB); explicit `--gb` wins; unknown project or missing
  budget → exit 2. The CLI also canonicalises `project` locally before sending.
- The Projects page shows active leases matching the canonical project id.
- Lease protection is unchanged: `requesterPid` subtree only; no fuzzy protection by project name.

## History, detail panel and over-budget alerts (v0.73.0)

- **History**: `ProjectHistoryRecorder` writes one `history/projects-YYYYMMDD.jsonl` sample every
  5 minutes (local-day files, retention = `UsageRetentionDays`, default 30 days). Only **running**
  projects are recorded, with `id`, rating (`ok`/`high`/`over`) and aggregate numbers
  (working set / GPU / CPU / process count; unavailable values are `null`). **No process names,
  paths or command lines** are stored. The setting `ProjectHistoryEnabled` (Settings → Project
  observation, default on) can disable it. `projects --json`, `/api/*` and `--metrics` are unchanged.
- **Projects page (v0.73.0)**: left list (each card adds a 24h memory sparkline and peak; budget
  ratio when a budget exists, bytes otherwise); right detail panel for the selected project:
  current usage/budget/lease, 24h trend chart (with a 100% budget line when budgeted), 24h
  summary (peak/avg/sample count), 24h rating changes (last 5) and attributed processes (name,
  PID, working set, GPU, CPU, basis; in-memory only, at most 50 rows).
- **Over-budget alerts**: `ProjectAlertPolicy` raises an event only when a project stays `over`
  for at least 60 s; the same project re-alerts at most every 30 min; returning to non-`over`
  re-arms it. Events are written to the decision log (`Kind=ProjectBudget`,
  `Code=project.over_budget`) and — when both `ProjectAlertsEnabled` (default on) and
  `ShowAlerts` are on — send a **tray balloon only** (never the home banner). No disposal, no
  lease request.

## Integration with wharf v0.126.0 (W1–W3, 2026-12-21, MemPilot 0.73.0)

- **W1 `wharf res`** reads `projects --json`: verified `mempilot.ok=true`, `version=0.73.0`; after
  re-running `python tools/wharf-projects-export.py` the manifest has 18 projects (new `yunti`),
  and `wharf res --json` lists 18 rows (8 running with non-null `sampledMb`, 10 idle null) with
  `rating / cpuPercent / processCount / observedAt`. **Re-run the exporter when wharf adds or
  removes projects**, otherwise new projects show `sampledMb=null`. W1 calls `--sample-ms 0`, so
  `cpuPercent` is null by contract (real CPU% would need `--sample-ms N` on the wharf side).
- **W2 `wharf run --lease`**: `wharf run lianghua --lease --confirm --json -- node -e ...` showed
  an active lease in `/api/leases` during the run (`project=lianghua`, `targetAvailableGb=2` from
  `memBudgetMb 2048/1024`, `achievedAvailableGb≈10.5`, `requester=cli`); after exit `exitCode=0`,
  `lease.result={childExit:0, leaseRelease:ok, restore:ok}` and `/api/leases` was empty.
  `/api/status` capabilities include `lease.project-canonical`. `~/.wharf/mempilot.json` now points
  to the installed exe (`%LOCALAPPDATA%\Programs\MemPilot\MemPilot.exe`, `exeSource=config`).
- **W3 `wharf release --version`**: `0.73.0` and `v0.73.0` follow the same validation path; `0.73`
  returns `E_BAD_VERSION`. (Dry-run currently stops at the evidence gate because HEAD is the
  receipt commit `51fe2a3` while `EV-20261221-002` is bound to `3ba5597`; no approval was created.)

## Overview and alert convergence (v0.74.0)

- **Cross-project overview**: `ProjectOverview.Build` aggregates the 24h `history/projects-*.jsonl`
  samples into per-sample total managed working set / running count / over count, window
  peak/average/latest totals (empty samples count as 0), over entries, and per-project summaries
  (peak/avg/last/samples/over-samples; unavailable values stay `null`). The Projects page top
  card adds a 24h total-working-set line with current/peak/samples/over entries text; the
  History page adds a "Project usage (24h)" card (total chart + table: project / avg / peak /
  latest / over-vs-samples). Source remains the v0.73 5-minute history (running projects only;
  no process names, paths or command lines). File format, `projects --json`, `/api/*` and
  `--metrics` are **unchanged**.
- **Alert convergence**: `ProjectAlertPolicy` now alerts **once per over-budget episode** (fires
  after ≥60 s over; re-arms only after returning to non-over; no more 30-minute repeats).
  Optional **quiet hours**: `ProjectAlertsQuietHoursEnabled` (default off),
  `ProjectAlertsQuietStart/End` (default `22:00`/`08:00`, 24h `HH:mm`, may cross midnight,
  left-closed/right-open; invalid or equal endpoints fail open). During quiet hours over-budget
  events are not emitted and not marked alerted, while state tracking/clearing continues — the
  first observation after quiet ends emits once. Settings → Project observation adds the quiet
  hours checkbox and start/end fields (invalid values are ignored on save). Event/balloon/master
  switch semantics (`ProjectAlertsEnabled` + `ShowAlerts`, tray balloon only, never the home
  banner) are unchanged.

## Project disposal (v0.75.0)

- **Explicit action**: the attributed-processes section of the project detail panel gains
  "Force-kill project processes (L4, confirm)" (shown only when the selected project has
  attributed processes). It requires an explicit click and **two confirmations** (first lists the
  killable count plus names/PIDs/basis and the skipped count with reasons; second is the L4 final
  confirm). **No automatic trigger, no schedule, no name-based fuzzy matching**; unattributed
  processes are never touched.
- **Safety boundary**: the pure `ProjectKillPlan` (Core) re-matches attributed processes against
  the live snapshot by PID + start time (±2 s) and runs `DisposalGuard.Check(..., L4Kill, guard)`;
  only allowed processes are killable, the rest are skipped with reasons. The context uses
  `ManualOverride=true` (bypasses preference rejects such as workload/mode-keep/multi-process-app),
  but **never** hard invariants: MemPilot itself, lease-caller subtree, protected/system/service,
  driver/security/unknown category/AI generation/game/container, foreground, audio. Without a
  guard context everything is skipped and nothing executes.
- **Execution/records**: per process `CleanupEngine.Execute(L4ForceKill)` reuses
  `OpenVerified(pid, startTime)` TOCTOU verification, audit log, Windows event log and
  `DisposalRegistry` (relaunchable record); decision log `Kind=ProjectKill`, `Code=project.kill`;
  status bar summarizes ended/requested/skipped/failed.
- **Contract**: `ExternalProjectProcess.StartTimeUtc` is for in-memory/GUI identity verification
  and force-kill only; it does **not** enter `projects --json` (field set unchanged) and
  `/api/*`, `--metrics` and history file format are unchanged.

## Home unified occupancy ledger (v0.76.0)

The home page's "Who is using memory (projects & apps)" uses the unified occupancy ledger
(`OccupancyLedger`, read-only): external projects are attributed first via
`unit → path → cmdline → port → tree`; remaining processes are grouped into app families
(`MultiProcessApps` + download-guard's read-only identity catalogue `AppIdentityCatalog`);
unknown processes are left out, never guessed. A row's "End all" reuses the v0.75 L4 path
(double confirmation, `DisposalGuard` safety gateway, audit/relaunchable records) and writes an
`OccupancyKill` decision log entry. `AppIdentityCatalog.Generated.cs` is generated read-only from
download-guard's `VerifiedWhitelist` by `python tools/sync-dg-whitelist.py` (Id / Names / Signers /
VerifiedOn / ReviewDue only); rerun the sync after the whitelist changes and verify with
`python tools/sync-dg-whitelist.py --check`.

## Three-domain resource governance and precheck (v0.100.0)

- **Three-domain attribution**: processes attributed via the external manifest are `project`; the rest
  are `system` when `ResourceGovernance.IsSystemDomain` matches (system process/service,
  `SystemCritical`/`SystemService`/`Driver`/`SecuritySoftware`/`AntiCheat`/`ContainerVm`); everything
  else is `third_party`. Unknown processes are never guessed. `GET /api/resources` returns three-domain
  summaries (`method: "three-domain-v1"`, `topObjects` top 10, active lease/shadow counts; unavailable
  GPU/CPU stay `null`; 503 `resources_unavailable` when the host has not wired a provider).
- **App family expansion**: `MultiProcessApps` / `AppIdentityCatalog` add QQ Music, NetEase Cloud
  Music, Tencent Meeting, Douyin, Jianying and Bilibili families (display names such as
  `QQ音乐 / QQ Music`); families shared with the download-guard list merge into one row.
- **Read-only precheck with explicit apply**: `mempilot resources precheck [--json] [--apply]
  [--source <file>]` only prints a report by default (does **not** write `policies.json`); the
  Projects page precheck card refresh is read-only too. Only explicit `--apply` or clicking "apply
  suggestions" calls `ResourcePrecheck.Apply`, which adds missing rules only (`Mode=inherit`,
  `Source=precheck`); existing rules are `Action=keep` and are **never overwritten**. System/Unknown
  produce no rule suggestions. Suggested priorities: media families P40, `kind=service` projects and
  DevTool/Game/AI/work families P60, background services/bloatware P30 + `trim`, default P50; a
  manifest `priority` wins over defaults.
- **Pressure actions and source**: `PolicyRule` adds `PressureAction`
  (`inherit`/`none`/`trim`/`suspend`/`close`) and `Source` (`manual`/`precheck`/`priority`/`import`);
  the shared `ResourcePolicyReliefPlanner` is used by `ResidentEngine.Pressure` and
  `LeaseHardPlanner`; system/Unknown/protected/foreground/active lease roots/audio/own projects are
  excluded by default, proxy/VPN names are never suspended/closed, and L4 force-kill is never
  automatic. Full definitions and checklists: [`RESOURCE-METHODOLOGY.en.md`](RESOURCE-METHODOLOGY.en.md).
