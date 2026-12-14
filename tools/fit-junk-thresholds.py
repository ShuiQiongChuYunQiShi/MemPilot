#!/usr/bin/env python3
"""Fit junk red/yellow thresholds from the evidence corpus (read-only).

Why: RedThreshold=60 / YellowThreshold=25 are priors. docs/JUNK-CALIBRATION.md
describes a fitting process but there was no executable source of data. This
script turns the corpus into an FP/TP table per candidate threshold.

It NEVER changes the runtime: it only prints a report and optionally writes JSON.
Adopting a fitted threshold stays a deliberate code change with the sample-size
gate (n >= 400 for a <=1% claim).

Claim denominator (v0.68.0, same as CorpusStats.ReviewedRedSamples):
  reviewed red = user_rejected with Grade == "Fail"  (predicted red, user says wrong)
               + confirmed_tp with Grade == "Fail"     (predicted red, user confirmed)
  user_rejected with Grade != "Fail" is a NON-red negative: it never enters the
  denominator (the old script counted it, which let 400 Unknown negatives look
  like "enough evidence").
  user_disposed is a weak label and does not enter the denominator.
  auto_red_unconfirmed (nobody reviewed it) is ignored.

Wilson upper bound uses z = 1.959964 (two-sided 95%, same constant as
C# WilsonBound.UpperBound) instead of the old one-sided 1.645.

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

Z95 = 1.959964
NEG_LABELS = {"user_rejected"}
POS_LABELS = {"confirmed_tp"}
WEAK_POS_LABELS = {"user_disposed"}


def wilson_upper(k, n, z=Z95):
    """Two-sided 95% Wilson upper bound (same idea and z as WilsonBound.cs)."""
    if n <= 0:
        return 1.0
    p = k / n
    z2 = z * z
    denom = 1 + z2 / n
    center = (p + z2 / (2 * n)) / denom
    half = z * math.sqrt(p * (1 - p) / n + z2 / (4 * n * n)) / denom
    return min(1.0, center + half)


def is_red(e):
    return e.get("Grade") == "Fail"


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

    neg_all = [e for e in entries if e.get("Label") in NEG_LABELS]
    neg_red = [e for e in neg_all if is_red(e)]
    pos_red = [e for e in entries if e.get("Label") in POS_LABELS and is_red(e)]
    weak = [e for e in entries if e.get("Label") in WEAK_POS_LABELS]
    reviewed_red = len(neg_red) + len(pos_red)
    unlabeled = len(entries) - len(neg_all) - len(pos_red) - len(weak)
    print(f"entries={len(entries)}  red_negative={len(neg_red)}  "
          f"nonred_negative={len(neg_all) - len(neg_red)}  red_positive={len(pos_red)}  "
          f"weak_disposed={len(weak)}  unlabeled={unlabeled}  reviewed_red={reviewed_red}")
    if reviewed_red == 0:
        print("no independently reviewed RED labels yet - cannot fit; keep the priors 60/25")
        return 1

    rows = []
    for t in range(0, 101, max(1, args.step)):
        fp = sum(1 for e in neg_red if int(e.get("Score", 0)) >= t)
        tp = sum(1 for e in pos_red if int(e.get("Score", 0)) >= t)
        pred = fp + tp
        fpr = fp / pred if pred else 0.0
        rows.append({"threshold": t, "fp": fp, "tp": tp, "fp_upper95": round(wilson_upper(fp, pred), 4)})

    print(f"{'T':>4}  {'FP':>4}  {'TP':>4}  {'FP/(FP+TP)':>11}  {'FP upper95':>10}")
    for r in rows:
        print(f"{r['threshold']:>4}  {r['fp']:>4}  {r['tp']:>4}  {r['fp']/(r['fp']+r['tp']) if r['fp']+r['tp'] else 0:>11.3f}  {r['fp_upper95']:>10.3f}")

    # Smallest T whose red-only FP upper bound is <= 1%, only if there are enough red labels.
    adoptable = reviewed_red >= 400
    choice = next((r for r in rows if r["fp_upper95"] <= 0.01 and r["tp"] > 0), None)
    print()
    if not adoptable:
        print(f"NOT ADOPTABLE: reviewed_red={reviewed_red} < 400. Keep 60/25 (a <=1% claim is not supported).")
    elif choice:
        print(f"suggested red threshold: {choice['threshold']} (FP upper95 {choice['fp_upper95']})")
    else:
        print("no threshold reaches a <=1% red-FP upper bound with TP > 0")

    if args.out:
        with open(args.out, "w", encoding="utf-8") as fh:
            json.dump({"corpus": args.corpus, "entries": len(entries),
                       "red_negative": len(neg_red), "nonred_negative": len(neg_all) - len(neg_red),
                       "red_positive": len(pos_red), "weak_disposed": len(weak),
                       "reviewed_red": reviewed_red,
                       "adoptable": adoptable, "rows": rows}, fh, ensure_ascii=False, indent=2)
        print(f"report: {args.out}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
