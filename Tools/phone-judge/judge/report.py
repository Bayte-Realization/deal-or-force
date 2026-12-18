"""Raw capture directory -> report.json and report.md. Pure reading: run as often as needed."""

from __future__ import annotations

import json
from pathlib import Path
from statistics import median

from . import frames, gates as gate_rules, parsers as px


def _text(path: Path) -> str:
    try:
        return path.read_text(encoding="utf-8", errors="replace")
    except OSError:
        return ""


def _json(path: Path) -> dict:
    try:
        data = json.loads(_text(path) or "{}")
    except ValueError:
        return {}
    return data if isinstance(data, dict) else {}


def split_dumps(text: str) -> list[str]:
    dumps: list[list[str]] = []
    for line in text.splitlines():
        if line.startswith("=== "):
            dumps.append([])
        elif dumps:
            dumps[-1].append(line)
    return ["\n".join(d) for d in dumps]


def window_sample(directory: Path, performance: str, gates: dict) -> dict:
    meta = _json(directory / "meta.json")
    parsed = [px.parse_sf_latency(d) for d in split_dumps(_text(directory / "sf_dumps.txt"))]
    refresh = next((p.refresh_ns for p in parsed if p.refresh_ns), None)
    # The game caps itself at 60, whatever the screen can do; a 120 Hz panel must not make every
    # 16.7 ms frame look late.
    target_ms = max(1000.0 / gates.get("target_fps", 60), (refresh or 0) / 1e6)
    baseline = max(parsed[0].present_ns) if parsed and parsed[0].present_ns else None
    times, breaks = frames.stitch([p.present_ns for p in parsed])
    stats = frames.summarise(frames.frame_times(times, breaks, baseline), target_ms, meta.get("wall_ms"))
    stats["lost_pieces"] = len(breaks)

    blockers = []
    if not meta:
        blockers.append("у окна нет meta.json: замер оборвался")
    else:
        if not (meta.get("foreground_start") and meta.get("foreground_end")):
            blockers.append("игра была не на переднем плане")
    timed = all(isinstance(meta.get(k), (int, float)) for k in ("dev_start", "dev_end"))
    if meta and (not timed or meta["dev_end"] <= meta["dev_start"]):
        blockers.append("неизвестны границы замера на устройстве")
    inside = [w for w in px.frame_windows(performance)
              if timed and w.start >= meta["dev_start"] and w.end <= meta["dev_end"] + 0.2]
    game = None
    if inside:
        first, last = inside[0], inside[-1]
        span = last.end - first.end
        game = {
            "summaries": len(inside),
            "p95_ms": max(w.p95_ms for w in inside), "max_ms": max(w.max_ms for w in inside),
            "speeds": sorted({w.speed for w in inside}), "paused": sorted({w.paused for w in inside}),
            # From the first to the last summary: a whole day is finer than one five-second line.
            "days_per_second": round((last.day - first.day) / span, 3)
            if span > 0 and last.day is not None and first.day is not None
            else round(last.days_per_second, 3),
            "video_mb": round(last.video_bytes / 1048576, 1) if last.video_bytes else None,
        }
        stalls = [s for s in px.frame_stalls(performance) if meta["dev_start"] <= s[0] <= meta["dev_end"]]
        if stalls:
            worst = max(stalls, key=lambda s: s[1])
            game["stalls_over_100"], game["worst_stall"] = len(stalls), {"ms": worst[1], "phases": worst[2]}
    if meta.get("expect_speed") is not None:
        if game is None:
            blockers.append("в журнале игры нет строк за это окно: скорость не подтверждена")
        elif game["speeds"] != [meta["expect_speed"]]:
            blockers.append(f"скорость в окне {game['speeds']}, а ждали {meta['expect_speed']}")
    if meta.get("expect_paused") is not None:
        if game is None or game["paused"] != [meta["expect_paused"]]:
            blockers.append("пауза в окне не подтверждена журналом")

    cpu = []
    if meta.get("has_stat"):
        cpu = px.cpu_percent(px.parse_proc_stats(_text(directory / "stat_before.txt")),
                             px.parse_proc_stats(_text(directory / "stat_after.txt")),
                             meta.get("stat_seconds") or 0.0)
    return {"stats": stats, "blockers": blockers, "game_log": game, "refresh_hz":
            round(1e9 / refresh, 1) if refresh else None,
            "cpu_total_percent": round(sum(r["percent"] for r in cpu), 1) if cpu else None,
            "cpu_top": cpu[:6], "layer": meta.get("layer"), "gate": meta.get("gate", True),
            "seconds": meta.get("seconds")}


def _state(directory: Path) -> dict:
    return {"battery": px.parse_battery(_text(directory / "battery.txt")),
            "thermal": px.parse_thermal(_text(directory / "thermal.txt"))}


def cold_start(directory: Path, meta: dict) -> dict:
    started = px.parse_am_start(_text(directory / "start/am_start.txt"))
    epoch0 = meta.get("epoch0") or 0.0
    boot = [s for s in px.parse_boot_trace(_text(directory / "logs/boot_trace.txt")) if s.utc >= epoch0]
    logcat = px.parse_logcat(_text(directory / "logs/logcat.txt"))

    def since_launch(stage: str) -> int | None:
        hit = next((s for s in boot if s.stage == stage), None)
        return round((hit.utc - epoch0) * 1000) if hit else None

    entered = next((s for s in boot if s.stage == "menu_enter_campaign"), None)
    ready = next((l for l in reversed(logcat) if "[dof-boot] total_ms=" in l.message), None)
    return {
        "launch_state": started["launch_state"], "am_total_ms": started["total_ms"],
        "menu_ready_ms": since_launch("main_menu_ready_done"),
        "campaign_load_ms": round((ready.utc - entered.utc) * 1000) if ready and entered else None,
        "campaign_load_by_game_ms": px.dof_boot_total_ms(logcat),
    }


def compute(capture: Path, gates: dict) -> dict:
    capture = Path(capture)
    info, scenario = _json(capture / "run.json"), _json(capture / "scenario.json")
    if not info or not scenario or not isinstance(scenario.get("steps"), list):
        raise ValueError("Нужны run.json и scenario.json со списком steps")
    for step in scenario["steps"]:
        if step.get("step") in ("mark_window", "snapshot_counters"):
            name = step.get("name")
            if not isinstance(name, str) or not name.strip() or name in (".", "..") or any(c in name for c in "/\\:"):
                raise ValueError("Некорректное имя окна или снимка")
    repeats, crashes, aborted = [], [], []
    by_window: dict[str, list[dict]] = {}
    order = [s["name"] for s in scenario.get("steps", []) if s.get("step") == "mark_window"]
    planned = {s["name"]: s.get("gate", True) for s in scenario.get("steps", []) if s.get("step") == "mark_window"}
    if len(planned) != len(order):
        raise ValueError("Имена окон не должны повторяться")

    directories = sorted((d for d in capture.glob("repeat_*") if d.is_dir()),
                         key=lambda d: int(d.name.split("_")[1]) if d.name.split("_")[1].isdigit() else 0)
    for directory in directories:
        meta = _json(directory / "repeat.json")
        performance = _text(directory / "logs/performance.log")
        index = meta.get("index", len(repeats) + 1)
        if meta.get("crash"):
            crashes.append(f"повтор {index}: {meta['crash']}")
        if meta.get("aborted"):
            aborted.append(f"повтор {index}: {meta['aborted']}")
        if not meta:
            aborted.append(f"повтор {index}: нет repeat.json, прогон оборвался")
        for name in order:
            folder = directory / "windows" / name
            by_window.setdefault(name, []).append(window_sample(folder, performance, gates))
        saves = px.save_events(_text(directory / "logs/system_saves.log") + "\n"
                               + _text(directory / "logs/errors_saves.log"), meta.get("epoch0") or 0.0)
        snapshots = {}
        for name in [s["name"] for s in scenario.get("steps", []) if s.get("step") == "snapshot_counters"]:
            folder = directory / "snapshots" / name
            if not folder.is_dir():
                continue
            snapshots[name] = {
                "memory": px.parse_meminfo(_text(folder / "meminfo.txt")),
                "gpu": px.parse_gpumem(_text(folder / "gpumem.txt"), meta.get("pid")), **_state(folder)}
        brightness = _text(directory / "start/brightness.txt").strip()
        repeats.append({
            "index": index, "start": _state(directory / "start"), "end": _state(directory / "end"),
            "brightness": int(brightness) if brightness.isdigit() else None,
            "brightness_auto": _text(directory / "start/brightness_mode.txt").strip() == "1",
            "cold_start": cold_start(directory, meta), "saves": saves, "snapshots": snapshots,
        })

    windows = []
    for name in order:
        samples = by_window.get(name, [])
        judged = gate_rules.judge_window(samples, gates)
        windows.append({"name": name, "gate": planned[name], **judged, "repeats": samples})

    condition_reasons = gate_rules.judge_conditions(repeats, gates) + aborted
    verdict, reasons = gate_rules.overall(condition_reasons, windows, crashes)
    return {
        "tool": "phone-judge", "format": 1, "verdict": verdict, "reasons": reasons,
        "run": info, "gates": gates, "repeats": repeats, "windows": windows,
        "saves_written": sum(r["saves"]["written"] for r in repeats),
        "saves_slots": sorted({slot for r in repeats for slot in r["saves"]["begun"]}),
    }


# --------------------------------------------------------------------------- Markdown

def _n(value, digits: int = 1) -> str:
    return "—" if value is None else f"{value:.{digits}f}"


def _middle(values: list) -> float | None:
    known = [v for v in values if v is not None]
    return median(known) if known else None


def _percent(value) -> str:
    return "—" if value is None else f"{100 * value:.0f} %"


def markdown(report: dict) -> str:
    run, phone, app = report["run"], report["run"].get("phone", {}), report["run"].get("app", {})
    lines = [f"# Судья Android: {report['verdict']}", ""]
    for reason in report["reasons"]:
        # Causes of single windows stand in their own section below; here only what is about the run.
        if reason.split(":", 1)[0] not in {w["name"] for w in report["windows"]}:
            lines.append(f"- {reason}")
    lines += ["", "## Условия", "",
              f"- игра {app.get('version_name')} (versionCode {app.get('version_code')}), "
              f"{'debug' if app.get('debuggable') else 'release'}-сборка; "
              f"сценарий {run.get('scenario', {}).get('name')} ({run.get('scenario', {}).get('sha256')})",
              f"- {phone.get('manufacturer', '')} {phone.get('model', '')}, Android {phone.get('android')} "
              f"(SDK {phone.get('sdk')}), экран {'×'.join(str(v) for v in phone.get('size', []))}",
              f"- начат {run.get('started_utc')} (UTC), повторов {len(report['repeats'])} из {run.get('repeats_wanted')}"]
    for r in report["repeats"]:
        b, t, e = r["start"]["battery"], r["start"]["thermal"], r["end"]["battery"]
        charging = {True: "на зарядке", False: "без зарядки", None: "зарядка неизвестна"}[b["charging"]]
        lines.append(f"- повтор {r['index']}: батарея {_n(b['temperature_c'])} → {_n(e['temperature_c'])} °C, "
                     f"{b['level']} %, {charging}; тепловой статус {t['status']} → {r['end']['thermal']['status']}; "
                     f"яркость {r['brightness'] if r['brightness'] is not None else '—'}"
                     f"{' (авто)' if r['brightness_auto'] else ''}")
    lines += ["", "## Кадры (медиана по повторам, мс)", "",
              "| окно | вердикт | p50 | p95 | p99 | разброс p99 | худший | >33 | ≥50 | подряд | дни/с |",
              "|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|"]
    for w in report["windows"]:
        m = w["median"]
        days = _middle([(s["game_log"] or {}).get("days_per_second") for s in w["repeats"]])
        mark = w["verdict"] if w["gate"] else f"({w['verdict']}, без порога)"
        lines.append(f"| {w['name']} | {mark} | {_n(m.get('p50_ms'))} | {_n(m.get('p95_ms'))} | {_n(m.get('p99_ms'))} "
                     f"| {_percent(w['spread'].get('p99_ms'))} | {_n(m.get('max_ms'))} | {_n(m.get('over_33'), 0)} "
                     f"| {_n(m.get('over_50'), 0)} | {_n(m.get('longest_late_run'), 0)} | {_n(days, 2)} |")
    weak = [w for w in report["windows"] if w["gate"] and w["verdict"] != gate_rules.PASS and w["reasons"]]
    if weak:
        lines += ["", "Почему не PASS:", ""]
        for w in weak[:20]:
            lines.append(f"- **{w['name']}** ({w['verdict']}): {'; '.join(w['reasons'][:2])}")
    lines += ["", "## Запуск, память, тепло", ""]
    starts = [r["cold_start"] for r in report["repeats"]]
    lines.append(f"- холодный старт: окно {_n(_middle([s['am_total_ms'] for s in starts]), 0)} мс (am start), "
                 f"меню готово через {_n(_middle([s['menu_ready_ms'] for s in starts]), 0)} мс, "
                 f"загрузка партии {_n(_middle([s['campaign_load_ms'] for s in starts]), 0)} мс")
    names = list(dict.fromkeys(n for r in report["repeats"] for n in r["snapshots"]))
    for name in names:
        shots = [r["snapshots"][name] for r in report["repeats"] if name in r["snapshots"]]

        def mb(getter, divisor):
            value = _middle([getter(s) for s in shots])
            return "—" if value is None else f"{value / divisor:.0f}"
        lines.append(f"- {name}: PSS {mb(lambda s: s['memory']['total_pss_kb'], 1024)} МБ, "
                     f"графика {mb(lambda s: s['memory']['graphics_kb'], 1024)} МБ, "
                     f"GPU по драйверу {mb(lambda s: s['gpu']['process_bytes'], 1048576)} МБ, "
                     f"батарея {_n(_middle([s['battery']['temperature_c'] for s in shots]))} °C, "
                     f"тепловой статус {max((s['thermal']['status'] for s in shots if s['thermal']['status'] is not None), default='—')}")
    busiest: dict[str, list[float]] = {}
    for w in report["windows"]:
        for s in w["repeats"]:
            for row in s["cpu_top"]:
                busiest.setdefault(row["thread"], []).append(row["percent"])
    if busiest:
        top = sorted(busiest.items(), key=lambda kv: -max(kv[1]))[:6]
        lines.append("- самые занятые потоки (пик, % одного ядра): "
                     + ", ".join(f"{n} {max(v):.0f}" for n, v in top))
    if report["saves_slots"] or report["saves_written"]:
        lines.append(f"- **ВНИМАНИЕ: игра пыталась сохраниться** (слоты: {', '.join(report['saves_slots'])}; "
                     f"записано {report['saves_written']})")
    else:
        lines.append("- в доступных журналах нет записей о сохранениях")
    lines += ["", "## Пороги", "", "```", gate_rules.describe(report["gates"]), "```", ""]
    return "\n".join(lines)


def write(capture: Path, report: dict) -> tuple[Path, Path]:
    json_path, md_path = Path(capture) / "report.json", Path(capture) / "report.md"
    json_path.write_text(json.dumps(report, ensure_ascii=False, indent=1), encoding="utf-8", newline="\n")
    md_path.write_text(markdown(report), encoding="utf-8", newline="\n")
    return json_path, md_path


# --------------------------------------------------------------------------- compare

def compare(a: dict, b: dict) -> tuple[str, int]:
    """A = before, B = after. Returns text and exit code: 0 no worse, 1 worse, 2 cannot tell."""
    lines, worse, better = [], 0, 0
    ra, rb = a.get("run", {}), b.get("run", {})
    problems = []
    for label, item in (("A", a), ("B", b)):
        if item.get("verdict") not in (gate_rules.PASS, gate_rules.FAIL):
            problems.append(f"{label} не даёт определённого результата")
        active = [w for w in item.get("windows", []) if w.get("gate", True)]
        if not active or any(w.get("verdict") == gate_rules.INCONCLUSIVE or
                any(w.get("median", {}).get(k) is None for k in ("p99_ms", "max_ms")) for w in active):
            problems.append(f"{label} не содержит надёжных данных для всех обязательных окон")
    def window_names(item):
        return {w["name"] for w in item.get("windows", []) if w.get("gate", True)}
    if window_names(a) != window_names(b):
        problems.append("разные наборы обязательных окон")
    for title, get in (("модель", lambda r: r.get("phone", {}).get("model")),
                       ("Android", lambda r: r.get("phone", {}).get("android")),
                       ("сценарий", lambda r: r.get("scenario", {}).get("sha256"))):
        if not get(ra) or not get(rb) or get(ra) != get(rb):
            problems.append(f"{title} разные: {get(ra)} и {get(rb)}")
    if a.get("gates") != b.get("gates"):
        problems.append("пороги разные")
    for label, r in (("A", a), ("B", b)):
        hot = gate_rules.judge_conditions(r.get("repeats", []), r.get("gates") or gate_rules.load())
        problems += [f"{label}: {reason}" for reason in hot]
    lines.append(f"A: {ra.get('app', {}).get('version_name')} ({ra.get('app', {}).get('version_code')}) {a.get('verdict')}"
                 f"   B: {rb.get('app', {}).get('version_name')} ({rb.get('app', {}).get('version_code')}) {b.get('verdict')}")
    windows_b = {w["name"]: w for w in b.get("windows", [])}
    for wa in a.get("windows", []):
        wb = windows_b.get(wa["name"])
        if not wb:
            continue
        for key in ("p99_ms", "max_ms"):
            va, vb = wa["median"].get(key), wb["median"].get(key)
            if va is None or vb is None:
                lines.append(f"{wa['name']:<24} {key:<7} нет данных")
                continue
            # A change is real only when it is larger than the repeats already disagree by
            # themselves; five per cent is the floor, below that nobody could see it anyway.
            noise = max(0.05, wa["spread"].get(key) or 0.0, wb["spread"].get(key) or 0.0)
            change = (vb - va) / va if va else 0.0
            word = "в пределах шума"
            if change > noise:
                word = "ХУЖЕ"
                worse += 1 if wa.get("gate", True) else 0
            elif change < -noise:
                word = "лучше"
                better += 1
            lines.append(f"{wa['name']:<24} {key:<7} {va:8.2f} -> {vb:8.2f}  {100 * change:+6.1f} %  "
                         f"(шум {100 * noise:.0f} %)  {word}")
    if problems:
        lines += ["сравнивать нельзя:"] + ["  - " + p for p in problems[:8]]
        return "\n".join(lines), 2
    if len(lines) == 1:
        return "\n".join(lines + ["общих окон нет"]), 2
    if a["verdict"] == gate_rules.PASS and b["verdict"] == gate_rules.FAIL:
        lines.append("Результат ухудшился с PASS до FAIL, даже если медианы близки.")
        return "\n".join(lines), 1
    lines.append(f"итог: хуже {worse}, лучше {better}")
    return "\n".join(lines), 1 if worse else 0
