# A07–A10 validation pack (blank tables + synthetic examples)

> 中文主版本：[README.md](README.md)

Status: **materials ready, waiting for external input**. No real participant/customer data is
present; every filled row is explicitly marked **synthetic example, not a customer result**.
No one has been recruited, contacted, or scheduled; recruitment, test machines, and customer
contact require owner authorization. Acceptance criteria follow the execution manual A07–A10.

## A07 six-person crossover trial

**Recruitment draft**: see the Chinese text in [README.md](README.md) (ask about failures/slowdowns
in the last two weeks; ~30 min observation; redacted cases only; no models/prompts/customer
material/raw logs; may skip or stop; one follow-up after 7 days if agreed).

Target: 3 local ComfyUI users, 2 repeat batch-processing developers, 1 technical helper; all had a
real pressure/failure/retry in the last two weeks; maintainer excluded; anonymous IDs U01–U06.

**Host order**: (1) hear the last incident first, without explaining the product; (2) run two
comparable tasks (A = usual method, B = adds one read-only preflight page), half AB / half BA,
rotate difficulty, keep unrelated-failure and unknown-GPU counterexamples, never induce memory
pressure; (3) ask the participant to restate the result, unknown items, next step, and whether
they think the tool changed the system; record the first misreading line; (4) day-7 follow-up
about voluntary reuse on another task; never fabricate missing follow-ups.

**Anonymous table**: identical columns to the Chinese table (U01–U06, consent, task type, real/
replay, A/B order, comparability, A/B independent correctness, active seconds, retries, hints,
unknown-item misreading, B done within 3 min, negative effects, follow-up date, voluntary reuse,
anonymous evidence). Row U01 in the Chinese file is a **synthetic example** and is excluded from
the real denominator. Keep denominator 6, valid pairs, and lost-to-follow-up counts; report the
number where the usual method was also correct. Do not claim statistical significance from a tiny
sample, and never substitute staff/simulated users/model review.

**A07 acceptance**: ≥4/6 complete B within 3 minutes without hints and correctness no lower than
A (time improvement or real reuse reason also required when the usual method performs equally);
≥3/6 voluntary reuse on day 7 with specific behavior change; any misleading pass, accidental
action, or privacy issue stops that round and keeps the raw failure. If fewer than 6 by day 21,
document recruitment denominator and obstacles, change channel once; if still no sample, pause
new automation investment; if reuse only happens after failures, switch to a "one-page
troubleshooting report" experiment.

## A08 resident cost measurement

Three modes: one-shot entry (10 repeats), tray idle (30 min), panel open (30 min), plus 24 h idle
for sleep gaps. Two voluntary machines with different RAM tiers; fixed candidate version, task and
background; independent system counters; record startup, private commit, working set, CPU,
enumeration time, same-task time, valid minutes, missing minutes, failures. **Missing does not
become zero.** Table columns mirror the Chinese file; row M01 there is a **synthetic example**.

**A08 acceptance**: A08-C1 missing not filled with zero; A08-C2 compare same task with tool on/off
and background load; A08-C3 sustained growth must be repeatable (one peak is not a leak); if two
same-condition retests show >5% task-time increase or unexplained long-term growth, start a
limited investigation; otherwise keep the on-demand path and current framework. Stop measurement
and restore sampling settings if it disturbs real work. Day-30 review; update
`docs/MEMORY-FOOTPRINT.md` and mark the old 140 MB as historical.

## A09 team pilot package

Scope draft: Windows local-workstation troubleshooting + retest only; customer-approved 3–5
machines, at most two repeated task types, 10 working days. Deliverables: admission checklist,
baseline and incident taxonomy, two evidence-backed configuration/process recommendations, one
same-machine retest, 45-minute handover. Customer keeps raw records; external sharing only after
approval. No remote control, no OOM elimination guarantee, no 24/7 response. Config changes are
customer-approved with rollback points. Interview two independent teams first (5–30 Windows
workstations, AI content studio with fixed delivery cadence); stop at interview if there is no real
case or no decision maker.

Tables: team baseline/retest and pilot conclusion (columns identical to the Chinese file; rows
marked synthetic in the Chinese file are examples only). Formulas: per-10-comparable-tasks active
troubleshooting minutes = total active minutes × 10 ÷ initial task submissions (denominator
includes failures and abandonments; retries counted separately; task count zero → metric
unknown). Improvement ratio = (baseline − trial) ÷ baseline; baseline zero → not calculated.
Stratify when task mix changes; do not convert to currency without customer labor cost.
Investigation expansion trigger: **20% reduction with no drop in delivery success rate**. Pilot
fee floor = expected hours × internal hourly cost + direct costs + necessary support preparation;
no fabricated quotes from local data; free trial must be recorded as "payment not proven".

**A09 acceptance**: C1 customer IT confirms install/data/update/exit/support boundaries; C2 second
operator restates cause, evidence, next step from the report, with at least one case confirming
non-memory or insufficient information; C3 budget owner states continue/decline/pending, clearly
distinguishing actual payment, written budget, verbal interest. Keep de-identified receipts;
contracts are kept privately by the owner. Deliver on working day 10, follow up on day 30. Exit
immediately on unauthorized action, data leak, or disturbed run. Do not build a console without a
payment reason.

## A10 next-quarter decision template

Owner reviews on day 30/60/90. Allowed statuses: **未启动 / 动作完成 / 验证通过 / 验证失败 /
样本不足 / 条件暂缓** (not started / action done / verified pass / verified fail / insufficient
sample / deferred by condition). Insufficient evidence cannot be upgraded to pass. Record per
review: task, status, evidence, chosen route/counterevidence, abandoned opportunity, next review,
owner.

- **A10-C1**: reuse holds but enterprise pilot not approved → keep single-machine open source,
  invest in docs, failure explanation and one real integration; if VRAM/plugin issues dominate →
  shift from RAM trimming to boundary identification and next-step guidance.
- **A10-C2**: paid configuration/retest but no repeated cross-machine merging → keep service mode;
  only when two teams need the same cross-machine aggregation for two consecutive weeks, with real
  payment and renewal intent, try a customer-side offline aggregator — **no cloud platform first**.
- **A10-C3**: after two targeted rounds, no voluntary reuse and no payment evidence → stop adding
  features, maintain a stable release and public cases, re-select usage scenarios. Never expand
  execution authority while recovery or privacy red lines remain.
