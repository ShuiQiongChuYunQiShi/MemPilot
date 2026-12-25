---
name: mempilot
description: Reserve Windows memory before a large local job (model load, video generation, big test run) through MemPilot's lease API over MCP. Use when the task may need several GB of RAM, when a previous run died with OOM / "out of memory" / "CUDA out of memory", or when another memory-heavy process is already running on the same machine.
---

# MemPilot leases

MemPilot runs on this machine and exposes six MCP tools (`mem_status`, `mem_plan`, `mem_lease`,
`mem_events`, `mem_queue`, `mem_evidence`). A lease reserves system RAM for the duration of a job
and reports **what was actually freed**, not what was requested.

## Shortest path: wrap the command

If the job is a command line, do not call the tools by hand — wrap it:

```
mempilot lease run --gb 16 -- python gen.py --steps 40
```

It plans, acquires, runs the child, and releases when the child exits — including failure and
Ctrl+C. `requesterPid` is taken from the wrapper, so your whole process tree is covered
automatically, and the child is bound to a job object (it dies with the wrapper).

- `--policy hard` — also suspend idle background processes (restored on release)
- `--wait 60` — queue behind another lease instead of failing with 409
- `--dry-run` — print the plan and exit without acquiring
- `--ttl 7200` — for jobs that may run longer than an hour
- `--task-id <id>` — optional task id (≤64 chars) carried through lease/events/evidence

In v0.93 the wrapper plans first, forwards the `planId` into the acquire request, and ends with a
machine-readable line that now includes a `verdict` (`verified`, `shortfall`, `observed_only`,
`restore_incomplete`, …). A suspended process that already exited counts as neutral, not a
restore failure. Budget rejections (`409 lease_budget_exceeded`) exit as a conflict (4) with
the scope detail. You can export the terminal evidence ledger offline with
`mempilot lease export --format json|csv [--out path]`.

In v0.94 the lease API is also available as a full CLI client and a zero-dependency Python SDK:

```
mempilot lease status --json
mempilot lease plan --gb 12 --task-id job-7
mempilot lease acquire --gb 12 --task-id job-7 --wait 60 --json
mempilot lease events --after evt-000000000000 --follow
mempilot lease renew --id <leaseId> --ttl 1800
mempilot lease release --id <leaseId>
mempilot lease queue | mempilot lease cancel --id <queueId>
mempilot lease evidence --id <leaseId> | mempilot lease ledger --limit 20
```

```python
from mempilot_sdk import MempilotClient   # tools/mempilot_sdk.py (stdlib only)
with MempilotClient().lease(gb=12, task_id="job-7") as lease:
    ...                                     # release + restore on exit or exception
```

Use the MCP tools below when you need to inspect state or negotiate manually.

## When to use

- Before loading a model or dataset that needs more than ~4 GB of RAM.
- Before a job that may outlive `ttlSeconds` (an hour, say) — then renew instead of letting it expire.
- Right after a previous attempt failed with OOM.

Do **not** use it for GPU memory: MemPilot only manages system RAM.

## The loop

1. `mem_plan` — zero action. Returns measured current memory, an upper-bound projection,
   which processes *would* be suspended, and how many the safety rules exclude (and why).
   `projectionBasis` tells you how to read the number:
   `hard-upper-bound` (may suspend idle processes) or `current-only` (a lower bound).
2. If `shortfallGb > 0`, reduce the job's memory footprint (batch size, tile size, context
   length) and plan again. Do not acquire and hope.
3. `mem_lease { action: "acquire", targetAvailableGb, ttlSeconds, policy: "hard", requesterPid }`.
   Pass `requesterPid` = the PID of **your own task process** — it and its subtree are never
   suspended (otherwise you can freeze your own worker and wait forever).
4. Branch on `achievedAvailableGb` / `shortfallGb`, **never on HTTP 200 alone**.
5. `mem_lease { action: "release", leaseId }` when the job ends, including on failure.
   If your process dies, the TTL reclaims it — but that restores the suspended processes
   immediately, which may be exactly when your job needs the memory.

## Rules

- **Renew long jobs.** On expiry MemPilot restores every suspended process at once. If the
  job may run past `ttlSeconds`, call `mem_lease { action: "renew", ttlSeconds }` well before
  the deadline. `410 expired` means the lease is already dead — acquire again, don't retry renew.
- **Conflicts are normal.** Several leases can be active at once (v0.60), but only one
  relief runs at a time. Pass `waitSeconds` (0–120) to queue server-side (v0.92: priority →
  non-preemptible → FIFO; a timed-out wait returns `409 queue_timeout` and a cancelled entry
  returns `409 queue_cancelled`; older servers fall back to retrying `409 lease_active`).
  Without `waitSeconds` the conflict carries the current `holder` and `retryAfterSeconds`.
  Pass an `idempotencyKey` if your client may retry an acquire: the same key + same request
  returns the same lease (`idempotentReplay: true`) instead of creating a second one; reusing
  a key with a different request returns `409 idempotency_conflict`. Keep the `id` returned
  by acquire and pass it to release/renew: without an id the tool only acts on a lease held
  by your own `requester`.
- **Plan linkage and budgets (v0.93).** `mem_plan` returns a `planId`; pass it to `mem_lease`
  acquire (same payload) so the evidence chain links plan → acquire → release → restore.
  An unknown/expired id returns `400 plan_not_found`; a different payload returns
  `400 plan_mismatch`. Configured project/app budgets are enforced server-side:
  `409 lease_budget_exceeded` carries `scopes[]` with `budgetMb`, `committedBeforeGb`,
  `availableBeforeGb`; shrink the job or wait for the other lease to be released.
  Acquire/release responses include `relief` (structured counts/bytes), `budget`,
  `restoreSummary` and `verdict`; `GET /api/leases/ledger` / `/api/lease/{id}/evidence`
  expose the same evidence for audits.
- **Events and taskId (v0.94).** Every lifecycle transition emits an event (`lease.queued`,
  `promoted`, `started`, `renewed`, `released`, `expired`, `failed`, `restore_incomplete`,
  `guard_alert`, queue terminal, `budget_rejected`). `mem_events {after, limit, types,
  waitSeconds}` reads the cursor stream (long-poll up to 30 s); pass `types: ["lease.failed",
  "lease.restore_incomplete"]` to watch only anomalies. `410 cursor_expired` means resync
  without `after`. `mem_queue` lists/cancels queued requests; `mem_evidence` returns a lease's
  verification chain or the terminal ledger. Pass `taskId` to `mem_plan` / `mem_lease` to link
  a workload across lease, events and evidence. `GET /api/schema` describes the unified
  task/lease/resource schema; SSE clients can stream `GET /api/events/stream` (send
  `Last-Event-ID` to resume).
- **`denyNames` narrows, never widens.** Use it when `mem_plan` lists a process you need
  left alone (e.g. a chat app). Never list system, security, or anti-cheat processes — they
  are already excluded and listing them changes nothing.
- **Workers are yours to protect.** If your job spawns helper processes that look idle
  (windowless, low CPU), pass `requesterPid` = their parent so they are never suspended.

## What MemPilot will never do

- Force-kill anything automatically. L4 is automatic only in the startup-cleanup policy (off by default, shadow first, still gated); `actions` here cannot express it.
- Touch processes classified as protected, system, security, anti-cheat, driver, game,
  container host, or **unknown**. `mem_plan` reports the counts under `excluded.byReason`.
- Suspend a proxy or VPN core (`FlClashCore`, `tailscaled`, …) — it would cut all networking,
  including your own API calls to the model provider.

Do not try to work around these. If a job does not fit, shrink the job.
