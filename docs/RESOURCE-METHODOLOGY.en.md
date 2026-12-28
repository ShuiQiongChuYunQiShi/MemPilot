# Three-domain resource governance methodology (v0.100.0)

> 中文版：[RESOURCE-METHODOLOGY.md](RESOURCE-METHODOLOGY.md)
>
> Scope: MemPilot for Windows 0.100.0 (since the three-domain foundation). This file fixes the
> **definitions, decision order and onboarding checklists**; exact fields/endpoints live in
> [`LEASE-API.md`](LEASE-API.md), [`PROJECT-SOURCE.md`](PROJECT-SOURCE.md) and
> [`UNIFIED-SCHEMA.md`](UNIFIED-SCHEMA.md). Read-only observation and suggestions never equal
> authorization to dispose.

## 1. Three domains (`system` / `third_party` / `project`)

Every process belongs to exactly one domain, resolved in this fixed order (strong attribution first):

| Order | Domain | Rule | Governance semantics |
|---|---|---|---|
| 1 | `project` | External manifest attribution (`external-projects.json`): unit → path → cmdline → port → tree (see `PROJECT-SOURCE.md`) | Project budgets/priority/service attach/leases and shadow leases; local project policy rules override manifest budgets |
| 2 | `system` | System process/service, or category `SystemCritical` / `SystemService` / `Driver` / `SecuritySoftware` / `AntiCheat` / `ContainerVm` | **Excluded by default**: never enters automatic pressure paths and generates no precheck rule suggestion; system object suggested priority 100 in governance snapshots |
| 3 | `third_party` | Everything else (including app families; unknown processes are not guessed) | App families grouped by `AppIdentityCatalog` / `MultiProcessApps`; precheck may suggest priority/action |

Rules:
- Insufficient evidence is never guessed: same-name/same-publisher processes are not forced into a
  project or app family.
- System-domain classification shares `ResourceGovernance.IsSystemDomain` across snapshots,
  precheck and the pressure planner.
- The three domains are a **single-machine** observation model; existing lease protection (union of
  requester root process trees) is unchanged.
- `GET /api/resources` returns `method: "three-domain-v1"`, three domain summaries (fixed order
  `system` / `third_party` / `project`), `topObjects` (top 10), active lease count and shadow count;
  per-process GPU/CPU unavailable means `null`, **never a fabricated 0**. When the host has not wired a
  provider the endpoint returns `503 {"error":"resources_unavailable"}`; `/api/status` `capabilities`
  advertises `resources` only when wired.

## 2. Lifecycle: observe → suggest → confirm → lease/pressure → evidence

1. **Observe (read-only)**: process enumeration, project attribution, app-family identity, GPU/memory
   watermarks; no writes, no disposal.
2. **Precheck (read-only suggestions)**: `ResourcePrecheck.Build` emits suggestions for every project in
   the manifest and for running third-party app families (Kind/Target/Domain/Running/WorkingSet/
   SuggestedMode/SuggestedPriority/SuggestedPressureAction/ReasonCode/Action). `mempilot resources
   precheck` only prints the report and **does not write `policies.json`**.
3. **Confirm to persist**: only an explicit UI "apply suggestions" click or `--apply` calls
   `ResourcePrecheck.Apply`:
   - creates only missing rules (`Action=add`); existing rules are `Action=keep` and are **never
     overwritten**;
   - new rules use `Mode=inherit` (do not change existing automatic cleanup modes) and
     `Source=precheck`; written atomically;
   - targets are `project` or `app`; system/Unknown never produce suggestions.
4. **Lease / shadow**: project/app priorities feed default lease priority, shadow leases and ordering;
   shadows only observe and never release active leases.
5. **Pressure action**: `ResidentEngine.Pressure` (CommitRelief / FloorTrim) and `LeaseHardPlanner`
   share `ResourcePolicyReliefPlanner` for filtering and ordering; `PolicyRule.PressureAction` /
   `Priority` (since v0.99.0) and `PolicyRule.Source` (manual/precheck/priority/import) record origin.
6. **Evidence**: decision log, audit, lease events/ledger and shadow events follow existing channels;
   precheck reports are not persisted until `--apply` writes policy rules.

## 3. Priority and action matrix

### 3.1 Priority (0–100)

| Tier | Value | Typical use / precheck origin |
|---|---|---|
| low | 20 | Yielding background / non-critical workloads (`mempilot priority set ... low`) |
| media | 40 | Precheck for media/entertainment families: QQ Music, NetEase Cloud Music, Bilibili, Douyin, Jianying, VLC |
| normal | 50 | Default fallback when no rule/priority is set |
| work | 60 | Precheck for DevTool/Game/AI/collaboration families and `kind=service` projects (manifest `priority` wins) |
| high | 80 | Critical jobs/services (`mempilot priority set ... high`) |
| system | 100 | Suggested value for system objects (display only; system domain is excluded by default) |

Resolution order: explicit request `priority` → app rule → project rule → external manifest `priority`
→ 50 fallback. Ordering: `TrimSelection` / `LeaseHardPlanner` sort by effective priority ascending,
then reclaimable bytes/idle descending.

### 3.2 Pressure action (`PolicyRule.PressureAction`)

| Action | Allowed levels | Meaning |
|---|---|---|
| `inherit` (default) | L1 + L2; L3 only when the legacy global switch is explicitly on | Follows default automatic pressure; new rules do not change existing tiers |
| `none` | none | Excluded from automatic pressure entirely (manual paths still follow `ManualOverride` and hard invariants) |
| `trim` | L1 | Working-set trim only; no suspend/close |
| `suspend` | L1 + L2 | Trim and suspend allowed (suspensions are registered and resumable) |
| `close` | L1 + L2 + L3 | Explicitly allows graceful close (`WM_CLOSE`); must be configured explicitly, never inherited from the legacy switch |

**L4 force-kill is never automatic**: no automatic path emits L4; force-kill stays manual with double
confirmation (`KillPlan` / `ProjectKillPlan`), and a policy `close` never promotes to automatic L4.

### 3.3 Default exclusions (no explicit action can override)

- System domain (system process/service/driver/security/anti-cheat/container host);
- `Unknown` processes;
- protected / user-protected / whitelisted / policy-protect rules (`PolicyMode.Protect` / `Whitelist`);
- foreground window process, active lease root processes (and their trees), processes playing audio;
- own projects (`IsOwnProject`, rejected on automatic paths in `DisposalGuard`);
- proxy/VPN names (`LeaseHardPlanner.DefaultDenyNames`): never suspended/closed by default; trim remains
  separately checked by `DisposalGuard`'s network-infrastructure rule.

`DisposalGuard` remains the **single safety gateway**: policy pressure actions act in the preference
layer (`ManualOverride` can bypass preference restrictions); hard invariants (identity/category/
workload/lease caller, etc.) are never relaxed.

## 4. Budget calibration

- **Unit**: all budgets are MB = 1024×1024 bytes; observations use working set (matches wharf
  `memBudgetMb`/`rssMb`).
- **Use observed data**: inspect peaks in `history/projects-*.jsonl` and `mempilot projects --json`.
  If peaks consistently exceed a budget, adjust the budget or concurrency instead of masking it with
  automatic disposal.
- **Override order**: local project policy `BudgetMb` → external manifest `memoryBudgetMb`; local
  rules override the manifest. Service/job projects are distinguished by precheck P60/P50; protect
  critical paths first.
- **Headroom**: cover typical peaks plus shared-memory/GUI/transient headroom (typically 20%–30%) so
  projects do not sit permanently `over` / in shadow `over-budget`.
- **GPU**: admission uses same-project shared project-max commitment, cross-project `exclusive` mutex,
  and `used + committed + req ≤ total − 512 MiB reserve`; unavailable probes fail closed. Unreadable
  VRAM is `null`, not 0.
- **Shadow advice**: `ok` / `watch` / `over-budget` / `unbudgeted`; advisory only, never releases
  active leases.

## 5. Onboarding checklists

### 5.1 New project (wharf or standalone)

1. Declare budget, `kind` (service/job), optional `priority` and `serviceAttach` in the project
   manifest/wharf manifest; `tools/wharf-projects-export.py` exports `external-projects.json`.
2. Run `mempilot resources precheck --json` and review suggestions (no writes).
3. Confirm with `mempilot resources precheck --apply` or the Projects page "apply suggestions";
   existing rules are never overwritten.
4. Adjust manually with `mempilot policy set project <id> ...` or the Policies page; set priority
   with `mempilot priority set project <id> <low|normal|high|0-100>`.
5. For long-running services: `serviceAttach: true` (auto-attach an observe-only lease to the
   exported port's listening PID) or `mempilot lease attach --project <id> --pid <pid>`; for jobs use
   `mempilot lease run --project <id> -- <cmd>`.
6. Verify attribution/budget with `mempilot projects --source <file>` and `GET /api/resources` (if the
   lease API is enabled).

### 5.2 Third-party application governance

1. Ensure the app family is recognized by `AppIdentityCatalog` / `MultiProcessApps` (includes QQ
   Music, NetEase Cloud Music, Tencent Meeting, Douyin, Jianying, Bilibili, etc.; new families need
   manifest/display-name updates and tests).
2. Precheck suggests P40 for media families, P30+`trim` for background services/bloatware, and P50
   (`inherit`) for other app families.
3. Confirm via `mempilot policy set app <family-or-display-name> [--priority N]
   [--pressure-action inherit|none|trim|suspend|close]` or the Policies page form.
4. Do not set `close` for ordinary apps by default; use it only for apps that close gracefully without
   unsaved-data risk. No app is ever force-killed automatically (L4).
5. Verify `Source` (`manual`/`precheck`/`priority`/`import`) and actions with `policy list --json` or
   the Policies page.

### 5.3 Compute node onboarding (Linux nodes, from Plan C)

1. Nodes keep their own data directory and budgets; GPU data comes from local probes
   (NVIDIA/AMD), and unavailable data is reported honestly, never fabricated.
2. Node-local GPU leases (same shared/exclusive rules as Windows leases) and job limits; onboarding
   never triggers loading of unauthorized models/engines.
3. With multiple machines each node keeps its own `ResourceGovernance`/snapshot and node identity;
   a cross-machine control plane only aggregates/advises and must not sum single-machine budget
   commitments.
4. Prefer isolated prefixes/temporary directories/read-only probes for validation; real node changes
   and uninstall rollback must be recorded.

## 6. Boundaries and non-goals

- No kernel drivers, no hard VRAM quota, no automatic L4 force-kill;
- System domain, Unknown, protected, foreground, active lease roots, audio and own projects are
  excluded by default;
- Precheck/observation/shadow are read-only and never modify processes or write files (except explicit
  confirmation/`--apply`);
- Never write 0 for unavailable metrics; never present suggestions as guarantees; a local snapshot is
  not cross-machine real-time sync;
- This does not replace the wharf approval chain: releases/deployments still go through wharf and
  owner approval.

## 7. Quick reference

```bash
# Read-only precheck (JSON; no writes by default)
mempilot resources precheck --json

# Persist after review (adds missing rules only; never overwrites existing rules)
mempilot resources precheck --apply

# Policy and priority
mempilot policy set app qqmusic --priority 40 --pressure-action trim --note "media family"
mempilot policy set project zhishiku --budget-mb 512 --pressure-action inherit
mempilot policy list --json
mempilot priority set project zhishiku high

# Governance snapshot (host must wire a provider; otherwise 503)
curl -H "Authorization: Bearer <token>" http://127.0.0.1:52717/api/resources
```

## 8. Acceptance mapping

- Pure functions and matrix: `tests/MemPilot.Tests/ResourceGovernanceTests.cs` (three domains,
  AppIdentity extension, policy pressure, DisposalGuard matrix, planner default exclusions/proxy/
  priority, precheck Build/Apply no-overwrite/idempotent, CLI);
- API: `tests/MemPilot.Tests/ResourceApiTests.cs` (`/api/resources` 200/503 and capabilities);
- UI: `tests/MemPilot.Tests/ResourceV0100UiTests.cs` (precheck card read-only refresh/confirmed apply,
  policy form persistence and preservation).
