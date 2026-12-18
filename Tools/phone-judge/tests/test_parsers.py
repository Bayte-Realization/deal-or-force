import unittest

from judge import parsers as px
from tests import samples as s


class SurfaceFlinger(unittest.TestCase):
    def test_latency_keeps_only_shown_frames(self):
        got = px.parse_sf_latency(s.SF_LATENCY)
        self.assertEqual(got.refresh_ns, 16666666)
        self.assertEqual(got.present_ns, [1016000000, 1032700000, 1066000000])
        self.assertEqual((got.pending, got.empty_rows, got.bad_rows), (1, 1, 0))

    def test_latency_without_layer_is_no_frames(self):
        self.assertEqual(px.parse_sf_latency(s.SF_LATENCY_NO_LAYER).present_ns, [])

    def test_latency_vendor_zero_period(self):
        self.assertIsNone(px.parse_sf_latency("0\n").refresh_ns)

    def test_latency_truncated_row_is_counted_not_guessed(self):
        got = px.parse_sf_latency("16666666\n1 2\n10 20 30\nrubbish here\n")
        self.assertEqual(got.present_ns, [20])
        self.assertEqual(got.bad_rows, 2)

    def test_list_android_15_and_12(self):
        self.assertIn(s.BLAST, px.parse_sf_list(s.SF_LIST_15))
        self.assertEqual(px.rank_layers(px.parse_sf_list(s.SF_LIST_15), s.PKG)[0], s.BLAST)
        self.assertTrue(px.rank_layers(px.parse_sf_list(s.SF_LIST_12), s.PKG)[0].endswith("(BLAST)#0"))

    def test_rank_drops_foreign_and_background_layers(self):
        names = px.parse_sf_list(s.SF_LIST_15) + ["SurfaceView[com.other.app/.Main](BLAST)#9"]
        ranked = px.rank_layers(names, s.PKG)
        self.assertFalse([n for n in ranked if n.startswith("Background") or "other" in n])
        self.assertEqual(len(ranked), 3)

    def test_frametimeline_only_our_layer(self):
        got = px.parse_frametimeline(s.FRAMETIMELINE, s.PKG)
        self.assertEqual([f.token for f in got], [42, 43])
        self.assertEqual(got[0].jank, "App Deadline Missed")
        self.assertEqual(got[0].present_ms, 43.10)
        self.assertEqual(got[1].state, "Dropped")
        self.assertIsNone(got[1].present_ms)


class PhoneState(unittest.TestCase):
    def test_meminfo(self):
        got = px.parse_meminfo(s.MEMINFO)
        self.assertEqual(got["total_pss_kb"], 1381234)
        self.assertEqual(got["total_rss_kb"], 1500000)
        self.assertEqual(got["swap_pss_kb"], 1510)
        self.assertEqual(got["graphics_kb"], 371712)
        self.assertEqual((got["egl_kb"], got["gl_kb"]), (61440, 310272))
        self.assertEqual(got["native_heap_kb"], 402080)

    def test_meminfo_no_process(self):
        self.assertIsNone(px.parse_meminfo(f"No process found for: {s.PKG}")["total_pss_kb"])

    def test_gpumem(self):
        got = px.parse_gpumem(s.GPUMEM, 21844)
        self.assertEqual(got, {"global_bytes": 734003200, "process_bytes": 402653184})
        self.assertIsNone(px.parse_gpumem(s.GPUMEM, 1)["process_bytes"])

    def test_battery_first_block_wins(self):
        got = px.parse_battery(s.BATTERY_SAMSUNG)
        self.assertEqual((got["temperature_c"], got["level"], got["charging"]), (32.7, 81, True))
        self.assertEqual(got["powered_by"], ["usb"])

    def test_battery_unplugged(self):
        got = px.parse_battery(s.BATTERY_UNPLUGGED)
        self.assertEqual((got["temperature_c"], got["charging"]), (41.5, False))

    def test_thermal_uses_live_block(self):
        got = px.parse_thermal(s.THERMAL)
        self.assertEqual((got["status"], got["skin_c"]), (1, 38.4))

    def test_package(self):
        self.assertEqual(px.parse_package(s.PACKAGE_DUMP),
                         {"version_code": 22, "version_name": "0.8.8.6", "debuggable": False})
        self.assertTrue(px.parse_package("versionCode=1\n flags=[ DEBUGGABLE HAS_CODE ]")["debuggable"])

    def test_wm_size_is_landscape_and_override_wins(self):
        self.assertEqual(px.parse_wm_size("Physical size: 1080x2340\n"), (2340, 1080))
        self.assertEqual(px.parse_wm_size("Physical size: 1440x3120\nOverride size: 1080x2340\n"), (2340, 1080))

    def test_devices(self):
        text = "* daemon started successfully\nList of devices attached\nABC123\tdevice\nXYZ\tunauthorized\n\n"
        self.assertEqual(px.parse_devices(text), [("ABC123", "device"), ("XYZ", "unauthorized")])

    def test_component_only_ours(self):
        text = f"priority=0 preferredOrder=0 match=0x0\n{s.PKG}/com.godot.game.GodotAppLauncher\n"
        self.assertEqual(px.parse_component(text, s.PKG), f"{s.PKG}/com.godot.game.GodotAppLauncher")
        self.assertIsNone(px.parse_component("com.other/.Main\n", s.PKG))
        self.assertIsNone(px.parse_component(f"{s.PKG}/.Main; rm -rf /\n", s.PKG))

    def test_am_start(self):
        self.assertEqual(px.parse_am_start(s.AM_START),
                         {"ok": True, "launch_state": "COLD", "total_ms": 1384, "wait_ms": 1391})

    def test_epoch(self):
        self.assertAlmostEqual(px.parse_epoch("1795860000.123456789\n"), 1795860000.123456789, places=3)
        self.assertEqual(px.parse_epoch("1795860000.%N"), 1795860000.0)

    def test_wakefulness(self):
        self.assertEqual(px.parse_wakefulness("  mWakefulness=Dozing\n"), "Dozing")


class Cpu(unittest.TestCase):
    def test_thread_names_with_brackets_and_spaces(self):
        got = px.parse_proc_stats(s.PROC_STAT_A)
        self.assertEqual(got[21901], ("GLThread 91", 5500))
        self.assertEqual(got[21950], (".NET (TP) W)rk", 320))

    def test_percent(self):
        rows = px.cpu_percent(px.parse_proc_stats(s.PROC_STAT_A), px.parse_proc_stats(s.PROC_STAT_B), 10.0)
        self.assertEqual(rows[0], {"thread": "GLThread 91", "percent": 90.0})
        self.assertEqual({r["thread"] for r in rows}, {"GLThread 91", "alforce:game", "new one"})
        self.assertEqual(px.cpu_percent({}, {1: ("a", 5)}, 0), [])


class GameLogs(unittest.TestCase):
    def test_frame_windows_skip_broken_lines(self):
        got = px.frame_windows(s.PERFORMANCE_LOG)
        self.assertEqual(len(got), 1)
        w = got[0]
        self.assertEqual((w.frames, w.p95_ms, w.max_ms, w.speed, w.paused, w.day), (298, 17.9, 41.2, 3, False, 12))
        self.assertAlmostEqual(w.end - w.start, 5.01)
        self.assertEqual(w.video_bytes, 268435456)

    def test_stalls(self):
        self.assertEqual(px.frame_stalls(s.PERFORMANCE_LOG)[0][1], 184.2)

    def test_saves(self):
        got = px.save_events(s.SYSTEM_SAVES + s.ERRORS_SAVES)
        self.assertEqual((got["begun"], got["failed"], got["written"]), (["autosave", "autosave"], 1, 1))

    def test_saves_before_the_run_do_not_count(self):
        after = px.parse_iso_utc("2026-11-28T10:01:00.0Z")
        self.assertEqual(px.save_events(s.SYSTEM_SAVES, after)["begun"], ["autosave"])

    def test_day_comes_from_the_prefix(self):
        self.assertEqual([l.day for l in px.parse_game_log(s.SYSTEM_SAVES)], [30, 60])

    def test_boot_trace(self):
        got = px.parse_boot_trace(s.BOOT_TRACE)
        self.assertEqual([b.stage for b in got], ["overlay_enter_tree", "main_menu_ready_done", "menu_enter_campaign"])
        self.assertEqual((got[1].since_start_ms, got[2].detail), (4312, "NewCampaign"))

    def test_logcat(self):
        got = px.parse_logcat(s.LOGCAT)
        self.assertEqual(len(got), 3)
        self.assertEqual((got[0].tag, got[0].pid, got[2].level), ("godot", 21844, "E"))
        self.assertEqual(px.dof_boot_total_ms(got), 13120)

    def test_iso(self):
        self.assertAlmostEqual(px.parse_iso_utc("1970-01-01T00:00:01.2500000Z"), 1.25)
        self.assertIsNone(px.parse_iso_utc("yesterday"))
        self.assertIsNone(px.parse_iso_utc("2026-13-45T10:00:00Z"))


class BrokenInput(unittest.TestCase):
    """Every parser against nothing, rubbish, a cut answer and somebody else's answer."""

    RUBBISH = [None, "", "\n\n", "error: closed\n", "Can't find service: thermalservice\n", "\x00\xff�",
               "16666666", "=== 0", "{" * 2000, "a:b:c\n" * 50, s.MEMINFO[:300], s.THERMAL[:120],
               s.PROC_STAT_A[:70], s.FRAME_WINDOW_LINE[:80], s.SF_LATENCY[:40], "((((", "))))", "1 (x", "- - -\n"]

    def test_nothing_raises(self):
        parsers = [
            px.parse_sf_latency, px.parse_sf_list, lambda t: px.parse_frametimeline(t, s.PKG), px.parse_meminfo,
            lambda t: px.parse_gpumem(t, 5), px.parse_battery, px.parse_thermal, px.parse_wakefulness,
            px.parse_wm_size, px.parse_package, px.parse_devices, lambda t: px.parse_component(t, s.PKG),
            px.parse_am_start, px.parse_epoch, px.parse_pid, px.parse_proc_stats, px.parse_game_log,
            px.frame_windows, px.frame_stalls, px.save_events, px.parse_boot_trace, px.parse_logcat]
        everything = self.RUBBISH + [v for k, v in vars(s).items() if k.isupper() and isinstance(v, str)]
        for parse in parsers:
            for text in everything:
                with self.subTest(parser=getattr(parse, "__name__", "?"), text=repr(text)[:40]):
                    parse(text)

    def test_empty_means_unknown(self):
        self.assertIsNone(px.parse_battery("")["temperature_c"])
        self.assertIsNone(px.parse_battery("")["charging"])
        self.assertIsNone(px.parse_thermal("")["status"])
        self.assertIsNone(px.parse_package("")["version_code"])
        self.assertIsNone(px.parse_wm_size(""))
        self.assertIsNone(px.parse_epoch(""))
        self.assertIsNone(px.parse_pid(""))
        self.assertEqual(px.parse_devices(""), [])
        self.assertFalse(px.parse_am_start("")["ok"])


if __name__ == "__main__":
    unittest.main()
