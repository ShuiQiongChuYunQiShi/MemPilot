# Changelog

All notable changes to MemPilot are documented here.
Format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/);
versioning is `0.y.z` while the project is pre-1.0.

## [Unreleased]

### 0.107.0 — 输入法内存优先级守护 + 手动路径安全网关补齐（候选，2027-01-02）

Input-method memory-priority guard + manual-path safety gate coverage.
Root cause of the 2027-01-02 "WeType typing is slow" report: `wetype_server` had memory priority
LOW(2) (private 665 MB, working set 36–120 MB), inherited at boot from `wetype_update` ←
`asus_framework` (Armoury Crate) — not from MemPilot. See `docs/RETRO-2027-01-02-ime-priority.md`.

- **InputMethodPriorityGuard (v0.107.0)**: new Core service, called on every refresh — input-method
  components (incl. `wetype_update`, the engine's parent whose LOW priority is inherited by a
  relaunched engine) below NORMAL(5) are restored to NORMAL(5); audit `priority.ime_restored`
  (failures throttled to 10 min). `ProcessService.GetMemoryPriority` /
  `NativeMethods.GetProcessInformation` added (read-only).
- **Manual-path safety gate (v0.107.0)**: `DisposalGuard` gains `LowerMemoryPriority` / `EcoOn` /
  `ThreadSuspend` kinds — hard-rejected for input-method components even with `ManualOverride`.
  The context-menu 「降低内存优先级」/「开启 EcoQoS」 handlers and ThreadWindow thread suspend now go
  through `DisposalGuard.Check` (previously direct `ProcessService` calls: no guard, no audit).
- **Tests**: `InputMethodPriorityGuardTests` (restore / no over-reach / unreadable / set-failure /
  updater / mixed) + `InputMethodProtectionTests` manual-path hard-reject cases. Full suite:
  2562 passed, 0 failed, 3 skipped.
- **Docs**: `docs/RETRO-2027-01-02-ime-priority.md` (root cause, evidence chain, full scan list);
  I18N key count synced to 1657.
- **mutation-check robustness**: control-group results that are not valid+green (transient testhost
  failure / no result / non-zero exit) are no longer cached and are retried once; staging the
  mutated assembly now verifies SHA256 (a locked/failed copy previously left the old DLL in place →
  false SURVIVED). First full-gate run on 2027-01-02 failed 4 `ResidentEngineFixesTests` mutations
  that each pass when run alone — one bad control result had been cached for that filter.

### 0.106.0 — 共享契约 + 跨机自用深化（候选，2026-12-30）

Shared Contracts library + self-use P3 cleanup (D28–D36 from `docs/REVIEW-2026-12-29.md`);
candidate, not released yet.

- **Shared library (v0.106.0)**: new `src/MemPilot.Contracts` (`net10.0`): GPU DTOs
  (`GpuDevice`/`GpuProcess`/`GpuSnapshot`/`GpuLeaseRecord`) and `GpuAdmission`, constant-time
  `BearerAuth` used by both Node Web and Core Lease API, and `FileRotation`/`JsonlRotation`.
  Core/Node reference it; Core `NodeGpu*` response types inherit the shared DTOs; Node removes its
  duplicated definitions. Lock files updated and `--locked-mode` restores include Contracts.
- **D28 ExternalProjectLedger**: TCP listening snapshot queries IPv4 + IPv6 (`AF_INET6`) so
  IPv6-only services get port attribution; unit attribution without `StartTimeUtc` is now
  fail-closed (not attributed) instead of matching by PID alone; parser layout tested with synthetic
  IPv4/IPv6 buffers and a real IPv6 loopback listener.
- **D29 AutoOptimize guard**: scheduled standby purge is skipped while a game/fullscreen or AI
  session is active, logging `auto_optimize.skipped_guard` with the reason (same guard semantics as
  CommitRelief/FloorTrim).
- **D30 PolicyStore corruption**: saves keep the previous good file as `.bak`; a corrupt
  `policies.json` recovers from `.bak` and repairs the main file; when both are corrupt,
  `LoadDegraded` is set, a `policy.degraded_auto_paused` decision is logged (hourly at most) and
  `ResidentEngine` pauses automatic disposal (autoclean/commit relief/auto-optimize/floor trim/junk
  sweep) while observation, advice, manual actions and suspend recovery continue.
- **D31 Planner own-project exclusion**: `ResourcePolicyReliefPlanner.Resolve` now marks
  `IsOwnProject` processes `DefaultExcluded` (`own-project`), matching its documented contract even
  with an explicit close rule.
- **D32 Node PolicyEngine single group**: keeps "highest priority group is never auto-frozen";
  adds `PolicyConfigFile.AutoFreezeWarnings` and a non-critical doctor check `policy-autofreeze`
  that warns when `autoFreeze` is enabled with no eligible freezable group (e.g. single-group
  config); documented in `docs/LINUX-NODE.md`.
- **D33 GpuProbe**: AMD devices record their sysfs card number (`cardNumber`) for diagnostics;
  rocm-smi text fallback rejects numeric/memory-only rows and headers so they are no longer parsed
  as PIDs; out-of-range GPU indices stay null; NVIDIA-preferred behavior documented as a boundary.
- **D34 ServiceLeaseCoordinator fail-closed**: listening PIDs must be in the project's observed
  PIDs (no fallback to arbitrary listeners); unverifiable start time (MinValue) skips attach and
  releases tracked leases; dedupe requires both start times present and within 2 s.
- **D35 LeaseRun**: Ctrl+C handler is unsubscribed on exit; the JobObject bind-after-`Process.Start`
  window is documented explicitly (hard-limit bind failure still terminates the child).
- **D36 Community samples**: new `sample-04-single-gpu-usage-unavailable` (registered in
  `PreflightSampleTests`), `sample-05-anonymized-failure` with a sensitive-marker scan guard, and a
  bilingual preflight-semantics docs guard (Task B). COMMUNITY-TASKS marks tasks A/B/C completed.

### 0.105.0 — 质量门禁与发布一致性（候选，2026-12-30）

Quality gates and release consistency pass (D07–D10, D21, D27 and S1–S7/S10/S12/S14 from
`docs/REVIEW-2026-12-29.md`); candidate, not released yet.

- **CI / release gates (D07)**: CI Test step runs `-c Release -warnaserror` and sets
  `MEMTEST_BASH`; new `Python tool tests` step (`python -m unittest discover -s tools/tests`); new
  `linux-node` job on ubuntu-latest (locked restore, Release build of `MemPilot.Node`,
  `bash -n` on Linux node scripts, Python tests); release workflow Test gate matches CI
  (`-c Release -warnaserror` + Python tests); coverage gate now requires Core (60%), Node (60%) and
  App (35%) line rates (missing entry fails closed); `wharf.project.json` test/default chains add
  Python tool tests and the release-consistency gate.
- **Approval fail-closed (D08)**: `publish-release.ps1` now rejects approvals missing `commit` or
  `service` (previously fail-open); README/README-zh and `release.yml` explicitly document that a
  direct `gh workflow run release.yml` is not the approval path and that the dashboard is a
  workflow gate against accidents, not an adversarial defense.
- **Doc contradictions fixed (D09)**: CHANGELOG 0.101.0 released status, PLAN-E completion status
  and tracked `wharf.project.json`, ROADMAP approval wording and manifest baseline (0.101.0),
  RELEASE-READINESS compute-160 validation status (zh/en) and privacy-pending removal,
  PLAN-v0.101.0 test count (2486), ARCHITECTURE 13→16 event types attribution, COMMUNITY-TASKS
  Task B wording.
- **Single release source + consistency gate (D21/S6/S12/S14)**: new `docs/release-facts.json`
  (released versions with tag/date/commit/tests/verified/unverified; candidates listed) and
  `tools/check-release-consistency.ps1` validating tags, CHANGELOG, RELEASE-READINESS, PLAN,
  ROADMAP fact baselines, stale status phrases and verified/unverified evidence; tests include
  current-repo green and negative fixtures.
- **Release rhythm (D10/S10)**: new `tools/check-release-rhythm.ps1` refuses a third tag on the
  same local day; `publish-release.ps1` runs consistency, rhythm and full mutation checks before
  tagging; tests create a temporary git repo with two same-day tags.
- **Test hygiene (D27)**: environment-dependent tests now use `[EnvironmentFact]` (static Skip with
  reason at discovery) instead of silent `return`; `GUARD-GUIDE.md` category table regenerated for
  all 49 registry categories and guarded by `MutationRegistryTests.GuardGuide_ListsEveryCategoryInRegistry`.
- **S1/S4/S5/S7**: `lease-run-redirect` mutation registered (real child-process redirected output
  test); `OnlineLookupService` cache is per-instance/per-data-dir (removed process-static cache and
  non-parallel test collection; new isolation test); `NodeInstallScriptTests` honors `MEMTEST_BASH`
  and skips explicitly when bash is missing; `mutation-check.ps1` builds incrementally and caches
  control results per filter, and `publish-release.ps1` runs the full mutation gate before tagging.
  S2/S3 (wharf-side cross-repo manifest preflight and rollout real-lease completion criterion)
  remain cross-repo follow-ups.

### 0.104.0 — 自用体验与安全一致性（候选，2026-12-30）

Self-use UX and safety consistency pass (D02, D04, D22–D26 from `docs/REVIEW-2026-12-29.md`); candidate, not released yet.

- **Node Web Host validation (D02)**: every `/api` request (including GET) now validates the `Host`
  header; loopback listeners reject non-loopback Hosts with `403 forbidden_host` (DNS rebinding could
  read `/api/node/sessions` including Argv/Cwd); missing Host returns `400 host_required`.
- **L4 / remote-write confirmation matrix (D04)**: batch-by-suggested-level and junk-sweep plans that
  contain L4 require a second confirmation listing the force-kill targets; make-room plans escalate to
  L4 (direct L4 or L3 `KillIfCloseFails`) require the same; policy rule deletion, node group
  freeze/unfreeze and remote job cancel now confirm before writing.
- **memorytool wharf manifest (D22)**: `.gitignore` no longer ignores `wharf.project.json`
  (`!wharf.project.json`); the manifest with `resources.lease.mode=default` is tracked so clones keep
  self-use configuration.
- **Settings semantics (D23)**: settings page notes which items apply immediately; deferred fields
  show an unsaved-changes indicator and leaving the page prompts save / discard / cancel.
- **Entry points & hidden pages (D24)**: Leases page adds "Copy CLI example" and "API settings"
  (jumps to the lease API card; still no release/renew/dispose entries); Feedback page is no longer in
  the default hidden set (marks say "undo on the Feedback page"); Node page adds "Node settings" and a
  read-only GPU leases card (`/api/node/gpu/leases`, `gpu-leases` capability); the policy form hint
  moved to the top of the form.
- **i18n core (D25)**: `HabitProfile.Describe()` and the time-of-day alert use localized resource
  keys; compact bar, update balloon/download errors, feedback count and process path-missing message
  use resource keys; added `Process_PathMissing`; partial translations (ja/ko/de/ru) documented as such;
  English UI code-behind/XAML have no hardcoded Chinese leak (guarded).
- **Layout / contrast / accessibility (D26)**: window min width 1120; project columns and node trend
  chart are responsive; mode chips wrap instead of clipping; lease tables tightened with tooltips;
  text/amber tokens reach ≥4.5:1 contrast on light surfaces; icon buttons have accessible names and
  correct tooltips; page titles unified; test fixture midnight flake fixed (`ProjectHistoryTests`).

### 0.103.0 — 运行时正确性（候选，2026-12-29）

Runtime correctness pass (D05, D11–D20 from `docs/REVIEW-2026-12-29.md`); candidate, not released yet.

- **PolicyStore (D11/D12)**: project targets keep their project id (no `/` → `\` path normalization);
  `Upsert`/`Remove` roll back the in-memory snapshot and return failure when `policies.json` write fails.
- **ResidentEngine (D13–D16)**: per-stage consecutive failure streaks (other stages succeeding no
  longer reset the alert); `CommitRelief` `RequestL3` records `_lastReliefAction` so it does not repeat
  every tick; `AutoJunkSweep` passes `AiActive` and routes L3 to a bounded async helper; `AutoCleanup`
  L3 uses the same helper (semaphore 2, exception recorded to Diag).
- **LeaseManager / LeaseApiService (D17/D18)**: event callbacks moved out of the lock and isolated;
  GPU device provider read outside the lock; `Acquire`/`CompleteReservation`/`TryAttachService`/`Renew`
  return clones; client disconnect/service stop abandons queued/reserving/active client leases;
  direct relief path checks client-gone; SSE connections no longer occupy ordinary connection slots;
  Bearer token compared in constant time.
- **Node (D19/D20)**: `SessionStore.TryAppendJob` serializes check+append with a cross-process
  `jobs.lock`; `PolicyActions`/`PolicyRunner` roll back cgroup freeze when the ledger write fails.
- **GPU leases (D05)**: orphan active leases are reclaimed after a 60 s grace period when the owner
  PID is gone (`owner_exited`), `List` hides them; `gpu-leases.jsonl` compacts above 256 KB;
  run/job renewal failures print a one-time warning.
- **Tests/docs**: `ResidentEngineFixesTests`, `LeaseRuntimeFixesTests`, `NodeGpuV0103Tests`; updated
  `PolicyStoreTests`, `LeaseTests`, `NodePolicyTests`, `Retrospective4Tests`; version 0.103.0 candidate.

### 0.102.0 — 自用验证与 lease report（候选，2026-12-29）

Dogfood-first: real self-use lease data, compute-host upgrade, and a read-only weekly report.

- **`mempilot lease report [--days N] [--json] [--data-dir <dir>]` (v0.102.0)**: new read-only CLI that reads
  `lease-ledger.jsonl` and `lease-events.jsonl` and summarizes terminal outcomes/verdicts/policy, shortfall,
  wait/renew, suspend/restore, shadow leases (registered/cleared/open) and per-project/requester counts over
  the last N days (default 7); `--json` emits machine-readable output; writes nothing (does not create the
  data directory). Routed before the single-instance mutex in `App.xaml.cs`; tests `LeaseReportCommandTests`.
- **Self-use dogfooding (v0.102.0, in progress)**: the candidate is not released yet; real default-lease
  usage on self-use tasks and compute-160 upgrade to 0.101.x are recorded in `docs/PLAN-v0.102.0.md`.
  Roadmap for v0.102.0–v0.107.0: `docs/ROADMAP-v0.102-plus.md` (self-use first, then open source).

## [0.101.0] - 2026-12-28

Linux compute node: AMD GPU observation, node-local GPU leases and compute-host integration — Windows
behavior unchanged except version identity and `lease run` redirected-output pass-through.

- **AMD GPU observation (v0.101.0)**: `GpuProbe` falls back to AMD sysfs when NVIDIA `nvidia-smi` is
  unavailable/empty (`/sys/class/drm/cardN/device`: vendor `0x1002`, `mem_info_vram_total|used`,
  `unique_id`, name from `product_name`/`uevent PCI_SLOT_NAME`, optional `hwmon` temp/power and
  `gpu_busy_percent`; `tool="amd-sysfs"`, `vendor="amd"`). Compute processes are optional via
  `rocm-smi --showpids` (supports JSON/table best-effort); when unavailable/empty `processes=[]`
  and `GpuSnapshot.processNote` states why (e.g. `rocm-smi --showpids: no KFD processes`).
- **Node-local GPU leases**: new `GpuLeaseStore` (`<data>/gpu-leases.jsonl`, cross-process
  `gpu-leases.lock`, 0600) with Windows-aligned admission: shared commits by same-project max per GPU
  and sums across projects; `exclusive` is a cross-project mutex (same project coexists); capacity
  `used + committed + req <= total - 512 MiB reserve`; unavailable probe/unreadable usage/multi-GPU
  without index → fail-closed. `run` and `jobs submit` add `--gpu-mode shared|exclusive` and
  `--gpu-index N` alongside `--gpu-memory-mb`/`--project`; leases carry 3600 s TTL, renewed near half
  TTL, and are released on run exit (including failures), job terminal/cancel/timeout/lost, or
  marked `expired` by `ExpireStale`; lease fields (`gpuMode`/`gpuIndex`/`gpuLeaseId`) are recorded on
  session/job records. New read-only `mempilot gpu leases` and `GET /api/node/gpu/leases`
  (`gpu-leases` capability in `/api/node/meta`).
- **Compute-host wrappers (explicit opt-in; default off, manual usage unchanged)**:
  videoai `vops/src/vops/produce/tela_remote.py` wraps remote `tela render` with `mempilot run` when
  `VOPS_TELA_GPU_LEASE=1` or `engine.tela.gpuLease` is enabled (memory via `gpuLeaseMb` /
  `gpuLease.memoryMb` / `VOPS_TELA_GPU_LEASE_MB`, optional mode/index/project/mempilotBin; fails
  before ssh when memory is missing); model-hub `data/start_engine.sh` wraps `start` via
  `setsid --fork mempilot run ... -- <engine>` when `MEMPILOT_GPU_LEASE=1` +
  `MEMPILOT_GPU_MEMORY_MB` are set, keeping manual invocation unchanged.
- **Lease run output pass-through**: when stdout/stderr are redirected (e.g. wharf captures output
  through pipes), `lease run` now redirects the child's stdout/stderr and asynchronously forwards
  them to the parent streams, so test summaries remain visible/parseable to callers such as
  `wharf test`; direct terminal invocation still inherits the console. Covered by
  `RunChild_RedirectedOutput_ForwardsChildStdoutAndStderr`.
- **Validation**: unit tests for AMD parsing/admission/lease store/CLI/worker/reconciler/web; pytest
  for videoai wrapper; shell-fixture test for model-hub wrapper; WSL2 (no GPU → explicit
  unavailable, dummy `run`, GPU fail-closed, Linger unchanged) and compute-160 (AMD RX 7900 XTX
  `amd-sysfs`, dummy `run`, exclusive cross-project conflict, lease release, isolated prefix
  install → real upgrade to 0.101.0 → uninstall + restore original 0.82.0). Real Linux NVIDIA
  remains unverified. New `docs/PLAN-v0.101.0.md`; updated `LINUX-NODE{,.en}`, `ARCHITECTURE`,
  `DATA-DICTIONARY{,.en}`, `ROADMAP`, `RELEASE-READINESS{,.en}`, READMEs, `HANDOFF`;
  17 new mutations; version 0.101.0. Released 2026-12-28 via the wharf approval chain
  (`AR-20261228-0002-43aa`, job `J-20261228-000211-950c` succeeded); receipt in §37.

## [0.100.0] - 2026-12-28 (not released — local candidate; release deferred until all plans finish)

Three-domain resource governance, third-party supervision and methodology — Windows only
(Linux node lines unchanged).

- **Three-domain governance snapshot (v0.100.0)**: new pure `ResourceGovernance` aggregator
  (`system`/`third_party`/`project`; project attribution via `ExternalProjectLedger`, app families via
  `AppIdentityCatalog`, system domain excluded from automatic pressure; unavailable GPU/CPU kept
  `null`, never 0). `GET /api/resources` returns `method: "three-domain-v1"` with domain summaries,
  `topObjects` (top 10), active leases and shadows; returns `503 {"error":"resources_unavailable"}`
  when the host has not wired a provider; `/api/status` advertises `resources` only when wired.
- **App identity expansion**: `MultiProcessApps` / `AppIdentityCatalog` now cover QQ Music, NetEase
  Cloud Music, Tencent Meeting, Douyin, Jianying and Bilibili families (with display names).
- **Policy pressure actions and sources**: `PolicyRule` gains `PressureAction` (`inherit` default,
  `none`, `trim` = L1, `suspend` = L1+L2, `close` = L1+L2+L3 explicit) and `Source`
  (`manual`/`precheck`/`priority`/`import`); `DisposalGuard` enforces the matrix on automatic paths
  (L4 force-kill is never automatic; manual double confirmation kept). New
  `ResourcePolicyReliefPlanner` is shared by `ResidentEngine.Pressure` (CommitRelief/FloorTrim) and
  `LeaseHardPlanner`/`LeasePlanner`: default exclusions (system/Unknown/protected/foreground/lease
  roots/audio/own projects), proxy/VPN names never suspended/closed, app rule priority over project,
  explicit `close` only (legacy global switch still governs `inherit`).
- **Read-only precheck with explicit apply**: `ResourcePrecheck.Build/Apply` +
  `mempilot resources precheck [--json] [--apply] [--source <file>]` + Projects page precheck card.
  Suggestions: P40 media families, P60 service projects/work families, P30 background/bloatware with
  `trim`, P50 default; new rules use `Mode=inherit` and `Source=precheck`; `--apply` (or the UI apply
  button) only adds missing rules and never overwrites existing ones; refresh is strictly read-only.
  New `mempilot policy set|list [--json]` (mode/priority/budget/pressure-action/source/note; updates
  preserve unspecified fields).
- **UI**: Policies page adds pressure-action combo + PressureAction/Source columns; Projects page
  adds the resource precheck card (refresh/apply, summary, rows); 23 new localization keys
  (en/zh 1608).
- **Docs/tests/version**: new `docs/RESOURCE-METHODOLOGY{,.en}.md` and `docs/PLAN-v0.100.0.md`;
  updated `LEASE-API`, `UNIFIED-SCHEMA`, `DATA-DICTIONARY{,.en}`, `ARCHITECTURE`, `PROJECT-SOURCE{,.en}`,
  `I18N`, `ROADMAP`, `RELEASE-READINESS{,.en}`, READMEs, `HANDOFF`; new tests
  `ResourceGovernanceTests`, `ResourceApiTests`, `ResourceV0100UiTests`; 20 new mutations; version
  0.100.0. Release preparation only — as instructed by the owner, release approval is deferred until
  all workflow plans finish.

## [0.99.0] - 2026-12-28 (not released — local candidate; release deferred until all plans finish)

Lease core reform (three-domain foundation): `ResourceDomain` (system/third_party/project),
multi-dimensional CPU/GPU admission, JobObject hard limits, service leases, shadow leases and
project/app priority — Windows only (Linux node lines unchanged).

- **Three-domain model + admission (v0.99.0)**: `LeaseRequest`/`LeaseInfo`/events/ledger/CSV/schema
  carry `domain` (default `project`), `cpuPercent` (1-100), `gpuVramMb`, `gpuMode` (`shared` default /
  `exclusive`), `gpuIndex`, `maxMemoryMb`, `autoRenew`, `service`. Pure `LeaseResourceAdmission`
  validates and evaluates: CPU commitment sum <= 100%; GPU same-project sharing commits by project
  **max** (not sum), `exclusive` is a cross-project mutex, shared capacity enforces
  `used + committed + req <= total - 512 MiB reserve`, and probe/usage/ambiguous multi-GPU failures
  are fail-closed. `LeaseManager` checks budget + CPU + GPU atomically inside its lock (reserve,
  enqueue and promotion re-check). `/api/plan` adds `memoryFeasible` + `admission`; `/api/lease`
  returns `409` with stable codes (`cpu_exceeded`, `gpu_*`).
- **Hard limits and `lease run`**: `JobObject` applies `JOB_OBJECT_LIMIT_JOB_MEMORY` and CPU rate
  `ENABLE|HARD_CAP`; new flags `--cpu-percent`, `--gpu-vram-mb`, `--gpu-mode`, `--gpu-index`,
  `--max-memory-mb`, `--auto-renew` (renews at half TTL while the child lives). If a requested hard
  limit cannot be applied/bound, the child is terminated and `lease run` exits `7` with
  `E_LEASE_HARD_LIMIT` (result line `childExit:null` + `hardLimit`).
- **Service leases and CLI**: `POST /api/lease` with `service:true` (requires root pid) creates an
  observe-only active lease, excluded from task budgets, auto-renewed while the root process is
  alive and released on root exit/expiry. New `mempilot lease check` (exit 0 feasible / 4 rejected /
  3 unavailable / 2 usage) and `mempilot lease attach --project <id> (--pid N | --port P) [--gb GB]`.
- **Shadow leases**: `ShadowLeaseManager` registers running external projects and policy-app matches
  as `shadow-<kind>-<target>` with budget/observed/gpu/ratio/overBudget/priority/advice;
  `lease-events.jsonl` gains `shadow.registered` / `shadow.exceeded` / `shadow.cleared` (13 -> 16
  event types); `GET /api/shadows` (503 when not wired) returns shadows + `yieldSuggestions`.
  External manifests accept optional `priority` and `serviceAttach`; `serviceAttach:true` projects
  auto-attach a Service lease to the exported port's listening pid (deduped, released when inactive).
- **Priorities**: `PolicyRule.Priority` (0-100, null unset; neutral `inherit` mode for priority-only
  rules; app target kind), `mempilot priority set <project|app> <target> <low|normal|high|0-100>` /
  `priority list [--json]`; leases/shadows inherit project/app rule priority (explicit request
  priority wins); `TrimSelection`/`LeaseHardPlanner` order candidates by effective priority
  ascending then reclaimable bytes/idle descending; policies/projects/leases pages show priority,
  domain/resources and quick P20/P50/P80 buttons.
- **Tests / docs / version**: new `LeaseAdmissionTests`, `ShadowLeaseTests`,
  `ServiceLeaseCoordinatorTests`, `LeaseV099ApiTests`, `LeaseV099CliTests`; 15 new mutations;
  new `docs/PLAN-v0.99.0.md`; updated `LEASE-API`, `EVENTS`, `UNIFIED-SCHEMA`, `DATA-DICTIONARY`,
  `ARCHITECTURE`, `PROJECT-SOURCE`, `I18N` (en/zh 1585), `ROADMAP`, `RELEASE-READINESS`, READMEs,
  `HANDOFF`; version 0.99.0. Release preparation only — publishing goes through the wharf approval
  chain.

## [0.98.0] - 2026-12-27

Linux IV: GPU and deep isolation — read-only NVIDIA GPU observation, submit-time GPU device
visibility + VRAM admission, deeper cgroup limits/stats, control-plane-ready contracts, and a
read-only GPU card on the Windows compute-node page. Compatible with older nodes (no new
endpoints → explicit legacy text).

- **GPU observation (node side)**: new `Gpu/GpuProbe.cs` runs `nvidia-smi` CSV queries
  (`--query-gpu=index,name,uuid,memory.total,memory.used,memory.free,utilization.gpu,
  utilization.memory,temperature.gpu,power.draw,power.limit` and `--query-compute-apps=pid,
  gpu_uuid,used_memory`), converts MiB to bytes, maps `[N/A]`/`[Not Supported]` to `null`, and
  attributes compute PIDs to managed units via `cgroup.procs`. Missing/failed probe or zero devices
  yields `available=false` + `error` (never fake zeros). New `GET /api/node/gpu` (200 even when
  unavailable), `mempilot gpu [--json] [--pretty]` (exit 0 only when available), and a non-critical
  doctor `gpu` check. `/api/node/meta` adds the `"gpu"` read capability and `controllers[]` (sorted
  root `cgroup.controllers`) while keeping `protocolVersion` 2 (additive fields).
- **GPU limits (honest boundary)**: `--gpu-devices 0,1` sets `CUDA_VISIBLE_DEVICES=0,1` (soft
  isolation, explicitly not a security boundary; also applied to the child env in `run` and
  `jobs exec`); `--gpu-memory-mb N` performs submit-time admission against current free VRAM on the
  selected devices (or all) using the probe and fails closed when the probe is unavailable, a
  device is missing, free memory is unknown or insufficient. No runtime hard VRAM quota (requires
  root/MIG, not available). `run` and `jobs submit` reject before starting systemd-run / recording a
  job; `policy.json` groups may set `gpuDevices` (array) and `gpuMemoryMb` defaults.
- **Deeper cgroup controllers/isolation**: new flags `--cpus <list>` (normalized to systemd
  `AllowedCPUs` / `cpuset.cpus`), `--memory-min-mb N` (`MemoryMin` / `memory.min`), `--io-weight N`
  (`IOWeight` / `io.weight`, 1..10000), with `policy.json` group defaults `cpus`, `memoryMinMb`,
  `ioWeight` (CLI > group > default). `ScopeStats` additionally reads `memory.min`, `cpuset.cpus`,
  `io.weight` (`default N`), `cpu.stat` (`throttled_usec`, `nr_throttled`) and `memory.events max`;
  `SessionAggregator`/`SessionRecord`/`JobRecord` gain `memoryMinBytes`, `cpus`, `ioWeight`,
  `gpuDevices`, `gpuMemoryMb`, `cpuThrottledUsec`, `oomKills`, `memoryMaxEvents` (optional fields,
  schemaVersion stays 1). `mempilot config` text/JSON lists group defaults.
- **Windows node page GPU card (read-only)**: new DTOs (`NodeGpuResponse`/`NodeGpuDeviceInfo`/
  `NodeGpuProcessInfo`, `NodeMetaResponse.Controllers`); the detail fetch calls `/api/node/gpu` only
  when the node's meta advertises the `gpu` capability (older nodes show legacy text without an
  extra request); renders a summary, one line per GPU device (memory/util/temp/power), process
  attribution, explicit unavailable/request-failure text, and clears on selected-node failure. No
  GPU mutation/action controls; no new visible page (15 unchanged). 11 new zh/en keys (en/zh 1576;
  ja/ko/de/ru 44 / 2.8%).
- **Tests / guards**: 2366 tests green (+29; new `NodeGpuAndIsolationTests` + `NodeGpuPageTests` +
  `UiStructureTests.NodePage_HasGpuCardBindings`); 13 new mutations all killed
  (`node-gpu-csv-mib`, `node-gpu-availability`, `node-gpu-admission-guard`,
  `node-gpu-admission-failclosed`, `node-gpu-env-arg`, `node-cpus-arg`, `node-memorymin-arg`,
  `node-ioweight-arg`, `node-api-gpu-endpoint`, `node-meta-gpu-capability`,
  `node-scope-deeper-stats`, `node-worker-gpu-env`, `node-page-gpu-binding`).
- **Docs / version / screenshots**: new `docs/PLAN-v0.98.0.md`; updated `LINUX-NODE{,.en}.md`,
  `ARCHITECTURE.md`, `DATA-DICTIONARY{,.en}.md`, `I18N.md`, `ROADMAP-v0.33-plus{,.en}.md`,
  `RELEASE-READINESS{,.en}.md`, `README.md`/`docs/README-zh.md`, `HANDOFF.md`; version 0.98.0;
  new `docs/screenshots/{zh,en}/node-gpu.png`.
- **Unverified**: real Linux + NVIDIA driver behavior (nvidia-smi probing/process attribution,
  `AllowedCPUs`/`MemoryMin`/`IOWeight` properties requiring delegated cpuset/io controllers, GPU
  admission against real VRAM) and earlier v0.96/v0.97 real-host behavior remain unverified
  (compute-160 not connected; deferred to the real-Linux window).

## [0.97.0] - 2026-12-27

Linux III: multi-node and remote management — multi-node registry and dashboard, unified node API
(`/api/node/meta`, job logs, gated remote job cancel), node identity binding, per-node write
switches, and token rotation. Windows behavior is unchanged apart from the compute-node page and
Settings.

- **Unified node API (node side)**: new `GET /api/node/meta` (schemaVersion 1, protocolVersion 2)
  returns a stable `nodeId` (`<data>/node-id.txt`, `n-` + 16 hex, 0600), `name`
  (`node.json.node.name` -> hostname -> `node`), version, readOnly, read-only `capabilities` and
  `writeCapabilities` (`freeze`/`unfreeze` when not read-only; `job-cancel` only when
  `node.json.web.allowRemoteCancel` is true). New read-only `GET /api/node/jobs/logs?id=<jobId>&
  tail=N` (validated id whitelist, tail 1..2000, same shape as CLI logs). New
  `POST /api/node/jobs/cancel` stops only the job's recorded unit with `systemctl --user stop` and
  marks it canceled (exit 143); default off (403 `remote_cancel_disabled`), read-only 403, terminal
  jobs 409 `already_terminal`, stop failure 409 `cancel_failed`.
- **Security options**: `node.json` gains `node.name` and `web.allowRemoteCancel` (default false);
  new `mempilot token [--rotate] [--json]` reports only path/exists/length and can rotate the token
  file (0600) without ever printing the token; `mempilot config` shows both new fields.
- **Multi-node registry (Windows)**: `AppConfig.NodeApiNodes` (`id/name/endpoint/token/enabled/
  allowWrites/expectedNodeId`), per-node DPAPI-encrypted tokens, legacy `nodeApiEndpoint/
  nodeApiToken` auto-migrated to a `default` node (idempotent, readOnly-safe). Per-node
  `allowWrites` gates all client POSTs. The first refresh binds `/api/node/meta`'s `nodeId`; a
  later mismatch blocks writes and warns until the node is re-saved in Settings.
- **Multi-node dashboard**: the compute-node page gains a node overview table (name/state/version/
  host memory/slice/scopes/health/writes/endpoint) with per-row View buttons; all enabled nodes are
  refreshed in parallel (meta+status+health) while only the selected node fetches sessions/history/
  events/jobs. One failing node marks only its row; the selected node's detail clears with "data
  stale" while the overview stays. Freeze/unfreeze target the selected node; background-job rows get
  a Cancel button when the node advertises `job-cancel`, is writable and the job is non-terminal.
  Overview, scope and job rows merge in place by Id so buttons survive refreshes. Settings replaces
  the single endpoint/token form with a node list (add/update/edit/delete, name, token,
  allow-writes, enabled; re-saving clears the nodeId binding). Old nodes without `/api/node/meta`
  keep freeze/unfreeze (readOnly-gated) and simply show no cancel buttons. 44 new zh/en i18n keys
  (en/zh 1565; ja/ko/de/ru 44 / 2.8%); 15 visible pages unchanged.
- **Tests / guards**: new `NodeMultiNodeTests` (meta/capabilities masking, job logs validation,
  cancel flag/terminal/failure/success/token, `NodeIdStore`, `node.json` new fields, `NodeRegistry`
  migration/normalization, DPAPI per-node tokens, legacy config migration, multi-node page
  aggregation/selection/failure isolation/nodeId mismatch/auto-bind/write toggle/cancel, token CLI
  and config output) and two `UiStructureTests` guards; 2337 tests passed. 11 new mutations all
  killed: `node-meta-route`, `node-meta-capabilities`, `node-job-cancel-flag`,
  `node-job-cancel-terminal`, `node-job-logs-id-validation`, `node-id-store-stable`,
  `node-registry-legacy-migrate`, `node-client-multi-aggregate`,
  `node-client-nodeid-mismatch-blocks-write`, `node-client-write-toggle`, `node-page-multi-binding`.
- **Docs / screenshots**: new `docs/PLAN-v0.97.0.md`; updated `LINUX-NODE{,.en}.md`,
  `ARCHITECTURE.md`, `DATA-DICTIONARY{,.en}.md`, `I18N.md`, `ROADMAP-v0.33-plus{,.en}.md`,
  `RELEASE-READINESS{,.en}.md`, `HANDOFF.md`; new `docs/screenshots/{zh,en}/node-multi.png`
  (1600x975, Release build + temp data dir + two loopback fake node APIs).
- **Unverified**: real Linux host behavior of `/api/node/meta`, `node-id.txt`, `token --rotate`,
  remote cancel (`systemctl --user stop`) and job logs (plus v0.96 transient-service items) awaits
  the real Linux window; compute-160 is not touched.

## [0.96.0] - 2026-12-26

Linux II: background jobs and resource limits — transient-service job submission, job history and
logs, cancel, sampled timeline replay, CPU/pids limits, and a background-job list on the
compute-node page and web dashboard. Windows behavior is unchanged apart from the new jobs list.

- **Unit generalization**: `mempilot.slice` discovery, `SystemdRunArgs` validation and
  `ParseGroupFromUnit` handle both `.scope` and `.service` units; new `MakeServiceUnitName`
  (`mempilot-<group>-<ts>-<pid>-<rand>.service`). Policy evaluation therefore also covers job
  services.
- **Limits**: `SystemdRunArgs.BuildArgs` / new `BuildServiceArgs` accept `--cpu-percent` (systemd
  `CPUQuota=<N>%`, 1..100000) and `--pids-max` (`TasksMax=<N>`, 1..4194304) on top of memory limits
  and CPUWeight; `policy.json` groups add default `cpuQuotaPercent` / `pidsMax` (CLI > group >
  default); `mempilot run` accepts `--cpu-percent` / `--pids-max` and records them on the session.
  New `timelines-yyyyMMdd.jsonl` (`TimelineSample`) records per-sample memory/pids/cpu for `run` and
  jobs.
- **Background jobs**: `mempilot jobs submit [options] -- cmd...` writes a queued `JobRecord`
  (`jobs-yyyyMMdd.jsonl`, schemaVersion 1) and starts a transient service
  (`systemd-run --user --quiet --collect --unit=... --slice=mempilot.slice`) whose main process is
  `mempilot jobs exec --job-id <id> --data-dir <dir>`. The worker launches the command inside the
  service cgroup, merges stdout/stderr to `logs/jobs/<id>.log` (size-rotated per
  `node.json.jobs.logMaxBytes/logMaxFiles`), samples the cgroup into the timeline, enforces
  `--timeout-seconds` (`timed_out`, exit 124), handles SIGTERM cancel (`canceled`, exit 143), and
  writes the terminal record. **Terminal records are immutable**: `TryAppendJob` refuses any write
  once an id is `succeeded/failed/canceled/timed_out/lost`. `mempilot jobs list|show|logs|cancel|
  replay` query, tail, stop (`systemctl --user stop`) and replay the sampled timeline (job or run
  session id).
- **Config & daemon**: `node.json` gains a `jobs` section (`retentionDays` 14,
  `defaultTimeoutSeconds` 0, `maxTimeoutSeconds` 86400, `sampleIntervalMs` 1000, `logMaxBytes`
  4 MB, `logMaxFiles` 3, `reconcileGraceSeconds` 15), clamped and shown by `mempilot config`; the
  daemon prunes jobs/timelines/logs and reconciles non-terminal jobs whose unit vanished after the
  grace period to `lost`.
- **Web & compute-node page**: read-only `GET /api/node/jobs?days=7&limit=50[&status=...]` returns
  the deduped latest job states newest first (400 on bad query/status); the embedded dashboard adds
  a jobs table. The Windows "Compute node" page adds a background-jobs table (time/id/status/group/
  task/exit/duration/peak); old nodes without the endpoint show an empty table without affecting
  other panels; failure/stale clears the rows. 3 new zh/en i18n keys (en/zh 1518; ja/ko/de/ru 44 /
  2.9%); 15 visible pages unchanged.
- **Tests / guards**: new `NodeJobsTests` (store/terminal immutability/limits/timeout worker/submit/
  cancel/reconcile/web/CLI); extended `NodeCgroupTests` (service units, CPUQuota/TasksMax),
  `NodeClientAndPageTests` (jobs rows/old node/failure clear), `UiStructureTests` (jobs bindings);
  10 new mutations all killed. Docs: new `docs/PLAN-v0.96.0.md`; updated `LINUX-NODE{,.en}.md`,
  `ARCHITECTURE`, `DATA-DICTIONARY{,.en}`, `I18N`, `ROADMAP{,.en}`, `README{,-zh}`.

## [0.95.0] - 2026-12-26

Linux I: single-node reliability — `node.json` runtime configuration with hot reload, log/JSONL
size rotation, daemon heartbeat and self-recovery, `mempilot health` / `config` / `logs`, enhanced
doctor, install/upgrade/uninstall scripts, and health status on the compute-node page and web
dashboard. Windows behavior is unchanged apart from the new health card on the compute-node page.

- **Configuration (`node.json`)**: new `NodeConfig` (schemaVersion 1, `<data>/node.json`):
  `daemon.intervalSeconds`, `retention.{sessionsDays,historyDays,maxJsonlBytes,maxJsonlFiles}`,
  `logging.{maxBytes,maxFiles}`, `web.{host,port,readOnly}`; malformed/missing files fall back to
  defaults with clamped ranges; CLI options win over `node.json` which wins over defaults.
  `policy.json` keeps owning policy. New `mempilot config [--json]` shows both effective configs and
  their sources (`default`/`file`/`invalid`). `PolicyConfigWatcher` / `NodeConfigWatcher` hot-reload
  in the daemon: changes apply live, and a malformed edit **keeps the last valid configuration**
  (recorded as `configError` + warn log) instead of silently resetting defaults.
- **Log rotation**: new `FileRotation` helper + `NodeLog` (`<data>/logs/{mempilotd,web}.log`, UTC
  timestamped `[info|warn|error]`, size-rotated 1 MB × 3 by default, 0600, fail-soft). Daily JSONL
  (`sessions-*.jsonl`, `history/scopes-*.jsonl`, `history/policy-*.jsonl`) rotate by size (default
  16 MB × 3 old files); readers merge rotated files oldest→newest, retention pruning also removes
  rotated files of expired days. New `mempilot logs [--tail N] [--json]`.
- **Daemon heartbeat & self-recovery**: `health.json` written atomically every tick (pid/version/
  started/lastTick/running/ticks/interval/lastTickDurationMs/consecutiveErrors/lastError/
  configError/managerCgroup/policyMode/uncleanRestarts); clean exit writes `running=false`; a
  previous `running=true` heartbeat with a dead PID increments `uncleanRestarts`. The daemon
  re-resolves the systemd user manager cgroup every 12 ticks or after errors and updates it in
  place (freeze ownership preserved); consecutive errors reset on success, ≥3 marks degraded;
  tick/policy/restore exceptions are logged, never fatal. New `mempilot health [--json]` aggregates
  doctor checks + heartbeat (`status`: ok/degraded/down; exit 0 only for ok).
- **Web API / dashboard**: `/api/node/health` keeps `{ok, version, readOnly}` and adds
  `schemaVersion`, `nodeStatus`, `nowUtc`, `uptimeSeconds`, `daemon` (heartbeat view; `present=false`
  when absent). The embedded dashboard adds a health pill and daemon/heartbeat/uptime/error cards.
  `web` reads defaults from `node.json` and logs start/stop/listen errors to `logs/web.log`.
- **Doctor**: adds non-critical checks `node-config`, `data-dir-writable`, `disk-space`,
  `daemon-heartbeat`, `systemd-units` (unit files + `systemctl --user is-active`) and `linger`
  (`loginctl show-user`); injectable runner/clock/home for tests; non-Linux marks unit/linger checks
  `not checked (not Linux)`.
- **Install / upgrade / uninstall scripts**: new `tools/install-linux-node.sh` (atomic binary +
  `mempilotd` link, `Restart=always`/`RestartSec=3` user units, optional `MEMPILOT_DATA_DIR`,
  `--dry-run`, no root), `tools/upgrade-linux-node.sh` (backup `mempilot.prev`, restart, `is-active`
  check, automatic rollback) and `tools/uninstall-linux-node.sh` (keeps data by default,
  `--purge-data` deletes; rejects unsafe paths).
- **Compute-node page health card**: the Windows "Compute node" page fetches `/api/node/health` and
  shows node health (`NodeHealthText`: healthy/degraded/daemon down/unavailable) plus details (PID,
  last heartbeat age, web uptime, interval, consecutive errors, unclean exits, last/config errors);
  old nodes without `daemon` show "health unavailable" without affecting existing data; failure/stale
  clears health texts. 9 new zh/en i18n keys (en/zh 1515 keys; ja/ko/de/ru 44 keys / 2.9%); 15
  visible pages unchanged.
- **Tests / guards**: new `NodeConfigTests`, `NodeLogRotationTests`, `NodeHealthTests`,
  `NodeInstallScriptTests` (real Git Bash runs with a fake `systemctl`: install/idempotent reinstall/
  custom data dir, upgrade rollback, uninstall keep/purge, dry-run); extended `NodeCliCommandTests`
  (config/health/logs/doctor checks), `NodeWebTests` (health fields), `NodeClientAndPageTests`
  (health card/old node/failure clear/uptime), `UiStructureTests` (exact closed bindings); 13 new
  mutations all killed. Docs: new `docs/PLAN-v0.95.0.md`; updated `LINUX-NODE{,.en}.md`,
  `ARCHITECTURE`, `DATA-DICTIONARY{,.en}`, `I18N`, `ROADMAP{,.en}`, `README{,-zh}`.

## [0.94.0] - 2026-12-26

Lease III: agent integration and events — cursor-based lifecycle event stream (long-poll + SSE),
lifecycle notifications, complete CLI/MCP/Python SDK, and a unified Lease/Task/Resource schema
(cross-machine groundwork). No Linux node or external actions.

- **Event store & model (Core)**: new `LeaseEvents` (`LeaseEventEntry` schemaVersion 1; 13 event
  types: `lease.queued/promoted/started/renewed/released/expired/failed/restore_incomplete/
  guard_alert/queued_timeout/queued_cancelled/queued_failed/budget_rejected`; monotonic `seq` +
  opaque cursor `evt-000000000042`; entity/taskId/leaseId/state/verdict/amounts/planId/restore/
  node) and new `LeaseEventStore` (`lease-events.jsonl`: read-only construction, created on first
  append, 2000-entry cap, 7-day retention, corrupt-line tolerant, fail-soft). `LeaseManager`
  records events at every transition (enqueue/promote/timeout/cancel/fail, start, renew, release,
  expire, failure, guard alert, restore incomplete); API budget rejections emit
  `lease.budget_rejected` with a `task` entity.
- **Unified schema & taskId**: new `UnifiedSchema` (schemaVersion 1; `task` / `lease` / `resource`
  projections + `Describe` for `/api/schema`). Optional `taskId` (trimmed, ≤64 chars) is accepted
  by `/api/plan` and `/api/lease` and flows through lease snapshots, events, evidence and ledger.
- **Events API & SSE**: `GET /api/events?after=<cursor>&limit=&types=&waitSeconds=` (latest batch
  when `after` omitted; cursor long-poll up to 30 s; expired cursor → `410 cursor_expired`;
  invalid cursor → `400 bad_cursor`); `GET /api/events/stream` SSE (`id`/`event`/`data`, 15 s
  heartbeat, `Last-Event-ID` overrides `after`, 10-minute max connection, 8 concurrent subscribers
  on independent slots → `503 sse_busy`); `GET /api/schema`. `/api/status` adds `schemaVersion`,
  `nodeId`, `eventsLatestCursor`, `sseConnections`, capabilities `lease.events`/`lease.sse`/
  `lease.schema`/`lease.task-schema`, and limits `eventsMaxEntries=2000`, `eventsRetentionDays=7`,
  `maxEventWaitSeconds=30`, `maxEventLimit=500`, `maxSseConnections=8`, `maxEventWaiters=16`.
- **CLI**: new `mempilot lease <status|plan|acquire|renew|release|queue|cancel|events|evidence|
  ledger>` subcommands (`--json`, common `--port/--data-dir/--token`; `events --follow` long-polls,
  `--json-lines`); `lease run` accepts `--task-id` and forwards it in plan/lease bodies.
- **MCP**: new `mem_events` (after/limit/types/waitSeconds), `mem_queue` (list/cancel) and
  `mem_evidence` (by leaseId or ledger); `mem_plan`/`mem_lease` accept and forward `taskId`.
- **Python SDK & examples**: new zero-dependency `tools/mempilot_sdk.py` (`MempilotClient`:
  status/schema/plan/acquire/renew/release/queue/cancel/evidence/ledger/events/iter_events/
  iter_sse and a `with client.lease(...)` context manager; typed errors); `tools/lease-example.py`
  now uses the SDK; new `tools/lease-events-demo.py`; offline tests in
  `tools/tests/test_mempilot_sdk.py`.
- **In-app event timeline & lifecycle notifications**: the Leases page gains a read-only event
  timeline (latest 50 events, newest first, cursor summary, explicit empty state) and a stage-6
  event section per selected lease in the details panel. Lease failure and incomplete restore fire
  a tray balloon (not the home banner); queue events remain decision-log/event-stream only.
- **Tests / guards**: new `LeaseEventStoreTests`, `LeaseSchemaTests`, `LeaseManagerEventsTests`,
  `LeaseApiEventsTests`, `LeaseClientCommandTests`; extended `LeasesPageTests`, `UiStructureTests`,
  `McpServerTests`, `LeaseRunOptionTests`; offline Python SDK tests; 11 new mutations all killed.
  i18n en/zh 1506 keys (ja/ko/de/ru 44 keys / 2.9%); ARCHITECTURE 15 visible pages unchanged;
  `lease-events.jsonl` documented in DATA-DICTIONARY/ARCHITECTURE; new `EVENTS.md` and
  `UNIFIED-SCHEMA.md`; `LEASE-API.md`, `ROADMAP-v0.33-plus{,.en}.md`, `README{,-zh}.md`,
  `skills/mempilot/SKILL.md` updated.

## [0.93.0] - 2026-12-25

Lease II: hard guarantees and evidence — verifiable plan → acquire/measured → release → restore
chain, failure/rollback/expiry semantics and audit, structured relief, lease ledger export,
project/app lease budgets, and a lease details & evidence view. No Linux node or external actions.

- **Evidence chain & verdicts (Core)**: new `LeaseEvidence` (`LeaseEvidenceEntry`, `LeasePlanLink`,
  `LeaseRestoreSummary`, `LeaseVerification`) and `LeaseSuspendedProcess.Outcome`
  (`pending/restored/exited/failed`). Terminal verdict precedence:
  `failed > restore_incomplete > observed_only > shortfall > verified`; active/queued/reserving
  report their own state. Already-exited suspended processes are **neutral** (not a restore
  failure). Responses now carry `relief` (structured), `plan`, `budget`, `restoreSummary` and
  `verdict`; `LeaseManager.Clone` preserves them (previously `FindById`/`List` dropped structured
  evidence).
- **Structured relief & failure semantics**: `LeaseReliefResult` gains `action`
  (`full/observe-only/failed`), `observeReason`, `error`, `rollbackRestored`, `rollbackFailed`,
  `trimAttempted`, `trimFreedBytes`, `trimSignedFreedBytes`, `suspendCandidates`, `suspendBytes`.
  Unexpected relief exceptions now roll back processes suspended in that attempt and return
  `500 relief_failed` with `leaseId` + `rolledBack`; reservation loss restores orphans and returns
  `500 reservation_lost` with `leaseId`/`restored`/`restoreFailed`. `FinishLease` restores first,
  then refreshes the idempotency terminal snapshot, then records the ledger entry and fires the
  event (so replays and evidence see restore results). Decision log gains `lease.failed` and
  `lease.restore_incomplete`.
- **Project/app lease budgets**: new pure `LeaseBudgetPolicy` (`ResolveScopes`, `Evaluate`):
  project budget = project policy rule `BudgetMb` over the external manifest `memoryBudgetMb`;
  app budget = requester process image matching a path/directory/name policy rule with
  `BudgetMb > 0`. Both scopes are enforced atomically inside `TryReserve`/`TryEnqueue`; over-budget
  requests return `409 lease_budget_exceeded` with per-scope committed/available detail and do not
  occupy a slot, enqueue, or lock the idempotency key. `/api/plan` reports the budget projection.
- **Plan linkage**: `POST /api/plan` returns `planId` + `generatedUtc` (in-memory recent-plan
  registry) and `POST /api/lease` accepts `planId`; unknown/expired → `400 plan_not_found`,
  payload mismatch → `400 plan_mismatch` (idempotency key released); match attaches
  `plan{status:"matched",feasible,projectedAvailableGb,...}` to the lease evidence.
- **Lease ledger**: new `LeaseLedgerStore` persists terminal evidence to `lease-ledger.jsonl`
  (created on first terminal event; 1000-entry cap, 30-day retention, corrupt-line tolerant,
  fail-soft writes) for released/expired/failed leases and cancelled/timed_out/failed queue
  entries. New `GET /api/leases/ledger?limit=N` and `GET /api/lease/{id}/evidence`; new
  `mempilot lease export [--out] [--format json|csv] [--limit N]`; `/api/status` adds
  `lease.budget`/`lease.evidence`/`lease.ledger` (+ `lease.plan-link` when planning is wired),
  `limits.ledgerMaxEntries`/`ledgerRetentionDays` and `ledgerEntries`.
- **CLI / MCP**: `mempilot lease run` calls `/api/plan` best-effort first, forwards `planId`,
  reports `verdict` in the machine-readable result line, treats `outcome=exited` as neutral, and
  maps `lease_budget_exceeded` to exit 4 with an actionable message. MCP `mem_lease` accepts
  `planId`, handles `lease_budget_exceeded` without retrying, and includes exited/verdict in the
  release summary. `LeaseHttp.Explain` explains budget and plan errors.
- **In-app Leases page (master-detail)**: left side now shows active leases, server queue and a
  lease ledger (terminal lease/queue entries with outcome/verdict/restore); selecting an active
  lease or ledger entry opens the right-hand "Lease details & evidence" panel with the five-stage
  chain (plan → acquire & measured + structured relief → release/lifecycle → budget → restore +
  per-process suspended rows). "Export ledger" writes JSON/CSV via save dialog. Still read-only:
  no release/renew/disposal buttons.
- **Tests / guards**: new `LeaseEvidenceTests`, `LeaseLedgerTests`, `LeaseBudgetTests`,
  `LeaseApiEvidenceTests`, `LeaseManagerEvidenceTests`, `LeaseExportCommandTests`; extended
  `LeasesPageTests`, `UiStructureTests`, `McpServerTests`, `OpenSourceReadinessTests`; 10 new
  mutation entries registered and verified killed (`lease-verdict-precedence`,
  `lease-restore-exited-neutral`, `lease-ledger-cap`, `lease-ledger-expired-ignore`,
  `lease-plan-mismatch`, `lease-budget-reject`, `lease-budget-policy-override`,
  `lease-run-exited-neutral`, `lease-mcp-planid-forward`, `leases-xaml-detail-binding`).
- **Docs / i18n**: `LEASE-API.md`, `ARCHITECTURE.md` (data layout + lease row),
  `DATA-DICTIONARY{,.en}.md`, `I18N.md`/ROADMAP key counts 1478 (ja/ko/de/ru 3.0%),
  `PLAN-v0.93.0.md`, README/README-zh, `skills/mempilot/SKILL.md`, HANDOFF, RELEASE-READINESS
  (§1 + §31 receipt); screenshots zh/en retake `leases-active.png`/`leases-queue.png` and add
  `leases-detail.png`.

## [0.92.0] - 2026-12-25

Lease I: concurrency and queue — server-side queue (`queued → reserving → active`), wait/timeout/cancel,
priority and preemptible ordering, idempotency keys, `/api/queue`, and a read-only in-app Leases page.
No Linux node or external actions.

- **Queue state machine & ordering (Core)**: `LeaseRequest` gains `waitSeconds` (0–600) and
  `idempotencyKey`; `LeaseInfo` gains `enqueuedUtc` / `queueDeadlineUtc` / `queueTimeoutSeconds` /
  `waitedSeconds` / `queuePosition` / `idempotencyKey` / `idempotentReplay` and new states
  `queued` / `cancelled` / `timed_out` / `failed`. New pure `LeaseQueuePolicy` (ordering:
  priority desc → same priority non-preemptible first → FIFO; request fingerprint excluding
  `waitSeconds`; key clamping; caps `maxWaitSeconds=600`, `maxQueueLength=32`, idempotency
  24 h / 1024 entries). `LeaseManager` adds `TryEnqueue` / `NextQueued` / `TryPromoteQueued` /
  `ExpireQueued` / `CancelQueued` / `FailReservation` / `QueueSnapshot` / `RecentQueue` /
  `YieldSuggestions` and an in-memory idempotency table (replay current or terminal snapshot with
  `idempotentReplay`; same key + different fingerprint → conflict; failed/timed-out/cancelled
  releases the key). `TryReserve` refuses to jump ahead of a live queue; `AutoLeaseCoordinator`
  skips when a manual request is queued. `Preemptible` is now actually consumed: it affects queue
  order and only produces read-only yield suggestions — **active leases are never auto-released**.
- **Local HTTP API**: `POST /api/lease` with `waitSeconds>0` long-polls the server-side queue
  (200 granted with `waitedSeconds`; 409 `queue_timeout` / `queue_cancelled`; 500 `relief_failed`;
  429 `queue_full`); `waitSeconds=0` keeps the old immediate `409 lease_active` + holder/retryAfter
  contract. New `GET /api/queue` (entries with position/deadline/waited, current relief holder,
  yieldSuggestions, recent outcomes, limits) and `DELETE /api/queue/{id}`. Client disconnect
  auto-cancels a queued entry (no orphan grant). `Idempotency-Key` header and body
  `idempotencyKey` (must match; ≤128 chars). `/api/status` adds `lease.queue` /
  `lease.idempotency`, `queueLength`, `limits.maxQueueWaitSeconds` / `maxQueueLength`. Connection
  cap 32→64 so queued long-polls leave room for `/api/queue`; request read timeout is decoupled
  from queue wait/write timeouts. A single background pump dispatches queued entries serially.
- **MCP / CLI**: `mem_lease` forwards `waitSeconds` in the request body (with a longer call
  timeout), accepts `idempotencyKey`, and handles `queue_timeout` / `queue_cancelled` /
  `idempotency_conflict` (older servers still use client-side 409 retry). `mempilot lease run`
  sends `waitSeconds`, generates a per-run idempotency key (optional `--idempotency-key`), and
  reports the new errors. `LeaseHttp` supports per-call timeouts and explains the new error codes.
- **In-app Leases page (core group, last)**: read-only active/reserving leases, server queue,
  recent queue outcomes (up to 20), summary (API status, active/queued counts, caps), current
  relief holder and advisory yield suggestions; "Cancel selected queue entry" + refresh. No
  release/renew/disposal buttons (lease detail & evidence view comes in v0.93.0).
- **Tests / guards**: new `LeaseQueueTests`, `LeaseApiQueueTests`, `LeasesPageTests`; extended
  `AutoLeaseCoordinatorTests`, `McpServerTests`, `LeaseRunOptionTests`, `UiStructureTests`;
  decision templates for `lease.queued` / `lease.queue_timeout` / `lease.queue_cancelled` /
  `lease.queue_failed`; 6 mutation entries registered and verified killed.
- **Docs / i18n**: `LEASE-API.md` queue/idempotency/endpoints; `ARCHITECTURE.md` 15 visible pages
  and lease row; `I18N.md`/ROADMAP key counts 1407 (ja/ko/de/ru 3.1%); screenshots zh/en add
  `leases-active.png` / `leases-queue.png`; `PLAN-v0.92.0.md`, README/README-zh, HANDOFF,
  RELEASE-READINESS receipts.

## [0.91.0] - 2026-12-25

Program management III: the "Policy center" — per-app/project protection, whitelist, auto-clean
preference and memory-budget policies; policy-hit explanations; a unified automatic/manual
disposal boundary; and a read-only pre-disposal preview. No lease API, Linux node or external
actions.

- **Policy store & pure evaluation (Core)**: new `PolicyStore` (`policies.json`, SchemaVersion 1,
  copy-on-write snapshot + atomic writes) with per-app/project `PolicyRule`s
  (`TargetKind=path|directory|name|project`, `Mode=allow|trim|whitelist|protect`, optional
  `BudgetMb`, note). Matching lives in `PolicyMatcher` (exact path > directory prefix with path
  boundary > process name ignoring `.exe`; project by id). `PolicyEvaluator` resolves the
  effective policy and all hit sources per process (policy rule, project rule, own project,
  feedback keep/cleanable/system, config whitelist/protected/blacklist, mode keep/clean,
  unknown → manual review queue) and aggregates running processes by exe into app groups with
  app/project budgets and over-budget flags.
- **Rules only act in `DisposalGuard`'s preference layer**: new `DisposalReject.Policy`
  (`Guard_policy`); `whitelist`/`protect` reject every automatic path (manual `ManualOverride`
  still can pass; protect is annotated in the confirm note); `trim` allows only L1 on automatic
  paths; new `DisposalContext.PolicyOptIn` (true only for mode auto-clean, junk sweep and startup
  junk) lets `allow`/`trim` relax the two *preference* rejects `Workload` and `RecentlyActive`.
  All hard invariants (self/lease caller/protected/category/foreground/audio/network infra/input
  method/multi-process app/own project/whitelist) are unchanged; lease/trim-all/project-kill
  contexts keep `PolicyOptIn=false`. `TrimSelection.ExplainUnsafe` maps `Policy → Protected`
  (the `/api/plan` contract is unchanged).
- **Auto-clean preference wired**: `AutoCleanupPolicy` (pure, shared by `ResidentEngine.AutoCleanup`
  and the preview) treats `PolicyMode.AllowAuto/TrimOnly` as a CleanPatterns match and downgrades
  L3 to L1 for `TrimOnly`; `ProcessInfo` gains `PolicyMode`/`PolicySource`, set at the top of
  `ClassificationEngine.Classify` (hard-safety early returns keep the display fields) and applied
  for project rules after external-project attribution (app rules win).
- **Budget policies**: project rules override the external manifest's `memoryBudgetMb` before
  rating (`ExternalProjectLedger.Observe` optional `memoryBudgetOverrides`), so the Projects page
  rating, over-budget alerts, trend budget line and `lease run --project` derivation all use the
  effective budget; app rules' memory budget is **advisory only** (badge/explanation/filter on
  the Policy page, never triggers automatic disposal).
- **Policy page (new tab `policies`, core group after Programs)**: three sections with explicit
  boolean empty states (`HasNoPolicyRules`, `HasNoPolicyAppRows`, `HasNoPolicyPreviewRows`,
  `HasNoSelectedPolicyApp`).
  - **Rules**: table (kind / target / mode / budget / note / updated) + edit form with inline
    validation (`SavePolicyRule`, `DeleteSelectedPolicyRule`); selecting a row fills the form;
    saving the same kind+target updates in place.
  - **Effective & hits**: per-exe app rows (process count, working set, category, effective
    policy, auto boundary, budget, project) with search and filter chips (all / ruled / blocked /
    over budget / own project); detail pane lists every hit source, L1–L4 automatic boundary and
    the manual boundary (with own-project / protect confirm notes); "new rule for this app"
    pre-fills the form.
  - **Pre-disposal preview (read-only)**: merges mode auto-clean, junk sweep, startup junk and
    unused candidates; each row shows source, path state (enabled / shadow / manual candidate),
    action, verdict and reason (pattern/policy/evidence); `PolicyPreview` is a pure function using
    the same guard contexts; **no execute/kill/disable entry exists** (guarded by
    `UiStructureTests`); a summary line shows the four paths' switch states.
- **Fixed**: `UnusedDetector` did not exclude `p.IsWhitelisted` (feedback "keep" / config
  whitelist) or policy whitelist/protect processes from the Cleanup candidate list (they only
  failed at execution); both are now hard-excluded.
- **Tests/guards/docs/version**: new `PolicyStoreTests`, `PolicyEvaluatorTests`,
  `PolicyGuardTests`, `PolicyPreviewTests`, `PoliciesPageTests`; `UiStructureTests` covers the
  new tab/three sections/form/read-only preview; 6 new mutations registered and verified killed
  (`policy-whitelist-guard`, `policy-trimonly-l3`, `policy-allow-workload-optin`,
  `policy-unused-whitelist`, `policy-project-budget-override`, `policies-xaml-preview-binding`);
  i18n keys 1214 → 1349 (en/zh, partial languages 3.3%); ARCHITECTURE 14 visible pages,
  DATA-DICTIONARY adds `policies.json`; App/Node csproj `0.91.0`.

## [0.90.0] - 2026-12-24

Program management II: the new "Program overview" page — installed-software list (`programs.json`
as a page), read-only Windows services inventory, enhanced startup items (source / impact /
restore ledger), and unified cross-page classification/ownership. No lease API, Linux node or
external actions.

- **Program overview page (new tab `programs`, core group after Projects)**: three sections with
  explicit boolean empty states (`HasNoProgramRows`, `HasNoServiceRows`, `HasNoStartupRows`,
  `HasNoStartupLedgerRows`, `HasNoSelectedProgram`) and filter chips.
  - **Installed software**: `ProgramCatalogService` SchemaVersion 1 → 2; `InstalledProgram` gains
    `EstimatedSizeBytes`, `InstallDate`, `UninstallString`, `QuietUninstallString`, `RegistryKey`;
    `ProgramFromValues` parses them and `FromRegistry` records the source key. Entries without an
    executable path are no longer dropped (new full list `_all`; `All()` returns everything,
    `Count` is the full count, `FindByPath` semantics unchanged; old v1 caches are rejected and
    rebuilt). Rows show publisher, version, install date, size, source, running-process count,
    unified ownership; search and filters (all / running / own project / keep / cleanable);
    detail pane shows install location, executable, running processes, uninstall command and
    ownership. Uninstall commands are **never executed**: only copy-to-clipboard and
    "open Windows Installed apps" (`ms-settings:appsfeatures`); own-project mark/clear reuses
    `FeedbackStore.SetOwnProject/ClearOwnProject`.
  - **Windows services (read-only)**: the per-tick service snapshot from `RefreshAsync` is kept
    for the page (`_lastServices`); `ServiceInventory` maps SCM state / start type to localized
    keys, filters, and parses `BinaryPath`. Shows display name, service name, state, start type,
    PID/process, driver flag, associated program and ownership; filters all / running / auto /
    manual / disabled / driver. **No start/stop/disable service action exists** (guarded by
    `UiStructureTests`).
  - **Startup items (enhanced)**: `RefreshStartupEntries` now passes scheduled tasks and services
    into `StartupService.EnumerateDetailed` (previously the task/auto-service branches were always
    empty); scheduled-task enumeration runs asynchronously. Rows show source label, impact
    (`StartupImpact`: reversible / RunOnce / read-only task / read-only auto service, plus system
    suffix), state, PID, associated program, ownership and command (source key path in the
    tooltip/detail). The restore ledger (`startup-actions.json`) is listed with per-entry restore
    (`RestoreStartupEntry` reports success / pending sync / conflict / missing / failed) and the
    existing restore-all; reversible disable keeps the v0.68 invariants untouched. The startup
    panel moved out of the Cleanup page into this page (old `StartupEntries` binding removed).
- **Unified ownership**: `ProgramInventory.ResolveOwnership` (own project > keep > cleanable >
  system path / WindowsApps > unclassified) is shared by installed software, services and
  startup items, reusing the same `FeedbackStore`/`ProgramCatalog` data as the process/projects
  pages. System path matching is display-only and never drives disposition.
- **Fixes (existing latent bugs found while building this page)**:
  - `ServiceService.EnumerateServices` passed `0xFFFFFFFF` as the SCM service-type/state filter,
    which is not a valid constant (`ERROR_INVALID_PARAMETER`, needed buffer stayed 0) — the service
    list was always empty and the classifier's `svcByPid` never matched anything. It now uses
    `SERVICE_TYPE_ALL` (0x3F) / `SERVICE_STATE_ALL` (0x03) with a bounded `ERROR_MORE_DATA` retry.
  - `ScheduledTaskService.Parse` treated periodically repeated CSV header rows and duplicated task
    rows as tasks (measured: 134 repeated headers and 100+ duplicate rows in 534 lines); repeated
    headers and duplicate task names are skipped, and built-in `\Microsoft\Windows\*` tasks plus
    hidden `desktop.ini` files in Startup folders are not listed as startup items.
  - Catalog dedupe: Start Menu entries covered by a registry install location, and install-root scans
    covered by an existing registry/Start Menu install location, are skipped (measured 347 → 301
    rows). Program-to-process/service matching never uses directory-prefix guesses for shared roots
    (System32, Program Files root, WindowsApps, drive roots) — fixes `svchost.exe` being attributed
    to a Start Menu System32 tool and 166 processes counted as "running" for Application Verifier.
  - `MainWindow.Tabs.cs` mapped the `node` tab to `"other"`, so `ActiveTabKey == "node"` (the
    node-page auto-poll condition in `RefreshAsync`) never matched; it now maps to `"node"`.
- **Docs/version**: App/Node csproj `0.90.0`; I18N keys 1119 → 1214 (en/zh); ARCHITECTURE
  13 visible pages; README/README-zh/ROADMAP/I18N/RELEASE-READINESS/PLAN/HANDOFF updated.
- **Tests**: 2024 tests (2004 → 2024): `ProgramCatalogServiceTests` (+6), new
  `ProgramOverviewTests` (10), new `ServiceEnumerationTests` (2), `ExternalOutputParsingTests` (+1),
  `UiStructureTests` (+1 section guard); 6 new mutations (`programs-catalog-keeps-no-exe`,
  `programs-ownership-priority`, `programs-startup-impact-service`,
  `programs-startup-enum-tasks-services`, `services-scm-flags`, `programs-xaml-ledger-binding`).

## [0.89.0] - 2026-12-24

Program management I: cleanup empty-state fix, the "own project" third attribution state, and
the Projects page dual sections (local projects / third-party apps). No lease API, Linux node or
external actions (v0.89.0 T10–T12 deferred).

- **T01 Cleanup empty-state fix (`CollEmpty` audit)**: `UnusedCandidates` and `AuditEntries` are
  mutated in place (`Clear` + `Add`), so binding the collection to `CollectionEmptyToVisibility`
  left the "no cleanable candidates" overlay visible over existing rows. All six empty-state
  overlays now bind explicit boolean VM properties (`HasNoUnusedCandidates`, `HasNoAuditEntries`,
  `HasNoFilteredProcesses`, `HasNoDecisionEntries`, `HasNoExternalProjects`,
  `HasNoThirdPartyAppRows`) notified after every rebuild; the legacy converter is removed.
  `EmptyStateTests` (3) and a `UiStructureTests` per-binding guard; mutation
  `empty-state-unused-notify`.
- **T02 Own project (independent attribution state)**: `FeedbackEntry.MarkOwnProject` with
  process (exact exe path, name fallback) and directory (prefix, boundary-safe) scope;
  `FeedbackStore.FindOwnProject/SetOwnProject/ClearOwnProject/OwnProjects`; classification sets
  `ProcessInfo.IsOwnProject` before every early return (hard-safety paths keep the flag, never
  overridden). Automatic exclusion lives in the `DisposalGuard` preference layer
  (`DisposalReject.OwnProject`, manual override still allowed) plus explicit filters in
  `UnusedDetector` and the review queue; `TrimSelection` maps it to `Protected` so `/api/plan`
  reasons stay stable. The review queue aggregates by executable path (`guiyi ×4` → one row
  with total working set, publisher, path) and gains a fourth action "Mark as own project";
  the process page shows a badge, an "Own projects" filter chip and context-menu mark/clear
  (also folder-level); Settings lists registered own projects with per-entry removal; manual
  confirms annotate own-project targets. 14 tests + 3 mutations (`own-project-guard`,
  `own-project-unused-detector`, `own-project-review-queue`).
- **T03 Projects page dual sections**: "Local projects" keeps the existing list/detail; a new
  "Third-party apps" section reuses the occupancy-ledger app-family rows (built from the same
  snapshot as Home; row objects reused by key, selection kept by key; process details, expansion,
  and the existing double-confirmed kill flow through `OccupancyKill_Click`/`KillPlan`/
  `DisposalGuard`; boolean empty state). 4 tests (`ProjectsAppsTests`) + `UiStructureTests` guard.
- **Docs/version**: App/Node csproj `0.89.0`; I18N keys 1096 → 1119; README/README-zh/ROADMAP/
  I18N/RELEASE-READINESS/PLAN/HANDOFF updated.
- **Tests**: 2004 tests (1979 → 2004).

## [0.88.1] - 2026-12-24

Patch release fixing a regression found by the installed-build L4 replay (T08): v0.88.0's
execution-time re-enumeration returned raw `ProcessInfo` instances without classification
(`Category = Unknown`), so `DisposalGuard` rejected every confirmed project/occupancy L4 kill
with `guard.rejected_manual` / `#Guard_category`.

- **Fix**: `MainViewModel.WithClassification` merges the classification/protection fields from
  the last classified tick snapshot by PID + start time (±2 s) onto the freshly enumerated
  process before calling `CleanupEngine.Execute`; identity/path/start time stay from the fresh
  snapshot. New processes or reused PIDs (no identity match) stay `Unknown` and are still
  rejected by the guard.
- **Tests**: `KillSnapshotTests` (3 tests: copy for same identity, leave Unknown on mismatch,
  null/missing safe); mutation `kill-snapshot-classification`; 1979 tests total.
- **Verified** on a dev build with temporary `MEMPILOT_DATA_DIR` + `DummyL4`/`mpdummy.exe`:
  audit `cleanup.l4_kill` "已强制结束", decision requested 1 / succeeded 1 / skipped 1 / failed 0,
  dummy process exited. Installed-build replay repeated after the 0.88.1 release.

## [0.88.0] - 2026-12-24

Wrap-up release after v0.87.0 stop-bleed: execution-time snapshots, Node write-guard boundaries
and policy failure paths, redacted/i18n guards, data-directory cleanup by file name date, winget
cascade, page state convergence, and a home-page attribution line. No new pages or observation
dimensions.

- **KillExecution execution-time snapshot** (`KillExecution.Run` adds `liveSnapshot`): the
  app re-enumerates live processes at execution time (`ProcessService.EnumerateProcesses`) instead
  of reusing the tick's `_lastProcs`; the two start-time tolerances are documented (±2 s in
  `KillPlan.StartMatches`, exact equality in `ProcessService.HandleMatchesStartTime`). Shared
  `RunConfirmedKillAsync` core for both project and occupancy kills; per-item result `Lines`
  shown in a collapsible `Expander` on Home and Projects.
- **Node write guard + policy failure paths**: `/api` write methods are validated before the
  body is read (empty `Content-Length` / missing `Host` no longer bypass); `Origin` is compared
  by full authority including port; non-loopback `--token ""` rejected and empty token → 401;
  `RestoreFromLedger` reads the whole ledger (not just 7 days) and keeps ownership on write
  failure; `PolicyActions.Apply` ledger write failure reports `error: ledger_write_failed` (409);
  `unfreeze --all` touches own scopes only unless `--include-orphans` /
  `includeOrphans:true`.
- **RedactedReport explicit code map**: `resume.blocked` → failed; explicit `AuditCodeOutcome`
  table (unknown code → unknown, no prefix guessing); decision `Args` no longer carry Chinese
  free text (`auto_cleanup` / `junk_sweep` / `commit_relief` / `scene.shadow` / `mode_switch.auto`
  use stable values); `AuditText.Render` falls back to `Result` when format fails or placeholders
  remain.
- **Data directory cleanup**: deletes `history/*-yyyyMMdd.jsonl` by the file-name date (not
  mtime), keeps today and unrecognised names, counts failures (`FailedFiles`), `MeasureUsage`
  flags unreadable directories, and the Settings page deletes in `Task.Run`.
- **Release plumbing**: `release.yml` restores all four projects with `--locked-mode` and
  explicitly dispatches `winget.yml` after publishing (`actions: write`; `release: published` does
  not cascade from `GITHUB_TOKEN`); `winget.yml` documents the dispatch trigger.
- **UI state convergence**: one-point project overview and node trend draw a flat line instead
  of disappearing; node refresh failure clears stale rows and disables writes; node tab no longer
  refreshes twice; home page shows "why memory is tight today" attribution (`MemoryAttribution`);
  `Projects_Basis_family_dg` no longer exposes the internal `download-guard` name.
- **Docs**: `LINUX-NODE{,.en}.md` updated for the new guard/policy semantics; I18N key count
  1096 (4.0%); ROADMAP key count updated.
- **Tests**: 28 new tests (1976 total).

## [0.87.0] - 2026-12-23

Stop-bleed release after the 2026-12-23 comprehensive review: the two new P0s (generic-runtime
whole-family L4, shadow release/CI guards) plus documentation facts. No new feature areas.

- **Generic runtimes cannot be killed as a whole family** (`KillPlan.Build`, `AppIdentityCatalog.IsGenericRuntimeFamily`):
  `python` / `nodejs` / `git` app-family rows are still shown in the occupancy ledger, but their
  `family:*` candidates are now rejected at planning time even with `ManualOverride=true`
  (`DisposalReject.Category`, "按 PID 逐个处理"). Hard invariants (self/protected/lease/… ) still
  win; ordinary app families (chrome / weixin / 7zip) and per-PID process-page kills are unchanged.
- **Shadow guards fixed**: `release.yml` signing checks `PFX_PASSWORD` and each `signtool` exit
  code; `ci.yml` no longer `paths-ignore`s `**.md` / `docs/**` / `manifests/**` (DocsGuard reads
  them) and passes `-RequireMatch` to `mutation-check -Changed`; `verify-release.ps1` downloads
  `SHA256SUMS.txt` and compares it with every release asset `digest`. Four `ReleaseGateTests`
  structural guards cover these.
- **Doc facts + DocsGuard**: ROADMAP rows for v0.84–v0.87 (zh/en); I18N 4.1%; ARCHITECTURE and
  README three projects / five assets; `MEMORY-FOOTPRINT` 43,380 ms spike wording;
  `PLAN-v0.86` non-Linux exit-code wording; EN `LINUX-NODE` synced; v0.85 test count corrected to
  +6; README-zh resident-memory range; COMMUNITY-TASKS #9 closed. DocsGuard now derives the
  ROADMAP recent-tag rows, I18N percentage and project count from source/manifests.
- **Tests**: 7 new tests (1941 total).

## [0.86.0] - 2026-12-23

Experience and noise cleanup: the UI states, alert semantics and remaining Linux node contracts
now match what they claim, and the data directory has a safe maintenance entry. No new feature
areas.

- **Self-cost report**: `tools/self-cost-report.py` prints per-day private/RSS/Enum/tick-P95
  medians and peaks from `history/self-*.jsonl` (read-only, tested); `MEMORY-FOOTPRINT.md` keeps
  the measured range.
- **Honest UI states**: project overview keeps peak/average/latest as `null` when no working-set
  value is readable (never 0); `ProjectAlertPolicy.Observe` respects the alerts switch (a disabled
  period no longer consumes the alert); the occupancy kill button is enabled only when the real
  preview has killable targets; the compute-node page disables freeze/unfreeze on read-only nodes
  and stops polling while its tab is hidden; the network page distinguishes "history read failed"
  from "no samples"; invalid quiet-hours input is reported instead of silently keeping old values.
- **Linux node contracts**: the snapshot window crosses local midnight; invalid numeric query
  values return 400 instead of silently falling back; the token file and JSONL ledgers are created
  owner-only (0600) on Unix.
- **Data directory**: Settings shows the data-folder size and history-sample size, and can delete
  history samples older than 30 days (confirm dialog). Config, lease token, suspend ledger, audit
  and decision records are never touched (`DataMaintenance`, tested).
- **Terminology**: the home kill button reads "End processes…" to match the L4 confirmation.
- **Tests**: 8 new tests (total 1936).

## [0.85.0] - 2026-12-23

Engineering and factual cleanup after the 2026-12-22 review. No new user features: documentation is
made truthful and self-checking, remaining free text in logs is structured, and the gates that
protect them are stricter.

- **Docs are derived and guarded**: resource-key counts (1073 in en/zh), the visible page count
  (computed from `MainWindow.xaml` tabs minus the hidden set), recent PLAN status lines and
  zh/en README summary symmetry are now checked against their source instead of pinned literals;
  stale facts fixed (ROADMAP/I18N key counts, MEMORY-FOOTPRINT resident memory, ARCHITECTURE page
  count, README-zh sizes, PLAN-v0.82 status) and the UI screenshots were retaken.
- **i18n leftovers structured**: the last two decision entries without a code got stable codes;
  audit `Args` no longer carry Chinese free text (timed-suspend reason, orphan reason, resume
  messages, commit-relief detail, floor-trim trigger dimension); resume templates drop their
  free-text placeholders. `RedactedReport` now classifies `ProjectKill`/`OccupancyKill`/
  `ProjectBudget` and treats `resume.retry`/`resume.gave_up` as failed, not executed. New guards:
  audit `Args` must not contain Chinese literals, and `Audit_*`/`Guard_*`/`Resume_*`/`Decision_*`
  template placeholders must be contiguous and identical across languages.
- **Test/CI gates**: five xUnit analyzer warnings fixed and the test project is now built with
  `-warnaserror`; `NetworkMonitor` scheduling is injectable so the 30-second window test no longer
  waits on a real timer (suite time down ~29 s); every project restores with `--locked-mode`; CI
  also runs on pull requests; `cancelled` runs are documented as not-green; the release signing
  step fails instead of silently skipping when `SIGN_ENABLED` is on but material is missing.
- **Mutation checks**: anchors are line-ending-normalised before matching (the v0.82 CRLF incident),
  two new entries cover the kill-plan live-snapshot guard and the policy ownership guard, and a
  `-Changed` run with no match now warns.
- **Release recovery**: CONTRIBUTING documents the failed-lifecycle cleanup (`wharf version
  abandon` then start again), cancelled-run handling, flaky-test policy and why the duplicated
  release test runs stay.
- **Tests**: 6 new tests (total 1928).

## [0.84.0] - 2026-12-23

Safety tightening after the 2026-12-22 comprehensive review. No new features: every change
narrows an existing behaviour or removes a contract that could mislead. Linux compute-node work
is frozen after this release until real demand appears.

- **Kill planning uses the live snapshot only**: `KillCandidate` no longer carries a
  `ProcessInfo` reference (a compile-time constraint), so a stale row object can never bypass the
  fresh snapshot re-resolution; identity is `PID + start time (±2 s)` against the snapshot passed
  in, and the actual L4 handle check uses that same live start time.
- **Identity attribution requires a verified signature**: the publisher fallback in
  `AppIdentityCatalog.Resolve` now accepts only `SignatureSubject` when WinVerifyTrust verified
  it; the unverified PE `Company` field is no longer used (it is trivially forgeable).
- **Legacy chat binary names are protected**: `MultiProcessApps` now maps `WeChat.exe` to the
  `weixin` family and `WeCom.exe` to `wxwork`, matching the identity catalogue, so the automatic
  L2/L3 paths recognise them as multi-process apps.
- **The confirmed set is the executed set** (`KillExecution`): the preview shown in the dialog is
  frozen and execution only processes those targets, re-checking each against the current live
  snapshot; processes that appeared after confirmation are skipped and reported. Project and
  occupancy kills now share one mutex, and the full per-target result lines are returned.
- **Confirmation dialogs show what will happen**: all targets (up to 20, path + truncated command
  line) instead of the first 10 names, plus an explicit cross-project warning for app-family rows.
- **Linux node policy never touches foreign scopes**: unfreezing is limited to scopes this tool
  owns (`_frozenByUs`), so the default observe-only daemon no longer writes `cgroup.freeze` for a
  user's or another tool's frozen scope; a restart rebuilds ownership and the freeze start time
  from the ledger so `maxFrozenMinutes` keeps working; `UnfreezeAll` keeps ownership when the
  write fails so it can retry.
- **Node web reports failures and resists browsers**: freeze/unfreeze return 409 with the full
  report when a cgroup write fails (the Windows node page shows the failure instead of "ok");
  write requests require `Content-Type: application/json`, a same-origin `Origin` when present,
  and a loopback `Host` when bound to loopback (CSRF / DNS-rebinding); token comparison is
  constant-time. `NodeApiClient` no longer follows redirects, caps response size at 4 MB and
  rejects link-local addresses (169.254/16, fe80::/10). `mempilot web --json` prints pure JSON and
  IPv6 URLs are bracketed.
- **Tests**: 16 new tests (total 1922) covering the frozen kill set, verified-only attribution,
  legacy chat names, policy ownership, restart timeout and web write validation.

## [0.83.0] - 2026-12-22

Issue #9 closure: every production audit write site now carries a stable `Code`/`Args` pair, and
inner reason text can be composed through nested `#Key` templates. No behavior change to disposal
decisions.

- **`AuditText` inner keys**: `Args` entries starting with `#` are resolved as resource keys (e.g.
  `#Guard_self`) before formatting, so outer audit templates can compose inner reason templates
  without freezing the language at write time.
- **Audit coverage**: all production `new AuditEntry` sites in `CleanupEngine`,
  `ResidentEngine.Pressure`, `ResidentEngine.AutoActions` and `AuditLogger` now set `Code` and
  `Args` (batch trims, guard rejections, identity skips, timed suspends, resumes, orphan records,
  make-room, commit relief/floor trim, resume retry/give-up). Variable/exception text stays in
  `Result` as a fallback.
- **Structured reasons**: `ResumeClassification` carries a stable `Code`; guard rejections reuse the
  existing `DisposalReject` enum via `AuditText.GuardKey`.
- **`RedactedReport`**: audit outcome now maps from `Code` first, falling back to the legacy Chinese
  text only for old records.
- **Resources/tests**: new `Audit_*`, `Guard_*` and `Resume_*` templates in zh-CN/en; guards assert
  every production audit entry has a `Code` (or an `i18n-exempt` comment) and that all guard/resume
  keys exist. 5 new tests (total 1906).
- **Test stability (no product behavior change)**: `LeaseApiTests` waits on a relief-entered event
  instead of a 3 s `SpinWait`; `PolicyActions.Apply` takes an injectable `localNow` (the web routes
  pass `ctx.LocalNow()`), fixing a cross-local-midnight ledger read/write mismatch; the
  `node-cli-env` collection is now declared with `DisableParallelization = true` so tests that
  redirect `Console` or set `MEMPILOT_DATA_DIR` cannot interfere. Full suite 1906 passed repeatedly
  across local midnight.

## [0.82.0] - 2026-12-22

Maintenance release after the v0.79-v0.81 retrospective: documentation debt cleared, process
guards made automatic, and technical debt in the Linux node/web code removed. No new features.

- **Docs**: `RELEASE-READINESS{,.en}.md` now has a receipt for every released version since
  v0.69 (added the missing v0.79 receipt and the EN v0.69 receipt) with matching section numbers;
  `LINUX-NODE{,.en}.md` non-goals no longer claim "no persistent install / no linger"; the
  README/README-zh/CONTRIBUTING download rows and sizes are current (~1 MB portable, ~65 MB
  self-contained, ~39 MB Linux ELF); the ROADMAP fact baseline (size, 1022 keys, resource source)
  and open-question re-check are refreshed; COMMUNITY-TASKS re-checked (#9 open; #10/#11 closed;
  Dependabot PRs merged/closed); CHANGELOG test totals filled in for 0.80/0.81.
- **Guards**: `DocsGuardTests` now enforces a receipt per released version with contiguous,
  matching section numbers, a non-stale ROADMAP fact baseline, a status line in recent PLAN docs
  and a current Linux download row; Node version assertions read the csproj instead of hardcoding;
  the embedded dashboard resource and the 64 KB request limit (413) are tested; `NodeTrendPoints`
  joined the chart-collection guard; CI runs `check-version-identity.ps1` with full git history.
- **Tech debt**: `/api/node/status` scopes now carry `group`/`priority`, removing three duplicate
  unit-name parsers (Node, WPF, dashboard JS); the node page reuses `NodeScopeRow` instances by
  unit (`Update`) so button clicks cannot be lost during refresh; shared `CliCommon` option
  parsing replaces six copies; `.gitattributes`/`.editorconfig` added.

## [0.81.0] - 2026-12-22

Linux compute node visualization and remote control: `mempilot web` serves an embedded dashboard
plus a local HTTP API, and the Windows MemPilot gains a "Compute node" page that observes a node
remotely and freezes/unfreezes policy groups. No native Linux desktop GUI; no Windows behavior
changes outside the new page/settings.

- **`mempilot web`** (`src/MemPilot.Node/Cli/WebCommand.cs`, `Web/NodeWebServer.cs`,
  `Web/NodeWebRoutes.cs`, `Web/Dashboard.html`): zero-dependency `TcpListener` HTTP server with the
  same limits as the Windows lease API (32 connections, 15 s timeout, 64 KB body, `Connection: close`).
  Endpoints: `GET /` (embedded single-file dashboard), `/api/node/{health,status,sessions,history,
  policy,policy/events}`, `POST /api/node/{freeze,unfreeze}`. Binds `127.0.0.1:52718` by default;
  non-loopback listeners require a Bearer token (`node-token.txt`, 0600), `--read-only` disables
  writes, `--open` launches a browser.
- **Shared policy core**: `Policy/PolicyReports.cs` + `Policy/PolicyActions.cs` extracted from
  `PolicyCommand` so the CLI and the web API run the same query/freeze/unfreeze code;
  `SessionStore.ReadRecentSnapshots` reads the slice history window.
- **Windows client** (`src/MemPilot.Core/Services/INodeApi.cs`, `NodeApiClient.cs`,
  `Models/NodeApiModels.cs`): HTTP client with `Status=0` for unreachable nodes, no system proxy,
  and plain `http` allowed only for loopback/private addresses; `AppConfig.NodeApiEndpoint/
  NodeApiToken` (token DPAPI-protected like `OnlineLookupApiKey`).
- **Compute node page** (`MainViewModel.NodePage.cs`, `MainWindow.NodePage.cs`, new `node` tab and
  settings card): connection state, host/slice summary, live scopes with per-group freeze/unfreeze,
  slice trend, recent sessions and policy events. Refreshes every 5 s (throttled) and makes no
  request while unconfigured.
- **Docs/tests**: `PLAN-v0.81.0.md`, `LINUX-NODE{,.en}.md` web sections, PRIVACY note; new Node web
  route/TCP/token tests, `NodeApiClientTests` and `NodePageTests`, localization keys in zh-CN/en.
  Total tests 1,893 (+24).

## [0.80.0] - 2026-12-22

Linux compute node L2: policy groups, priorities, reversible cgroup freeze and automatic restore
in the `mempilot` CLI. No Windows behavior changes; no visualization (deferred by the 2026-12-22
instruction).

- **cgroup read/write layer** (`CgroupV2`): `TryWriteFile`/`TryWriteLong` (null writes the literal
  `max`), reads `memory.high`, `memory.swap.max`, `cgroup.events` (populated/frozen),
  `memory.events` (high/oom/oom_kill) and `cpu.weight`; `ScopeStats` gains `memoryHighBytes`,
  `swapMaxBytes`, `cpuWeight`, `frozen`, `populated`, `oomKills` (all optional).
- **Policy** (`src/MemPilot.Node/Policy/`): `policy.json` groups (priority 1..10, optional memory
  limits, `freezable`), a pure `PolicyEngine` decision function and a `PolicyRunner` that writes
  `cgroup.freeze`, keeps the `history/policy-yyyyMMdd.jsonl` ledger, restores leftovers on start and
  unfreezes on exit. Automatic freezing is off by default.
- **Commands**: `run` gains `--group`, `--priority`, `--memory-high-mb`, `--swap-max-mb` and embeds
  the group in the unit name; `daemon` evaluates policy every tick with `--auto-freeze`,
  `--no-policy`, `--policy-dry-run`, `--restore-orphans`, a single-instance lock (`mempilotd.lock`)
  and a restore/unfreeze lifecycle; new `policy`, `freeze --group` and `unfreeze --group|--all`;
  `status` shows group/priority/frozen; `doctor` is now injectable and checks `cgroup.freeze` and
  `policy.json`.
- **Docs/tests**: `LINUX-NODE{,.en}.md` L2 sections, `PLAN-v0.80.0.md`; new Node tests for the
  policy config/engine/runner, cgroup writes and event parsing, CLI parsing (run/daemon/policy),
  `ResolvePolicy` and the doctor fake tree. Total tests 1,869 (+23).

## [0.79.0] - 2026-12-22

Linux compute node L1: a new self-contained `mempilot` CLI (cgroup v2 user-space managed scopes,
session/peak records, JSON contracts) shipped as a fifth release asset. No Windows behavior changes.

- **New project `src/MemPilot.Node` (`net10.0` console, `AssemblyName MemPilot.Node`, version 0.79.0)**:
  - `mempilot run [--project] [--label] [--memory-mb] [--sample-ms] [--json] [--pretty] -- <command>`:
    launches the command via `systemd-run --user --scope --quiet --same-dir --expand-environment=no
    --slice=mempilot.slice --unit=mempilot-<ts>-<pid>-<rand>.scope [--property=MemoryMax=...]`,
    samples `memory.current`/`memory.peak`/`memory.max`/`pids.current`/`pids.peak`/`cpu.stat` while
    it runs, passes through the child exit code and appends a `SessionRecord` line to
    `<data dir>/sessions-yyyyMMdd.jsonl`; never observed → peak fields stay `null` (never 0).
  - `mempilot status [--json]`: read-only host memory (`/proc/meminfo`) + live `mempilot.slice`
    scopes; `mempilot sessions [--json]` lists recorded sessions; `mempilot doctor [--json]` checks
    Linux/cgroup v2/delegated `memory cpu pids`/systemd user manager/`systemd-run`/data dir.
  - `mempilot daemon` (mempilotd mode): periodic slice snapshots appended to
    `<data dir>/history/scopes-yyyyMMdd.jsonl` (default 5 s, `--once` for one tick); prunes sessions
    after 30 days and scope history after 14 days. `run`/`status`/`sessions` work without the daemon.
  - Data dir: `$MEMPILOT_DATA_DIR` → `$XDG_DATA_HOME/mempilot` → `~/.local/share/mempilot`.
    JSON contracts documented in `docs/LINUX-NODE{,.en}.md` (schemaVersion 1, camelCase, UTC ISO-8601,
    unavailable fields null; additive-only changes).
- **Release/CI**: `.github/workflows/release.yml` cross-publishes `MemPilot-<ver>-linux-x64`
  (`dotnet publish -r linux-x64 --self-contained -p:PublishSingleFile=true`), includes it in
  `SHA256SUMS.txt` and `gh release create`; `tools/verify-release.ps1` requires all five assets;
  version check validates the Node csproj version (ELF has no PE VersionInfo); `ci.yml` builds the
  Node project with `-warnaserror`; `tools/check-version-identity.ps1` checks App/Node csproj
  version parity; new `tools/publish-linux-node.ps1` for local cross-publish; `DistributionTests`
  guards the 5-asset consistency; `ps51-smoke.ps1` covers the new script.
- **Docs/tests**: new `docs/LINUX-NODE.md` + `.en.md`; README/README-zh download tables list the
  Linux asset; `docs/PLAN-v0.79.0.md`; ROADMAP/RELEASE-READINESS/CONTRIBUTING updated; 27 new Node
  unit tests (cgroup parser, systemd-run args, session store/prune/daemon snapshot, CLI parsing,
  status fake-tree). Total tests 1,846.

## [0.78.0] - 2026-12-22

Body cleanup ("finish the core"): v0.77 leftovers, the hidden-pages settings toggle (issue #11), the
first audit-log i18n slice (issue #9), DailyJsonl/SelfCostRecorder tests (issue #10), atomic export
plus an optional scheduled refresh task for the external project manifest (retro B7), and a
dependency maintenance batch. `projects --json`, `/api/*`, `--metrics` and persisted file formats
are unchanged (audit entries only gain optional `code`/`args`); no new disposal actions.

- **v0.77 fixes (App/Core)**: `NetworkHistory.FormatRangeLabels(first, last)` renders same-day
  ranges as `HH:mm` and cross-day ranges as `MM-dd HH:mm` (`--` for null, invariant culture) —
  fixes the real `01:19–01:19` cross-midnight summary; `Network_TrendNote` (en/zh) now states the
  retransmit rate is delta-based (`Retrans/SegSent`) and can exceed 100% during bursts.
- **Hidden pages toggle (#11)**: `AppConfig.ShowHiddenPages` (default `false`); the three
  hardcoded `Visibility="Collapsed"` tabs (Operation audit / Feedback / Modes) are gone.
  `MainWindow.ApplyHiddenPages(bool)` runs at startup and when the new Settings checkbox
  `SetShowHiddenPages` changes (falls back to Home if the current tab is being hidden); Settings
  keys `Settings_ShowHiddenPages` (en/zh). Capabilities stay reachable (mode-profile editors,
  feedback undo); `UiStructureTests` guards no hardcoded `Collapsed` and a `ConfigSemanticsTests`
  reference. `Settings_LanguageHint` (en/zh) now reflects that template-backed decision/audit
  records render in the chosen language while legacy/free-form text stays Chinese.
- **DailyJsonl / SelfCostRecorder tests (#10)**: new `DailyJsonlTests` (PathFor, Append with
  directory creation and generic serialization, ReadRecent across days with bad-line/null
  skipping and missing-dir empty, Prune strictly older than cutoff and prefix/filename filters);
  extended `SelfCostRecorderTests` (File write + preload of `Latest()`/`Recent()` new→old,
  P50/P95/Max and zero-sample defaults, positive-only failure deltas cleared on flush, same-minute
  Heartbeat does not duplicate, constructor retention pruning).
- **Audit log i18n, first slice (#9)**: `AuditEntry` gains optional `Code`/`Args`; new
  `AuditText` mirrors `DecisionText` (`Audit_<code>` keys, render in current language, fall back to
  `Result` for legacy/unmigrated entries). `AuditResultConverter` renders the Result column in the
  Decisions-page audit expander and the hidden audit page; `audit export` JSON/markdown use
  `AuditText.Render`. Migrated write points: `session.baseline`, `mode.switch` (with args), and
  CleanupEngine stable results `cleanup.l1_trim` / `cleanup.l2_suspend` / `cleanup.l3_close` /
  `cleanup.l4_kill` (variable/exception texts keep the `Result` fallback); new `Audit_*` en/zh
  templates; `DecisionCodeCoverageTests` skips `AuditEntry` codes; new `AuditTextTests`.
- **External project manifest auto-refresh (retro B7)**: `tools/wharf-projects-export.py` writes
  atomically (same-directory temp file + `os.replace` with brief retries); new
  `tools/wharf-projects-export-task.ps1` (ASCII, PowerShell 5.1 compatible, covered by
  `ps51-smoke.ps1`) registers the per-user `MemPilot-WharfProjectsExport` scheduled task
  (`-Action install|uninstall|status`, `-IntervalHours` default 4, `-OutputPath`, `-PythonExe`
  auto-detected; no window, no admin). PROJECT-SOURCE (zh/en), CONTRIBUTING, README (en/zh) updated.
- **Dependencies**: GitHub Actions bumps merged — `actions/checkout` v4→v7,
  `actions/setup-dotnet` v4→v6, `actions/upload-artifact` v4→v7 (main CI green with all three).
  NuGet maintenance batch: `Microsoft.NET.Test.Sdk` 17.8.0→18.13.0, `xunit` 2.5.3→2.9.3,
  `xunit.runner.visualstudio` 2.5.3→4.0.2, `coverlet.collector` 6.0.0→10.1.1,
  `System.Diagnostics.EventLog` 9.0.0→11.0.1; all three `packages.lock.json` regenerated and
  `--locked-mode` restore verified; coverage run confirms Core line-rate 78.2% (gate 60%).
  Dependabot PRs #7/#13/#14/#15/#16 closed as handled together.
- **Tests**: 1,818 passing (was 1,794); `dotnet build ... -c Release -warnaserror` 0 warnings.

## [0.77.0] - 2026-12-22

Network visibility: the Network page gains a 24h trend over existing history files, structured
incident events and a live per-object connection attribution table, plus four retro front-fixes.
`projects --json`, `/api/*`, `--metrics` and persisted file formats are unchanged; no new
persisted fields and no new disposal actions.

- **`NetworkConnections` (Core)**: IPv4 TCP (all states) + UDP endpoint snapshot with PID and
  local/remote endpoints; fail-soft, no file IO, no elevation. `NetworkHealthSampler.SampleTables`
  now aggregates from this single enumeration (same counts, no duplicated P/Invoke parsing).
- **`ConnectionAttribution` (Core, pure)**: attributes connections to the same objects as the
  unified occupancy ledger (projects first, then app families; one PID belongs to one row).
  Unmatched PIDs aggregate into an `unattributed` row — never guessed. Counts TCP connections
  (with established subset) and UDP endpoints; no traffic-byte claim.
- **`NetworkHistory` (Core, read-only)**: `ReadWindow(dataDir, window, now)` reads existing
  `history/net-*.jsonl` across day boundaries (bad lines skipped, injectable clock) and
  `Summarize(frames)` yields sample count, range, peak TCP/UDP ports, peak retransmit rate,
  gateway RTT average and timeout count — `GwRttMs = -1` is excluded from the average.
- **Network page (App)**: the existing live metrics card is joined by (a) a **24h trend** card
  with TCP/UDP port lines, a retransmit-rate line and a summary; (b) **connections by object
  (live)** with a summary line and project/app/unattributed rows; (c) structured **incident
  events** from the decision log (`Kind=NetIncident`, latest 20) above the captured-file list.
  While the Network tab is active, live metrics and attribution refresh on every engine tick;
  the 24h read happens on tab activation / refresh button (background read, points replaced
  wholesale, never `Clear()`-ed). Read-only; the live snapshot is never persisted.
- **Retro front-fixes (2026-12-22)**: `RefreshExternalProjects()` moved before the UI rebuild so
  the first tick's occupancy ledger already includes project rows (source-order guard added);
  ROADMAP fact baseline refreshed (zh/en) with a DocsGuard test tying it to the newest manifest
  directory; CONTRIBUTING gains a "Generating identity data" section and an installed-exe L4
  smoke item; README / PROJECT-SOURCE mention `tools/sync-dg-whitelist.py` maintenance.
- **Tests**: `NetworkConnectionsTests`, `ConnectionAttributionTests`, `NetworkHistoryTests`;
  guards in `TabRebuildPolicyTests` and `DocsGuardTests`; new en/zh-CN `Network_*` keys.

## [0.76.0] - 2026-12-21

Unified occupancy ledger: the home page's "Who is using memory" card now groups processes into
wharf projects and mainstream app families, expandable down to processes and with a
double-confirmed force-kill. `projects --json`, `/api/*` and `--metrics` contracts are unchanged.

- **App identity catalogue (`AppIdentityCatalog`, Core, pure)**: reuses `MultiProcessApps` and a
  read-only copy of download-guard's `VerifiedWhitelist` (44 entries: Id/Names/Signers/VerifiedOn/
  ReviewDue only; generated by `tools/sync-dg-whitelist.py`). Match order: (1) multi-process app
  family as the canonical family key (WeChat.exe / Weixin.exe / WeChatAppEx.exe → `weixin`);
  (2) download-guard alias lookup; (3) signer/publisher fallback only when the signer maps to
  exactly one entry **and** that entry is not a multi-process family (generic vendor signers such
  as Microsoft / Tencent / Google are not guessed from signature alone — without this guard every
  Microsoft-signed process in the smoke run was attributed to VS Code). Expired entries never
  match; unknown process names return null.
- **Unified occupancy ledger (`OccupancyLedger`, Core, pure)**: attributed external-project
  processes win first (reusing `ExternalProjectLedger.Observe`: unit → path → cmdline → port →
  tree), then remaining processes are grouped by app family, and everything else is left out (no
  guessing). One PID appears in one row only. Each row carries working set, commit, GPU, CPU,
  process count and attributed process details (name / PID / working set / GPU / CPU / basis;
  the UI lists up to 60).
- **Kill planning generalized (`KillPlan`, Core, pure)**: takes `KillCandidate(PID, name, basis,
  start time UTC, live ProcessInfo)`; PID de-dup, ±2 s start-time identity check, then
  `DisposalGuard.Check(..., L4Kill, guard)`; `ProjectKillPlan` stays as a compatibility facade.
- **Home page card**: "Who is using memory (projects & apps)" — rows with an expand toggle, kind
  chip (project/app), process count, working set / VRAM / CPU, a memory bar and "End all"; the
  expanded panel lists attributed processes with their basis; summary line plus an empty-state
  hint. Row objects are updated in place, so the per-second refresh no longer swaps the object
  between mouse-down and mouse-up (which made buttons silently miss clicks) and expanded rows
  survive refreshes.
- **One-click force-kill**: same L4 path as v0.75.0 — preview (killable names/PIDs/basis and
  skipped reasons) → two confirmation dialogs → per-process `CleanupEngine.Execute(L4ForceKill)`
  (DisposalGuard + `OpenVerified(pid, startTime)` + audit / Windows event log / relaunchable
  record) → `OccupancyKill` decision log (`occupancy.kill`) → refresh. `ManualOverride=true` only
  bypasses preference rejects; hard invariants are still skipped and listed with reasons.
- **Tooling**: `tools/sync-dg-whitelist.py` (read-only parse of download-guard's
  `VerifiedWhitelist.cs` → `AppIdentityCatalog.Generated.cs`; `--check` reports drift) with
  `tools/tests/test_sync_dg_whitelist.py`.
- **Tests**: `AppIdentityCatalogTests`, `OccupancyLedgerTests`, `KillPlanTests`.

## [0.75.0] - 2026-12-21

Project observation gains its first explicit disposal action: force-kill a project's attributed
processes (L4), plus a parallel read-only Linux cgroup v2 spike. `projects --json`, `/api/*` and
`--metrics` contracts are unchanged.

- **Attribution identity**: `ExternalProjectProcess.StartTimeUtc` (UTC; `null` when unreadable)
  captured during observation for PID-reuse verification before killing; not mapped in the CLI
  JSON DTO (field set guard still passes).
- **Kill planning (`ProjectKillPlan`, Core, pure)**: matches observed attributed processes to the
  live snapshot by PID + start time (±2 s; missing/mismatch → skipped), then runs each through
  `DisposalGuard.Check(..., L4Kill, guard)`; returns killable vs skipped (with stable
  `DisposalReject` reason + detail). Deduplicates PIDs; never mutates processes.
- **Project page action**: the attributed-processes header in the project detail panel gains
  "Force-kill project processes (L4, confirm)" (shown only when the selected project has
  attributed processes). Flow: preview (killable count + names/PIDs/basis + skipped count and
  reasons) → first warning confirm → second final confirm → per-process
  `CleanupEngine.Execute(L4ForceKill)` (existing DisposalGuard + `OpenVerified(pid,startTime)`
  TOCTOU + audit/Windows event log + relaunchable `DisposalRecord`) → `ReloadAudit` +
  project row refresh + status summary. `ManualOverride=true` only bypasses preference rejects;
  hard invariants (self, lease caller subtree, protected/system/service, Unknown/AI/game/
  container categories, foreground, audio) still reject and are listed as skipped.
- **Decision log**: new `ProjectKill` important kind with code `project.kill` and en/zh
  `Decision_project_kill` template; `DecisionLog.ImportantKinds` includes it.
- **Wording**: project page `Projects_Note` / `Projects_DetailHint` no longer claim absolute
  read-only; they state no lease is requested and the only disposal is the explicit confirmed
  force-kill.
- **Parallel Linux spike (docs only)**: `docs/spike-linux-cgroup-2026-12-21.md` records
  read-only findings on `compute-160`: Ubuntu 24.04.5 / kernel 7.0.0-44 / 24 CPU / 62 GiB,
  AMD RX 7900 XTX + `rocm-smi`, cgroup v2 with `cpu memory pids` delegated to the user manager,
  `systemd-run --user --scope --property=MemoryMax=...` works without root, no passwordless
  sudo, `cgroup.freeze` present in delegated slices; verdict: opt-in user-space managed scopes
  (`mempilotd` + `mempilot run`) are feasible; root-level interception is out of scope. No
  runtime changes to the main repo.
- **Tests**: 1751/1751 (+9: `ProjectKillPlanTests` 8, ledger `StartTimeUtc` 1); App
  `-warnaserror` 0 warnings; `projects --json` field set identical to 0.74.

## [0.74.0] - 2026-12-21

Project observation phase 2: cross-project 24h overview and alert convergence. Still read-only;
`projects --json`, `/api/*` and `--metrics` contracts are unchanged.

- **Cross-project overview (Core)**: new pure `ProjectOverview.Build` aggregates
  `ProjectHistorySample` into per-sample totals (`TotalWorkingSetBytes`, `RunningCount`, `OverCount`),
  peak/average/latest totals, over-budget entry count, and per-project summaries
  (peak/avg/last/samples/over-samples; unavailable values stay `null`).
- **Projects page**: top summary card shows a 24h managed-working-set line (frozen point set,
  ≥2 samples) with text `current · peak · samples · over entries`.
- **History page**: new "Project usage (24h)" card with total working-set chart, summary and a
  per-project table (avg / peak / latest / over-samples vs samples); source is the existing
  5-minute `history/projects-*.jsonl` (running projects only, no process names/paths/cmdlines).
- **Alert convergence**: `ProjectAlertPolicy` now alerts **once per over-budget episode** and
  re-arms only after the project returns to non-over (no more 30-minute repeats for chronically
  over-budget projects).
- **Quiet hours**: new config `ProjectAlertsQuietHoursEnabled` (default off),
  `ProjectAlertsQuietStart`/`End` (default `22:00`/`08:00`). Pure `ProjectQuietHours` parses
  `H:mm`/`HH:mm`, handles overnight windows left-closed/right-open, invalid/equal endpoints are
  fail-open. During quiet hours over-budget events are not emitted and are deferred to the first
  observation after quiet ends (state tracking/clearing continues). Settings → Project observation
  adds checkbox + start/end fields; invalid values are ignored on save.
- **Docs/strings**: new en/zh keys; `NOTIFICATION-POLICY.md`, `PROJECT-SOURCE.md/.en.md`,
  README/README-zh, ROADMAP, PLAN-v0.74.0 updated; tests 1742/1742 (+25):
  `ProjectOverviewTests` (6), `ProjectQuietHoursTests` (16 cases), `ProjectAlertPolicyTests`
  updated (+3 net).

## [0.73.0] - 2026-12-21

Project usage history & trends, project detail panel and over-budget alerts. Read-only
observation; no disposal/protection behaviour changes. `projects --json`, `/api/*` and
`--metrics` contracts are unchanged (wharf W1 can keep reading the same output).

- **Project history (`ProjectHistoryRecorder`, Core)**: one sample every 5 minutes written to
  `history/projects-YYYYMMDD.jsonl` (local-day files, retention follows `UsageRetentionDays`,
  default 30 days). Only **running** projects are recorded (`id`, rating, working set, GPU,
  CPU, process count; unavailable values are `null`). No process names, paths or command lines.
  Throttle baseline is restored from the newest sample after a restart; write failures are
  recorded to `diag.log` and never break observation. New setting `ProjectHistoryEnabled`
  (Settings → Project observation, default on).
- **Attribution detail**: `ExternalProjectObservation.Processes` lists each attributed process
  (pid, name, working set, private bytes, GPU, CPU, basis) by descending working set; the CLI
  JSON DTO does not map it, so `MemPilot.exe projects --json` keeps its exact field set
  (guarded by `ProjectsCliTests`).
- **Over-budget alerts**: new pure state machine `ProjectAlertPolicy` (fires only after a
  project stays `over` for ≥60 s; same project re-alerts at most every 30 min; returns to
  non-over → re-armed). `NotifyKind.ProjectBudget` is balloon-only in `NotificationPolicy`
  (never the home banner); events write a `ProjectBudget` decision log entry
  (`Code=project.over_budget`) and, when `ProjectAlertsEnabled` (default on) and `ShowAlerts`
  are on, raise a tray balloon. New setting `ProjectAlertsEnabled`.
- **Projects page (visualization)**: master-detail layout. Left list cards add a 24h memory
  sparkline + peak text (budget ratio when budgeted, bytes otherwise). Right detail panel shows
  the selected project's current usage/budget/lease, a 24h trend chart with a 100% budget line
  (when budgeted), 24h peak/avg/sample summary, the last five rating changes, and the
  attributed-process list (name, PID, working set, GPU, CPU, basis; at most 50 rows). Selection
  is preserved across the bulk row replacement.
- **Settings**: "Project observation" gains two checkboxes: record project usage history and
  tray alert on sustained over-budget.
- **Docs/guards**: `ARCHITECTURE.md` data layout and `DATA-DICTIONARY.md` include
  `history/projects-*.jsonl` (privacy: no process names/paths/command lines);
  `NOTIFICATION-POLICY.md` registers the project over-budget balloon (60 s confirm, 30 min
  cooldown, balloon only); `PROJECT-SOURCE.md` / `.en.md` describe history, detail and alerts;
  README/README-zh updated; `DocsGuardTests` covers `projects-*.jsonl`.
- **Tests**: 1717/1717 (+16): `ProjectHistoryTests`, `ProjectAlertPolicyTests`, plus
  extensions in `ExternalProjectLedgerTests`, `NotificationPolicyTests`, `ProjectsCliTests`.

## [0.72.0] - 2026-12-21

Project identity & project-aware leases + hardening from the 2026-12-21 retrospective
(`docs/retro-2026-12-21.md`). No disposal/protection behaviour changes.

- **Release-chain hardening** (`tools/publish-release.ps1`): accepts `X.Y.Z` or `vX.Y.Z`
  (normalised to `vX.Y.Z`; approval version compared after stripping the leading `v`, so
  either shape matches without silent drift); `git push` for main and tag retries up to
  3 times (5 s / 15 s backoff) — the 2026-12-20 run lost 85.8 s and an approval to a transient
  proxy TLS EOF. Guards in `ReleaseGateTests`; `check-version-identity.ps1` now rejects a
  leftover `## [Unreleased]` section once the latest tag equals the csproj version.
- **Docs/guard drift closure**: `DocsGuardTests` checks RELEASE-READINESS titles match the
  csproj version and extends the ARCHITECTURE data-layout guard to `external-projects.json`,
  `projects.json`, `startup-actions.json`; `docs/ARCHITECTURE.md` data layout updated;
  `CONTRIBUTING.md` release checklist expanded (v prefix, failed jobs consume approvals,
  `wharf version complete`, failure trail, no `[Unreleased]`, visual check for new GUI pages).
- **Project identity unification**: new `ExternalProjectStore` (mtime-cached manifest, case-insensitive
  `FindById`, `CanonicalizeProject`, `IsStale`). `LeaseApiService` accepts an optional project
  canonicalizer: `POST /api/lease` and `POST /api/plan` canonicalise `project` to the manifest
  `Id` when it matches (unknown strings stay free-form for compatibility); `/api/status`
  `capabilities` gains `"lease.project-canonical"` when wired. The Projects page uses the same store.
- **Project-aware lease CLI**: `mempilot lease run --project <id> -- <cmd>` may omit `--gb` and
  uses the manifest project's `memoryBudgetMb / 1024` (minimum 0.5 GB); explicit `--gb` wins;
  unknown project or missing budget → exit 2 with a clear message (read-only manifest lookup).
- **Projects page**: shows active leases for each project (canonical id match): `Lease
  achieved/target GB · expires HH:mm` (multiple leases collapse to nearest expiry + count);
  source status shows a stale hint when the manifest file is older than 24 h.
- **Manifest staleness**: `ExternalProjectSource.StaleAfterHours = 24`, `FileMtimeUtc` on
  `LoadFile`; `MemPilot.exe projects --json` adds `source.stale` (`true`/`false`/`null`,
  additive field); `IsStale` pure function with boundary tests.
- **Docs**: `docs/PROJECT-SOURCE.md` updated (stale, lease binding), new `docs/PROJECT-SOURCE.en.md`;
  `docs/LEASE-API.md` gains "项目身份与项目预算（v0.72.0）"; README/README-zh mention project
  observation; MCP `mem_lease` project description updated.

## [0.71.0] - 2026-12-20

Read-only observation, rating and visualization of wharf-managed projects (first round of the
project/API-lease direction). No process is touched, no lease is requested and no protection or
disposal rule changes.

- **External project manifest (schemaVersion 1)** — `docs/PROJECT-SOURCE.md`: local JSON with
  project id/name/kind/root/budgets/local ports/unit pids. Read-only: `ExternalProjectsPath`
  setting, else `<data dir>/external-projects.json`, or `projects --source <file>`. Malformed
  or missing files return short error codes instead of crashing. `tools/wharf-projects-export.py`
  builds the manifest from `~/.wharf` (registry + project manifests + unit instance files)
  without touching wharf or the network.
- **Attribution** (`ExternalProjectLedger`): evidence order unit (pid + start time, PID-reuse
  safe) → path under root (longest root, path boundary) → command line mentioning root
  (normalised, boundary) → declared local port listening pid → process-tree inheritance. One
  process maps to at most one project; unmatched processes are not counted (no guessing).
- **Observation & rating** (`ProjectRating`): working set (main) + private bytes, per-PID GPU
  dedicated, CPU from the existing two-sample delta; unavailable values are `null`, never 0.
  Rating: `idle` (not running), `unknown` (memory observation or budget missing), `ok`,
  `high` (ratio ≥ 0.7) or `over` (ratio > 1.0), worst of memory and GPU; CPU is shown only.
- **CLI** `MemPilot.exe projects [--source <file>] [--json] [--pretty] [--sample-ms N]`:
  read-only (intercepted before the single-instance lock; no data-dir creation, no writes, no
  network); JSON excludes command lines, process paths and project roots. Exit 0 even when the
  manifest is missing (`source.ok=false`), 1 collection failure, 2 bad arguments.
- **Projects page** (new tab): source status, summary, per-project card with rating badge
  (ok/high/over/idle/unknown), memory used vs budget with a budget bar, GPU, CPU%, process
  count and attribution basis; an empty state explains how to configure the manifest.
  Settings gained "Project observation" (manifest path). New strings in en + zh-CN; other
  languages fall back to English.
- **Read-only guarantee**: `--metrics --json` schema stays v1; `/api/*` unchanged.
- **Docs**: new `docs/PROJECT-SOURCE.md`; PRIVACY / DATA-DICTIONARY (zh/en) disclose the local
  read-only manifest; ROADMAP fact baseline refreshed to 2026-12-20; CHANGELOG 0.63.0–0.67.0
  moved under v0.68.0 (they shipped there) and the 0.70.0 test count corrected to 1623; new
  `docs/retro-2026-12-20.md` and `docs/PLAN-v0.71.0.md`.

## [0.70.0] - 2026-12-19

Privacy/defaults alignment after the 2026-12-19 retrospective; full isolated suite 1623/1623,
App release build `-warnaserror` clean.

- **`/reset` localized result dialog** — `App.OnStartup` now loads the configured language
  dictionary (read-only `ConfigStore`) before console mode; the result dialog used to show the
  literal key `App_ResetDone` because `UiStrings.Resolver` was not injected yet.
- **`--minimized` startup flag** — `MemPilot.exe --minimized` (written by the installer autostart
  entry) is now parsed; `MainWindow` starts minimized-to-tray when either the flag or
  `StartMinimizedToTray` is set.
- **Online lookup off by default** — `OnlineLookupEnabled` default changed `true → false` (matches
  `PRIVACY.md`/`DATA-DICTIONARY.md`); existing explicit config values keep their value.
- **`lookups.json` privacy** — cache keys are now SHA-256 of the executable path (no raw paths on
  disk); legacy plaintext-path keys are dropped on load; cached results no longer store the
  process name (`Evidence["name"]` removed).
- **`lease-token.txt` creation tightened** — not created at startup while the lease API is
  disabled; created on demand when the API is first enabled or the token is regenerated manually.
- **Privacy docs aligned** — `PRIVACY.md` discloses default network health sampling (system
  connection/NIC stats plus one ICMP ping to the local default gateway per frame, Top process
  names, NIC name, `history/net-*.jsonl`), lists all three outbound-capable paths
  (`UpdateService`, `OnlineLookupService`, `NetworkHealthSampler.SampleGatewayAndLink`), and fixes
  the data-directory size wording; `DATA-DICTIONARY{,.en}.md` and `RELEASE-READINESS{,.en}.md`
  updated; settings `Settings_NetNote` states the ICMP gateway ping and LAN-only scope.
- **Docs** — installers size `~35 MB → ~60 MB`; lease API line reflects multiple leases with at
  most one relief at a time; `docs/README-zh.md` version header updated; `0.68.0` moved out of
  `[Unreleased]` (released 2026-12-14).

## [0.69.0] - 2026-12-16

Execution-manual implementation (A01–A06 local code/tests/docs; A07–A10 validation templates).
Full isolated suite 1602/1602; App release build `-warnaserror` clean.

- **A01 recovery ownership** — `SuspendRecord` gains `RestoreStartedUtc`, `OriginalResumeAtUtc` and
  `PendingReason`; `ClaimExpired` persists claim and `MarkRestoreStarted` persists action start
  separately, so an interruption before the action lets a new instance take over, while an
  interruption after the action becomes a visible `pending-verify` item (no blind replay).
  Unreadable identity is retried with a bound and then becomes a visible todo instead of being
  cleared; save failures keep the old record and block new actions.
- **A02 temporary-action boundary** — batch trim paths no longer implicitly write EcoQoS or memory
  priority (right-click manual entries stay user-controlled); L1 trim uses
  `max(300s, configured MinProcessAgeSeconds)` and the configured whitelist; `TrimWorkingSets`
  reuses one verified `(pid, startTime)` handle per process and counts attempted / trimmed /
  failed / skipped / read-failed separately with signed net change in audit.
- **A03 ownership and protection** — new `LeaseProtection` union projection validates root identity
  `(pid, startTime)`, reports `verified-root` / `unverified-root` / `root-exited` / `pid-reused` /
  `no-root`; rootless auto sessions observe only (no relief, never match by project name); project
  accounts use stable root-identity keys, separate request priorities from user preference, and
  `/api/plan` + lease responses expose anonymous protection basis.
- **A04 read-only preflight** — new `MemPilot.exe preflight [--ram-gib N] [--commit-gib N]
  [--vram-gib N] [--json]`: pure assessment + reused Metrics sampling, zero actions, zero file
  writes, unknown kept as `null`, multi-GPU not summed, exit 0 only means the check completed.
  `lease run` now reports child exit / lease release / restore integrity independently with exit
  codes 5/6 and a machine-readable result line; LEASE-API semantics and MCP description updated.
- **A05 first run and demo** — both READMEs lead with the read-only preflight sample and command,
  mark the unsigned status and keep hard/--stress in the advanced section; `tools/lease-demo.py`
  always attempts release after allocation OOM and separates business failure from cleanup failure;
  three synthetic reproducible samples under `docs/samples/` with fixture tests; community task
  drafts prepared (not posted).
- **A06 trusted delivery** — new `MemPilot.exe report export` redacted allow-listed export with
  preview/confirm/cancel and failure handling (no process names, paths, command lines, tokens,
  free text or customer material); data dictionary, release-readiness admission checklist,
  privacy reset wording corrected, Issue template updated for redaction.
- **Installer uninstall UX** — replaced the ambiguous uninstall Yes/No prompt with an explicit
  default-off checkbox ("also delete user data") on a small uninstall form; silent uninstalls
  (including version upgrades) skip the form and keep data. Verified by ISCC compile; temporary
  standard-account install/reinstall/upgrade/rollback/uninstall run completed (program removed,
  user data retained; versions 0.59.0 -> 0.68.0 -> 0.59.0).
- **A07–A10 materials** — `docs/validation/`: trial recruitment/host script/blank tables,
  performance measurement table, team baseline/retest/pilot tables and decision template, all
  synthetic examples marked and pending external input.

## [0.68.0] - 2026-12-14

Protect first, execute second, explain outcomes.
Remediation of the 2026-12-14 review (Q01-Q12). Every fix landed with an acceptance
test that was red before the change; full suite 1548/1548.

This release also shipped the v0.63.0–v0.67.0 working milestones (gate and release-chain
closure, mutation gate, PowerShell 5.1 contract, version identity, CLI zero side effects).
They were never released or tagged separately; their subsections follow below (moved out
of `[Unreleased]` on 2026-12-20 so the changelog matches the published history).

- **Q01/T02** priority-yield card is read-only: it rendered `Take(4)` while confirm
  iterated every suggestion with `manualOverride: true`. The button is gone;
  `ConfirmPriorityRelief` records `priority.paused` and touches nothing.
- **Q02/T03** lease protection is a union: `LeaseManager.ActiveRequesterPids` returns
  every active/reserving requester root; `ResidentEngine.LeaseRequesterPids` replaces
  the single-PID projection. Auto leases (RequesterPid=0) map through their declared
  project tree; MCP release/renew without an id refuses ambiguity.
- **Q03/T04** hard-lease preview and execution share one eligibility context:
  `PickSuspendCandidates` uses `DisposalGuard.Check(L2Suspend)` with
  game/AI/today-active/growth/min-age/whitelist, so preview no longer promises
  processes the execution gateway would reject.
- **Q04/T05** suspend records survive interruption: `SuspendRecord.State`
  (intent / suspended / restore-claimed / pending-verify), `AddIntent` before the
  action, `ClaimExpired` without deleting, `Complete` only on a confirmed final
  state; "temporarily unreadable" is no longer treated as "exited".
- **Q05/T07** update honesty: the 8 s startup delay re-reads the switch before
  requesting; `/reset` reports per-file results instead of a blanket success;
  README/UPDATE/PRIVACY/ROADMAP now match the actual default (checks on, can be off).
- **Q06/T08** corpus claims: the denominator is reviewed *red* samples, not every
  labelled row; `corpus stats` and `fit-junk-thresholds.py` share z=1.959964 and
  print the denominator; 400 non-red negatives can no longer reach the 1% gate.
- **Q07/T09** floor-trim outcomes keep direction: signed delta plus before/after MiB
  replace the `Math.Max(0, ...)` truncation; the critical-during-game "executed" log
  is written only after cooldown and empty-set checks; tray skip vs 20 s timeout have
  distinct decision codes.
- **Q08/T10** self-cost sampling refreshes the process object; historical
  `history/self-*.jsonl` before v0.68.0 is a documented measurement break.
- **Q09/T11** release identity before publication: `check-version-identity.ps1
  -Candidate` runs before `git tag`; `release.yml` verifies the embedded
  `FileVersion` of portable, single-file and installer artifacts before
  `gh release create`.
- **Q10/T12** mutation gate distinguishes "not run / tool failed / expected
  assertion red": control group first, TRX-based attribution, restore hash check;
  zero `-Changed` matches print `mutation-coverage: skipped (NOT verified)`.
- **Q12/T14** startup entries are reversible: the first original value is never
  overwritten on re-disable; restore re-reads the registry value, returns
  `Conflict` on external edits and `RestorePendingSync` when the ledger cannot be
  cleared.
- T06 (restricted confirm card) and T13 (user experiment) stay deferred until real
  demand and T03/T04/T05 acceptance are complete.

### 0.63.0 - a gate that cannot stop a release is not a gate
- `tools/check-ci-status.ps1`: read-only CI gate. Refuses a red, missing or still-running
  CI run (`-Wait` polls until it completes). Verified against a known red commit
  (`08aad19` -> exit 1) and a known green one (`704b64b` -> exit 0).
- `release.yml` runs the gate before anything else, so even a direct
  `workflow_dispatch` cannot bypass it; it also verifies the four release assets after
  upload instead of trusting `gh release create`.
- `publish-release.ps1` now pushes main, waits for green CI, then tags and dispatches;
  after dispatch it waits for the release and runs `verify-release.ps1`.
- The coverage gate no longer fails open: a missing cobertura file or a missing
  `MemPilot.Core` entry is a failure, not a warning.
- CI builds with `-p:SkipLocalSign=true`: runners have no local self-signed certificate,
  so `-warnaserror` now only covers code warnings. Published artifacts are still signed
  by `signtool` in `release.yml` when `SIGN_ENABLED` is set.
- `CODE-SIGNING-POLICY.md` now documents `SIGN_ENABLED` + PFX secrets (what
  `release.yml` actually uses) instead of the never-implemented `SIGNPATH_ENABLED`.
- Six structural guards in `ReleaseGateTests.cs`; each was verified red by temporarily
  reverting the guarded wiring (6/6 failed), then restored byte-identically (sha256).

### 0.64.0 - guards must be proven to go red
- `tools/mutation-registry.json` is now the single registry (9 mutations, one per guard
  category) shared by `mutation-check.ps1` and the completeness guard, instead of three
  hardcoded hashtables.
- `mutation-check.ps1` gains `-Changed` (only mutations for files changed in HEAD^..HEAD,
  capped by `-Max`), `-List`, and refuses dirty target files only. All 9 mutations were
  run end-to-end: 9/9 `killed`.
- CI runs the mutation gate: `-Changed` on push (checkout now uses `fetch-depth: 2`),
  full registry on `workflow_dispatch`.
- `docs/GUARD-GUIDE.md`: the four false-green/false-red anti-patterns actually hit in this
  window (file-level Contains, window assertions, testing internals instead of the real
  path, guards matching old code in comments) with counter-examples.
- `MutationRegistryTests.cs`: every entry has all fields and a unique name, every anchor
  exists exactly once in its file, every category is covered, every filter names an
  existing test type.

### 0.65.0 - the release chain runs on PowerShell 5.1, so test it there
- `tools/ps51-smoke.ps1`: encoding rule (no BOM => ASCII only), 0 parser errors and safe
  smoke runs with asserted exit codes. CI now runs it with `shell: powershell` (5.1)
  instead of the pwsh-only syntax gate.
- The smoke immediately found a real latent bug in `check-ci-status.ps1`: under PS 5.1,
  `git rev-parse ... 2>$null` still terminates when git writes to stderr and
  `$ErrorActionPreference='Stop'`. Fixed by relaxing the preference around the call and
  reading `$LASTEXITCODE` (the same class as `15598df`).
- `mutation-check.ps1`: explicit `exit 2` paths used `Write-Error`, which terminates first
  under `Stop`, so the documented exit code was unreachable. Now `Write-Output` + `exit 2`.
- `sign.ps1 -Check`: 0 = certificate available, 3 = no certificate; signing failures
  still exit 1.
- `ScriptErrorFlowTests`: every `2>&1` call must sit next to an explicit
  `$ErrorActionPreference = 'Continue'`; verified red by removing it, then restored identical.

### 0.66.0 - a version number meant two things at once
- `docs/VERSIONING.md`: separates a working milestone (`PLAN-v0.45.0.md`, `### 0.63.0`)
  from a release version (tag, GitHub Release, manifest). Tags only mark releases.
- `tools/check-version-identity.ps1` (read-only): csproj version is in CHANGELOG, every shipped CHANGELOG
  version has a tag unless marked `(not released separately)`, csproj is not behind the
  latest tag, manifests do not claim a future version; `-RequireRelease` also requires
  csproj == latest tag and an existing GitHub release.
- Four CHANGELOG sections had no tag at all (0.28.0, 0.29.1, 0.40.0, 0.49.0) and are now
  marked `(not released separately)` - the project has 12 untagged version numbers in the
  v0.45-v0.58 range alone.
- Wired into the wharf `default`/`test` chains and into `publish-release.ps1` after
  `verify-release.ps1`.
- `tools/check-winget-manifest.ps1`: downloads the published asset and compares the
  manifest `InstallerSha256`, `SHA256SUMS.txt` and the real file hash; `winget.yml` runs
  it when a local manifest for that version exists.

### 0.67.0 - close the gaps the retro could not close
- `MemPilotPaths` honours `MEMPILOT_DATA_DIR`. The old CLI zero-side-effect test
  redirected `APPDATA`, but Windows `GetFolderPath(ApplicationData)` uses
  SHGetKnownFolderPath and ignores that variable - the test was asserting a directory
  the product never uses.
- `ConfigStore(..., readOnly: true)`: `--metrics` was writing `config.json` even though
  its comment said "in memory only, never on disk". Read-only mode still applies
  migrations in memory but never saves. `audit export` and `corpus stats` resolve the
  data directory read-only. `ResolveDataDirReadOnly` now treats `MEMPILOT_DATA_DIR` as
  authoritative even when it does not exist, `FeedbackStore` no longer creates the
  directory in its constructor, and `EvidenceCorpusStore` gained a read-only mode.
- `CliZeroSideEffectTests` now covers `--mcp`, `corpus stats`, `audit export` and
  `lease run`, asserts that read-only entries do not create the data directory, and
  hashes a seeded legacy `junk-rules.json` before/after `--version` (verified red by
  reverting the read-only fix).
- `tools/suspend-pairing.ps1` no longer crashes on PS 5.1 (`List + List`) and reads the
  audit log as UTF-8; the current audit has no suspend records (`paired=0 unpaired=0`).
- ROADMAP open questions updated with evidence: `check-runtime.ps1` encoding resolved;
  audit.json disappearance and game disconnects still need real-machine data; suspend
  counts lack evidence; the signing decision is recorded.
- `docs/REVIEW-TEMPLATE.md` (evidence-first retro template) and CONTRIBUTING rules
  (one commit per push, never release on red CI, post-release checks).

## [0.62.0] — project resource ledger (0.60–0.62) (not released separately)

### 0.60.0 - multiple leases with priority
- `LeaseManager` is a ledger keyed by lease id instead of a single slot. Relief still
  runs one at a time, so a `409` now means "another relief is in progress", not
  "a lease already exists". Multiple leases do not stack guarantees: each returns the
  measured amount achieved and total available memory is shared.
- `LeaseRequest`/`LeaseInfo` gain `priority` (0–100, default 50), `project` and
  `preemptible`. Priority only affects listing and "who should yield" suggestions.
- New `GET /api/leases`; `/api/status` gains a `leases` array while keeping
  `lease`/`leaseActive` for old clients (`lease` is the highest priority, not necessarily yours).
- MCP `mem_lease` and `mempilot lease run` gain `priority`/`project`. Release/renew
  without an id now only acts on a lease held by your own `requester`.
- `SuspendRecord.LeaseId` records which lease suspended a process (old records: null).
- Automatic AI reservation is now a low-priority, preemptible lease that coexists
  with manual leases instead of being pushed out.

### 0.61.0 - project ledger
- New `ProjectGrouper` + `ProjectCatalogService`: groups processes into projects by
  declared lease project, manual marking, then install location / process tree, with an
  explainable evidence grade per project. Ungrouped processes still appear as
  single-process projects instead of disappearing.
- Per-project observed memory, GPU and CPU. GPU/CPU are observed only and never
  allocated (`allocatable` is always false), because VRAM cannot be compressed and
  CPU cannot be reserved.
- User preferences (priority overrides, manual groups, dismissals) persist in
  `projects.json`; the per-tick snapshot stays in memory.

### 0.62.0 - priority shortfall: notify, then confirm
- `PriorityAdvisor` (pure function) suggests lower-priority projects that could yield,
  and only after every candidate process passes `DisposalGuard` at L2.
- Game or AI generation active → notify only. GPU shortfall → kill-only suggestion
  (VRAM is only freed by ending processes). CPU shortfall → notify only.
- Non-modal confirmation card. Confirmed suspends are owned by `priority`, recorded with
  an expiry, and auto-resume after 2 hours. Ending processes stays a separate, explicit
  double confirmation.

## [0.59.0] — make the product usable, not just correct

Five stages (0.55–0.59) after the 2026-12-09 retrospective and four fresh
explorations. Distribution and signing are deliberately deferred.

### 0.55.0 - update flow you can actually watch
- Downloads report progress, can be cancelled, and return a structured
  `UpdateDownloadResult` instead of `null`. Any failure deletes the partial file
  and records `Diag` (the old comment claimed this but the catch did not).
- Settings page: progress bar, cancel, reason-specific failure text, release notes.
  "Preparing to replace" now appears only after verification.
- The tray balloon is clickable (`NIN_BALLOONUSERCLICK`) and opens the update
  section; the tray menu gained "Check for updates".
- `UpdateCheckEnabled` is on by default (user decision 2026-12-11). The checkbox
  saves immediately, and a manual check no longer postpones the next automatic one.

### 0.56.0 - startup cleanup you can evaluate
- `audit export` reads single-line JSON arrays (the hot-file format). It used to
  export zero decisions and say nothing.
- `StartupJunkShadowReport` summarises would-be tiers, safety-gate refusals and
  target names; `StartupJunk` is now an important decision kind.
- `StartupJunkPolicy.ExecutableActions`: shadow mode is always empty, Kill is
  excluded until explicitly allowed, L2 is never automatic. Kill is off by default.

### 0.57.0 - lease API: the promises and the edge cases
- Structured `relief` (purged / trimmed / excluded / denied / suspended / before / after)
  next to the existing localised `details`.
- Plan and execute now share the same inputs (game, AI, growth hysteresis, today-active,
  min age), so `wouldSuspend` no longer disagrees with what would really happen.
- Auto leases reconcile with the real ledger before claiming a lease; 409 always
  carries a holder (including a `reserving` one) and auto reservations can yield.
- Per-request 15 s limit, 32-connection cap, explicit 411 for chunked bodies, and
  `reservation_lost` restores what this relief had suspended.

### 0.58.0 - calibration you can run
- Corpus entries carry the rules version and a rule-set fingerprint; rotated files
  are read back.
- Only red verdicts rejected by the user count as false positives; confirmed true
  positives and false negatives are separate labels, and "cleanable" is recorded.
- Sampling is stratified around the threshold band (30-60).
- `tools/fit-junk-thresholds.py` prints an FP/TP/Wilson table and refuses to adopt a
  threshold below 400 labels. On the current corpus (392 entries, none reviewed) it
  says so honestly.

### 0.59.0 - one notification story
- `NotifyKind` now registers update / network / startup cleanup / lease / mode
  switch / WSL events; `Rank` uses an explicit table with a coverage guard.
- The 30-minute cooldown is a testable `NotificationCooldown`.
- `NOTIFICATION-POLICY.md` gets a dated correction block: five factual errors fixed
  (five balloon rows, HabitHint is 24 h global, CommitWatch/HabitHint do notify when
  the master switch is on, only AI session calls `Decide`), new events recorded, and
  the full "deliberately bypasses the master switch" list.

### Tests
1461 tests (1451 at the start of this work). Every new guard was checked by
reverting the old code; two source-text guards also had to be narrowed after they
went red for the wrong reason (an N-character window and an unanchored method name).

## [0.54.0] — technical debt and documentation, not features

### Fixed
- The Suspend/Disposal page rendered its three buttons as full-height bars:
  the button row was the only `*` row while the list row was `Auto`. Row
  heights are back to list `*` / buttons `Auto`, and the `MaxHeight` moved to
  the disposals grid.

### Removed (dead code)
- Unused public members: `SuspendProcess(int)`, `UiTerms.OfLevel2` (merged into
  `OfLevel`), `AutoLeaseCoordinator.Holds`, `MultiProcessApps.MembersOf`,
  `ProcessFamilyMap.FlagshipsOf`, `TrustVerifier.ClearCacheForTests`,
  `CollectionNotEmptyToVisibility`.
- Unused constants (`EscalateCommitFreePct`, `PROCESS_VM_READ`, `SERVICE_QUERY_STATUS`)
  and the unused `IDXGIAdapter3` COM declarations.
- Seven write-only `ProcessInfo` / `MemoryMetrics` / `GpuAdapterInfo` /
  `SystemMemoryInfo` fields, and the write-only `AppConfig.StartWithWindows`
  (the Run key is the real source).
- `WpfStrings.Changed`: no subscriber existed; the comment claimed it rebuilt
  code-behind text. Language switching works via DynamicResource + status refresh.

### Changed (single source)
- Repository-root lookup: 47 copies replaced by `TestTmp.RepoRoot`.
- Data directory: `Metrics.ResolveDataDirectory` removed; `MemPilotPaths.ResolveDataDirReadOnly`
  keeps the `--metrics` zero-side-effect contract while sharing the candidate order.
- `MultiProcessApps.Normalize` delegates to `ProcessFamilyMap.Normalize(stripCopySuffix:false)`.
- Admin check: one implementation (`ElevationInfo`).
- Byte formatting: `ByteFormat.Split` shared by both converters and `Human`.
- Junk knowledge: `JunkKnowledge` is the single name/vendor list; a cross-check
  test keeps the family table and built-in rules aligned.
- `StartupJunkPolicy.MinScoreForKill` references `JunkEvidenceEngine.RedThreshold`.
- CI builds with `-warnaserror`; signing failures are warnings instead of silent.

### Docs
- 15 historical documents archived under `docs/archive/` with an index.
- Removed the stale L4 "never automatic" wording (6 places) and hardcoded test
  counts (835 / 893 / 907 / 698) from current docs; a guard now forbids them.
- Refreshed README (en/zh), roadmap baselines (en/zh), I18N, SIGNING,
  JUNK-CALIBRATION, UPDATE, LEASE-API, CONTRIBUTING, HANDOFF.

### Tests
See the CI run for this version; every new guard was checked by reverting the old code.

## [0.53.0] — junk recognition: from "it looks like junk" to "here is what we did about it"

Four versions (0.50–0.53) following the 2026-12-09 retrospective, released
together. Focus: the startup path, recognition recall, and the evidence loop.

### 0.50.0 - one verdict, not two

- Flag protection was only enforced in the evidence engine. `ClassificationEngine`
  could still label the WPS main program as Bloatware and `JunkSweeper` could then
  gracefully close it. `ProcessFamilyMap.IsFlagship` now gates both the junk-name /
  junk-vendor paths and the publisher / program-catalog paths, and the sweeper skips
  flagships as a second line.
- `BuildGuardContext` (UI/batch path) now fills `AiActive` and `TodayActiveNames`,
  matching the automatic paths. Before, `DisposalReject.AiActive` and
  `RecentlyActive` simply did not apply on those paths.
- `ScheduledTaskService.IsScheduledTaskProcess` no longer indexes `exeName[..^4]`
  before checking its length; it uses `GetFileNameWithoutExtension`.
- Expired junk rules are now truly downgraded: tier `Stale` **and** weight capped at
  20, so they can no longer make the identity axis `Fail` (that axis only looks at
  weight >= 40).
- The English README no longer claims "zero false positives" for n=6; it states the
  ~39% Wilson upper bound, matching `JUNK-CALIBRATION.md` and the Chinese README.

### 0.51.0 - startup entries you can see, and undo

- `StartupEntry` covers Run/RunOnce (incl. WOW64), startup folders, scheduled tasks
  and auto-start services, with source, hive, enabled state and a running PID.
- `StartupApproval` reads/writes the 12-byte `StartupApproved` value (the same switch
  Task Manager toggles): enabled when the trailing FILETIME is zero, tolerating the
  0x01/0x02/0x03/0x06 first bytes seen in the wild.
- `StartupActionLedger` disables reversibly: it writes the original value to
  `startup-actions.json` **before** touching the system, and restores it exactly.
  Services and scheduled tasks are refused.
- `.lnk` targets are resolved when COM is available; the shortcut path is kept otherwise.
- New "Startup entries" panel on the Cleanup page (disable selected / restore all /
  refresh) with zh + en strings.

### 0.52.0 - startup cleanup, shadow first

- `StartupJunkPolicy` (pure): only processes that have a startup entry and are
  running; tiers Trim / Close / Kill, windowed processes never above Close.
- Off by default, shadow mode by default. The shadow log records what it *would*
  do, including the safety gate's refusal reason.
- When not in shadow mode every action still passes `DisposalGuard`; L2 is never
  auto-executed (an untimed suspend would become an orphan).
- `ARCHITECTURE.md` red line updated: L4 is automatic only in this explicitly
  enabled policy, which still passes the guard (user decision 2026-12-09).

### 0.53.0 - closing the evidence loop

- User-rejected snapshots are the values written back at verdict time, not a
  re-evaluation with empty rules.
- `UserDisposed` is now written when the user accepts a suspend or a close; before,
  it only existed in tests, so `Labeled == UserRejected` and the Wilson bound was
  always 1.0.
- Red verdicts are sampled into the corpus once per name per day (rate-limited).
- `OrphanDaemonPolicy` + a data-driven rule table (Gradle/Kotlin daemons, MSBuild
  node, VBCSCompiler, orphaned language servers, Jupyter kernels, windowless Java).
  Criteria are conjunctive: rule + no window + CPU < 1% + age >= 15 min + no active
  child + (for orphan-only rules) the host is gone or its PID was reused.
  Fed into the relation axis as `REL-ORPHAN-DAEMON` (Tier B, weight 35).

### Tests

1447 tests (this work started at 1378). Every new guard was checked by reverting
the old code and confirming it goes red; the asset-list guard also caught a
window-based false green during that check and was narrowed to a single line.

## [0.49.0] (not released separately) — five stages from one retrospective: make the checks disagree out loud

A read-only retrospective over 30 commits (v0.33 → v0.44) found one shape
behind most of the rework: **promises, criteria and evidence live in several
exits, each evolving alone, so nothing ever noticed when they drifted.** The two
most expensive cases: network kernels went unprotected on the disposal path for
10 days (555ccf7 → 3ccbb3f), and the installer was promised in the README for 9
versions before it existed (v0.33 → v0.42, bf30cb6).

Full evidence: `docs/RETRO-2026-12-09.md`. Staged plans: `docs/PLAN-v0.45.0.md`
… `docs/PLAN-v0.49.0.md`.

### Stage 1 (0.45.0) — release-chain consistency, script gate, one version source

- `DistributionTests` now cross-checks the asset list in three places:
  `verify-release.ps1`'s `$required`, the English/Chinese README download
  tables, and the `gh release create` line. The check reads the create line
  only, not an N-character window: the release body also mentions
  `setup.exe`, and a window made the guard stay green when the upload
  argument was removed (measured while reverting).
- CI gained a PowerShell script gate: a script without a BOM must be pure
  ASCII, and every `tools/*.ps1` must parse with zero errors. This is the
  minimal check for the two encoding incidents (cd84a9f, 71f09b7).
- `check-runtime.ps1` had one non-ASCII character despite claiming to be
  ASCII-only; it is ASCII again rather than being given a BOM.
- Version resolution converged on `UpdateService.CurrentVersion`. Four sites
  still read `GetEntryAssembly()` directly (`Metrics`, `McpServer`,
  `MainViewModel`, `LeaseApiService`); a source guard now fails if any file
  outside `UpdateService` does it again.

### Stage 2 (0.46.0) — guards that can actually fail, and structured ownership

- `SuspendRecord.Owner` (`lease / manual / scheduled / unknown`) with a
  one-time migration for old JSON. Resume decisions read `Owner`, never the
  free-text `Reason`. This closes the v0.17 → v0.24 → v0.42 chain where a
  rewritten Reason string made 8 suspended processes unrecoverable.
- `PerformCleanupAsync`'s `manualOverride` has no default value anymore:
  every call site must state its intent, and the compiler lists the misses.
- Source-guard helpers (`Src/Read/FindCalls`) moved to `SourceGuard`.
- `CliZeroSideEffectTests` runs the real `MemPilot.exe --version` / `--metrics`
  with APPDATA pointed at an empty directory and asserts nothing is written.
  The 0.43.0 fix only had source-level guards; this is behavioral evidence.
- `tools/mutation-check.ps1`: applies a registered mutation, runs the named
  tests, requires them to fail, restores with `git checkout --`. A surviving
  mutation is a fake-green guard. Requires a clean worktree.

### Stage 3 (0.47.0) — single criteria source and an injectable clock

- `CollectionGuards` unifies list assertions; `NameListConsistencyTests`
  checks that every family member round-trips to its family and that protected
  list entries survive normalization.
- `BuildSafeTrimSet` accepts an optional clock. Tests assert both sides
  (10 minutes old → kept, 1 minute old → dropped) without depending on the
  runner's timezone. Timezone-dependent tests had been fixed three times
  before (56faee7, 9b90cc6, 84a54f4).
- The protection-basis matrix now enumerates every `ProtectionBasis` ×
  signature state, so a new enum value cannot silently inherit "sufficient".

### Stage 4 (0.48.0) — evidence that survives the evidence disappearing

- The audit sidecar stores `{bytes, sha256}` instead of a timestamp, so a
  **truncated or rewritten** ledger is detected, not just a deleted one
  (`audit:tampered`). Old sidecars still load.
- TCP retransmission threshold adapts upward from observed P95 (never below
  the validated 5% floor); `Reset` restores the floor.
- `tools/suspend-pairing.ps1` pairs L2Suspend/Resume by PID against a real
  audit file, turning the "3 vs 8" disagreement into a rerunnable output.
- `mempilot network export [--out <dir>]` bundles recent incident frames,
  the last day of frames and `audit.json`. It does not create or prune the
  history directory (`pruneOnCreate:false`).
- Fixed a pre-existing test race in `Incident_SwitchesToFastInterval`: it
  asserted the interval before `ScheduleNext` updated it. It failed even when
  run alone, independent of this work.

### Stage 5 (0.49.0) — documentation and closing the gaps

- Retrospective archived as `docs/RETRO-2026-12-09.md`; open questions added
  to the roadmap; Chinese README version brought up to date (it said v0.42).
- Full suite: **1409 tests**, run in a clean build, TRX kept at
  `TestResults/retro-2026-12-09.trx`.

## [0.44.0] — the disconnect kept happening and there was never any evidence

Two rounds of chasing "the game sometimes disconnects" produced two wrong
conclusions. The problem was not the reasoning; it was that **nothing recorded
the moment it happened**.

| Round | What I concluded | What happened next |
|---|---|---|
| 1 | Realtek NIC power saving | Turned three off; still disconnected the next day |
| 2 | Memory exhaustion failing port allocation | **Refuted by the samples**: during the game, commit margin was 50 %+, 10 GB free |

What the machine actually showed, each time checked from a different angle:

```
NIC counters        ReceivedPacketErrors=0  DiscardedPackets=0     (hardware/driver clean)
TCP global stats    retransmitted 82,927 / sent 12,849,607 = 0.65%  (high)
Port exhaustion     39 events in 30 days
Game window         14:59 Delta Force + ACE anti-cheat, memory comfortable
```

So this release adds the missing thing: a recorder.

### Network health sampling (new feature)

- **`NetworkHealthSampler`** reads one frame: ephemeral-port usage (TCP and UDP
  separately), connection states, TCP retransmit/failed/reset deltas, NIC
  error/discard deltas, gateway RTT, and link state. Every block is wrapped in
  its own `try/catch`; a partial frame is still worth more than none.
- **`NetworkIncidentDetector`** is a pure function with explicit state
  (`NetworkDetectorState`) so the "3 in a row" / "last 10" logic is testable
  without touching the system.
- **`NetworkHealthRecorder`** keeps a 60-frame ring buffer and writes
  `history/net-yyyyMMdd.jsonl`. On an incident it also writes
  `history/netinc-yyyyMMdd-HHmmss.jsonl` containing **60 frames before and 30
  after** at 1-second granularity. Incident files use a separate prefix so the
  two prune passes cannot collide.
- **`NetworkMonitor`** drives it with the same one-shot-timer /
  `ScheduleNext` / re-entrancy-guard model as `GpuMonitor`, switching to 1 s
  after an incident.
- **New 「网络」 tab** shows live metrics and the incident list; two settings
  (`NetworkSamplingEnabled`, `NetworkSampleIntervalSeconds`) sit on the
  Settings page.

### Two things the implementation deliberately does *not* do

- **It does not claim to find game servers.** UDP game traffic never appears
  in the connection table, so there is no stable server address to probe. The
  first version measures the gateway and system-wide counters.
- **An ICMP timeout is not packet loss.** When the ping fails but the system
  still reports the network up, it is recorded as *unknown*
  (`gw.icmp_blocked`), not as a lost packet. Otherwise a firewall would produce
  a fake incident every day.

### Fixes carried from the 0.43.0 investigation

- **P0: every CLI entry point constructed the whole GUI.** `App.xaml` declared
  `StartupUri`, and WPF creates that window *after* `OnStartup` returns —
  so `--version` ran `MainWindow → MainViewModel → JunkRuleSet.LoadOrCreate`
  and rewrote the user's `junk-rules.json`. The window is now created
  explicitly, after every CLI branch has returned.
- **The release verifier could not parse itself.** `tools/verify-release.ps1`
  was UTF-8 without a BOM; PowerShell 5.1 decoded it as the ANSI code page and
  reported a syntax error on perfectly valid code.

### Verification

- Tests **1316 → 1376** (+60 for this feature).
- Every new guard was reverted to the old code and confirmed red: **13 assertions**
  (port-pool and retransmit criteria 4, gateway streak 3, ring buffer 2,
  fast-interval switch 1, port byte order 3).
- `--metrics --json` and `--version` produce **no** `net-*.jsonl` and leave the
  history directory unchanged.


## [0.43.1] — `--version` was writing to your rule file, and the verifier could not even parse

Two defects found *while shipping 0.43.0*. Both were fixed and pushed after that tag,
so neither was in the 0.43.0 artifacts. This release carries them.

### P0 — every CLI entry point was constructing the whole GUI

`MemPilot.exe --version` **changed the hash of `%APPDATA%\MemPilot\junk-rules.json`**
and created a `.bak`. A command that says "read-only, touches no state" was rewriting
the user's rule file.

Root cause: `App.xaml` declared `StartupUri="MainWindow.xaml"`. WPF instantiates that
window **after `OnStartup` returns**, unconditionally:

```
App.OnStartup → matches --version → Console.WriteLine; Shutdown(0); return;
                                              ↑
                       Shutdown only queues the close on the Dispatcher.
                       The StartupUri window is created BEFORE it runs:
MainWindow ctor → MainViewModel ctor → JunkRuleSet.LoadOrCreate(data dir) → writes
```

The side effect existed from the beginning — before v0.43.0, `LoadOrCreate` at worst
wrote a default file, which nobody noticed. Adding rule migration turned it into
"rewrites the user's rules", which is how it became visible.

Every CLI entry was affected: `--version`, `--metrics`, `--mcp`, `lease run`,
`audit export`, `corpus stats`.

**Fix:** drop `StartupUri`; create the window explicitly at the end of `OnStartup`,
after every CLI branch has already returned.

Verified on a real machine, by comparing file hashes rather than reading code:
before the fix `--version` changed the hash; after it, **identical** (same test for
`--metrics`). The GUI still starts normally — process alive, title
`MemPilot - 内存领航员`, 205 MB working set.

Two source-level guards added and confirmed red against the old code:
`AppXaml_HasNoStartupUri`, `OnStartup_CreatesWindowExplicitly`.

### The release verifier could not parse itself

`tools/verify-release.ps1 -Version v0.43.0` failed with
`unexpected token ')'` at the `$required = @(...)` array — code that is perfectly valid.

The file was **UTF-8 without a BOM**. PowerShell 5.1 decodes BOM-less `.ps1` as the
system ANSI code page (GBK here). The bytes of the Chinese comments were misread, quote
and bracket bytes inside them were taken as syntax, a preceding string never closed, and
the error surfaced at the array's closing paren.

Not introduced by the change that touched that file: the script had Chinese comments and
no BOM all along, and the previous syntax happened not to be broken by the misread bytes.

**Fix:** add the 3-byte UTF-8 BOM. Parser errors 1 → 0; `-Version v0.43.0` then returns
`RELEASE VERIFIED (version)` with all four assets present.

### Honest note on 0.43.0 verification

`MemPilot-0.43.0-setup.exe` (57.4 MB) **could not be downloaded here** — the proxy chain
dropped it three times (36 MB, then 60 %, then stalled at 69 %) and every partial had a
hash that did not match `SHA256SUMS.txt`. **No partial file was installed.**

End-to-end verification was done with `portable.zip` instead, whose download matched the
manifest exactly (680,816 bytes, `5833c07d…`). Unpacked and run, it reported `--version`
0.43.0, and starting the GUI migrated a legacy `junk-rules.json`:
`schemaVersion` absent → `2`, `V-WETYPE-UPDATE` → `^(wetype_update)$`.

Tests: **1316** (up from 1258 at the start of this cycle). Every new guard was reverted
to the old code and confirmed red — **29 assertions** across six groups.


## [0.43.0] — the input method was never protected, and rule fixes never reached existing installs

**First, what this release is *not*.** On 2026-12-07 the user reported that WeType
(Tencent's IME) sometimes felt laggy while typing, and asked whether MemPilot caused it.
The answer is **no** — but investigating it exposed two real defects worth fixing.

### The evidence that MemPilot was not the cause

| Check | Measured |
|---|---|
| Actions taken today | **Zero.** All 10 decision-log entries are advice/skip; the audit log holds a single `SessionBaseline` |
| Auto-disposal switches | `AutoOptimize` / `AutoCleanup` / `AutoJunkSweep` / `AutoCommitRelief` / `AutoLease` **all false** |
| MemPilot's own CPU | median **0.12 %**, p95 0.32 %, peak 1.28 % |
| Enumeration blocks the UI? | No — runs in `Task.Run`; `UiMs` median 0 ms |
| Memory priority MemPilot writes | only **1** (VERY_LOW) or **5** (NORMAL) — **never 2** |
| Global hotkey | `RegisterHotKey`, no keyboard hook |
| Timeline | `wetype_*` started 09:27; MemPilot started 12:47 — **3 h 20 min later** |
| Working-set trajectory | 01:28 sample: `wetype_server` = 202.9 MB → now 183 MB (**lower**); MemPilot was not running at all 01:28→03:54 (GPU sampling gap of 133 min) |

The actual cause is Tencent's own process structure:

```
wetype_update.exe (PID 21308)   ← updater, PARENT process
  └─ wetype_server.exe (PID 20784)   ← IME engine, memory priority LOW(2)
```

- `wetype_server`: Private **632 MB** / WorkingSet **183 MB** — 449 MB swapped to the pagefile.
  Every keystroke has to read the candidate-word model back in.
- Its memory priority is **LOW(2)**, while its siblings `wetype_service` / `wetype_renderer`
  sit at **NORMAL(5)**. MemPilot never writes 2 — this was set by Tencent or the driver.
- `wetype_update` burned **105.8 s CPU over 4.2 h** (0.69 % constant) across 70 threads.

### But the investigation found a real gap (P1): the IME was never in `DisposalGuard`

v0.40.1 fixed the "network went down because the proxy kernel got trimmed" incident by
putting `NetworkInfraNames` inside `DisposalGuard` — the single gateway every L1/L2/L3/L4
path must pass. Input methods were **never in it**.

`wetype_server`'s profile is a perfect trim candidate: `ThirdPartyApp` + no window +
CPU usually under 5 % + absent from `MultiProcessApps`. The only existing guard,
`LongResidentAdvisor.IsSuspendUnsafe`, blocks **suspend** — not **trim**.

Worse, `CleanupEngine.IsEcoQosSafe` only checked "has a visible window". IME background
services never have one, so they would receive EcoQoS + `MEMORY_PRIORITY_VERY_LOW` — a
**persistent state change** that only a process restart resets.

**Fix:** `InputMethodNames` (WeType engine/renderer/service/main + Sogou/QQ/Baidu/iFly/MS),
`DisposalReject.InputMethod`, a check right after `IsNetworkInfra`, an explicit
`TrimSelection` mapping, and a second line of defence in `IsEcoQoSafe`.

Scope note: the **updater** `wetype_update` is *not* protected — it is the component that
exists only to keep itself alive, and cleaning it does not affect typing. About 20 existing
assertions across 8 test files depend on that distinction.

### And a real bug (P0): fixing built-in rules never reached existing installs

`JunkRuleSet.LoadOrCreate` used to say: "if the user file has a non-empty `rules` array,
it wholly replaces the built-ins." That is correct policy (the user has final say) — but it
had a consequence nobody noticed: **a corrected built-in rule could never reach an existing
installation.**

Concretely: `V-WETYPE-UPDATE` matched `^(wetype_update|wetype_server|wetype_renderer)$` —
treating the IME **engine** and **candidate-window renderer** as an "updater". Editing
`BuiltinRules` would change nothing on any machine that already had a `junk-rules.json`.

**Fix:** the file format gains `schemaVersion` (missing = 0 = legacy). On load, a legacy
file is migrated once: built-in rules are upserted by `Id` (built-in wins), user-added
rules (Id not in the built-in table) are preserved verbatim, and a `.bak` is written
*before* the overwrite. `schemaVersion >= Current` means **no merging at all** — an
explicit user edit always wins. Migration is idempotent.

Also fixed: `ProcessFamilyMap.Families["wetype"]` was missing `wetype_service`, while both
`ClassificationEngine.ImeNames` and `ResidualDetector.HostMap` knew that name.

### Verification

- Tests **1258 → 1314** (+56).
- Every new guard was reverted to the old code and confirmed red: **27 assertions**
  (12 for the guard check, 4 for EcoQoS, 5 for rule narrowing, 4 for migration, 2 for mapping).
- End-to-end migration on a **copy** of the real `junk-rules.json` (production file untouched):
  `schemaVersion` absent → **2**; rules 8 → 8 (none lost); `V-WETYPE-UPDATE` pattern →
  `^(wetype_update)$`; `.bak` written (3549 bytes, byte-identical to the pre-migration file).


## [0.42.0] — the installer existed only in the README, and the updater never worked

**Two promises the project had been making but never kept.**

### The installer was never built

`README.md` has listed `MemPilot-<ver>-setup.exe` as the **recommended** download since 0.33.0.
`installer/mempilot.iss` was committed in full: per-user install, no UAC, optional desktop icon
and autostart, uninstall keeps user data, bilingual wizard.

What was missing: **`release.yml` had no ISCC step.** Every release shipped three assets —
`portable.zip`, `win-x64.exe`, `SHA256SUMS.txt`. No installer. Ever.

So the file was never compiled. And because it was never compiled, four separate breakages sat in
it unnoticed:

| # | Problem | Would have caused |
|---|---|---|
| 1 | `[Files] Source` pointed at `dist/portable` (framework-dependent) | installer that needs .NET 10 pre-installed |
| 2 | `MessagesFile: "compiler:Languages\ChineseSimplified.isl"` | **compile failure** — Inno Setup ships no Chinese .isl |
| 3 | `.NET runtime detection` block | asking "install .NET?" on a zero-dependency package |
| 4 | no `/DAppVersion` injected by CI | artifact named `MemPilot-0.0.0-setup.exe` |

Now: `Source` points at `dist/single/MemPilot.exe`, the runtime check is gone, the wizard ships a
bundled Chinese translation, and CI passes `/DAppVersion=$VERSION`.

**Local verification, end to end:** compiled `MemPilot-0.42.0-setup.exe` with ISCC 6.7.1 →
silent install (exit 0) → installed binary runs (`--version` prints the right version) →
silent uninstall (exit 0, directory removed).

### The updater could never find an update

`UpdateService.CurrentVersion` read `Assembly.GetExecutingAssembly()`. That class compiles into
`MemPilot.Core.dll`, and `MemPilot.Core.csproj` declares no `<Version>` — so the assembly reports
`1.0.0` forever.

```
UpdateService.cs   GetExecutingAssembly()  → 1.0.0   ← the updater's opinion of itself
Metrics.cs         GetEntryAssembly()      → 0.41.0  ← what --metrics reports
```

`Compare("1.0.0", "0.42.0") > 0`, so `ShouldUpgrade` always returned false. The updater was
**permanently convinced it was the newest version**. It never errored; it just always said
"up to date".

The guard that should have caught this was fake:

```csharp
var v = UpdateService.CurrentVersion;
Assert.Matches(@"^\d+\.\d+", v);                    // "1.0.0" matches fine
Assert.False(UpdateLogicPlaceholder(), $"…");       // that function is `=> false`
static bool UpdateLogicPlaceholder() => false;
```

Both assertions pass unconditionally, while the comment claimed "csproj's `<Version>` must be
read". It now reads the csproj and compares literally. A second guard asserts the value isn't
the Core project's default.

Resolution is by **assembly name**, not by "who is running": scan loaded assemblies for
`MemPilot`, fall back to loading it from `AppContext.BaseDirectory`, then to the entry assembly.
`GetEntryAssembly()` alone was not enough — in a test host it resolves to xunit's 17.8.0, which a
test caught immediately. `Assembly.Location` was also wrong: it returns an empty string in
single-file apps (compiler warning IL3000), so the path lookup uses `AppContext.BaseDirectory`.

New `--version` CLI entry prints the updater's own value, so drift between it and `--metrics`
is one command away from being visible.

### Recovery ignored eight processes because of one string

The v0.41.0 notes claimed "the real number is 3, not 11". That was wrong, and the correction
matters because it identifies a live defect. PID-level pairing of the 2026-11-26 suspends:

| Batch | Suspended | Resumed |
|---|---|---|
| 10:46:50 | msedge 15012 / 7968 / 27636 / 4164 / 27460 / 17308, wetype_update 20056, wetype_server 20300 | **none** |
| 10:49:55 | msedge 10072 / 5000 / 17436 / 21348 / 18096 / 10368, asus_framework 19440, Snipaste 27800 | all 8 at 10:50:40 |

The eight resumes belong to the second batch. The first batch's records had
`Reason = "手动挂起"`, and startup orphan recovery matched `x.Reason == "租约挂起"` exactly.
Same second, same kinds of processes, different string — eight processes frozen indefinitely.

Recovery eligibility is no longer decided by *who suspended it*:

| Record | Owes a wake-up? | Action |
|---|---|---|
| `ResumeAtUtc != null` | yes (deadline) | handled by `ResumeExpiredSuspends` |
| `Reason` **starts with** the lease marker | yes (lease ends) | resumed |
| anything else | **no** | not resumed (a manual suspend may be deliberate), logged as `L2OrphanNoOwner` and kept visible |

`StartsWith` rather than `==`, because history contains records whose Reason was rewritten to
`"租约挂起（恢复失败，5 分钟后重试）"`.

### The retry logic was manufacturing its own orphans

```csharp
_cleanup.Suspended.Add(..., rec.Reason + "（恢复失败，5 分钟后重试）", ...);
```

v0.17.0 added retries so a failed resume wouldn't vanish. But rewriting `Reason` made the record
unrecognisable to v0.24.0's orphan recovery — the fix broke the mechanism added after it. And the
string grew on every retry, unbounded.

`SuspendRecord.RetryCount` now carries the count, `Reason` stays verbatim, and retries stop after
3 (`MaxResumeRetry`) with `L2ResumeGaveUp`. Old JSON without the field deserialises to 0.

### Manual actions were not actually manual

`PerformCleanupAsync` hardcoded `BuildGuardContext(manualOverride: false)`. Every cleanup action
clicked in the UI — including right-click Suspend on a browser — arrived at the guard as an
*automatic* action. So v0.41.0's multi-process protection blocked the user's own hand.

The test covering this called `DisposalGuard.Check(manual: true)` directly and passed. It never
touched the UI path. `PerformCleanupAsync` now takes `manualOverride`, and the path that goes
through a confirmation dialog passes `true`. A new guard asserts it inside that method body.

### The audit log could not prove its own innocence

Added after a real investigation, 2026-12-07. The user reported the network stalling again during a
game, and I went to check what MemPilot had done — only to find that `audit.json` had vanished
entirely. It was 333 KB the day before.

Without that file I could not prove MemPilot had done nothing, and the user could not either. The
investigation dead-ended there.

What the timeline eventually showed (from GPU samples and process start times, which survived):

| Time | Event |
|---|---|
| 09:27 | Windows booted |
| 09:28–09:41 | MemPilot running, 27 GPU samples |
| 09:41–11:54 | **MemPilot not running** (samples stop for 2h13m) |
| 11:50:52 | `QQ.exe` crashed — `0xc0000005` in ntdll |
| 11:54 | User restarted MemPilot manually |

And MemPilot's entire decision log for the day was **two entries**, both explicit no-ops
(`SceneShadow` "would switch if auto-switch were on"; `GrowthWatch` "growth noted, no automatic
action"). Zero trims, zero suspends, zero kills. So the stall was not MemPilot — but that
conclusion took hours, and the primary evidence was gone.

**The actual defect:** `AuditLogger` only writes a file when `Log()` has been called, and `Log()`
only fires on a real disposal or a refusal. A day with no actions produces **no file at all** —
which looks identical, from outside, to a day whose ledger was deleted. Those two are not the same
thing and must not be indistinguishable.

Two changes:

1. **Daily baseline.** The first enumeration of each session writes one `SessionBaseline` entry
   (version + process count, `Result` stating plainly that it represents no action). Once per local
   day, so repeated restarts don't spam. Now "MemPilot did nothing" is written down, not inferred.
2. **A sidecar marker.** First successful flush writes `audit.json.seen`. If a later start finds the
   marker present but the ledger missing, that is a deletion, and it logs `audit:vanished` to diag.
   "Never created" and "was deleted" are now distinguishable.

Verified on the real machine: a zero-action run now produces `audit.json` (352 bytes) with the
baseline entry plus `audit.json.seen`.

I could not determine what deleted the earlier file. NTFS USN journal only retains 32 MB of history
and the record had already rolled off; `File.Delete` does not go to the recycle bin; the only code
path that deletes `audit.json` is `/reset`, which would have shown a dialog and exited immediately
rather than producing 13 minutes of samples. **I cannot rule out that I deleted it myself during
yesterday's probes** — my command history contains no `/reset`, but that is an absence of evidence,
not proof of absence. Recording this honestly rather than closing it.

### Ledger robustness

- `TakeExpired` removes records **before** resuming them (`SuspendRegistry.cs:98-101`), and the
  whole loop shared one `try` — any exception discarded every remaining due record. Each record
  now has its own `try`, and a failure puts the record back with `RetryCount + 1`.
- `Add` discarded `Save()`'s return value. If the write failed, the process was suspended and the
  record existed only in memory — gone on restart, nobody the wiser. Now logged to diag.
- A corrupt `suspended.json` was treated as an empty ledger, silently orphaning every suspended
  process. It now leaves a `suspend-registry:corrupt` diagnostic.

### Also fixed

- `UpdateInstaller.CleanupBackup` had zero callers. The replace script renames the old exe to
  `.old` for rollback; the new process running at all means success, so startup now deletes it.
  Without this, every update left a ~62 MB `MemPilot.exe.old` behind.
- `dist/` added to `.gitignore` (both CI and local ISCC write there).

### Tests

1221 → 1258. New guard groups were each verified to fail against pre-fix code: installer wiring
(points at single exe), workflow ordering and ISCC hard-failure, updater version source, recovery
eligibility, retry-not-rewriting-reason, manual override plumbing, startup backup cleanup, daily
baseline emission, and vanished-ledger detection.

One guard initially failed because it matched **my own explanatory comment** quoting the old
code — it now strips comments first. That is the same false-green/false-red trap this project has
hit before with file-wide `Contains`.

### Bundled third-party file

`installer/Languages/ChineseSimplified.isl` — Inno Setup ships no Chinese translation, so the
wizard referenced a file that never existed. Bundled from
[kira-96/Inno-Setup-Chinese-Simplified-Translation](https://github.com/kira-96/Inno-Setup-Chinese-Simplified-Translation)
(MIT, Inno 6.5.0+). Provenance and update instructions in `installer/Languages/README.md`.


## [0.41.0] — suspending is a loan, and the tool now pays it back on exit

**The responsibility chain for a suspended process was missing its last link.**

### The evidence

Pairing every suspend against its resume by PID from `audit.json`:

| Date | Suspended | Resumed | Never resumed |
|---|---|---|---|
| 11-04 | 24 | 24 | 0 |
| 11-07 | 1 | 0 | **1** (`llama-server`) |
| 11-14 | 1 | 1 | 0 |
| 11-18 | 2 | 0 | **2** (`wetype_update` 12924 / `wps` 12516) |
| 11-25 | 3 | 3 | 0 |
| 11-26 | 16 | **8** | **8** |

**The real number is 11.** The 11-26 line is where I got it wrong the first time: I counted 16
suspends against 8 resumes and called it "16 vs 16" by eyeballing the totals instead of matching
PIDs. Pairing them properly:

| Batch | Suspended PIDs | Resumed PIDs | Result |
|---|---|---|---|
| 10:46:50 | msedge 15012 / 7968 / 27636 / 4164 / 27460 / 17308, wetype_update 20056, wetype_server 20300 | **none** | **8 never resumed** |
| 10:49:55 | msedge 10072 / 5000 / 17436 / 21348 / 18096 / 10368, asus_framework 19440, Snipaste 27800 | all 8 at 10:50:40 | resolved |

The eight resumes at 10:50:40 belong to the **second** batch — different PIDs. Not one of the
first batch's PIDs appears in any resume record.

**Why the first batch was invisible to every recovery path:** `suspended.json.bak-184939` (written
18:49:39 local, between the two batches) shows those 8 records with `Reason = "手动挂起"` and
`ResumeAtUtc = null`. Startup orphan recovery matched on `x.Reason == "租约挂起"` exactly
(`CleanupEngine.cs:464`) — the second batch had that string, the first did not. Two batches that
look identical (same second, same kinds of processes) were treated differently because of one
string field, and the first batch had no deadline to fall back on either.

This is the defect v0.42.0 fixes: recovery is no longer decided by *who suspended it* but by
*whether anyone owes it a wake-up*.

### 11-18: a complete evidence chain

```
13:43:24  L2Suspend  wetype_update(12924) / wps(12516)
          audit text: "timed suspend 8 hours (junk advice: unused all day), auto-resume on expiry"
13:43:28  L1TrimAll          — still running normally
13:48:18  L1TrimAll          — still running normally
14:53:34  ModeSwitch         — LAST audit record
14:57:32  decision log stops
21:43:24  the moment it was supposed to resume — not a single line
```

`crash.log`'s last write is 11-15, so this was a **clean exit**, not a crash. The user closed the
app at 14:57, and the resume promise had no one left to keep it.

### Root cause: `Shutdown()` never returned what it borrowed

`MainViewModel.Shutdown()` flushed logs, disposed components, and stopped the engine. It never
resumed a single process. The implicit assumption was "the program will still be running when the
deadline arrives" — an assumption that fails every time the user closes the app, updates, or the
machine loses power.

There are **two** exit paths and only one goes through `MainWindow_Closing`:

| Path | Goes through Closing? |
|---|---|
| Close the window | yes |
| **Tray → Exit** (`MainWindow.xaml.cs:92`) | **no** — calls `Shutdown()` + `Application.Shutdown()` directly |

So the fix has to live inside `Shutdown()`, the only common入口. It now calls
`RestoreAllSuspendedOnExit()` **before** `Engine.Stop()`, walking `LiveRecords()` and resuming each
one via `ResumeRecord` — which re-checks `(pid, startTime)` through a verified handle. Bare-PID
resume would be wrong here: the user may close the app hours later, by which time the PID has been
recycled, and resuming the wrong process is worse than not resuming at all.

Two exit paths deliberately do **not** call `Shutdown()` — the elevation restart and the update
replacement. Both hand the suspended state to the next process, so they are unaffected by design.

### Multi-process apps are no longer suspended as a family

The audit shows `msedge` suspended 8 times in one second, `QQ` 4 times in one second:

```
2026-11-26T10:46:50.871  L2Suspend  msedge (PID 21760)
2026-11-26T10:46:50.880  L2Suspend  msedge (PID 15012)
... 8 records, less than 20ms apart
```

Per-process judgement cannot see this problem — every one of them individually looks like "no
window, low CPU, idle". The missing question is *"are these one thing?"*

Browsers are multi-process by architecture. Suspend the main process and the whole application
freezes; suspend a renderer and that tab goes blank; suspend the GPU process and every page
stutters.

`MultiProcessApps` now lists the known multi-process families (browsers, chat clients, Electron
apps), and `DisposalGuard` rejects **L2/L3/L4** for them — but **still allows L1 trim**, because
trimming evicts pages without touching thread state, so the process stays responsive. Banning L1
would throw away most of the tool's value on the biggest memory consumers.

The list is only used on the **protection** side. Missing an app costs one missed protection;
wrongly listing an app costs one skipped suspend. Both directions are safe.

### Resume failures are now visible in audit

The decision codes `junk_advice.resume_ok` / `resume_retry` / `resume_cancel` appear **zero times**
across the entire decision log — while 11-14's resume demonstrably happened (audit has the
`Resume` record). The decision log has quota/dedup; "did this process actually resume" is a key
fact and cannot be lost to log policy. Failures and retries now write `L2ResumeRetry` /
`L2ResumeCancelled` to audit as well.

### Ghost records leave evidence

`SuspendRegistry.LoadAndValidate` silently dropped records whose process was gone. If such a
record had a **resume deadline**, that means we promised to restore something and could not —
which deserves a diagnostic line, not silence. Those now emit `suspend-ghost` to diag. Manual
suspends without a deadline stay quiet (the user knows they suspended something).

### Tests

1185 → 1221. Every new guard was verified to fail against pre-fix code first: the multi-process
guard (14 red), the exit-restore call (1 red), the audit-on-failure block (1 red), and the
ghost-record logging (1 red).

### Docs

New `docs/SUSPEND-LIFECYCLE.md` states the full contract: who suspends, who records, who resumes,
and — critically — that **program exit must return every suspension**. Includes a checklist for
anyone adding a new suspend path.


## [0.40.2] — protection is a privilege, and it now requires evidence

**Five confirmed defects sharing one shape: a weak signal producing an irreversible verdict,
with no reverse check in between.**

### The pattern

| Defect | Input (the whole basis) | Output (irreversible) | The missing question |
|---|---|---|---|
| Network cut (fixed in 0.40.1) | "no window + idle" | trim working set | "what does it *do*?" |
| **Impersonating antivirus** | `SignatureSubject` contains "Norton" | permanently `IsProtected` | "is that signature *trusted*?" |
| **Workload mark** | user tagged a workload | category overwritten to `Unknown` | "was that a category change?" |
| Main program as junk (fixed in 0.40) | family-name rule match | verdict = junk | "is this the flagship?" |
| PurgeStandby negative return (fixed in 0.37) | "commit is tight" | purge standby list | "does this action help *here*?" |

The three mechanism-level gaps behind them:

1. **Protection and disposal used different standards for the same field.** The classifier granted
   `IsProtected` from a bare `SignatureSubject.Contains("norton")`; the publisher rules required
   `SignatureVerified`. Same field, looser on the protection side.
2. **No single place enforced "protection requires evidence."** Eight separate
   `IsProtected = true` assignments, each with its own idea of what counted.
3. **Irreversible actions had no shared reverse-check list.** Trim, suspend, close, kill, and
   exemption each invented their own.

### P0 — any executable could impersonate an antivirus

Reproduced: a file in `%TEMP%` with a self-signed certificate whose subject was `CN=Norton`
came back as `Category=SecuritySoftware` + `IsProtected=true`. Permanent immunity from
L1/L2/L3/L4, and the UI showed it as "protected (enforced by system)" with no way to undo it.

Why `SignatureSubject` alone can never be enough: `TrustVerifier` **also fills the subject when
chain validation fails** (deliberately — it gives the junk-evidence identity axis something to
work with). So a non-empty subject proves "this file carries a signature", not "the signature is
trustworthy".

The fix has two halves, and either one alone is insufficient:

- **Protection** goes through the new `ProtectionEvidence.Grant`, which refuses
  `SecuritySoftwareVerified` without `SignatureVerified`.
- **Classification** is downgraded too. `DisposalGuard` hard-rejects
  `Category == SecuritySoftware`, so clearing `IsProtected` while leaving the category would
  leave the impersonator just as untouchable. Unverified hits become `Unknown` with
  `CategoryReason = security_software_unverified` — still never auto-disposed, but no longer
  displayed as protected software, and reachable by online lookup.

All eight `IsProtected = true` sites now go through one gateway that records *why*
(`ProcessInfo.ProtectionBasis`). A source-level test asserts `ClassificationEngine` contains no
bare assignment, so the ninth one can't quietly reintroduce the hole.

### P1 — "mark a workload" was silently erasing the category

`FeedbackEntry.ReportedCategory` was a non-nullable enum defaulting to `Unknown`. Three writes
that have nothing to do with classification all left that default behind:
`SetWorkload`, the right-click keep/cleanable/system actions, and historical entries.

Measured: after `fb.SetWorkload("mytool", …, Work)`, the next classification pass returned
`Category=Unknown, CategoryReason=user_feedback` — recognition and disposability both gone.

`ReportedCategory` is now nullable. `null` means "this feedback does not touch category": the
labels are applied and the rule chain **keeps running**. A real category correction still wins
and short-circuits. Old files are migrated conservatively — only entries that carry another mark
*and* `ReportedCategory == Unknown` are treated as stray defaults.

### P1 — scheduled-task detection had never worked

`schtasks /query /fo CSV /nh` emits **3 columns**, verified on the real machine:

```
"\AliProctectUpdate","2026/12/6 14:46:17","就绪"
```

The parser read five positional columns, so `Path` received the next-run timestamp.
`IsScheduledTaskProcess` compares paths, so `IsScheduledTask` was **always false** — the
"don't treat scheduled tasks as unused" exclusion in `UnusedDetector` was dead the whole time.

Fixed by switching to `/fo CSV /v` (28 columns, includes "Task To Run") and resolving columns
**by name** with a localized alias table (zh-CN/zh-TW/en/ja/ko/de/fr), falling back to value-shape
detection for unknown locales, and returning empty rather than guessing when neither works.
Never positional. See `docs/EXTERNAL-OUTPUT-PARSING.md`.

### P1 — one exiting process could fail the whole enumeration

`new ProcessInfo { Pid = p.Id, Name = p.ProcessName }` sat outside the `try`. A process exiting
at that instant throws `InvalidOperationException` out of `EnumerateProcesses` entirely, losing
the whole round. The name read now lives inside its own `try`; a process that can't be named is
skipped and counted.

### P2 — the AI weighted path was unreachable

`Classify` ran before `GpuMemory.Sample` and before CPU rates were computed, so the classifier
always read `GpuDedicatedMemoryBytes = 0` and `CpuPercent = 0`. Two of the three AI weight
signals (`vram`, `busy`) could never fire; only the command-line identity evidence worked.

CPU/IO rate computation is now split out of `UnusedDetector.Detect` into `SampleRates`, called
before classification. `DetectCore(..., ratesAlreadySampled: true)` prevents the same round's
delta from being consumed twice — a second consumption would report every busy process as 0% CPU
and invert every idle decision.

### Mechanism 2 — the fifth question: "does the user still want it today?"

WeChat, ZCode, and Chrome all look like perfect trim candidates once their main window is closed:
no window, near-zero CPU, near-zero IO. Trimming them makes switching back stutter while pages
fault in from the page file.

`DisposalContext.TodayActiveNames` (from `BehaviorLedger`, local-day boundary) adds this check to
`DisposalGuard`. It sits in the *preference* layer — a manual action overrides it, no automatic
path can. Data source matters: `ProcessInfo.IdleMinutes` would not have worked, because it is
only filled by `UnusedDetector.Detect`, which the resident engine's auto paths never call. A
source-level test asserts every `BuildSafeTrimSet` call site passes the set, since "parameter
added but not wired" is a mistake this project has already made twice.

### Also fixed

- `ThreadCount` no longer emits a `-1` sentinel on non-sampling rounds — the sentinel leaked
  into the UI column and `samples-*.jsonl`, poisoning every average with negatives. Last known
  value is reused instead.
- `MainWindow.xaml` child-count column now binds `ChildCount` (was `ChildPids.Count`, which is
  `null` for most processes since the field became lazy in 0.39.0).
- `UpdateCheckEnabled` is no longer a fake switch: startup now performs a throttled check and
  surfaces a tray balloon only when a new version exists. Failures stay silent.
- Removed dead `AiCommandLineFragments` and `AiWeightCommandLine` — command-line evidence is
  handled by strong-identity matching now, and a 40-point weight against a 60 threshold could
  never pass on its own.

### Tests

1109 → 1185. Every new guard was verified to fail against the pre-fix code before being kept:
the antivirus impersonation tests (14 red), the feedback layering tests (3 red), the positional
parsing guard (4 red), the recently-active guard (6 red), and the classification-order guard
(1 red).


## [0.40.1] — the memory tool was cutting your network, and the audit log proves it

**P0. This one has receipts.**

### The incident

The user was playing mahjong in WeChat and the connection dropped mid-game. Everything else
on the machine was fine. Yesterday, playing Delta Force, the same thing happened once.

### What the audit log says

MemPilot's own `audit.json` had been recording this for days:

```
2026-12-02 04:07  L1TrimAll  压缩: ..., FlClashCore×2, FlClash, ..., tailscaled, ...
2026-12-02 12:16  L1TrimAll  压缩: ..., FlClashCore×2, tailscaled×2, FlClash, ...
2026-12-03 01:44  L1TrimAll  压缩: ..., tailscaled×2, ..., FlClash, FlCla...
2026-12-03 02:01  L1TrimAll  压缩: ..., FlClash, FlClashCore, ...
2026-12-03 02:28  L1TrimAll  压缩: ..., FlClash, FlClashCore, ...
2026-12-03 04:30  L1TrimAll  压缩: ..., FlClash, FlClashCore, ...
```

**Six recorded incidents of trimming the proxy kernel.** The user's proxy is `FlClash` +
`FlClashCore`; `tailscaled` (Tailscale mesh VPN) was hit too.

Measured right after the report: `FlClashCore` had **83MB working set against 112MB private** —
a process whose pages have been pushed out and never fully come back.

### The mechanism

1. `L1Trim` calls `EmptyWorkingSet` on the proxy kernel, evicting its pages to the page file.
2. The kernel needs those pages to process packets.
3. It faults them back in — milliseconds per page, much worse under load.
4. Requests queue up. **The user sees the network stall.**

Browsers retry and hide it. Real-time games drop the connection.

### Root cause: the exclusion list existed, but in the wrong place

| Path | Excluded network infra? |
|---|---|
| `LeaseHardPlanner` (hard lease) | ✅ had a 20-entry deny list |
| **`DisposalGuard`** (L1/L2/L3/L4 — every disposal entry point) | ❌ **nothing** |

`DisposalGuard` judged on category / foreground / audio / workload / CPU / IO. `FlClashCore` is
`ThirdPartyApp` + no window + idle — the textbook "safe to compress" profile.
So it was picked every single time, by every path that goes through the guard (one-click
free-memory, low-availability floor trim, auto cleanup).

### The fix

- `DisposalGuard.NetworkInfraNames` — 37 proxy / VPN / tunnel / virtual-NIC process names
  (FlClash, Clash, mihomo, sing-box, v2ray, xray, tailscaled, wireguard, openvpn, zerotier,
  cloudflared, wintun, proxifier, …), matched on the normalized name (exact, not substring).
- Rejected with a new stable reason `DisposalReject.NetworkInfra` for **every** disposal kind.
- Placed in the **preference** tier, not the hard-invariant tier: a manual "end this process"
  is still allowed (that's an explicit human decision), but **no automatic path can touch it**.
- `LeasePlanner`'s denied accounting now checks the deny list *before* the guard, so
  "why did the rehearsal show a shortfall" keeps its explanatory numbers.
- A cross-check test asserts the guard list covers every entry in
  `LeaseHardPlanner.DefaultDenyNames` — the two lists can't drift apart again.

### Verification

- `NetworkInfraProtectionTests` — 30 cases. Removing the guard turns 16 of them red
  (verified by actually disabling it).
- Real machine (515 processes): `FlClashCore`, `FlClash`, `tailscaled`,
  `FlClashHelperService` — **none** appear in the trim candidate set.

### Honest scope note

This fixes MemPilot cutting the network. It does not prove every stall comes from here —
but for the reported symptoms (game disconnects while everything else is fine, on a machine
with a proxy kernel that our own logs show being trimmed repeatedly) this is the mechanism
that fits.

Tests: 1079 → 1109.

## [0.40.0] (not released separately) — stop calling the programs you actually use "junk"

A defect-fix release. While auditing how much of download-guard's methodology we had really
absorbed, a probe against the **real rule set** turned up something alarming.

### Fixed — WPS, WeType and G HUB main programs were classified as junk

Measured 2026-12-06 with the shipped rules:

| Process | Grade | Score |
|---|---|---|
| `wps` (WPS Office) | **Fail** | 95 |
| `wetype` (WeType IME) | **Fail** | 95 |
| `lghub` (G HUB) | **Fail** | 95 |

The user runs WeType daily. This was not a theoretical risk.

Two causes stacked:

1. **Family-name over-matching.** `V-WPS-CLOUD`'s pattern included `^wps$`,
   `V-WETYPE-UPDATE` included `^wetype$`, `V-LGHUB-UPDATER` included `^lghub$`.
   The engine matches against *both* the raw process name and its *family* name — so the
   flagship program picked up the "updater / cloud service" rule.
2. **Vendor-level rules short-circuited to red.** `V-KINGSOFT-PROMO` matched on signer
   subject and triggered `vendorStructuralFail`, which **skipped the score entirely**.
   "Kingsoft signature + running in background" = guaranteed junk.

Fixes:

- Removed the family root names from all three rules (component names were already enumerated).
- `ProcessFamilyMap.IsFlagship` / `Flagships` — **main programs never match via family name**.
  Even if someone writes `^wps$` into a rule again, this gate blocks the family path.
  This distinguishes two things that are genuinely different: a companion component exists to
  keep itself running; a main program exists because the user opened it.
- `vendorStructuralFail` removed. Vendor-level rules (signer subject) are now **additive only**
  (30 points toward the score). Red still requires score ≥ 60 + ≥2 failing axes + structural
  identity evidence belonging to *that process*.

Verified against the real rules after the fix:

| Process | Grade |
|---|---|
| `wetype_update` / `wpscloudsvr` / `lghub_updater` / `alibabaprotect` | **Fail** ✅ still red |
| `wetype` / `wps` / `lghub` | **Unknown** ✅ no longer red |

Real machine run (471 processes): 0 red, 219 green, 252 unknown — no flagship among them.

### Fixed — self-description no longer counts as strong identity

`ID-SELF-DESCRIBED-UPDATER` is Tier B, and `hasStrongIdentity` only required Tier ≤ B. So a
normal application whose file description says "Updater" could reach red on background
behaviour alone. The DefenderSessionHelper lesson had only removed `helper` from the
keyword list; `updater` was still live.

Self-described and vendor-level signals are now **additive only** — they cannot be the
structural pillar of a red verdict.

### Fixed — rule expiry was a silent time bomb

All 8 built-in rules carry `ReviewDue = 2027-02-28`. The old code skipped expired rules
entirely (`if (!rule.IsActive(DateTime.UtcNow)) continue;`). After that date every rule would
vanish: `hasStrongIdentity` permanently false, `vendorStructuralFail` never firing, **red
detection silently drops to zero** — no error, no warning.

- `EvaluateIdentity` now takes the injected `nowUtc` instead of reading the wall clock
  (also makes the expiry behaviour testable).
- Expired rules now **participate with `EvidenceTier.Stale`** (demoted from red pillar to
  scoring bonus) rather than disappearing — the same shape as download-guard v0.9's stale
  handling.
- `JunkRuleSet.AuditExpiry` runs at startup and records a diagnostic when rules are within
  30 days of expiry or already past it, so "it's time to review the rules" is visible.

### Fixed — whitelist matched on process name alone

`VerifiedProcessWhitelist.Find(processName, utcNow)` only looked at the name, so **any
executable called `svchost.exe`** got the "verified normal background" Pass and was never
evaluated. For a tool that ends processes, that hands the guardrails to the thing being
inspected.

System-component families now require the executable path to be under Windows / System32 /
SysWOW64 / DriverStore. A missing path falls back to name matching (restricted contexts
can't always read paths, and dropping protection there would re-evaluate every system
process).

### Guard

`JunkFlagshipProtectionTests` (19) + `WhitelistAndExpiryTests` (11). The flagship tests are
deliberately written against `JunkRuleSet.BuiltinRules` — the real rule set, not a fixture —
because the bug was in the shipped data.

Tests: 1049 → 1079.

## [0.39.0] — our own footprint, measured honestly

MemPilot is a tool that saves memory while holding ~140MB of private memory. This release
cuts what is actually cuttable, and — more importantly — writes down what is **not**.

### Measured result

Same code, same machine, `git worktree` builds of before and after, run at the same time:

| Version | Private memory |
|---|---|
| v0.38.0 | 148 MB |
| **v0.39.0** | **140 MB** |

Working set stayed around 213MB — it includes ~74MB of shared DLL pages (the NVIDIA driver
modules look like 170MB but the system stores one copy for all processes).

### Added — the numbers are now measurable

`SelfCostSample` gained `PrivateMb` and `GcHeapMb`. That second field is what changed the
whole picture: **the managed heap is only 27–37MB**, so ~110MB of the 140MB is non-managed —
WPF's D3D surfaces, the .NET runtime itself, and private pages of mapped DLLs.

Without that field we were guessing. Now every `self-*.jsonl` line says exactly how much is
ours and how much is the platform.

### Fixed — dead fields that cost real work every refresh

| Removed | Why |
|---|---|
| `ProcessInfo.Threads` | Never populated anywhere in the project; one empty `List` allocated per process |
| `ProcessInfo.JunkSignals` / `JunkUnknownAxes` | **Written but never read** — the XAML only binds `JunkBasis`. Yet every refresh materialized two `ToList()` per process (440 × 2 lists of garbage) |

`ChildPids` now allocates lazily (`ChildCount` accessor added for null-safe reads).

### Fixed — enumeration did avoidable work

- `ThreadCount` is now sampled every 10th round. It was enumerating ~6900 threads per
  refresh to fill one historical statistic.
- `StartTime` was queried twice per process (once in a pre-scan, once in the loop). Now the
  pre-scan result is reused.
- `Process` objects are explicitly `Dispose()`d — 440 `IDisposable`s per round were left to
  the finalizer queue.
- The parent-PID index dictionary is reused instead of reallocated each round.
- Search filtering uses `StringComparison.OrdinalIgnoreCase` instead of
  `ToLowerInvariant()` on 3 × 440 strings per keystroke.

Enumeration after these changes measures **129–137 ms**, down from ~260 ms under the same load.

### Investigated and rejected — three experiments

**`System.GC.ConserveMemory = 6` makes it *worse*.** Same code, only that switch flipped:
153MB without it, **164MB with it**. It makes the GC compact more aggressively, and
compaction needs temporary copies. Explicitly set to `0`, with the reason recorded.

> Also worth knowing: `<GCConserveMemory>` as an MSBuild property is **silently ignored** by
> the SDK — it never appears in runtimeconfig. It has to go in
> `runtimeconfig.template.json` → `configProperties`. That file now exists for this reason.

**Software rendering (`WPF_USE_SOFTWARE_RENDERING=1`) → 147MB.** If the GPU driver were the
main cost, this should have dropped a lot. It didn't, so the driver is not the culprit
despite `nvgpucomp64.dll` reporting 105MB — most of that is shared file pages.

**Minimizing the window → working set 4.7MB, private memory unchanged.** This is what ruled
out "UI rendering holds the memory" and pointed at non-managed allocations.

### Documented — `docs/MEMORY-FOOTPRINT.md`

The full breakdown, all three experiments with their numbers, and an honest statement:
**140MB is normal for a WPF application with GPU acceleration** (for comparison:
`msedgewebview2` 45MB but far simpler, `explorer` 237MB, `dwm` 420MB).

Getting below 100MB would require unloading the main window in tray mode (rebuilding UI on
demand) or changing the UI stack — both are rewrite-scale, and neither is justified by the
current data.

### Lesson recorded

An early comparison used measurements from different times and concluded enumeration got
slower (269ms → 294ms). Same-condition comparison showed the opposite (260ms → 130ms).
Comparing numbers taken under different load is worse than not comparing at all.

Tests: 1048 → 1049.

## [0.38.0] — how accurate are we, actually

A methodology release. No new user-facing feature; instead it makes the junk-detection
engine's claims **statistically honest**, and turns download-guard's remaining discipline
into enforceable code.

### Corrected — the documentation claimed "zero false positives" from n=6

`docs/README-zh.md` said: *"389 processes, 6 flagged red, all correct, zero false positives."*
The first half is a fact. The second half is a statistical illusion.

With n=6 and zero observed false positives, the Wilson 95% upper bound on the true
false-positive rate is still **~39%**. "All six were right" and "we have no false positives"
are different statements, and only the first one was earned.

`WilsonBound` now computes that bound explicitly (`UpperBound`, `MinimumSamplesFor`,
`Describe`), and the docs say what the sample can actually support:
**"no false positives observed in sample; sample size insufficient to estimate the rate."**

### Added — threshold calibration policy (`docs/JUNK-CALIBRATION.md`)

Adopts download-guard's §8.3 discipline:

| Target false-positive rate | Minimum positive samples (zero observed FP) |
|---|---|
| ≤5% (yellow) | 60 — the exact inversion is ~73 |
| ≤2% | 190 |
| **≤1% (red)** | **400** |

**Rule: below 400 positive samples, do not claim a red-tier false-positive rate below 1%.**
`RedThreshold = 60` and `YellowThreshold = 25` are now documented as **prior values, not
fitted** — visually and in code comments, so the next person reading them knows exactly
how much trust they carry. The thresholds themselves were deliberately left unchanged:
without corpus data, changing them would just be a different guess.

Note on the ≤5% row: download-guard's table says 60, which comes from the approximation
`3.84/(n+3.84)`. The exact inversion gives ~73, and n=60 actually yields a 6.0% bound.
Our implementation returns the exact value and the doc records both.

### Added — evidence-chain consistency matrix

16 cases that enumerate axis combinations and assert the result never contradicts itself:

- an axis may not be `Fail` without at least one signal on it (can't say "it's guilty"
  and then produce no evidence)
- an axis may not be `Pass` while carrying signals
- incomplete data must be `Unknown` (this is the documented contract)
- total `Fail` requires at least one `Fail` axis (score alone can't condemn)
- `Score` must be reproducible from the signals (group max, then sum)
- every signal's axis must exist in the axis list
- `Basis` must be non-empty

**This found a real defect.** `JunkAxis` documents "when `IsComplete=false`, `Verdict` must
be `Unknown`", but the identity axis computed its verdict purely from signal weight and
never consulted `hasIdentityData` — so a process with **incomplete identity data could be
marked `identity=Fail`**. Exactly the contradiction download-guard warns about: *the axis
says it's guilty, but that axis's data is missing.* Fixed: incomplete data now forces
`Unknown` (the score is still reported, for ranking).

### Added — criteria ID → contract test

download-guard's retrospective named "judgement IDs with no tests" as its biggest
engineering debt. This project already hit the same class of bug — `JunkRuleKind.PathFragment`
was once a **dead enum value**: writing it in the config file had no effect.

`JunkCriteriaContractTests` now has one case per signal ID (15 total), plus rule-kind
coverage, plus a self-check that scans the source for `new JunkSignal("<ID>"` and fails if
any ID lacks a case. Test names are the criteria IDs, so a log line can be traced back to a test.

This also surfaced a **dead branch**: `EffectiveTier` maps expired rules to `EvidenceTier.Stale`,
but every call site filters expired rules out first (`IsActive`), so that branch is
unreachable. Behavior is correct (expired rules are skipped entirely, which is safer than
participating with stale weight) — the branch is now annotated as intentionally unreachable
rather than left looking like it does something.

### Added — evidence corpus collection

You cannot calibrate thresholds later if you don't start collecting labeled samples now.

- `EvidenceCorpusStore` writes `junk-corpus.jsonl` (append-only, 32 MB rotation, corrupt
  lines skipped, failures silent — it is auxiliary data and must never affect detection).
- Every red verdict records the grade, score, and full signal snapshot.
- Labels, by trustworthiness: `user_rejected` (user said "not junk" — the most reliable
  false-positive label), `user_disposed` (user actually ended it), `auto_red_unconfirmed`.
- `mempilot corpus stats` reports sample counts and, crucially, **what may currently be
  claimed** — it prints "insufficient to support a ≤1% claim" until there are 400 samples.

### Guard

`JunkEvidenceConsistencyTests` (16) + `JunkCriteriaContractTests` (25) +
`WilsonBoundTests` (13) + `EvidenceCorpusStoreTests` (10).

Tests: 974 → 1048.

## [0.37.0] — ComfyUI now knows it is ComfyUI

A core-capability release, driven by two weeks of real usage data rather than a feature list.
The headline: **one classification mistake was quietly corrupting four features**, and the
code had a comment admitting it.

### Fixed — AI generation launched via `python` was classified as a dev tool

`python` and `pythonw` are in `DevToolNames`, and the dev-tool branch ran *before* the AI
branch. So every ComfyUI / SD WebUI / InvokeAI started through `python.exe` was labelled a
development tool. `AiToolNames` and `AiPathFragments` match process name and executable
path — neither can match a `python.exe` running `main.py`.

The compromise was documented in the code (`SceneDetector.cs`): *"python running a diffusion
model will not be recognised by classification, but it will trigger a VRAM session"* — the
VRAM heuristic was a patch standing in for identity.

The classifier now reads the **command line**, which was already being collected and used
only for display:

- Command line names a known framework (`comfyui`, `stable-diffusion`, `sd-webui`,
  `automatic1111`, `invokeai`, `fooocus`, `koboldcpp`, `llama-server`, …) → **strong
  evidence, decides on its own**. (First attempt weighted it at 40 against a threshold of
  60 — a single strong signal could never pass, so ComfyUI stayed misclassified. Strong
  evidence must not be averaged away by a threshold.)
- Otherwise a weighted score for generic interpreters (`python`/`node`/`java`): model
  directories +30, VRAM ≥2 GB +30, actually busy +20, threshold 60, and at least one
  structural signal required — "busy" alone never decides.
- Non-AI script markers (`-m pip`, `pytest`, `manage.py`, `jupyter`, `flask`, …) veto the
  AI path outright.

Verified on the real machine: 41 interpreter processes (node/java/python/pythonw) all stay
`DevTool` — nothing was promoted to AI without evidence.

**Consequences that are now fixed**: scene scoring's AI signals (`AiProcessResident` /
`AiGpu` / `AiBusy`) could never fire; AI session logs recorded only `python` with no way to
tell what was running; trim protection worked via `Workload=Work` by accident rather than
`Ai` by design.

### Added — AI identity shown in session logs and scene reasons

`ProcessInfo.AiIdentityName` carries "what the user is running" (`ComfyUI`) rather than
"which executable" (`python`). AI session summaries now record `ComfyUI (python)`, and the
classifier's `CategoryReason` names the evidence (`ai_interpreter[cmd:comfyui]`) so a
decision can be explained after the fact.

### Added — AI-active trim guard, symmetric with the game guard

Games already had a tightened tier (L1 only, no visible window, CPU < 1%, IO < 256 KB/s).
AI generation had nothing. That matters because diffusion runs are often **CPU-idle while
waiting on the GPU** — exactly the "looks like it isn't doing anything" window where a trim
is most harmful: the model and tensors get pushed to the page file and have to be read back.

`DisposalContext.AiActive` + `TrimSelection.IsAiActive` now mirror the game path.
`DisposalCoverageTests.BatchTrimCallers_PassAiState` guards every batch-trim call site; it
immediately caught four call sites that had not been wired (the same "parameter added but
not connected on the automatic path" defect as v0.30/v0.31).

### Fixed — `PurgeStandby` was the first action during commit pressure, where it does nothing

Measured over 2026-11-20 … 12-06 from the audit log:

| Action | Runs | Median yield |
|---|---|---|
| `PurgeStandby` (clear standby list) | 13 | **−102 MB** |
| `FloorTrim` (compress working sets) | 113 | **+522 MB** |

Clearing the standby list only moves physical pages — it does not lower commit, so under
commit pressure it is pure delay. The state machine also only escalated on *failure*
(`!ok`), not on *success with zero yield*, so a useless run still occupied the 2-minute
recheck window.

Now: commit-pressure triggers go straight to safe-subset trim; the purge yield is recorded
and a zero/negative result skips it next time; and a successful-but-zero purge escalates
immediately. `PurgeStandby` keeps its one legitimate use — physical memory low while commit
is healthy — and that path is unchanged.

### Fixed — memory counters were read twice per process

`CollectMemory` assigned `p.WorkingSet64` / `PrivateMemorySize64` / `PeakWorkingSet64`
(and more), then overwrote all of them with `K32GetProcessMemoryInfo`. The first block was
pure waste, and each `Process` property issues its own query without caching. Enumeration
of ~440 processes now measures a median of 85 ms. `VirtualBytes` / `PeakVirtualBytes` keep
their .NET source — the K32 structure does not expose virtual address space totals.

### Guard

`AiIdentityClassificationTests` (27 cases) pins the ordering — reverting the AI branch
behind the dev-tool branch turns five of them red, which was verified by actually doing the
revert. It also pins the weight constants as a behaviour contract, and asserts that
`ffmpeg` is no longer AI *by name* (it is a general-purpose transcoder used by OBS and
plain format conversion).

Tests: 924 → 974.

## [0.36.2] — release verification can name a version, and no longer lies about missing releases

A tooling patch. `tools/verify-release.ps1` could already verify "the release exists and has
all three assets", but only for the *latest* tag or *HEAD's* tag — it could not verify the
version you just released. It also returned success when the release did not exist.

### Added — `-Version` parameter

    powershell -File tools/verify-release.ps1 -Version v1.2.3

Verifies the given version's release and takes precedence over `-Mode`. `-Mode latest` and
`-Mode head` keep their existing behaviour, so the two existing wharf test chains
(`release` / `release-head`) are unaffected.

Why not just use `latest`: when re-releasing an older version, or when a newer tag appeared
right after, `latest` verifies the wrong object.

This is the data source for the wharf `flows.release.assert` chain: the wharf release gate
used to trust the provider's exit code alone, but `publish-release.ps1` ends with
`gh workflow run release` — exit 0 means "dispatched", not "published".

### Fixed — a missing release reported success

`gh release view` on a non-existent release writes to stderr and exits non-zero. With
`$ErrorActionPreference = 'Stop'`, PowerShell turned that native stderr into a terminating
error *before* the `if (-not $release)` check, and the process then exited **0**.
Measured: `-Version v9.9.9` printed the gh error and the caller saw `EXIT=0`.

The script now uses `$ErrorActionPreference = 'Continue'`, captures `$LASTEXITCODE`
explicitly, and fails closed. Verified: `-Version v9.9.9` now returns `EXIT=1` with
`FAIL: no published release for v9.9.9 (gh exit 1)`.

This is the same class of defect the script exists to prevent: exit code != result.

### Verified

    -Mode latest        EXIT=0   (v0.36.1 published, 3 assets)
    -Mode head          EXIT=0   (HEAD on v0.36.1)
    -Version v0.36.1    EXIT=0   (RELEASE VERIFIED (version))
    -Version v9.9.9     EXIT=1   (FAIL: no published release)   <- the one that matters

## [0.36.1] — the status bar belongs to you, not the background scanner

A one-fix patch. v0.36.0 shipped with a defect that only shows for a second at startup,
which is exactly why it survived review.

### Fixed — background catalog scan stole the status bar

`MainViewModel`'s constructor unconditionally starts a background scan of the installed-program
catalog. Its progress callback wrote to `Status` — the *action* track, reserved for feedback
from things you did, and holding a 60-second priority window over refresh noise. So on every
launch the status bar briefly showed "程序清单：注册表 N 条" and pushed any real feedback out
of the way.

The scan now writes through `RefreshStatus`, the refresh-noise track it belongs to. The
manual "rebuild catalog" button still writes `Status`, which is correct — that one *is* a
user action.

This also caused a flaky CI failure that had nothing to do with the feature under test: the
golden tests assert two-track semantics, and the background scan landing inside their
assertion window overwrote the expected text. It reproduced only under CI's parallel
Debug+coverage run, never locally. The test fixture now constructs the view model with
`backgroundScan: false`.

### Guard

`BackgroundScan_WritesRefreshTrackNotActionTrack` scans the source and rejects `Status =`
inside the background scan path. Verified by reverting the fix: the guard goes red
immediately.

Tests: 923 → 924.

## [0.36.0] — no UI text is a logic key anymore

A refactor release. No new features — instead, two silent bugs that only appear *after*
you switch language, plus the guard that stops the pattern from coming back.

### Fixed — period reminders vanished in any language but Chinese

`MainViewModel` decided "is this a period reminder?" by checking
`title.Contains(UiStrings.Get("Habit_Period"))`. The engine generates Chinese titles;
`UiStrings.Get` returns the *current* language's translation. On English or Japanese
the comparison could never match, so the period-reminder feature silently disappeared —
no error, no log line, just an empty card.

The engine now raises a `Notice` event carrying `AlertNotice(Code, Title, Message, Warning, Args)`.
`Code` is a stable constant (`habit_hint` / `commit_tight` / `commit_critical` /
`engine_unhealthy`) independent of language. The legacy `Alert` event still fires in
parallel, so existing subscribers are untouched; both are raised through one `RaiseAlert`
helper so the two paths cannot drift.

### Fixed — column layout settings died on language switch

`IdForHeader` resolved a column's persisted id by comparing the header text against
`UiStrings.Get(key)`. After a language switch the rendered header still showed the *old*
translation, so the comparison failed and every saved width / visibility setting was
discarded.

`DataGridColumn` is not a `FrameworkElement` and has no `Tag`, so the fix adds a
`Helpers.ColumnId` attached property and tags the 18 persistable columns with stable ids
in XAML. `IdForColumn` reads the attached property first; text matching remains only as a
fallback for configs written before v0.36.

### Changed — every decision-log entry carries a stable `code`

The remaining `DecisionEntry` records without a code now have one (38 codes total), and
both the Chinese and English dictionaries gained the matching templates — 794 keys, kept
structurally identical between the two languages. `DecisionCodeCoverageTests` fails if any
code is missing from either dictionary.

New codes cover lease lifecycle (`lease.started` / `returned` / `expired` / `eroded` /
`restored`, `lease.plan_feasible` / `plan_shortfall`), mode switching (`mode_switch.auto` /
`suppressed` / `storm` / `resumed_suspended`), commit relief (`commit_relief.action` /
`l3_closed` / `l3_failed` / `dismissed` / `cooldown` / `user_absent`), commit and growth
watch, scene shadow and rule promotion, and `diag.k32_broken`.

Two explicit `no-ui-logic-key` exemptions remain, each with a stated reason: the
`RuleAudit` weekly report (its body is generated structurally by `RuleHygiene`, no fixed
template) and the generic `RaiseNotice` pass-through (title and text come from the caller).

### Guard

`NoUiTextAsLogicKeyTests` scans every source file and rejects `UiStrings.Get` inside
`Contains` / `==` / `StartsWith` / `EndsWith`. Fallback paths may opt out with an explicit
`no-ui-logic-key` marker — limited to backward compatibility — so new logic cannot drift
back to comparing display text.

Tests: 923.

## [0.35.0] — four more languages, and three defects found while taking screenshots

This release started as "polish" (hotkey / compact mode / tray icon) and turned out
different: **all three already existed.** Hotkeys are configurable since v0.19, compact mode
has its own window, and the tray already shows memory in its tooltip. What the screenshots
exposed were real defects instead.

### Fixed — `FileVersion` was frozen at 0.32.0

`MemPilot.App.csproj` hard-coded `<AssemblyVersion>0.32.0.0</AssemblyVersion>` and
`<FileVersion>0.32.0.0</FileVersion>` while only `<Version>` was bumped each release. So
`MemPilot.exe`'s properties dialog reported **0.32.0** even when running 0.34.0 — a user
checking "did I install the right build?" got the wrong answer.

Both are now derived from `<Version>` by the SDK. Verified after rebuild:
`FileVersion 0.34.0.0`, `ProductVersion 0.34.0+7f1bd0b`.

### Fixed — English UI leaked Chinese in two places

1. **A hard-coded sentence in XAML.** The "Daily maintenance" card's body text was written
   directly in `MainWindow.xaml`, so it rendered as Chinese on the English UI. Moved to
   `Home_MaintenanceNote`.

2. **11 decision codes had no message templates.** `DecisionText.Render` falls back to the
   raw `Reason` when no template exists — correct for legacy records, but it made "forgot to
   add the key" invisible: compiles, tests pass, no UI error, only visible in English.
   Added templates for `ai_session.*`, `auto_optimize.*`, `commit_relief.game_guard`,
   `floor_trim.game_guard`, `floor_trim.critical_during_game`, `lease.auto_cancelled`,
   `lease.auto_enabled`, `trim.skipped_game_running`.

### Added — four more languages, with an honest coverage number

`WpfStrings.Supported` now lists six: zh-CN, en, ja, ko, de, ru. The language picker is
driven by `Tag` instead of a hard-coded index, so adding a language is a XAML-only change.

**Coverage is not uniform, and the docs say so.** `docs/I18N.md` states plainly that
ja/ko/de/ru are at **5.7% (44 of 770 keys)** — navigation, buttons and tray only; everything
else falls back to English. That is not "supports Japanese", it is "Japanese is usable and
never shows Chinese".

The fallback chain took two attempts to get right:

- **First attempt: resolver-only fallback.** `UiStrings.Resolver` returned the English string
  when the key was missing. This worked for code-behind text but **not for XAML**:
  `{DynamicResource Key}` only searches the current dictionary and does not consult the
  resolver, so every missing key rendered as **blank**. Real-machine result: switching to
  Japanese left the whole page of card titles and buttons empty.
- **Fix:** the English baseline is merged into the current dictionary via
  `MergedDictionaries`, so `DynamicResource` finds it natively.

The fallback target is **English, never Chinese** — a non-Chinese user seeing Chinese means
the i18n work failed.

### Added — tray menu shortcuts

The tray menu was Show / Refresh / Exit. Added **Trim idle working sets** and **Compact
view**, reusing the existing `Optimize_Click` and `Compact_Click` paths rather than adding
parallel implementations.

### Tests

920 passing (was 912). New: 8 `LocalizationParityTests` (declared languages have files,
translated keys exist in the English baseline, no empty values, English is the most complete,
non-Chinese languages fall back to English, prefix resolution, core navigation keys present).

Two existing guards were tightened, not weakened: they now skip the language picker, because
a language name must be written in its own script (简体中文 / 日本語 / 한국어) — that text is
identical in every UI language and is not the "English UI shows Chinese" defect.

## [0.34.0] — credibility assets: audit export, reproducible benchmark, signing policy

The theme of this release is **making claims checkable by other people**, not adding features.
Every item below exists so a skeptic can verify something without trusting the author.

### Added

- **`mempilot audit export`** — turns `decisions.json` / `audit.json` into a human-readable
  Markdown report: reasons grouped by frequency, processes ranked by how often they were
  evaluated, actual disposal actions with memory deltas, and a **complete unfiltered timeline**.

  This answers the question due-diligence actually asks: *"what did it refuse to do, and why?"*
  Refusals outnumber actions in the report by design — that is the safety boundary working,
  not a failure. Raw JSONL cannot answer this without hand-written `group by`.

  - Read-only by construction: writes nothing (unless `--out`), never constructs
    `UsageRecorder`/`GpuRecorder` (their constructors prune), no network.
  - Branches **before** the single-instance mutex, so it runs concurrently with the GUI.
  - `--format json` for downstream analysis, `--data-dir` to point at another profile.
  - Empty data produces "no records" rather than fabricated content.

- **`tools/benchmark.ps1` + `docs/BENCHMARK.md`(.en)** — a script anyone can run to test the
  three core claims on their own machine: cache purging moves physical availability only,
  commit does not follow; only closing processes lowers commit; competing tools also only
  achieve the first.

  Measurements come from Windows' own counters. MemPilot is the **subject under test, never
  the instrument** — a tool should not grade itself.

### Fixed — a measurement artifact that would have produced a false claim

The first version of the benchmark derived commit from
`Win32_OperatingSystem.FreeVirtualMemory`. A purge then showed `available +0.70 GB` and
`commit −0.76 GB` — nearly equal and opposite, which reads as "purging cache lowered commit".

It was an artifact. `FreeVirtualMemory` is **free virtual address space**, not commit
headroom; freeing physical pages also frees address space, so both figures necessarily move
together. After switching to `\Memory\Committed Bytes`, the same operation went from
`−0.76 GB` to `+0.38 GB` — **the sign flipped**.

Had this shipped, the project's own headline claim would have been contradicted by its own
benchmark. The judgement rules are now deliberately conservative: a 0.25 GB noise floor, only
a commit *decrease* counts as "freed", and when the data does not support a conclusion the
script prints **Inconclusive** instead of a number that looks good.

### Added — signing policy, and a corrected view of SignPath eligibility

- **`docs/CODE-SIGNING-POLICY.md`** — the public policy SignPath requires: what gets signed
  (only the single-file exe; the zip cannot be Authenticode-signed), that the binary must come
  from CI and never a local build, the Author/Reviewer/Approver roles, and what a signature
  does and does not guarantee.

- **`docs/SIGNING.md` corrected.** It previously implied SignPath needs community traction.
  Verified 2026-12-04: **SignPath has no star or download requirement.** The real conditions
  are an OSI license, active maintenance, an existing release, no proprietary code, a public
  privacy policy, and a public code-signing policy — all of which MemPilot now meets. The
  application text is written out ready to paste.

### Tests

- 907 passing (was 893). New: 14 `AuditReportTests` covering reason normalisation, grouping
  across differing numeric values, sample caps, Markdown pipe escaping, memory-delta
  rendering, and two regression guards — *the report must show real text rather than the
  normalised key*, and *the timeline must not drop entries*.

## [0.33.0] — distribution: auto-update, installer, first winget manifest

### Added

- **Auto-update (opt-in, off by default).** Settings → 自动更新检查. This is the product's
  only resident outbound request; when enabled it makes exactly one call —
  `GET api.github.com/repos/.../releases/latest` — and sends no machine identity, no token,
  and no usage data. Download and replacement always require an explicit click.

  The security boundaries are pure functions with their own tests, because they are the whole
  argument for trusting an auto-updater:

  | Boundary | Behaviour | Test |
  |---|---|---|
  | Version comparison | Numeric segment compare, never string compare (`0.9.0 < 0.10.0`); unparseable input is refused, never guessed | `UpdateLogicTests` |
  | Downgrade protection | Only a **strictly** newer version is offered; same or older is refused | `UpdateLogicTests` |
  | Checksum verification | Downloads are verified against the release's `SHA256SUMS.txt`; a missing entry means refuse, not "skip verification" | `UpdateLogicTests`, `UpdateServiceTests` |
  | Failed download cleanup | A checksum mismatch deletes the file; no half-finished binary is left behind | `UpdateServiceTests` |
  | Self-replacement | A generated `.cmd` waits for the old PID, backs up to `.old`, copies, restarts, and **rolls back on any failure** | `UpdateInstallerTests` |
  | Never force-kill | If the old process does not exit within ~30 s the script gives up (exit 3) instead of calling `taskkill /f` and destroying the user's unsaved work | `UpdateInstallerTests` |

  The replacement script is ASCII-only and CRLF-normalised on purpose: Windows PowerShell and
  `cmd` both mis-parse non-ASCII UTF-8, and a script with only LF endings breaks `goto`/labels.

- **`tools/check-runtime.ps1` — pre-launch .NET 10 Desktop Runtime check.** A
  framework-dependent build fails inside apphost *before any of our code runs*, so the user
  would see a native error dialog instead of guidance. The script checks the documented
  registry keys with `dotnet --list-runtimes` as a fallback, then prints two concrete options
  (install the runtime, or use the self-contained build). Exit codes: 0 installed / 1 missing /
  2 script error. Both branches were verified on a real machine this session.

- **`installer/mempilot.iss` — Inno Setup installer.** Per-user (`PrivilegesRequired=lowest`,
  no UAC), installs to `%LOCALAPPDATA%\Programs\MemPilot`, optional run-at-startup via HKCU and
  optional desktop icon. It does **not** bundle the runtime (that would push the package past
  60 MB); instead it detects a missing runtime at the ready page and offers the download page.
  On uninstall it asks before deleting `%APPDATA%\MemPilot`, because that directory holds the
  decision log and history that make the tool auditable.

- **`tools/gen-winget-manifest.ps1` + `.github/workflows/winget.yml` — winget, prepared
  properly this time.** The manifest generator takes the hash from the *published* asset
  (never a local build) and refuses to overwrite an existing version directory. The workflow
  runs `wingetcreate update --submit` on `release: published`, and skips with a warning rather
  than failing when `WINGET_TOKEN` is absent, so a missing secret never blocks a release.
  `manifests/.../0.33.0/` is generated with schema 1.10.0.

### Fixed

- **`Combined Page List` was a duplicate of `Standby List`.** `CleanCombinedPageList()`
  called `MemoryPurgeStandbyList`, so selecting it in the cache page cleaned exactly the same
  region as the standalone `Standby List` item — two checkboxes for one effect. The real
  page-combining cleanup already existed separately as `Combined Memory`
  (`SystemCombinePhysicalMemoryInformation = 130`). The duplicate enum member, its checkbox,
  and its locale keys are removed. Old command-line scripts passing `/combinedpagelist` now
  fall through instead of silently running a standby purge under a different name.

- **`Combined Memory` was silently dropped on elevation.** `MainWindow.SettingsPage` built the
  restart arguments with `areas.Select(a => "/" + a)` (enum name), while `RunConsoleMode`
  matched a hand-written switch. `CombinedMemory` produced `/CombinedMemory`, which no case
  matched: a non-admin user who checked it, confirmed the UAC prompt, and re-launched got a
  cleanup that skipped it — no error, no notice.

  The two tables are now one: `MemoryAreaCli` is the single mapping in both directions. Adding
  an enum member without mapping it throws, and `MemoryAreaCliTests` walks
  `Enum.GetValues<MemoryArea>()` so it fails in CI instead.

### Changed — a claim in the docs was not true

- **winget was never submitted.** The README said "manifest is in this repo, submission in
  review; usable from the next release". Searching `microsoft/winget-pkgs` for any MemPilot PR
  returns zero, and the author has no PRs there either — the package has never existed.
  `winget install ShuiQiongChuYunQiShi.MemPilot` would simply fail to find it. Both READMEs now
  say the manifest is prepared but not submitted.

- **Added the roadmap and the competitive review it came from**: `docs/ROADMAP-v0.33-plus.md`
  (+ `.en.md`) and `docs/COMPETITIVE-REVIEW-2026-12-04.md` (+ `.en.md`). Both record the
  verified facts (0 stars, 3–5 downloads per release, no winget submission, unsigned, no
  installer, no auto-update, 2 languages) so later work does not start from memory.

### Tests

- 893 passing (was 835). New: 7 `MemoryAreaCliTests` (mapping round-trip and uniqueness),
  25 `UpdateLogicTests` (version comparison, downgrade refusal, checksum parsing),
  16 `UpdateServiceTests` (fake HTTP: HTTP failure, malformed JSON, missing assets, missing
  checksums, checksum mismatch cleanup, 24 h throttle, opt-in gating), and 10
  `UpdateInstallerTests` (no force-kill, backup-before-overwrite, rollback on failure,
  ASCII-only, CRLF).

## [0.32.0] — a read-only snapshot interface for external tools

### Added

- **`--metrics --json [--pretty] [--top N]`.** A one-shot, read-only machine snapshot for
  other programs to consume: memory, VRAM, and per-process RSS/category. Before this, there
  was no standard interface — `/api/status` only covered memory, `--mcp` only exposed three
  lease tools, and the JSONL files had no schema.

  ```
  MemPilot.exe --metrics --json [--pretty] [--top N]
  ```

  - Prints once and exits. No GUI, no admin, and it **runs concurrently with the GUI** — the
    branch sits before the single-instance mutex, same as `--mcp` and `lease run`.
  - stdout carries only JSON; errors go to stderr.
  - Exit codes: `0` ok, `1` collection failed, `2` bad arguments.
  - `--top N` defaults to 20, `0` means all, capped at 500.

  Read-only by construction: it does **not** construct `UsageRecorder` / `GpuRecorder` /
  `GpuMonitor` (their constructors prune, their writes append JSONL), loads the program
  catalog with `TryLoad` rather than `LoadOrBuild`, and writes no files.

  Contract details that matter downstream: unavailable values are `null`, never `0`
  (`GpuMemorySnapshot.UsedBytes` is already `long?`; writing `0` would make a consumer read
  "can't measure VRAM" as "VRAM is empty"); `category` is the `ProcessCategory` enum name,
  not a number; `schemaVersion` is its own constant (`1`) and does not track the app version.

  Verified on a real machine: 389 processes, single-line pure JSON that `JSON.parse` accepts,
  `--top 5` → 5 entries with `truncated.processes=true`, `--top 0` → 509 entries,
  unknown/out-of-range arguments → exit 2, and a concurrent call while the GUI was running
  (PID 142748) returned exit 0 without disturbing it.

### Changed — documentation caught up

The Chinese README had been frozen at v0.22.0 while nine releases shipped. It now covers
v0.23–v0.32: the lease CLI and MCP server, the single safety gateway, the four-axis junk
evidence engine, the game-mode tightening tiers, the AI-session threshold changes, scheduled
memory housekeeping, and the new `--metrics` interface. The English README gained the
`--metrics` section plus the signature-verification bug, the single-gateway change, and the
evidence-based junk recognition.

`ARCHITECTURE.md` gained six services (`DisposalGuard`, `AutoMemoryScheduler`,
`JunkEvidenceEngine`, `ProcessFamilyMap`, `VerifiedProcessWhitelist`, `AiSessionDetector`),
had its "TrimSelection is the single source of truth" line corrected (it is a thin wrapper over
`DisposalGuard` now), its release section rewritten for the wharf approval chain, and a new
section on why `--mcp` / `lease run` / `--metrics` must branch before the single-instance mutex.

`NOTIFICATION-POLICY.md` gained the game-mode fourth tier (with the 2026-11-30 network-drop
incident as background) and the AI-session notification changes, including the knock-on effect
where a misread game used to disable commit relief.

### Changed — the docs guards themselves

`DocsGuardTests` had two assertions that hard-coded old values (`~440 KB`, `v0.22`), so every
normal release turned them red. They now assert the *intent* instead: that a `~N KB` magnitude
is present, and that the Chinese doc declares the minor version read from the `.csproj`. The
guard still fails when the doc drifts from reality — it just no longer fails on a healthy release.

Tests: 818 → 835.

## [0.31.0] — making the promised features actually run

### Context

Two user reports started this release: "it says my AI session ended while I was playing a
game", and "resident-junk detection doesn't feel any better than before". A line-by-line audit
found **neither was a tuning problem — both were features that were written but never wired
up**. Twenty such defects were found, nine of them safety bypasses.

Measured on the real machine before this release:

| Symptom | Evidence |
|---|---|
| Source-guard test was falsely green | `Assert.Contains("guard:", file)` passes if *any* line in the file has it; that file had 3 `Execute` calls and only 1 passed `guard:` |
| 9 disposal paths bypassed the safety gateway | including the junk card's **L4 force-kill** and both AutoCleanup paths |
| Batch trims ignored game state and hysteresis | `TrimSelection.ExplainUnsafe` built its context without `GameActive` or `LastPostTrimBytes` |
| EcoQoS never applied | `applyEcoQos` had 8 call sites, **0 passed `true`** |
| Junk evidence engine was dead code | 3,886 advice records, **100% from the built-in 12-name list**, zero new findings |
| Signature verification never worked | see below |
| AI sessions misread games | 9 of 129 "AI session started" events were dominated by DeltaForce at 8.0–8.6 GB |
| 7 config options were write-only | `AutoOptimizeEnabled: true` sat in config.json while no code ever read it |

### Fixed — the signature verification bug

`TrustVerifier` used GUID `00C563FB-7BA5-4AD6-B3C7-C737F60ABC5D`, which is
**`DRIVER_ACTION_VERIFY`** (the *driver* verification policy), not
`WINTRUST_ACTION_GENERIC_VERIFY_V2` (`00AAC56B-CD44-11D0-8CC2-00C04FC295EE`).

Verifying a user-mode exe with the driver policy returns `0x800B0109 CERT_E_UNTRUSTEDROOT` for
**every** file — including `svchost.exe`, which `Get-AuthenticodeSignature` reports as `Valid`.
So `SignatureVerified` was always false and `SignatureSubject` always empty, which meant the
junk engine's identity axis was always `Unknown`, which meant **the four-axis evidence engine
could never reach a red verdict**.

This bug had been present since signature verification was first added. It only surfaced when
this release started replaying real enumerations. After the fix: **0 → 29 of 40** real processes
report a signature.

### Fixed — safety bypasses

`CleanupEngine.Execute`'s `guard` parameter went from optional to **required**, so a missed
call site is now a compile error. The compiler immediately listed nine:

- `MainWindow.ReliefCard.cs` — junk card's L3 close and **L4 force-kill**
- `ResidentEngine.AutoActions.cs` — AutoCleanup L1 and L3
- `MainViewModel.CleanupPage.cs` — sweep plan execution and batch disposal
- `MainViewModel.Lease.cs` — lease L2 suspend
- `MainViewModel.Relief.cs` — commit-relief L3 close
- `CleanupEngine.SuspendTimed` — timed suspend had no guard at all
- `MainWindow.SettingsPage.cs` — "trim now" only blocked exclusive fullscreen
- `MainViewModel.MakeRoom.cs` — make-room execution

### Fixed — features that were promised but inert

- **Batch trims now see game state and growth hysteresis.** `TrimSelection` builds its
  `DisposalContext` with `GameActive` and `LastPostTrimBytes`; all callers pass them.
- **EcoQoS is applied on automatic batch paths**, with a stricter gate than trimming (no window,
  CPU < 1%, IO < 256 KB/s, and not a work/AI/entertainment process) — EcoQoS is a persistent
  scheduling change, unlike trimming.
- **All 7 dead config options now do something:** `AutoOptimize*` drive the new
  `AutoMemoryScheduler` (purges the low-priority standby list only — no trimming, no soft-fault
  cost) with a settings-page UI; `AiModeMin*` gate the switch to AI mode (falls back to Balanced
  when resources are short); `UnusedNoIoSeconds` converts to an observation count.

### Added — junk recognition actually uses evidence

- **`JunkAdvisor` gains an evidence channel.** `JunkEvidenceEngine` red verdicts now enter the
  advice candidates alongside the deterministic channel (Bloatware / orphan). `Unknown` never
  enters — insufficient data is not a guess.
- **`ProcessFamilyMap`** — the process-domain analogue of download-guard's `NameNormalizer`.
  `wpscenter`/`wpscloudsvr`/`wpsupdate` collapse to the `wps` family, so one rule covers every
  variant and the behaviour ledger aggregates at family level instead of per-variant.
- **`VerifiedProcessWhitelist`** — the analogue of DG's `VerifiedWhitelist`. A hit is a hard
  `Pass`, not a score deduction. Only system components and driver/peripheral services are
  listed; third-party software is deliberately excluded.
- **Startup entries are no longer junk evidence on their own.** The old rule ("registered for
  autostart → +25") flagged NVIDIA, input methods and cloud drives. Now it takes autostart **and**
  no window **and** zero interaction today.
- **Red verdicts require identity evidence.** Calibrating on real data showed that
  behaviour ("it isn't working") and lifecycle ("it has been resident a long time") are the *same
  observation* for a windowless idle process — they cannot count as two independent pieces of
  evidence. Without this, tailscaled / wharf / chrome were all flagged.

Real-data replay (40 processes, deduplicated by name):

| | Before | After |
|---|---|---|
| Red verdicts | 0 | **4 — all correct** (wps, wetype_server, wetype_update, wetype_renderer) |
| Green verdicts | 11 | 11 |

### Fixed — AI sessions no longer misread games

- `AiSessionDetector.Push` takes the set of processes that are *not* AI (games, launchers,
  anti-cheat). A game as the dominant VRAM consumer no longer starts a session; if it becomes
  dominant mid-session, the session ends with the reason recorded.
- Thresholds scale with total VRAM: `max(8 GB, total × 50%)`. A 17 GB card moves to 8.5 GB, which
  clears DeltaForce's 8.0–8.6 GB band; 8 GB cards keep the old behaviour.
- **The commit-relief interlock is broken.** `CommitReliefPolicy` used to veto everything on
  `AiSessionActive`. When a game was misread as an AI session, relief was silently disabled at
  exactly the moment the game needed it most. The veto now requires `AiSceneConfirmed` (the scene
  detector's verdict, which weighs process category, GPU utilisation, input activity and
  anti-cheat presence).
- `SceneSignals` gains an `AiSessionActive` signal (+20), covering AI tools that run diffusion
  models without being classified as `AiImageVideo`.

### Fixed — other real bugs

- `GpuMonitor` only set `EndUtc` when sampling was disabled and never cleared `_current`, so
  "AI session ended" fired on **every tick** afterwards. New `AiSessionDetector.Abandon()`.
- `JunkEvidenceEngine.BestTier` used `Max((int)Tier)` and therefore returned the *weakest* tier.
- `JunkRuleKind.PathFragment` was a dead enum value — rules written against it never matched.
- Removed dead code: `MainViewModel.AiSessionActive`, `GpuMonitor.AiSessionActive`,
  `SceneSignals.ForegroundName`, the `AuditChanged` event (zero subscribers).

### Changed — the guards themselves

`DisposalCoverageTests` was rewritten from file-level substring checks to **per-call-site
assertions**: find every call expression, split its arguments by bracket matching, and require the
mandatory parameter in that same call. The new version immediately caught a call site the rewrite
had missed.

`ConfigSemanticsTests` gains a reflection guard: every `AppConfig` property must be read somewhere
outside `Models.cs`, with exceptions listed explicitly and justified.

Tests: 752 → 814.

## [0.30.0] — one safety gateway, no more bypass routes

### Context
v0.29.0 fixed the game-stutter incident on three paths (one-click trim, floor trim, commit
relief). A follow-up audit found **the same defect on four more**: the make-room planner, the
home "reclaim idle working sets" button, mode-driven auto cleanup, and auto junk sweep. The root
cause was structural — safety rules were re-implemented inside every disposal entry point, so
fixing one left the others broken, and any new entry point would have been broken too.

Measured on the real code before this release:

| Entry point | Excludes games | Excludes AI | Checks workload | Checks ModeKeep |
|---|---|---|---|---|
| One-click trim | yes | yes | yes | yes |
| Floor trim | yes | yes | yes | yes |
| Make-room planner | **no** | **no** | **no** | **no** |
| Home "reclaim" | **no** | **no** | **no** | yes |
| Auto cleanup | **no** | **no** | **no** | yes |
| Auto junk sweep | fullscreen only | **no** | **no** | **no** |

### Added
- **`DisposalGuard` — the single safety gateway.** One pure function decides whether a process
  may be trimmed / suspended / closed / killed, in a fixed order: identity → category →
  workload → mode → game activity → in-use → lease caller → growth hysteresis. Safety invariants
  (protected, system, service, category, lease caller, foreground, audio) can never be overridden;
  preferences (workload, mode, whitelist, hysteresis) can be overridden by an explicit manual
  action.
- `TrimSelection.ExplainUnsafe` and `JunkSafetyFilter.IsEligible` are now **thin wrappers** over
  it, so the two implementations that had already drifted apart (one checked `ModeKeep`, the
  other did not) can no longer diverge.
- **`CleanupEngine.Execute` takes an optional `DisposalContext`.** Automatic and batch paths must
  pass it; a rejection is written to the audit log instead of acting.
- **`DisposalCoverageTests`** — source-level guards asserting every `TrimWorkingSets` / `Execute`
  caller goes through the gateway, and that the old hand-written exclusion chains cannot return.

### Fixed
- **Make-room planner could close the game you were playing.** Its exclusion list had no
  `Game` / `GameLauncher` / `AiImageVideo` and ignored workload and `ModeKeep`. Clicking
  "make room" requires focusing MemPilot's window, which makes the game no longer the foreground
  process — so the one guard that existed stopped applying.
- **Home "reclaim idle working sets" bypassed every check.** It iterated `UnusedCandidates` and
  called `Execute` directly; `UnusedDetector`'s candidate filter also lacked `Game` / `AiImageVideo`.
- **Auto cleanup ignored game activity.** Game mode's `CleanPatterns` includes `ollama`/`comfyui`;
  AI mode's includes `steam`/`epicgames` — those were gracefully closed while the game or AI job
  was running.
- **Auto junk sweep still only checked exclusive fullscreen**, though its own comment claimed it
  matched commit relief (which had moved to `IsGameActive` long before).
- **Commit relief did not tighten during games** — only floor trim did. Both now share
  `TightenForGame`.
- **`RefreshIntervalSeconds` never took effect.** It was read once in the constructor;
  `SetIntervalSeconds` had zero callers, so the settings page's "restart so the new interval takes
  effect" comment was false — a full app restart was required. `Start()` now re-reads it.
- **An empty string in `Blacklist` marked every process as blacklisted** (`Name.Contains("")` is
  always true), which could lead to L4 kill suggestions. Blank entries are now ignored.
- **`IsBlacklisted` overwrote user feedback every refresh** (`=` instead of `|=`), unlike
  `IsWhitelisted`.
- **`ProtectedNames` only matched the exact extension-less process name**, so writing
  `Foo.exe` or a path fragment silently did nothing — the same "looks protected, isn't" trap as
  the incident. Now accepts exact name, name with `.exe`, or a path fragment.
- **"Continue trimming" skipped the lease-caller exclusion**, compressing the process tree the
  lease was making room for.

### Changed
- **EcoQoS + memory priority applied before trimming.** `SetEcoMode` and `SetMemoryPriority`
  already existed but were only reachable from the context menu. Trimming now lowers the target's
  scheduling priority first, so pages rebound more slowly and repeated trims drop — the same
  approach TrimFlow takes. Failure is non-fatal.
- **Growth hysteresis (+8 MB).** A process whose working set has not grown more than 8 MB since
  its last trim is skipped, avoiding repeated page-table walks on dormant processes.

### Tests
- 752 passing (new: `DisposalGuardTests` 33, `DisposalCoverageTests` 8, `ConfigSemanticsTests` 8).

## [0.29.1] (not released separately) — keep reclaiming in game mode, just far more carefully

### Changed
- **Game mode no longer means "do nothing".** v0.29.0 stopped all floor trimming while a game was
  active (except the critical tier). That was safe but wasteful: the safe subset already excludes
  `Game` / `GameLauncher` / `AntiCheat` / system / driver / `Unknown`, so what remained was genuine
  idle background — updaters, cloud sync, leftover services. Skipping them meant giving up several
  hundred MB for nothing.

  While a game is active the candidate set is now filtered three ways on top of the normal safety
  rules: **no visible window**, **CPU < 1%**, **IO < 256 KB/s**, and at most **5** processes
  (instead of 20). A decision entry (`floor_trim.game_guard`) records how far the candidate set was
  narrowed, so "why did it only trim 3 things" is answerable.

  The critical tier (< 1.5 GB) still trims everything and logs
  `floor_trim.critical_during_game` — running out of memory is worse than a stutter.

### Tests
- 702 passing (new: game-mode trimming still excludes game/anti-cheat/system while reclaiming
  plain background, the stricter thresholds are pinned, and the critical tier still overrides).

## [0.29.0] — game protection: never trim while a game is running

### Context
On 2026-11-30 the user was playing Delta Force (in **Entertainment mode**, which they had
explicitly selected) and lost network for four minutes. `audit.json` shows MemPilot trimming
**91 processes** mid-match at 16:57:56; the game's working set went 8.15 → 7.48 → 7.31 GB while
the user's independent monitor recorded 16 consecutive public-IP ping timeouts (the LAN gateway
stayed reachable throughout). Selecting "game mode" and still getting your game compressed is a
design defect, not a tuning problem. Five independent bugs combined to allow it.

### Fixed
- **`ProtectedNames` was dead for every non-system process.** The only place the list was
  consulted sat inside `if (SystemShellNames.Contains(name))` — so it applied to explorer,
  conhost and 21 other shell processes and to nothing else. Adding `deltaforceclient-win64-shipping`
  or `wegame` to the list did **nothing**, which is the worst kind of safety feature: it looks
  like protection and isn't. The check now runs before any classification, sets
  `IsProtected`, and is reported separately as `UserProtected` so the UI can tell a user
  choice from a system invariant.
- **`FloorTrim` only guarded against exclusive fullscreen.** Windowed, borderless-fullscreen
  and loading screens all report `ForegroundFullscreen = false`, so the availability floor kept
  trimming during a match. It now uses `IsGameActive` (foreground game **or** any game/anti-cheat
  process above 5% CPU / 10% GPU) and skips — except in the critical tier (< 1.5 GB), where
  skipping risks OOM, which is worse than stutter. That ordering matches v0.24.0's
  "critical outranks the switch".
- **Operator-precedence bug in `gameBusy`.** `p.Category is A or B or C && (cpu || gpu)`
  parses as `A or B or (C && ...)`, so `Game`/`GameLauncher` counted as busy whenever the
  process merely existed, and the CPU/GPU test only ever ran for `AntiCheat`. Replaced with the
  shared `IsGameActive` predicate.
- **Game clients could never be classified as `Game`.** `PublisherRules` maps a Tencent
  signature to `GameLauncher` and runs before path matching, so
  `DeltaForceClient-Win64-Shipping` — a Tencent-signed UE build — was never `Game`, and every
  `Category == Game` check downstream (game detection, `GameBusy`, scene scoring) silently
  missed it. Name patterns (`-Win64-Shipping`, `deltaforce`, `wegame`, `rail.exe`, `tcls`, …)
  are now evaluated before publisher rules; path matching keeps its original position because
  moving it would reclassify launchers living under `\games\`.
- **Anti-cheat protection was a fixed list of 8 names.** Any new or renamed anti-cheat walked
  straight through. Added name patterns (`sguard`, `anticheat`, `vanguard`, `battleye`,
  `easyanticheat`, `mhyprot`, `nprotect`, `gameguard`, `faceit`, `equ8`, …). They only ever
  *protect*, so a false positive costs one skipped trim, never a wrong action.
- **`L1TrimAll` audit had no process names.** `Details` was empty, so the 91-process trim
  could not be attributed after the fact — diagnosis depended on an external ping monitor.
  The audit now records the trimmed and failed names, grouped by name with counts
  (`wpsupdate×3`), capped at 60 entries.
- **The manual "make room now" button had no game check at all.** It now refuses while a game
  is active and says why, instead of compressing the game the user is playing.

### Tests
- 698 passing (new: `GameProtectionTests` — 21 cases pinning each of the five bugs:
  user-protected names block trim regardless of category, Tencent-signed UE builds classify as
  `Game`, anti-cheat name patterns are protected, and game-activity detection works for
  windowed/background/GPU signals while not firing on ordinary apps).

## [0.28.0] (not released separately) — junk evidence engine (claims vs behaviour, borrowed from download-guard)

### Added
- **`JunkEvidenceEngine` — four evidence axes with completeness guards.** Junk used to be
  `if (JunkNames.Contains(name)) return Bloatware;` — a name list of 12 entries. Your own
  `behavior.json` showed what that misses: `vmmemWSL` at 100% windowless / 95% idle was never
  evaluated because it was not on the list, while `JunkAdvice` fired 2,002 times and was acted
  on 3 times. The engine evaluates four axes — identity (what it claims to be), behaviour (what
  it actually does), relation (who launched it) and lifecycle (how long it has been resident) —
  and follows the download-guard rule that **"not in our data" is not "it does not belong"**:
  an axis without enough evidence reports `Unknown`, never `Pass`.
- **Evidence tiers with expiry.** Every rule carries `Tier` (A = measured on this machine,
  B = authoritative source, C = inferred) plus `VerifiedOn` / `ReviewDue`. A rule past its
  review date stops contributing instead of silently running on stale authority.
- **`junk-rules.json`** (`%APPDATA%\MemPilot`) — rules are data now, same pattern as
  `workload-rules.json`: a non-empty array overrides the built-in set, an empty array or a
  corrupt file falls back to built-ins with a diagnostic. Editing rules no longer needs a release.
- **`ProcessBehavior.BusyObs`** — observations where CPU ≥ 1%, IO ≥ 64 KB/s, or any network
  connection was present.

### Fixed
- **"Windowless" was being treated as "junk".** The first real-data replay flagged `python`,
  `llama-server`, `git` and `node` as junk — all 100% windowless, all busy compiling or serving.
  A window only proves the absence of a UI. The behaviour axis now requires *windowless **and**
  idle **and** not working*; a process that is busy ≥20% of observations is explicitly `Pass`.
- **Foreground / audio / windowed processes could still score red.** Identity rules were
  evaluated independently, so `wpsupdate` matched a vendor rule and the whole process was graded
  red even while the user was in it. Hard counter-evidence is now an early veto, evaluated before
  any axis, together with the protected/system/service check.
- **A red grade no longer survives an unknown identity.** If we cannot tell what a process claims
  to be, behaviour and lifecycle alone cap the grade at `Unknown` (the score is still reported for
  ordering) — otherwise "it has no window" would be enough to convict.
- **Upgrade safety**: `BusyObs` is new, so historical `behavior.json` entries carry zeros. Treating
  that as "never works" would have flagged every long-resident process as junk on first launch;
  such entries now report `Unknown` until fresh observations accumulate (~1 h).

### Changed
- Process page gains a **junk score** column and an **evidence basis** column (both hideable,
  registered as stable ids), so "why is this ranked here" is answerable in the UI.
- The engine **never decides disposition**. Order is fixed:
  `JunkSafetyFilter.IsEligible` (hard safety) → evidence score (ordering / advice / automatic
  action input). Protected, system-critical, security, anti-cheat, driver, service, foreground,
  audio-playing and whitelisted processes are untouched regardless of score.

### Tests
- 677 passing (new: `JunkEvidenceEngineTests` — 18 cases, weighted towards negatives: missing data
  must be `Unknown`, busy processes must not be junk, hard counter-evidence must veto).

## [0.27.0] — AI sessions get an in-process auto lease (architecture first)

### Fixed
- **Automatic AI reservation was a dead switch.** v0.25.0 required both
  `AutoLeaseForAiEnabled` and `LeaseApiEnabled` and went through the local HTTP API with a
  bearer token; turning on only "auto-reserve" silently did nothing, and turning on both
  exposed a listening port as a side effect. 2026-11-29 logged five AI sessions (10–14.5 GB
  VRAM) and **zero** reservations. The coordinator now runs in-process on the same
  `LeaseManager` and relief executor the API uses, so only the one switch is needed.
- **A session-acquired lease could outlive the session by 12 hours.** If the session ended
  while the acquire request was in flight, `Release` saw no id and returned; the request then
  completed and the soft lease sat until TTL. `AutoLeaseCoordinator` tracks a generation and
  aborts the reservation when the session ends mid-flight.

### Added
- **Session-end summary** now answers whether the tool helped: peak VRAM and duration plus
  the auto-lease outcome (achieved GB, or why it did not run), in the decision log and in the
  banner/balloon text.
- **Contextual opt-in**: the AI-session banner carries an "Auto-reserve for AI sessions"
  button when the switch is off. It writes only `AutoLeaseForAiEnabled` — defaults stay
  observe-only (`OpenSourceReadinessTests` untouched).
- **Faster AI-session detection**: the sample interval drops from 30 s to 15 s while VRAM is
  at or above the start threshold (or a session is active), halving quorum latency;
  `StartUtc` backfills to the first high sample so duration/TTL are not short by 1–2 minutes.

### Changed
- `NotificationPolicy` (Core, pure) is now the single decision table for notifications: the
  master switch comes first, tray mode never uses the home-only banner, and explanation
  notices (floor trim) never take the banner. CommitWatch / HabitHint / AiSession / FloorTrim
  read it from day one; `ShowAlerts` now also covers AI-session notices, closing the known
  inconsistency for these paths in `docs/NOTIFICATION-POLICY.md`.
- Auto-lease events no longer duplicate decision-log entries: `lease.auto_*` is the single
  record for an automatic reservation; guard alerts still surface.

### Tests
- 659 passing (new: `NotificationPolicyTests`, `AutoLeaseCoordinatorTests`, `StartUtc`
  backfill).

## [0.26.0] — rebound-measured trim yield, slow-tick attribution, low-yield honesty

### Fixed
- **MCP "Waited Ns" prefix could disappear.** The threshold was `waited >= 1`, which sits
  exactly on `Task.Delay`'s timing boundary; occasionally the measured wait landed at 0.99x and
  the note was dropped. Caught by the release gate (Debug passed, Release failed once) and fixed
  to 0.5 s — worth saying once you have waited more than half a second.
- **The trim-yield metric was meaningless.** v0.25.0 recorded "working set after ÷ before" — but
  `EmptyWorkingSet` drives almost every process to near-zero, so every process scored 1.0
  (measured: 24 entries, all 0.989–1.0) and the ordering silently degenerated to "largest
  working set", i.e. the old behaviour. v0.26.0 measures **rebound**: a pending observation is
  settled 60 s later, and `effective = 1 − rebound / freed`. Idle processes stay low (≈1),
  busy ones refill immediately (≈0). Pending entries are dropped when the process exited or the
  PID was reused (`StartTime` mismatch).
- **Slow-tick attribution still had 70–84% blind spots.** The three >1000 ms ticks on
  2026-11-28 had 242–367 ms in the existing segments. `refreshAsync` runs five actions before
  enumeration (`SampleForeground`, audio PIDs, suspend registry, **`ServiceService.EnumerateServices`**,
  service map) and three after GPU sampling (`ApplyGpuMemory`, `UnusedDetector.Detect`,
  `GpuService.GetAdapters`) that were never instrumented. `RefreshTimings` gained `PrepMs` /
  `DetectMs` / `OtherMs`; the first real tick after the change reconciled to within 11 ms (2.7%).

### Added
- **Low-yield floor trim now says so** instead of asking whether to keep going. When a mild trim
  frees <500 MB and available stays <2.5 GB, the engine logs `floor_trim.low_yield` and the tray
  says "trimming yields little, the other N are protected — consider closing some apps".
  2026-11-28 measured 10 trims freeing 253–480 MB each while 279–351 processes were excluded
  every time. The "continue trimming?" card is skipped in this case, because more trimming
  would yield the same.

## [0.25.0] — lease run CLI, automatic reservation, measured-yield trim ordering

### Added
- **`mempilot lease run --gb N -- <command>`.** One command wraps a job: plan → acquire →
  run the child → release. Release is guaranteed by the process boundary (including failure
  and Ctrl+C), which fixes the most common way an agent-managed lease leaks. `requesterPid`
  comes from the wrapper, so the whole process tree is protected without a second round-trip;
  the child is bound to a job object so it dies with the wrapper instead of outliving an
  expired lease. `--policy hard|soft`, `--wait`, `--ttl`, `--dry-run`, `--port`.
  Exit codes: child's code passed through; 2 usage; 3 unavailable; 4 conflict; 130 Ctrl+C.
- **`RefreshTimings.AfterMs`** — the `AfterRefresh` stage pipeline (including
  `available-floor`, i.e. the low-memory trim) is finally timed and written to
  `history/self-*.jsonl`. On 2026-11-27 a 1055 ms tick had 746 ms unattributable because
  this path was outside every existing segment.
- **`LeaseHttp` in Core** — the lease HTTP client moved out of `App.Mcp` so the CLI and the
  MCP server share one implementation of token/port discovery, timeouts and error text.
  `ILeaseApi` moved with it (the MCP protocol layer is still unit-testable via a fake).

### Fixed
- **Stale timings attribution.** If a refresh threw before writing its segment snapshot, the
  tick was recorded with the *previous* refresh's segments, pointing attribution at the wrong
  stage. `LastTimingsUtc` now guards it: a snapshot older than 30 s is recorded as zero.

### Changed
- `skills/mempilot/SKILL.md`, `docs/agents/mempilot-agents-snippet.md` and the MCP
  `instructions` now lead with "wrap the command" — the 2026-11-27 data showed three AI
  sessions (one 212 minutes long) with **zero** lease usage, because the jobs were plain
  commands started by an agent, not MCP tool calls.

### Added
- **Automatic reservation for AI sessions** (Settings → 租约 API, **off by default**).
  When an AI session starts, a **soft** lease is acquired (configurable GB, 12 h TTL) and
  released when the session ends. Hard is deliberately excluded: suspending processes
  automatically would leave the "observe only, don't act" boundary behind. A manual request
  preempts it — `requester` starts with `auto:` and `LeaseApiService` releases it before
  retrying, so "helping you reserve" never turns into "locking you out".
  Known limit: detection lags ~2–2.5 minutes, so it only covers long sessions; short jobs
  should use `mempilot lease run`.
- **Trim ordering now uses measured yield, not working-set size.** `TrimWorkingSets` records
  per-process `freed / workingSet` (keyed by name, stored in `trim-feedback.json`), and
  `BuildSafeTrimSet` sorts by `workingSet × historicalRatio` (0.6 fallback, needs ≥2 samples).
  On 2026-11-27 two rounds of 20 processes freed 1493 MB and 164 MB — a 9× spread caused by
  picking "biggest" rather than "most reclaimable".

### Fixed
- `TrimFeedbackStore` silently failed to persist when the data directory did not exist yet
  (`File.WriteAllText` threw, the catch swallowed it, history stayed empty forever). It now
  creates the directory on construction.

## [0.24.1] — automatic trimming never touches the lease caller

### Fixed
- **Automatic trimming could compress the lease caller's own processes.** `FloorTrim` and
  CommitRelief's TrimSafe are independent paths that never read the lease ledger — so while a
  lease was active, a memory crunch could trim the caller's process tree, evicting the pages
  of the very job the lease was making room for. The engine now receives `LeaseRequesterPid`
  (synced on lease start / release / expiry) and excludes that whole subtree from both
  automatic paths, including the `reserving` window. Residual value after an aborted
  reservation is harmless: it only excludes one more PID, which is the safe direction.

## [0.24.0] — available-floor tiers, orphan lease recovery, agent skill

### Fixed
- **An available-floor trim could touch 152 processes at once and made the machine feel
  slower, with no way to undo it.** `K32EmptyWorkingSet` has no inverse API — the pages come
  back only when each process touches them again — so the fix is to trim less and say more:
  `< 1.5 GB` still trims everything (OOM is worse than a short read-back), `1.5–3 GB` now
  trims only the 20 largest and then asks whether to continue (20 s timeout = keep the mild
  trim). Explanations go to the tray balloon + status bar, **not** the home banner: the
  banner is only visible on the home tab and `RaiseAlert` overwrites it unconditionally, so
  using it would hide "memory is still tight".
- **Floor trim ignored the "automatic commit relief" switch** even though that field's own
  comment promises it is "the only automatic behaviour that trims working sets without
  asking" (`Models.cs:474-477`). It is now respected for the mild tier; the critical tier
  still runs and records "forced, OOM prevention" in the decision log. Ordering is pinned by
  a unit test (`FloorTierTests`).
- **Processes suspended by a lease became orphans if MemPilot died mid-lease.** Every L2
  suspend was recorded with the hardcoded reason "manual suspend" (`CleanupEngine.cs:136`)
  while the lease ledger lives only in memory — after a crash the records said "manually
  suspended", the user had never suspended them, and nothing would resume them. The reason is
  now a parameter (`"租约挂起"` for leases) and startup resumes lease-reason orphans after a
  30 s delay (the original job may still be running).
- **Lease release resumed processes without the handle-level `StartTime` check**
  (`MainViewModel.cs:607`), bypassing the v0.18.0 TOCTOU guard — a reused PID could have been
  resumed instead of the intended process.

### Added
- **`FloorTrim` stage events + `ClassifyFloor` pure function.** Judgment (which tier) is
  separated from execution, so the three-way split is unit-testable without a live engine.
- **`skills/mempilot/SKILL.md` + `docs/agents/mempilot-agents-snippet.md`.** MCP makes the
  capability discoverable; these make an agent know *when* to call it (plan before big jobs,
  branch on `shortfallGb`, renew long jobs, never deny safety-critical processes).
- MCP `instructions` rewritten to lead with the loop and the two footguns (renew, requesterPid).

### Changed
- `docs/NOTIFICATION-POLICY.md`: added the "automatic fallback explains itself, user-initiated
  actions don't" rule, the two floor tiers, and a table of what can and cannot be undone.
  Also corrected the "master switch silences everything" claim — it only covers CommitWatch,
  HabitHint and the new floor notices; the older paths don't read it (recorded as known
  inconsistency rather than silently fixed in a feature commit).

## [0.23.0] — lease safety, MCP server, zero-action planning, queuing

### Fixed
- **The lease API returned a spurious `400 bad_json` on roughly 1 in 3 requests.**
  `ReadRequestAsync` did a single `ReadAsync` and assumed headers and body arrived in
  the same TCP segment; when the body landed in a second segment it was dropped and
  deserialization failed — callers read that as "bad parameters" and gave up. Caught
  by running `tools/lease-demo.py` repeatedly against v0.22.0 (2 of the first 3 runs
  failed). The reader now accumulates bytes until `Content-Length` is satisfied and
  decodes the body as UTF-8 only once it is complete, so a multi-byte `requester`
  split across segments is no longer mangled either.

### Added
- **`409` now carries the holder, and `mem_lease` can wait.** A conflict used to be a dead
  end: the second caller got `{"error":"lease_active"}` and had to invent its own backoff.
  The response now includes `holder` (requester, `remainingSeconds`, achieved GB) and
  `retryAfterSeconds` — a quarter of the remaining time, capped at 10s, because the holder
  may release early. `mem_lease` takes `waitSeconds` (0–120) and retries in **the client**:
  a long-polled server-side request would leave leases granted to clients that already
  timed out, while a client-side retry stops when the process dies. Verified on a real
  machine: holder A released at t+5s, waiter B acquired at t+10s ("Waited 10s").
- **`plan.samplingWarm`.** CPU/IO usage comes from differencing two enumerations; the first one
  has no baseline, so most processes look "busy" and `wouldSuspend` comes back empty (observed
  for real: `excluded.inUse` went 1 → 62 right after a restart). Plans now report `samplingWarm`,
  and the MCP tool prepends a "retry in ~30s" note instead of letting a model conclude the machine
  can free nothing.
- **Default deny list for network infrastructure.** Suspending a proxy or VPN core
  (`FlClashCore`, `tailscaled`, `mihomo`, `sing-box`, …) cuts **all** network — including the
  caller's own LLM API connection. The caller then sees request timeouts and retries, never
  suspecting the memory tool. Those processes are windowless, idle and large, i.e. a perfect
  hard-lease candidate, so this happened on the first real `plan` run. The list is always
  active (merged with the caller's `denyNames`) and reported under `denied.defaultCount`;
  it is a default *preference*, not a safety rule, so it lives in the planner and not in
  `TrimSelection`.
- **`denyNames` (caller preference).** `POST /api/lease` and `POST /api/plan` accept a list
  of process names the caller does not want touched (exact, case-insensitive, trimmed).
  `plan` reports them under `denied` — deliberately separate from `excluded`, because
  "the caller said no" is not "the safety rules said no". Without this, a plan that lists
  `Weixin` left the caller only one option: don't run the job.
- **`POST /api/lease/{id}/renew`.** Long jobs used to be punished by their own lease: on TTL
  expiry every suspended process is restored immediately — exactly when the job needs that
  memory most. Renewing extends `expiresUtc` from the renewal moment and returns
  `renewCount` + `remainingSeconds`. `410 expired` (distinct from `404` "wrong id") means the
  lease is already dead, so the caller acquires instead of retrying. Renew does not re-run
  relief and does **not** reset the guard alert — otherwise a caller could renew its way past
  a real "memory was eroded" warning.
- **MCP server (`MemPilot.exe --mcp`).** Three tools over stdio JSON-RPC
  (`initialize` / `tools/list` / `tools/call`, hand-written, no new dependencies):
  `mem_status`, `mem_plan`, `mem_lease`. The server is a **client only** — it forwards to
  the local lease API, because the lease ledger and the restore hook live in the single
  long-running process; a second process with its own ledger is how you get processes
  suspended with nobody to resume them. `--mcp` is intercepted *before* the single-instance
  check, otherwise the second instance would just wake the GUI and exit.
- **`POST /api/plan` — zero-action preview.** Returns measured current memory, an
  upper-bound projection, the processes that *would* be suspended, and
  `excluded.byReason` counts (so "L4 never automatic / Unknown never automatic" is a number
  the caller can see, not a sentence in a README). `projectionBasis` says whether the
  number is `hard-upper-bound` or `current-only`. Returns `503 plan_unavailable` when no
  planner is wired instead of a fake all-zero plan. Writes `Kind=LeasePlan` with a 30-second
  dedupe and **no** share of the important-record quota.
- `GET /api/status` gained `capabilities` and `limits` (`minTargetGb`, `maxTtlSeconds`,
  `maxSuspendCount` — the last one reads `LeaseHardPlanner.MaxSuspendCount`, so the API and
  the scheduler cannot drift).
- `TrimSelection.ExplainUnsafe` — the safety filter now reports *why* a process was
  rejected (`caller`/`self`/`protected`/`category`/`workload`/`inUse`). `IsSafe` is a
  boolean projection of the same implementation, so there is still exactly one judgement
  (v0.9.2's convergence lesson).
- **`requesterPid` (safety).** A lease can name its caller; that process and its whole
  subtree are excluded from every reclaim candidate (trim and hard-suspend). An agent's
  worker is typically windowless and idle — exactly the hard-lease suspend profile — so
  without this a caller could freeze its own worker and wait forever. This is a hard
  invariant evaluated before the protection/category rules; omitting the field (`0`)
  keeps the old behaviour.
- `tools/lease-demo.py` — zero-dependency self-check that reads the token and port
  itself and asserts four claims: reachable, measured-not-promised, caller not
  disposed, every suspension restored.
- winget and scoop manifests (`manifests/`), with `mempilot` exposed on PATH so an
  agent can spawn it directly.
- `docs/SIGNING.md` — what the existing self-signed step does *not* solve, and the
  SignPath OSS path (the only route to a signature other machines trust).

### Fixed
- **MCP server deadlocked on its first HTTP request.** It ran on the WPF `OnStartup`
  thread, which carries a `DispatcherSynchronizationContext`; waiting synchronously on
  async HTTP (`GetAwaiter().GetResult()`) posted the continuation back to the blocked
  thread. Moved to `Task.Run` + `ConfigureAwait(false)`. Symptom: no output at all, then
  a timeout — the JSON-RPC handshake had already worked, which made it look like a
  transport bug.
- **MCP HTTP requests went through the system proxy.** `HttpClient` inherits the system
  proxy by default; with a local proxy configured but not running, `mem_status` hung until
  the 60-second timeout. Loopback requests now use `UseProxy = false`.
- **The lease API returned a spurious `400 bad_json` on roughly 1 in 3 requests.**
  `ReadRequestAsync` did a single `ReadAsync` and assumed headers and body arrived in
  the same TCP segment; when the body landed in a second segment it was dropped and
  deserialization failed — callers read that as "bad parameters" and gave up. Caught
  by running `tools/lease-demo.py` repeatedly against v0.22.0 (2 of the first 3 runs
  failed). The reader now accumulates bytes until `Content-Length` is satisfied and
  decodes the body as UTF-8 only once it is complete, so a multi-byte `requester`
  split across segments is no longer mangled either.

### Changed
- `docs/LEASE-API.md` documents `requesterPid`, `POST /api/plan`, and the new
  `capabilities`/`limits` fields (the status example had also drifted: it showed a
  `commitLimitGb` field that does not exist); both READMEs gained a "60 seconds" section
  built on the demo script and an MCP setup section.

## [0.22.0] — safety fixes, WSL hint, decision export, process-page polish

### Fixed
- **Cross-page selection leak (safety).** The process page's context menu reused the
  cleanup page's L1–L4 handlers, and `GetSelectedUnused()` fell back from one grid to
  the other. Right-clicking "force kill" on a process could target the *other* page's
  stale selection. The two pages now have page-scoped selectors, and right-click
  selects the row under the cursor first.
- **`ContainerVm` was not excluded from any action path.** `vmmemWSL` could be
  working-set-trimmed (evicting the whole WSL instance to disk) and was eligible for
  make-room L4. `TrimSelection`, `UnusedDetector` and `CleanupEngine.BuildPlan` now
  exclude it.
- **Slow-tick root cause.** `self-*.jsonl` showed the 1086/1090 ms spikes all in the
  enumeration stage, on an 11-minute cadence: `schtasks.exe` ran synchronously when
  its 10-minute cache expired. `GetScheduledTasksCached()` is now
  stale-while-revalidate (old list returned, refresh on the thread pool);
  `LookupUnknowns` no longer blocks the refresh (`Task.WaitAll(3s)` removed), and
  `RefreshTimings` gained a `LookupMs` segment to confirm it.
- **Sorting was lost on every refresh** (the collection is replaced wholesale). The
  last sort is now recorded and replayed; tree mode says why sorting is unavailable
  instead of silently ignoring it.
- Double-click and the tree glyph used the previous `SelectedItem` (double-clicking
  empty space opened Explorer for an unrelated process); both now resolve the row
  under the cursor and stop propagation.
- The process grid's default visible columns (1067 px) overflowed a 1280-wide window
  (1025 px available); the name column is now `*` with a 160 px minimum.
- Empty states: filtering to zero rows said "enumerating processes", and the decision
  log said "no entries yet" even when it was merely hiding noise. Both now explain
  the real state and offer a fix (clear filters / show noise).
- `Kind_LongResident` was missing from both dictionaries (the log showed the raw enum).
- Home page "sweep junk" reported results only to the cleanup page's hint line.

### Added
- **WSL resident hint** (on by default): when `vmmemWSL` holds ≥2 GB with no WSL
  activity today, the home page suggests `wsl --shutdown` with a copy button —
  hint only, never executed. One per day, with the same 7/30/90-day learning
  cooldown, and independent of the junk/long-resident advice slots.
- **Decision log**: Kind filter dropdown; CSV/JSON export with RFC 4180 escaping;
  reason templates with stable codes (15 high-frequency writers migrated; legacy
  rows fall back to the original Chinese text and are flagged `legacy` in JSON).
- **60-second commit check** on the home page: trims the safe subset and shows
  physical vs commit before/after side by side, stating plainly that commit staying
  flat is the expected outcome.
- **Unified ComboBox styling** (min-height 30, chip radius, real dark-theme colors,
  custom chevron) — the old style only overrode `Foreground`, leaving Aero2 chrome
  that looked foreign in the toolbar and was unreadable in dark mode.
- Search box placeholder + tooltip; Esc now clears the search when it has focus.
- Column-width persistence, "restore default columns", and a duplicated "VRAM"
  group header removed from the column menu.

### Changed
- `docs/README-zh.md` updated from v0.13.1 to v0.22.0 (bilingual UI, export, WSL
  hint, commit check); portable size documented as ~500 KB zip / ~440 KB extracted;
  `DocsGuardTests` now fails if the Chinese doc drifts back to an old release or the
  "English UI pending" claim.

## [0.21.0] — long-resident advice (suspend only, off by default)

### Added
- **Long-resident advice**: processes that have run for 8 h+, had zero window /
  audio / CPU activity today, and still hold ≥512 MB. This covers the case the
  11-23 log review surfaced — `vmmemWSL`, OEM services like `ArmouryCrate`,
  `MSPC` — processes with **no junk evidence** (so `JunkAdvisor` never touched
  them) that nevertheless hold memory for nothing. The home card offers
  **suspend 2 h / 8 h only**; there is no "end process" button, because these
  are not junk.
- Settings → Automation → long-resident advice (**off by default**). "Check now"
  falls back to this pool when the junk pool is empty.
- Shares the junk ledger's 7/30/90-day learning cooldown, and the two advice
  kinds are mutually exclusive — at most one advice card per day.

### Safety
- `vmmem*` is never suggested (suspending the VM memory host freezes
  WSL/Hyper-V); services, protected/system categories and `Unknown` are excluded
  by the shared `JunkSafetyFilter`, and so are bloatware and orphan-residue
  processes (those belong to `JunkAdvisor` / `JunkSweeper`).
- No behaviour ledger entry means no advice: a freshly started process is never
  mistaken for a long-resident one.

## [0.20.1] — decision log hint row was hidden behind the grid

### Fixed
- The decision log's hint row (and the new "Show advice/growth observations"
  checkbox) was covered by the `DataGrid`: the inner wrapper grid had no
  `Grid.Row`, so it landed in row 0 on top of the hint. The hint had been
  invisible since it was introduced; the checkbox made it a real dead end —
  noise could never be unfolded. The wrapper now occupies `Grid.Row="1"`.

## [0.20.0] — log review: no more junk-advice idle churn, clean ledger, stage timings

Driven by a review of 10-30 → 11-23 real usage logs (5,000 decisions, 754 audit
entries, 12 days of samples).

### Fixed
- **Junk advice ran an empty evaluation every 60 s while the window was hidden.**
  `JunkAdvice` was 87.7% of the decision log (4,387/5,000) and 2,190 of those were
  "user not present, card not shown" pairs. The engine now skips the whole
  evaluation when the shell reports no visible window (`UiActive`), and a failed
  delivery sets a persisted 15-minute retry cooldown (`JunkAdviceStore.RetryAfterUtc`)
  instead of retrying on every tick. The "advice" decision entry is now written
  by the view-model at the moment the card is actually shown, so the log no
  longer claims deliveries that never happened.
- **`suspended.json` kept ghost records forever.** `SuspendRegistry.LoadAndValidate`
  dropped records whose process had exited but never wrote the file back — two
  11-18 entries sat there for five days. The registry now saves after pruning.
- **Slow ticks (8–12 s) were unattributable.** `history/self-*.jsonl` only had the
  total duration. `SelfCostSample` now carries per-stage means
  (`EnumMs` / `ClassifyMs` / `GpuMs` / `UiMs`) so a slow tick points at
  enumeration, signature verification, PDH sampling or UI marshalling.
- **The decision log was 87% noise.** Advice and growth observations are now
  folded by default behind a "Show advice/growth observations" checkbox.
  Real actions that share the `JunkAdvice` kind (suspend / dismiss / automatic
  resume) are always visible — see `DecisionLogFilter`.
- `EnumerationIntegrationTests.RealEnumeration_AntiCheatPathsAreNeverGame` never
  actually classified the enumerated processes, so it had been passing
  vacuously; it now runs the real classification pipeline (caught by ACE
  anti-cheat appearing on the dev machine).

### Added
- `DecisionLogFilter` (Core, pure functions + tests) and
  `RefreshTimings` (per-refresh stage durations).

## [0.19.0] — bilingual UI (zh-CN / en) + pre-open-source cleanup

### Added
- **Full Chinese + English UI** via `ResourceDictionary` (`Strings.zh-CN.xaml` /
  `Strings.en.xaml`) with **runtime switching, no restart**: Settings → UI
  language (Follow system / 简体中文 / English). ~430 keys covering the 9
  sidebar pages, home/process/cleanable/make-room/suspended/decisions/history/
  settings, tray menu, mini bar, thread window, every confirmation dialog and
  the status bar.
- `UiStrings` (Core, UI-framework-free) with `Get` / `F` (formatted) / `TryGet`
  and a missing-key fallback that records a diagnostic instead of crashing.
- `LocalizationGuardTests`: both dictionaries must have identical key sets and
  no empty values; XAML must contain no bare Chinese attribute values; every
  `UiTerms` mapping resolves in both languages and falls back to the raw enum
  for unknown values.
- Category names converged: the two duplicated mappings
  (`CategoryTextConverter` short labels + `MainViewModel` full names) now live
  in `UiTerms.OfCategory` and are driven by the dictionaries.
- Classifier evidence (`CategoryReason`, 26 stable ids) and column-setting
  labels are localized; the process grid's "evidence" column no longer shows
  raw ids such as `access_denied_no_path`.

### Fixed
- **Column visibility silently broke in English**: the header→id map was keyed
  by Chinese display text. It is now keyed by resource key and resolved through
  the current language (`IdForHeader`), with frozen columns identified by
  `DisplayIndex` instead of the literal "名称".
- **Crash on switching language**: `Run.Text` binds TwoWay by default, so
  binding it to the read-only `MemoryLabel` threw during template load and left
  the window blank. Now explicit `Mode=OneWay`.
- `AGENTS.md` and `wharf.project.json` (internal tooling) are untracked and
  git-ignored; CONTRIBUTING/HANDOFF no longer claim an i18n skeleton exists.

### Changed
- Engine log text (`decisions.json` / `audit.json` free-form reasons) stays
  Chinese and is documented as a known limit; UI chrome is 100% bilingual.
- Test count 463; one test class collection serializes localization tests
  because `UiStrings.Resolver` is global static state.

### Tests
- 463 passing (LocalizationGuard 5, dictionary/XAML guards, category
  convergence, plus the adapted docs/structure/process-page guards).

## [0.18.0] — 清缓存成为正式能力；身份复检与调度架构整改

四视角锐评后的整改版本。第 1 条定调：**改为做清缓存**——不再以「不做清缓存」作定位，
而是承认能力、讲清它降什么不降什么，并把入口前移。其余七条经代码复盘后落地，其中两个
是复盘时新发现的严重缺陷。

### Fixed
- **进程永久挂起（P0，新发现）**：`IsStillSameProcess` 在 `StartTime == DateTime.MinValue`
  时放行，而挂起登记写进 `SuspendRegistry` 的正是这个未知值；到期恢复时 `IsAliveSame`
  必然比对失败，`ResumeRecord` 随即删除记账——进程永久挂起且不再重试。现在身份未知一律
  拒绝 L2 及以上动作，并在审计里写「无法确认进程身份，已跳过」。
- **复检与动作共用同一句柄（P0）**：旧实现按 PID 复检一次、再按 PID `OpenProcess` 一次，
  两次打开之间 PID 可能被复用（TOCTOU）。`OpenVerified` 一次打开 + `GetProcessTimes`
  校验启动时间，后续 `NtSuspendProcess` / `TerminateProcess` / `EmptyWorkingSet` 全部复用
  同一句柄；L3 升级强杀也用已验证句柄，避免 8 秒后按 PID 重开时杀错。
- **tick 逐阶段异常隔离（P0）**：`AfterRefresh` 旧实现一个 try 包住整条流水线，任一阶段
  抛出都会终止同 tick 的后续阶段——而「到期恢复挂起」排在队尾。现在每阶段独立 `RunStage`，
  失败记 `Diag` 并累计；连续 3 次失败向用户告警（30 分钟冷却），避免策略静默停摆。
- **事件回调不再击穿 tick**：`CommitReliefL3Suggested` 的订阅方抛异常会被捕获并记诊断。
- **审计不再被条数上限吃掉**：「每个自动决策都可审计」原来受 5,000 / 2,000 条 FIFO 限制，
  重度使用两三周后查不到历史。现在淘汰条目写入 `archive/{decisions,audit}-yyyyMM.jsonl`，
  默认保留 12 个月（`ArchiveRetentionMonths`），热窗口仍守原上限。
- **自身进程全链路排除**：`TrimSelection.IsSafe` 与 `JunkSafetyFilter` 补上
  `Environment.ProcessId` 判断——托盘模式下 MemPilot 自己满足「无窗口、低 CPU」，
  旧实现只靠 `TrimWorkingSets` 的 self 判断兜底。

### Added
- **5 秒轻探针 + 自适应全量频率**：定时器固定 5s 只读系统内存并处理到期恢复（微秒级、
  不枚举进程）；`ShouldFullRefresh` 裁决全量刷新——压力立即提频（最快 5s）、UI 可见按配置
  间隔、托盘且无压力降到 `max(60, 3×间隔)`。实测 89% 的样本没有压力，旧实现却每 10 秒
  枚举一次全部进程。
- **自身开销可观测**：`SelfCostRecorder` 每分钟聚合 tick P50/P95/Max、自身 RSS、自身 CPU%
  与阶段失败数，写 `history/self-yyyyMMdd.jsonl`（30 天），主页可见。调度内存的工具必须
  能自证不是负担。
- **「清缓存与工作集」入口前移**：「腾内存」页新增第 0 步卡片，主页「日常维护」加入口；
  设置页标题由「系统内存区域清理」改为「清缓存与工作集」，文案明确「仅物理占用，不降提交」。
- **操作审计并入决策日志**；「反馈记录」「模式」「操作审计」三页隐藏（代码保留、可配置恢复）。

### Changed
- README / docs/README-zh.md 的产品叙事改为「清缓存与降提交是两件事，两件都做」，
  不再以「不做清缓存」作为定位声明。
- `RefreshIntervalSeconds` 语义从「tick 间隔」改为「全量刷新间隔」；
  `SetIntervalSeconds` 不再改定时器周期（壳层改用 `Engine.UiActive` 上报可见性）。
- CI 的 Core 行覆盖门槛 50% → 60%（实测 66.5%）。

### Tests
- 456 项通过（新增 21 项用例）：身份复检 10、调度裁决 5、归档守恒 3、自身排除 3。

## [0.17.0] — junk advice actually reaches the user

One day of v0.16 data settled the question: the advice fired exactly once
(11-11 00:00, 8 candidates, 850 MB) and **was skipped because the app was in
tray mode** — while the 7-day per-name cooldown was already on disk. The
feature worked technically and failed product-wise.

### Fixed
- **Never suggests at midnight.** Evaluation now starts at 19:00 local ("unused
  all day" is only meaningful in the evening; at 00:00 every process is
  trivially "unused today").
- **Tray mode no longer burns the cooldown.** The engine emits; the VM records
  "suggested" only when the card is actually shown. In tray mode the VM logs
  the skip and calls `RejectJunkAdvice()` — the day's delivered-mark is rolled
  back so the next tick (window visible) can show it.
- **Daily mark is persisted** (`junk-advice.json` now `{AdviceDayKey, Entries}`
  with backward-compatible migration from the old bare array), so restarts do
  not re-suggest the same day.
- **An open window no longer counts as "unused".** A window streak longer than
  5 minutes rolls `LastActiveUtc` forward every tick (previously it was stamped
  only when the window closed — an all-day browser could be advised for closing),
  and the advisor additionally rejects any candidate with a visible window right
  now.
- **Window streaks are keyed by (name, pid)** — a short popup from a new PID no
  longer inherits the previous PID's start time and gets misclassified as
  "long window = real use".
- **Timed-suspend resume re-checks (pid, startTime)** (`ResumeRecord`): a record
  alive for hours can no longer resume an unrelated process after PID reuse.
  A failed resume is re-queued (+5 min) instead of silently losing the record;
  a dead process drops the record with a clear log line.

### Added
- Settings → 立即检查 button (`ForceJunkAdviceNow`) to trigger the check on
  demand — useful for verification and for users who do not want to wait until
  19:00.

### Changed
- **HabitHint is now globally once per day** (was per-time-window: 15/day
  measured). This matches the original intent from the v0.13 retrospective.
- **Junk safety filters unified** into `JunkSafetyFilter` — JunkSweeper and the
  advisor's user-marked channel now share one implementation instead of two
  copies kept in sync by comment.
- Advice text distinguishes user-marked candidates ("（你标记的）") and no longer
  double-counts multiple PIDs of the same name.

## [0.16.0] — popup-junk detection + user marks feed the advisor

Real-world case that exposed both gaps: a MindManager marketing notifier
(MmMessagingNotifier) popped an ad window; the user had AI kill it and disable
its scheduled task — MemPilot had six days of ledger data on it (46
observations, 23 windowless) yet never suggested anything, and the disposal
never reached the audit.

### Fixed
- **Popup windows counted as "use".** A window appearing for ≤5 minutes with no
  audio and <2% CPU — the classic marketing-popup pattern — now lands in
  `TransientWindowObs` instead of `LastActiveUtc`, so popup-only processes stay
  "unused today" and the advisor can catch them. Long/audible/busy window
  streaks still count as real use.

### Added
- **User marks feed the advisor**: processes you right-click-marked
  "可清理" (cleanable) are now suggestion candidates directly — they no longer
  need to be in the built-in junk list. The full JunkSweeper safety filter set
  is replicated for this channel (guard-commented: change both or neither).
  The advisor's reason text notes the user mark.

## [0.15.0] — junk process advice (feature)

When a junk process goes **a whole day without any user-visible activity**, MemPilot
now asks what to do about it — instead of either silently killing it (never) or
silently ignoring it forever (the old behaviour, and the reason HabitHint's 111
unanswered prompts mattered).

### Added
- **Junk advice card** (home page, non-modal): lists junk processes with zero
  window/audio/CPU activity today, offering **suspend 2 h / suspend 8 h /
  close / ignore**. One suggestion per day, at most 5 processes, ranked by
  private commit. Tray balloon once per day (notification policy now has 5
  whitelisted classes). On by default; a settings checkbox turns it off.
- **Timed suspend with auto-resume**: `SuspendRecord.ResumeAtUtc` +
  `SuspendRegistry.TakeExpired`; the engine resumes expired suspends on every
  tick **and** at startup (covers hold periods that expired while the app was
  closed). "(pid, startTime)" recheck applies, PID reuse cannot suspend the
  wrong process.
- **Feedback learning** (`junk-advice.json`): ignoring the same process name
  stretches the next suggestion to 30 then 90 days; accepting (suspend/close)
  resets it to 7 days. Never auto-adds to any whitelist — it only tunes how
  often you are asked, and logs "已学会：X 90 天内不再提示".
- "Used today" signal in the behaviour ledger: `LastActiveUtc` /
  `DayKey` / `TodayActiveObs`, updated when a process has a window, plays
  audio, or burns ≥2% CPU; the daily counter resets automatically at the local
  day boundary.

### Safety
- All JunkSweeper safety filters are inherited untouched (protected/system/
  service/foreground/audio/whitelist/min-age); the advisor adds only the
  "unused today" + "running ≥2 h" gates.
- Close for windowless candidates still requires the standard double-confirm
  modal — the card cannot force-kill in one click.

## [0.14.0] — architecture & performance round

### Changed
- **MainViewModel split by responsibility** (prism's #1 hotspot two rounds
  running: 1,052 lines / 87 branches). The 1,150-line file is now 713 with the
  relief card / lease / collections / make-room moved to partials
  (`MainViewModel.{Relief,Lease,Collections,MakeRoom}.cs`), class name and
  public surface unchanged. Split was gated by a **golden test** that locks the
  public surface via reflection and the two-track status semantics by behaviour —
  written before the split, unchanged after (per the house rule: golden first,
  then refactor). The test project now references the App project for this.
- **Performance debt** (all previously located, none fixed until now):
  - `DecisionLog.Recent(n)` sliced the tail instead of sorting all 5,000
    entries inside the lock on every call (RuleAudit called it 3× per run).
  - `BehaviorLedger` capped at 1,000 names with oldest-observed eviction
    (previously unbounded, +41 names/day).
  - `UsageRecorder`/`GpuRecorder` retention prune runs every 24 h at runtime,
    not just once in the constructor (long-running instances never pruned).
  - `GpuMonitor` pid-name cache pruned against live pids each sample (was
    wholesale-clear at 4,096); command-line cache trim threshold 4,096 → 512.
  - One-click batch trim is deduped within 10 minutes (measured: the second
    firing reclaimed only +19–419 MB).

## [0.13.1] — blank-window fix + documentation governance

### Fixed
- **The app opened to a blank content area.** Root cause dated to v0.6.0: the
  navigation group headers are raw TextBlocks inserted as TabControl items, and
  "核心" sits at index 0 — WPF's Selector defaults to the first item, so the
  content region rendered the TextBlock itself and no page. Nothing ever set an
  initial selection (no `SelectedIndex`/`IsSelected` exists in the file's entire
  git history). The home TabItem now carries `IsSelected="True"` (immune to
  group-header position), `SelectionChanged` falls back to home when the
  selected item is not a page, and a structure guard fails the build if either
  line regresses.

### Changed
- **Documentation governance** (12 findings from a full-doc audit):
  - README: portable size "~3 MB" → ~440 KB; self-contained → ~62 MB (both were
    7×/stale vs. reality and contradicted the changelog).
  - `docs/README-zh-v0.9.md` archived as a historical snapshot — it claimed
    "未声明开源许可" while the repo is Apache-2.0, said the decision log caps at
    1,000 (now 5,000 kind-bucketed), and used the retired term 腾挪 twice.
    Replaced by a current `docs/README-zh.md`.
  - New docs: `docs/PRIVACY.md` (what is recorded, where, 30-day retention,
    what never leaves the machine), `docs/LEASE-API.md` (endpoints, fields,
    policies, error codes — the flagship feature previously had no reference),
    `docs/NOTIFICATION-POLICY.md` (balloon whitelist, cooldowns, non-modal card).
  - ARCHITECTURE data layout now lists ai-session/feedback/behavior/killed
    files and the v0.13 relief semantics; HANDOFF.md roadmap updated to reality;
    wharf.project.json notes carried forward.
  - Guard tests (`DocsGuardTests`) block the corrected errors from returning.

## [0.13.0] — fourth retrospective: engine effectiveness

A deep retrospective combined 11-day action-effectiveness audit with root-cause
analysis. Headline: the tool's best mechanism (safe-subset trim, 4/4 measured
successes, mean +2.7 GB) had been idling behind a broken purge, and the rescue
ladder could be deadlocked by a single failing action.

### Fixed (root causes)
- **Standby-list purge failed 4× in a row with `STATUS_PRIVILEGE_NOT_HELD`.**
  `IsAdmin()` checks the role; the memory-list command requires
  `SeProfileSingleProcessPrivilege` to be *enabled* in the token. The process
  now enables it via `AdjustTokenPrivileges` (idempotent, diagnostic recorded),
  and failures report the symbolic NTSTATUS name instead of a hex code.
- **A failed action consumed the cooldown.** `_lastReliefUtc` was assigned
  unconditionally, so one failing purge blocked the whole escalation ladder for
  2 minutes (and the repeat cycle for 10). Failures no longer set the cooldown;
  a failed purge immediately escalates to the safe-subset trim in the same tick.
- **JunkSweeper's L1/L3 gate was inverted** — windowed junk got a trim and
  windowless junk got graceful close, which is a guaranteed 8-second no-op
  (WM_CLOSE needs a window; measured 4/4 timeouts). Direction corrected; the
  old tests asserting the inverted behavior were updated, not kept green.
- **L3 candidates and execution both gate on visible windows now**: candidates
  are filtered to `HasVisibleWindow`, and `GracefulClose` fails fast ("进程无
  可见窗口…") instead of burning the full timeout.

### Added
- **AI session persistence**: an open session is written to `ai-session.json`
  on start, deleted on end, restored on launch — 11 unclosed sessions in the
  data were all restart artifacts; restarts no longer split one 312-minute
  session into two.
- **Low-available floor trigger**: avail < 3 GB or commit margin < 10% → run
  the proven batch trim immediately (10-minute dedup, fullscreen gate). This
  would have caught both crisis moments the broken purge path missed
  (Nov 4 509 MB, Nov 5 1.94 GB).
- Guard tests for all of the above (7 new).

### Changed
- **FeedbackStore is copy-on-write.** UI writes raced the engine's background
  classify loop over an unlocked `List` (torn reads, "collection modified").
  Reads are now lock-free over a `volatile` snapshot; writes rebuild it.
- Noise: HabitHint cooldown 6 h → 24 h (111 firings, zero measured user
  response); GrowthWatch threshold 512 → 800 MB and per-PID cooldown 1 → 2 days.
- **Honest per-process trim telemetry**: the audit recorded global available
  memory before/after a ~0.6 s window — after could be *lower* than before
  while claiming success. It now records the trimmed process's own private
  working set delta.
- Dark theme swap table extended from 17 to all 38 semantic tokens (v0.12's
  new tokens left the whole nav rail, grid headers, banners and charts light).
- Audit page's 操作/级别 columns are localized (`UiTerms.OfAction`).
- Dead code removed (`ModeManager.ShouldClean`, `AutoSwitchOnForeground`,
  `MaxCpuPercentForResident`, `TriggerMemoryPressureBytes`,
  `SkipOptimizeInFullscreen` checkbox); `sign.ps1` default path fixed
  (pointed at the pre-rename project); release now ships only zh-Hans/en
  satellite resources and drops `IncludeNativeLibrariesForSelfExtract` —
  self-contained exe 65 MB → **58.2 MB** measured.
- `docs/ITERATION-BACKLOG.md` marked as a historical archive.

## [0.12.0] — UX overhaul round 2 (polish)

### Changed
- **Theme tokens**: the 10 hardcoded hex colors scattered in MainWindow.xaml
  (nav hover, grid header, gridlines, notice banner, chart fills, timestamps)
  are now semantic brushes in App.xaml — dark theme becomes a token-swap instead
  of a hunt. Dead/duplicate tokens removed. One guard test caught a real crash
  during this change (`DropShadowEffect.Color` cannot take a brush — it needs a
  `<Color>` resource).
- **Context menu regrouped**: the process grid's 17 flat items are now 4 groups
  (处置 / 内存策略 / 标记 / 线程) with disabled group headers, using the unified
  terminology.
- **Column settings menu grouped**: 12 flat items → 标识 / 内存 / 显存 / 证据.
- **Navigation regrouped**: 反馈记录 moved from 观测 to 高级 (it is user data +
  rule maintenance, not observation); emoji separators normalized; dead comment
  removed.
- **Decisions page Kind column** is now Chinese (`GrowthWatch` → 内存增长观察,
  15 kinds mapped in `UiTerms.OfKind`); the process toolbar wraps instead of
  overflowing; the home page no longer shows the same two counts twice
  (日常维护 card now explains what the action does instead).

## [0.11.0] — UX overhaul round 1

A full UI/interaction/notification audit produced this batch: 10 layout/logic
defects fixed, terminology unified, first progress indication, non-modal
safety confirmation, keyboard support, and empty states.

### Fixed (layout & logic)
- **Action feedback no longer vanishes.** The refresh loop overwrote the status
  bar twice per tick (≤10 s), erasing every action result ("marked", "restored
  N processes", errors). The status bar is now two-track: action feedback is
  kept for 60 s and shown emphasized; refresh noise is secondary.
- **Home hero card clipped at 1280 px** (52 px percent figure in a fixed
  horizontal row + fixed 240 px GPU column). Detail text now wraps, GPU column
  is bounded `220–300 px`.
- **Make-room controls overflowed** (2 inputs + 3 checkboxes + 2 labels ≈
  750 px in one row). Split into target / options / actions rows.
- Settings-page "select all" skipped `ChkCombinedMemory` (checked 8 of 9).
- Settings page had a card nested inside a card (program catalog inside online
  lookup) — separated.
- `DgHeader` style set `BorderBrush` twice (hardcoded value silently won).
- `PlanGrid ItemsSource="{Binding}"` was a dead binding.
- One-click trim wrote its result into a control on a *different* page.
- Window has `MinWidth=1000 MinHeight=640` (was unbounded — every fixed-width
  layout broke when resized small).
- Raw UTC timestamps on the suspend/decisions/audit pages now render local
  time (`TimeText`).

### Changed
- **Terminology unified** (`UiTerms`): one name per concept — 腾内存 (page),
  回收工作集 (L1) / 挂起 (L2) / 优雅关闭 (L3) / 强制结束 (L4),
  提交余量 (commit free), 保留 vs 保护. Retired: 腾挪, 一键优化, 压缩工作集,
  提交空闲, 需保留, KeepPatterns/CleanPatterns as visible labels.
  Guard tests fail the build if a retired term reappears in UI text.
- **Hotkey (CTRL+SHIFT+M) no longer auto-builds an 8 GB plan** — it shows the
  page and focuses the input. Plan generation is explicit.
- **Make-room results are kept** after execution: each row gets a 结果
  (result) column; the table is only cleared by the 清空 button. Previously
  the plan grid was wiped on completion — reviewing what ran required the
  audit page.
- **Status bar progress bar** (the first in the app): shown only during long
  operations (make-room execution, sweeps, batch actions) with item counts
  ("腾内存 3/12") — not during the 10-second refresh, which would have been
  new flicker.

### Added
- **Non-modal commit-relief confirmation card** on the home page replaces the
  modal MessageBox that could pop at any moment when commit free dropped below
  5%. Same decision (graceful close of idle background processes, never
  forced), same safety — but it no longer steals focus, has a 30-minute
  cooldown, and when the user is away (tray mode) the request is declined and
  logged instead of blocking the engine.
- **Notification policy**: tray balloons are rate-limited per title (30 min
  cooldown); "settings saved" and "trim finished" balloons removed (results
  are visible in the status bar / audit). Balloons remain for memory alerts,
  lease erosion alerts, mode switches, and user-initiated long operations.
- **Keyboard support**: `Esc` cancels make-room execution / clears search,
  `F5` refreshes, `Ctrl+F` jumps to the process search box, `Enter` in the
  make-room input builds the plan.
- **Empty states** on the process / cleanup / decisions / audit grids — cold
  start now explains what is happening and what is normal ("observation period
  not full yet is expected") instead of a blank grid.

## [0.10.0] — open-source preparation

### Fixed
- **VRAM numbers contradicted each other.** `IDXGIAdapter3::QueryVideoMemoryInfo`
  returns the *calling process'* usage, not the adapter total. The home card
  showed e.g. "0.2 GB / 12 GB (2%)" next to the real PDH figure "9.4 GB (46%)".
  Adapter usage now comes only from PDH; the DXGI value is kept as a labelled
  diagnostic and never displayed as adapter-wide usage.
- **The decision log claimed actions that never ran.** Without admin rights
  `NtSetSystemInformation` fails with `STATUS_PRIVILEGE_NOT_HELD`, but the old
  code discarded the result and still logged `执行` (executed) with "freed 0 MB".
  It now checks `IsAdmin()` first and logs `跳过` (skipped) with the reason.
- **A busy port crashed first launch.** The lease API's `TcpListener.Start()`
  was uncaught; a SocketException propagated into `async void Loaded` and raised
  a modal "unhandled exception" dialog for a feature the user never enabled.
  `Start()` now returns `false` and records `LastError`; the settings page shows
  why the listener is not running.
- **User feedback could strip service protection.** A feedback hit returned
  early, skipping the service/driver checks — marking a Windows service
  "cleanable" set `IsService=false` and defeated the service exclusions in the
  unused detector. Hard-safety classification now runs before feedback; marks
  are recorded but cannot override protection.
- **Dead UI.** The "enable system memory auto-optimization" checkboxes were
  wired to a method that was never called (`AutoOptimize` had been superseded by
  commit relief). The placebo controls and the dead method are removed.

### Changed
- **Safer defaults for new installs**: lease API listener and automatic commit
  relief now default to **off** (existing `config.json` files are unaffected —
  the keys already exist). The tool observes by default; you opt into actions.
- **First-run notice** on the home page: what runs on its own (nothing by
  default), what needs admin, where data lives. Dismissible, non-modal.
- **Tray icon promotion** (writing `NotifyIconSettings\IsPromoted`) now only
  happens when tray memory display is actually enabled.
- **Persisted settings use stable ids.** `ProcessHiddenColumns` and
  `WorkloadFilter` stored Chinese display text; adding a UI language would have
  silently reset them. Keys are now `memory_growth` / `work` / … with an
  idempotent one-time migration that preserves unknown values.

### Added
- `LICENSE` (Apache-2.0), `NOTICE`, `SECURITY.md`, `CONTRIBUTING.md`,
  `CODE_OF_CONDUCT.md`, `docs/ARCHITECTURE.md`.
- Guard tests for the three correctness fixes above plus the conservative
  defaults (`OpenSourceReadinessTests`).

## [0.9.2] — 2026-11-04

### Fixed
- Safety consolidation: six copies of the trim-safety check collapsed into one
  (`TrimSelection`); the weakest copy (`IsTrimmableSelection`, which ignored
  workload/audio/whitelist/min-age) is deleted, and batch trim now requires a
  pre-filtered candidate set.
- `DecisionLog` FIFO trimming destroyed the records it was supposed to keep
  (oldest-first cut the head, and the head *was* the important records —
  10 lease entries were evicted by 5,200 growth-watch entries). Trimming is now
  quota-first per kind, noise evicted before important.

### Changed
- `ProcessService` split (577 → 434 + 167) by responsibility: collection vs
  disposition primitives.
- Decision log raised to 5,000 entries with batched (1.5 s) writes and an
  explicit `Flush()` on shutdown.

## [0.9.1] — 2026-11-04

- Non-blocking commit-relief dialog (a modal `MessageBox` inside the engine tick
  could stall the whole refresh pipeline unattended).
- Batched audit writes (was: full 2,000-entry rewrite per action).
- Fail-safe window/audio enumeration: on failure, processes are treated as
  having windows/audio — never as "unused".

## [0.9.0] — 2026-11-04

Three-round retrospective: 8 real bugs fixed, noise reduction, first real
lease validation. Highlights:

- Route regression fixed: hotkey CTRL+SHIFT+M and the home "generate plan"
  button crashed 100% of the time since v0.6.0 (emoji route key vs stable tag).
- Junk sweep no longer silently force-kills windowless processes (was L4, now L3).
- Second-instance activation actually activates (`OpenExisting`).
- Lease API: atomic reserve → relief → complete, so a concurrent POST can no
  longer leak suspended processes that nobody tracks.
- `(pid, startTime)` recheck before every kill/suspend.
- `CleanWorkingSet` is fail-closed: requires an explicit PID allow-list.
- Disabling GPU sampling now ends the AI session instead of leaving it open forever.
- `ConfigStore.Save` snapshots instead of mutating live config under the UI.

## [0.8.0] — 2026-11-04

- Lease M2: **hard policy** — when the soft relief is short of the requested
  amount, suspend up to 8 "idle enough" processes (no window or idle ≥10 min);
  restore all of them on release/expiry. Verified end-to-end: 8 suspended →
  8/8 restored, guard alert fired on erosion.

## [0.7.0] — 2026-11-03

- Lease API M1: local HTTP (127.0.0.1 + Bearer token), single active lease,
  TTL, measured achievement (`achievedAvailableGb`), floor-breach alerts.

## [0.6.0] — 2026-11-03

- Navigation rebuilt: grouped sidebar, stable `Tag` routing, feedback demoted
  to a per-process action, threads page removed.

## [0.5.0] — 2026-11-02

- Commit-pressure relief (the insight that commit, not physical memory, is the
  real constraint — measured, not assumed).
- VRAM observation: per-process dedicated/shared via PDH, 30 s JSONL history,
  AI-session detection with N-of-M hysteresis.

## Earlier

See `git tag` / release notes. The project started as an internal tool
("MemoryTool") in October 2026 and was renamed to MemPilot at v0.3.x.
