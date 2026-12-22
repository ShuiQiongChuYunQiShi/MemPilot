#!/usr/bin/env python3
"""ETW per-process traffic read-only spike (v0.81 pre-work).

Read-only exploration of Microsoft-Windows-Kernel-Network using the built-in
logman/tracerpt tools. It never touches MemPilot product code and never
persists payloads (Kernel-Network events carry metadata only: pid, size,
addresses, ports).

Usage:
  python tools/etw-traffic-spike.py probe
  python tools/etw-traffic-spike.py run --seconds 20 [--out report.json] [--workdir DIR] [--keep-raw]
  python tools/etw-traffic-spike.py stop
  python tools/etw-traffic-spike.py parse --xml FILE [--json]

Exit codes: 0 ok, 1 environment blocked or trace failed, 2 bad arguments.

Event ids (verified 2026-12-22 on Windows 11, Kernel-Network provider):
  TCP task: 10 = data sent, 11 = data received, 18 = "protocol copied data on
  behalf of user" (a duplicate of 10/11 - must be skipped to avoid double count)
  UDP task: 42 = transmitted, 43 = received
"""
from __future__ import annotations

import argparse
import datetime as _dt
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

SESSION_PREFIX = "MemPilotEtwSpike-"
PROVIDER = "Microsoft-Windows-Kernel-Network"
# Analytic (0x8000000000000000) | IPv4 (0x10) | IPv6 (0x20)
KEYWORD_MASK = "0x8000000000000030"
LEVEL_MASK = "0xff"

TCP_SEND, TCP_RECV, TCP_COPY = 10, 11, 18
UDP_SEND, UDP_RECV = 42, 43
DIRECTION_BY_EVENT = {TCP_SEND: "sent", TCP_RECV: "received", UDP_SEND: "sent", UDP_RECV: "received"}
PROTOCOL_BY_EVENT = {TCP_SEND: "tcp", TCP_RECV: "tcp", UDP_SEND: "udp", UDP_RECV: "udp"}

# Heuristic foreground-game detection for the spike only. The product must use
# MemPilot's own classification (see ResidentEngine fullscreen/anticheat logic).
GAME_HINTS = ("anticheat", "easyanticheat", "battleye", "vanguard", "gameoverlay")
GAME_EXES = {
    "deltaforceclient-win64-shipping.exe", "valorant-win64-shipping.exe",
    "cs2.exe", "dota2.exe", "league of legends.exe", "genshinimpact.exe",
    "starrail.exe", "wutheringwaves.exe", "blackmythwukong.exe",
}

_DATA_RE = re.compile(r'<Data Name="([^"]+)">\s*([^<]*)</Data>')


# ---------------------------------------------------------------- pure helpers

def make_session_name(now=None, pid=None):
    """Unique trace session name carrying this tool's prefix."""
    now = now or _dt.datetime.now()
    pid = os.getpid() if pid is None else pid
    return f"{SESSION_PREFIX}{now:%Y%m%d%H%M%S}-{pid}"


def is_our_session(name):
    return bool(name) and name.startswith(SESSION_PREFIX)


def parse_active_sessions(text):
    """Session names owned by this tool from `logman query -ets` output."""
    found = []
    for line in (text or "").splitlines():
        parts = line.split()
        if parts and is_our_session(parts[0]) and parts[0] not in found:
            found.append(parts[0])
    return found


def probe_report(admin, logman_path, tracerpt_path, providers_text, active_sessions):
    """Pure assembly of the probe result (unit-testable without Windows)."""
    checks = [
        {
            "name": "admin",
            "ok": bool(admin),
            "detail": "running elevated" if admin else "not elevated: Kernel-Network tracing needs Administrator",
        },
        {"name": "logman", "ok": bool(logman_path), "detail": logman_path or "logman not found on PATH"},
        {"name": "tracerpt", "ok": bool(tracerpt_path), "detail": tracerpt_path or "tracerpt not found on PATH"},
        {
            "name": "provider",
            "ok": PROVIDER in (providers_text or ""),
            "detail": PROVIDER + (" available" if PROVIDER in (providers_text or "")
                                  else " not listed by 'logman query providers'"),
        },
        {
            "name": "leftover-sessions",
            "ok": not active_sessions,
            "detail": "none" if not active_sessions else "leftover: " + ", ".join(active_sessions) + " (run 'stop')",
        },
    ]
    return {"schemaVersion": 1, "ok": all(c["ok"] for c in checks), "checks": checks}


def _to_int(value):
    try:
        return int(str(value).strip())
    except (TypeError, ValueError):
        return None


def parse_events_xml(text):
    """Split tracerpt XML into lightweight event dicts (metadata only)."""
    events = []
    for block in re.split(r"(?=<Event )", text or "")[1:]:
        eid_m = re.search(r"<EventID>(\d+)</EventID>", block)
        if not eid_m:
            continue
        data = {name: value.strip() for name, value in _DATA_RE.findall(block)}
        task_m = re.search(r"<Task>(\d+)</Task>", block)
        kw_m = re.search(r"<Keywords>([^<]+)</Keywords>", block)
        time_m = re.search(r'<TimeCreated SystemTime="([^"]+)"', block)
        ev = {
            "eventId": int(eid_m.group(1)),
            "task": int(task_m.group(1)) if task_m else None,
            "keywords": kw_m.group(1).strip() if kw_m else None,
            "time": time_m.group(1) if time_m else None,
            "pid": _to_int(data.get("PID")),
            "size": _to_int(data.get("size")),
            "saddr": data.get("saddr"),
            "daddr": data.get("daddr"),
            "sport": _to_int(data.get("sport")),
            "dport": _to_int(data.get("dport")),
        }
        if ev["eventId"] == 0:
            # EventTrace header event: keep the trace-level counters we need.
            ev["eventsLost"] = _to_int(data.get("EventsLost"))
            ev["buffersWritten"] = _to_int(data.get("BuffersWritten"))
        events.append(ev)
    return events


def _ip_family(keywords):
    try:
        low = int(keywords, 16) & 0xFF
    except (TypeError, ValueError):
        return None
    if low & 0x10:
        return "ipv4"
    if low & 0x20:
        return "ipv6"
    return None


def aggregate(events):
    """Sum bytes per PID for real data events only (10/11/42/43)."""
    by_pid = {}
    totals = {"countedEvents": 0, "skippedEvents": 0, "sentBytes": 0, "receivedBytes": 0}
    for ev in events:
        eid = ev.get("eventId")
        if eid == 0:
            continue  # EventTrace header, not a data event
        direction = DIRECTION_BY_EVENT.get(eid)
        if direction is None:
            totals["skippedEvents"] += 1
            continue
        pid, size = ev.get("pid"), ev.get("size")
        if pid is None or size is None:
            totals["skippedEvents"] += 1
            continue
        rec = by_pid.get(pid)
        if rec is None:
            rec = {
                "pid": pid, "events": 0, "sentBytes": 0, "receivedBytes": 0,
                "tcpSentBytes": 0, "tcpReceivedBytes": 0,
                "udpSentBytes": 0, "udpReceivedBytes": 0,
                "ipv4Events": 0, "ipv6Events": 0,
            }
            by_pid[pid] = rec
        totals["countedEvents"] += 1
        rec["events"] += 1
        if direction == "sent":
            rec["sentBytes"] += size
            totals["sentBytes"] += size
        else:
            rec["receivedBytes"] += size
            totals["receivedBytes"] += size
        proto = PROTOCOL_BY_EVENT[eid]
        rec[proto + ("Sent" if direction == "sent" else "Received") + "Bytes"] += size
        family = _ip_family(ev.get("keywords"))
        if family == "ipv4":
            rec["ipv4Events"] += 1
        elif family == "ipv6":
            rec["ipv6Events"] += 1
    rows = sorted(by_pid.values(), key=lambda r: -(r["sentBytes"] + r["receivedBytes"]))
    return {"totals": totals, "processes": rows}


def is_game_process(name):
    if not name:
        return False
    n = name.lower()
    return n in GAME_EXES or any(h in n for h in GAME_HINTS)


# ------------------------------------------------------------- Windows probes

def is_admin():
    if os.name != "nt":
        return False
    try:
        import ctypes
        return bool(ctypes.windll.shell32.IsUserAnAdmin())
    except Exception:
        return False


def _query_process_name(pid, process_handle):
    import ctypes
    from ctypes import wintypes
    kernel32 = ctypes.windll.kernel32
    handle = kernel32.OpenProcess(process_handle, False, pid)
    if not handle:
        return None
    try:
        buf = ctypes.create_unicode_buffer(1024)
        size = wintypes.DWORD(len(buf))
        if kernel32.QueryFullProcessImageNameW(handle, 0, buf, ctypes.byref(size)):
            return os.path.basename(buf.value)
        return None
    finally:
        kernel32.CloseHandle(handle)


PROCESS_QUERY_LIMITED_INFORMATION = 0x1000


def process_name(pid):
    if os.name != "nt" or pid is None:
        return None
    try:
        return _query_process_name(pid, PROCESS_QUERY_LIMITED_INFORMATION)
    except Exception:
        return None


def foreground_process_name():
    if os.name != "nt":
        return None
    try:
        import ctypes
        from ctypes import wintypes
        user32 = ctypes.windll.user32
        hwnd = user32.GetForegroundWindow()
        if not hwnd:
            return None
        pid = wintypes.DWORD()
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        return process_name(pid.value)
    except Exception:
        return None


def _run(cmd, timeout=None):
    """Run a system tool; Windows console output is not UTF-8, so never raise on decoding."""
    return subprocess.run(cmd, capture_output=True, text=True, errors="replace", timeout=timeout)


def probe_now():
    logman = shutil.which("logman")
    tracerpt = shutil.which("tracerpt")
    providers_text = ""
    active = []
    if logman:
        try:
            r = _run([logman, "query", "providers"], timeout=60)
            providers_text = (r.stdout or "") + (r.stderr or "")
        except Exception:
            providers_text = ""
        try:
            r = _run([logman, "query", "-ets"], timeout=60)
            active = parse_active_sessions((r.stdout or "") + (r.stderr or ""))
        except Exception:
            active = []
    return probe_report(is_admin(), logman, tracerpt, providers_text, active)


def stop_our_sessions():
    logman = shutil.which("logman")
    if not logman:
        print("logman not found on PATH")
        return 1
    try:
        r = _run([logman, "query", "-ets"], timeout=60)
    except Exception as exc:
        print("logman query failed: " + str(exc))
        return 1
    sessions = parse_active_sessions((r.stdout or "") + (r.stderr or ""))
    if not sessions:
        print("no leftover " + SESSION_PREFIX + "* session")
        return 0
    for s in sessions:
        _run([logman, "stop", s, "-ets"])
        print("stopped " + s)
    return 0


# ----------------------------------------------------------------------- run

def _logman_ok(args):
    r = _run(args)
    return r.returncode == 0, ((r.stdout or "") + (r.stderr or "")).strip()


def run_trace(seconds, out_path=None, workdir=None, keep_raw=False):
    probe = probe_now()
    if not probe["ok"]:
        print(json.dumps(probe, ensure_ascii=False, indent=2))
        print("probe failed; nothing was traced")
        return 1

    session = make_session_name()
    work = Path(workdir) if workdir else Path(tempfile.mkdtemp(prefix="mempilot-etw-"))
    work.mkdir(parents=True, exist_ok=True)
    etl = (work / (session + ".etl")).resolve()
    xml = (work / (session + ".xml")).resolve()

    started = _dt.datetime.now(_dt.timezone.utc)
    t0 = time.time()
    aborted_for = None
    try:
        ok, detail = _logman_ok(["logman", "start", session, "-p", PROVIDER,
                                 KEYWORD_MASK, LEVEL_MASK, "-o", str(etl), "-ets"])
        if not ok:
            print("logman start failed: " + detail)
            return 1
        deadline = time.time() + seconds
        while time.time() < deadline:
            time.sleep(1)
            fg = foreground_process_name()
            if is_game_process(fg):
                aborted_for = fg
                break
    finally:
        _logman_ok(["logman", "stop", session, "-ets"])
        _logman_ok(["logman", "delete", session, "-ets"])
    elapsed = round(time.time() - t0, 2)

    if not etl.exists() or etl.stat().st_size == 0:
        print("no ETL was produced (session " + session + ")")
        return 1
    etl_bytes = etl.stat().st_size

    tr = _run(["tracerpt", str(etl), "-o", str(xml), "-of", "XML", "-y"])
    if tr.returncode != 0 or not xml.exists():
        print("tracerpt failed: " + ((tr.stderr or "") + (tr.stdout or "")).strip())
        return 1

    try:
        events = parse_events_xml(xml.read_text(encoding="utf-8", errors="replace"))
        agg = aggregate(events)
        lost = next((e.get("eventsLost") for e in events
                     if e.get("eventId") == 0 and e.get("eventsLost") is not None), None)
        report = {
            "schemaVersion": 1,
            "session": session,
            "startedAt": started.isoformat(),
            "secondsRequested": seconds,
            "secondsElapsed": elapsed,
            "abortedForGame": aborted_for,
            "etlBytes": etl_bytes,
            "eventsTotal": len(events),
            "eventsLost": lost,
            "totals": agg["totals"],
            "processes": [
                dict(row, name=process_name(row["pid"])) for row in agg["processes"][:50]
            ],
        }
    finally:
        if not keep_raw:
            for p in (etl, xml):
                try:
                    p.unlink()
                except OSError:
                    pass

    text = json.dumps(report, ensure_ascii=False, indent=2)
    if out_path:
        Path(out_path).write_text(text, encoding="utf-8")
        print("report -> " + out_path)
    else:
        print(text)
    totals = report["totals"]
    print("events {0} counted, {1} skipped; sent {2} B, received {3} B; lost {4}; etl {5} B; {6}s{7}".format(
        totals["countedEvents"], totals["skippedEvents"], totals["sentBytes"], totals["receivedBytes"],
        lost, etl_bytes, elapsed, " (aborted for game " + aborted_for + ")" if aborted_for else ""))
    return 0


# ----------------------------------------------------------------------- CLI

def main(argv=None):
    parser = argparse.ArgumentParser(description="ETW per-process traffic read-only spike")
    sub = parser.add_subparsers(dest="cmd")

    sub.add_parser("probe", help="check admin/logman/tracerpt/provider/leftovers (read-only)")
    run_p = sub.add_parser("run", help="trace Kernel-Network for N seconds and aggregate per PID")
    run_p.add_argument("--seconds", type=int, default=20)
    run_p.add_argument("--out", default=None)
    run_p.add_argument("--workdir", default=None)
    run_p.add_argument("--keep-raw", action="store_true")
    sub.add_parser("stop", help="stop leftover MemPilotEtwSpike-* sessions")
    parse_p = sub.add_parser("parse", help="parse an existing tracerpt XML file")
    parse_p.add_argument("--xml", required=True)
    parse_p.add_argument("--json", action="store_true")

    args = parser.parse_args(argv)
    if args.cmd == "probe":
        result = probe_now()
        print(json.dumps(result, ensure_ascii=False, indent=2))
        return 0 if result["ok"] else 1
    if args.cmd == "run":
        if args.seconds < 1 or args.seconds > 3600:
            print("--seconds must be between 1 and 3600")
            return 2
        return run_trace(args.seconds, args.out, args.workdir, args.keep_raw)
    if args.cmd == "stop":
        return stop_our_sessions()
    if args.cmd == "parse":
        events = parse_events_xml(Path(args.xml).read_text(encoding="utf-8", errors="replace"))
        agg = aggregate(events)
        if args.json:
            print(json.dumps({"schemaVersion": 1, "eventsTotal": len(events), **agg},
                             ensure_ascii=False, indent=2))
        else:
            print("events: {0} counted, {1} skipped".format(
                agg["totals"]["countedEvents"], agg["totals"]["skippedEvents"]))
            for row in agg["processes"][:20]:
                print("  pid {0:>6}  sent {1:>12}  recv {2:>12}  events {3}".format(
                    row["pid"], row["sentBytes"], row["receivedBytes"], row["events"]))
        return 0
    parser.print_help()
    return 2


if __name__ == "__main__":
    sys.exit(main())
