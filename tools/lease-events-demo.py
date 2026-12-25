"""MemPilot 租约事件时间线示例（v0.94.0）。

只读查看租约生命周期事件（不申请租约、不处置进程）：

    python tools/lease-events-demo.py                       # 最近 20 条 + 当前游标
    python tools/lease-events-demo.py --follow              # 持续跟随（游标长轮询）
    python tools/lease-events-demo.py --after evt-000000000042 --types lease.started,lease.failed
    python tools/lease-events-demo.py --sse                 # 用 SSE 流（/api/events/stream）跟随

事件类型：lease.queued / promoted / started / renewed / released / expired / failed /
restore_incomplete / guard_alert / queued_timeout / queued_cancelled / queued_failed /
budget_rejected。要产生事件可运行 `mempilot lease run ...` 或使用 SDK 的
`with client.lease(...)`。
"""
import argparse
import json
import time

from mempilot_sdk import MempilotClient, MempilotCursorExpired, MempilotError


def format_event(ev: dict) -> str:
    ts = str(ev.get("timeUtc", ""))[:19].replace("T", " ")
    etype = ev.get("type", "")
    obj = ev.get("leaseId") or (ev.get("entity") or {}).get("id", "")
    requester = ev.get("requester", "")
    detail = ev.get("detail") or ""
    task = f" task={ev['taskId']}" if ev.get("taskId") else ""
    return f"{ts}  {etype:<26}  {obj:<12}  {requester}{task}" + (f"  {detail}" if detail else "")


def main() -> None:
    ap = argparse.ArgumentParser(description="MemPilot lease event timeline (read-only)")
    ap.add_argument("--after", help="cursor from a previous run (evt-000000000042)")
    ap.add_argument("--limit", type=int, default=20)
    ap.add_argument("--types", help="comma-separated event types")
    ap.add_argument("--follow", action="store_true", help="keep long-polling for new events")
    ap.add_argument("--sse", action="store_true", help="follow via SSE stream instead of long-poll")
    args = ap.parse_args()

    client = MempilotClient()
    types = [t.strip() for t in args.types.split(",") if t.strip()] if args.types else None
    try:
        if args.sse:
            for ev in client.iter_sse(after=args.after, types=types):
                print(format_event(ev), flush=True)
            return
        if not args.follow:
            resp = client.events(after=args.after, limit=args.limit, types=types)
            events = resp.get("events") or []
            if not events:
                print(f"no events (cursor {resp.get('cursor')})")
            for ev in events:
                print(format_event(ev))
            print(f"cursor {resp.get('cursor')} · latest {resp.get('latestCursor')}")
            return
        cursor = args.after
        while True:
            try:
                resp = client.events(after=cursor, types=types, wait=30)
            except MempilotCursorExpired as e:
                print(f"cursor expired; resync with latest {e.latest_cursor}", flush=True)
                cursor = None
                continue
            for ev in resp.get("events") or []:
                print(format_event(ev), flush=True)
            cursor = resp.get("cursor") or cursor
            time.sleep(0.05)
    except MempilotError as e:
        print("事件流不可用：", e)


if __name__ == "__main__":
    main()
