#!/usr/bin/env python3
"""Fit junk red/yellow thresholds from the evidence corpus (read-only).

Why: RedThreshold=60 / YellowThreshold=25 are priors. docs/JUNK-CALIBRATION.md
describes a fitting process but there was no executable source of data. This
script turns the corpus into an FP/TP table per candidate threshold.

It NEVER changes the runtime: it only prints a report and optionally writes JSON.
Adopting a fitted threshold stays a deliberate code change with the sample-size
gate (n >= 400 for a <=1% claim).

Labels used:
  negative (predicted red = false positive): user_rejected  (any grade; only
      grade Fail entries are counted as real FPs when --strict is passed)
  positive (true junk): confirmed_tp, user_disposed
  ignored: auto_red_unconfirmed (nobody reviewed it)

Usage:
  python -I tools/fit-junk-thresholds.py
  python -I tools/fit-junk-thresholds.py --corpus D:/x/junk-corpus.jsonl --out D:/x/fit.json
"""
import argparse
import glob
import json
import math
import os
import sys

NEG_LABELS = {"user_rejected"}
POS_LABELS = {"confirmed_tp", "user_disposed"}


def wilson_upper(k, n, z=1.645):
    """One-sided 95% Wilson upper bound (same idea as WilsonBound.cs)."""
    if n <= 0:
        return 1.0
    p = k / n
    z2 = z * z
    denom = 1 + z2 / n
    center = (p + z2 / (2 * n)) / denom
    half = z * math.sqrt(p * (1 - p) / n + z2 / (4 * n * n)) / denom
    return min(1.0, center + half)


def read_entries(corpus):
    paths = sorted(glob.glob(corpus + ".*.bak")) + [corpus]
    out = []
    for path in paths:
        if not os.path.exists(path):
            continue
        with open(path, "r", encoding="utf-8", errors="replace") as fh:
            for line in fh:
                line = line.strip()
                if not line:
                    continue
                try:
                    out.append(json.loads(line))
                except json.JSONDecodeError:
                    continue
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--corpus", default=os.path.join(
        os.environ.get("APPDATA", ""), "MemPilot", "junk-corpus.jsonl"))
    ap.add_argument("--out", default="")
    ap.add_argument("--step", type=int, default=5)
    args = ap.parse_args()

    entries = read_entries(args.corpus)
    if not entries:
        print(f"no corpus entries at {args.corpus}")
        return 1

    neg = [e for e in entries if e.get("Label") in NEG_LABELS]
    pos = [e for e in entries if e.get("Label") in POS_LABELS]
    unlabeled = len(entries) - len(neg) - len(pos)
    print(f"entries={len(entries)}  negative={len(neg)}  positive={len(pos)}  unlabeled={unlabeled}")
    if not neg and not pos:
        print("no human-reviewed labels yet - cannot fit; keep the priors 60/25")
        return 1

    rows = []
    for t in range(0, 101, max(1, args.step)):
        fp = sum(1 for e in neg if int(e.get("Score", 0)) >= t)
        tp = sum(1 for e in pos if int(e.get("Score", 0)) >= t)
        pred = fp + tp
        fpr = fp / pred if pred else 0.0
        rows.append({"threshold": t, "fp": fp, "tp": tp, "fp_upper95": round(wilson_upper(fp, pred), 4)})

    print(f"{'T':>4}  {'FP':>4}  {'TP':>4}  {'FP/(FP+TP)':>11}  {'FP upper95':>10}")
    for r in rows:
        print(f"{r['threshold']:>4}  {r['fp']:>4}  {r['tp']:>4}  {r['fp']/(r['fp']+r['tp']) if r['fp']+r['tp'] else 0:>11.3f}  {r['fp_upper95']:>10.3f}")

    # Smallest T whose FP upper bound is <= 1%, only if there are enough labels.
    labeled = len(neg) + len(pos)
    adoptable = labeled >= 400
    choice = next((r for r in rows if r["fp_upper95"] <= 0.01 and r["tp"] > 0), None)
    print()
    if not adoptable:
        print(f"NOT ADOPTABLE: labeled={labeled} < 400. Keep 60/25 (a <=1% claim is not supported).")
    elif choice:
        print(f"suggested red threshold: {choice['threshold']} (FP upper95 {choice['fp_upper95']})")
    else:
        print("no threshold reaches a <=1% FP upper bound with TP > 0")

    if args.out:
        with open(args.out, "w", encoding="utf-8") as fh:
            json.dump({"corpus": args.corpus, "entries": len(entries),
                       "negative": len(neg), "positive": len(pos),
                       "adoptable": adoptable, "rows": rows}, fh, ensure_ascii=False, indent=2)
        print(f"report: {args.out}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
