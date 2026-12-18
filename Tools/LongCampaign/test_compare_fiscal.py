import contextlib
import csv
from datetime import date
import io
from pathlib import Path
import tempfile
import unittest

from compare_fiscal import main


def fixture(scenario="1619", seed=42, years=2, gain=2):
    origin = date(2000, 1, 1)
    end = origin.replace(year=2000 + years)
    days = (end - origin).days
    lines = [f"WATCH_BEGIN scenario={scenario} seed={seed} history={scenario} start={origin} target={end} "
             f"days={days} tick_h=1 map=fixture provinces=15 dir=D:/folder with spaces"]
    for i in range(years + 1):
        d = origin.replace(year=2000 + i)
        suffix = f"scenario={scenario} date={d} day={(d-origin).days}/{days}"
        lines.append(f"WATCH_SAMPLE {suffix} countries=5 rng={7+i} people=900 gdp=999")
        lines.append(f"WATCH_FISCAL {suffix} seed={seed} landed=4 movement_landed=1 movement_landless=1 "
                     f"other_landless=0 population={100 + 10*i} gdp={10 + i*gain} debt=5 treasury=1 "
                     "arrears=3 arrears_population=60 interest_arrears=2 spending_arrears=2 "
                     "low_stability=1 low_stability_population=10 stability_weighted=0.65 stability_unweighted=0.40")
    lines.append(f"WATCH_PASS scenario={scenario} start={origin} date={end} days={days}/{days}")
    return "\n".join(lines) + "\n"


class FiscalTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(dir=Path(__file__).parent)
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.left = self.write("a.txt", fixture())
        self.right = self.write("b.txt", fixture(gain=4))

    def write(self, name, data):
        file = self.root / name
        file.write_text(data, encoding="utf-8-sig")
        return str(file)

    def invoke(self, *args):
        stdout, stderr = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(stderr):
            code = main(args)
        return code, stdout.getvalue(), stderr.getvalue()

    def test_equal_horizon_metrics_from_fiscal_only(self):
        code, data, error = self.invoke("--a", self.left, "--b", self.right)
        self.assertEqual((code, error), (0, ""))
        rows = list(csv.DictReader(io.StringIO(data)))
        self.assertEqual([r["days"] for r in rows], ["0", "366", "731"])
        end = rows[-1]
        for field, expected in {
            "a_gdp_growth_pct": 40, "b_gdp_growth_pct": 80, "delta_gdp_growth_pp": 40,
            "b_per_person_growth_pct": 50, "a_stability_pop_pct": 65, "a_arrears_pct": 75,
            "a_low_pct": 25, "b_arrears_pop_pct": 50, "a_population_growth_pct": 20,
        }.items():
            self.assertAlmostEqual(float(end[field]), expected)

    def test_group_order_and_seeds(self):
        a2 = self.write("a2.txt", fixture("1854", 7))
        b2 = self.write("b2.txt", fixture("1854", 7))
        a3 = self.write("a3.txt", fixture("1619", 7))
        b3 = self.write("b3.txt", fixture("1619", 7))
        code, data, _ = self.invoke("--a", self.left, a2, a3, "--b", b3, b2, self.right, "--years", "2")
        self.assertEqual(code, 0)
        self.assertEqual([(r["scenario"], r["seed"]) for r in csv.DictReader(io.StringIO(data))],
                         [("1619", "7"), ("1619", "42"), ("1854", "7")])

    def test_differing_durations_need_explicit_common_year(self):
        longer = self.write("other.txt", fixture(years=3))
        args = ["--a", self.left, "--b", longer]
        self.assertNotEqual(self.invoke(*args)[0], 0)
        self.assertNotEqual(self.invoke(*args, "--years", "3")[0], 0)
        self.assertEqual(self.invoke(*args, "--years", "1", "2")[0], 0)

    def test_invalid_logs_rejected_without_output(self):
        lines = fixture().splitlines(keepends=True)
        for label, bad in {
            "no begin": "".join(lines[1:]),
            "missing day 0": "".join(lines[:1] + lines[3:]),
            "missing year": "".join(lines[:3] + lines[5:]),
            "missing fiscal row": "".join(lines[:4] + lines[5:]),
            "duplicate year": "".join(lines[:5] + lines[3:]),
            "truncation": "".join(lines[:-1]),
            "bad pass": fixture().replace("days=731/731", "days=600/731"),
            "recorded fault": fixture() + "WATCH_FAIL some fault\n",
            "different seed": fixture(seed=41),
            "different scenario": fixture("1986"),
            "seed changed in run": fixture().replace("seed=42 landed", "seed=99 landed", 1),
            "different map": fixture().replace("map=fixture", "map=elsewhere"),
            "NaN": fixture().replace("weighted=0.65", "weighted=nan"),
            "bad overlap": fixture().replace("arrears=3 ", "arrears=1 "),
            "concatenation": fixture() + fixture(),
        }.items():
            with self.subTest(case=label):
                out = self.root / "table.csv"
                path = self.write("bad.txt", bad)
                code, data, message = self.invoke("--a", self.left, "--b", path, "--years", "1",
                                                  "--csv", str(out))
                self.assertEqual(code, 2)
                self.assertTrue(message and not data and not out.exists())

    def test_missing_pair_and_duplicates(self):
        path = self.write("extra.txt", fixture("1854", 7))
        for args in [("--a", self.left, path, "--b", self.right), ("--a", self.left),
                     ("--a", self.left, self.left, "--b", self.right), ("--a", self.left, "--b", self.left)]:
            self.assertNotEqual(self.invoke(*args)[0], 0)

    def test_check_and_file_safety(self):
        self.assertEqual(self.invoke("--check", self.left)[0], 0)
        args = ["--a", self.left, "--b", self.right, "--csv"]
        out = self.root / "result.csv"
        self.assertEqual(self.invoke(*args, str(out))[0], 0)
        self.assertEqual(len(out.read_text(encoding="utf-8-sig").splitlines()), 4)
        self.assertNotEqual(self.invoke(*args, self.left)[0], 0)
        self.assertEqual(Path(self.left).read_text(encoding="utf-8-sig"), fixture())


if __name__ == "__main__":
    unittest.main()
