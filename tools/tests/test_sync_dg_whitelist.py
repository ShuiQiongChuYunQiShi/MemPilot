"""Offline tests for tools/sync-dg-whitelist.py (v0.76.0).

Run from the repository root:
    python -m unittest discover -s tools/tests -p "test_sync_dg_whitelist.py"

No real download-guard checkout needed: each test builds a tiny fake whitelist C# file.
"""
import importlib.util
import io
import sys
import tempfile
import unittest
from pathlib import Path

TOOLS_DIR = Path(__file__).resolve().parents[1]
_spec = importlib.util.spec_from_file_location("sync_dg_whitelist", TOOLS_DIR / "sync-dg-whitelist.py")
sync = importlib.util.module_from_spec(_spec)
sys.modules["sync_dg_whitelist"] = sync
_spec.loader.exec_module(sync)

FAKE = '''
public static class VerifiedWhitelist
{
    public const string VerifiedOn = "2026-11-09";
    public const string ReviewDue = "2027-02-08";
    public static IReadOnlyList<SoftwareEntry> Entries { get; } = Build();
    private static List<SoftwareEntry> Build() =>
    [
        new()
        {
            Id = "wechat",
            Names = ["微信", "WeChat", "Weixin"],
            Signers = ["Tencent Technology (Shenzhen) Company Limited"],
            Domains = ["weixin.qq.com"],
            DownloadHosts = ["dldir1.qq.com"],
            Tier = "A",
            VerifiedOn = VerifiedOn,
            ReviewDue = ReviewDue,
        },
        new()
        {
            Id = "7zip",
            Names = ["7-Zip", "7zip"],
            Signers = [],
            Tier = "A",
            VerifiedOn = VerifiedOn,
            ReviewDue = ReviewDue,
        },
        new()
        {
            Id = "netease_music",
            Names = ["网易云音乐", "NetEaseCloudMusic", "CloudMusic"],
            Signers = ["NetEase (Hangzhou) Network Co., Ltd"],
            VerifiedOn = "2026-11-13",
            ReviewDue = "2027-02-12",
        },
    ];
}
'''


class SyncTests(unittest.TestCase):
    def test_parse_keeps_identity_only(self):
        es = sync.parse_whitelist(FAKE)
        self.assertEqual(["wechat", "7zip", "netease_music"], [e["id"] for e in es])
        self.assertEqual(["微信", "WeChat", "Weixin"], es[0]["names"])
        self.assertEqual(["Tencent Technology (Shenzhen) Company Limited"], es[0]["signers"])
        self.assertEqual("2026-11-09", es[0]["verified"])
        self.assertEqual("2027-02-08", es[0]["review"])
        # 第三批带自己的日期
        self.assertEqual("2026-11-13", es[2]["verified"])
        self.assertEqual("2027-02-12", es[2]["review"])
        # 空 Signers 保持空数组
        self.assertEqual([], es[1]["signers"])

    def test_render_contains_only_identity_fields(self):
        out = sync.render_cs(sync.parse_whitelist(FAKE), "note")
        self.assertIn('new DgIdentity("wechat", new[] { "微信", "WeChat", "Weixin" }', out)
        self.assertIn('System.Array.Empty<string>()', out)
        # 域名/下载主机不可出现在生成物里
        self.assertNotIn("weixin.qq.com", out)
        self.assertNotIn("dldir1.qq.com", out)
        self.assertNotIn("DownloadHosts", out)

    def test_main_writes_and_checks(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td) / "dg"
            (root / "src" / "DG.Core").mkdir(parents=True)
            (root / "src" / "DG.Core" / "VerifiedWhitelist.cs").write_text(FAKE, encoding="utf-8")
            out = Path(td) / "out.cs"
            self.assertEqual(0, sync.main(["--dg-root", str(root), "--out", str(out)]))
            self.assertTrue(out.is_file())
            self.assertEqual(0, sync.main(["--dg-root", str(root), "--out", str(out), "--check"]))
            # 修改源后 --check 必须失败
            (root / "src" / "DG.Core" / "VerifiedWhitelist.cs").write_text(FAKE.replace('"7zip"', '"7zip", "7-Zip"'), encoding="utf-8")
            self.assertEqual(1, sync.main(["--dg-root", str(root), "--out", str(out), "--check"]))

    def test_missing_source_returns_1(self):
        with tempfile.TemporaryDirectory() as td:
            self.assertEqual(1, sync.main(["--dg-root", td, "--out", str(Path(td) / "x.cs"), "--check"]))


if __name__ == "__main__":
    unittest.main()
