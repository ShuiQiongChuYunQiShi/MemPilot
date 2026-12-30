# MemPilot

<p align="center">
  <a href="docs/README-zh.md">中文</a> ｜ <b>English</b>
</p>

<p align="center">
  <a href="#download"><img src="https://img.shields.io/github/v/release/ShuiQiongChuYunQiShi/MemPilot?style=flat-square&label=release" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache--2.0-blue?style=flat-square" /></a>
  <a href="https://github.com/ShuiQiongChuYunQiShi/MemPilot/actions/workflows/ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/ShuiQiongChuYunQiShi/MemPilot/ci.yml?branch=main&style=flat-square&label=ci" /></a>
</p>

**Process-level memory scheduling for Windows 10/11 (x64) — built for machines that run
AI image/video generation, games, and development at the same time.**

MemPilot does not "clean your RAM". It identifies what each process actually
is, decides what is genuinely unused, and moves or releases memory **per
process** — so your ComfyUI job gets the memory it needs without your
browser tabs, IDE, or game becoming collateral damage.

<p align="center">
  <img src="docs/screenshots/en/home.png" width="760" alt="MemPilot main window" />
</p>

> 🇨🇳 中文说明：见 [docs/README-zh.md](docs/README-zh.md)。

> **Current release v0.106.0** (working candidate — shared Contracts + cross-machine self-use hardening):
> new `MemPilot.Contracts` shared library (GPU DTOs/admission, Bearer auth, rotation primitives) used by
> Core and Node; D28–D36 fixes: IPv6 listener attribution with fail-closed unit identity, AutoOptimize
> fullscreen/game/AI guard, corrupt `policies.json` backup/degrade with auto-disposal pause, own-project
> planner exclusion, Node single-group `autoFreeze` warning, rocm-smi parse hardening, service-lease
> fail-closed identity, LeaseRun Ctrl+C unsubscribe, public samples 4/5. Self-use dogfooding on 20 wharf
> projects and compute-160 is in progress per `docs/ROADMAP-v0.102-plus.md`; v0.101.0 remains the last
> published release (Linux compute node: AMD GPU + GPU leases). Details: [CHANGELOG.md](CHANGELOG.md).

## Download

| Channel | File | Size | Needs |
|---|---|---|---|
| **Installer (recommended)** | `MemPilot-<ver>-setup.exe` | ~60 MB | nothing — runtime is bundled |
| Portable | `MemPilot-<ver>-portable.zip` | **~1 MB zip** | [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) |
| Self-contained | `MemPilot-<ver>-win-x64.exe` | ~65 MB | nothing — runtime is bundled |
| Linux compute node | `MemPilot-<ver>-linux-x64` | ~39 MB | nothing — self-contained ELF; CLI/JSON + `mempilot web` dashboard ([docs/LINUX-NODE.en.md](docs/LINUX-NODE.en.md)) |

All are on the [Releases page](https://github.com/ShuiQiongChuYunQiShi/MemPilot/releases/latest).
Every release ships a `SHA256SUMS.txt`; verify before running:

```powershell
(Get-FileHash .\MemPilot-<ver>-win-x64.exe -Algorithm SHA256).Hash.ToLower()
Get-Content .\SHA256SUMS.txt
# the two values must match
```

Installing and updating:

- The installer is **per-user** (no UAC) and installs to `%LOCALAPPDATA%\Programs\MemPilot`.
  Run-at-startup and a desktop icon are optional checkboxes.
- If the .NET 10 Desktop Runtime is missing, use `tools/check-runtime.ps1` — it detects it and
  prints two concrete options rather than letting apphost show a native error box.
- **Auto-update checks are on by default** (Settings → 自动更新检查; you can turn them off).
  It makes one `GET` to `releases/latest` every 24 h, sends no machine information, verifies
  the download against `SHA256SUMS.txt`, and installs only after you confirm. Turning it off
  takes effect immediately — including during the 8 s startup delay. Details, including the
  six failure modes: [docs/UPDATE.en.md](docs/UPDATE.en.md).

Releases are **unsigned** — SmartScreen or your antivirus may warn on first run.
That is expected for a new project, not a sign the file is broken. See
[SECURITY.md](SECURITY.md) for the trust model and [docs/PRIVACY.md](docs/PRIVACY.md)
for what data is stored (and what never leaves your machine).

**Release approval and integrity**: releases are issued through the maintainer's local wharf
approval chain (`tools/publish-release.ps1 -ApprovalFile`), which requires a dashboard-approved
JSON bound to the exact commit and service within a 30-minute window, plus CI-green,
release-consistency, release-rhythm, full-test and full-mutation gates before tagging.
The GitHub `release.yml` workflow only re-checks CI and embedded versions — a direct
`gh workflow run release.yml` is **not** the approval path and cannot read the local approval
file. This is a workflow gate against mistakes, not an adversarial defense against a maintainer
with write access; the approval file is plain JSON on the same machine.

## Try it in 60 seconds (read-only)

One command, no Python, no source checkout, no token, no admin, no process touched.
Download the self-contained `MemPilot-<ver>-win-x64.exe` (or the portable zip) from
[Releases](https://github.com/ShuiQiongChuYunQiShi/MemPilot/releases/latest) first.

Desensitized sample output (synthetic values — your machine will differ):

```json
{
  "schemaVersion": 1,
  "assessment": "insufficient",
  "unit": "GiB",
  "ram": { "observed": 2, "required": 16, "shortfall": 14, "state": "insufficient", "source": "system-memory" },
  "commitHeadroom": { "observed": 10, "required": 6, "shortfall": 0, "state": "meets", "source": "commit-limit-minus-committed" },
  "targetGpu": { "observed": null, "required": 8, "shortfall": null, "state": "unknown", "source": "single-gpu-adapter" },
  "reasons": ["ram_below_target", "target_gpu_unavailable"],
  "actionsTaken": []
}
```

Reproduce with one copyable command (same declared inputs as the sample):

```powershell
.\MemPilot.exe preflight --ram-gib 16 --commit-gib 6 --vram-gib 8 --json
```

How to read it: available physical memory is 2 GiB, **14 GiB short** of the declared 16 GiB
target; commit headroom meets the declared 6 GiB need; target VRAM is **unknown** — that is
neither zero nor "no GPU". Exit code `0` means the check **ran**, not that your job will
succeed: read `assessment` (`insufficient` / `unknown` / `meets_declared_requirements`).
Unknown values are kept as `null` and never treated as safe. The command does not trim,
suspend, lease, write files, or call the network. Drop `--json` for a plain-language summary;
with no requirement flags it only reports current state (`assessment: "unknown"`).

Signing status: release binaries are currently **unsigned**, so SmartScreen or your antivirus
may warn on first run. `SHA256SUMS.txt` verifies the download, **not** the publisher — see
[SECURITY.md](SECURITY.md), [docs/SIGNING.md](docs/SIGNING.md) and
[docs/README-zh.md](docs/README-zh.md) for details.

## Advanced: lease API self-check (optional; performs relief)

The lease API is the part no other memory tool has: a task asks for memory before
loading a model, gets **the amount actually freed** back, and returns it afterwards.
It is **off by default** (Settings → 租约 API; enabling it writes a local token).

This self-check needs Python 3 (standard library only) and performs real relief:

```powershell
python tools/lease-demo.py --gb 4
```

Expected shape (values are synthetic):

```
租约 c31c54f71963（soft）· 实测 3.91 GB / 目标 4.0 GB · 缺口 0.09 GB
  ✓ 调用方自身（pid=34152）不在处置范围 · 挂起 0 个
  ✓ 归还状态 released · 恢复 0/0 个挂起进程
```

- `实测 … 缺口 …` — it reports what it actually freed, not what you asked for.
- `调用方自身…不在处置范围` — the caller and its process tree are never suspended
  (`requesterPid`), so an agent cannot freeze its own worker.
- `恢复 3/3` — every suspended process came back, and the count comes from the
  response, not from a log you have to trust.

> **Advanced flags:** `--policy hard` may **suspend** idle background processes (restored on
> release), and `--stress` really allocates memory (up to 2 GB; it can fail with `MemoryError`
> on a tight machine). Use them only when you accept those effects. The demo exits non-zero
> when allocation, release, or restore is incomplete.

## Read machine state from another program (`--metrics --json`)

Other tools — a dashboard, a scheduler, an agent's host process — need a **standard, read-only**
snapshot. One command produces it:

```
MemPilot.exe --metrics --json [--pretty] [--top N]
```

- Prints once and exits. **No GUI, no admin, and it runs concurrently with the GUI** (it
  branches before the single-instance mutex, same as `--mcp` and `lease run`).
- stdout carries **only JSON** — no banners, no logs. Errors go to stderr.
- Exit codes: `0` ok, `1` collection failed, `2` bad arguments.
- `--top N`: process count, default 20, `0` = all, capped at 500.

```json
{
  "schemaVersion": 1,
  "ts": "2026-12-03T04:50:29.4958886Z",
  "version": "<current>",
  "memory": {
    "totalBytes": 34028793856, "availableBytes": 5253791744,
    "commitBytes": 38017716224, "commitLimitBytes": 67314790400,
    "availableGb": 4.89, "commitFreePct": 43.5
  },
  "gpu": {
    "available": true, "usedBytes": 2250489856,
    "totalBytes": 17103323136, "freeBytes": 14852833280,
    "source": "pdh-adapter",
    "processes": [{ "pid": 2160, "name": "dwm", "dedicatedBytes": 454406144,
                    "sharedBytes": 16187392, "percent": 2.7 }]
  },
  "processes": [{
    "pid": 9836, "name": "ZCode", "path": "C:\\Program Files\\ZCode\\ZCode.exe",
    "rssMb": 928.9, "privateRssMb": 823.0,
    "category": "ThirdPartyApp", "workload": "Unknown",
    "isProtected": false, "accessDenied": false
  }],
  "truncated": { "processes": true, "gpuProcesses": true }
}
```

Contract notes:

- **Unavailable is always `null`, never `0`.** Writing `0` makes a downstream consumer read
  "can't measure VRAM" as "VRAM is empty".
- `category` is the **enum name string** of `ProcessCategory`, not a number.
- `schemaVersion` is its own constant (currently `1`); it does not track the app version.
- Read-only by construction: it does **not** construct `UsageRecorder` / `GpuRecorder` /
  `GpuMonitor` (their constructors prune, their writes append JSONL), loads the program
  catalog read-only, and writes no files.

## Use it from an agent (MCP)

MemPilot ships a minimal MCP server over stdio, so an agent can check and reserve memory
without anyone writing HTTP by hand. Add it to your MCP client:

```json
{
  "mcpServers": {
    "mempilot": {
      "command": "C:\\Program Files\\MemPilot\\MemPilot.exe",
      "args": ["--mcp"]
    }
  }
}
```

Replace the path with wherever `MemPilot.exe` lives. Once the package is in winget (not yet —
see the install section), a portable install will also put `mempilot` on PATH.

Three tools, deliberately — every extra tool is another way for a model to pick wrong:

| Tool | What it does |
|---|---|
| `mem_status` | memory state, `capabilities` (`lease`, `lease.plan`), and `limits` |
| `mem_plan` | zero-action preview: measured current memory, an upper-bound projection, which processes *would* be suspended, and how many the safety rules exclude (and why) |
| `mem_lease` | acquire (returns the amount **actually** freed) / release |

The server is a **client only**: it forwards to the lease API on 127.0.0.1. The lease
ledger has to stay in the single long-running process that can actually restore what it
suspended — a second process with its own ledger is how you get processes suspended with
nobody to resume them. If MemPilot isn't running or the lease API is off, the tools return
an error saying exactly what to turn on.

`mem_lease` also takes `waitSeconds` (0–120): if another relief is in progress, it retries with
the server-suggested backoff (`retryAfterSeconds`, capped at 10s) until the slot frees up
or the wait expires, and reports the current holder either way. The retry lives in the MCP
client, not the server — a long-polled request would leave leases granted to clients that
already timed out.

`mem_plan` takes no action at all: it reads the last process snapshot and returns a
projection. `projectionBasis` tells you how to read that number — `hard-upper-bound`
(current + private bytes of processes that would be suspended) or `current-only`
(a lower bound; soft reclaim can't be predicted).

Optional skill files, so an agent knows **when** to use it rather than just that it exists:

```powershell
# Claude Code: install the skill
Copy-Item -Recurse skills\mempilot $env:USERPROFILE\.claude\skills\mempilot
# Codex / ZCode: paste the snippet into your project's AGENTS.md
Get-Content docs\agents\mempilot-agents-snippet.md
```

### Or just wrap the command

If the job is a plain command line — which is how agents usually start one — wrap it:

```powershell
mempilot lease run --gb 16 -- python gen.py
```

It plans, acquires, runs the child, and releases when the child exits (including failure and
Ctrl+C). `--policy hard` also suspends idle background processes, `--dry-run` prints the plan
without acquiring, `--wait 60` queues behind an in-progress relief.

(`mempilot` will be on PATH once the winget package is accepted; until then, call
`MemPilot.exe` directly or add its folder to PATH yourself.)

## Two problems, not one

Most memory utilities treat RAM as one number and flush it. Measured on a real
machine over 9 days (1,392 samples):

```
Physical RAM        31.7 GB
Commit limit        44.7 GB  (pagefile 13 GB in use)
Committed (median)  30.1 GB  = 95% of physical
Committed (peak)    68.3 GB
Commit ≥ 90%        11.2% of all samples
Physical < 4 GB     only 3.2% of samples
```

**The real bottleneck on a working machine is commit, not physical memory.**
A standby-list purge does nothing about commit — which is why tools that only
show "freed 2 GB" rarely make your next AI generation any less likely to fail.

So MemPilot does both, and keeps them apart:

| You want | Action | What it actually changes |
|---|---|---|
| The "available" number back | Purge standby lists, flush file/registry cache, trim working sets | Physical occupancy only — **commit does not move** |
| The next AI job not to fail | Gracefully close idle background processes | Commit drops by their private bytes |

Both live in the UI. The cache tools are on the 「清缓存与工作集」 page: admin
required, explicit item selection, with a risk warning. The commit-relieving
action asks for confirmation per candidate and is written to the audit log.
Every result says which of the two it changed — "released 2 GB, commit
unchanged" is a valid and honest outcome, and it is never sold as an OOM fix.

## What it does

### 1. Classifies before it acts

Every process gets an identity before it can become a candidate:
exact-name rules, path fragments, **verified publisher signatures**
(WinVerifyTrust — a self-signed cert claiming "Microsoft" does not pass),
Steam library parsing, registry uninstall evidence, and service/startup/
scheduled-task membership. Unrecognized (`Unknown`) processes are **never
actioned automatically**.

> v0.31.0 fixed a bug present since signature verification was first added: the code used
> `DRIVER_ACTION_VERIFY` (the *driver* policy) instead of `WINTRUST_ACTION_GENERIC_VERIFY_V2`,
> so **every** user-mode exe returned `CERT_E_UNTRUSTEDROOT` — including `svchost.exe`.
> Signatures were never actually read. After the fix, 289 of 389 real processes report one.

### 2. Detects "unused" honestly

A candidate needs all of: minimum age (default 120 s), N consecutive idle
observations, no visible window, low CPU and I/O, **and no audio activity**
(WASAPI session peak detection — a process playing music in the background is
not unused). Idle state is tracked per `(pid, startTime)`, so PID reuse cannot
poison the observation.

### 3. Escalates in steps, never jumps

| Level | Action | Automatic? |
|---|---|---|
| L1 | Trim working set (`EmptyWorkingSet`) | yes (opt-in) |
| L2 | Suspend process (`NtSuspendProcess`, atomic, restorable) | yes (opt-in, hard lease only) |
| L3 | Graceful close (`WM_CLOSE` → wait → optional escalate) | only with confirmation |
| L4 | Force kill | **automatic only in the startup-cleanup policy** (off by default, shadow first, still gated); otherwise manual, double-confirm |

Since v0.30.0 every disposal entry point goes through **one safety gateway**
(`DisposalGuard`). Before that, each entry point carried its own exclusion list and fixing one
left the others broken — the 2026-11-30 incident where 91 processes were trimmed mid-game and
the network dropped was a direct consequence.

### 4. Explains itself

Every automatic decision — why a mode switched, who was executed or skipped
and exactly which guard skipped them — is persisted to `decisions.json`
(5,000 entries, important kinds like `Lease`/`AiSession` get a protected
quota so noise cannot evict them). There is a UI page for it. If the tool
cannot get admin rights, the log says **"skipped: needs admin"**, not
"executed, freed 0 MB".

### 5. The Lease API — ask for memory like you ask for a lock

This is the part none of the classic memory cleaners have. An AI task that
knows it needs 12 GB can ask before loading its model, and give it back after:

```python
status, lease = post("/api/lease", {
    "targetAvailableGb": 12,
    "ttlSeconds": 3600,
    "requester": "comfyui-job-42",
    "policy": "soft",          # or "hard": also suspends sufficiently-idle processes
})
# lease["achievedAvailableGb"] — what was ACTUALLY freed, measured, not promised
try:
    run_generation()
finally:
    delete(f"/api/lease/{lease['id']}")   # suspended processes are restored automatically
```

- Binds `127.0.0.1` only, Bearer-token authenticated, **disabled by default**
- Multiple leases may be active at once (v0.60.0), with at most one relief in progress at a time;
  TTL clamped 30 s–24 h; breach of the granted floor raises an alert
- `hard` policy suspends at most 8 "idle enough" processes and **restores every one** on release
- Working / gaming / foreground / audio / protected processes are never touched by either policy
- Full reference: [docs/LEASE-API.md](docs/LEASE-API.md) · working example: [`tools/lease-example.py`](tools/lease-example.py) ·
  load simulation that asserts the whole chain: [`tools/lease-load-test.py`](tools/lease-load-test.py)
- Notification behaviour (what pings you and how often): [docs/NOTIFICATION-POLICY.md](docs/NOTIFICATION-POLICY.md)
- **Project observation (v0.71.0, read-only)**: `MemPilot.exe projects --json` aggregates per-project
  working set / GPU / CPU and a budget rating from a local external project manifest
  ([docs/PROJECT-SOURCE.md](docs/PROJECT-SOURCE.md); `tools/wharf-projects-export.py` builds one from
  wharf, and v0.78.0 adds `tools/wharf-projects-export-task.ps1` to register an optional per-user
  scheduled task that refreshes it every 4 hours with no admin). The GUI **Projects** page shows the same rows plus active leases (v0.72.0); v0.73.0 adds a
  24h memory sparkline per project, a detail panel (24h chart with budget line, rating changes,
  attributed processes) and a balloon-only alert when a project stays over budget for ≥60 s.
  v0.74.0 adds a cross-project 24h total-working-set overview on the Projects page, a "Project
  usage (24h)" card on the History page, and converges over-budget alerts to once per episode
  with optional quiet hours (default 22:00–08:00, off by default). v0.75.0 adds an explicit,
  double-confirmed "Force-kill project processes (L4)" action on the project detail panel
  (attributed processes only; guarded by DisposalGuard hard invariants, audited, relaunchable).
  v0.76.0 turns the home page's "Who is using memory" card into a unified occupancy ledger:
  wharf projects first, then mainstream app families resolved from `MultiProcessApps` plus a
  read-only copy of download-guard's verified identity catalogue (unknown processes are left
  out, never guessed). Rows expand to attributed processes and carry a double-confirmed "End
  all" (L4) action on the same safety path; generic vendor signatures are not used to attribute
  processes to an app. The identity catalogue is regenerated from download-guard's whitelist with
  `tools/sync-dg-whitelist.py` (`--check` reports drift).
  `mempilot lease run --project <id> -- <cmd>` may omit `--gb` and uses the project's
  `memoryBudgetMb` (v0.72.0); a `project` matching a manifest id is canonicalised by the lease API.

### 6. Recognises junk by evidence, not by name

Not "the name is on a blacklist, therefore junk". Four independent evidence axes —
**identity / behaviour / relation / lifecycle**:

- **Identity**: signer subject matches a known bundling vendor, the binary describes itself
  as an updater, install-path characteristics
- **Behaviour**: windowless ratio, idle ratio, and whether it actually does work (CPU/IO/network)
- **Relation**: parent already gone, or registered for autostart **and never used today**
- **Lifecycle**: resident duration, CPU-time share, memory still growing

The discipline (borrowed from download-guard):

- **Insufficient data is `Unknown`, never `Pass`** — "not observed" is not "not a problem"
- **Signals within one axis take the max; axes are summed** — one fact counted three times is
  still one fact
- **A red verdict needs Tier A/B structural evidence** — "the name contains helper" can add
  weight but cannot be the pillar
- **Verified-normal background processes are a hard `Pass`** — system components and driver
  companions are never re-evaluated

Measured on a real machine (v0.31.0): 389 processes → 6 red, all reviewed as correct
(WPS / WeType ×3 / AlibabaProtect / Logitech updater), 30 green. With n=6 and zero observed
false positives, the 95% Wilson upper bound on the false-positive rate is still ~39% —
this is **not** a "zero false positives" claim. See [docs/JUNK-CALIBRATION.md](docs/JUNK-CALIBRATION.md).

A daily prompt (non-modal card, one balloon max) lists junk processes that got
**zero window/audio/CPU activity all day**, offering: suspend 2 h / suspend 8 h
(auto-resume at expiry) / close (with the standard confirmation flow) / ignore.
Your choices are learned: ignoring the same process repeatedly stretches the
next suggestion from 7 to 30 to 90 days — never an automatic whitelist entry.
See [docs/NOTIFICATION-POLICY.md](docs/NOTIFICATION-POLICY.md).

### 7. Watches VRAM too

Per-process dedicated/shared GPU memory via PDH (`\GPU Process Memory(*)`),
adapter totals via PDH (`\GPU Adapter Memory(*)`) — sampled every 30 s (dropping to 15 s while
VRAM is high) to a local JSONL with 30-day retention, with an AI-session detector
(N-of-M + hysteresis, so a single-frame VRAM dip does not split one generation
into three sessions). When a video generation eats 15 GB, you can see who, when,
and for how long — afterwards.

v0.31.0 tightened two things: thresholds scale with total VRAM
(`max(8 GB, total × 50%)` — a 17 GB card moves to 8.5 GB), and **a game or anti-cheat as the
dominant VRAM consumer is never counted as an AI session**. DeltaForce sits at 8.0–8.6 GB,
which used to trip the flat 8 GB threshold: 9 of 129 "AI session started" events were a game.

<p align="center">
  <img src="docs/screenshots/en/processes.png" width="760" alt="process table with VRAM column" />
</p>

## Proof of concept — verify it yourself

You should not trust a RAM utility on faith; most of them are snake oil.
Here is a check you can run in five minutes with Windows' own tools:

1. Open **Resource Monitor** (`resmon.exe`) → Memory tab. Note "Committed".
2. Run any tool that only purges the standby list. Watch "Free" go up —
   and "Committed" **not move at all**.
3. Now start an AI generation (or open a big project) until commit is near the
   limit. No cache purge will help; only closing a process will.
4. In MemPilot, open **决策日志 (Decisions)** and read what it did and —
   more importantly — what it *refused* to do and why.

That last step is the actual product: a memory tool whose log you can audit.

### Run the benchmark yourself

`tools/benchmark.ps1` measures the three claims above on your own machine using Windows' own
counters — MemPilot is the subject under test, never the measuring instrument:

```powershell
dotnet build src/MemPilot.App/MemPilot.App.csproj -c Release
pwsh tools/benchmark.ps1 -Action trim -Repeat 3 -IntervalSec 10
```

It prints the physical/commit delta for each sample and states a conclusion. When the data
does not support one it prints **Inconclusive** rather than a number that looks good — the
judgement rules and known limitations are in [docs/BENCHMARK.en.md](docs/BENCHMARK.en.md).

> One thing this caught: deriving commit from `Win32_OperatingSystem.FreeVirtualMemory` makes
> a cache purge appear to lower commit, because freeing physical pages also frees virtual
> address space. The authoritative counter is `\Memory\Committed Bytes`. With the wrong
> measurement the same operation read `−0.76 GB`; with the right one, `+0.38 GB`.

### Export an auditable report

```powershell
mempilot audit export --out report.md      # or --format json
```

Reasons grouped by frequency, processes ranked by how often they were evaluated, actual
disposals with memory deltas, and a complete unfiltered timeline. Refusals outnumber actions
by design — that is the safety boundary working. Read-only: it writes nothing except the
`--out` file, and never touches the network.

## Safety model

| Guard | Behaviour |
|---|---|
| Category protection | System-critical / security / anti-cheat / driver / service / startup / scheduled task never candidates |
| Unknown exemption | Unrecognized processes are never auto-disposed |
| Minimum age | Default 120 s |
| Observation period | N consecutive idle refreshes before candidacy |
| Audio exemption | WASAPI-active processes are "in use" |
| Foreground exemption | Foreground/fullscreen processes are never touched |
| Network-infrastructure exemption | Proxy/VPN/tunnel/virtual-NIC kernels are never auto-trimmed — trimming them drops connections |
| Input-method exemption | IME engine / renderer / service are never auto-trimmed — trimming them makes typing lag |
| Network health sampling | Ephemeral-port usage, TCP retransmits, NIC errors and gateway RTT are sampled (15 s default); an anomaly switches to 1 s and keeps the surrounding window in `history/netinc-*.jsonl` for disconnect forensics. v0.77.0 adds a 24h trend (over existing `history/net-*.jsonl`), structured incident events from the decision log, and a live per-object connection attribution table (IPv4; counts only, not persisted) |
| Multi-process app exemption | Browsers and chat clients are blocked from L2+ suspension (suspending the family = app freeze); L1 trim still allowed |
| Game-mode tightening | While a game runs, only windowless processes with CPU < 1% and IO < 256 KB/s are trimmed, max 5 |
| Lease-caller exemption | The requester and its subtree are never touched (hard invariant) |
| Growth hysteresis | If it hasn't grown back 8 MB since the last trim, don't trim again |
| PID-reuse recheck | `(pid, startTime)` verified before every state change |
| L4 double confirm | Force kill is manual (twice), except in the explicitly enabled startup-cleanup policy |
| Fail-safe enumeration | If window/audio enumeration fails, processes are treated as **having** windows/audio — never as "unused" |
| Honest logs | Missing admin rights ⇒ "skipped", with the reason |

These invariants live in **one pure function** (`DisposalGuard`), and every disposal entry
point must go through it. `guard` is a *required* parameter on `CleanupEngine.Execute`, so
missing one is a compile error, and a source-level guard asserts per call site — not
"the file mentions guard somewhere", which is how v0.30.0's guard test went falsely green
while nine call sites still bypassed the gateway.

## Engineering

- **.NET 10**: three projects — `MemPilot.Core` (engine, zero UI dependency), `MemPilot.App` (WPF shell), `MemPilot.Node` (standalone Linux compute-node CLI, `net10.0`). No `.sln` — pass the `.csproj` path explicitly.
- **One runtime dependency**: `System.Diagnostics.EventLog` 11.0.1 (optional
  Windows-event-log audit). Everything else is P/Invoke.
- **Tests**: see the latest [CHANGELOG](CHANGELOG.md) or the CI run. CI gates `MemPilot.Core` line coverage at 60% and produces
  TRX + cobertura artifacts on every push.
- Reproducible builds: `packages.lock.json` committed, CI restores with
  `--locked-mode`.
- Persistent settings use **stable ids** (`memory_growth`, `work`), never
  display text — so localization cannot silently reset your column layout.
- **Chinese + English UI**, switchable at runtime in Settings → UI language;
  Japanese, Korean, German and Russian are partial translations (core navigation and buttons only —
  other strings fall back to English, never to Chinese)
  (`ResourceDictionary` based, no restart). Decision-log reasons with a stable `code`
  and the first audit slice (v0.78.0: `session.baseline`, `mode.switch`, cleanup
  L1–L4 stable results) render in the current language; legacy records and
  unmigrated free-form log reasons still fall back to Chinese.
- **Hidden advanced pages** (v0.78.0): Operation audit / Feedback / Modes are hidden
  by default; Settings → "Show advanced pages" reveals them instantly (capabilities
  such as the mode-profile editors and feedback undo are kept).
- **Source-level guards** assert that patterns which caused past incidents cannot return —
  e.g. "every `Execute` call passes a guard context", "every `AppConfig` property is read
  somewhere outside the model", "the driver-verification GUID never comes back".

## Build

```bash
git clone https://github.com/ShuiQiongChuYunQiShi/MemPilot.git
cd MemPilot
dotnet build src/MemPilot.App/MemPilot.App.csproj -c Release
dotnet test  tests/MemPilot.Tests/MemPilot.Tests.csproj
```

Requires the .NET 10 SDK and Windows 10/11. On a fresh machine the first run
writes config/history/decisions under `%APPDATA%\MemPilot` — nothing outside it.

## Known limits

- Elevated processes: memory/command-line reads may be access-denied
  (flagged, does not break classification)
- UWP windows belong to `ApplicationFrameHost`; L3 has no effect on windowless UWP
- Hybrid laptops: adapter usage is matched per LUID; if the mapping is missing,
  MemPilot shows "usage unavailable" rather than guessing
- `EmptyWorkingSet` has no inverse API — trimmed pages come back only when the process touches
  them again (a soft fault costs roughly 175 μs/MB), which is why trimming is bounded and
  explains itself
- No kernel driver, so protected processes' true usage is invisible
- The "end the AI session" cleanup when VRAM sampling is switched off only runs at that moment;
  normal use never reaches that path, so it is not covered by live testing
- Engine logs (`decisions.json` / `audit.json`) still fall back to Chinese for legacy
  records and unmigrated free-form reasons; template-backed codes render in the current
  language (audit-log migration is an in-progress first slice, issue #9)

## License

[Apache-2.0](LICENSE). See [NOTICE](NOTICE) for third-party components.
