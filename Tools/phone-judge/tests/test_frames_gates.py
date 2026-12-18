import unittest

from judge import frames, gates

G = gates.load()
MS = 1_000_000


def ring(times, upto, size=128):
    """What a dump taken at `upto` would hold."""
    return [t for t in times if t <= upto][-size:]


def sample(frame_list, wall=None, **extra):
    stats = frames.summarise(frame_list, 1000 / 60, sum(frame_list) if wall is None else wall)
    return {"stats": stats, "blockers": [], **extra}


SMOOTH = [16.67] * 1200
SLOW = [16.67] * 1100 + [40.0] * 100
HITCH = [16.67] * 1199 + [84.0]


class Percentiles(unittest.TestCase):
    def test_nearest_rank(self):
        values = list(range(1, 101))
        self.assertEqual([frames.percentile(values, p) for p in (50, 95, 99, 100)], [50, 95, 99, 100])

    def test_never_invents_a_frame(self):
        self.assertIn(frames.percentile([16.7] * 98 + [33.3] * 2, 98), (16.7, 33.3))

    def test_empty_and_single(self):
        self.assertIsNone(frames.percentile([], 99))
        self.assertEqual(frames.percentile([7.0], 99), 7.0)


class Stitching(unittest.TestCase):
    def setUp(self):
        self.times = [i * 16 * MS for i in range(1, 601)]

    def test_overlapping_dumps_give_every_frame_once(self):
        dumps = [ring(self.times, 16 * MS * n) for n in (100, 150, 250, 350, 450, 560, 600)]
        times, breaks = frames.stitch(dumps)
        self.assertEqual(times, self.times)
        self.assertEqual(breaks, set())

    def test_lost_frames_make_a_break_not_a_long_frame(self):
        dumps = [ring(self.times, 16 * MS * 100), ring(self.times, 16 * MS * 400)]
        times, breaks = frames.stitch(dumps)
        self.assertEqual(len(breaks), 1)
        self.assertEqual(max(frames.frame_times(times, breaks)), 16.0)

    def test_freeze_is_a_long_frame_not_a_break(self):
        times = self.times[:100] + [t + 800 * MS for t in self.times[100:]]
        dumps = [ring(times, times[99]), ring(times, times[99] + 400 * MS), ring(times, times[150])]
        joined, breaks = frames.stitch(dumps)
        self.assertEqual(breaks, set())
        self.assertEqual(max(frames.frame_times(joined, breaks)), 816.0)

    def test_window_starts_at_the_baseline(self):
        values = frames.frame_times(self.times, set(), after_ns=self.times[100])
        self.assertEqual(len(values), len(self.times) - 101)

    def test_empty(self):
        self.assertEqual(frames.stitch([]), ([], set()))
        self.assertEqual(frames.stitch([[], [], []]), ([], set()))
        self.assertEqual(frames.frame_times([], set()), [])


class Summary(unittest.TestCase):
    def test_counts(self):
        got = frames.summarise([16.7] * 10 + [34.0, 50.0, 60.0] + [16.7] * 10, 1000 / 60, 500)
        self.assertEqual((got["over_33"], got["over_50"], got["longest_late_run"]), (3, 2, 3))
        self.assertEqual(got["missed"], 1 + 2 + 3)

    def test_uncovered_time_is_visible(self):
        got = frames.summarise([16.67] * 60, 1000 / 60, 3000)
        self.assertAlmostEqual(got["uncovered_ms"], 3000 - 16.67 * 60, places=1)

    def test_empty(self):
        got = frames.summarise([], 16.7, 1000)
        self.assertEqual((got["frames"], got["p99_ms"], got["uncovered_ms"]), (0, None, 1000))

    def test_spread(self):
        self.assertAlmostEqual(frames.spread([10, 11, 12]), 2 / 11)
        self.assertIsNone(frames.spread([10]))


class SampleVerdict(unittest.TestCase):
    def verdict(self, s):
        return gates.judge_sample(s, G)[0]

    def test_known(self):
        self.assertEqual(self.verdict(sample(SMOOTH)), "PASS")
        self.assertEqual(self.verdict(sample(SLOW)), "FAIL")
        self.assertEqual(self.verdict(sample(HITCH)), "FAIL")

    def test_limits_are_the_owners(self):
        # Steady 30 frames a second is the owner's floor, and 60 Hz shows it as 33.33 ms.
        self.assertEqual(self.verdict(sample([16.67] * 900 + [33.33] * 100)), "PASS")
        self.assertEqual(self.verdict(sample([16.67] * 900 + [33.5] * 100)), "FAIL")
        self.assertEqual(self.verdict(sample([16.67] * 999 + [49.9])), "PASS")
        self.assertEqual(self.verdict(sample([16.67] * 999 + [50.0])), "FAIL")

    def test_step_of_the_screen_is_named(self):
        _, reasons = gates.judge_sample(sample([16.67] * 900 + [33.6] * 100), G)
        self.assertIn("вплотную", reasons[0])

    def test_no_frames_is_never_pass(self):
        self.assertEqual(self.verdict({"stats": frames.summarise([], 16.7, 100), "blockers": []}), "INCONCLUSIVE")
        self.assertEqual(self.verdict({}), "INCONCLUSIVE")
        self.assertEqual(self.verdict({"stats": {}, "game_log": {"max_ms": 12.0}}), "INCONCLUSIVE")

    def test_game_log_may_only_fail(self):
        self.assertEqual(self.verdict({"stats": {}, "game_log": {"max_ms": 180.0}}), "FAIL")

    def test_uncovered_tail_is_not_pass(self):
        self.assertEqual(self.verdict(sample(SMOOTH, wall=sum(SMOOTH) + 1500)), "INCONCLUSIVE")

    def test_too_few_frames(self):
        self.assertEqual(self.verdict(sample([16.67] * 50)), "INCONCLUSIVE")

    def test_blocker_beats_numbers(self):
        self.assertEqual(self.verdict({**sample(SLOW), "blockers": ["не та скорость"]}), "INCONCLUSIVE")


class WindowVerdict(unittest.TestCase):
    def verdict(self, *samples):
        return gates.judge_window(list(samples), G)["verdict"]

    def test_three_same(self):
        self.assertEqual(self.verdict(sample(SMOOTH), sample(SMOOTH), sample(SMOOTH)), "PASS")
        self.assertEqual(self.verdict(sample(SLOW), sample(SLOW), sample(SLOW)), "FAIL")

    def test_two_repeats_are_not_enough(self):
        self.assertEqual(self.verdict(sample(SMOOTH), sample(SMOOTH)), "INCONCLUSIVE")
        self.assertEqual(self.verdict(), "INCONCLUSIVE")

    def test_spread_over_fifteen_percent(self):
        got = gates.judge_window([sample([v] * 1000) for v in (16.0, 17.0, 20.0)], G)
        self.assertEqual(got["verdict"], "INCONCLUSIVE")
        self.assertIn("разброс", got["reasons"][0])

    def test_noisy_fail_says_so(self):
        got = gates.judge_window([sample([v] * 1000) for v in (40.0, 60.0, 90.0)], G)
        self.assertEqual(got["verdict"], "INCONCLUSIVE")
        self.assertTrue(any("похоже на FAIL" in r for r in got["reasons"]))

    def test_one_hitch_in_three_is_noise_two_are_fail(self):
        self.assertEqual(self.verdict(sample(SMOOTH), sample(HITCH), sample(SMOOTH)), "INCONCLUSIVE")
        self.assertEqual(self.verdict(sample(HITCH), sample(HITCH), sample(SMOOTH)), "FAIL")

    def test_one_bad_window_among_three_is_not_pass(self):
        self.assertEqual(self.verdict(sample(SMOOTH), sample(SMOOTH), {**sample(SMOOTH), "blockers": ["x"]}),
                         "INCONCLUSIVE")

    def test_all_repeats_frozen_by_the_games_own_log(self):
        frozen = {"stats": {}, "blockers": [], "game_log": {"max_ms": 400.0}}
        self.assertEqual(self.verdict(frozen, frozen, frozen), "FAIL")


class Overall(unittest.TestCase):
    cool = {"start": {"battery": {"temperature_c": 33.0}, "thermal": {"status": 0}}}

    def test_conditions(self):
        self.assertEqual(gates.judge_conditions([self.cool] * 3, G), [])
        hot = {"start": {"battery": {"temperature_c": 40.1}, "thermal": {"status": 0}}}
        throttled = {"start": {"battery": {"temperature_c": 30.0}, "thermal": {"status": 2}}}
        unknown = {"start": {"battery": {}, "thermal": {}}}
        self.assertTrue(gates.judge_conditions([self.cool, hot, self.cool], G))
        self.assertTrue(gates.judge_conditions([self.cool, throttled, self.cool], G))
        self.assertEqual(len(gates.judge_conditions([self.cool, unknown, self.cool], G)), 2)
        self.assertTrue(gates.judge_conditions([self.cool], G))

    def test_battery_exactly_forty_is_allowed(self):
        edge = {"start": {"battery": {"temperature_c": 40.0}, "thermal": {"status": 0}}}
        self.assertEqual(gates.judge_conditions([edge] * 3, G), [])

    def test_order_of_strength(self):
        ok = {"name": "a", "gate": True, "verdict": "PASS", "reasons": []}
        bad = {"name": "b", "gate": True, "verdict": "FAIL", "reasons": ["x"]}
        unsure = {"name": "c", "gate": True, "verdict": "INCONCLUSIVE", "reasons": ["y"]}
        free = {"name": "d", "gate": False, "verdict": "FAIL", "reasons": ["z"]}
        self.assertEqual(gates.overall([], [ok, free], [])[0], "PASS")
        self.assertEqual(gates.overall([], [ok, unsure], [])[0], "INCONCLUSIVE")
        self.assertEqual(gates.overall([], [ok, unsure, bad], [])[0], "FAIL")
        self.assertEqual(gates.overall(["жарко"], [ok, bad], [])[0], "INCONCLUSIVE")
        self.assertEqual(gates.overall(["жарко"], [ok], ["упала"])[0], "FAIL")
        self.assertEqual(gates.overall([], [], [])[0], "INCONCLUSIVE")
        self.assertEqual(gates.overall([], [free], [])[0], "INCONCLUSIVE")


if __name__ == "__main__":
    unittest.main()
