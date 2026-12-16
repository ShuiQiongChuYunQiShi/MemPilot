"""Offline tests for tools/lease-demo.py (v0.69.0 / A05).

Run from the repository root:
    python -m unittest discover -s tools/tests -p "test_lease_demo.py"

No real HTTP, no real stress allocation, no real sleep: token/port/API/sleep/
allocation are all replaced with standard-library stubs.
"""
import io
import os
import sys
import unittest
from contextlib import redirect_stderr, redirect_stdout
from pathlib import Path
from unittest import mock

TOOLS_DIR = Path(__file__).resolve().parents[1]
if str(TOOLS_DIR) not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR))

import importlib.util  # noqa: E402

# The script file is named lease-demo.py (hyphen), so load it by path.
_spec = importlib.util.spec_from_file_location("lease_demo", TOOLS_DIR / "lease-demo.py")
lease_demo = importlib.util.module_from_spec(_spec)
sys.modules["lease_demo"] = lease_demo
_spec.loader.exec_module(lease_demo)


class StubApi:
    def __init__(self, lease=None, release=None, release_exc=None, acquire_status=200):
        self.calls = []
        self.lease_body = None
        self._lease = lease
        self._release = release
        self._release_exc = release_exc
        self._acquire_status = acquire_status

    def call(self, method, path, body=None):
        self.calls.append((method, path, body))
        if method == "GET" and path == "/api/status":
            return 200, {"version": "test", "availableGb": 8, "totalGb": 16, "commitFreePct": 50}
        if method == "POST" and path == "/api/lease":
            self.lease_body = body
            if self._acquire_status != 200:
                return self._acquire_status, {"error": "lease_active", "holder": {"requester": "other"}}
            return 200, self._lease
        if method == "DELETE" and path.startswith("/api/lease/"):
            if self._release_exc is not None:
                raise self._release_exc
            if isinstance(self._release, tuple):
                return self._release
            return 200, (self._release or {"state": "released", "suspended": []})
        return 404, {}


def lease_body(policy="soft", achieved=3.9, target=4.0, suspended=None):
    return {
        "id": "L1",
        "policy": policy,
        "achievedAvailableGb": achieved,
        "shortfallGb": max(0.0, target - achieved),
        "details": "trimmed 3",
        "suspended": suspended or [],
    }


def release_body(suspended=None, restored=True, state="released"):
    susp = suspended or []
    return {
        "state": state,
        "suspended": [dict(p, restored=(True if restored else False)) for p in susp],
    }


class LeaseDemoTests(unittest.TestCase):
    def run_main(self, argv, stub, allocate=None, token="tok"):
        out, err = io.StringIO(), io.StringIO()
        patches = [
            mock.patch.object(lease_demo, "Api", lambda base, tok: stub),
            mock.patch.object(lease_demo, "load_token", return_value=token),
            mock.patch.object(lease_demo, "load_port", return_value=12345),
            mock.patch.object(lease_demo.time, "sleep", return_value=None),
        ]
        if allocate is not None:
            patches.append(mock.patch.object(lease_demo, "allocate_memory", allocate))
        for p in patches:
            p.start()
        try:
            with redirect_stdout(out), redirect_stderr(err):
                code = lease_demo.main(argv)
        finally:
            for p in reversed(patches):
                p.stop()
        return code, out.getvalue(), err.getvalue()

    def test_normal_soft_run_returns_zero_and_releases_once(self):
        stub = StubApi(lease=lease_body(), release=release_body())
        code, out, err = self.run_main(["--gb", "4"], stub)

        self.assertEqual(lease_demo.EXIT_OK, code)
        deletes = [c for c in stub.calls if c[0] == "DELETE"]
        self.assertEqual(1, len(deletes))
        self.assertEqual("/api/lease/L1", deletes[0][1])
        self.assertEqual(os.getpid(), stub.lease_body["requesterPid"])
        self.assertEqual(4.0, stub.lease_body["targetAvailableGb"])
        self.assertIn("目标 4.0 GB", out)
        self.assertIn("任务=ok · 清理=ok", out)
        self.assertNotIn("业务失败", err)
        self.assertNotIn("清理失败", err)

    def test_allocation_memory_error_still_releases_and_returns_nonzero(self):
        stub = StubApi(lease=lease_body(achieved=3.0), release=release_body())

        def boom(*_a, **_k):
            raise MemoryError

        code, out, err = self.run_main(["--gb", "4", "--stress"], stub, allocate=boom)

        self.assertEqual(lease_demo.EXIT_BUSINESS, code)
        self.assertEqual(1, len([c for c in stub.calls if c[0] == "DELETE"]))
        self.assertIn("业务失败", err)
        self.assertIn("MemoryError", err)
        self.assertIn("任务=failed · 清理=ok", out)
        self.assertNotIn("清理失败", err)

    def test_release_failure_returns_cleanup_code(self):
        stub = StubApi(lease=lease_body(), release=(500, {"error": "boom"}))
        code, out, err = self.run_main(["--gb", "4"], stub)

        self.assertEqual(lease_demo.EXIT_CLEANUP, code)
        self.assertIn("清理失败", err)
        self.assertIn("归还失败", err)
        self.assertIn("任务=ok · 清理=failed", out)

    def test_restore_incomplete_returns_nonzero(self):
        suspended = [{"pid": 11, "restored": True}, {"pid": 12, "restored": True}]
        stub = StubApi(
            lease=lease_body(policy="hard", suspended=suspended),
            release=(200, {"state": "released", "suspended": [
                {"pid": 11, "restored": True}, {"pid": 12, "restored": False}]}),
        )
        code, out, err = self.run_main(["--gb", "4", "--policy", "hard"], stub)

        self.assertEqual(lease_demo.EXIT_CLEANUP, code)
        self.assertIn("恢复不完整", err)
        self.assertIn("清理失败", err)
        self.assertIn("任务=ok · 清理=failed", out)

    def test_allocation_failure_and_cleanup_failure_both_preserved(self):
        stub = StubApi(lease=lease_body(), release=(0, {"error": "unreachable"}))

        def boom(*_a, **_k):
            raise MemoryError

        code, out, err = self.run_main(["--gb", "4", "--stress"], stub, allocate=boom)

        self.assertEqual(lease_demo.EXIT_BOTH, code)
        self.assertIn("业务失败", err)
        self.assertIn("清理失败", err)
        self.assertIn("任务=failed · 清理=failed", out)
        self.assertEqual(1, len([c for c in stub.calls if c[0] == "DELETE"]))

    def test_self_suspension_is_reported_and_still_releases(self):
        suspended = [{"pid": os.getpid(), "restored": True}]
        stub = StubApi(
            lease=lease_body(policy="hard", suspended=suspended),
            release=release_body(suspended=suspended, restored=True),
        )
        code, out, err = self.run_main(["--gb", "4", "--policy", "hard"], stub)

        self.assertEqual(lease_demo.EXIT_SAFETY, code)
        self.assertIn("缺陷", err)
        self.assertEqual(1, len([c for c in stub.calls if c[0] == "DELETE"]))

    def test_missing_token_returns_usage_code_without_calls(self):
        stub = StubApi(lease=lease_body(), release=release_body())
        code, out, err = self.run_main(["--gb", "4"], stub, token="")

        self.assertEqual(lease_demo.EXIT_USAGE, code)
        self.assertEqual([], stub.calls)
        self.assertIn("令牌", err)

    def test_acquire_conflict_returns_api_code_without_delete(self):
        stub = StubApi(lease=lease_body(), acquire_status=409)
        code, out, err = self.run_main(["--gb", "4"], stub)

        self.assertEqual(lease_demo.EXIT_API, code)
        self.assertEqual([], [c for c in stub.calls if c[0] == "DELETE"])
        self.assertIn("已有活跃租约", err)


if __name__ == "__main__":
    unittest.main()
