"""Synthetic captures for the offline reader. No connected device or external program."""
import contextlib
import io
import json
import tempfile
import unittest
from pathlib import Path

from judge import gates, report
from phone_judge import main
from tests import samples


class OfflineReport(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.source = self.root / "capture"
        self.source.mkdir()
        self.put("run.json", {"phone": {"model": "fixture", "android": "15"},
                              "scenario": {"name": "idle", "sha256": "a" * 64}})
        self.put("scenario.json", {"steps": [{"step": "mark_window", "name": "idle"}]})
        for i in range(1, 4):
            self.repeat(i)

    def put(self, name, data):
        target = self.source / name
        target.parent.mkdir(parents=True, exist_ok=True)
        if not isinstance(data, str):
            data = json.dumps(data)
        target.write_text(data, encoding="utf-8")

    def repeat(self, i, ms=17, missing=False, **meta):
        path = f"repeat_{i}/"
        self.put(path + "repeat.json", {"index": i})
        self.put(path + "start/battery.txt", samples.BATTERY_SAMSUNG)
        self.put(path + "start/thermal.txt", "Thermal Status: 0\n")
        if missing:
            return
        path += "windows/idle/"
        self.put(path + "meta.json", {"foreground_start": True, "foreground_end": True,
            "dev_start": 1000, "dev_end": 1000 + ms * .16, "wall_ms": ms * 160, **meta})
        # Two ring buffer snapshots overlap in one timestamp. The first is a baseline.
        rows = [f"0 {10**9 + n * ms * 10**6} 0\n" for n in range(161)]
        dumps = "".join("=== sample\n16666666\n" + "".join(piece)
                        for piece in (rows[:1], rows[:81], rows[80:]))
        self.put(path + "sf_dumps.txt", dumps)

    def read(self):
        return report.compute(self.source, gates.load())

    def cli(self, *args):
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            return main([str(a) for a in args])

    def test_idle_without_writing_capture(self):
        result = self.read()
        self.assertEqual(result["verdict"], "PASS")
        self.assertEqual(result["windows"][0]["median"]["p99_ms"], 17)
        self.assertEqual(self.cli("parse", self.source), 0)
        self.assertFalse((self.source / "report.json").exists())

    def test_roundtrip_and_regression(self):
        a, b = self.root / "before", self.root / "after"
        self.assertEqual(self.cli("parse", self.source, "--out", a), 0)
        self.assertEqual(self.cli("parse", self.source, "--out", a), 3)
        self.assertIn("PASS", (a / "report.md").read_text(encoding="utf-8"))
        self.assertEqual(self.cli("compare", a / "report.json", a / "report.json"), 0)
        for i in range(1, 4):
            self.repeat(i, 50)
        self.assertEqual(self.cli("parse", self.source, "--out", b), 1)
        self.assertEqual(self.cli("compare", a / "report.json", b / "report.json"), 1)

    def test_missing_window_cannot_turn_three_of_four_into_pass(self):
        self.repeat(4, missing=True)
        self.assertEqual(self.read()["verdict"], "INCONCLUSIVE")

    def test_crash_overrides_unchanged_frame_medians(self):
        baseline = self.read()
        self.put("repeat_3/repeat.json", {"index": 3, "crash": "synthetic crash"})
        failed = self.read()
        self.assertEqual(failed["verdict"], "FAIL")
        self.assertEqual(report.compare(baseline, failed)[1], 1)

    def test_no_present_times_cannot_be_compared(self):
        for i in range(1, 4):
            self.put(f"repeat_{i}/windows/idle/sf_dumps.txt", "")
        result = self.read()
        self.assertEqual(result["verdict"], "INCONCLUSIVE")
        self.assertEqual(report.compare(result, result)[1], 2)

    def test_missing_log_does_not_confirm_pause(self):
        self.repeat(1, expect_paused=True)
        self.assertEqual(self.read()["verdict"], "INCONCLUSIVE")

    def test_missing_timing_metadata(self):
        self.repeat(1, dev_end=None)
        self.assertEqual(self.read()["verdict"], "INCONCLUSIVE")

    def test_invalid_scenario_does_not_write(self):
        target = self.root / "rejected"
        self.put("scenario.json", {"steps": [{"step": "mark_window", "name": "../bad"}]})
        self.assertEqual(self.cli("parse", self.source, "--out", target), 3)
        self.assertFalse(target.exists())

    def test_missing_run_and_gates_command(self):
        self.assertEqual(self.cli("gates"), 0)
        self.assertEqual(self.cli("parse", self.root), 3)
