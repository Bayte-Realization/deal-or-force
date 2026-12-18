"""Frame-present times -> percentiles. Pure arithmetic."""

from __future__ import annotations

import math
from statistics import median


def percentile(values: list[float], p: float) -> float | None:
    """Nearest rank, never interpolated: p99 must be a frame that really happened. Interpolation
    would report 24 ms between a 16.7 and a 33.3 ms frame, a time no screen can show."""
    if not values:
        return None
    ordered = sorted(values)
    rank = max(1, math.ceil(p / 100.0 * len(ordered)))
    return ordered[min(rank, len(ordered)) - 1]


def stitch(dumps: list[list[int]]) -> tuple[list[int], set[int]]:
    """Join overlapping ring-buffer dumps. Returns the sorted present times and the set of times
    that start a new piece: where a dump shares nothing with what came before, frames were lost
    (or the layer was recreated) and the gap must not be read as one long frame."""
    times: list[int] = []
    breaks: set[int] = set()
    for dump in dumps:
        ordered = sorted(set(dump))
        if not ordered:
            continue
        if not times:
            times = ordered
            continue
        last = times[-1]
        fresh = [t for t in ordered if t > last]
        if not fresh:
            continue
        # The ring keeps old frames, so a dump taken in time always still holds `last`.
        if ordered[0] > last:
            breaks.add(fresh[0])
        times.extend(fresh)
    return times, breaks


def frame_times(times: list[int], breaks: set[int], after_ns: int | None = None) -> list[float]:
    """Milliseconds between consecutive presents. `after_ns` is the last present before the
    window opened: the first frame time is measured from it, so a freeze at the start counts."""
    result = []
    previous = None
    for t in times:
        if after_ns is not None and t < after_ns:
            continue
        if previous is not None and t not in breaks:
            result.append((t - previous) / 1e6)
        previous = t
    return result


def summarise(values: list[float], target_ms: float, wall_ms: float | None = None) -> dict:
    """`target_ms` is the frame the game aims for (60 a second by its own cap). A frame is late
    when it took at least half a refresh longer; `missed` counts the refreshes it swallowed."""
    if not values:
        return {"frames": 0, "p50_ms": None, "p95_ms": None, "p99_ms": None, "max_ms": None,
                "mean_ms": None, "fps": None, "over_33": 0, "over_50": 0, "missed": 0,
                "longest_late_run": 0, "covered_ms": 0.0, "uncovered_ms": wall_ms}
    late_limit = target_ms * 1.5
    run = longest = missed = 0
    for value in values:
        if value > late_limit:
            run += 1
            missed += max(1, round(value / target_ms) - 1)
            longest = max(longest, run)
        else:
            run = 0
    covered = sum(values)
    return {
        "frames": len(values),
        "p50_ms": round(percentile(values, 50), 3),
        "p95_ms": round(percentile(values, 95), 3),
        "p99_ms": round(percentile(values, 99), 3),
        "max_ms": round(max(values), 3),
        "mean_ms": round(covered / len(values), 2),
        "fps": round(1000.0 * len(values) / covered, 1) if covered > 0 else None,
        "over_33": sum(1 for v in values if v > 33.0),
        "over_50": sum(1 for v in values if v >= 50.0),
        "missed": missed,
        "longest_late_run": longest,
        "covered_ms": round(covered, 1),
        # What the wall clock saw and the frames did not explain: a freeze still in progress at
        # the end, or a lost piece of the ring buffer. It must never be counted as smooth.
        "uncovered_ms": round(max(0.0, wall_ms - covered), 1) if wall_ms is not None else None,
    }


def spread(values: list[float]) -> float | None:
    """(max - min) / median. The gate in the brief is 15 %."""
    if len(values) < 2:
        return None
    middle = median(values)
    return (max(values) - min(values)) / middle if middle > 0 else None
