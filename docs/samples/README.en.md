# Public reproducible samples (synthetic data)

> 中文主版本：[README.md](README.md)

All samples here are **synthetic** — no real machine, customer, or user logs. They let a
stranger verify the `MemPilot.exe preflight` judgement using only this page and repository
docs, without depending on the author's machine.

Each sample directory contains:

- `input.json` — synthetic machine snapshot (observed values) + declared requirements
- `expected.json` — reference answer (`assessment` / `reasons` / per-dimension state and shortfall)

**Automated check** (requires .NET 10 SDK):

```powershell
dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release --filter "FullyQualifiedName~PreflightSampleTests"
```

The test feeds each `input.json` into the pure `Preflight.Evaluate` function and compares the
result against `expected.json` (four samples: sample-01 .. sample-04); sample-05 is an anonymized
failure sample checked for existence and sensitive-marker absence only. You can also verify by hand:
every dimension gives an explicit number or `null`, and `shortfall = max(0, required - observed)`
(when observed is `null`, shortfall is `null` and the state is `unknown`).

---

## Sample 1 — insufficient resources + unknown GPU (`sample-01-insufficient`)

**Input**: available RAM 2 GiB, commit headroom 10 GiB, target GPU unknown
(`target_gpu_unavailable`); declared: RAM 16 GiB, extra commit 6 GiB, target VRAM 8 GiB.

**Reference answer**: `assessment = insufficient`; `ram` = observed 2 / required 16 / shortfall 14;
`commitHeadroom` meets (10 ≥ 6); `targetGpu` is `unknown` (`observed: null`, `shortfall: null`);
`reasons = [ram_below_target, target_gpu_unavailable]`; `actionsTaken = []`.

**Cannot conclude**:

- That the task will definitely fail or OOM (this only says declared conditions are not met now).
- That there is no GPU, or that missing VRAM is 0 GiB.
- That the hard-lease upper bound (current + private commit of processes that *would* be
  suspended) is actually released memory.
- Any process names or user job contents.

**How to reproduce**: read `input.json`, apply the formula, compare with `expected.json`;
or run the test above.

---

## Sample 2 — device unknown (two GPUs, cannot pick a single target) (`sample-02-device-unknown`)

**Input**: RAM 24 GiB and commit 20 GiB both meet; two GPUs exist so the single target device
cannot be identified (`target_gpu_unidentified`); declared: 12 / 4 / 10 GiB.

**Reference answer**: `assessment = unknown`; RAM and commit are `meets`; `targetGpu` is
`unknown` (`observed: null`, `source: multi-device`); `reasons = [target_gpu_unidentified]`.

**Cannot conclude**:

- That summed VRAM across GPUs (e.g. 2×12 GiB) equals target-device availability or passes.
- That unknown means meets or insufficient.
- That "meets" guarantees exclusive capacity for multiple tasks.

**How to reproduce**: same as sample 1.

---

## Sample 3 — memory conditions meet, job fails for a non-memory reason (`sample-03-meets-but-job-failed`)

**Input**: RAM 24 GiB, commit 20 GiB, single-GPU free VRAM 12 GiB; declared 16 / 6 / 8 GiB all
met; the job then fails with an application plugin error (not memory related).

**Reference answer**: `assessment = meets_declared_requirements`; all three dimensions `meets`;
`reasons = []`.

**Cannot conclude**:

- That the job will succeed: `meets_declared_requirements` only reflects declared conditions at
  sampling time.
- That a subsequent failure was caused by memory. Plugin/driver/user-cancel/input errors must be
  listed separately.
- Anything about other times or other jobs' resource needs.

**How to reproduce**: same as sample 1. `taskOutcome` in `input.json` is explanatory only —
`preflight` never reads job contents or starts tasks, and never claims a job will succeed.

---

## Sample 4 — single GPU with unreadable usage counter (`sample-04-single-gpu-usage-unavailable`)

**Input**: RAM 24 GiB and commit 20 GiB both meet; one GPU exists but its memory-usage counter is
unreadable (`target_gpu_usage_unavailable`, `source: single-gpu-adapter`); declared: 12 / 4 / 10 GiB.

**Reference answer**: `assessment = unknown`; RAM and commit are `meets`; `targetGpu` is `unknown`
(`observed: null`, `shortfall: null`, `source: single-gpu-adapter`);
`reasons = [target_gpu_usage_unavailable]`.

**Cannot conclude**:

- That unreadable usage means 0 GiB free or a fully idle GPU (v0.106.0 sample).
- That meeting RAM/commit alone yields `meets_declared_requirements` while target VRAM is unknown.

**How to reproduce**: same as sample 1.

---

## Sample 5 — anonymized failure report (`sample-05-anonymized-failure`)

**Input**: `failure-report.md` is a synthetic anonymized failure record — declared conditions were
met but the job failed with a plugin error; only synthetic labels and coarse ranges are included,
no process names, paths, usernames, command lines, or credentials.

**Use**: shows how to report "memory looked fine but the job failed" without leaking identity or
credentials; the verdict semantics are sample 3 (`meets_declared_requirements` never promises
success).

**Cannot conclude**: that memory shortage caused the failure; nothing about the real process or
machine identity.

**How to reproduce**: `PreflightSampleTests.Sample05_AnonymizedFailure_Exists_AndSamplesHaveNoSensitiveMarkers`
scans the sample directories for existence, synthetic/anonymized wording, and absence of sensitive markers.
