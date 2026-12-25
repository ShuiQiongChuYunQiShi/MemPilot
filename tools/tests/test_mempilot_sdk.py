"""Offline tests for tools/mempilot_sdk.py (v0.94.0).

Run from the repository root:
    python -m unittest discover -s tools/tests -p "test_mempilot_sdk.py"

Starts a local standard-library mock HTTP server on 127.0.0.1 (ephemeral port);
no real MemPilot, no real lease/process actions.
"""
import json
import sys
import tempfile
import threading
import unittest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

TOOLS_DIR = Path(__file__).resolve().parents[1]
if str(TOOLS_DIR) not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR))

from mempilot_sdk import (  # noqa: E402
    MempilotBudgetExceeded,
    MempilotClient,
    MempilotConflict,
    MempilotCursorExpired,
    read_port,
    read_token,
)

TOKEN = "test-token-123"


class MockState:
    def __init__(self):
        self.calls = []
        self.events_cursor = "evt-000000000002"
        self.released = []


def make_handler(state: MockState):
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, fmt, *args):  # silence test output
            pass

        def _json(self, status, payload):
            body = json.dumps(payload).encode("utf-8")
            self.send_response(status)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def _body(self):
            n = int(self.headers.get("Content-Length") or 0)
            raw = self.rfile.read(n) if n else b""
            try:
                return json.loads(raw.decode("utf-8")) if raw else None
            except ValueError:
                return None

        def _authed(self):
            return self.headers.get("Authorization") == "Bearer " + TOKEN

        def do_GET(self):
            state.calls.append(("GET", self.path, None, self.headers.get("Authorization")))
            if not self._authed():
                return self._json(401, {"error": "unauthorized"})
            if self.path == "/api/status":
                return self._json(200, {
                    "version": "0.94.0", "availableGb": 10.5, "totalGb": 32.0,
                    "leaseActive": False, "leases": [],
                    "eventsLatestCursor": state.events_cursor,
                    "schemaVersion": 1,
                })
            if self.path.startswith("/api/events/stream"):
                self.send_response(200)
                self.send_header("Content-Type", "text/event-stream; charset=utf-8")
                self.end_headers()
                for ev in (
                    {"seq": 1, "cursor": "evt-000000000001", "type": "lease.started", "leaseId": "L1"},
                    {"seq": 2, "cursor": "evt-000000000002", "type": "lease.released", "leaseId": "L1"},
                ):
                    self.wfile.write(f"id: {ev['cursor']}\nevent: {ev['type']}\ndata: {json.dumps(ev)}\n\n".encode())
                self.wfile.write(b": ping\n\n")
                self.wfile.flush()
                return
            if self.path.startswith("/api/events"):
                query = self.path.split("?", 1)[1] if "?" in self.path else ""
                after = ""
                for part in query.split("&"):
                    if part.startswith("after="):
                        after = part[6:]
                if after == "evt-000000000001":
                    return self._json(200, {
                        "schemaVersion": 1, "cursor": "evt-000000000002",
                        "latestCursor": "evt-000000000002", "earliestCursor": "evt-000000000001",
                        "events": [{"seq": 2, "cursor": "evt-000000000002", "type": "lease.released", "leaseId": "L1"}],
                    })
                if after == "evt-000000000000":
                    return self._json(410, {"error": "cursor_expired", "earliestCursor": "evt-000000000001",
                                            "latestCursor": "evt-000000000002"})
                return self._json(200, {
                    "schemaVersion": 1, "cursor": "evt-000000000002",
                    "latestCursor": "evt-000000000002", "earliestCursor": "evt-000000000001",
                    "events": [
                        {"seq": 1, "cursor": "evt-000000000001", "type": "lease.started", "leaseId": "L1"},
                        {"seq": 2, "cursor": "evt-000000000002", "type": "lease.released", "leaseId": "L1"},
                    ],
                })
            if self.path.startswith("/api/queue"):
                return self._json(200, {"entries": [], "holder": None, "yieldSuggestions": [], "recent": []})
            if self.path.startswith("/api/leases/ledger"):
                return self._json(200, {"schemaVersion": 1, "total": 0, "entries": []})
            return self._json(404, {"error": "not_found"})

        def do_POST(self):
            body = self._body()
            state.calls.append(("POST", self.path, body, self.headers.get("Authorization")))
            if not self._authed():
                return self._json(401, {"error": "unauthorized"})
            if self.path == "/api/plan":
                return self._json(200, {"planId": "plan12345678", "feasible": True,
                                        "projectedAvailableGb": 9.0, "shortfallGb": 0,
                                        "wouldSuspend": [], "excluded": {"total": 0}})
            if self.path == "/api/lease":
                if body and body.get("targetAvailableGb", 0) >= 20:
                    return self._json(409, {"error": "lease_budget_exceeded",
                                            "detail": "lease target exceeds configured project/app budget",
                                            "scopes": [], "retryAfterSeconds": 5})
                return self._json(200, {
                    "id": "L1", "state": "active", "policy": body.get("policy", "soft"),
                    "targetAvailableGb": body.get("targetAvailableGb"), "achievedAvailableGb": 8.0,
                    "shortfallGb": 0.0, "planId": body.get("planId"), "taskId": body.get("taskId"),
                    "suspended": [], "verdict": "active",
                })
            if self.path.endswith("/renew"):
                return self._json(200, {"id": "L1", "state": "active", "renewCount": 1,
                                        "expiresUtc": "2026-12-26T00:00:00Z"})
            return self._json(404, {"error": "not_found"})

        def do_DELETE(self):
            state.calls.append(("DELETE", self.path, None, self.headers.get("Authorization")))
            if not self._authed():
                return self._json(401, {"error": "unauthorized"})
            if self.path == "/api/lease/L1":
                state.released.append("L1")
                return self._json(200, {"id": "L1", "state": "released", "verdict": "verified", "suspended": []})
            if self.path.startswith("/api/queue/"):
                return self._json(200, {"id": self.path.rsplit("/", 1)[-1], "state": "cancelled"})
            return self._json(404, {"error": "not_found"})

    return Handler


class MempilotSdkTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.state = MockState()
        cls.server = ThreadingHTTPServer(("127.0.0.1", 0), make_handler(cls.state))
        cls.port = cls.server.server_address[1]
        cls.thread = threading.Thread(target=cls.server.serve_forever, daemon=True)
        cls.thread.start()

    @classmethod
    def tearDownClass(cls):
        cls.server.shutdown()
        cls.server.server_close()

    def setUp(self):
        self.state.calls.clear()
        self.state.released.clear()

    def client(self):
        return MempilotClient(token=TOKEN, port=self.port)

    def test_status_and_auth_header(self):
        status = self.client().status()
        self.assertEqual(status["version"], "0.94.0")
        self.assertEqual(status["availableGb"], 10.5)
        method, path, _, auth = self.state.calls[-1]
        self.assertEqual((method, path, auth), ("GET", "/api/status", "Bearer " + TOKEN))

    def test_plan_and_acquire_forward_task_id_and_plan_id(self):
        c = self.client()
        plan = c.plan(gb=8, project="demo", task_id="train-42")
        self.assertEqual(plan["planId"], "plan12345678")
        lease = c.acquire(gb=8, plan_id=plan["planId"], task_id="train-42", project="demo")
        self.assertEqual(lease["id"], "L1")
        self.assertEqual(lease["planId"], "plan12345678")
        body = [call for call in self.state.calls if call[1] == "/api/lease"][0][2]
        self.assertEqual(body["taskId"], "train-42")
        self.assertEqual(body["planId"], "plan12345678")

    def test_budget_exceeded_is_typed_conflict(self):
        with self.assertRaises(MempilotBudgetExceeded) as ctx:
            self.client().acquire(gb=24)
        self.assertEqual(ctx.exception.status, 409)
        self.assertEqual(ctx.exception.code, "lease_budget_exceeded")
        self.assertIsInstance(ctx.exception, MempilotConflict)

    def test_lease_context_manager_releases_on_success_and_error(self):
        c = self.client()
        with c.lease(gb=8, requester="sdk-test") as lease:
            self.assertEqual(lease["id"], "L1")
            self.assertEqual(self.state.released, [])
            # best-effort plan happened before acquire
            self.assertIn(("POST", "/api/plan"), [(m, p) for m, p, _, _ in self.state.calls])
        self.assertEqual(self.state.released, ["L1"])

        self.state.released.clear()
        with self.assertRaises(RuntimeError):
            with c.lease(gb=8, plan_first=False, requester="sdk-test"):
                raise RuntimeError("job failed")
        self.assertEqual(self.state.released, ["L1"])

    def test_events_cursor_and_expired_cursor(self):
        c = self.client()
        resp = c.events(after="evt-000000000001")
        self.assertEqual(resp["cursor"], "evt-000000000002")
        self.assertEqual([e["type"] for e in resp["events"]], ["lease.released"])
        with self.assertRaises(MempilotCursorExpired) as ctx:
            c.events(after="evt-000000000000")
        self.assertEqual(ctx.exception.latest_cursor, "evt-000000000002")
        batch = list(c.iter_events(follow=False))
        self.assertEqual([e["type"] for e in batch], ["lease.started", "lease.released"])

    def test_sse_stream_yields_events(self):
        events = list(self.client().iter_sse())
        self.assertEqual([e["type"] for e in events], ["lease.started", "lease.released"])
        self.assertEqual(events[1]["cursor"], "evt-000000000002")

    def test_read_token_and_port_from_data_dir(self):
        with tempfile.TemporaryDirectory() as d:
            Path(d, "lease-token.txt").write_text("tok-from-disk\n", encoding="utf-8")
            Path(d, "config.json").write_text(json.dumps({"leaseApiPort": 53001}), encoding="utf-8")
            self.assertEqual(read_token(d), "tok-from-disk")
            self.assertEqual(read_port(d), 53001)


if __name__ == "__main__":
    unittest.main()
