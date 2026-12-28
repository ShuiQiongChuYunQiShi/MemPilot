"""Offline tests for tools/wharf-projects-export.py (v0.71.0).

Run from the repository root:
    python -m unittest discover -s tools/tests -p "test_wharf_projects_export.py"

No real ~/.wharf access: every test builds a temporary registry/manifest/instances tree.
"""
import importlib.util
import io
import json
import sys
import tempfile
import unittest
from contextlib import redirect_stdout
from pathlib import Path

TOOLS_DIR = Path(__file__).resolve().parents[1]
_spec = importlib.util.spec_from_file_location("wharf_projects_export", TOOLS_DIR / "wharf-projects-export.py")
export = importlib.util.module_from_spec(_spec)
sys.modules["wharf_projects_export"] = export
_spec.loader.exec_module(export)


class ExportTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.root = Path(self._tmp.name)
        self.wharf = self.root / "wharf"
        self.instances = self.wharf / "instances"
        self.instances.mkdir(parents=True)
        self.proj_a = self.root / "proj-a"
        self.proj_b = self.root / "proj-b"
        self.proj_a.mkdir()
        self.proj_b.mkdir()

        (self.proj_a / "wharf.project.json").write_text(json.dumps({
            "schema": 1, "id": "alpha", "kind": "service", "label": "Alpha 服务",
            "resources": {"memBudgetMb": 512, "gpu": {"required": True, "vramMb": 2048},
                          "lease": {"mode": "default", "priority": 70, "serviceAttach": True}},
            "ports": {"declared": [7801, {"port": 8090, "host": "remote", "note": "remote"}, {"port": 8091}]},
            "units": [{"id": "server"}, {"id": "idle-unit"}],
        }), encoding="utf-8-sig")
        (self.proj_b / "wharf.project.json").write_text(json.dumps({
            "schema": 1, "id": "beta", "kind": "job", "label": "beta",
            "resources": {"memBudgetMb": 128, "gpu": None},
            "ports": {"declared": [{"port": 7000, "host": "remote"}]},
        }), encoding="utf-8")
        # instance for alpha's server unit: root pid + child pid
        (self.instances / "alpha-server.json").write_text(json.dumps({
            "project": "alpha", "server": "server",
            "pid": 4242, "processStartTime": 1797754041632,
            "childPid": 4243, "childStartTime": 1797754042632,
            "children": [{"pid": 4243, "startTime": 1797754042632}, {"pid": 4244, "startTime": 1797754043632}],
        }), encoding="utf-8")
        # navigator-like instance with no manifest units
        self.proj_c = self.root / "proj-c"
        self.proj_c.mkdir()
        (self.instances / "gamma-nav.json").write_text(json.dumps({
            "project": "gamma", "server": "nav", "pid": 5151, "processStartTime": 1797754041632,
        }), encoding="utf-8")

        self.registry = self.wharf / "registry.json"
        self.registry.write_text(json.dumps({
            "schema": 1,
            "projects": {
                "alpha": {"root": str(self.proj_a), "manifest": "wharf.project.json", "enabled": True},
                "beta": {"root": str(self.proj_b), "manifest": "wharf.project.json", "enabled": True},
                "gamma": {"root": str(self.proj_c), "manifest": "wharf.project.json", "enabled": True},
                "disabled": {"root": str(self.proj_b), "manifest": "wharf.project.json", "enabled": False},
            },
        }), encoding="utf-8")

    def tearDown(self):
        self._tmp.cleanup()

    def _manifest(self):
        return export.build_manifest(self.registry, self.instances)

    def test_schema_header_and_project_order(self):
        m = self._manifest()
        self.assertEqual(1, m["schemaVersion"])
        self.assertEqual("wharf", m["source"])
        self.assertTrue(m["generatedAt"].endswith("Z"))
        self.assertEqual(["alpha", "beta", "gamma"], [p["id"] for p in m["projects"]])

    def test_budgets_ports_and_remote_filtering(self):
        m = self._manifest()
        alpha = m["projects"][0]
        self.assertEqual("Alpha 服务", alpha["name"])
        self.assertEqual("service", alpha["kind"])
        self.assertEqual(512, alpha["memoryBudgetMb"])
        self.assertEqual(2048, alpha["vramBudgetMb"])
        self.assertEqual([7801, 8091], alpha["ports"])   # int + dict local; remote 8090 dropped

        beta = m["projects"][1]
        self.assertIsNone(beta["vramBudgetMb"])
        self.assertEqual([], beta["ports"])               # only remote declared
        self.assertIsNone(beta["priority"])
        self.assertFalse(beta["serviceAttach"])

        self.assertEqual(70, alpha["priority"])
        self.assertTrue(alpha["serviceAttach"])

    def test_units_merge_manifest_and_instances(self):
        m = self._manifest()
        alpha = m["projects"][0]
        units = {u["id"]: u["pids"] for u in alpha["units"]}
        self.assertEqual({"server", "idle-unit"}, set(units))
        pids = {p["pid"]: p.get("startTime") for p in units["server"]}
        self.assertEqual({4242, 4243, 4244}, set(pids))   # deduped childPid/children
        self.assertEqual([], units["idle-unit"])          # declared unit without a live instance
        self.assertTrue(pids[4242].startswith("2026-"))

    def test_instance_without_manifest_units_is_still_exported(self):
        m = self._manifest()
        gamma = next(p for p in m["projects"] if p["id"] == "gamma")
        self.assertEqual(1, len(gamma["units"]))
        self.assertEqual("nav", gamma["units"][0]["id"])
        self.assertEqual([5151], [p["pid"] for p in gamma["units"][0]["pids"]])
        self.assertIsNone(gamma["memoryBudgetMb"])

    def test_cli_writes_file_and_stdout_mode(self):
        out = self.root / "out" / "external-projects.json"
        rc = export.main(["-o", str(out), "--registry", str(self.registry), "--instances", str(self.instances)])
        self.assertEqual(0, rc)
        data = json.loads(out.read_text(encoding="utf-8"))
        self.assertEqual(3, len(data["projects"]))

        buf = io.StringIO()
        with redirect_stdout(buf):
            rc2 = export.main(["--stdout", "--registry", str(self.registry), "--instances", str(self.instances)])
        self.assertEqual(0, rc2)
        self.assertEqual(3, len(json.loads(buf.getvalue())["projects"]))

    def test_cli_missing_registry_returns_1(self):
        buf = io.StringIO()
        with redirect_stdout(buf):
            rc = export.main(["--stdout", "--registry", str(self.root / "missing.json"),
                              "--instances", str(self.instances)])
        self.assertEqual(1, rc)

    def test_cli_atomic_write_replaces_existing_without_leftover_temp(self):
        out = self.root / "out" / "external-projects.json"
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text('{"old": true}', encoding="utf-8")

        rc = export.main(["-o", str(out), "--registry", str(self.registry), "--instances", str(self.instances)])
        self.assertEqual(0, rc)
        data = json.loads(out.read_text(encoding="utf-8"))
        self.assertEqual(3, len(data["projects"]))
        self.assertEqual([], list(out.parent.glob("*.tmp")))

    def test_cli_atomic_write_failure_keeps_existing_file_and_cleans_temp(self):
        out = self.root / "out" / "external-projects.json"
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text("OLD", encoding="utf-8")

        original = export.os.replace

        def boom(src, dst):
            raise OSError("disk full")

        export.os.replace = boom
        try:
            buf = io.StringIO()
            with redirect_stdout(buf):
                rc = export.main(["-o", str(out), "--registry", str(self.registry),
                                  "--instances", str(self.instances)])
        finally:
            export.os.replace = original

        self.assertEqual(1, rc)
        self.assertEqual("OLD", out.read_text(encoding="utf-8"))
        self.assertEqual([], list(out.parent.glob("*.tmp")))


if __name__ == "__main__":
    unittest.main()
