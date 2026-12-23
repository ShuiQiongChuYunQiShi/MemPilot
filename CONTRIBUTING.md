# Contributing to MemPilot

Thanks for looking. This is a focused single-maintainer project — the fastest way
to get a change merged is to keep it small and explain the evidence behind it.

## Before you write code

**Read the safety model first** (`SECURITY.md` opens with it). MemPilot disposes of
real processes on a real machine. A change that weakens any invariant listed there
will not be merged regardless of how useful the feature is.

The invariants, in one line each:

- `Unknown` category is never actioned automatically
- System-critical / security / anti-cheat / driver / Windows-service processes are never candidates
- Foreground, fullscreen, audio-playing, and younger-than-min-age processes are never touched
- Automatic paths reach L4 (force kill) only in the startup-cleanup policy (off by default, shadow first, still gated)
- Every state-changing action re-checks `(pid, startTime)` first

## How decisions get made here

This project has an unusual convention: **a change should cite data**. Most fixes
in the history came from something the tool itself recorded:

```
2026-11-04 fix: v0.9.0 — 三轮复盘整改：修 8 个真 bug + 降噪 + 租约真实验证
```

If you propose "trim working sets more aggressively", include the before/after
available-memory numbers from `%APPDATA%\MemPilot\audit.json`. If you propose a new
heuristic, include the sample count and the miss rate. Guesses that cannot be
measured are usually rejected — and a good measurement that proves a feature *does
not* work is valuable, so it gets committed as a decision note.

**Evidence-first (v0.72.0).** For a medium/large change, do a read-only probe first
(real data where possible — e.g. the v0.71.0 project-attribution probe measured that
path-only matching finds 6/17 wharf projects before any code was written) and record
the measured baseline in a `docs/PLAN-*.md`. A PLAN starts with a status line
(`> 状态：…`) and is updated when the version ships. New GUI pages must be checked
visually on a real window (screenshot/eyeball) before the release is called done —
compiled XAML + resource-key guards are not a visual check.

## Build and test

```bash
dotnet build src/MemPilot.App/MemPilot.App.csproj -c Debug
dotnet test  tests/MemPilot.Tests/MemPilot.Tests.csproj
```

There is **no `.sln`** on purpose; always pass the explicit `.csproj` path.
The test project also runs real system-enumeration integration tests — they skip
themselves in restricted contexts (CI sandbox) rather than failing.

Linux compute node is a separate `net10.0` console project; it builds on Windows too and
its cgroup parser / session store / CLI tests run inside the normal test project:

```bash
dotnet build src/MemPilot.Node/MemPilot.Node.csproj -c Release -warnaserror
# cross-publish the self-contained linux-x64 single file locally:
powershell -NoProfile -ExecutionPolicy Bypass -File tools/publish-linux-node.ps1 -Action publish
```

Real cgroup v2/systemd behavior is verified on `compute-160`; see `docs/LINUX-NODE.md`.

If your machine's security software locks `%TEMP%` on first write, point the test
data directory somewhere else:

```bash
MT_TEST_TMP=D:/tmp/mt-tests dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj
```

## Adding a guard test

Every bug fix needs a test that fails before the fix and passes after. For bugs in
*behaviour that is hard to trigger* (elevation, port conflicts, PID reuse), this
project uses **source-level assertions** — see
`tests/MemPilot.Tests/RegressionGuardTests.cs`:

```csharp
[Fact]
public void LeaseApi_ReservesBeforeRelief_ToAvoidOrphanedSuspends()
{
    var api = Read("MemPilot.Core", "Services", "LeaseApiService.cs");
    Assert.Contains("TryReserve", api);
}
```

This is not elegant, but it catches the exact regression that shipped once:
the code compiled, the unit tests were green, and the feature was broken.

Since v0.64.0 the project also treats a guard as unproven until it has been seen
red. Read `docs/GUARD-GUIDE.md` first: file-level `Assert.Contains` on a file with
several call sites, N-character windows, and tests that call an internal function
instead of the real path are known false-green patterns. Register the scenario in
`tools/mutation-registry.json` and run
`pwsh tools/mutation-check.ps1 -Name <name>` (it must print `killed`).

Every new read-only CLI entry must add a case to `CliZeroSideEffectTests`
(`projects --json --sample-ms 0` was added with the v0.71.0 entry): "read-only"
means no data-directory creation, no writes, and it must run before the
single-instance lock.

## Pushes, CI and releases

- **One commit per push.** CI runs once per pushed ref head; commits pushed together
  never get a run of their own (`07446df` and `15598df` in the 2026-12-11 retro had no
  CI at all). `.github/workflows/ci.yml` also skips docs/manifest-only pushes.
- **Never release while main CI is red.** `tools/check-ci-status.ps1 -Commit HEAD`
  must exit 0; `release.yml` and `publish-release.ps1` enforce this since v0.63.0.
- After a release, run `powershell tools/check-version-identity.ps1 -RequireRelease`
  and `powershell tools/check-winget-manifest.ps1 -Version vX.Y.Z`
  (see `docs/VERSIONING.md`).

Release checklist (v0.72.0, after three failures in six jobs in the v0.68–v0.71 window):

1. **Before clicking anything**
   - `wharf version start memorytool --version vX.Y.Z`
   - `wharf test memorytool` — the evidence must be bound to the HEAD being released.
   - `wharf release memorytool --version vX.Y.Z` (the `v` prefix is the convention;
     `publish-release.ps1` now also accepts `X.Y.Z` and normalises it).
   - A human clicks **approve and run** in the wharf dashboard (AI never clicks).
2. **If the job fails**
   - A failed job **consumes the approval** — re-run `wharf release` to create a new
     approval and have a human click again.
   - Check the state before retrying: `git tag -l vX.Y.Z`, `git push --dry-run origin main`,
     `git ls-remote --tags origin vX.Y.Z`. Failures before tagging leave no side effects
     (v0.71.0: `v` prefix at 0.86 s; transient proxy TLS EOF on `git push main` at 85.8 s).
   - Record every failed attempt in `docs/RELEASE-READINESS{,.en}.md` — success-only
     receipts hide the real cost.
   - `git push` retries up to 3 times (5 s / 15 s backoff) inside the script; anything
     still failing is a real failure.
   - **If the lifecycle is left `failed`** (typical when CI is red after the approval was
     consumed): `wharf version status memorytool` to confirm, then
     `wharf version abandon memorytool --reason "..."`. Only then
     `wharf version start memorytool --version vX.Y.Z` again on a green commit
     (`wharf test` must produce new evidence bound to the new HEAD).
   - **If the CI run for HEAD is `cancelled`** (concurrency: a newer push cancels the older
     run), it is not green: `gh run rerun <id>` or push a new commit before releasing.
   - **If a test is flaky**, fix the test in a new commit (wait on an event/signal, not on
     a sleep); re-running the same red job hides the cause and burns approvals.
   - **Release test duplication is intentional**: `publish-release.ps1` (Release), `ci.yml`
     (Debug + coverage) and `release.yml` (Debug) each run the suite. It costs ~90 s twice
     but keeps the release workflow safe even when dispatched directly. Do not remove the
     `CI gate` in `release.yml`; if removing a duplicate test run, keep the gate.
3. **After success**
   - `wharf version complete memorytool` (archive the lifecycle; 0.68/0.70 were left
     `abandoned` because this step was forgotten).
   - Run `verify-release.ps1 -Version vX.Y.Z`, `check-version-identity.ps1 -RequireRelease`,
     `check-winget-manifest.ps1 -Version vX.Y.Z`.
   - Update `docs/RELEASE-READINESS{,.en}.md` (artifacts + receipts + local install),
     `manifests/s/.../vX.Y.Z/`, `manifests/scoop/mempilot.json`, ROADMAP fact baseline.
   - CHANGELOG must have no `## [Unreleased]` left after the version is tagged
     (`check-version-identity.ps1` now enforces this post-release), and no stale
     test count.
   - Replace the local install (backup old exe → copy new asset → `--version` check →
     `--minimized` restart).
   - Smoke the **installed** exe with `MEMPILOT_DATA_DIR=<temp dir>` and a dummy project:
     complete the double-confirmed L4 force-kill once (dummy process exits, Guard-skipped
     process remains, `OccupancyKill`/`ProjectKill` decision log and `killed.json`/`audit.json`
     written). Never point this smoke at real project processes.
   - Refresh `external-projects.json` manually with `python tools/wharf-projects-export.py`, or
     register the per-user scheduled task once (every 4 hours by default, no admin):
     `powershell -ExecutionPolicy Bypass -File tools/wharf-projects-export-task.ps1 -Action install`
     (`-Action status` / `-Action uninstall` to inspect or remove).

## Generating identity data

`src/MemPilot.Core/Services/AppIdentityCatalog.Generated.cs` is a read-only copy of
download-guard's `VerifiedWhitelist` (Id / Names / Signers / VerifiedOn / ReviewDue only).
When that whitelist changes:

1. Run `python tools/sync-dg-whitelist.py` (default source `D:\work\download-guard`, override
   with `--dg-root` or `DOWNLOAD_GUARD_ROOT`).
2. Verify no drift with `python tools/sync-dg-whitelist.py --check`.
3. Run `python -m unittest discover -s tools/tests -p "test_*.py"` (covers the generator).

Never hand-edit the generated file.

## Translating

The UI ships 6 languages (en/zh full; ja/ko/de/ru cover navigation and main
buttons) through a `ResourceDictionary`-based string layer (runtime language
switch, no `.resx` build step). See `docs/I18N.md` for current coverage.

- Strings live in `src/MemPilot.App/Resources/Strings.<culture>.xaml`
- The lookup + fallback service is `src/MemPilot.Core/Localization/UiStrings.cs`
- Engine log text (`decisions.json` / `audit.json`) is generated in Chinese and
  is **not** localized yet — translating it requires turning free-form reasons
  into templates, which is a separate refactor.
- To propose a language, open a **Translation request** issue; do not open a PR
  with 900 hand-translated strings as a first contribution.

Persisted settings use **stable ids** (`memory_growth`, `work`) rather than
display text precisely so that adding a language does not reset user settings.
Please keep it that way — never use a translated string as a key.

## What is most welcome

1. **Bug reports with data attached** — a `decisions.json` fragment beats a
   paragraph of description.
2. **Fixing wrong numbers.** If the UI shows something that contradicts itself or
   contradicts Task Manager / Resource Monitor, that is a P0.
3. **Translations** (after string extraction lands).
4. **Safety review.** Pointing out a path by which a protected process could
   become a candidate is the single most valuable contribution.

## What is explicitly out of scope

- Kernel driver / ring-0 component
- Aggressive "RAM booster" behaviour (purging standby lists by default, killing
  processes to make numbers look better)
- Any feature whose only selling point is a bigger "freed memory" counter

## Code style

Match the surrounding file. The codebase is bilingual by accident: **code comments
and UI strings are Chinese, identifiers and public API are English**. Do not
"translate" existing comments in unrelated PRs — it makes review impossible.

Commits: `type: summary` in English or Chinese, details in the body.
