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
`wharf.project.json` and `~/.wharf/instances/<project>-*.json` (read-only for wharf). Any other
tool that emits the same format works too.

## Format (schemaVersion 1)

```json
{
  "schemaVersion": 1,
  "generatedAt": "2026-12-20T08:00:00Z",
  "source": "wharf",
  "projects": [{
    "id": "zhishiku", "name": "zhishiku", "kind": "service",
    "root": "D:\\work\\zhishiku",
    "memoryBudgetMb": 256, "vramBudgetMb": null,
    "ports": [7801],
    "units": [{ "id": "server", "pids": [{ "pid": 1234, "startTime": "2026-12-20T08:00:00Z" }] }]
  }]
}
```

- Budgets are MB = 1024×1024 bytes (same unit as wharf's `memBudgetMb` / `rssMb`).
- `root`, `ports`, `units` are optional; only local ports should be listed (`host == "remote"`
  is skipped by the exporter). `units[].pids[]` accepts `{pid, startTime}` (ISO-8601 UTC or epoch
  ms; ±2 s tolerance for PID-reuse checks) or a bare pid.
- Unknown fields are ignored; defaults are null/empty. Limits: 4 MiB, 2000 projects. Parse
  errors are short codes, never crashes: `not_configured`, `not_found`, `too_large`,
  `empty`, `invalid_root`, `invalid_json`, `missing_schema`, `unsupported_schema: N`,
  `missing_projects`, `too_many_projects`, `read_failed: <Type>`.

## Attribution evidence (strong → weak)

| # | `basis` | Rule |
|---|---|---|
| 1 | `unit` | unit instance pid + start time (±2 s); mismatching start time or unreadable process → not attributed |
| 2 | `path` | executable path under `root` (path boundary; longest root wins) |
| 3 | `cmdline` | command line mentions `root` (slashes normalised, case-insensitive, boundary; longest root wins) |
| 4 | `port` | declared local port is listened on by a pid (TCP LISTEN) |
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
