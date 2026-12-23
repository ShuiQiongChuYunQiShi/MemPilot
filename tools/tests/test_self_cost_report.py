# -*- coding: utf-8 -*-
import importlib.util
import os
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
SPEC = importlib.util.spec_from_file_location(
    "self_cost_report", os.path.join(HERE, "..", "self-cost-report.py"))
mod = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(mod)


class PercentileTests(unittest.TestCase):
    def test_recent_rank(self):
        self.assertIsNone(mod.percentile([], 50))
        self.assertEqual(7, mod.percentile([7], 95))
        self.assertEqual(2, mod.percentile([1, 2, 3, 4], 50))
        self.assertEqual(4, mod.percentile([1, 2, 3, 4], 95))

    def test_summarize_ignores_missing_fields(self):
        rows = [
            {"N": 3, "PrivateMb": 100, "Rss": 10, "EnumMs": 5, "P95": 6, "Fails": 0},
            {"N": 2, "PrivateMb": 300, "Rss": 30, "EnumMs": 15, "P95": 20, "Fails": 1},
            {"N": 1, "PrivateMb": None, "Rss": None},
        ]
        s = mod.summarize(rows)
        self.assertEqual(3, s["samples"])
        self.assertEqual(6, s["ticks"])
        self.assertEqual(100, s["privateMedianMb"])
        self.assertEqual(300, s["privateMaxMb"])
        self.assertEqual(30, s["rssMaxMb"])
        self.assertEqual(5, s["enumMedianMs"])
        self.assertEqual(1, s["fails"])

    def test_summarize_empty(self):
        self.assertIsNone(mod.summarize([]))


if __name__ == "__main__":
    unittest.main()
