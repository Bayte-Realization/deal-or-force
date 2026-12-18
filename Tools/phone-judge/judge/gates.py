"""Numbers -> PASS / FAIL / INCONCLUSIVE. The one rule above all: no evidence is never PASS."""

from __future__ import annotations

import json
from pathlib import Path
from statistics import median

from . import frames

PASS, FAIL, INCONCLUSIVE = "PASS", "FAIL", "INCONCLUSIVE"
DEFAULT_FILE = Path(__file__).resolve().parent.parent / "gates.json"

# The default thresholds sit right beside a refresh step at 60 Hz.
# A failure inside this margin is reported, not forgiven.
STEP_MARGIN_MS = 0.7


def load(path: str | Path | None = None) -> dict:
    return json.loads(Path(path or DEFAULT_FILE).read_text(encoding="utf-8"))


def _near(value: float, limit: float) -> str:
    if abs(value - limit) <= STEP_MARGIN_MS:
        return " — вплотную к порогу: на 60 Гц кадр длится 16,67 / 33,33 / 50,0 мс"
    return ""


def judge_sample(sample: dict, gates: dict) -> tuple[str, list[str]]:
    """One window of one repeat."""
    stats = sample.get("stats") or {}
    limit_p99, limit_max = gates["frame"]["p99_ms_max"], gates["frame"]["worst_ms_below"]
    blockers = list(sample.get("blockers") or [])
    if blockers:
        # The window did not measure what its name says (wrong speed, game not in front...):
        # neither a good nor a bad number from it means anything.
        return INCONCLUSIVE, blockers

    if not stats.get("frames"):
        worst = (sample.get("game_log") or {}).get("max_ms")
        if worst is not None and worst >= limit_max:
            return FAIL, [f"SurfaceFlinger не дал кадров, но журнал самой игры видел кадр {worst:.1f} мс "
                          f"(порог < {limit_max:g})"]
        return INCONCLUSIVE, ["SurfaceFlinger не дал ни одного кадра: настоящее время кадра неизвестно"]

    reasons = []
    if stats["p99_ms"] > limit_p99:
        reasons.append(f"p99 {stats['p99_ms']:.2f} мс > {limit_p99:g}" + _near(stats["p99_ms"], limit_p99))
    if stats["max_ms"] >= limit_max:
        reasons.append(f"худший кадр {stats['max_ms']:.2f} мс, а нужно < {limit_max:g}"
                       + _near(stats["max_ms"], limit_max))
    if reasons:
        return FAIL, reasons

    if stats["frames"] < gates["window"]["min_frames"]:
        return INCONCLUSIVE, [f"мало кадров: {stats['frames']} < {gates['window']['min_frames']}"]
    uncovered = stats.get("uncovered_ms")
    if uncovered is None or uncovered > gates["window"]["max_uncovered_ms"]:
        shown = "неизвестно сколько" if uncovered is None else f"{uncovered:.0f} мс"
        return INCONCLUSIVE, [f"{shown} окна не покрыто кадрами (допуск {gates['window']['max_uncovered_ms']} мс): "
                              "там могло быть зависание"]
    return PASS, []


def _why(samples: list[dict], judged: list, gates: dict) -> list[str]:
    """One line per cause for all repeats together: three times the same sentence is no report."""
    lines = []
    for key, limit, title, over in (
            ("p99_ms", gates["frame"]["p99_ms_max"], "p99", lambda v, l: v > l),
            ("max_ms", gates["frame"]["worst_ms_below"], "худший кадр", lambda v, l: v >= l)):
        values = [(s.get("stats") or {}).get(key) for s in samples if not s.get("blockers")]
        values = [v for v in values if v is not None]
        bad = [v for v in values if over(v, limit)]
        if bad:
            lines.append(f"{title} {' / '.join(f'{v:.1f}' for v in values)} мс по повторам, порог {limit:g}"
                         + next((note for note in (_near(v, limit) for v in bad) if note), ""))
    other: dict[str, list[int]] = {}
    for index, (sample, (_, reasons)) in enumerate(zip(samples, judged), 1):
        measured = (sample.get("stats") or {}).get("frames") and not sample.get("blockers")
        for reason in reasons:
            if not (measured and reason.startswith(("p99 ", "худший кадр "))):
                other.setdefault(reason, []).append(index)
    for reason, where in other.items():
        lines.append(f"повтор {', '.join(map(str, where))}: {reason}")
    return lines


def judge_window(samples: list[dict], gates: dict) -> dict:
    """The same window over all repeats. PASS needs every repeat to pass; FAIL needs most repeats
    to fail; anything between is noise and is called noise."""
    noise = gates["noise"]
    judged = [judge_sample(s, gates) for s in samples]
    good = [s["stats"] for s in samples if (s.get("stats") or {}).get("frames") and not s.get("blockers")]
    result: dict = {"verdict": INCONCLUSIVE, "reasons": [], "median": {}, "spread": {},
                    "per_repeat": [v for v, _ in judged]}
    for key in ("p50_ms", "p95_ms", "p99_ms", "max_ms", "fps", "over_33", "over_50",
                "longest_late_run", "missed"):
        values = [s[key] for s in good if s.get(key) is not None]
        if values:
            result["median"][key] = round(median(values), 3)
            result["spread"][key] = frames.spread(values)

    verdicts = [v for v, _ in judged]
    seen = _why(samples, judged, gates)

    if len(good) < noise["min_repeats"]:
        # The game-log evidence of a freeze still counts when every repeat shows it.
        if len(verdicts) >= noise["min_repeats"] and all(v == FAIL for v in verdicts):
            result["verdict"], result["reasons"] = FAIL, seen
            return result
        result["reasons"] = [f"пригодных повторов {len(good)}, а нужно {noise['min_repeats']}"] + seen
        return result

    p99_spread = result["spread"].get("p99_ms")
    if p99_spread is None or p99_spread > noise["p99_spread_max"]:
        shown = "неизвестен" if p99_spread is None else f"{100 * p99_spread:.0f} %"
        result["reasons"] = [f"разброс p99 между повторами {shown} > {100 * noise['p99_spread_max']:.0f} %"]
        if all(v == FAIL for v in verdicts):
            result["reasons"].append("при этом все повторы за порогом: похоже на FAIL, но замер шумный")
        result["reasons"] += seen
        return result

    if all(v == PASS for v in verdicts):
        result["verdict"] = PASS
    elif all(v in (PASS, FAIL) for v in verdicts):
        failed = sum(1 for v in verdicts if v == FAIL)
        result["verdict"] = FAIL if failed * 2 > len(verdicts) else INCONCLUSIVE
        result["reasons"] = seen
        if result["verdict"] == INCONCLUSIVE:
            result["reasons"].insert(0, f"за порогом только {failed} из {len(verdicts)} повторов")
    else:
        result["reasons"] = seen
    return result


def judge_conditions(repeats: list[dict], gates: dict) -> list[str]:
    """Reasons why nothing measured in this run may be trusted."""
    noise, reasons = gates["noise"], []
    if len(repeats) < noise["min_repeats"]:
        reasons.append(f"повторов {len(repeats)}, а нужно не меньше {noise['min_repeats']}")
    for index, repeat in enumerate(repeats, 1):
        start = repeat.get("start") or {}
        temperature = (start.get("battery") or {}).get("temperature_c")
        status = (start.get("thermal") or {}).get("status")
        if temperature is None:
            reasons.append(f"повтор {index}: температура батареи неизвестна")
        elif temperature > noise["battery_start_max_c"]:
            reasons.append(f"повтор {index}: батарея {temperature:.1f} °C в начале "
                           f"> {noise['battery_start_max_c']:g} °C")
        if status is None:
            reasons.append(f"повтор {index}: тепловой статус неизвестен")
        elif status != noise["thermal_status_required"]:
            reasons.append(f"повтор {index}: тепловой статус {status}, а нужен "
                           f"{noise['thermal_status_required']} (телефон сбрасывает частоты)")
    return reasons


def overall(condition_reasons: list[str], windows: list[dict], crashes: list[str]) -> tuple[str, list[str]]:
    gated = [w for w in windows if w.get("gate", True)]
    if crashes:
        # A crash does not need a cool phone to be a crash.
        return FAIL, crashes + condition_reasons
    if condition_reasons:
        failing = [w["name"] for w in gated if w["verdict"] == FAIL]
        return INCONCLUSIVE, condition_reasons + (
            [f"за порогом при этих условиях: {', '.join(failing)}"] if failing else [])
    if not gated:
        return INCONCLUSIVE, ["в прогоне нет ни одного окна с порогом"]
    for verdict in (FAIL, INCONCLUSIVE):
        hit = [w for w in gated if w["verdict"] == verdict]
        if hit:
            return verdict, [f"{verdict} {len(hit)} из {len(gated)} окон с порогом"] + [
                f"{w['name']}: {'; '.join(w['reasons'][:2])}" for w in hit]
    return PASS, []


def describe(gates: dict) -> str:
    f, w, n = gates["frame"], gates["window"], gates["noise"]
    return "\n".join([
        f"p99 кадра           <= {f['p99_ms_max']:g} мс   (99 кадров из 100 не дольше)",
        f"худший кадр         <  {f['worst_ms_below']:g} мс",
        f"кадров в окне       >= {w['min_frames']}",
        f"не покрыто кадрами  <= {w['max_uncovered_ms']} мс  (иначе в окне могло спрятаться зависание)",
        f"повторов            >= {n['min_repeats']}",
        f"разброс p99         <= {100 * n['p99_spread_max']:.0f} %",
        f"батарея в начале    <= {n['battery_start_max_c']:g} °C",
        f"тепловой статус     =  {n['thermal_status_required']}",
        "Память, дни в секунду и холодный старт приводятся для справки.",
        "При 60 Гц один, два и три периода обновления занимают 16,67 / 33,33 / 50,0 мс.",
    ])
