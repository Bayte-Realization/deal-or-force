"""Run with python -B Tools/test_play_quality.py. No attached device needed."""

from pathlib import Path
import json
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile, ZIP_DEFLATED

if __package__:
    from . import play_quality as play
else:
    import play_quality as play


def sample(rss, swap, state="foreground", total=7445852):
    return {"package": "game.test", "state": state, "total_kib": total,
            "rss_anon_kib": rss, "swap_kib": swap}


class BundleTests(unittest.TestCase):
    def test_counts_only_uncompressed_module_dex(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "game.aab"
            with ZipFile(path, "w", ZIP_DEFLATED) as bundle:
                bundle.writestr("base/dex/classes.dex", b"x" * 8000)
                bundle.writestr("base/dex/classes2.dex", b"x" * 9000)
                bundle.writestr("feature/dex/classes.dex", b"x" * 3000)
                bundle.writestr("base/assets/other.dex", b"x" * 9000)
                bundle.writestr("base/lib/arm64-v8a/libdof_kernels.so", b"x" * 9000)
                bundle.writestr("base/assets/game.dll", b"x" * 9000)
            self.assertEqual(play.inspect_bundle(path)["dex_bytes"], 20000)
            with patch.object(play, "DEX_TRIGGER", 20000):
                self.assertFalse(play.inspect_bundle(path)["above_game_dex_threshold"])
            with patch.object(play, "DEX_TRIGGER", 19999):
                self.assertEqual(play.inspect_bundle(path)["minimum_pct_per_available_metric"], 25)
                self.assertIsNone(play.inspect_bundle(path)["optimization_pct"])

    def test_missing_dex_is_unknown(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "game.aab"
            with ZipFile(path, "w") as bundle:
                bundle.writestr("base/assets/fake.dex", b"x")
            with self.assertRaisesRegex(ValueError, "missing or empty"):
                play.inspect_bundle(path)


class MemoryTests(unittest.TestCase):
    def test_tier_boundaries(self):
        for mb, foreground, background in [(3199, None, None), (3200, 2.25, 2),
                                           (4800, 2.75, 2.5), (6800, 3.5, 2.75),
                                           (9216, 4, 3.2), (14336, 5, 3.5), (18432, None, None)]:
            for state, limit in [("foreground", foreground), ("background", background),
                                 ("service", background), ("cached", None)]:
                with self.subTest(mb=mb, state=state):
                    group, = play.summarize([sample(100, 1, state, mb * 1024)])
                    self.assertEqual(group["dynamic_limit_gb"], limit)
                    if limit is None:
                        self.assertIsNone(group["local_p90_over_limit"])

    def test_sums_first_then_groups_before_nearest_rank(self):
        rows = [sample(i, 100 - i) for i in range(9)]
        rows += [sample(999, 1), sample(640376, 440208, "background"),
                 sample(3000000, 1, "foreground", 4096 * 1024), sample(1, 0, "cached")]
        groups = {(g["state"], g["total_memory_tier_lower_mb"]): g for g in play.summarize(rows)}
        self.assertEqual(len(groups), 4)
        front = groups["foreground", 6800]
        self.assertEqual((front["local_p90_kib"], front["peak_kib"]), (100, 1000))
        self.assertTrue(groups["foreground", 3200]["local_p90_over_limit"])
        self.assertEqual(groups["background", 6800]["local_p90_kib"], 1080584)
        self.assertEqual(groups["background", 6800]["bitmap_limit_mb"], 200)
        self.assertEqual(groups["cached", 6800]["bitmap_limit_mb"], 400)
        self.assertIsNone(groups["cached", 6800]["bitmap_usage_mb"])

    def test_no_false_zero(self):
        with self.assertRaisesRegex(ValueError, "VmSwap"):
            play.proc_kib("VmRSS:\t100 kB\nRssAnon:\t0 kB\n", "VmSwap")
        with self.assertRaisesRegex(ValueError, "invalid sample"):
            list(play.summarize([sample(100, -1)]))

    def test_merge_reports(self):
        with tempfile.TemporaryDirectory() as folder:
            target = Path(folder) / "summary.json"
            command = [sys.executable, "-B", play.__file__, "--output", str(target)]
            for state in ("foreground", "background"):
                path = Path(folder) / (state + ".json")
                path.write_text(json.dumps({"samples": [sample(500, 60, state)]}), encoding="utf-8")
                command.extend(["--read", str(path)])
            subprocess.run(command, check=True, capture_output=True)
            report = json.loads(target.read_text(encoding="utf-8"))
            self.assertEqual(len(report["samples"]), 2)
            self.assertEqual({group["state"] for group in report["groups"]}, {"foreground", "background"})
            self.assertNotEqual(subprocess.run(command, capture_output=True).returncode, 0)

    @patch.object(subprocess, "run")
    def test_read_only_device(self, run):
        def replies(pid):
            return [subprocess.CompletedProcess([], 0, reply)
                    for reply in ["42", "MemTotal:\t 7445852 kB", "S22",
                                  "VmRSS:\t1200340 kB\nRssAnon:\t881664 kB\nVmSwap: 212836 kB\n", pid]]
        run.side_effect = replies("42")
        rows = play.sample_device(["adb"], "game.test", "foreground", 1, 0)
        self.assertEqual(next(play.summarize(rows))["local_p90_kib"], 1094500)
        self.assertEqual([call.args[0][2] for call in run.call_args_list],
                         ["pidof", "cat", "getprop", "cat", "pidof"])
        run.side_effect = replies("43")
        with self.assertRaisesRegex(ValueError, "process changed"):
            play.sample_device(["adb"], "game.test", "foreground", 1, 0)
        with self.assertRaisesRegex(ValueError, "invalid Android package"):
            play.sample_device(["adb"], "game.test; whoami", "foreground", 1, 0)


if __name__ == "__main__":
    unittest.main()
