# Community tasks (re-checked 2026-12-22)

> 中文主版本：[COMMUNITY-TASKS.md](COMMUNITY-TASKS.md)
>
> Status: re-checked 2026-12-22; **tasks A/B/C completed 2026-12-30 (v0.106.0)** (sample-04/05 added,
> `PreflightSampleTests` registration + sensitive-marker scan, Task B docs guard test). Public replies and submissions require maintainer authorization;
> the table is a read-only snapshot and Issue/PR states may change again.

## Current Issue / PR review (read-only, 2026-12-22)

| Item | State | Finding |
|---|---|---|
| Issue #9 | Closed (after v0.83.0) | Localize engine log free text. v0.78 shipped the first audit i18n slice; v0.83.0 gave every production audit write site a `Code/Args` and added `#Key` inner templates (issue closes after release). **Remaining**: inner trigger/reason engine text in Args still needs structuring. |
| Issue #10 | Closed (2026-12-22) | Tests for `SelfCostRecorder` / `DailyJsonl`; closed after v0.78 added them. |
| Issue #11 | Closed (2026-12-22) | Fate of the three hidden pages; v0.78 kept the capability plus a "show advanced pages" setting and closed it. |
| PR #12 | Closed, not merged | Submitted 8 tests for #10 (471 passed at the time); the scenarios are now covered in-tree. |
| Dependabot PRs #1/#2/#3 | Merged | GitHub Actions bumps. |
| Dependabot PRs #7/#13/#14/#15/#16 | Closed | NuGet test stack / EventLog bumps, handled together in maintainer commit `86fe95a`. |

## Task A — add a dual-GPU / single-GPU boundary sample (completed v0.106.0: `sample-04` added and registered)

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

## Task B — fix one bilingual result misreading (completed v0.106.0: guard `PreflightTests.Docs_PreflightSemantics_UnknownIsNotZero_AndExitZeroIsNotSuccess`)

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

## Task C — add anonymized material for one failure (completed v0.106.0: `sample-05` added with scan guard)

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
