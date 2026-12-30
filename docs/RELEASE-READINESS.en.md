# Delivery and admission checklist (v0.106.0 / A06)

> 中文主版本：[RELEASE-READINESS.md](RELEASE-READINESS.md)

This file records **verifiable facts and unfinished items only**; publishing still goes through
the wharf approval chain (current-commit evidence + dashboard approval). Labels: **measured** =
actually observed on 2026-12-16, 2026-12-19, 2026-12-20, 2026-12-21, 2026-12-22 and 2026-12-28 (local machine / independent test machine);
**code check** = read from source/config; **pending test machine** = not done yet.

## v0.106.0 candidate (2026-12-30, local work in progress; not released)

- Scope: shared Contracts library + cross-machine self-use hardening (D28–D36): new
  `src/MemPilot.Contracts` (`net10.0`: GPU DTOs/admission, constant-time `BearerAuth`,
  `FileRotation`/`JsonlRotation`) shared by Core and Node; D28 IPv4+IPv6 listening table and
  fail-closed unit attribution without `StartTimeUtc`; D29 AutoOptimize fullscreen/game/AI guard with
  logged reason; D30 `policies.json` `.bak` recovery and `LoadDegraded` pause of automatic disposal
  with logged warning; D31 planner own-project default exclusion; D32 Node single-group `autoFreeze`
  warning + `policy-autofreeze` doctor check (highest-priority group still never frozen); D33
  rocm-smi parse hardening + AMD card number; D34 service-lease fail-closed identity/no fallback;
  D35 LeaseRun Ctrl+C unsubscribe + documented JobObject bind window; D36 sample-04/05 + sensitive
  marker scan + Task B docs guard.
- Verification (local, temporary/read-only): full `dotnet test -c Release -v q -warnaserror` → 2545
  passed / 3 skipped (explicit environment skips) / 0 failed; Python tool tests 39 OK; App/Node
  Release `-warnaserror` 0 warnings; `check-version-identity.ps1 -Candidate 0.106.0` passed;
  `check-release-consistency.ps1` passed; 15 new mutations and 4 moved mutations killed individually;
  full mutation registry 198/198 killed (4 isolated worktree shards in parallel, 11.2 min measured;
  0 survived/tool error/compile error); version 0.106.0 candidate (no tag/not released).
- Release status: not released; wait for self-use observation and owner decision, then publish via the
  wharf approval chain (`v0.101.0` remains the latest Release).

## v0.105.0 candidate (2026-12-30, local work in progress; not released)

- Scope: quality gates and release consistency (D07–D10/D21/D27, S1–S7/S10/S12/S14): CI Test runs
  Release/`-warnaserror` + `MEMTEST_BASH` + Python tool tests + Linux node job; coverage gates Core
  60%/Node 60%/App 35%; release test gate matches CI; `publish-release.ps1` approval fields fail closed
  (missing commit/service rejected) and run consistency/rhythm/full-mutation gates before tagging;
  `docs/release-facts.json` + `check-release-consistency.ps1` + `check-release-rhythm.ps1` (≤2 tags/day);
  D09 doc contradictions fixed; environment-dependent tests use `[EnvironmentFact]` explicit skip;
  GUARD-GUIDE category table synced; `OnlineLookupService` cache is per-instance; `lease-run-redirect`
  mutation. S2/S3 remain cross-repo wharf-side follow-ups.
- Verification (local, temporary/read-only): full `dotnet test -c Release -v q -warnaserror` → 2528
  passed / 3 skipped (explicit environment skips) / 0 failed; Python tool tests 39 OK; App/Node Release
  `-warnaserror` 0 warnings; `check-version-identity.ps1 -Candidate 0.105.0` passed;
  `check-release-consistency.ps1` red with 7 findings before fixes and green after; 4 new mutations
  (`lease-run-redirect`, `release-approval-commit-fail-closed`, `release-consistency-released-changelog`,
  `release-rhythm-limit`) all killed; full mutation registry 183/183 killed (4 isolated worktree shards in parallel, 11.3 min measured; 0 survived/tool error/compile error); version 0.105.0 candidate (no tag/not released).
- Release status: not released; wait for self-use observation and owner decision, then publish via the
  wharf approval chain (`v0.101.0` remains the latest Release).

## v0.104.0 candidate (2026-12-30, local work in progress; not released)

- Scope: self-use UX and safety consistency (D02/D04/D22–D26, see `docs/REVIEW-2026-12-29.md`): Node Web
  validates `Host` for every `/api` request (including GET) against DNS rebinding; unified L4/remote-write
  confirmation matrix (batch-by-suggested, junk sweep, make-room L4 second confirm lists targets; policy
  delete, node freeze/unfreeze, remote job cancel confirm); `wharf.project.json` tracked; settings note for
  immediate items + unsaved dirty state + leave prompt; Leases page CLI example/API settings entries;
  Feedback page removed from the hidden set; Node page settings shortcut and read-only GPU leases card;
  policy form hint moved to top; English UI Chinese leaks fixed (habit/alert/mini bar/update/feedback count,
  `Process_PathMissing` key); min width 1120, responsive columns/trend chart, wrapping mode chips, tightened
  lease columns with tooltips; contrast ≥4.5:1; accessible icon names and tooltip fixes; unified page titles;
  midnight test fixture flake fixed (`ProjectHistoryTests`).
- Verification (local, temporary/read-only): full `dotnet test -c Release -v q -warnaserror` → 2519
  passed / 0 failed / 0 skipped; App/Node Release `-warnaserror` 0 warnings; `check-version-identity.ps1
  -Candidate 0.104.0` passed; 7 new mutations + 1 updated mutation all killed
  (`node-web-get-host-check`, `confirm-batch-l4-second`, `settings-leave-prompt`, `feedback-page-visible`,
  `habit-describe-i18n`, `app-contrast-textmuted`, `node-gpu-leases-endpoint`, `node-write-guard-before-body`);
  `docs/screenshots/{zh,en}/{home,processes}.png` retaken with the 0.104.0 Release build + temporary data
  dir (1600×975, version v0.104.0); version 0.104.0 candidate (no tag/not released).
- Release status: not released; wait for self-use observation and owner decision, then publish via the
  wharf approval chain (`v0.101.0` remains the latest Release).

## v0.103.0 candidate (2026-12-29, local work in progress; not released)

- Scope: runtime correctness (D05/D11–D20, see `docs/REVIEW-2026-12-29.md`): PolicyStore project ids and
  write-failure rollback; ResidentEngine per-stage failure streaks / RequestL3 cooldown / AutoJunkSweep
  AiActive and async L3 / bounded AutoCleanup; LeaseManager callbacks outside the lock and snapshots;
  LeaseApiService disconnect reclaim / SSE slots / constant-time token; Node `jobs.lock` + freeze ledger
  failure rollback; GPU lease owner-lost reclaim after 60 s grace / ledger compaction; run/jobs renewal
  warnings.
- Verification (local, temporary/read-only): full `dotnet test -c Release -v q -warnaserror` → 2500
  passed / 0 failed / 0 skipped; App/Node Release `-warnaserror` 0 warnings; `check-version-identity.ps1
  -Candidate 0.103.0` passed; version 0.103.0 candidate (no tag/not released).
- Release status: not released; wait for self-use observation and owner decision, then publish via the
  wharf approval chain (`v0.101.0` remains the latest Release).

## v0.102.0 candidate (2026-12-29, local work in progress; not released)

- Scope: dogfood-first (`docs/ROADMAP-v0.102-plus.md`); adds read-only
  `mempilot lease report [--days N] [--json] [--data-dir <dir>]` (ledger+events summary: outcomes/shortfall/
  wait/renew/suspend-restore/shadows/projects/requesters; writes nothing); self-use validation of 20-project
  default leases and the compute-160 upgrade to 0.101.x is in progress (`docs/PLAN-v0.102.0.md`).
- Verification (local, temporary/read-only): targeted `LeaseReportCommandTests` 3/3; full
  `dotnet test -c Release -v q -warnaserror` → 2489 passed / 0 failed / 0 skipped; App/Node Release
  `-warnaserror` 0 warnings; `check-version-identity.ps1 -Candidate 0.102.0` passed; version 0.102.0
  candidate (no tag/not released).
- Release status: not released; wait for self-use observation (1–2 weeks) and owner decision, then publish via the
  wharf approval chain (`v0.101.0` remains the latest Release).

## v0.101.0 released (2026-12-28)

- Scope: Linux node AMD GPU observation (fallback to AMD sysfs when NVIDIA is unavailable,
  `tool=amd-sysfs`/`vendor=amd`, optional `rocm-smi --showpids` with `processNote`) + node-local GPU
  leases (`GpuLeaseStore`, `run`/`jobs` add `--gpu-mode/--gpu-index`; shared same-project max,
  cross-project `exclusive` mutex, 512 MiB reserve, TTL/renew/release/expiry; `gpu leases` and
  `GET /api/node/gpu/leases`) + explicit opt-in videoai/model-hub wrappers; new
  `docs/PLAN-v0.101.0.md`; version 0.101.0.
- Real verification (2026-12-28, temporary data dirs and read-only/dummy commands only; no model or
  engine loaded):
  - WSL2 (`root@192.168.3.240:2222`): 0.101.0 binary `gpu --json` reports explicit
    `available=false` (no GPU); dummy `run` succeeds (exit 0, session recorded); GPU `run`/`jobs`
    fail-closed (exit 1, no lease/job written); `Linger=no` unchanged before/after; temp dirs removed.
  - compute-160 (`duzejun@192.168.3.160`): AMD RX 7900 XTX `gpu --json` → `available=true`,
    `tool=amd-sysfs`, `vendor=amd`, total VRAM 25,753,026,560 B,
    `processNote="rocm-smi --showpids: no KFD processes"`; isolated prefix install (fake systemctl)
    → dummy `run` ok → concurrent cross-project exclusive conflict rejected (exit 1) → lease log
    active→released; real `upgrade-linux-node.sh` to 0.101.0 then `health.ok=true`,
    `doctor.gpu=1 device(s) via amd-sysfs`, Web API `meta` has `gpu-leases` / `gpu` AMD / `leases count 0`;
    real `uninstall-linux-node.sh` stopped/removed units and binaries (data kept), then the backed-up
    0.82.0 binary/units were restored and both services are active; new metadata files created during
    the test were removed and temp dirs deleted.
  - Unverified: real Linux NVIDIA host (unit/fixture coverage only this round, as planned); hard GPU
    VRAM quotas remain out of scope.
- Plan E 20-project switch (2026-12-28, local commits): all 20 projects declare
  `resources.lease.mode="default"` (service 60/attach true; job 50/attach false; videoai explicitly
  attach true to carry engine GPU leases); 8 budgets adjusted (lianghua 27904, zhishiku 2304,
  guiyi 1792, lookout 5632, videoai 21248 keeping GPU 13312/exclusive, disk-clean 3840,
  download-guard 1280, model-hub 12288); project docs synced (videoai two paths, model-hub dual
  ports, im-bot PLAN, navigator/taiwei boundaries, zhishiku Ollama observation-only); 19 local
  project commits (memorytool manifest is ignored by `.gitignore` and was not force-added);
  exporter -> `MemPilot projects --source` verified 21 projects; see `docs/PLAN-E-LEASE-ROLLOUT.md`.
- Laptop Windows portable L2 verification (2026-12-28, temporary data dir + dummy, no install/no
  service): results and cleanup evidence in `docs/PLAN-E-LEASE-ROLLOUT.md` section 6.
- Release status: released through the wharf approval chain on 2026-12-28 (approval
  `AR-20261228-0002-43aa` / job `J-20261228-000211-950c` succeeded; evidence `EV-20261228-004`,
  2486 tests; GitHub Release `v0.101.0` non-draft); receipt in section 37.
  v0.99.0 / v0.100.0 were not released separately; their features are included in this release.

## v0.100.0 not released separately (folded into v0.101.0 on 2026-12-28)

- Scope: three-domain resource governance and third-party supervision — `ResourceGovernance`
  three-domain snapshot with `GET /api/resources`; `AppIdentityCatalog`/`MultiProcessApps` expanded to
  QQ Music/NetEase Cloud Music/Tencent Meeting/Douyin/Jianying/Bilibili;
  `PolicyRule.PressureAction` (inherit/none/trim/suspend/close) and `Source`; unified
  `ResourcePolicyReliefPlanner` wired into `ResidentEngine.Pressure` and
  `LeaseHardPlanner`/`LeasePlanner`; read-only `ResourcePrecheck` +
  `mempilot resources precheck [--json] [--apply]` + Projects page precheck card; new
  `mempilot policy set|list`, Policies page pressure-action/source controls;
  `docs/RESOURCE-METHODOLOGY{,.en}.md` and `docs/PLAN-v0.100.0.md`; en/zh 1608 keys; version 0.100.0.
- Verification (local, temporary data dirs): full `dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release --nologo`
  passed (exact counts in PLAN-v0.100.0 implementation notes and the commit message); App/Core Release
  `-warnaserror` 0 warnings; 20 new mutations all killed; Python tool tests passed; real `%APPDATA%`
  untouched; no linger enablement/sudo; published tags/Releases untouched; **not pushed, not released**.
- Release status: not released separately; per the owner's 2026-12-28 instruction it was deferred
  until all plans finished and shipped as part of the final v0.101.0 release (no dedicated
  tag/Release; v0.101.0 approval `AR-20261228-0002-43aa` / job `J-20261228-000211-950c` succeeded).
- Unverified: end-to-end GPU admission on real no-GPU/multi-GPU hosts (unit tests use injected
  snapshots for fail-closed/multi-GPU rules); real `serviceAttach` project integration and wharf
  default leases (Plan D); other hardware items keep their historical labels.

## v0.99.0 not released separately (folded into v0.101.0 on 2026-12-28)

- Scope: lease core reform (three-domain foundation) — `ResourceDomain` (`system`/`third_party`/`project`),
  multi-dimensional CPU/GPU admission, `JobObject` hard memory/CPU limits, service leases with
  `lease check/attach`, shadow leases (`/api/shadows` + `shadow.*` events), project/app priorities and
  ordering, priority columns + P20/P50/P80 quick controls in the UI; docs and version 0.99.0.
  See `docs/PLAN-v0.99.0.md`.
- Verification (local, temporary data dirs): full `dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release --nologo`
  passed (exact counts in PLAN-v0.99.0 implementation notes and the commit message); App/Core Release
  `-warnaserror` 0 warnings; 15 new mutations all killed; Python tool tests passed; real `%APPDATA%`
  untouched; no linger enablement/sudo; published tags/Releases untouched; **not pushed, not released**.
- Release status: not released separately; per the owner's 2026-12-28 instruction it was deferred
  until all plans finished and shipped as part of the final v0.101.0 release (the earlier v0.99.0
  failed precheck job and active version were abandoned and archived; no dedicated tag/Release).
- Unverified: end-to-end GPU admission on real no-GPU/multi-GPU hosts (unit tests use injected
  snapshots for fail-closed/multi-GPU rules); real `serviceAttach` project integration and wharf
  default leases (Plan D); other hardware items keep their historical labels.

## 1. Artifact list (v0.101.0, released 2026-12-28; read-only check of GitHub Release + local install)

| Artifact | Size (bytes) | SHA-256 | Source | Signing | Install method | Evidence |
|---|---|---|---|---|---|---|
| `MemPilot-0.101.0-setup.exe` | 60,566,777 | `74a8052a6a4f83ad45890c10d7e8ae69887085c912654f88bdf9aa0b63809784` | GitHub Release `v0.101.0` (release workflow run 52308392995 success; winget workflow 52309053982 success (no WINGET_TOKEN, submission skipped by design); CI 52307808585 success; approval `AR-20261228-0002-43aa` / job `J-20261228-000211-950c` succeeded; evidence `EV-20261228-004`, 2486 tests) | Unsigned (`NotSigned`; `SIGN_ENABLED` not enabled) | Per-user install (`PrivilegesRequired=lowest`, no UAC) → `%LOCALAPPDATA%\Programs\MemPilot`; no separate .NET install at runtime | measured (Release API / manifest) + code check (iss) |
| `MemPilot-0.101.0-portable.zip` | 1,362,210 | `a966c7ac8bd8d1010305e2d982c76faf54f604b547762a371cf9f00354a0c723` | same | zip cannot carry Authenticode; inner exe unsigned | unzip and run; needs .NET 10 Desktop Runtime | measured + code check |
| `MemPilot-0.101.0-win-x64.exe` | 65,643,083 | `93386d71db62c7437a8b0cd6e472b0cf9a0283c16ca3db02342ad36c82c6a50a` | same | Unsigned (`NotSigned`) | self-contained single file, no runtime needed | measured (Release API + local file) |
| `MemPilot-0.101.0-linux-x64` | 39,412,997 | `22d09c9ccd8ffd3ad30156a78b4fa5103dfd71fc58d253c6c57ff5d37750616d` | same | Unsigned (Linux ELF) | self-contained single file; `chmod +x` then use as `mempilot` (CLI/JSON + web dashboard + install/upgrade/uninstall scripts, see `docs/LINUX-NODE.md`) | measured (Release API / SHA256SUMS); compute-160 validated with 0.101.0 (isolated prefix upgrade → health check → uninstall and restore original 0.82.0) |
| `SHA256SUMS.txt` | 381 | `f65e9cf473f81692d50079b0e249b0b9ec6664b838af89d9c7c1f3260c494387` | same | plain text, not signed | verify download integrity; **hash is not a signature/identity** | measured |

Local installed copy (`%LOCALAPPDATA%\Programs\MemPilot\MemPilot.exe`) **measured (replaced with 0.101.0)**:
`FileVersion=0.101.0.0`, `ProductVersion=0.101.0+ce5e4653d7412c0692c2f4eb8e4d2b5e88fc7b34`, SHA-256 matches the release `win-x64.exe` (`93386d71…c86a50a`), signing `NotSigned`; previous 0.98.0 backed up as `MemPilot.exe.0.98.0.bak` (sha256 `0e8fdac1…d1a97d7c5`); `--version` = `0.101.0`; running `--minimized` (pid 25216, lease API 127.0.0.1:52717 listening, crash.log unchanged); installed `wharf run memorytool` default lease wrapper measured child output pass-through (`lease-pass-0101` in `keyLines`).
Linux (compute-160): upgraded to 0.101.0 during validation (AMD RX 7900 XTX probe, GPU leases, health check), then uninstalled and restored to the original 0.82.0 as planned; the node ended on 0.82.0.
winget/scoop manifests updated to 0.101.0; `check-winget-manifest.ps1 -Version v0.101.0` passes; winget workflow explicitly dispatched (`52309053982` success; `WINGET_TOKEN` unset so submission skipped).
v0.98.0 measured assets and release-chain ids are recorded in §36; full v0.101.0 receipt in §37.
Declaration consistency: `README.md` / `docs/README-zh.md` / `SECURITY.md` / `docs/SIGNING.md` / `docs/CODE-SIGNING-POLICY.md` all state that current artifacts are unsigned, matching the measurement; no hash is presented as a signature.

## 2. SignPath eligibility and signing plan

- Code/docs check (`docs/SIGNING.md`, terms checked 2026-12-04): Apache-2.0 without dual licensing,
  active public repository, releases exist, no proprietary components, public privacy and signing
  policies, Author/Reviewer/Approver roles defined → meets the recorded SignPath OSS conditions;
  **application materials are ready but not submitted/approved** (approval not verified).
- No proprietary extensions or dual-licensing plans today; any future change must re-check signing
  channel and cost separately (do not assume OSS eligibility carries over).
- Current self-sign step in release workflow is disabled by default and only useful for local
  development verification; SHA256SUMS must be computed **after** signing (code check).

## 3. Install / uninstall / reset / rollback and status

| Item | Statement | Status |
|---|---|---|
| Download source | GitHub Releases; winget not listed yet | measured (Release API); docs label winget unavailable |
| Version/hash check | Compare `Get-FileHash` with `SHA256SUMS.txt` | measured (local file matches release asset) |
| Signature check | Expect `NotSigned` today (matches declaration); after SignPath expect `Valid` | measured |
| Permissions | Installer is per-user (no UAC); standby purge needs admin | code check; standard-user install **measured** (2026-12-16 temp standard account / 2026-12-19 test machine per-user mode) |
| Network | Update check on by default (≤1/24h, immediately off-able); online lookup off by default (no requests without an endpoint); network health sampling on by default (~15 s sampling + one ICMP ping to the local default gateway per frame, off-able); lease API 127.0.0.1 only | code check + **measured** 2026-12-19 test machine: with update check off, 0 TCP connections in 45 s; with it on, only one connection to `api.github.com:443`. ICMP gateway ping is disclosed in PRIVACY/DATA-DICTIONARY and can be turned off in Settings; full isolated-network + ICMP capture still pending external |
| Data/reset | See [DATA-DICTIONARY.en.md](DATA-DICTIONARY.en.md): `/reset` deletes only 3 files; uninstall keeps data; check unresolved `suspended.json` obligations before cleanup | `/reset` has no confirm box, shows a per-file result dialog afterward: **measured** 2026-12-19 (only 3 files deleted; `decisions.json`/`suspended.json`/`behavior.json`/`programs.json`/`lease-token.txt`/`history/`/`archive/` kept; dialog text was localized Chinese); uninstall retention: **measured** below |
| Install/reinstall/upgrade/rollback/uninstall | Temporary standard user (non-admin): silent install v0.59.0 → reinstall → upgrade v0.68.0 → rollback v0.59.0 → silent uninstall; `--version` 0.59.0 / 0.68.0 / 0.59.0; install dir removed while `%APPDATA%\MemPilot` data retained; v0.69.0 installer compiles with local ISCC (default-off "also delete user data" checkbox). 2026-12-19 test machine (admin account in per-user mode): silent v0.59.0 → v0.69.0 upgrade; new uninstaller custom form, checkbox unchecked by default, completion prompt, install dir removed and `%APPDATA%\MemPilot` fully retained | **measured** (temp account deleted after verification; test-machine dirs/data/install dir cleaned; real local install/running process/user data untouched) |
| Upgrade rollback | `move exe → .old → copy → rollback move back` in `UpdateInstaller`; no `taskkill` | **measured** 2026-12-19 with the real product-generated `apply-update.cmd`: missing source → exit 2, target restored to OLD; target locked exclusively → exit 2, target stays OLD, source deleted; success → exit 0, target replaced with NEW, `.old` holds OLD, source deleted |
| Old suspend records | Load migration (`intent`→pending-verify; `restore-claimed` w/o action marker→suspended takeover, with marker→pending-verify), never silently dropped | **measured** 2026-12-19: seeded 4 old-format records in v0.59.0 → upgrade to v0.69.0 → launch; 4 records migrated as expected; `diag.log` contains `takeover` and `restore-unknown` |
| Startup duplicate ops / user edits | First original value preserved; restore conflicts surfaced (`StartupActionLedger`) | **measured** 2026-12-19 on real HKCU Run/StartupApproved temp value: Disable→Disabled; repeat→AlreadyDisabled with first original kept; external edit→Conflict (no overwrite); restore→original byte-for-byte, ledger cleared; test values removed |
| Startup flag `--minimized` | Installer autostart flag and previously documented flag; now ORed with `StartMinimizedToTray` | **measured** 2026-12-19: `--minimized` launch stays alive with 0 visible windows; normal launch control has 1 visible window; the flag was not parsed before the fix |
| Version rollback | Keep previous installer/old exe; back up `config.json` and check obligations first | **measured** 2026-12-16 temp standard account: v0.68.0 → rollback install v0.59.0 succeeded, `--version` 0.59.0 |
| Support boundary | **Sole maintainer**; **latest release only**; best-effort GitHub Issues; **no 7×24/SLA**; old versions not guaranteed | statement in this doc |

### Test-machine checklist (items completed on the test machine)

1. Rollback-capable Windows account; record hashes of `%APPDATA%\MemPilot\` and install dir.
2. Repeat install → upgrade → rollback → uninstall; diff must match the tables. — **measured 2026-12-16 / 2026-12-19**
3. Upgrade with old `suspended.json` (`intent`/`restore-claimed`/`pending-verify`): record ownership/visibility. — **measured 2026-12-19**
4. Disable update check; verify no outbound requests. — **measured 2026-12-19**: 0 TCP connections; with the switch on, only `api.github.com:443`. Full isolated-network + ICMP capture not done (default network sampling gateway ping is handled in the next privacy-doc fix).
5. Startup duplicate disable / user-edited values: originals preserved, restore reported truthfully. — **measured 2026-12-19**
6. `/reset` vs full cleanup: only 3 files removed and reported; obligations reconciled first. — **measured 2026-12-19** (result dialog localized Chinese; `/reset` has no confirm box)
7. Any failure: **block release**, record evidence and fix.

> Still pending external / next batch: signature & SignPath; A05-C3 first-time-user trial; A07–A10.
> (Privacy-doc/defaults alignment was completed on 2026-12-19, see §2/§5.) Admission stays **PAUSED** until these are cleared.

## 4. Customer admission rule (A06-C3)

Any of these → admission verdict **PAUSED** with the gap written out; never ask the customer to
bypass IT policy:

| Situation | Verdict | Gap / next step |
|---|---|---|
| Signature state contradicts declaration | **PAUSED** | stop sharing; re-check `SIGNING.md` vs file; use formal signing |
| Customer forbids unsigned artifacts | **PAUSED**, sample/source review only | need SignPath (or customer-approved signing); no workaround of IT policy |
| Customer forbids network | **PAUSED** until isolated-network test passes | disable update check, no lookup endpoint; verify and record |
| Customer rejects latest-only / sole-maintainer / no-SLA | **PAUSED** or decline | renegotiate scope; no response-time/long-term promises before contract |
| Unauthorized action, data leak, disturbed run, or wrong data shared | stop sharing immediately | notify data owner, check machines/leftovers, verify removal, reassess |

Re-check signing, hashes and this checklist **for every candidate release**.

## 5. Local verification result and external blockers

- Covered local evidence: `RedactedReportTests`, `docs/DATA-DICTIONARY.md`, `ResetAndUpdateSwitchTests`, etc.
- **Measured 2026-12-16**: repeat install/upgrade/rollback/uninstall in a temporary standard local
  account (v0.59.0 -> v0.68.0 -> v0.59.0) completed; program dir / data retention matched the docs;
  temporary account and temp dirs were removed. Uninstall prompt was replaced with a default-off
  checkbox (ISCC compile passed).
- **Measured 2026-12-19 (independent test machine, temporary environment)**:
  - Old `suspended.json` (4 records) + startup ledger through real v0.59.0→v0.69.0 upgrade: migration
    as expected; `diag.log` holds `takeover` / `restore-unknown`; `startup-actions.json` preserved;
    real HKCU ledger test passed (disable → repeat keeps first original → external edit conflict
    not overwritten → restore byte-for-byte and clears ledger).
  - `/reset` real dialog: only `config.json`/`feedback.json`/`audit.json` removed, others kept; dialog
    text was localized Chinese (before the fix it showed the literal key `App_ResetDone`); exit 0.
  - Isolated-network switch: `UpdateCheckEnabled=false` → 0 TCP connections for the process in 45 s;
    `true` → only one connection to `api.github.com:443` observed.
  - Failure-injected rollback with the real product-generated `apply-update.cmd`: copy failure and
    locked target both exit 2 with old exe intact and `.old` cleaned; success exits 0 and keeps `.old`;
    no `taskkill`.
  - New uninstaller custom form: checkbox unchecked by default, Continue → completion → install dir
    removed and `%APPDATA%\MemPilot` fully retained.
  - `--minimized` launch stays alive with 0 visible windows; normal launch control has 1 visible
    window; the flag was not parsed before the fix.
  - Temporary install dirs/data/test scripts/accounts were cleaned; real local install/running
    process/user data untouched.
- **Still pending / external**: privacy-doc/defaults aligned (2026-12-19): online lookup off by
  default; network-sampling/gateway ICMP ping disclosed in `PRIVACY.md` / `DATA-DICTIONARY.md` and
  off-able; `lookups.json` keyed by path SHA-256 with no raw path/process name; `lease-token.txt`
  written only when the lease API is enabled or manually regenerated. Remaining external items:
  full isolated-network + ICMP capture for "no network" customers; signature / SignPath (not
  submitted/approved); A05-C3 first-time-user trial; A07–A10. No enterprise-readiness claim is made.

## 6. v0.69.0 release receipt (2026-12-16)

- Commit `eb48c19` (`feat: v0.69.0 execution manual A01-A06 ... + uninstall checkbox`), tag `v0.69.0`.
- Approval `AR-20261216-0001-ae94` (dashboard "approve and run" clicked by owner) -> job
  `J-20261216-000168-eede` **succeeded** (exit 0, ~8.4 min); release workflow run `49734336644` **success**.
- Evidence: `EV-20261216-001` (`wharf test memorytool`: default chain pass, 1607 tests, bound to
  `eb48c19`, clean tree).
- Four assets present (sizes/hashes in that release's §1); `verify-release.ps1 -Version v0.69.0` ->
  `RELEASE VERIFIED (version)`; `check-version-identity.ps1 -RequireRelease` ->
  `version identity ok: csproj 0.69.0, latest tag v0.69.0`.
- Manifest: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.69.0/` and `manifests/scoop/mempilot.json`
  updated; `check-winget-manifest.ps1 -Version v0.69.0` passes.
- Local install replaced with 0.69.0 (backup `MemPilot-0.68.0.0.exe.bak`, `--version` = 0.69.0, restarted).
- Includes the uninstall-dialog ambiguity fix: the vague Yes/No prompt became an
  unchecked-by-default "also delete user data" checkbox; silent uninstall/upgrade keep data.

## 7. v0.70.0 release receipt (2026-12-19)

- Commit `aece27f` (`feat(v0.70.0): /reset localization and --minimized fixes + privacy/defaults
  alignment`), tag `v0.70.0`.
- Evidence: `EV-20261219-001` (`wharf test memorytool`: default chain pass, 1623 tests, bound to
  `aece27f`, clean tree).
- Approval `AR-20261219-0001-7cf1` (dashboard "approve and run" clicked by owner) → job
  `J-20261219-000169-ae18` **succeeded** (exit 0, 490,455 ms); CI `50454211566` success; release
  workflow `50454521673` success.
- All four assets present (sizes/hashes in §1); `verify-release.ps1 -Version v0.70.0` →
  `RELEASE VERIFIED (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok:
  csproj 0.70.0, latest tag v0.70.0`.
- Manifest: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.70.0/` and `manifests/scoop/mempilot.json`
  updated; `check-winget-manifest.ps1 -Version v0.70.0` passes.
- Local install replaced with 0.70.0 (backup `MemPilot.exe.0.69.0.bak`, `--version` = 0.70.0,
  `--minimized` start normal).
- Release includes: `/reset` localized result dialog (previously showed the literal key `App_ResetDone`),
  `--minimized` startup flag, online lookup off by default, `lookups.json` keyed by path SHA-256 with
  no process name, `lease-token.txt` written only when enabled/regenerated, and privacy/data-dictionary/
  admission docs aligned (network health sampling and gateway ICMP ping disclosed).

## 8. v0.71.0 release receipt (2026-12-20)

- Commit `1a1f160` (`feat(v0.71.0): external project (wharf) read-only observation, rating and Projects
  page`); retro/doc-drift fix `e196805`.
- Evidence: `EV-20261220-001` (`wharf test memorytool`: default chain pass, 1683 tests, bound to `1a1f160`,
  clean tree).
- Approval `AR-20261220-0003-b3cf` (dashboard "approve and run" clicked by owner) → job
  `J-20261220-000172-95d4` **succeeded** (exit 0, 448,289 ms); CI `50608870271` success; release workflow
  `50609165832` success.
- Two earlier failures recorded (both exited before any side effect; approvals consumed and retried with
  new ones): `AR-20261220-0001-5973` version lacked the `v` prefix (script requires `vX.Y.Z`, exited in
  0.86 s, no tag/push); `AR-20261220-0002-c932` transient TLS disconnect through proxy 7890 on
  `git push main` (85.8 s, no tag/push).
- All four assets present (sizes/hashes in §1); `verify-release.ps1 -Version v0.71.0` → `RELEASE VERIFIED
  (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.71.0, latest tag
  v0.71.0`.
- Manifest: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.71.0/` and `manifests/scoop/mempilot.json`
  updated; `check-winget-manifest.ps1 -Version v0.71.0` passes.
- Local install replaced with 0.71.0 (backup `MemPilot.exe.0.70.0.bak`, `--version` = 0.71.0,
  `--minimized` start normal); `%APPDATA%\MemPilot\external-projects.json` (17 projects) generated and
  `projects --json` reports over 1 / ok 7 / idle 9.
- Release includes: external project manifest (schemaVersion 1), attribution
  (unit→path→cmdline→port→tree), read-only observation/rating, `MemPilot.exe projects` CLI, the Projects
  page and the "Project observation" setting, `tools/wharf-projects-export.py`; plus the retro
  documentation-drift fixes (CHANGELOG 0.63–0.67 placed under 0.68.0, 0.70 test count 1623, ROADMAP
  baseline 2026-12-20).

## 9. v0.72.0 release receipt (2026-12-21)

- Commit `a0d732b` (`feat(v0.72.0): retro hardening + project identity unification + project-aware
  lease + observation polish`); retro commit `63df606`.
- Evidence: `EV-20261221-001` (`wharf test memorytool`: default chain pass, 1701 tests, bound to
  `a0d732b`, clean tree).
- Approval `AR-20261221-0001-b146` (dashboard "approve and run" clicked by owner) → job
  `J-20261221-000173-0c0a` **succeeded** (exit 0, 456,731 ms); CI `50727944435` success; release
  workflow `50728335760` success; succeeded on the first attempt (the new version normalisation and
  push retry were not needed; both v0.71 failure causes are now hardened).
- All four assets present (sizes/hashes in §1); `verify-release.ps1 -Version v0.72.0` →
  `RELEASE VERIFIED (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok:
  csproj 0.72.0, latest tag v0.72.0`; `check-winget-manifest.ps1 -Version v0.72.0` passes.
- Manifest: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.72.0/` and `manifests/scoop/mempilot.json`
  updated.
- Local install replaced with 0.72.0 (backup `MemPilot.exe.0.71.0.bak`, sha256 `5e615907…8d26ad`
  matches the release, `--version` = 0.72.0, `--minimized` restart); the Projects page was visually
  confirmed on the real window via UI automation.
- Release includes: release-script version normalisation (with or without `v`) + `Push-WithRetry`
  (3 attempts with backoff); post-release `[Unreleased]` guard; new DocsGuard/ReleaseGate guards;
  ARCHITECTURE data layout; CONTRIBUTING release checklist; `ExternalProjectStore` project identity
  unification; lease `project` canonicalisation + `lease.project-canonical` capability;
  `lease run --project` default budget; active leases and `source.stale` on the Projects page.

## 10. v0.73.0 release receipt (2026-12-21)

- Commit `3ba5597` (`feat(v0.73.0): project usage history/trends, project detail and over-budget alerts`).
- Evidence: `EV-20261221-002` (`wharf test memorytool`: default chain pass, 1717 tests, bound to
  `3ba5597`, clean tree).
- Approval `AR-20261221-0002-ce3c` (dashboard "approve and run" clicked by owner) → job
  `J-20261221-000174-cc5e` **succeeded** (exit 0, 553,965 ms); CI `50737402435` success; release
  workflow `50737897700` success.
- All four assets present (sizes/hashes in §1); `verify-release.ps1 -Version v0.73.0` →
  `RELEASE VERIFIED (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok:
  csproj 0.73.0, latest tag v0.73.0`; `check-winget-manifest.ps1 -Version v0.73.0` passes.
- Manifest: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.73.0/` and `manifests/scoop/mempilot.json`
  updated.
- Local install replaced with 0.73.0 (backup `MemPilot.exe.0.72.0.bak`, sha256 `7a800617…b1de89`
  matches the release, `--version` = 0.73.0, `--minimized` restart); the Projects page master-detail
  and 24h history/detail were visually confirmed on the real window; the first real history sample
  was written to `history/projects-20261221.jsonl`.
- Release includes: project usage history sampling (`history/projects-*.jsonl`, 5-minute cadence,
  30-day retention, running projects only with id/rating/aggregate numbers); Projects page
  master-detail (24h sparkline on cards; detail trend chart + budget line, rating changes,
  attributed processes); `ProjectAlertPolicy` sustained over-budget alert (≥60 s confirm, 30 min
  cooldown, balloon only + decision log); two settings toggles; unchanged `projects --json`
  contract; DocsGuard covers `projects-*.jsonl`; 1717 tests (+16).

## 11. v0.74.0 release receipt (2026-12-21)

- Commit `da302f0` (`feat(v0.74.0): cross-project 24h overview + over-budget alert convergence (quiet hours)`).
- Evidence: `EV-20261221-003` (`wharf test memorytool`: default chain pass, 1742 tests, bound to
  `da302f0`, clean tree).
- Approval `AR-20261221-0003-1a4e` (dashboard "approve and run" clicked by owner) → job
  `J-20261221-000175-28eb` **succeeded** (exit 0, ~470 s); CI `50744890290` success; release
  workflow `50745374066` success.
- All four assets present (sizes/hashes in §1); `verify-release.ps1 -Version v0.74.0` →
  `RELEASE VERIFIED (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok:
  csproj 0.74.0, latest tag v0.74.0`; `check-winget-manifest.ps1 -Version v0.74.0` passes.
- Manifest: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.74.0/` and `manifests/scoop/mempilot.json`
  updated.
- Local install replaced with 0.74.0 (backup `MemPilot.exe.0.73.0.bak`, sha256 `b8136b75…0a3888`
  matches the release, `--version` = 0.74.0, `--minimized` restart); the Projects page top 24h
  overview, History page "Project usage (24h)" card/table and Settings quiet-hours controls were
  visually confirmed on the real window; real-world over-budget alert logged once per episode.
- Release includes: `ProjectOverview` cross-project aggregation and the Projects page 24h overview
  line; History page "Project usage (24h)" card; `ProjectAlertPolicy` once-per-episode alert
  (re-arms after returning in budget); `ProjectQuietHours` quiet hours (default off, 22:00–08:00,
  overnight, deferred emit) with Settings controls; new en/zh keys; contracts unchanged; 1742 tests (+25).

## 12. v0.75.0 release receipt (2026-12-21)

- Commit `2d2cb60` (`feat(v0.75.0): explicit force-kill of project processes (L4) + read-only Linux cgroup spike`).
- Evidence: `EV-20261221-004` (`wharf test memorytool`: default chain pass, 1751 tests, bound to
  `2d2cb60`, clean tree).
- Approval `AR-20261221-0004-6965` (dashboard "approve and run" clicked by owner) → job
  `J-20261221-000176-236b` **succeeded** (exit 0, ~424 s); CI `50781970897` success; release
  workflow `50782426935` success.
- All four assets present (sizes/hashes in §1); `verify-release.ps1 -Version v0.75.0` →
  `RELEASE VERIFIED (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok:
  csproj 0.75.0, latest tag v0.75.0`; `check-winget-manifest.ps1 -Version v0.75.0` passes.
- Manifest: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.75.0/` and `manifests/scoop/mempilot.json`
  updated.
- Local install replaced with 0.75.0 (backup `MemPilot.exe.0.74.0.bak`, sha256 `1678c734…7895`
  matches the release, `--version` = 0.75.0, `--minimized` restart); end-to-end visual check on the
  installed build: detail button → "Confirm L4" → final confirmation → dummy process killed,
  protected conhost skipped, status refreshed, decision/audit/`killed.json` records correct.
- Release includes: `ProjectKillPlan` (PID + start-time ±2 s matching + `DisposalGuard.Check` hard
  invariants; changed/missing processes go to skipped); `ExternalProjectProcess.StartTimeUtc`;
  explicit L4 force-kill entry on the Projects page (two confirmations, audit/Windows event log,
  `ProjectKill` decision log, restartable); `projects --json` contract unchanged (no new fields);
  Linux cgroup read-only spike doc `docs/spike-linux-cgroup-2026-12-21.md`; new en/zh keys;
  1751 tests (+9).

## 13. v0.76.0 release receipt (2026-12-21)

- Commit `d46eef4` (`feat(v0.76.0): unified occupancy ledger — home "Who is using memory" upgrade (projects + mainstream app families, expandable / one-click L4 end)`).
- Evidence: `EV-20261221-005` (`wharf test memorytool`: default chain pass, 1777 tests, bound to
  `d46eef4`, clean tree).
- Approval `AR-20261221-0007-ae0e` (dashboard "approve and run" clicked by owner) → job
  `J-20261221-000179-af0d` **succeeded** (exit 0, ~497 s); CI `50799433586` success; release
  workflow `50799941858` success.
- All four assets present (sizes/hashes in §1); `verify-release.ps1 -Version v0.76.0` →
  `RELEASE VERIFIED (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok:
  csproj 0.76.0, latest tag v0.76.0`; `check-winget-manifest.ps1 -Version v0.76.0` passes.
- Manifest: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.76.0/` and `manifests/scoop/mempilot.json`
  updated.
- Local install replaced with 0.76.0 (backup `MemPilot.exe.0.75.0.bak`, sha256 `b2bc30fe…3426f0`
  matches the release, `FileVersion=0.76.0.0`, `ProductVersion=0.76.0+d46eef4…`, `--version` = 0.76.0).
  Real-window visual check: home page "Who is using memory (projects & apps)" shows 17 occupancy
  objects (23.5 GB total); project rows (`zhishiku`, 20 processes) appear alongside app rows
  (`微信 / WeChat`, 14 processes; `NodeJS`, 12 processes; etc.); no fake VSCode row and no split
  WeChat rows.
- Release includes: `AppIdentityCatalog` (MultiProcessApps + read-only download-guard identity
  catalogue generated by `tools/sync-dg-whitelist.py`; canonical family keys weixin/wxwork; no
  fallback for generic vendor signers) + `OccupancyLedger` (projects first → app families → else
  left out) + `KillPlan` (generalizes `ProjectKillPlan`); home page "Who is using memory" upgrade
  (expandable rows / one-click L4 end with double confirmation, safety gateway, audit, restartable,
  `OccupancyKill` decision log); in-place row updates fix button clicks and keep expanded state;
  new en/zh keys; `projects --json` contract unchanged; 1777 tests (+26).

## 14. v0.77.0 release receipt (2026-12-22)

- Commit `bd758f4` (`feat(v0.77.0): network visibility — 24h trend / structured incident events / connections by object + retro front-fixes`); tag `v0.77.0` (same commit as main).
- Evidence: `EV-20261221-007` (`wharf test memorytool`: default chain pass, 1794 tests, bound to `bd758f4`, clean tree).
- Approval `AR-20261222-0001-5d61` (dashboard "approve and run" clicked by owner) → job
  `J-20261222-000180-b5aa` **failed** (exit 1, 511,687 ms): main/tag pushed, CI `50854572934` success,
  release workflow `50855297832` success; the failure was the final wait/verify: the publish script
  exited its wait loop the second `gh release view --json assets` succeeded, while the release was
  still a draft — `verify-release.ps1` then read `isDraft=true` and printed
  `FAIL: no published release for v0.77.0`. **No publishing side effects**: re-running
  `verify-release.ps1 -Version v0.77.0` → `RELEASE VERIFIED (version)` and
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.77.0, latest tag v0.77.0`.
  The job was not re-run (it would re-dispatch the release workflow and add a red run); the lifecycle
  `release` stage therefore stays `failed`, `wharf version complete` refuses (`E_STAGE_FAILED`) and
  0.77.0 is not archived as completed (abandoned with reason, recorded here). Fix:
  `tools/publish-release.ps1` now waits for `isDraft == false` (published) before verify;
  `ReleaseGateTests.PublishScript_WaitsForPublishedReleaseNotJustAssets` guards it; included in this
  receipt commit.
- All four assets present (sizes/hashes in §1); manifest:
  `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.77.0/` and `manifests/scoop/mempilot.json` updated;
  `check-winget-manifest.ps1 -Version v0.77.0` passes.
- Local install replaced with 0.77.0 (backup `MemPilot.exe.0.76.0.bak`, sha256 `d1ff4022…27ccd0`
  matches the release, `FileVersion=0.77.0.0`, `ProductVersion=0.77.0+bd758f4…`, `--version` = 0.77.0,
  running with `--minimized`).
- Release includes: `NetworkConnections` (IPv4 TCP all states + UDP endpoint snapshot; sampler reuses
  it), `ConnectionAttribution` (pure; attributions from the occupancy ledger to project / app family /
  unattributed aggregate), `NetworkHistory` (24h reader + summary over existing `net-*.jsonl`; `-1`
  sentinel excluded from the average); Network page 24h trend / connections by object / structured
  incident events / per-tick live refresh while the tab is visible; retro front-fixes:
  `RefreshExternalProjects` moved before the UI rebuild (fixes the missing project rows on the first
  tick) + order guard, ROADMAP baseline refresh + DocsGuard guard, CONTRIBUTING maintenance note and
  installed-build L4 smoke item, README/PROJECT-SOURCE sync notes; `projects --json` / `/api/*` /
  `--metrics` / history file formats unchanged; new en/zh keys; 1794 tests (+17).

## 15. v0.78.0 release receipt (2026-12-22)

- Commit: tag `v0.78.0` points to `0e62583` (`fix(v0.78.0): ...`); the version spans `fb4a228`
  (core cleanup), `86fe95a` (dependency maintenance) and `0e62583` (settings hint wording); main
  and tag are in sync.
- Evidence: `EV-20261222-001` (`wharf test memorytool`: default chain pass, 1818 tests, bound to
  `0e62583`, clean tree).
- Approval `AR-20261222-0002-9363` (dashboard "approve and run" clicked by owner) → job
  `J-20261222-000181-3099` **succeeded** (exit 0, ~306 s); CI `50975651666` success; release
  workflow `50976645760` success; `verify-release.ps1 -Version v0.78.0` → `RELEASE VERIFIED
  (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.78.0,
  latest tag v0.78.0`; `check-winget-manifest.ps1 -Version v0.78.0` passes.
- All four assets present (sizes/hashes in §1); manifest:
  `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.78.0/` and `manifests/scoop/mempilot.json` updated.
- Local install replaced with 0.78.0 (backup `MemPilot.exe.0.77.0.bak`, sha256
  `6794ee86…5593c4fa` matches the release, `FileVersion=0.78.0.0`, `ProductVersion=0.78.0+0e62583…`,
  `--version` = 0.78.0, running with `--minimized`).
- Release includes: `NetworkHistory.FormatRangeLabels` cross-day labels and retransmit delta note;
  hidden-pages toggle `ShowHiddenPages`; `DailyJsonlTests` and extended `SelfCostRecorderTests`;
  audit i18n first slice (`AuditText`/`AuditResultConverter`/`AuditEntry.Code/Args` + `Audit_*`
  templates); atomic manifest export + `wharf-projects-export-task.ps1`; three GitHub Actions bumps
  merged (checkout v7 / setup-dotnet v6 / upload-artifact v7) and NuGet test stack + `EventLog`
  11.0.1 upgrades (#7/#13/#14/#15/#16 closed); `projects --json` / `/api/*` / `--metrics` / history
  file formats unchanged (audit entries gain optional `code`/`args`); 1818 tests (+24).
- Dependency PR note: #1/#2/#3 merged via `gh pr merge --squash` (main CI `50975651666` green);
  #7/#13/#14/#15/#16 handled together in `86fe95a` and closed; `wharf version complete` archived
  afterwards.

## 16. v0.79.0 release receipt (2026-12-22)

- Commit: tag `v0.79.0` points to `84ff392e104bfb41516037d9fb487356399f3f18` (`feat(v0.79.0): Linux
  compute node L1 ...`); main and tag in sync.
- Evidence: `EV-20261222-003` (`wharf test memorytool`: default chain pass, 1846 tests, bound to
  `84ff392`, clean tree).
- Approval `AR-20261222-0003-0554` (dashboard "approve and run" clicked by owner) -> job
  `J-20261222-000182-c923` **succeeded** (exit 0, ~305 s); CI `50984128405` success; release
  workflow `50985057010` success; `verify-release.ps1 -Version v0.79.0` -> `RELEASE VERIFIED
  (version)`; `check-version-identity.ps1 -RequireRelease` -> `version identity ok: csproj 0.79.0,
  latest tag v0.79.0`; `check-winget-manifest.ps1 -Version v0.79.0` passes.
- All five assets present: setup 60,300,622 / portable 1,013,746 / win-x64 65,375,919 /
  linux-x64 39,319,150 / SHA256SUMS 377 (hashes in that release's §1). Manifest:
  `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.79.0/` and `manifests/scoop/mempilot.json` updated.
- Local install replaced with 0.79.0 (backup `MemPilot.exe.0.78.0.bak`, `FileVersion=0.79.0.0`,
  `ProductVersion=0.79.0+84ff392…`, running with `--minimized`).
- Release includes: new `src/MemPilot.Node` (`mempilot run/status/sessions/doctor/daemon`, cgroup v2
  scope hosting, session/peak JSONL, CLI/JSON contracts); self-contained Linux single file as the
  5th release asset; 27 new Node tests (total 1846); no Windows behavior change.
- Scope: v0.79 L1 is CLI/JSON only (no visualization); compute-160 was a temp-dir verification
  (no persistent install, no linger).

## 17. v0.80.0 release receipt (2026-12-22)

- Commit: feature `4a42a1a` (`feat(v0.80.0): Linux compute node L2 ...`), followed by `2dfcd1e`
  regenerating the Node lock file (plain `net10.0` restore); tag `v0.80.0` points to
  `2dfcd1e22d6d26b84afa236688c9ecd49d326ac7`; main and tag are in sync.
- Evidence: `EV-20261222-006` (`wharf test memorytool`: default chain pass, 1869 tests, bound to
  `2dfcd1e`, clean tree).
- Approval `AR-20261222-0004-1fd5` (dashboard "approve and run" clicked by owner) → job
  `J-20261222-000183-ce83` **succeeded** (exit 0; the first wait exceeded 480 s, roughly 9 min total);
  CI `50999827760` success; release workflow `51000336713` success; `verify-release.ps1 -Version
  v0.80.0` → `RELEASE VERIFIED (version)`; `check-version-identity.ps1 -RequireRelease` →
  `version identity ok: csproj 0.80.0, latest tag v0.80.0`; `check-winget-manifest.ps1 -Version
  v0.80.0` passes.
- All five assets present (sizes/hashes in §1); manifest:
  `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.80.0/` and `manifests/scoop/mempilot.json` updated.
- Local install replaced with 0.80.0 (backup `MemPilot.exe.0.79.0.bak`, sha256 `3832db0a…6e84599`
  matches the release, `FileVersion=0.80.0.0`, `ProductVersion=0.80.0+2dfcd1e…`, running with
  `--minimized`, pid 32568; `--metrics --json` returns `version=0.80.0`, exit 0).
- Release includes: L2 policy groups/priorities/freeze-and-auto-restore (`policy.json`, pure
  `PolicyEngine`, `PolicyRunner` writing `cgroup.freeze` and the ledger, `policy`/`freeze`/`unfreeze`
  commands, daemon auto-freeze off by default + startup restore + exit unfreeze + single-instance
  lock); cgroup write primitives and `memory.high`/`cgroup.events`/`memory.events`/`cpu.weight`
  reads; 23 new tests (total 1869); no Windows behavior change (version/docs only).
- Scope: v0.80 L2 is still CLI/JSON only, no visualization (2026-12-22 instruction, deferred);
  compute-160 verification used a temp dir only (no persistent install, no linger).

## 18. v0.81.0 release receipt (2026-12-22)

- Commit: `96082273917f67960ea372df72662943a38ed41a` (`feat(v0.81.0): Linux compute node
  visualization and remote control ...`); tag `v0.81.0` points to it; the receipt commit follows.
- Evidence: `EV-20261222-007` (`wharf test memorytool`: default chain pass, 1893 tests, bound to
  `9608227`, clean tree).
- Approval `AR-20261222-0005-3577` (dashboard "approve and run" clicked by owner) → job
  `J-20261222-000184-f2e8` **succeeded** (exit 0, ~8.5 min); CI `51035539475` success; release
  workflow `51036190444` success; `verify-release.ps1 -Version v0.81.0` → `RELEASE VERIFIED
  (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.81.0,
  latest tag v0.81.0`; `check-winget-manifest.ps1 -Version v0.81.0` passes.
- All five assets present (sizes/hashes in §1); manifest:
  `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.81.0/` and `manifests/scoop/mempilot.json` updated.
- Local install replaced with 0.81.0 (backup `MemPilot.exe.0.80.0.bak`, sha256 `4dea961c…6c1ec09`
  matches the release, `FileVersion=0.81.0.0`, `ProductVersion=0.81.0+9608227…`, running with
  `--minimized` pid 9876; `--metrics --json` version=0.81.0 exit 0).
- Release includes: `mempilot web` (embedded single-file dashboard + `/api/node/*`; loopback by
  default, Bearer token required for non-loopback, token file 0600; `--read-only` disables
  writes); `PolicyActions` shared by CLI and web; the Windows "Compute node" page + settings card
  + DPAPI token + `INodeApi`/`NodeApiClient` (plain http only loopback/private); 24 new tests
  (total 1893); no change to existing Windows behavior (new page/config/strings/version only).
- Scope: visualization is the node's embedded web dashboard plus the Windows remote page; no
  native Linux desktop GUI, no multi-node, no HTTPS/user system; ETW per-process traffic is not
  productized (spike: attribution is unreliable behind a proxy).

## 19. v0.82.0 release receipt (2026-12-22)

- Commit: `b7c7825` (`chore(v0.82.0): retrospective remediation ...`) and `3ef0809`
  (`fix(v0.82.0): normalize mutation anchor line endings`); tag `v0.82.0` points to `3ef0809`.
- Evidence: `EV-20261222-009` (`wharf test memorytool`: default chain pass, 1901 tests, bound to
  `3ef0809`, clean tree).
- The first release attempt failed and was fixed: CI `51058176529` (`b7c7825`) failed in
  `MutationRegistryTests` (the `recovery-takeover` anchor contained `\r\n`, while `.gitattributes`
  now makes CI check out LF); fixed by an LF anchor plus line-ending normalization in the test.
- Approval `AR-20261222-0007-5673` (dashboard "approve and run" clicked by owner) → job
  `J-20261222-000186-ef15` **succeeded** (exit 0, ~7.3 min); CI `51073884114` success; release
  workflow `51074610981` success; `verify-release.ps1 -Version v0.82.0` → `RELEASE VERIFIED
  (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.82.0,
  latest tag v0.82.0`; `check-winget-manifest.ps1 -Version v0.82.0` passes.
- All five assets present (sizes/hashes in §1); manifest:
  `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.82.0/` and `manifests/scoop/mempilot.json` updated.
- Local install replaced with 0.82.0 (backup `MemPilot.exe.0.81.0.bak`, sha256 `c3971837…34567`
  matches the release, `FileVersion=0.82.0.0`, `ProductVersion=0.82.0+3ef0809…`, running with
  `--minimized` pid 31608; `--metrics --json` version=0.82.0 exit 0).
- compute-160: overlaid with the release `linux-x64` asset (hash matches the manifest), both
  `mempilotd`/`mempilot-web` active after restart; `/api/node/status` scopes return
  `group`/`priority` directly (temporary `policy.json` removed after verification).
- Release includes: documentation debt cleared (receipts added and renumbered, LINUX-NODE, README,
  ROADMAP baseline, COMMUNITY-TASKS, CHANGELOG); guards automated (receipt completeness, csproj-based
  version assertions, dashboard resource, 413, chart collections, CI version check); technical debt
  removed (scopes carry group/priority, node-page row reuse, shared CLI parsing,
  `.gitattributes`/`.editorconfig`). 8 new tests (total 1901). No new features; existing Windows
  behavior unchanged.
- Scope: multi-node, HTTPS/user system and a native Linux GUI remain out; ETW per-process traffic
  is not productized.

## 20. v0.83.0 release receipt (2026-12-23)

- Commits: `094bfe9` (`feat(v0.83.0): issue #9 closure`) and `e8e7bad`
  (`fix(v0.83.0): remove two time/global-state dependent test flakes`); tag `v0.83.0` points to `e8e7bad`.
- Evidence: `EV-20261222-011` (`wharf test memorytool`: default chain pass, 1906 tests, bound to
  `e8e7bad`, clean tree).
- First release attempt failed: CI `51090518323` (`094bfe9`) failed only in
  `LeaseApiTests.Conflict_WhileReliefInProgress_ReportsHolderAndRetryAfter` (3 s `SpinWait` waiting
  for thread-pool scheduling); the release job `J-20261222-000187-70d9` was therefore refused by the
  CI gate (no tag/Release), and the 0.83.0 lifecycle was recorded failed and archived with
  `wharf version abandon`.
- Fix (`e8e7bad`): `LeaseTests` now waits on a `_reliefEntered` event; `PolicyActions.Apply` takes an
  optional `localNow` (`NodeWebRoutes` passes `ctx.LocalNow()`), fixing the cross-local-midnight
  mismatch where the ledger was written with `DateTime.Now` but read with the injected time (a
  deterministic failure after 16:00 UTC); `node-cli-env` got a
  `CollectionDefinition(DisableParallelization = true)` to stop `Console.SetOut`/`MEMPILOT_DATA_DIR`
  cross-talk under parallel runs. Full suite 1906 passed 3 times in a row across local midnight; both
  classes passed 10 times each; no product behavior change (production still defaults to `DateTime.Now`).
- Approval `AR-20261223-0001-b464` (dashboard "approve and run" clicked by owner) → job
  `J-20261223-000188-f339` **succeeded** (exit 0, ~6.8 min); CI `51114886763` success; release
  workflow `51117181866` success; `verify-release.ps1 -Version v0.83.0` → `RELEASE VERIFIED
  (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.83.0,
  latest tag v0.83.0`.
- All five assets present (sizes/hashes in §1); manifest:
  `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.83.0/` and `manifests/scoop/mempilot.json` updated.
- Local install replaced with 0.83.0 (backup `MemPilot.exe.0.82.0.bak`, sha256 matches the release,
  `FileVersion=0.83.0.0`, `ProductVersion=0.83.0+e8e7bad…`, running with `--minimized`).
- Release includes: issue #9 closure (all 18 production `new AuditEntry` sites carry `Code/Args`,
  `#Key` nested templates, structured Guard/Resume, `RedactedReport` code-first) plus the test
  stability fixes above (total 1906 tests).
- Scope: free-form text inside `Args` and some decision-log reasons remain Chinese (recorded in
  `docs/I18N.md`); winget PR, signing and real-user validation are still not advanced.

## 21. v0.84.0 release receipt (2026-12-23)

- Commit: `c20eb82` (`feat(v0.84.0): safety tightening`); tag `v0.84.0`.
- Evidence: `EV-20261223-001` (`wharf test memorytool`: default chain pass, 1922 tests, bound to
  `c20eb82`, clean tree).
- Approval `AR-20261223-0002-c9c4` (dashboard "approve and run" clicked by owner) → job
  `J-20261223-000189-12ba` **succeeded** (exit 0, ~4.4 min); CI `51248312415` success; release
  workflow `51249353317` success; `verify-release.ps1 -Version v0.84.0` → `RELEASE VERIFIED
  (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.84.0,
  latest tag v0.84.0`.
- All five assets present (sizes/hashes in §1); manifest:
  `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.84.0/` and `manifests/scoop/mempilot.json` updated.
- Local install replaced with 0.84.0 (backup `MemPilot.exe.0.83.0.bak`, sha256 matches the release,
  `FileVersion=0.84.0.0`, `ProductVersion=0.84.0+c20eb82…`, running with `--minimized`).
- Release includes (no new features, all tightening):
  - Windows: `KillPlan` uses only the live snapshot (`KillCandidate` no longer carries
    `ProcessInfo`); the publisher fallback in `AppIdentityCatalog` accepts only verified signature
    subjects; legacy WeChat/WeCom binary names join the multi-process protection; `KillExecution`
    freezes the confirmed set and shares one mutex between the Projects and Occupancy flows;
    confirmation dialogs list every target with a cross-project warning.
  - Linux node (frozen after the P0 fixes): observe-only no longer unfreezes scopes it does not
    own; a restart rebuilds ownership and the freeze start time; web writes that fail return 409;
    write requests validate JSON/Origin/Host; token comparison is constant-time; the client
    refuses redirects and link-local addresses and caps the response body.
- Unverified / remaining: real Linux/cgroup behavior is still not verified in CI or on a real
  machine (only fake-tree unit tests on Windows); compute-160 was not updated; the L4 end-to-end
  path was not replayed on the installed build (the dev-build smoke only confirmed the UI renders
  with a temporary data directory and did not click L4).

## 22. v0.85.0 release receipt (2026-12-23)

- Commit: `512c01f` (`feat(v0.85.0): engineering and factual cleanup`); tag `v0.85.0`.
- Evidence: `EV-20261223-002` (`wharf test memorytool`: default chain pass, 1928 tests, bound to
  `512c01f`, clean tree).
- Approval `AR-20261223-0003-3851` (dashboard "approve and run" clicked by owner) → job
  `J-20261223-000190-ccf9` **succeeded** (exit 0, ~4.8 min); CI `51258661804` success; release
  workflow `51259661933` success; `verify-release.ps1 -Version v0.85.0` → `RELEASE VERIFIED
  (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.85.0,
  latest tag v0.85.0`.
- All five assets present (sizes/hashes in §1); manifest:
  `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.85.0/` and `manifests/scoop/mempilot.json` updated.
- Local install replaced with 0.85.0 (backup `MemPilot.exe.0.84.0.bak`, sha256 matches the release,
  `FileVersion=0.85.0.0`, `ProductVersion=0.85.0+512c01f…`, running with `--minimized`).
- Release includes (no new features): computed DocsGuard and factual documentation fixes
  (screenshots retaken), i18n leftovers structured with two new guards, stricter test/CI gates
  (test project `-warnaserror`, injectable NetworkMonitor clock, locked-mode for every project,
  PR trigger, signing fails when material is missing), mutation anchor line-ending normalization
  plus two new mutations, and a release-recovery section in CONTRIBUTING. Total 1928 tests (+6).
- Unverified / remaining: real Linux/cgroup behavior; compute-160 not updated; L4 end-to-end not
  replayed on the installed build; the concurrency timing of `LeaseApiTests` needs a few more CI
  rounds to call stable.

## 23. v0.86.0 release receipt (2026-12-23)

- Commit: `1ff0f41` (`feat(v0.86.0): experience and noise cleanup`); tag `v0.86.0`.
- Evidence: `EV-20261223-003` (`wharf test memorytool`: default chain pass, 1936 tests, bound to
  `1ff0f41`, clean tree).
- Approval `AR-20261223-0004-2f6b` (dashboard "approve and run" clicked by owner) → job
  `J-20261223-000191-5f27` **succeeded** (exit 0, ~254 s); CI `51277632232` success; release
  workflow `51278590784` success; `verify-release.ps1 -Version v0.86.0` → `RELEASE VERIFIED
  (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.86.0,
  latest tag v0.86.0`.
- All five assets present (sizes/hashes in §1); manifest:
  `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.86.0/` and `manifests/scoop/mempilot.json` updated.
- Local install replaced with 0.86.0 (backup `MemPilot.exe.0.85.0.bak`, sha256 matches the release,
  `FileVersion=0.86.0.0`, `ProductVersion=0.86.0+1ff0f41…`, running with `--minimized`).
- Release includes (no new feature areas): `tools/self-cost-report.py`; honest UI states (project
  overview keeps unknown values null, alert switch semantics, kill button driven by the real
  preview, node page read-only disable and hidden-tab polling stop, network history read failure
  distinguished, invalid quiet-hours input reported); Linux node contract fixes (cross-midnight
  window, invalid query 400, token/ledger 0600); data-directory size display with safe history
  cleanup; unified kill terminology. Total 1936 tests (+8).
- Unverified / remaining: the Settings "Data directory" card sits at the bottom of the page and a
  scrolled screenshot was not obtained (UIA does not expose the ScrollViewer and wheel injection did
  not take effect); only normal page rendering and unit-tested logic were confirmed. Real
  Linux/cgroup behavior; compute-160 not updated; L4 end-to-end not replayed on the installed build.

## 24. v0.87.0 release receipt (2026-12-23)

- Commits: `f7ba15a` (feat: stop-bleed — generic-runtime whole-family L4 block / release and CI
  shadow-guard fixes / doc facts + DocsGuard), `f1a4842` (fix: drop unused Theory parameter
  `basisFamily`, CI xUnit1026), `9029bce` (fix: `-RequireMatch` only enforced for `src/` changes);
  tag `v0.87.0` points at `9029bce`.
- Failures and recovery: `AR-20261223-0005-789c` (`f7ba15a`) blocked by CI xUnit1026 under
  `-warnaserror`; `AR-20261223-0006-dcef` (`f1a4842`) blocked by CI `-Changed -RequireMatch`
  (a test-only commit has no mutation entry; `9029bce` narrowed it to src-only). Both jobs
  refused to tag after CI failed — no side effects; lifecycle was abandoned and restarted.
- Evidence: `EV-20261223-006` (`wharf test memorytool`: default chain pass, 1948 tests, bound to
  `9029bce`, clean tree).
- Approval `AR-20261223-0007-160e` (dashboard click by the owner) → job
  `J-20261223-000194-b419` **succeeded** (exit 0, ~279 s); CI `51336152503` success; release
  workflow `51337226694` success; `verify-release.ps1 -Version v0.87.0` → `RELEASE VERIFIED
  (version)` (including SHA256SUMS vs asset digests); `check-version-identity.ps1 -RequireRelease`
  → `version identity ok: csproj 0.87.0, latest tag v0.87.0`.
- Five assets present (sizes/hashes in §1); manifests: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.87.0/`
  and `manifests/scoop/mempilot.json` updated; `check-winget-manifest.ps1 -Version v0.87.0` passes.
- Local install replaced with 0.87.0 (backup `MemPilot.exe.0.86.0.bak`, sha256 matches the release,
  `FileVersion=0.87.0.0`, `ProductVersion=0.87.0+9029bce…`, running `--minimized`).
- Content (no new feature areas): R23-01 generic runtimes (`python`/`nodejs`/`git`) app-family
  candidates rejected at planning time (`DisposalReject.Category`, even with
  `ManualOverride=true`); hard invariants still checked first; ordinary app families and per-PID
  process-page kills unchanged. R23-02 signing checks `PFX_PASSWORD` and signtool exit code; CI
  stops ignoring docs/manifests paths; `mutation-check -Changed -RequireMatch` enforced for `src/`
  changes; `verify-release.ps1` checks SHA256SUMS against digests. R23-07 doc facts + extended
  DocsGuard. Total 1948 tests (+7).
- Unverified / remaining: real Linux/cgroup behavior; compute-160 not updated; L4 not replayed on
  the installed build; historical release numbers not backfilled.

## 25. v0.88.0 release receipt (2026-12-24)

- Commits: `da5b04a` (feat: wrap-up — T04–T09 / T13–T15) + `46db682` (chore: mutation anchor fix
  `node-write-guard-before-body`); tag `v0.88.0` points at `46db682`.
- Failure and recovery: `AR-20261224-0001-5606` → job `J-20261224-000195-6792` failed (exit 1, 14s):
  a dev build inside the repo (`src\MemPilot.App\bin\Release\net10.0-windows\MemPilot.exe`, PID 22432)
  was still running and locked `bin\Release\...\MemPilot.dll`; `dotnet build` failed after 10 retries
  (`MSB3027`). The failure happened before tagging — **no side effects**. Process stopped →
  `wharf version abandon` → `version start` → `wharf test` → new approval.
- Evidence: `EV-20261224-001` (`wharf test memorytool`: default chain pass, 1976 tests, bound to `46db682`, clean tree).
- Approval `AR-20261224-0002-0674` (clicked by the owner in the dashboard) → job `J-20261224-000196-c7e2`
  **succeeded** (exit 0, ~256 s); CI `51378403942` success; release workflow `51499062978` success;
  winget workflow `51499520907` success (explicit dispatch cascade works; submission skipped without `WINGET_TOKEN`);
  `verify-release.ps1 -Version v0.88.0` → `RELEASE VERIFIED (version)`; `check-version-identity.ps1 -RequireRelease`
  → `version identity ok: csproj 0.88.0, latest tag v0.88.0`.
- Five assets present (measured values in the table below); manifests: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.88.0/` and
  `manifests/scoop/mempilot.json` updated; `check-winget-manifest.ps1 -Version v0.88.0` passes.

| 0.88.0 asset | Size (bytes) | SHA-256 |
|---|---|---|
| `MemPilot-0.88.0-setup.exe` | 60,337,984 | `bea3563aa6cf4a086268b6810f14eeb9b09f529885e312b6b40d33dfd02f8af6` |
| `MemPilot-0.88.0-portable.zip` | 1,055,911 | `de3126664d8ac5f26f66ebedceb0c923a3163f5d69360410a5915a65c3965853` |
| `MemPilot-0.88.0-win-x64.exe` | 65,412,862 | `0e6318cb538063e99948541c4e26c946f8b24692d33498bcdf0c2126ed89cfa7` |
| `MemPilot-0.88.0-linux-x64` | 39,352,723 | `147b42dbc71aba8ace6d60fed1bc570d32245c359665f7d12acfa3d9d557a411` |
| `SHA256SUMS.txt` | 377 | `c8f91bc617bc039cdc482f4a4160ea3410fb36100537ecb5a0ebe38f0a16af66` |
- Local install replaced with 0.88.0 (backup `MemPilot.exe.0.87.0.bak`, sha256 matches the release,
  `FileVersion=0.88.0.0`, `ProductVersion=0.88.0+46db682…`, running `--minimized`).
- Content: see `CHANGELOG.md` [0.88.0] and `docs/PLAN-v0.88.0.md`; 1976 tests (+28).
- Installed-build L4 replay (T08): temporary `MEMPILOT_DATA_DIR` + `DummyL4` dummy project + `mpdummy.exe`
  (ping copy) through UI double confirmation; **found a regression**: the execution-time re-enumerated
  `ProcessInfo` was unclassified (`Category=Unknown`), so `DisposalGuard` rejected it (`guard.rejected_manual`
  / `#Guard_category`; decision requested 1 / succeeded 0 / skipped 1 / failed 1). Fixed in v0.88.1 (see §26).
- Unverified / remaining: real Linux/cgroup behaviour; compute-160 not updated; `PriorityAdvisor` dead-path
  assessment (recorded, code kept).

## 26. v0.88.1 release receipt (2026-12-24)

- Commit: `fc9f86f` (fix: merge classification fields for the execution-time re-enumerated snapshot + 3 tests and
  mutation; includes the v0.88.1 version bump and docs); tag `v0.88.1` points at `fc9f86f`.
- Evidence: `EV-20261224-002` (`wharf test memorytool`: default chain pass, 1979 tests, bound to `fc9f86f`, clean tree).
- Approval `AR-20261224-0003-81ab` (clicked by the owner in the dashboard) → job `J-20261224-000197-4c97`
  **succeeded** (exit 0, ~293 s); CI `51504870404` success; release workflow `51515088192` success;
  winget workflow `51515634602` success (explicit dispatch cascade; submission skipped without `WINGET_TOKEN`);
  `verify-release.ps1 -Version v0.88.1` → `RELEASE VERIFIED (version)` (SHA256SUMS + asset digests checked);
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.88.1, latest tag v0.88.1`.
- Five assets present (sizes/hashes in §1); manifests: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.88.1/` and
  `manifests/scoop/mempilot.json` updated; `check-winget-manifest.ps1 -Version v0.88.1` passes.
- Local install replaced with 0.88.1 (backup `MemPilot.exe.0.88.0.bak`, sha256 matches the release,
  `FileVersion=0.88.1.0`, `ProductVersion=0.88.1+fc9f86f…`, running `--minimized`).
- Content: `MainViewModel.WithClassification` merges classification/protection fields from the last classified
  tick snapshot by PID + start time (±2 s); `KillSnapshotTests` (3 tests) + mutation `kill-snapshot-classification`;
  1979 tests (+3).
- Installed-build L4 replay (T08 re-check): temporary `MEMPILOT_DATA_DIR` + `DummyL4`/`mpdummy.exe`, UI double
  confirmation → audit `cleanup.l4_kill` "force-killed", decision requested 1 / succeeded 1 / skipped 1 / failed 0,
  dummy exited; regression confirmed fixed.
- Unverified / remaining: real Linux/cgroup behaviour; compute-160 not updated; `PriorityAdvisor` dead-path
  assessment (recorded, code kept).

## 27. v0.89.0 release receipt (2026-12-24)

- Commit: `8229990` (feat: program management I — T01 empty-state fix / T02 own projects / T03 Projects page dual
  sections; includes the 0.89.0 version bump and docs); tag `v0.89.0` points at `8229990`; the receipt/manifest/
  screenshot commit is pushed to main afterwards.
- Evidence: `EV-20261224-003` (`wharf test memorytool`: default chain pass, 2004 tests, bound to `8229990`, clean tree).
- Approval `AR-20261224-0004-78d1` (clicked by the owner in the dashboard) → job `J-20261224-000198-1d26`
  **succeeded** (exit 0); CI `51572250168` success; release workflow `51573360602` success;
  winget workflow `51573815382` success (explicit dispatch cascade; submission skipped without `WINGET_TOKEN`);
  `verify-release.ps1 -Version v0.89.0` → `RELEASE VERIFIED (version)` (SHA256SUMS + asset digests checked).
- Five assets present (sizes/hashes in §1); manifests: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.89.0/` and
  `manifests/scoop/mempilot.json` updated; `check-winget-manifest.ps1 -Version v0.89.0` passes.
- Local install replaced with 0.89.0 (backup `MemPilot.exe.0.88.1.bak`, sha256 matches the release,
  `FileVersion=0.89.0.0`, `ProductVersion=0.89.0+8229990…`, running `--minimized`).
- Content: T01 six empty-state overlays bind explicit boolean VM properties (legacy `CollEmpty` removed);
  T02 own projects (`MarkOwnProject` by exe path/folder, `DisposalGuard` preference layer `OwnProject` +
  explicit `UnusedDetector`/review-queue filters, manual confirm annotation, review queue aggregated by path
  with four actions, process badge/filter/context menu, Settings registry list); T03 Projects page dual
  sections (third-party apps reuse occupancy-ledger app rows and the existing confirmed kill flow);
  23 new i18n keys (en/zh 1119); 2004 tests (1979 → 2004); 4 new mutations (`own-project-guard` /
  `own-project-unused-detector` / `own-project-review-queue` / `empty-state-unused-notify`) all verified red.
- Installed-build smoke (0.89.0 + temporary `MEMPILOT_DATA_DIR`, real `%APPDATA%` untouched): Cleanup candidates
  render without the empty-state overlay; review queue shows `guiyi ×5` aggregation + four actions and removes
  the `guiyi` row after marking it as an own project; process page "Own projects" filter + badge; Settings
  registry list removes and restores; Projects dual sections/third-party app detail (zh/en); screenshots in §1.
- Unverified / remaining: real Linux/cgroup behaviour; compute-160 not updated; `Tabs.cs` `node` tab auto-poll
  mapping appears broken (pre-existing, not changed in this release, recorded in HANDOFF).

## 28. v0.90.0 release receipt (2026-12-24)

- Commit: `9737863` (includes `ee7a836` feat: program management II — program overview + `396467f` column width/wording
  fixes; includes the 0.90.0 version bump and docs); tag `v0.90.0` points at `9737863`; the receipt/manifest/
  screenshot commit is pushed to main afterwards.
- Evidence: `EV-20261224-004` (`wharf test memorytool`: default chain pass, 2024 tests, bound to `9737863`, clean tree).
- Approval `AR-20261224-0005-fb74` (clicked by the owner in the dashboard) → job `J-20261224-000199-9184`
  **succeeded** (exit 0, ~262 s); CI `51590707535` success; release workflow `51594932877` success;
  winget workflow `51595477611` success (explicit dispatch cascade; submission skipped without `WINGET_TOKEN`);
  `verify-release.ps1 -Version v0.90.0` → `RELEASE VERIFIED (version)` (SHA256SUMS + asset digests checked).
- Five assets present (sizes/hashes in §1); manifests: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.90.0/` and
  `manifests/scoop/mempilot.json` updated; `check-winget-manifest.ps1 -Version v0.90.0` passes.
- Local install replaced with 0.90.0 (backup `MemPilot.exe.0.89.0.bak`, sha256 matches the release,
  `FileVersion=0.90.0.0`, `ProductVersion=0.90.0+9737863…`, running `--minimized`).
- Content: new "Program overview" tab (core group, `Tag=programs`, three in-page sections: installed software /
  services (read-only) / startup items): T01 `ProgramCatalogService` extension (SchemaVersion 1→2; keep registry entries
  without an exe; parse EstimatedSize/InstallDate/UninstallString/QuietUninstallString/RegistryKey; 301 rows; shared roots
  excluded from `FindByPath` prefixing), program overview rows/search/filter/detail (copy uninstall command + open Windows
  uninstall entry; never executes uninstall) + mark/clear own project; T02 read-only services inventory (state/start type/
  process/PID/driver/owning program/ownership/path + 6 filter chips, no start/stop/disable buttons); T03 startup items
  enrichment (source/impact/restore ledger; pass scheduled tasks and auto services; ledger list + per-item restore +
  restore all; moved from the Cleanup page); T04 `ProgramInventory.ResolveOwnership` unified ownership across the three
  lists; T05 five new mutations (`programs-catalog-keeps-no-exe` / `programs-ownership-priority` /
  `programs-startup-impact-service` / `programs-startup-enum-tasks-services` / `services-scm-flags`) plus one XAML guard
  mutation (`programs-xaml-ledger-binding`).
- Pre-existing defects fixed: `ServiceService.EnumerateServices` passed `0xFFFFFFFF` to `EnumServicesStatusEx`
  (invalid type/state mask → service enumeration always empty and classification `svcByPid` always empty); now uses
  `SERVICE_TYPE_ALL=0x3F` / `SERVICE_STATE_ALL=0x03` + `ERROR_MORE_DATA` retry; `ScheduledTaskService.Parse` skips
  repeated header rows and duplicate task rows and filters `\Microsoft\Windows\*` built-in tasks and hidden startup-folder
  files; `MainWindow.Tabs.cs` maps `node` to `node` so node-page auto-polling works; `ProgramInventory.IsSharedDirectory`
  keeps System32 / Program Files root etc. from being used for process matching or owning-program prefixing (fixes
  svchost→LiveCaptions misattribution and 166-process over-count).
- Installed-build smoke (0.90.0 + temporary `MEMPILOT_DATA_DIR`, real `%APPDATA%` untouched): Program overview shows
  installed software 301 (running 41) / services 840 (running 321 · auto 127) / startup items 195 (enabled 191 ·
  disabled 4 · ledger 1); own-project filter finds `WinMemoryCleaner` with ownership + "Clear own-project mark" in detail;
  read-only services list/filter/owning program normal; startup items sorted reversible→read-only with ledger row and
  "Restore selected"; zh/en both normal; screenshots in §1.
- Unverified / remaining: real Linux/cgroup behaviour; compute-160 not updated; reversible service start/stop/disable
  actions not included in this release (still read-only); the program catalog never executes uninstall commands (entry
  point only); real external-user trial / winget PR / SignPath remain deferred.

## 29. v0.91.0 release receipts (2026-12-25)

- Commit: `d48ccf8` (includes `572ef84` feat: program management III — Policy center + `d48ccf8` column width/truncation/gate-reason copy and key-count fixes; includes 0.91.0 version and docs); tag `v0.91.0` points to `d48ccf8`; receipt/manifest commit pushed to main afterwards.
- Evidence: `EV-20261225-001` (`wharf test memorytool`: default chain pass, 2063 tests, bound to `d48ccf8`, clean tree).
- Approval `AR-20261225-0001-c8d3` (clicked by the owner in the dashboard) → job `J-20261225-000200-7b91` **succeeded** (exit 0, ~256 s); CI `51731228885` success; release workflow `51731908117` success; winget workflow `51732413428` success (explicit dispatch cascade; submission skipped without `WINGET_TOKEN`); `verify-release.ps1 -Version v0.91.0` → `RELEASE VERIFIED (version)` (SHA256SUMS + asset digests checked); `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.91.0, latest tag v0.91.0`.
- Five assets present (sizes/hashes in §1); manifests: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.91.0/` and `manifests/scoop/mempilot.json` updated; `check-winget-manifest.ps1 -Version v0.91.0` passes.
- Local install replaced with 0.91.0 (backup `MemPilot.exe.0.90.0.bak`, sha256 matches the release `04ee96b8…b0389`, `FileVersion=0.91.0.0`, `ProductVersion=0.91.0+d48ccf8…`, running `--minimized`).
- Content: new "Policies" tab (core group, `Tag=policies`, three in-page sections: rules / effective & hits / pre-disposal preview): T01 `PolicyStore` (`policies.json` SchemaVersion=1, copy-on-write; 5 modes, 4 target kinds, budget MB, same-target dedupe) + `PolicyEvaluator` (hit sources / app grouping / budget state) + `PolicyPreview` (four-source read-only preview) + `DisposalGuard` preference layer `DisposalReject.Policy` / `PolicyOptIn`; T02 policy page (rules table + form validation/prefill/delete, effective & hits table + search + 5 filter chips + detail hit/boundary explanation + prefill, preview table + four-path switch state + refresh); T03 automatic/manual boundary unified (manual boundary uses `manualOverride=true`; own project/policy protect annotated in confirm notes; review queue unchanged; no new query-bypassing path and no automatic L4); T04 5 new test files + `UiStructureTests` guards + 6 mutations (`policy-whitelist-guard`, `policy-trimonly-l3`, `policy-allow-workload-optin`, `policy-unused-whitelist`, `policy-project-budget-override`, `policies-xaml-preview-binding`) all killed; T05 i18n 1214 → 1349 keys (ja/ko/de/ru 3.3%); ARCHITECTURE 14 visible pages; DATA-DICTIONARY adds `policies.json`.
- Pre-existing defect fixed: `UnusedDetector` did not exclude `p.IsWhitelisted` (feedback keep / config whitelist) or policy whitelist/protect processes (they appeared in the Cleanup candidate list but were blocked by the gate at execution) → now hard-excluded.
- Installed-build smoke (0.91.0 build `d48ccf8` + temporary `MEMPILOT_DATA_DIR`, real `%APPDATA%` untouched): policy page three sections switch normally; rule save/same-target update/delete/form validation; effective & hits grouped by exe (rule hit, whitelist block, over-budget badge, category block, mode keep, feedback keep, unknown review queue), detail hits/auto boundary L1–L4/manual boundary; pre-disposal preview shows 3 rows (rule-allowed but category-blocked → blocked; two rule-allowed dummy processes → will run); zh/en both normal; screenshots in §1.
- Unverified / remaining: real Linux/cgroup behaviour; compute-160 not updated; real external-user trial / winget PR / SignPath remain deferred; automatic paths (AutoCleanup/JunkSweep/StartupJunk) were verified only with dummy targets and a temporary data dir — no policy relaxation was exercised on real user processes.

## 30. v0.92.0 release receipt (2026-12-25)

- Commit: `0c95a65` (includes `56a3a1f` feat: Lease I — server-side queue/timeout-cancel/priority & preemptible/idempotency keys + Leases page; `0c95a65` lease-page column widths/empty state/holder semantics fixes and screenshots/copy sync; includes the 0.92.0 version and docs); tag `v0.92.0` points to `0c95a65`; the receipt/manifest commit is pushed to main afterwards.
- Evidence: `EV-20261225-002` (`wharf test memorytool`: default chain pass, 2112 tests, bound to `0c95a65`, clean tree).
- Approval `AR-20261225-0003-710f` (clicked by the owner in the dashboard) → job `J-20261225-000201-3a7f` **succeeded** (exit 0, ~339 s); CI `51779655759` success; release workflow `51780201713` success; winget workflow `51780515354` success (explicit dispatch cascade; submission skipped without `WINGET_TOKEN`); `verify-release.ps1 -Version v0.92.0` → `RELEASE VERIFIED (version)` (SHA256SUMS + asset digests checked); `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.92.0, latest tag v0.92.0`.
- Five assets present (sizes/hashes in §1); manifests: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.92.0/` and `manifests/scoop/mempilot.json` updated; `check-winget-manifest.ps1 -Version v0.92.0` passes.
- Local install replaced with 0.92.0 (backup `MemPilot.exe.0.91.0.bak`, sha256 matches the release `ffe6e8b7…afdf16a`, `FileVersion=0.92.0.0`, `ProductVersion=0.92.0+0c95a65…`, running `--minimized`).
- Content: new "Leases" tab (core group end, `Tag=leases`; three tables: active leases / server queue / recent queue outcomes + summary card + current-relief holder + read-only yield suggestions + cancel selected queue entry + explicit empty states; read-only observation): T01 `LeaseQueuePolicy` (wait clamp 0–600, priority→non-preemptible→FIFO ordering, request fingerprint excludes `waitSeconds`, caps 32 / recent 20 / idempotency 1024·24h) + `LeaseManager` state machine `queued→reserving→active` (terminal `cancelled/timed_out/failed`) + in-memory idempotency table (same key+fingerprint replays current/terminal snapshot with `idempotentReplay`, different fingerprint conflicts, timeout/cancel/failure release the key) + `RecentQueue` + `YieldSuggestions` (lower-priority preemptible active leases, read-only, never auto-released) + `TryReserve` queue fairness; `AutoLeaseCoordinator` skips while queued; `LeaseHttp` per-call timeout + new error messages; T02 `LeaseApiService` long-poll (`POST /api/lease` + `waitSeconds`; 0 = old 409 contract), background queue pump, `GET /api/queue`, `DELETE /api/queue/{id}`, `Idempotency-Key` header/body, disconnect auto-cancel, `/api/status` adds `lease.queue` / `lease.idempotency` / `queueLength` / limits, 429 `queue_full`, connections 64; T03 Leases page VM/XAML/routing/refresh/cancel + MCP `mem_lease` (waitSeconds/idempotencyKey in body, new errors, long timeout) + `lease run --idempotency-key`/body wait + `skills/mempilot/SKILL.md`; T04 new `LeaseQueueTests` / `LeaseApiQueueTests` / `LeasesPageTests` + extended `AutoLeaseCoordinatorTests` / `McpServerTests` / `LeaseRunOptionTests` / `UiStructureTests`; 6 mutations (`lease-queue-priority-order`, `lease-queue-timeout`, `lease-queue-cancel`, `lease-idempotency-replay`, `lease-mcp-wait-forward`, `leases-xaml-queue-binding`) all killed; T05 i18n 1349 → 1407 keys (ja/ko/de/ru 3.1%); LEASE-API/ARCHITECTURE/I18N/ROADMAP/CHANGELOG/READMEs/SKILL/HANDOFF/PLAN synced; ARCHITECTURE 15 visible pages.
- Deviations/findings: `Preemptible` was stored but never consumed (CHANGELOG 0.62 claimed "used for suggestions") → now feeds queue ordering and read-only yield suggestions without relaxing the "never auto-release active leases / never dispose processes" boundary; `LeaseManager.BeginIdempotent` calls `CheckExpirations` first so replay cannot read an expired-still-active snapshot; `/api/queue` and the Leases page holder report only `state=reserving` (new `LeaseManager.CurrentReserving`), never an active lease; lease-page column widths/empty overlays retuned from zh/en screenshots (empty text shifted below headers), English `Common_ListSeparator` set to `, ` with yield-join space fix and compact `(-x)` shortfall format.
- Installed-build smoke (0.92.0 build `0c95a65` + temporary `MEMPILOT_DATA_DIR`, real `%APPDATA%` untouched): on the temporary lease APIs (ports 52718/52719), 4 ObserveOnly seed leases (`requesterPid=999999`, no disposal) populate the active table; 12 concurrent soft lease requests (`waitSeconds=25`) produce 11 queued rows and recent outcomes (those soft reliefs performed L1 working-set trim on the safe subset only — no L2/L3/L4); page shows summary/active/queue/recent/yield suggestions/empty states/cancel queue; zh/en both normal; screenshots in §1.
- Unverified / remaining: real Linux/cgroup behaviour; compute-160 not updated; real external-user trial / winget PR / SignPath remain deferred; queue/disconnect-cancel verified only over real TCP on loopback with a temporary data dir; no compatibility test against real third-party clients (legacy wait=0 409 contract covered by existing tests); no policy relaxation exercised on real business processes.

## 31. v0.93.0 release receipt (2026-12-25)

- Commits: `d9efabe` (includes `beca085` feat: Lease II — verification chain / structured relief / budget gate / ledger and evidence view; `d9efabe` hardens detail binding guards and the ledger retention mutation anchor); tag `v0.93.0` points at `d9efabe`; receipt/manifest commit pushed to main afterwards.
- Evidence: `EV-20261225-003` (`wharf test memorytool`: default chain pass, 2162 tests, bound to `d9efabe`, clean tree).
- Approval `AR-20261225-0004-e41c` (clicked by the owner in the dashboard) → job `J-20261225-000202-72bd` **succeeded** (exit 0, ~264 s); CI `51795677134` success; release workflow `51796340246` success; winget workflow `51796715519` success (explicit dispatch; submission skipped without `WINGET_TOKEN`); `verify-release.ps1 -Version v0.93.0` → `RELEASE VERIFIED (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.93.0, latest tag v0.93.0`.
- Five assets present (sizes/hashes in §1); manifests: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.93.0/` and `manifests/scoop/mempilot.json` updated; `check-winget-manifest.ps1 -Version v0.93.0` passes.
- Local install replaced with 0.93.0 (backup `MemPilot.exe.0.92.0.bak`, sha256 matches the release `eab2a74e…1f227a`, `FileVersion=0.93.0.0`, `ProductVersion=0.93.0+d9efabe…`, running `--minimized`, crash.log unchanged).
- Content: verification chain (`/api/plan` returns `planId`/`generatedUtc`/`budget`; `POST /api/lease` optional `planId` with `400 plan_not_found` / `400 plan_mismatch` releasing the idempotency key; matched leases/responses carry `plan`/`budget`/`restoreSummary`/`verdict` with precedence `failed > restore_incomplete > observed_only > shortfall > verified`; suspended restore `outcome` with exited neutral); structured relief and failure/rollback (`LeaseReliefResult` action/observeReason/error/rollback/trim bytes/suspend candidates+bytes; executor exceptions roll back suspended processes and return `500 relief_failed` + `leaseId` + `rolledBack`; reservation loss restores orphans and returns `reservation_lost`; `FinishLease` restores first, then refreshes the idempotency terminal snapshot, then writes the ledger, then fires the event; new decision codes `lease.failed` / `lease.restore_incomplete`); project/app budgets (`LeaseBudgetPolicy`: project rule > external manifest, app rule by requester image path/directory/name; atomic rejection in `TryReserve`/`TryEnqueue` with `409 lease_budget_exceeded`, per-scope committed/available/remaining, no slot/queue/key held); ledger and export (`lease-ledger.jsonl`, created on first terminal event, 1000 entries / 30 days, corrupt-line tolerant, fail-soft; `GET /api/leases/ledger?limit=N`, `GET /api/lease/{id}/evidence`; `mempilot lease export [--out] [--format json|csv] [--limit N]`; `/api/status` capabilities and ledger limits); CLI/MCP (`lease run` best-effort plan first + `planId`, result line adds `verdict`, exited neutral, budget conflict exits 4; MCP `mem_lease` forwards `planId`, handles budget errors without retry, release summary includes exited/verdict; `LeaseHttp.Explain` new errors); Leases page master-detail (active/queue/ledger tables with selection retention; right-hand five-stage evidence chain + suspended rows; export ledger button; still read-only — no release/renew/dispose buttons); tests/guards (new `LeaseEvidenceTests`, `LeaseLedgerTests`, `LeaseBudgetTests`, `LeaseApiEvidenceTests`, `LeaseManagerEvidenceTests`, `LeaseExportCommandTests`; extended `LeasesPageTests`, `UiStructureTests`, `McpServerTests`, `OpenSourceReadinessTests`; 10 new mutations all killed after fixing the ledger retention anchor and exact detail-binding assertions).
- Deviations/findings: the first ledger retention mutation hit a redundant Append early-return (TrimLocked still trimmed) and survived → re-anchored at the TrimLocked cutoff and re-verified killed; `UiStructureTests` used a prefix match `{Binding LeaseDetailRestoreText` that accepted `...TextX` → switched to exact closed binding assertions; the Leases page now keeps the same Id selected when an active lease moves to the ledger on refresh (fixed selection loss between mouse down/up); following the owner's 2026-12-25 request, all post-feedback local verification/screenshots use ObserveOnly (`requesterPid=999999`) and no real relief/suspend is triggered locally; full real L1/L2 simulation is deferred to the laptop (`jishi-laptop`).
- Temporary-data verification (`MEMPILOT_DATA_DIR`, real `%APPDATA%` untouched): observe-only evidence chain on a temporary lease API (planId → lease → release → ledger → evidence/ledger endpoints, budget 409, 32 concurrent observe-only requests forming 20+ queued entries); `mempilot lease export --format json/csv` exported the temporary ledger; zh/en Leases page tables + detail panel + export button captured without clipping; budget rejection, failed-relief rollback, suspended restore outcome and queue ledger entries are covered by the 2162 tests and `LeaseApiEvidenceTests`.
- Unverified / remaining: real L2 hard-lease suspend/restore was not executed on this machine (deferred to the laptop per the owner's request); real Linux/cgroup behaviour; compute-160 not updated; real external-user trial / winget PR / SignPath remain deferred; `lease run` end-to-end is covered by unit tests + mock/temporary paths only (no real soft relief triggered locally); no compatibility test against real third-party clients; ledger 30-day/1000-entry trimming is covered by unit tests only.

## 32. v0.94.0 release receipt (2026-12-26)

- Commits: `0e96fa8` (includes `25255e6` feat: Lease III — event stream / SSE / unified schema / CLI·MCP·Python SDK / event timeline; `0e96fa8` screenshots and implementation record); tag `v0.94.0` points at `0e96fa8`; receipt/manifest commit pushed to main afterwards.
- Evidence: `EV-20261226-001` (`wharf test memorytool`: default chain pass, 2210 tests, bound to `0e96fa8`, clean tree).
- Approval `AR-20261226-0001-2f31` (clicked by the owner in the dashboard) → job `J-20261226-000203-0188` **succeeded** (exit 0, ~281 s); CI `51804041391` success; release workflow `51877289694` success; winget workflow `51877662594` success (explicit dispatch; submission skipped without `WINGET_TOKEN`); `verify-release.ps1 -Version v0.94.0` → `RELEASE VERIFIED (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.94.0, latest tag v0.94.0`.
- Five assets present (sizes/hashes in §1); manifests: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.94.0/` and `manifests/scoop/mempilot.json` updated; `check-winget-manifest.ps1 -Version v0.94.0` passes.
- Local install replaced with 0.94.0 (backup `MemPilot.exe.0.93.0.bak`, sha256 matches the release `ffbdb7e3…e7a942`, `FileVersion=0.94.0.0`, `ProductVersion=0.94.0+0e96fa8…`, `--version` = `0.94.0`, running `--minimized`, crash.log unchanged).
- Content:
  - Event model/store: `LeaseEvents` (13 types: `lease.queued/promoted/started/renewed/released/expired/failed/restore_incomplete/guard_alert/queued_timeout/queued_cancelled/queued_failed/budget_rejected`; `LeaseEventEntry` schemaVersion 1, monotonic `seq` + cursor `evt-NNNNNNNNNNNN`, entity/taskId/leaseId/state/verdict/amounts/planId/restore/node); `LeaseEventStore` (`lease-events.jsonl`: read-only construction, created on first append, seq continues across restarts, 2000 entries / 7 days, corrupt-line tolerant, fail-soft); `LeaseManager` records transitions (queue enqueue/promote/timeout/cancel/fail, start, renew, release, expire, failure, restore incomplete, guard alert); API budget rejections emit `lease.budget_rejected` (task entity, no lease created).
  - Unified schema and taskId: `UnifiedSchema` (schemaVersion 1; `task`/`lease`/`resource` projections + `Describe`); optional `taskId` (trimmed, ≤64) flows from `/api/plan` and `/api/lease` through lease snapshots, events, evidence and ledger.
  - Events API and SSE: `GET /api/events?after=<cursor>&limit=&types=&waitSeconds=` (latest batch when `after` omitted; cursor long-poll up to 30 s; expired cursor 410 `cursor_expired`, invalid cursor 400 `bad_cursor`); `GET /api/events/stream` (SSE: `id`/`event`/`data`, 15 s heartbeat, `Last-Event-ID` overrides `after`, 10-minute max connection, 8 concurrent subscribers on independent slots → `503 sse_busy`); `GET /api/schema`; `/api/status` adds `schemaVersion`/`nodeId`/`eventsLatestCursor`/`sseConnections`, capabilities `lease.events/lease.sse/lease.schema/lease.task-schema`, and limits `eventsMaxEntries=2000/eventsRetentionDays=7/maxEventWaitSeconds=30/maxEventLimit=500/maxSseConnections=8/maxEventWaiters=16`.
  - CLI/MCP/SDK: new `mempilot lease <status|plan|acquire|renew|release|queue|cancel|events|evidence|ledger>` (`--json`, common `--port/--data-dir/--token`; `events --follow` long-polls, `--json-lines`), `lease run --task-id`; MCP adds `mem_events`/`mem_queue`/`mem_evidence` and forwards `taskId` from `mem_plan`/`mem_lease`; zero-dependency Python SDK `tools/mempilot_sdk.py` (`MempilotClient` + `with client.lease(...)` + `iter_events`/`iter_sse` + typed errors); `tools/lease-example.py` now uses the SDK; new `tools/lease-events-demo.py` and `tools/tests/test_mempilot_sdk.py`.
  - In-app event timeline and notifications: the Leases page adds a read-only "Event timeline" (latest 50 events, newest first, cursor summary, explicit empty state) and stage-6 events in the detail panel; lease failure and incomplete restore use a tray balloon (not the home banner), queue events stay decision-log/event-stream only; no new visible page (15 pages unchanged).
  - Docs/tests: new `docs/PLAN-v0.94.0.md`, `docs/EVENTS.md`, `docs/UNIFIED-SCHEMA.md`; updated `LEASE-API`, `ARCHITECTURE`, `DATA-DICTIONARY{,.en}`, `I18N` (en/zh 1506 keys; ja/ko/de/ru 44 keys / 2.9%), `ROADMAP{,.en}`, `CHANGELOG`, `README{,-zh}`, `RELEASE-READINESS{,.en}`, `skills/mempilot/SKILL.md`; 2210 tests green (new `LeaseEventStoreTests`, `LeaseSchemaTests`, `LeaseManagerEventsTests`, `LeaseApiEventsTests`, `LeaseClientCommandTests`, extended suites); 12 new mutations all killed; Python 38 tests (7 SDK).
- Deviations/findings: `LeaseEventStore.Load` `_needsRewrite` uses `nonEmpty != valid.Count || _entries.Count != before`; CLI/MCP `types` query value is encoded with `Uri.EscapeDataString` (`%2C`), asserted accordingly; SSE uses independent connection slots so long-lived streams never take the 64 regular slots; the live evidence field is `outcome` (`LeaseEvidenceEntry`).
- Temporary-data verification (`MEMPILOT_DATA_DIR`, real `%APPDATA%` untouched, ObserveOnly `requesterPid=999999` only): on the 0.94.0 Release build + temporary API (52720/52721), SDK `status/plan/lease/evidence/events/schema`, CLI `status/events/acquire/evidence/release/ledger`, and `curl -N /api/events/stream?after=...` replay all passed; zh/en Leases page timeline + detail stage 6 captured without clipping.
- Unverified / remaining: real L2 hard-lease suspend/restore was not executed on this machine (deferred to the laptop per the owner's request); real Linux/cgroup behaviour; compute-160 not updated; real external-user trial / winget PR / SignPath remain deferred; SSE browser/proxy compatibility is covered by raw-TCP tests only; event 2000-entry/7-day trimming is covered by unit tests only.

## 33. v0.95.0 release receipt (2026-12-26)

- Commits: `856d6ab` (feat: Linux I — node.json configuration, log/JSONL rotation, daemon heartbeat and self-recovery, health/doctor enhancements, install/upgrade/uninstall scripts, node page health card and web dashboard health; includes the Run.Text OneWay fix), `6cbf5d9` (docs/screenshots/implementation record), `a5e1082` (fix: prefer Git Bash under the release job's trimmed PATH), `23aa5f3` (fix: serialize NetworkHardeningTests); tag `v0.95.0` points at `23aa5f3`; receipt/manifest commit pushed to main afterwards.
- Evidence: `EV-20261226-004` (`wharf test memorytool`: default chain pass, 2260 tests, bound to `23aa5f3`, clean tree).
- Approval `AR-20261226-0004-8019` (clicked by the owner in the dashboard) → job `J-20261226-000206-3969` **succeeded** (exit 0, ~297 s); CI `51896744733` success; release workflow `51897273988` success; winget workflow `51897713774` success (explicit dispatch; submission skipped without `WINGET_TOKEN`); `verify-release.ps1 -Version v0.95.0` → `RELEASE VERIFIED (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.95.0, latest tag v0.95.0`.
- Two failed jobs and handling (both unrelated to product behaviour; abandoned and restarted per SOP): `J-20261226-000204-7195` failed because the release job's trimmed PATH selected `C:\Windows\System32\bash.exe` (WSL stub) so 9 `NodeInstallScriptTests` failed → `a5e1082` prefers Git install paths and skips WSL stubs; `J-20261226-000205-8299` failed because the pre-existing parallel race between `NetworkHardeningTests` and `MainViewModel` construction's `OnlineLookupService.LoadCache` static cache path → `23aa5f3` gives that test class its own `DisableParallelization` collection. Both failed lifecycles archived as `abandoned-0.95.0-*.json`.
- Five assets present (sizes/hashes in §1); manifests: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.95.0/` and `manifests/scoop/mempilot.json` updated; `check-winget-manifest.ps1 -Version v0.95.0` passes.
- Local install replaced with 0.95.0 (backup `MemPilot.exe.0.94.0.bak`, sha256 matches the release `179b0838…ef6e1`, `FileVersion=0.95.0.0`, `ProductVersion=0.95.0+23aa5f3…`, `--version` = `0.95.0`, running `--minimized` pid 22248, crash.log unchanged).
- Content:
  - Configuration: new `node.json` (schemaVersion 1: daemon.intervalSeconds, retention.sessionsDays/historyDays/maxJsonlBytes/maxJsonlFiles, logging.maxBytes/maxFiles, web.host/port/readOnly), bad files/missing fields fall back to defaults with clamping; `mempilot config [--json]` shows effective config and sources; CLI explicit flags > node.json > defaults; daemon watches `node.json`/`policy.json` per tick and hot-reloads, keeping the last valid config on invalid files with `configError`; `policy.json` remains the policy config.
  - Log rotation: new `logs/mempilotd.log` / `logs/web.log` (size rotation, default 1 MB × 3, 0600, fail-soft); daily JSONL (sessions/scopes/policy) gets a per-file size cap (default 16 MB × 3, `.1`..`.3`; reads merge rotated files and pruning covers them); `mempilot logs [--tail N] [--json]` tails runtime logs.
  - Heartbeat/self-recovery/health: daemon atomically writes `<data>/health.json` every tick (pid/version/startedUtc/lastTickUtc/running/ticks/intervalSeconds/lastTickDurationMs/consecutiveErrors/lastError/configError/managerCgroup/policyMode/uncleanRestarts), writes running=false on exit and counts unclean restarts on start; periodically re-resolves the systemd user manager cgroup and updates it when changed; tick/policy errors accumulate consecutive errors and reset on success, ≥3 marks degraded; new `mempilot health [--json]` (doctor critical + heartbeat freshness `max(3×interval,30s)` + PID liveness, status ok|degraded|down, exit 0 only when ok); doctor adds node-config, data-dir-writable, disk-space, daemon-heartbeat, systemd-units (unit files + systemctl is-active) and linger checks (skipped/non-critical off Linux).
  - Web health: `/api/node/health` adds `schemaVersion`/`nodeStatus` (ok|degraded|down)/`nowUtc`/`uptimeSeconds`/`daemon` summary while keeping ok/version/readOnly; the embedded dashboard adds a health pill and Daemon/last heartbeat/uptime/errors cards.
  - Install/upgrade/uninstall scripts: `tools/install-linux-node.sh` (copies binary + `mempilotd` link, writes `mempilotd.service`/`mempilot-web.service` with Restart=always/RestartSec=3/TimeoutStopSec=15 and optional `MEMPILOT_DATA_DIR`, enable/restart/is-active checks, `--dry-run`, idempotent), `tools/upgrade-linux-node.sh` (backup `mempilot.prev` → replace → restart → is-active, automatic rollback + restart on failure), `tools/uninstall-linux-node.sh` (disable/remove units and binary; keeps data by default, `--purge-data` removes it); no root required.
  - Node page visualization: Compute node page adds a "Node health" card (healthy/degraded/daemon down or stale/legacy unavailable + daemon PID/last heartbeat/uptime/interval/consecutive errors/unclean exits), compatible with older nodes missing fields; no new visible page (15 unchanged); fixed a latent XAML defect: six scope-row `<Run Text="{Binding ...}"/>` bindings of read-only properties (Run.Text defaults to TwoWay) now use `Mode=OneWay`.
  - Docs/tests: new `docs/PLAN-v0.95.0.md`; updated `LINUX-NODE{,.en}`, `ARCHITECTURE`, `DATA-DICTIONARY{,.en}`, `I18N` (en/zh 1515 keys; ja/ko/de/ru 44 keys / 2.9%), `ROADMAP{,.en}`, `CHANGELOG`, `README{,-zh}`, `RELEASE-READINESS{,.en}`, `skills/mempilot/SKILL.md`; 2260 tests green (new `NodeConfigTests`/`NodeLogRotationTests`/`NodeHealthTests`/`NodeInstallScriptTests` etc.); 13 new mutations all killed; Python 38 tests.
- Deviations/findings: the first `FileRotation.EnumerateWithRotations` used a Windows wildcard `name.*` that matched the base file, making the suffix slice out of range and the swallowed exception return an empty list (session reads broke) → enumerate the directory with an exact prefix check; screenshots exposed the node page Run.Text read-only TwoWay crash (previously no node-page screenshot/real run) → OneWay fix plus a closed-assertion guard in `UiStructureTests`; install-script tests picked the WSL `bash.exe` stub under the wharf release job's trimmed PATH → prefer Git install paths; the `NetworkHardeningTests` static-cache parallel race → dedicated serialized collection.
- Temporary-data verification (`MEMPILOT_DATA_DIR`, real `%APPDATA%` untouched): 0.95.0 Release build + local loopback fake node API (`127.0.0.1:52795`) captured zh/en node page health cards; script tests actually executed install/upgrade/uninstall and rollback in Git Bash with temporary HOME and a fake systemctl; reproduced and verified the 9 script tests pass under the release job's trimmed PATH.
- Unverified / remaining: real Linux host (compute-160 not updated, not connected) systemd/linger/cgroup install/upgrade/uninstall, heartbeat and doctor checks are unverified; real GPU/multi-node/task queue belong to v0.96+; remaining items match v0.94.0 (real L2 hard lease on the laptop, external trial/winget PR/SignPath deferred).

## 34. v0.96.0 release receipt (2026-12-26)

- Commits: `b118d58` (feat: Linux II — background jobs, limits, timeline and compute-node page job list), `b851892` (docs: implementation record and mutation results); tag `v0.96.0` points at `b851892`; receipt/manifest commit pushed to main afterwards.
- Verification evidence: `EV-20261226-005` (`wharf test memorytool`: default chain pass, 2300 tests, bound to `b851892`, clean worktree).
- Approval `AR-20261226-0005-c639` (clicked "approve and run" in the wharf dashboard by the owner) → job `J-20261226-000207-5ac5` **succeeded** (exit 0, ~498 s); CI `51933128551` success; release workflow `51933494717` success; winget workflow `51933899571` success (explicit dispatch; `WINGET_TOKEN` unset so submission skipped); `verify-release.ps1 -Version v0.96.0` → `RELEASE VERIFIED (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.96.0, latest tag v0.96.0`.
- Five assets present (sizes/hashes in §1); manifests: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.96.0/` and `manifests/scoop/mempilot.json` updated; `check-winget-manifest.ps1 -Version v0.96.0` passes.
- Local install replaced with 0.96.0 (backup `MemPilot.exe.0.95.0.bak`, sha256 matches the release `2fb4a2ff…d16a856`, `FileVersion=0.96.0.0`, `ProductVersion=0.96.0+b851892…`, `--version` = `0.96.0`, running `--minimized` pid 46988, crash.log unchanged).
- Content:
  - Background jobs: transient service (`systemd-run --user --quiet --collect --unit=... --slice=mempilot.slice`) + `mempilot jobs exec` worker; `mempilot jobs submit/list/show/logs/cancel/replay`; states `queued→running→succeeded|failed|canceled|timed_out|lost` appended to `<data>/jobs-yyyyMMdd.jsonl` (latest line per id wins, **terminal states immutable**); `--timeout-seconds` (kills the process tree → `timed_out`/124), cancel (`systemctl --user stop` → `canceled`/143); `logs/jobs/<id>.log` merges stdout/stderr with rotation per `node.json.jobs.logMaxBytes/logMaxFiles`; `timelines-yyyyMMdd.jsonl` records every sample, `jobs replay <id>` (also run session ids) replays it.
  - Limits and config: unit generalization `.scope|.service` (`CgroupV2.ListUnits`, unit-name validation/parse, MakeServiceUnitName); `run`/`jobs` accept `--cpu-percent` (`CPUQuota=<N>%`) and `--pids-max` (`TasksMax`); `policy.json` groups add defaults `cpuQuotaPercent` (1..100000) / `pidsMax` (1..4194304), CLI > group > default; `node.json` adds a `jobs` section (retentionDays/defaultTimeoutSeconds/maxTimeoutSeconds/sampleIntervalMs/logMaxBytes/logMaxFiles/reconcileGraceSeconds); shown by `config`.
  - Daemon: every tick marks non-terminal jobs past the grace period whose unit is gone from the slice as `lost` (warn log); startup/day rollover prunes jobs/timelines/job logs.
  - Visualization and API: read-only `GET /api/node/jobs` (days/limit/status validation, 400 on bad input); embedded web dashboard adds a jobs table; Windows Compute node page adds a background-jobs table (empty for old nodes without the API, cleared on failure/unconfigured); 3 new zh/en keys (1518 total, ja/ko/de/ru 44 / 2.9%).
  - Docs/tests: new `docs/PLAN-v0.96.0.md`; updated `LINUX-NODE{,.en}`, `ARCHITECTURE`, `DATA-DICTIONARY{,.en}`, `I18N`, `ROADMAP{,.en}`, `CHANGELOG`, `README{,-zh}`, `RELEASE-READINESS{,.en}`, `HANDOFF`; 2300 tests green (new `NodeJobsTests` etc.); 10 new mutations all killed; App/Node Release `-warnaserror` 0 warnings; Python tool tests OK.
- Temporary-data verification (`MEMPILOT_DATA_DIR`, real `%APPDATA%` untouched): 0.96.0 Release build + local loopback fake node API (`127.0.0.1:52796`) captured zh/en node page background-jobs tables; worker covered success/failure/launch-failure/timeout kill with real child processes (`cmd.exe`) on Windows; `jobs submit/cancel` covered args/state flow with injected runners; staging data dir verified real 0.96.0 CLI `jobs list/show/replay --json`, `config --json` jobs fields and `node.json` clamping.
- Unverified / remaining: real Linux host (compute-160 not updated, not connected) systemd transient service / `mempilot jobs exec` / `CPUQuota` / `TasksMax` / timeout process-tree kill / cancel (SIGTERM) / `--collect` unload behavior and real cgroup sampling timeline; real GPU/multi-node belong to v0.97/v0.98; remaining items match v0.95.0 (real L2 hard lease on the laptop, external trial/winget PR/SignPath deferred).

## 35. v0.97.0 release receipt (2026-12-27)

- Commits: `c657629` (feat: Linux III — multi-node dashboard, unified node API and security options), `4296d92` (feat: compact overview health labels + 11 registered mutations), `2966b39` (docs: plan/implementation record, version 0.97.0, multi-node screenshots and doc sync); tag `v0.97.0` points at `2966b39`; receipt/manifest commit pushed to main afterwards.
- Verification evidence: `EV-20261227-001` (`wharf test memorytool`: default chain pass, 2337 tests, bound to `2966b39`, clean worktree).
- Approval `AR-20261227-0001-808a` (clicked "approve and run" in the wharf dashboard by the owner) → job `J-20261227-000208-08db` **succeeded** (exit 0, ~505 s); CI `52099870846` success; release workflow `52100232524` success; winget workflow `52100704290` success (explicit dispatch; `WINGET_TOKEN` unset so submission skipped); `verify-release.ps1 -Version v0.97.0` → `RELEASE VERIFIED (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.97.0, latest tag v0.97.0`.
- Five assets present (sizes/hashes in §1); manifests: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.97.0/` and `manifests/scoop/mempilot.json` updated; `check-winget-manifest.ps1 -Version v0.97.0` passes.
- Local install replaced with 0.97.0 (backup `MemPilot.exe.0.96.0.bak`, sha256 matches the release `8e67779c…4dd879a5b`, `FileVersion=0.97.0.0`, `ProductVersion=0.97.0+2966b39…`, `--version` = `0.97.0`, running `--minimized` pid 40200, crash.log unchanged).
- Content:
  - Unified node API: `GET /api/node/meta` (protocolVersion 2: stable `nodeId`/`name`/`version`/`readOnly`/`capabilities[]`/`writeCapabilities[]`/`startedUtc`/`nowUtc`); `node-id.txt` (`n-` + 16 hex, 0600); `node.json.node.name` (fallback hostname → `"node"`); read-only `GET /api/node/jobs/logs?id=&tail=` (id whitelist, tail 1..2000, 400/404 semantics); opt-in `POST /api/node/jobs/cancel` (non-read-only + `web.allowRemoteCancel=true`; only `systemctl --user stop` on that job's recorded unit; 403 `read_only`/`remote_cancel_disabled`, 409 `already_terminal`/`cancel_failed`); `mempilot token [--rotate]` (reports only path/exists/length, never prints the token) and `config` output for the new fields.
  - Windows multi-node: `AppConfig.NodeApiNodes` (id/name/endpoint/token/enabled/allowWrites/expectedNodeId; per-node DPAPI tokens; legacy single-node idempotently migrated to a `default` node); per-node write switch; first refresh binds nodeId, mismatch blocks writes and warns, re-saving the node in Settings clears the binding; node overview table (name/state/version/host memory/slice/scopes/short health/writes/endpoint/view) + selected-node detail (health/summary/policy/scopes/trend/sessions/jobs/events); all enabled nodes refreshed in parallel (meta+status+health), one failing node marks only its row, selected-node failure clears detail with "data stale"; overview/scope/job rows merge in place by Id so buttons survive refreshes; job Cancel button (write switch + capability + non-terminal); Settings node list (add/update/edit/delete + write/enabled + nodeId re-trust); old nodes without meta degrade to old capabilities (freeze/unfreeze still readOnly-gated, no cancel buttons).
  - Docs/tests: new `docs/PLAN-v0.97.0.md`; updated `LINUX-NODE{,.en}`, `ARCHITECTURE`, `DATA-DICTIONARY{,.en}`, `I18N` (en/zh 1565 keys; ja/ko/de/ru 44 / 2.8%), `ROADMAP{,.en}`, `CHANGELOG`, `README{,-zh}`, `RELEASE-READINESS{,.en}`, `HANDOFF`; 2337 tests green (new `NodeMultiNodeTests` and 2 `UiStructureTests`); 11 new mutations all killed; App/Node Release `-warnaserror` 0 warnings; Python tool tests OK.
- Temporary-data verification (`MEMPILOT_DATA_DIR`, real `%APPDATA%` untouched): 0.97.0 Release build + dual loopback fake node APIs (`127.0.0.1:52796`/`52797`) captured zh/en multi-node dashboards; staging dir verified real 0.97.0 CLI `config` (node.name/allowRemoteCancel), `token --rotate` (64 hex, token not printed), `jobs list/logs --json`.
- Unverified / remaining: real Linux host (compute-160 not updated, not connected) `/api/node/meta`, `node-id.txt`, `token --rotate`, remote cancel (`systemctl --user stop`) / job logs, plus v0.96's transient service / `CPUQuota` / `TasksMax` / timeout / cancel / `--collect` behavior and real multi-node networking; real GPU belongs to v0.98; remaining items match v0.96.0 (real L2 hard lease on the laptop, external trial/winget PR/SignPath deferred).

## 36. v0.98.0 release receipt (2026-12-27)

- Commits: `f173a5d` (feat: Linux IV — GPU observation/admission, deep isolation and GPU card), `1fe8a2d` (feat: 13 registered mutations), `38dd09a` (docs: plan/implementation record, version 0.98.0, GPU screenshots and doc sync); tag `v0.98.0` points at `38dd09a`; receipt/manifest commit pushed to main afterwards.
- Verification evidence: `EV-20261227-002` (`wharf test memorytool`: default chain pass, 2366 tests, bound to `38dd09a`, clean worktree).
- Approval `AR-20261227-0002-14bf` (clicked "approve and run" in the wharf dashboard by the owner) → job `J-20261227-000209-b0f4` **succeeded** (exit 0, ~488 s); CI `52107249140` success; release workflow `52107621956` success; winget workflow `52108072373` success (explicit dispatch; `WINGET_TOKEN` unset so submission skipped); `verify-release.ps1 -Version v0.98.0` → `RELEASE VERIFIED (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.98.0, latest tag v0.98.0`.
- Five assets present (sizes/hashes in §1); manifests: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.98.0/` and `manifests/scoop/mempilot.json` updated; `check-winget-manifest.ps1 -Version v0.98.0` passes.
- Local install replaced with 0.98.0 (backup `MemPilot.exe.0.97.0.bak`, sha256 matches the release `0e8fdac1…d1a97d7c5`, `FileVersion=0.98.0.0`, `ProductVersion=0.98.0+38dd09a…`, `--version` = `0.98.0`, running `--minimized` pid 18724, crash.log unchanged).
- Content:
  - Node GPU observation/admission: `GpuProbe` (nvidia-smi CSV parsing, `[N/A]`→null, MiB→bytes, unit attribution via `cgroup.procs`, honest `available=false`+`error` when unavailable); `GET /api/node/gpu`, `mempilot gpu`, non-critical doctor `gpu`; `/api/node/meta` adds read capability `"gpu"` and `controllers[]` (protocolVersion stays 2); `--gpu-devices` (`CUDA_VISIBLE_DEVICES` soft isolation, also injected into the child env) and `--gpu-memory-mb` (submit-time admission: missing device / unknown free / insufficient VRAM / unavailable probe all fail-closed; `run` exits 1, `jobs submit` records no job and never calls systemd-run; no hard VRAM quota); `policy.json` group defaults `gpuDevices`/`gpuMemoryMb`.
  - Deep cgroup isolation/observation: `--cpus` (`AllowedCPUs`), `--memory-min-mb` (`MemoryMin`), `--io-weight` (`IOWeight`) + group defaults `cpus`/`memoryMinMb`/`ioWeight` (CLI > group > default); `ScopeStats` adds `memoryMinBytes`/`cpus`/`ioWeight`/`cpuThrottledUsec`/`cpuThrottledCount`/`memoryMaxEvents`; `SessionAggregator`/`SessionRecord`/`JobRecord` add `memoryMinBytes`/`cpus`/`ioWeight`/`gpuDevices`/`gpuMemoryMb`/`cpuThrottledUsec`/`oomKills`/`memoryMaxEvents`.
  - Windows node page: read-only GPU card (summary/device lines/process ownership/unavailable/request failure/legacy node/failure clearing; `/api/node/gpu` requested only when meta declares `gpu`); `NodeMetaResponse.Controllers`/`NodeGpuResponse` DTOs; 11 new zh/en keys (1576 total).
  - Docs/tests: new `docs/PLAN-v0.98.0.md`; updated `LINUX-NODE{,.en}`, `ARCHITECTURE`, `DATA-DICTIONARY{,.en}`, `I18N` (en/zh 1576 keys; ja/ko/de/ru 44 / 2.8%), `ROADMAP{,.en}`, `CHANGELOG`, `README{,-zh}`, `RELEASE-READINESS{,.en}`, `HANDOFF`; 2366 tests green (new `NodeGpuAndIsolationTests`, `NodeGpuPageTests`, `UiStructureTests.NodePage_HasGpuCardBindings`); 13 new mutations all killed; App/Node Release `-warnaserror` 0 warnings; Python tool tests OK.
- Temporary-data verification (`MEMPILOT_DATA_DIR`, real `%APPDATA%` untouched): 0.98.0 Release build + dual loopback fake node APIs (`127.0.0.1:52796`/`52797`, with `/api/node/gpu`) captured zh/en GPU cards; staging dir verified real 0.98.0 CLI `config` (group cpus/memoryMin/ioWeight/gpuDevices/gpuMemoryMb), `gpu --json` (real Windows nvidia-smi: available=true, 1 device), `run`/`jobs submit --help` new flags, and invalid flags exit 2.
- Unverified / remaining: real Linux + NVIDIA driver `nvidia-smi` probing/process attribution, `AllowedCPUs`/`MemoryMin`/`IOWeight` effect and cpuset/io delegation, GPU admission against real VRAM, plus v0.96/v0.97's transient service / `CPUQuota` / `TasksMax` / meta / cancel host behavior (compute-160 not connected; deferred to the real-Linux window); remaining items match v0.97.0 (real L2 hard lease on the laptop, external trial/winget PR/SignPath deferred).

## 37. v0.101.0 release receipt (2026-12-28)

- Commits: `7ab5862` (A: lease core reform), `31159c6` (A: docs backfill), `d9ee37e` (B: three-domain governance), `020c583` (C: Linux AMD GPU / compute-host co-management), `3a1305c` (D: exporter lease/self/extra), `46a0d18` (E: 20-project rollout and L2 docs), `ce5e465` (`lease run` redirected-output pass-through fix); tag `v0.101.0` points at `ce5e465`; receipt/manifest commit pushed to main afterwards. The wharf repo D commit is `c27b26b` (internal v0.154.0); the 19 project commits are recorded in `docs/PLAN-E-LEASE-ROLLOUT.md`. v0.99.0 / v0.100.0 were not released separately; their features are included in v0.101.0.
- Verification evidence: `EV-20261228-004` (`wharf test memorytool`: default chain pass, 2486 tests, bound to `ce5e465`, clean worktree; because the installed app was still 0.98.0, `WHARF_MEMPILOT_EXE` pointed at the 0.101 candidate build containing the output pass-through fix). After replacing the local install with 0.101.0, `wharf run memorytool --confirm --json -- node -e ...` confirmed default-lease output pass-through (`lease-pass-0101` appears in `keyLines`, `leaseRelease=ok/restore=ok`).
- Approval `AR-20261228-0002-43aa` (owner clicked "approve and run" in the wharf dashboard, `decidedBy=杜泽军`, `2026-12-28T13:41:45Z`) → the first attempt from the old `wharf-ui` shell (`dist/shell/wharf.exe` old validator) failed with `E_MANIFEST` before submitting a job (unknown `resources.lease.mode/priority/serviceAttach`) and did not consume the approval; resuming the same approval file through the current wharf core succeeded as job `J-20261228-000211-950c` **succeeded** (exit 0, ~519 s; `last-release` `ok=true`). CI `52307808585` success; release workflow `52308392995` success; winget workflow `52309053982` success (`WINGET_TOKEN` unset, submission skipped by design); `verify-release.ps1 -Version v0.101.0` → `RELEASE VERIFIED (version)`; `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.101.0, latest tag v0.101.0`.
- Five assets present (sizes/hashes in §1); manifests: `manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.101.0/` and `manifests/scoop/mempilot.json` updated; `check-winget-manifest.ps1 -Version v0.101.0` passes.
- Local install replaced with 0.101.0 (backup `MemPilot.exe.0.98.0.bak`, sha256 matches the release `93386d71…c86a50a`, `FileVersion=0.101.0.0`, `ProductVersion=0.101.0+ce5e465…`, `--version` = `0.101.0`, running `--minimized` pid 25216, lease API 127.0.0.1:52717 listening, crash.log unchanged).
- Content: A/B/C/E features all shipped in v0.101.0 (lease core, three-domain governance/precheck, Linux AMD GPU and node-local GPU leases, 20-project default lease rollout); see `docs/PLAN-v0.99.0.md`, `docs/PLAN-v0.100.0.md`, `docs/PLAN-v0.101.0.md`, `docs/PLAN-E-LEASE-ROLLOUT.md`; D landed in wharf `c27b26b` (default lease tri-state, onboarding automation, wharf self-management and doc fixes).
- Laptop Windows portable L2 verification (temporary data dir + dummy, no install/no service): 0.101 portable instance `/api/plan` selected only `mpdummy:1565MB`; after the hard lease suspended it the heartbeat was unchanged for 3 seconds (`hbAgeSec≈3.4`) while the process stayed alive; release reported `outcome=restored`, and the heartbeat resumed after 3+2 seconds; temp dir/processes cleaned up and real `%APPDATA%` presence was unchanged (untouched); see `docs/PLAN-E-LEASE-ROLLOUT.md` §6.
- Unverified / remaining: real Linux NVIDIA host (`nvidia-smi` path covered only by unit tests/fixtures); hard VRAM quotas out of scope; the running `wharf-ui` desktop shell still loads the old `dist/shell/wharf.exe` (v0.154.0 changes require rebuilding via `scripts/build-gui.ps1` + `scripts/build-sea.ps1` before dashboard approvals use the new validator; this release was resumed through the current wharf core); other hardware items keep their historical labels.
