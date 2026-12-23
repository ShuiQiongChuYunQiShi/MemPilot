# -*- coding: utf-8 -*-
"""MemPilot 自身开销报表（读 history/self-*.jsonl）。

为什么不放进 UI：这些数字只在复盘/回归对比时看，而 UI 里多一个图表就是多一份维护
与渲染成本（v0.86.0，R-13）。一个只读脚本足够，也不依赖 GUI。

口径（与 docs/MEMORY-FOOTPRINT.md 一致）：
- PrivateMb 是「我们真正独占的提交」，是验收指标；Rss 含共享 DLL 页，会被系统 trim。
- v0.68.0 是口径断点：此前的 self-*.jsonl 复用 Process 对象且不 Refresh，不能用于回归比较。

用法（仓库根）：
    python -I tools/self-cost-report.py                 # 默认 %APPDATA%\\MemPilot\\history
    python -I tools/self-cost-report.py --dir <history> --days 7 --json
"""
from __future__ import annotations

import argparse
import json
import os
import sys
from collections import defaultdict


def percentile(values, p):
    """最近秩分位（与项目 C# 侧口径一致）；空列表返回 None。"""
    if not values:
        return None
    ordered = sorted(values)
    if len(ordered) == 1:
        return ordered[0]
    rank = max(1, int(round(p / 100.0 * len(ordered))))
    return ordered[min(rank, len(ordered)) - 1]


def summarize(rows):
    """把一天的行聚合成一个 dict（纯函数，便于单测）。"""
    if not rows:
        return None

    def nums(key):
        return [r[key] for r in rows if isinstance(r.get(key), (int, float))]

    private = nums("PrivateMb")
    rss = nums("Rss")
    enum = nums("EnumMs")
    p95 = nums("P95")
    return {
        "samples": len(rows),
        "ticks": sum(r.get("N") or 0 for r in rows),
        "privateMedianMb": percentile(private, 50),
        "privateP95Mb": percentile(private, 95),
        "privateMaxMb": max(private) if private else None,
        "rssMedianMb": percentile(rss, 50),
        "rssMaxMb": max(rss) if rss else None,
        "enumMedianMs": percentile(enum, 50),
        "enumP95Ms": percentile(enum, 95),
        "tickP95MedianMs": percentile(p95, 50),
        "fails": sum(r.get("Fails") or 0 for r in rows),
    }


def load(directory, days=None):
    """按日期读 self-yyyyMMdd.jsonl，返回 {day: summary}（新的在后）。"""
    by_day = defaultdict(list)
    if not os.path.isdir(directory):
        return {}
    for name in os.listdir(directory):
        if not (name.startswith("self-") and name.endswith(".jsonl")):
            continue
        day = name[5:13]
        try:
            with open(os.path.join(directory, name), encoding="utf-8") as f:
                for line in f:
                    line = line.strip()
                    if not line:
                        continue
                    try:
                        by_day[day].append(json.loads(line))
                    except ValueError:
                        continue
        except OSError:
            continue
    keys = sorted(by_day)
    if days:
        keys = keys[-days:]
    return {k: summarize(by_day[k]) for k in keys}


def default_dir():
    appdata = os.environ.get("APPDATA")
    return os.path.join(appdata, "MemPilot", "history") if appdata else ""


def main(argv=None):
    ap = argparse.ArgumentParser(description="MemPilot self-cost report (read-only)")
    ap.add_argument("--dir", default=default_dir(), help="history directory")
    ap.add_argument("--days", type=int, default=0, help="only the last N days (0 = all)")
    ap.add_argument("--json", action="store_true", help="machine-readable output")
    args = ap.parse_args(argv)

    data = load(args.dir, args.days or None)
    if args.json:
        print(json.dumps(data, ensure_ascii=False, indent=2))
        return 0
    if not data:
        print(f"no self-*.jsonl under {args.dir or '(no APPDATA)'}", file=sys.stderr)
        return 1

    print(f"self-cost report: {args.dir}  ({len(data)} days)")
    print(f"{'day':<10}{'n':>6}{'ticks':>7}{'privMed':>9}{'privP95':>9}{'privMax':>9}"
          f"{'rssMed':>8}{'rssMax':>8}{'enumMed':>9}{'enumP95':>9}{'tickP95':>9}{'fails':>7}")
    for day, s in data.items():
        def fmt(v):
            return "-" if v is None else f"{v:.0f}"
        print(f"{day:<10}{s['samples']:>6}{s['ticks']:>7}{fmt(s['privateMedianMb']):>9}"
              f"{fmt(s['privateP95Mb']):>9}{fmt(s['privateMaxMb']):>9}{fmt(s['rssMedianMb']):>8}"
              f"{fmt(s['rssMaxMb']):>8}{fmt(s['enumMedianMs']):>9}{fmt(s['enumP95Ms']):>9}"
              f"{fmt(s['tickP95MedianMs']):>9}{s['fails']:>7}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
