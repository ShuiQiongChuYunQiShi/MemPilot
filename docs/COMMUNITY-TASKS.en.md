# Community tasks (December 2026 draft)

> 中文主版本：[COMMUNITY-TASKS.md](COMMUNITY-TASKS.md)
>
> Status: **draft only — nothing has been posted to GitHub and no Issue/PR state was changed.**
> Public replies and submissions require maintainer authorization.

## Current Issue / PR review (read-only, 2026-12-15)

| Item | State | Finding |
|---|---|---|
| Issue #9 | Open, `good first issue` | Localize engine log free text. `DecisionEntry.Code/Args` + `DecisionText` and the decision-template guard already exist; **remaining**: `AuditEntry.Result` is still Chinese free text, some legacy decisions not migrated. |
| Issue #10 | Open, `good first issue` | Tests for `SelfCostRecorder` / `DailyJsonl`. `SelfCostRecorderTests` / `SelfCostTruthfulnessTests` now exist; **DailyJsonl still lacks dedicated tests** (PathFor naming, Prune retention, ReadRecent skipping bad lines). |
| Issue #11 | Open | Decide fate of three hidden pages (audit/feedback/mode). XAML still keeps the tabs and `UiStructureTests` pins the hidden state; a maintainer decision is needed first. |
| PR #12 | Closed, not merged | Submitted 8 tests for #10 (471 passed at the time). `SelfCostRecorder` scenarios are now covered in-tree; `DailyJsonl` remains uncovered. |
| Dependabot PRs #1/#2/#3/#7/#13/#14/#15/#16 | Open | Dependency bumps, for the maintainer to merge after CI — not newcomer tasks. |

## Task A — add a dual-GPU / single-GPU boundary sample

- **Beneficiary**: Windows local-AI users with two GPUs or unreadable VRAM usage counters.
- **Example**: `sample-02-device-unknown` covers "two adapters → single target unknown". Missing:
  single adapter with unreadable usage (`target_gpu_usage_unavailable`) and unreadable capacity.
- **Files**: new `docs/samples/sample-04-single-gpu-usage-unavailable/{input,expected}.json`,
  `[InlineData]` in `tests/MemPilot.Tests/PreflightSampleTests.cs`, both sample READMEs.
- **Run**:
  `dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release --filter "FullyQualifiedName~PreflightSampleTests"`
- **Expected failure**: new sample is not exercised until registered; once registered, a wrong or
  missing `expected.json` fails the dimension assertion with observed/required/shortfall/state diff.
- **Acceptance**: sample matches `Preflight.Evaluate`; sample README states input, reference answer,
  conclusions that cannot be drawn, and how to reproduce. **Review by**: 2026-12-29.

## Task B — fix one bilingual result misreading

- **Beneficiary**: first-time users reading only the Chinese/English docs.
- **Example**: sample 1's `assessment: insufficient` and `targetGpu: unknown` can be misread as
  "job will fail" / "no GPU". Both READMEs now state `unknown` is neither zero nor "no GPU" and
  exit 0 only means the check ran; add a failing-first guard so a future wording change cannot drop it.
- **Files**: `tests/MemPilot.Tests/PreflightTests.cs` (new guard), plus `README.md`,
  `docs/README-zh.md`, `docs/LEASE-API.md` if wording needs syncing.
- **Run**:
  `dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release --filter "FullyQualifiedName~PreflightTests|FullyQualifiedName~DocsGuardTests"`
- **Expected failure**: the new assertion fails until the wording is present in both languages;
  `FormatText` must say "no system change". **Acceptance**: guard exists, both languages agree,
  `DocsGuardTests` green, no hardcoded test counts. **Review by**: 2026-12-29.

## Task C — add anonymized material for one failure

- **Beneficiary**: users reporting "memory looks fine but the job failed", and maintainers.
- **Example**: `sample-03-meets-but-job-failed` is a synthetic "declared conditions met, plugin error".
  Add an anonymized failure-record sample showing the minimum useful fields with zero process names,
  paths, usernames, command lines, tokens, or customer material.
- **Files**: `docs/samples/sample-05-anonymized-failure/`, `.github/ISSUE_TEMPLATE/bug_report.yml`,
  and a scan guard asserting no `C:\Users\`, `token`, `Bearer `, `api_key` markers.
- **Run**:
  `dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release --filter "FullyQualifiedName~PreflightSampleTests|FullyQualifiedName~DocsGuardTests"`
- **Expected failure**: guard fails if a synthetic sensitive marker appears or the sample is unregistered.
- **Acceptance**: synthetic-only sample passes the scan; template says not to upload raw logs,
  customer material, or tokens; no judgement logic changed. **Review by**: 2026-12-29.
