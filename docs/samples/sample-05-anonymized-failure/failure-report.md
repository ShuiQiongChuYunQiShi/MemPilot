# Sample 5 — anonymized failure report (synthetic)

> This is a **synthetic** example. It contains no real machine data, process names, paths,
> usernames, command lines, or credentials. Use it as a template when reporting
> "memory looked fine but the job failed".

## Report

- MemPilot version: `0.106.0` (synthetic placeholder)
- Windows: Windows 11 x64 (synthetic placeholder; elevated: no)
- Action that failed: `preflight` reported conditions as met, then the workload exited
  with a non-zero code before allocating its model.
- Preflight summary (synthetic): RAM and commit headroom met the declared targets; target
  GPU free memory met the declared target; `assessment = meets_declared_requirements`.
- Observed at the failure: the workload's own log printed a plugin load error; memory
  counters did not show an OOM event for that cgroup. No process names, paths, or
  command lines are included here.
- Redacted report: generated locally with `MemPilot.exe report export --preview` and
  reviewed before attaching; the raw log files are not attached.

## What this sample demonstrates

- A failure report can explain "conditions met, job failed" without copying raw logs.
- Only synthetic labels and coarse numeric ranges are included; identities stay out.
- The matching preflight semantics are covered by `sample-03-meets-but-job-failed`:
  `meets_declared_requirements` never promises that a job will succeed.
