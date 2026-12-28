#!/usr/bin/env python3
"""Export wharf-managed projects to MemPilot's external project manifest (schemaVersion 1).

Read-only with respect to wharf: reads ~/.wharf/registry.json, each project's
wharf.project.json, and ~/.wharf/instances/<project>-*.json, then writes one JSON
file (default: %APPDATA%/MemPilot/external-projects.json).

The output contract is documented in docs/PROJECT-SOURCE.md. MemPilot only reads
the file; it never writes to the wharf directories, and this script never touches
running processes, ports or leases.

Usage:
    python tools/wharf-projects-export.py [-o <path>] [--stdout]
                                          [--registry <path>] [--instances <dir>]

Exit codes: 0 ok, 1 registry unreadable/invalid, 2 bad arguments.
"""
from __future__ import annotations

import argparse
import json
import os
import sys
import tempfile
import time
from datetime import datetime, timezone
from pathlib import Path

SCHEMA_VERSION = 1


def atomic_write_text(path: Path, text: str) -> None:
    """Write text atomically: temp file in the same directory, then os.replace.

    MemPilot may read the manifest at any moment; a half-written file would make
    it report invalid_json. A same-directory temp file keeps os.replace atomic
    on the same volume. Brief retries cover a concurrent reader holding the
    target open on Windows.
    """
    path.parent.mkdir(parents=True, exist_ok=True)
    fd, tmp_name = tempfile.mkstemp(prefix=path.name + ".", suffix=".tmp", dir=str(path.parent))
    tmp = Path(tmp_name)
    try:
        with os.fdopen(fd, "w", encoding="utf-8", newline="\n") as f:
            f.write(text)
            f.flush()
            os.fsync(f.fileno())
        last_exc: OSError | None = None
        for attempt in range(5):
            try:
                os.replace(tmp, path)
                return
            except PermissionError as exc:
                last_exc = exc
                time.sleep(0.1 * (attempt + 1))
        assert last_exc is not None
        raise last_exc
    except BaseException:
        try:
            tmp.unlink()
        except OSError:
            pass
        raise


def _iso_from_ms(ms) -> str | None:
    """Wharf writes epoch milliseconds; MemPilot accepts ISO-8601 UTC (or epoch ms)."""
    try:
        n = float(ms)
    except (TypeError, ValueError):
        return None
    if n <= 0:
        return None
    try:
        dt = datetime.fromtimestamp(n / 1000.0, tz=timezone.utc)
    except (OverflowError, OSError, ValueError):
        return None
    return dt.isoformat().replace("+00:00", "Z")


def _positive_number(value):
    try:
        n = float(value)
    except (TypeError, ValueError):
        return None
    if not (n > 0) or n != n or n == float("inf"):
        return None
    return int(n) if n.is_integer() else n


def _priority_value(value):
    """Priority 0-100 (int); anything else/missing -> None."""
    try:
        n = int(value)
    except (TypeError, ValueError):
        return None
    return n if 0 <= n <= 100 else None


def _local_ports(manifest: dict) -> list[int]:
    """Declared ports that live on this machine (`host == "remote"` is skipped)."""
    declared = (manifest.get("ports") or {}).get("declared") or []
    out: list[int] = []
    for item in declared:
        if isinstance(item, dict):
            host = str(item.get("host") or "").lower()
            if host == "remote":
                continue
            port = item.get("port")
        else:
            port = item
        try:
            p = int(port)
        except (TypeError, ValueError):
            continue
        if 1 <= p <= 65535 and p not in out:
            out.append(p)
    return out


def _read_json(path: Path):
    with open(path, "r", encoding="utf-8-sig") as f:
        return json.load(f)


def _read_instances(instances_dir: Path, project_id: str) -> dict[str, list[dict]]:
    """Collect unit instance pids from ~/.wharf/instances/<project>-*.json.

    Returns {unit_id: [{"pid": int, "startTime": iso}]}. Missing dir is normal.
    """
    units: dict[str, list[dict]] = {}
    if not instances_dir.is_dir():
        return units
    prefix = project_id + "-"
    for path in sorted(instances_dir.glob(prefix + "*.json")):
        if not path.name.startswith(prefix) or not path.name.endswith(".json"):
            continue
        try:
            rec = _read_json(path)
        except Exception:
            continue
        if not isinstance(rec, dict):
            continue
        unit_id = rec.get("server") or rec.get("unit") or path.stem[len(prefix):]
        pids: list[dict] = []
        seen: set[tuple] = set()

        def add(pid, start) -> None:
            try:
                p = int(pid)
            except (TypeError, ValueError):
                return
            if p <= 0:
                return
            key = (p, start)
            if key in seen:
                return
            seen.add(key)
            iso = _iso_from_ms(start)
            pids.append({"pid": p, "startTime": iso} if iso else {"pid": p})

        add(rec.get("pid"), rec.get("processStartTime") or rec.get("startTime"))
        add(rec.get("childPid"), rec.get("childStartTime") or rec.get("startTime"))
        for child in rec.get("children") or []:
            if isinstance(child, dict):
                add(child.get("pid"), child.get("startTime"))
        if pids:
            units.setdefault(str(unit_id), []).extend(pids)
    return units


def build_manifest(registry_path: Path, instances_dir: Path) -> dict:
    """Build the external project manifest from wharf's local state (read-only)."""
    reg = _read_json(registry_path)
    projects_raw = reg.get("projects") if isinstance(reg, dict) else None
    if not isinstance(projects_raw, dict):
        raise ValueError("registry has no projects object")

    projects: list[dict] = []
    for project_id in sorted(projects_raw):
        entry = projects_raw[project_id]
        if not isinstance(entry, dict) or entry.get("enabled") is False:
            continue
        root = entry.get("root")
        manifest_path = Path(root) / entry.get("manifest", "wharf.project.json") if root else None
        manifest: dict = {}
        if manifest_path is not None:
            try:
                m = _read_json(manifest_path)
                if isinstance(m, dict):
                    manifest = m
            except Exception:
                manifest = {}

        res = manifest.get("resources") or {}
        gpu = res.get("gpu") if isinstance(res, dict) else None
        lease = res.get("lease") if isinstance(res, dict) else None
        if not isinstance(lease, dict):
            lease = {}
        out = {
            "id": str(manifest.get("id") or project_id),
            "name": str(manifest.get("label") or project_id),
            "kind": manifest.get("kind") or None,
            "root": root or None,
            "memoryBudgetMb": _positive_number(res.get("memBudgetMb")) if isinstance(res, dict) else None,
            "vramBudgetMb": _positive_number(gpu.get("vramMb")) if isinstance(gpu, dict) else None,
            "priority": _priority_value(lease.get("priority")),
            "serviceAttach": bool(lease.get("serviceAttach", False)),
            "ports": _local_ports(manifest),
        }

        units_by_id: dict[str, list[dict]] = {}
        for unit in manifest.get("units") or []:
            if isinstance(unit, dict) and unit.get("id"):
                units_by_id[str(unit["id"])] = []
        for unit_id, pids in _read_instances(instances_dir, project_id).items():
            units_by_id.setdefault(unit_id, []).extend(pids)
        out["units"] = [{"id": uid, "pids": pids} for uid, pids in sorted(units_by_id.items())]
        projects.append(out)

    return {
        "schemaVersion": SCHEMA_VERSION,
        "generatedAt": datetime.now(timezone.utc).isoformat().replace("+00:00", "Z"),
        "source": "wharf",
        "projects": projects,
    }


def default_output_path() -> Path:
    base = os.environ.get("APPDATA") or os.path.expanduser("~/.config")
    return Path(base) / "MemPilot" / "external-projects.json"


def default_wharf_home() -> Path:
    return Path(os.environ.get("WHARF_HOME") or (Path.home() / ".wharf"))


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        prog="wharf-projects-export.py",
        description="Export wharf-managed projects to MemPilot's external project manifest (read-only for wharf).",
    )
    parser.add_argument("-o", "--output", help="output JSON path (default: %%APPDATA%%/MemPilot/external-projects.json)")
    parser.add_argument("--stdout", action="store_true", help="print the manifest to stdout instead of writing a file")
    parser.add_argument("--registry", help="path to wharf registry.json (default: ~/.wharf/registry.json)")
    parser.add_argument("--instances", help="path to wharf instances dir (default: ~/.wharf/instances)")
    args = parser.parse_args(argv)

    wharf_home = default_wharf_home()
    registry_path = Path(args.registry) if args.registry else wharf_home / "registry.json"
    instances_dir = Path(args.instances) if args.instances else wharf_home / "instances"

    try:
        manifest = build_manifest(registry_path, instances_dir)
    except Exception as exc:
        print(f"wharf-projects-export: cannot read registry {registry_path}: {exc}", file=sys.stderr)
        return 1

    text = json.dumps(manifest, ensure_ascii=False, indent=2) + "\n"
    if args.stdout:
        sys.stdout.write(text)
        return 0

    out_path = Path(args.output) if args.output else default_output_path()
    try:
        atomic_write_text(out_path, text)
    except OSError as exc:
        print(f"wharf-projects-export: cannot write {out_path}: {exc}", file=sys.stderr)
        return 1
    print(f"exported {len(manifest['projects'])} projects -> {out_path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
