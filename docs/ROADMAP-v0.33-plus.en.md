# MemPilot Roadmap (v0.33 onward)

> Basis: 2026-12-04 deep comparison against the top-5 starred GitHub projects in this
> space (`docs/archive/COMPETITIVE-REVIEW-2026-12-04.md`).
> This is an **execution plan**, not a wish list: every item has an acceptance
> criterion, and it is not done until the criterion is met.

## One-line conclusion

The product is already one paradigm ahead of the competition (per-process decisions,
returnable leases, commit modelling, agent interfaces). **The bottleneck is no longer
features — it is whether a user can trust the tool and get it installed.** So from
v0.33 the main line is distribution and trust.

## Fact baseline (verified 2026-12-22 — do not go by memory)

| Item | Real state | Source |
|---|---|---|
| GitHub stars / downloads | Not checked this round (no network query) | - |
| winget | **Never submitted** (manifest prepared) | `manifests/s/...` |
| Local manifest copy | Yes, newest `0.87.0`, but never reached winget-pkgs | `manifests/s/...` |
| Code signing | Unsigned (SignPath pending) | `docs/SIGNING.md` |
| Commercial certificate | **Decided 2026-10-31: not buying** | end of `docs/SIGNING.md` |
| Auto-update | Yes (since v0.33; corrected in v0.68 to **checks by default and can be disabled**, notifies only, never installs) | `UpdateService` |
| Installer | Yes (since v0.42, `setup.exe`, per-user, no UAC) | `release.yml` |
| Size | portable zip ~1 MB (needs .NET 10 Runtime) / self-contained ~65 MB / Linux ELF ~39 MB | `release.yml` artifacts |
| Languages | 6 (en/zh 1654 keys each; ja/ko/de/ru 44 each, partial translations) | `src/MemPilot.App/Resources/Strings.*.xaml` |
| Tests | See the latest CHANGELOG or CI run (not hardcoded here) | `tests/` |
| Runtime dependency | portable needs .NET 10 Desktop Runtime; self-contained does not | `csproj` |

**The old README claim "winget … submission in review" was not true**: the manifest is prepared
and no PR was ever submitted (re-checked 2026-12-22).

> 2026-12-22 open-question re-check: audit.json disappearance, game-disconnect attribution and the
> suspend-ledger discrepancy still lack field data (unverified / insufficient evidence); SignPath is
> still pending; the `check-runtime.ps1` encoding issue is resolved.
>
> 2026-12-28 special window (approved; development and local commits complete): v0.99.0 lease core reform
> (three-domain foundation) → v0.100.0 three-domain resource governance / third-party supervision /
> methodology → v0.101.0 Linux node AMD GPU / compute-host co-management / real Linux validation; wharf
> v0.154.0 default lease standard and onboarding automation; per-project switching of all 20 projects
> completed. See `docs/PLAN-v0.99.0.md`, `docs/PLAN-v0.100.0.md`, `docs/PLAN-v0.101.0.md`,
> `docs/PLAN-E-LEASE-ROLLOUT.md`, `docs/RESOURCE-METHODOLOGY.md` and `HANDOFF.md`.
> Owner instruction: until all plans finish development, only local commits are made and wharf release
> approval is deferred; plans A–E are now complete, and release approval follows in a unified pass.
>
> 2026-12-29 direction update (owner): dogfood-first → open source → organic adoption; follow-up roadmap is
> `docs/ROADMAP-v0.102-plus.md` (v0.102.0–v0.107.0). This file remains the historical baseline since 2026-12-04.

## Five decision rules (applies to every future request)

1. Blocks the first install → **P0**
2. Can be verified by a third party → **P1**
3. Amplifies the lease / commit / agent moat → **P1**
4. Only matches competitor polish → **P2**, batch it
5. Needs a kernel driver or a UI framework swap → **won't do**, unless a B-side customer
   pays for it explicitly

## Explicitly out of scope (fixed, to stop re-litigating)

| Not doing | Why |
|---|---|
| Kernel driver / deep visibility into protected processes | Conflicts with the standing "no driver, safety first" trade-off; systeminformer is a different track |
| Chasing tweak counts (matching winutil/optimizer) | Would dilute the product into "yet another optimizer" and abandon the only moat |
| Swapping the UI framework (WinUI3 migration) | All UI cost for looks only; WPF also has no Native AOT / trimming |
| Dark mode | Already decided against |
| Buying a commercial code-signing certificate | Decided 2026-10-31 |

---

## Version plan

Only **one main line + one side line** at a time (the parallel limit for one person + AI).

| Version | Theme | Main line | Side line |
|---|---|---|---|
| **v0.33** | Trustworthy distribution | First winget submission / auto-update / installer / size & runtime | Fix the P2 defect + correct the docs |
| **v0.34** | Credibility assets | Reproducible benchmark / `audit export` / SignPath | 1–2 real users |
| **v0.35** | Polish | Hotkey / compact mode / tray icon | 6 languages + template the log strings |
| **v0.36+** | Ecosystem & B-side | MCP registry / skill distribution / scenario demos | Team features (Open Core boundary) |
| **v0.45–v0.49** | Retrospective rollout (5 stages, released together as v0.49.0) | Release-chain consistency / guard trustworthiness / single criteria source / evidence hardening / docs | See `RETRO-2026-12-09.md` |
| **v0.60–v0.70** | Released (v0.68.0, v0.69.0, v0.70.0) | Project ledger & multi-lease / gates & version identity / execution manual A01–A06 / privacy & defaults alignment | See `CHANGELOG.md` |
| **v0.71** | Wharf-managed project observation & rating (read-only) | External project manifest + attribution/observation/rating / `projects` CLI / Projects page | See `PLAN-v0.71.0.md` |
| **v0.72–v0.73** | Project observation deepening | Project identity + project-aware leases (v0.72.0) / occupancy history, trends, detail and over-budget hints (v0.73.0) | See `PLAN-v0.72.0.md`, `PLAN-v0.73.0.md` |
| **v0.74** | Project observation phase 2 | Cross-project 24h overview (Projects + History pages) / over-budget alert convergence (once per episode + quiet hours) | See `PLAN-v0.74.0.md` |
| **v0.75** | Project disposal step 1 | Explicit force-kill of attributed project processes (L4, double confirm + safety gate) / parallel Linux cgroup read-only spike | See `PLAN-v0.75.0.md`, `spike-linux-cgroup-2026-12-21.md` |
| **v0.76** | Unified occupancy ledger | Wharf projects + mainstream app families (home "Who is using memory" upgrade, download-guard identity catalogue, expandable rows / end-all) | See `PLAN-v0.76.0.md` |
| **v0.77** | Network visibility | 24h trend (existing `history/net-*.jsonl`) / structured incident events / connections by object (live IPv4, not persisted); retro front-fixes | See `PLAN-v0.77.0.md` |
| **v0.78** | Core cleanup | v0.77 leftovers / hidden-pages toggle (#11) / first audit-log i18n slice (#9) / `DailyJsonl` & `SelfCostRecorder` tests (#10) / manifest auto-refresh (B7) / dependency upgrades | See `PLAN-v0.78.0.md` |
| **v0.79** | Linux compute node L1 | `mempilot` CLI (`run`/`status`/`sessions`/`doctor`/`daemon`, i.e. mempilotd) + cgroup v2 session scopes / session and peak records / CLI + JSON; self-contained Linux binary as the 5th release asset (CLI/JSON only, no visualization) | See `PLAN-v0.79.0.md`, `LINUX-NODE.md` |
| **v0.80** | Linux compute node L2 | Policy groups / priorities / freeze and auto-restore (CLI/JSON; visualization deferred) | See `PLAN-v0.80.0.md`, `LINUX-NODE.md` |
| **v0.81** | Linux compute node visualization and remote control | `mempilot web` embedded dashboard + HTTP API (loopback by default, optional remote + token) + Windows "Compute node" page (remote observation, policy-group freeze/unfreeze) | See `PLAN-v0.81.0.md`, `LINUX-NODE.md` |
| **v0.82** | Retrospective remediation (v0.79-v0.81) | Documentation debt cleared / guards automated / technical debt removed (no new features) | See `PLAN-v0.82.0.md` |
| **v0.83** | Issue #9 closure | Audit and engine free-text i18n: Code/Args at every audit write site, `#Key` inner templates, structured Guard/Resume reasons, RedactedReport code-first | See `PLAN-v0.83.0.md`, `I18N.md` |
| **v0.84** | Safety tightening | Frozen kill set (confirmed set = executed set) / verified-signature-only attribution / Node default never touches foreign scopes / web write failures 409 + request guards; Linux node line frozen after P0 fixes | See `PLAN-v0.84.0.md` |
| **v0.85** | Engineering and facts | Derived doc guards / structured i18n leftovers / stricter test and CI gates / hardened mutation checks / release-recovery checklist (no new features) | See `PLAN-v0.85.0.md` |
| **v0.86** | Experience and noise | Self-cost report / honest UI states (null, alert switch, read-only disabled, polling stops, read-failure distinction, quiet-hours notice) / Node contract fixes / data-directory usage and safe cleanup | See `PLAN-v0.86.0.md` |
| **v0.87** | Stop-bleed (12-23 review P0) | Generic-runtime whole-family L4 blocked / release and CI shadow-guard fixes (signing password and exit code, paths-ignore, verify-release hash, mutation -RequireMatch) / doc fact fixes + extended DocsGuard | See `PLAN-v0.87.0.md` |
| **v0.88** | Wrap-up | KillExecution execution-time live snapshot + per-item results / Node write-guard boundary + policy failure paths / redacted explicit code map + decision Args guard / data directory cleanup by file-name date / winget dispatch + release locked-mode / page state convergence + home attribution / internal term leak fix | See `PLAN-v0.88.0.md` |
| **v0.88.1** | Patch | Fixes v0.88.0 regression: execution-time re-enumerated snapshot was unclassified, so project/occupancy L4 was rejected by the safety guard with Category (merge classification from the last tick for the same identity) + 3 tests + mutation | See `PLAN-v0.88.1.md` |
| **v0.89.0** | Program management I | Cleanup empty-state overlay fix + `CollEmpty` audit / Own-project third state (by exe path or directory, independent attribution, excluded from cleanup and auto-disposal) / Projects page dual sections (local projects / third-party apps) | See `PLAN-v0.89.0.md`, `REVIEW-2026-12-24.md` |
| **v0.90.0** | Program management II | Program overview: installed-software list (programs.json as a page) / read-only Windows services inventory / startup items enrichment (source, impact, restore ledger) / unified classification and attribution | See `REVIEW-2026-12-24.md` |
| **v0.91.0** | Program management III | Per-app/project protection, whitelist, auto-clean preference, budget policies; policy hit explanations; unified auto-disposal boundary and manual review | See `PLAN-v0.91.0.md`, `REVIEW-2026-12-24.md` |
| **v0.92.0** | Lease I: concurrency and queue | Server-side queue (wait/timeout/cancel), priority/preemptible, idempotency keys, state machine queued→reserving→active, `/api/queue` | See `REVIEW-2026-12-24.md` |
| **v0.93.0** | Lease II: hard evidence | plan→acquire→measured→release→restore verification chain; failure/rollback/expiry semantics and audit; structured relief; lease ledger export; project/app budgets | See `REVIEW-2026-12-24.md` |
| **v0.94.0** | Lease III: agent integration and events | SSE/cursor event stream, lifecycle notifications, CLI/MCP/SDK completion, unified Lease/Task/Resource schema (cross-machine groundwork) | See `PLAN-v0.94.0.md`, `REVIEW-2026-12-24.md` |
| **v0.95.0** | Linux I: single-machine reliability | daemon self-recovery/health checks, log rotation, configuration, install/upgrade/uninstall scripts, doctor enrichment | See `PLAN-v0.95.0.md`, `REVIEW-2026-12-24.md` |
| **v0.96.0** | Linux II: task submission and limits | Background job submit/query/cancel/history, memory/CPU/pids limits, session replay, `mempilot jobs` | See `PLAN-v0.96.0.md`, `REVIEW-2026-12-24.md` |
| **v0.97.0** | Linux III: multi-node and remote management | Node registration/aggregation, Windows multi-node dashboard, manual remote actions (no auto scheduling), unified node API, security options | See `PLAN-v0.97.0.md`, `REVIEW-2026-12-24.md` |
| **v0.98.0** | Linux IV: GPU and deep isolation | GPU observation/limits, deeper cgroup controllers/isolation, groundwork for the control plane | See `PLAN-v0.98.0.md`, `REVIEW-2026-12-24.md` |
| *v0.99+* | *Cross-machine control plane (optional, deferred)* | *Lightweight Coordinator: registration/heartbeat/task dispatch/lease queue (standalone process or delegated to wharf)* | See `REVIEW-2026-12-24.md` |
| **Parallel spike** | ETW per-process traffic | Read-only metadata, off by default, stops while gaming (needs admin; does not block main line) | 2026-12-22 spike done: technically feasible, but per-process attribution is unreliable behind a proxy/VPN and loopback is not captured - not productized for now; see `spike-etw-traffic-2026-12-22.md` |

---

## Open questions (2026-12-09 retrospective)

These need real-machine data or your decision; the code side only hardened the mechanisms:

| Question | Decides | Status |
|---|---|---|
| What really deleted audit.json | User/maintainer | Sidecar now stores size/hash; old entries are gone |
| Whether the game disconnects are caused by MemPilot | User/maintainer | `network export` bundles the scene; 3ccbb3f only proved "we cut the network" |
| Suspend ledger count (3 vs 8) | Maintainer | `tools/suspend-pairing.ps1` reruns the pairing on a real audit file |
| Signing / SignPath | User | Not touched this round; needs certificate material |
| Encoding of `check-runtime.ps1` | Maintainer | Back to pure ASCII; the CI script gate keeps checking |

---

## v0.33 — Trustworthy distribution

**Goal**: a stranger installs in 3 steps on a clean Windows machine; existing users get an
update and it succeeds. **No new features ride along.**

> **Status (2026-12-04): code complete, awaiting release approval.**
> Commits `7419709` (D5 fix, EV-20261204-001) and `0ed3b6a` (D1–D4 + D6, EV-20261204-002),
> 893 tests green (was 835). Remaining: run the wharf approval chain to publish → regenerate the
> 0.33.0 manifest with the real hash → open the first microsoft/winget-pkgs PR → set
> `WINGET_TOKEN` so later versions follow automatically.

### D1 — First winget submission (P0)

Fact correction: this is not "catch up the version", it is **submitting from zero**.
The local `manifests/` stops at `0.26.0`.

Steps:

1. Write the full `0.33.0` manifest set (version / installer / locale.en-US + locale.zh-CN),
   schema 1.10.0 (what winget-pkgs requires now), hashes from the real published assets.
2. Fork `microsoft/winget-pkgs` and open the PR (`wingetcreate` or the serialising tool).
3. Add `.github/workflows/winget.yml` so a new release opens the winget-pkgs PR
   automatically (same approach as WinMemoryCleaner's `winget.yml`). Needs a `WINGET_TOKEN` PAT.

Acceptance:
- `winget install ShuiQiongChuYunQiShi.MemPilot` installs the current version on a clean machine.
- On the next release, CI opens the winget PR by itself.

Risk: **winget-pkgs review does not require signing** (see `SIGNING.md`), so there is no need
to wait for a signature. An unsigned package still trips SmartScreen on first install — that is
D4 territory, not something winget can fix.

### D2 — Auto-update (P0)

State-machine boundaries (design first, then implement):

| Case | Behaviour |
|---|---|
| Check frequency | On start + every 24 h; fail silently offline, no dialog |
| New version found | One tray notice (reuse `NotificationPolicy` de-duplication), no auto-download |
| User accepts | Download to `%LOCALAPPDATA%\MemPilot\update\` |
| Verify | **Must** verify `SHA256SUMS.txt`; on mismatch delete and report |
| Replace | A running exe cannot replace itself → write a pending flag, and on exit a small process replaces and restarts |
| Failure | Old version stays runnable; error is written to `decisions.json`, never silent |
| Downgrade | Refuse a package older than the running version (anti-downgrade) |

Acceptance: 0.32 → 0.33 with no manual download; on a checksum failure the old version still runs.
**Not doing**: delta updates, a permanent background updater process.

### D3 — Installer + runtime detection (P0)

1. Inno Setup: per-user install (no UAC), writes PATH, optional run-at-startup, on uninstall
   optionally keeps `%APPDATA%\MemPilot`.
2. Detect the .NET 10 Desktop Runtime at install/start: if missing, give **explicit guidance**
   (download link + explanation), never a crash or an exception dialog.
3. Primary channel stays framework-dependent (173 KB); self-contained remains the
   "don't want to install a runtime" fallback.

Acceptance: clean machine → install → first run → uninstall leaves no registry/PATH/startup residue.

### D4 — Size and signing status (P1)

- Primary package stays framework-dependent; self-contained already sets
  `EnableCompressionInSingleFile`.
- **Signing is not solved in this version**: the SignPath free OSS certificate expects a
  project with meaningful usage, and a 0-star project most likely does not qualify. The correct
  order is "get downloads first, then apply". This version only:
  - corrects the statements in README / SIGNING.md that do not match reality;
  - keeps "how to verify SHA256 yourself" visible on the first screen (already there, reinforce).

### D5 — Fix the P2 defect: duplicate CombinedPageList (P0, small)

`NativeMemoryCleanerService.CleanCombinedPageList()` is implemented as
`SetMemoryListCommand(MemoryPurgeStandbyList)`, a full duplicate of the `StandbyList` item.
The real page-combining cleanup lives in `CleanCombinedMemory()`
(`SystemCombinePhysicalMemoryInformation=130`).

Action: remove the `MemoryArea.CombinedPageList` enum member and its UI checkbox (keep
`CombinedMemory`), and map or drop the `/combinedpagelist` command-line switch in `App.xaml.cs`.

Acceptance: the cache page no longer shows two items with duplicate semantics; all tests green.

### D6 — Doc corrections (P1)

- Fix the winget wording in README (zh/en); state the unsigned status accurately.
- Add this file and the competitive review, in both Chinese and English (Chinese primary,
  English structurally parallel — the standing preference).

---

## v0.34 — Credibility assets

**Goal**: turn "we are not snake oil" from a claim into something others can reproduce.

| Deliverable | Key points | Acceptance |
|---|---|---|
| Reproducible benchmark | `benchmark/` scripts + methodology doc; three-way comparison (memreduct / WMC / MemPilot); measure available / committed / standby / whether the next job succeeds. **Publish the scripts, state the limits, invite refutation** | A stranger reproduces the directional result in 30 minutes |
| `mempilot audit export` | decisions/audit JSON → human-readable MD/CSV (grouped by time / process / refusal reason) | A non-technical person can read why a process was or was not touched |
| SignPath | Apply once downloads exist; the integration shape is already in `docs/SIGNING.md` | No more "unknown publisher" on first run |
| Real users | 1–2 (AI workstation / game + dev mix) | At least one piece of feedback from someone other than the author |

**Why real users are P1**: every decision so far is based on self-testing. 0 stars + 5
downloads means **zero external awareness**, which is the biggest epistemic risk right now.

## v0.35 — Polish

1. Global hotkey + compact mode + tray usage icon (colour / middle-click).
2. Expand to 6 languages (en→ja→ko→de→fr→ru); validate conversion before scaling, don't
   ship 30 at once.
3. **Template the hard-coded Chinese strings** in `decisions.json` / `audit.json` — the hard
   blocker for localisation.

## v0.36+ — Ecosystem and B-side

- MCP registry listing, Claude Code / Codex / ZCode skill distribution, `mem_plan`
  zero-action preview demo.
- Real agent use cases: reserve memory before a ComfyUI run, training scripts, video rendering.
- B-side: stronger audit export, multi-machine / team view (**the Open Core boundary is team
  features only**; the individual edition stays complete forever).

---

## Competitive summary (details in COMPETITIVE-REVIEW)

| Dimension | Us | Best competitor |
|---|---|---|
| Decision granularity | Per-process + four evidence axes | Global threshold + name exclusion list |
| Commit modelling | Yes (physical vs commit kept apart) | **Nobody has it** |
| Returnable | Lease restores everything it suspended | None |
| Agent interface | MCP + HTTP + metrics contract | memreduct-mcp (2 stars, hotkey only) |
| Auditability | decisions/audit + source-level guards | None |
| Tests | 698 | 339 (WMC); memreduct/optimizer have 0 |
| Distribution | unsigned / no installer / no auto-update / 2 languages | 385 KB / signed / 30 languages / auto-update |
