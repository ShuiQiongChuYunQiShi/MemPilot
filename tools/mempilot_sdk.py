"""MemPilot lease API Python SDK (v0.94.0, zero dependencies).

A tiny stdlib-only client for the local MemPilot lease API (127.0.0.1 + bearer token):

    from mempilot_sdk import MempilotClient

    client = MempilotClient()            # discovers token/port like the CLI
    print(client.status()["availableGb"])

    with client.lease(gb=12, policy="soft", task_id="train-42") as lease:
        print("achieved", lease["achievedAvailableGb"])

    for event in client.iter_events(after=client.status()["eventsLatestCursor"], follow=True):
        print(event["type"], event.get("leaseId"))

Discovery order (same as `mempilot lease run` / MCP server):
  1. explicit token/port/data_dir arguments
  2. MEMPILOT_LEASE_TOKEN / MEMPILOT_LEASE_PORT env vars
  3. <data_dir>/lease-token.txt and <data_dir>/config.json ("leaseApiPort"/"LeaseApiPort")
  4. data_dir defaults to MEMPILOT_DATA_DIR or %APPDATA%\\MemPilot (Windows) / ~/.mempilot

Errors are typed:
  MempilotError (base; status/code/body)
  MempilotUnavailable (connection refused / 401 / 503)
  MempilotConflict (409: lease_active / queue_timeout / ...)
  MempilotBudgetExceeded (409 lease_budget_exceeded)
  MempilotCursorExpired (410 cursor_expired; resync with events()/no after)
  MempilotNotFound (404 / 410 expired lease)
"""

from __future__ import annotations

import json
import os
import time
import urllib.error
import urllib.parse
import urllib.request
from contextlib import contextmanager
from typing import Any, Iterator


DEFAULT_PORT = 52717


class MempilotError(Exception):
    """Base error for lease API failures."""

    def __init__(self, message: str, status: int = 0, code: str = "", body: Any = None):
        super().__init__(message)
        self.status = status
        self.code = code
        self.body = body


class MempilotUnavailable(MempilotError):
    """MemPilot is not running, the lease API is disabled, or auth failed."""


class MempilotConflict(MempilotError):
    """409 conflict: active lease, queue timeout/cancel, idempotency conflict, ..."""


class MempilotBudgetExceeded(MempilotConflict):
    """409 lease_budget_exceeded: project/app budget would be exceeded."""


class MempilotCursorExpired(MempilotError):
    """410 cursor_expired: call events() without `after` to resync."""

    def __init__(self, message: str, body: Any = None):
        super().__init__(message, status=410, code="cursor_expired", body=body)
        self.earliest_cursor = (body or {}).get("earliestCursor", "") if isinstance(body, dict) else ""
        self.latest_cursor = (body or {}).get("latestCursor", "") if isinstance(body, dict) else ""


class MempilotNotFound(MempilotError):
    """404 not found or 410 lease expired."""


def _default_data_dir() -> str:
    override = os.environ.get("MEMPILOT_DATA_DIR")
    if override:
        return override
    appdata = os.environ.get("APPDATA")
    if appdata:
        return os.path.join(appdata, "MemPilot")
    return os.path.join(os.path.expanduser("~"), ".mempilot")


def read_token(data_dir: str | None = None) -> str:
    env = os.environ.get("MEMPILOT_LEASE_TOKEN")
    if env:
        return env.strip()
    path = os.path.join(data_dir or _default_data_dir(), "lease-token.txt")
    try:
        with open(path, "r", encoding="utf-8") as fh:
            return fh.read().strip()
    except OSError:
        return ""


def read_port(data_dir: str | None = None) -> int:
    env = os.environ.get("MEMPILOT_LEASE_PORT")
    if env:
        try:
            port = int(env)
            if port > 0:
                return port
        except ValueError:
            pass
    path = os.path.join(data_dir or _default_data_dir(), "config.json")
    try:
        with open(path, "r", encoding="utf-8") as fh:
            cfg = json.load(fh)
        for key in ("leaseApiPort", "LeaseApiPort"):
            value = cfg.get(key)
            if isinstance(value, int) and value > 0:
                return value
    except (OSError, ValueError, TypeError):
        pass
    return DEFAULT_PORT


def _explain(result: "ApiResult") -> str:
    code = result.code()
    if result.status == 0:
        return f"Cannot reach MemPilot ({result.error}). Is MemPilot running and the lease API enabled?"
    if result.status == 401:
        return "Unauthorized: the bearer token does not match the lease API token."
    if result.status == 409:
        if code == "lease_budget_exceeded":
            return "Lease budget exceeded for this project/app scope. " + result.text[:300]
        if code == "queue_timeout":
            return "Timed out waiting in the lease queue. " + result.text[:300]
        if code == "queue_cancelled":
            return "The queued lease request was cancelled before it could run."
        if code == "idempotency_conflict":
            return "Idempotency-Key was reused with a different request payload."
        return "A lease is already active. " + result.text[:300]
    if result.status == 410:
        if code == "cursor_expired":
            return "Event cursor expired; call events() without after to resync."
        return "That lease already expired and its suspended processes were restored."
    if result.status == 400 and code == "bad_cursor":
        return "Event cursor is malformed; call events() without after to resync."
    if result.status == 403:
        return "Forbidden. " + result.text[:300]
    if result.status == 404:
        return "Not found: " + result.text[:300]
    if result.status == 429:
        return "Lease queue is full. " + result.text[:300]
    if result.status == 503:
        if code == "sse_busy":
            return "Too many SSE subscribers; retry shortly."
        if code == "events_unavailable":
            return "Event stream is not available in this build."
        return "Capability not available in this build (plan/events)."
    return f"HTTP {result.status}: {result.text[:300]}"


class ApiResult:
    """Raw HTTP result with a parsed JSON body when possible."""

    def __init__(self, status: int, text: str, error: str = ""):
        self.status = status
        self.text = text
        self.error = error
        try:
            self.data: Any = json.loads(text) if text else None
        except ValueError:
            self.data = None

    @property
    def ok(self) -> bool:
        return 200 <= self.status < 300

    def code(self) -> str:
        if isinstance(self.data, dict):
            value = self.data.get("error")
            if isinstance(value, str):
                return value
        return ""

    def raise_for_status(self) -> Any:
        if self.ok:
            return self.data
        message = _explain(self)
        code = self.code()
        if self.status == 409:
            if code == "lease_budget_exceeded":
                raise MempilotBudgetExceeded(message, self.status, code, self.data)
            raise MempilotConflict(message, self.status, code, self.data)
        if self.status == 410 and code == "cursor_expired":
            raise MempilotCursorExpired(message, self.data)
        if self.status in (0, 401, 503):
            raise MempilotUnavailable(message, self.status, code, self.data)
        if self.status in (404, 410):
            raise MempilotNotFound(message, self.status, code, self.data)
        raise MempilotError(message, self.status, code, self.data)


class MempilotClient:
    """Synchronous lease API client (zero dependencies)."""

    def __init__(
        self,
        token: str | None = None,
        port: int | None = None,
        data_dir: str | None = None,
        host: str = "127.0.0.1",
        timeout: float = 15.0,
    ):
        self.host = host
        self.data_dir = data_dir or _default_data_dir()
        self.port = int(port) if port else read_port(self.data_dir)
        self.token = token if token is not None else read_token(self.data_dir)
        self.timeout = timeout
        # Loopback must never go through a system proxy (FlClash etc. toggle on/off).
        self._opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
        self.base_url = f"http://{self.host}:{self.port}"

    # ---- low-level HTTP ----

    def request(
        self,
        method: str,
        path: str,
        body: Any = None,
        timeout: float | None = None,
        extra_headers: dict[str, str] | None = None,
    ) -> ApiResult:
        data = None
        headers = {"Authorization": "Bearer " + self.token}
        if body is not None:
            data = json.dumps(body, ensure_ascii=False).encode("utf-8")
            headers["Content-Type"] = "application/json"
        if extra_headers:
            headers.update(extra_headers)
        req = urllib.request.Request(self.base_url + path, data=data, headers=headers, method=method)
        try:
            with self._opener.open(req, timeout=timeout or self.timeout) as resp:
                return ApiResult(resp.status, resp.read().decode("utf-8"))
        except urllib.error.HTTPError as e:
            text = ""
            try:
                text = e.read().decode("utf-8")
            except Exception:
                pass
            return ApiResult(e.code, text)
        except Exception as e:  # URLError, timeout, connection reset...
            return ApiResult(0, "", str(e))

    def call(self, method: str, path: str, body: Any = None, timeout: float | None = None) -> Any:
        return self.request(method, path, body, timeout).raise_for_status()

    # ---- lease API ----

    def status(self) -> dict:
        return self.call("GET", "/api/status")

    def schema(self) -> dict:
        return self.call("GET", "/api/schema")

    def plan(
        self,
        gb: float,
        policy: str = "soft",
        requester: str = "mempilot-sdk",
        project: str | None = None,
        task_id: str | None = None,
        deny_names: list[str] | None = None,
        requester_pid: int | None = None,
        priority: int | None = None,
        ttl: int | None = None,
    ) -> dict:
        body: dict[str, Any] = {"targetAvailableGb": gb, "policy": policy, "requester": requester}
        if project:
            body["project"] = project
        if task_id:
            body["taskId"] = task_id
        if deny_names:
            body["denyNames"] = list(deny_names)
        if requester_pid is not None:
            body["requesterPid"] = int(requester_pid)
        if priority is not None:
            body["priority"] = int(priority)
        if ttl is not None:
            body["ttlSeconds"] = int(ttl)
        return self.call("POST", "/api/plan", body)

    def acquire(
        self,
        gb: float,
        ttl: int = 3600,
        policy: str = "soft",
        requester: str = "mempilot-sdk",
        project: str | None = None,
        priority: int = 50,
        task_id: str | None = None,
        wait: int = 0,
        plan_id: str | None = None,
        idempotency_key: str | None = None,
        deny_names: list[str] | None = None,
        requester_pid: int | None = None,
        wait_seconds: int | None = None,
    ) -> dict:
        """Acquire a lease. `wait` (alias `wait_seconds`) asks the server to queue up to N seconds."""
        wa = int(wait if wait else (wait_seconds or 0))
        body: dict[str, Any] = {
            "targetAvailableGb": gb,
            "ttlSeconds": int(ttl),
            "policy": policy,
            "requester": requester,
            "priority": int(priority),
        }
        if project:
            body["project"] = project
        if task_id:
            body["taskId"] = task_id
        if wa > 0:
            body["waitSeconds"] = wa
        if plan_id:
            body["planId"] = plan_id
        if idempotency_key:
            body["idempotencyKey"] = idempotency_key
        if deny_names:
            body["denyNames"] = list(deny_names)
        if requester_pid is not None:
            body["requesterPid"] = int(requester_pid)
        timeout = max(self.timeout, wa + 75) if wa > 0 else self.timeout
        return self.call("POST", "/api/lease", body, timeout=timeout)

    def renew(self, lease_id: str, ttl: int = 3600) -> dict:
        return self.call(
            "POST",
            "/api/lease/" + urllib.parse.quote(lease_id, safe="") + "/renew",
            {"ttlSeconds": int(ttl)},
        )

    def release(self, lease_id: str) -> dict:
        return self.call("DELETE", "/api/lease/" + urllib.parse.quote(lease_id, safe=""))

    def leases(self) -> list:
        data = self.call("GET", "/api/leases")
        return data if isinstance(data, list) else []

    def queue(self) -> dict:
        return self.call("GET", "/api/queue")

    def cancel(self, queue_id: str) -> dict:
        return self.call("DELETE", "/api/queue/" + urllib.parse.quote(queue_id, safe=""))

    def evidence(self, lease_id: str) -> dict:
        return self.call("GET", "/api/lease/" + urllib.parse.quote(lease_id, safe="") + "/evidence")

    def ledger(self, limit: int = 100) -> dict:
        return self.call("GET", f"/api/leases/ledger?limit={int(limit)}")

    # ---- events ----

    def events(
        self,
        after: str | None = None,
        limit: int = 100,
        types: list[str] | None = None,
        wait: int = 0,
    ) -> dict:
        parts = [f"limit={int(limit)}"]
        if after:
            parts.append("after=" + urllib.parse.quote(after, safe=""))
        if types:
            parts.append("types=" + urllib.parse.quote(",".join(types), safe=""))
        w = max(0, min(int(wait), 30))
        if w > 0:
            parts.append(f"waitSeconds={w}")
        timeout = max(self.timeout, w + 20) if w > 0 else self.timeout
        return self.call("GET", "/api/events?" + "&".join(parts), timeout=timeout)

    def iter_events(
        self,
        after: str | None = None,
        types: list[str] | None = None,
        wait: int = 30,
        follow: bool = True,
    ) -> Iterator[dict]:
        """Yield events in order using cursor long-polling.

        With follow=False: fetch one batch (latest events if `after` is None) and stop.
        With follow=True: keep long-polling (wait up to 30s per call) until the caller breaks.
        """
        cursor = after
        while True:
            resp = self.events(after=cursor, types=types, wait=wait if follow else 0)
            events = resp.get("events") or []
            for ev in events:
                yield ev
            cursor = resp.get("cursor") or cursor
            if not follow:
                return

    def iter_sse(
        self,
        after: str | None = None,
        types: list[str] | None = None,
        idle_timeout: float = 45.0,
    ) -> Iterator[dict]:
        """Yield events from the SSE endpoint (/api/events/stream).

        Server sends heartbeats every 15s; idle_timeout (default 45s) treats a silent
        connection as dead. Reconnect externally with the last event's cursor in `after`.
        """
        parts = []
        if after:
            parts.append("after=" + urllib.parse.quote(after, safe=""))
        if types:
            parts.append("types=" + urllib.parse.quote(",".join(types), safe=""))
        path = "/api/events/stream" + ("?" + "&".join(parts) if parts else "")
        req = urllib.request.Request(
            self.base_url + path,
            headers={"Authorization": "Bearer " + self.token, "Accept": "text/event-stream"},
            method="GET",
        )
        try:
            resp = self._opener.open(req, timeout=idle_timeout)
        except urllib.error.HTTPError as e:
            text = ""
            try:
                text = e.read().decode("utf-8")
            except Exception:
                pass
            ApiResult(e.code, text).raise_for_status()
            return
        except Exception as e:
            ApiResult(0, "", str(e)).raise_for_status()
            return
        with resp:
            data_lines: list[str] = []
            try:
                while True:
                    raw = resp.readline()
                    if not raw:
                        break
                    line = raw.decode("utf-8", errors="replace").rstrip("\r\n")
                    if line == "":
                        if data_lines:
                            payload = "\n".join(data_lines)
                            data_lines = []
                            try:
                                yield json.loads(payload)
                            except ValueError:
                                yield {"raw": payload}
                        continue
                    if line.startswith(":") or line.startswith("retry:"):
                        continue  # heartbeat/comment
                    if line.startswith("data:"):
                        data_lines.append(line[5:].lstrip())
                    # id:/event: lines: the JSON payload already carries cursor/type.
            except TimeoutError:
                return
            except OSError:
                return

    # ---- convenience ----

    @contextmanager
    def lease(
        self,
        gb: float,
        ttl: int = 3600,
        policy: str = "soft",
        requester: str = "mempilot-sdk",
        project: str | None = None,
        priority: int = 50,
        task_id: str | None = None,
        wait: int = 0,
        deny_names: list[str] | None = None,
        requester_pid: int | None = None,
        plan_first: bool = True,
    ) -> Iterator[dict]:
        """Context manager: best-effort plan -> acquire -> yield lease -> release.

        Release runs in every path (including exceptions); a release failure is raised
        only when the wrapped block did not already raise.
        """
        plan_id = None
        if plan_first:
            try:
                plan = self.plan(
                    gb=gb,
                    policy=policy,
                    requester=requester,
                    project=project,
                    task_id=task_id,
                    deny_names=deny_names,
                    requester_pid=requester_pid,
                    priority=priority,
                    ttl=ttl,
                )
                plan_id = plan.get("planId")
            except MempilotError:
                plan_id = None
        lease = self.acquire(
            gb=gb,
            ttl=ttl,
            policy=policy,
            requester=requester,
            project=project,
            priority=priority,
            task_id=task_id,
            wait=wait,
            plan_id=plan_id,
            deny_names=deny_names,
            requester_pid=requester_pid,
        )
        lease_id = lease.get("id")
        try:
            yield lease
        except BaseException:
            if lease_id:
                try:
                    self.release(lease_id)
                except Exception:
                    pass
            raise
        if lease_id:
            self.release(lease_id)


__all__ = [
    "DEFAULT_PORT",
    "MempilotClient",
    "MempilotError",
    "MempilotUnavailable",
    "MempilotConflict",
    "MempilotBudgetExceeded",
    "MempilotCursorExpired",
    "MempilotNotFound",
    "read_token",
    "read_port",
]
