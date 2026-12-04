# Benchmark: verify MemPilot's claims yourself

> Script: `tools/benchmark.ps1`　Output: `benchmarks/` (CSV, not committed)

## Why this exists

The memory-utility category is polluted by "RAM boosters": purge some cache, make a number
look better, claim a 50% speedup. If MemPilot's core claim is only a paragraph in a README,
a reader has no reason to believe it.

So this script is provided for **anyone** to run. It measures with **Windows' own counters**;
MemPilot is the subject under test and never the measuring instrument. **When the data does
not support a conclusion, the script says "inconclusive" instead of inventing a nice number.**

## The three claims under test

| # | Claim | How to see it |
|---|---|---|
| 1 | Cache purging (standby list / working set) raises **physical availability** only; **commit does not move** | `-Action trim`, compare the signs of the two columns |
| 2 | Only closing processes lowers commit | compare `-Action trim` against closing a large process by hand |
| 3 | Competing tools (memreduct / WinMemoryCleaner) also only achieve #1 | use their purge instead of `-Action`, keep everything else identical |

## Running it

```powershell
# 0) build first (the script prefers Release, falls back to Debug)
dotnet build src/MemPilot.App/MemPilot.App.csproj -c Release

# 1) baseline: sample only, take no action
pwsh tools/benchmark.ps1

# 2) purge low-priority standby (gentlest: no working-set trim, no soft-fault cost)
#    requires admin: purging needs SeProfileSingleProcessPrivilege
pwsh tools/benchmark.ps1 -Action trim -Repeat 3 -IntervalSec 10

# 3) full cache purge
pwsh tools/benchmark.ps1 -Action flush -Repeat 3

# 4) control group: another tool's purge instead of MemPilot, labelled separately
pwsh tools/benchmark.ps1 -Action none -Label "memreduct-after" -Repeat 3
```

Output goes to `benchmarks/bench-<timestamp>-<label>.csv`. Columns:

| Column | Meaning | Source |
|---|---|---|
| `AvailBeforeGb` / `AvailAfterGb` | physical available memory | `Win32_OperatingSystem.FreePhysicalMemory` |
| `CommitBeforeGb` / `CommitAfterGb` | **committed bytes** | `\Memory\Committed Bytes` counter |
| `CommitFreePct` | remaining commit headroom | derived from `\Memory\Commit Limit` |
| `StandbyBeforeGb` / `StandbyAfterGb` | reclaimable standby cache | `\Memory\Standby Cache Normal Priority Bytes` |

## A measurement trap that must be documented

**Do not derive commit from `Win32_OperatingSystem.FreeVirtualMemory`.**

An early version of this script did, and the result was: after a purge,
`available +0.70 GB` and `commit -0.76 GB` — nearly equal and opposite. It looked as if
purging cache had *lowered* commit. It was a **measurement artifact**:

- `FreeVirtualMemory` is **free virtual address space**, not commit headroom;
- freeing physical pages also frees virtual address space, so the two always move together;
- so `TotalVirtualMemorySize - FreeVirtualMemory` tracks physical availability, not commit.

`\Memory\Committed Bytes` is the authoritative counter (measured 29.14 GB here, matching Task
Manager). After correcting the measurement, the same operation went from `commit -0.76 GB` to
`+0.38 GB` — **the sign flipped**.

This is exactly why the script insists on reporting "inconclusive" when the data does not
support a conclusion: with a wrong measurement, a good-looking number is worse than no number.

## Judgement rules (deliberately conservative)

- **Noise floor 0.25 GB**: ±0.1 GB on a 32 GB box is jitter, not signal.
- **Only a commit decrease counts as "commit freed"**; a commit increase does not
  (background processes grow continuously).
- If none of the conditions hold, the script prints **Inconclusive** with likely causes
  (nothing purgeable / not running as admin).

## Known limitations (not hidden)

1. **Single machine, single point in time** — not a significance study. Small samples, so
   only directional conclusions.
2. **Cross-machine numbers are not comparable**: pressure depends on what else is running.
3. **Cannot prove "games feel smoother"**: only observable memory counters are measured;
   subjective smoothness is out of scope.
4. **Signal needs memory pressure**: an idle machine has nothing purgeable, and the script
   will honestly report Inconclusive. For convincing data, measure near OOM (e.g. while
   loading a large model).
5. **The commit counter is unavailable on a few systems**: that column is written as `null`,
   never `0`, and the average shows `n/a`.

## Making the result convincing

1. Compare on the same machine under similar load; never across machines.
2. Take at least 3 samples per group (`-Repeat 3`) and compare averages, not single runs.
3. **Create pressure first**: the difference between purging cache and closing processes only
   becomes obvious when commit is near its limit.
4. Publish the CSV alongside the conclusion — raw data that can be refuted is the evidence.
