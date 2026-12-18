"""Pure text -> data. Nothing here talks to a phone, sleeps or reads a file.

Every parser must survive empty, truncated and foreign input by returning "nothing known"
(None / empty) instead of raising: a phone answers differently after every system update, and a
judge that crashes half-way is worse than one that says INCONCLUSIVE.
"""

from __future__ import annotations

import re
from dataclasses import dataclass, field
from datetime import datetime, timezone

# SurfaceFlinger writes this instead of a time while the present fence has not signalled yet.
PENDING_NS = 9223372036854775807


# --------------------------------------------------------------------------- SurfaceFlinger

@dataclass
class SfLatency:
    refresh_ns: int | None = None
    present_ns: list[int] = field(default_factory=list)
    pending: int = 0
    empty_rows: int = 0
    bad_rows: int = 0


def parse_sf_latency(text: str | None) -> SfLatency:
    """`dumpsys SurfaceFlinger --latency <layer>`: refresh period, then up to 128 rows of
    desired / actual / ready in nanoseconds. Only `actual` is when the player saw the frame."""
    result = SfLatency()
    for raw in (text or "").splitlines():
        parts = raw.split()
        if not parts:
            continue
        try:
            numbers = [int(p) for p in parts]
        except ValueError:
            result.bad_rows += 1
            continue
        if len(numbers) == 1 and result.refresh_ns is None and not result.present_ns:
            # A zero period is how some vendors answer for a layer that does not exist.
            result.refresh_ns = numbers[0] if numbers[0] > 0 else None
        elif len(numbers) == 3:
            actual = numbers[1]
            if actual == PENDING_NS:
                result.pending += 1
            elif actual <= 0:
                result.empty_rows += 1
            else:
                result.present_ns.append(actual)
        else:
            result.bad_rows += 1
    return result


_REQUESTED = re.compile(r"^RequestedLayerState\{(?P<name>.+?#\d+)(?:\s.*)?\}?\s*$")


def parse_sf_list(text: str | None) -> list[str]:
    """Layer names from `--list`. Android 14+ wraps each in RequestedLayerState{name#id ...};
    `--latency` still wants the bare `name#id`."""
    names: list[str] = []
    for raw in (text or "").splitlines():
        line = raw.strip()
        if not line:
            continue
        match = _REQUESTED.match(line)
        name = match.group("name") if match else line
        if name not in names:
            names.append(name)
    return names


def rank_layers(names: list[str], package: str) -> list[str]:
    """Best guess first. Godot draws into a SurfaceView; its buffers live in the (BLAST) child
    layer. The activity window and the background/bounds layers never change picture."""
    def score(name: str) -> int | None:
        if package not in name or name.startswith(("Background for", "Bounds for", "Dim layer")):
            return None
        if "SurfaceView" in name:
            return 0 if "(BLAST)" in name else 1
        if name.startswith(("ActivityRecord", "Task=", "Surface(name=")):
            return None
        return 2

    ranked = [(score(n), n) for n in names]
    return [n for s, n in sorted((p for p in ranked if p[0] is not None), key=lambda p: p[0])]


@dataclass
class TimelineFrame:
    layer: str
    token: int | None = None
    state: str = ""
    jank: str = ""
    present_ms: float | None = None


_ACTUAL = re.compile(r"Actual\s*\|\s*(\S+)\s*\|\s*(\S+)\s*\|\s*(\S+)")


def parse_frametimeline(text: str | None, package: str) -> list[TimelineFrame]:
    """`dumpsys SurfaceFlinger --frametimeline`: at most ~64 display frames (about a second), so
    it can explain jank but can never cover a whole window. Times are relative to each dump."""
    frames: list[TimelineFrame] = []
    current: TimelineFrame | None = None
    for raw in (text or "").splitlines():
        line = raw.strip()
        if line.startswith("Layer - "):
            name = line[len("Layer - "):].replace("[*]", "").strip()
            current = TimelineFrame(layer=name) if package in name else None
            if current is not None:
                frames.append(current)
            continue
        if line.startswith("Display Frame"):
            current = None
            continue
        if current is None:
            continue
        if line.startswith("Token:"):
            try:
                current.token = int(line.split(":", 1)[1])
            except ValueError:
                pass
        elif line.startswith("Present State"):
            current.state = line.split(":", 1)[-1].strip()
        elif line.startswith("Jank Type"):
            current.jank = line.split(":", 1)[-1].strip()
        else:
            match = _ACTUAL.search(line)
            if match:
                try:
                    current.present_ms = float(match.group(3))
                except ValueError:
                    pass
    return frames


# --------------------------------------------------------------------------- memory

def _kb(text: str, pattern: str) -> int | None:
    match = re.search(pattern, text, re.MULTILINE)
    return int(match.group(1).replace(",", "")) if match else None


def parse_meminfo(text: str | None) -> dict:
    """`dumpsys meminfo <package>` -> kilobytes. Missing numbers stay None."""
    body = text or ""
    return {
        "total_pss_kb": _kb(body, r"TOTAL PSS:\s+([\d,]+)") or _kb(body, r"^\s*TOTAL\s+([\d,]+)"),
        "total_rss_kb": _kb(body, r"TOTAL RSS:\s+([\d,]+)"),
        "swap_pss_kb": _kb(body, r"TOTAL SWAP(?: PSS)?(?: \(KB\))?:\s+([\d,]+)"),
        "native_heap_kb": _kb(body, r"^\s*Native Heap:\s+([\d,]+)"),
        "graphics_kb": _kb(body, r"^\s*Graphics:\s+([\d,]+)"),
        "egl_kb": _kb(body, r"^\s*EGL mtrack\s+([\d,]+)"),
        "gl_kb": _kb(body, r"^\s*GL mtrack\s+([\d,]+)"),
    }


def parse_gpumem(text: str | None, pid: int | None) -> dict:
    """`dumpsys gpu --gpumem` -> bytes. The driver's own count, independent of meminfo."""
    body = text or ""
    total = _kb(body, r"^\s*Global total:\s+(\d+)")
    mine = _kb(body, rf"^\s*Proc {pid} total:\s+(\d+)") if pid else None
    return {"global_bytes": total, "process_bytes": mine}


# --------------------------------------------------------------------------- phone state

def parse_battery(text: str | None) -> dict:
    """`dumpsys battery`. First occurrence of a field wins: Samsung appends a second block of
    history values under the same kind of names."""
    fields: dict[str, str] = {}
    for raw in (text or "").splitlines():
        key, sep, value = raw.strip().partition(":")
        if sep and value.strip() and key.strip().lower() not in fields:
            fields[key.strip().lower()] = value.strip()

    def integer(name: str) -> int | None:
        try:
            return int(fields[name])
        except (KeyError, ValueError):
            return None

    powered = [n for n in ("ac", "usb", "wireless", "dock") if fields.get(f"{n} powered") == "true"]
    temperature = integer("temperature")
    return {
        "temperature_c": temperature / 10.0 if temperature is not None else None,
        "level": integer("level"),
        "status": integer("status"),
        # None when the dump was empty: "not charging" and "unknown" are different conditions.
        "charging": bool(powered) if any(k.endswith(" powered") for k in fields) else None,
        "powered_by": powered,
    }


def parse_thermal(text: str | None) -> dict:
    """`dumpsys thermalservice`. Status 0 = no throttling. The HAL block is the live one; the
    cached block can be minutes old, so it is used only when there is nothing else."""
    body = text or ""
    match = re.search(r"Thermal Status:\s*(\d+)", body)
    status = int(match.group(1)) if match else None
    live = body.partition("Current temperatures from HAL")[2] or body
    live = live.partition("Current cooling devices")[0]
    temps: dict[str, float] = {}
    for m in re.finditer(r"Temperature\{mValue=([-\d.]+), mType=(\d+), mName=([^,}]+)", live):
        try:
            temps.setdefault(m.group(3).strip(), float(m.group(1)))
        except ValueError:
            continue
    skin = next((v for n, v in temps.items() if "skin" in n.lower()), None)
    return {"status": status, "skin_c": skin, "temperatures": temps}


def parse_wakefulness(text: str | None) -> str | None:
    match = re.search(r"mWakefulness=(\w+)", text or "")
    return match.group(1) if match else None


def parse_wm_size(text: str | None) -> tuple[int, int] | None:
    """Landscape (wide, high): the game is locked to landscape while `wm size` answers portrait."""
    sizes = re.findall(r"(Physical|Override) size:\s*(\d+)x(\d+)", text or "")
    if not sizes:
        return None
    chosen = next((s for s in sizes if s[0] == "Override"), sizes[0])
    a, b = int(chosen[1]), int(chosen[2])
    return (max(a, b), min(a, b)) if a and b else None


def parse_package(text: str | None) -> dict:
    """`dumpsys package <package>`."""
    body = text or ""
    code = re.search(r"versionCode=(\d+)", body)
    name = re.search(r"versionName=(\S+)", body)
    flags = re.search(r"^\s*(?:pkgFlags|flags)=\[(.*?)\]", body, re.MULTILINE)
    return {
        "version_code": int(code.group(1)) if code else None,
        "version_name": name.group(1) if name else None,
        "debuggable": ("DEBUGGABLE" in flags.group(1).split()) if flags else None,
    }


def parse_devices(text: str | None) -> list[tuple[str, str]]:
    """`adb devices` -> (serial, state). The serial must never leave memory."""
    devices = []
    for raw in (text or "").splitlines():
        line = raw.strip()
        if not line or line.startswith(("List of devices", "*", "adb server")):
            continue
        parts = line.split()
        if len(parts) >= 2:
            devices.append((parts[0], parts[1]))
    return devices


def parse_component(text: str | None, package: str) -> str | None:
    """`cmd package resolve-activity --brief` -> package/activity, only for our own package."""
    for raw in reversed((text or "").splitlines()):
        line = raw.strip()
        if re.fullmatch(re.escape(package) + r"/[\w.$]+", line):
            return line
    return None


def parse_am_start(text: str | None) -> dict:
    body = text or ""

    def number(name: str) -> int | None:
        m = re.search(rf"^{name}:\s*(\d+)", body, re.MULTILINE)
        return int(m.group(1)) if m else None

    state = re.search(r"^LaunchState:\s*(\w+)", body, re.MULTILINE)
    return {
        "ok": bool(re.search(r"^Status:\s*ok", body, re.MULTILINE)),
        "launch_state": state.group(1) if state else None,
        "total_ms": number("TotalTime"),
        "wait_ms": number("WaitTime"),
    }


def parse_epoch(text: str | None) -> float | None:
    """`date +%s.%N`. An old toybox prints a literal N: whole seconds are still useful."""
    match = re.search(r"(\d{9,})(?:\.(\d+))?", text or "")
    if not match:
        return None
    return float(f"{match.group(1)}.{match.group(2) or '0'}")


def parse_pid(text: str | None) -> int | None:
    match = re.search(r"\d+", text or "")
    return int(match.group(0)) if match else None


# --------------------------------------------------------------------------- CPU per thread

def parse_proc_stats(text: str | None) -> dict[int, tuple[str, int]]:
    """Concatenated /proc/<pid>/task/*/stat -> tid -> (name, user+system ticks).
    The name is in brackets and may itself hold spaces and brackets: cut at the last ')'."""
    threads: dict[int, tuple[str, int]] = {}
    for raw in (text or "").splitlines():
        left, right = raw.find("("), raw.rfind(")")
        if left <= 0 or right <= left:
            continue
        rest = raw[right + 1:].split()
        try:
            tid = int(raw[:left])
            # utime and stime are fields 14 and 15 of the line; `rest` starts at field 3.
            threads[tid] = (raw[left + 1:right], int(rest[11]) + int(rest[12]))
        except (ValueError, IndexError):
            continue
    return threads


def cpu_percent(before: dict, after: dict, seconds: float, hz: int = 100) -> list[dict]:
    """Share of one core each thread used, busiest first."""
    if seconds <= 0:
        return []
    rows = []
    for tid, (name, ticks) in after.items():
        delta = ticks - before.get(tid, (name, 0))[1]
        if delta > 0:
            rows.append({"thread": name, "percent": round(100.0 * delta / hz / seconds, 1)})
    return sorted(rows, key=lambda r: -r["percent"])


# --------------------------------------------------------------------------- the game's own logs

def parse_iso_utc(text: str) -> float | None:
    """.NET round-trip dates carry seven fractional digits, boot_trace uses a blank for the T."""
    match = re.match(r"(\d{4}-\d\d-\d\d)[T ](\d\d:\d\d:\d\d)(?:\.(\d+))?Z", text)
    if not match:
        return None
    try:
        base = datetime.strptime(f"{match.group(1)} {match.group(2)}", "%Y-%m-%d %H:%M:%S")
    except ValueError:
        return None
    fraction = float(f"0.{match.group(3)}") if match.group(3) else 0.0
    return base.replace(tzinfo=timezone.utc).timestamp() + fraction


@dataclass
class GameLine:
    utc: float
    day: int | None
    kind: str
    fields: dict[str, str]
    text: str


def parse_game_log(text: str | None) -> list[GameLine]:
    """performance.log / system.log: `<utc> seq=.. day=.. thread=.. KIND key=value ...`."""
    lines = []
    for raw in (text or "").splitlines():
        stamp, _, rest = raw.strip().partition(" ")
        utc = parse_iso_utc(stamp)
        if utc is None:
            continue
        pairs = dict(re.findall(r"(\w+)=(\S+)", rest))
        body = re.sub(r"^(?:(?:seq|day|thread)=\S+\s+)+", "", rest)
        kind = body.split(" ", 1)[0] if body else ""
        try:
            day = int(pairs["day"])
        except (KeyError, ValueError):
            day = None
        # `day=` appears again inside SAVE_BEGIN; the first one, from the prefix, is the clock's.
        prefix_day = re.search(r"\bday=(-?\d+)", rest)
        if prefix_day:
            day = int(prefix_day.group(1))
        lines.append(GameLine(utc, day, kind, pairs, body))
    return lines


@dataclass
class FrameWindow:
    """One 5-second summary the game writes itself: wall time between its main-loop frames."""
    start: float
    end: float
    day: int | None
    frames: int
    p95_ms: float
    max_ms: float
    speed: int
    paused: bool
    days_per_second: float
    video_bytes: int | None


def frame_windows(text: str | None) -> list[FrameWindow]:
    result = []
    for line in parse_game_log(text):
        if line.kind != "FRAME_WINDOW":
            continue
        f = line.fields
        try:
            seconds = float(f["seconds"])
            result.append(FrameWindow(
                start=line.utc - seconds, end=line.utc, day=line.day, frames=int(f["frames"]),
                p95_ms=float(f["p95_ms"]), max_ms=float(f["max_ms"]), speed=int(f["speed"]),
                paused=f["paused"].lower() == "true", days_per_second=float(f["days_per_second"]),
                video_bytes=int(f["video_bytes"]) if f.get("video_bytes", "").isdigit() else None))
        except (KeyError, ValueError):
            continue
    return result


def frame_stalls(text: str | None) -> list[tuple[float, float, str]]:
    """(utc, milliseconds, phases) of every main-loop frame the game itself found over 100 ms."""
    result = []
    for line in parse_game_log(text):
        if line.kind == "FRAME_STALL":
            try:
                result.append((line.utc, float(line.fields["frame_ms"]), line.fields.get("phases", "")))
            except (KeyError, ValueError):
                continue
    return result


def save_events(text: str | None, since: float = 0.0) -> dict:
    """What the game tried to write. A SAVE_BEGIN without its own SAVE_EXCEPTION was written."""
    begun, failed = [], 0
    for line in parse_game_log(text):
        if line.utc < since:
            continue
        if line.kind == "SAVE_BEGIN":
            begun.append(line.fields.get("slot", "?"))
        elif line.kind == "SAVE_EXCEPTION":
            failed += 1
    return {"begun": begun, "failed": failed, "written": max(0, len(begun) - failed)}


@dataclass
class BootStep:
    utc: float
    since_start_ms: int
    stage: str
    detail: str


_BOOT = re.compile(r"^\[(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d(?:\.\d+)?Z) \+(\d+)ms[^\]]*\] ([\w.]+)(?:: (.*))?$")


def parse_boot_trace(text: str | None) -> list[BootStep]:
    steps = []
    for raw in (text or "").splitlines():
        match = _BOOT.match(raw.strip())
        utc = parse_iso_utc(match.group(1)) if match else None
        if match and utc is not None:
            steps.append(BootStep(utc, int(match.group(2)), match.group(3), match.group(4) or ""))
    return steps


@dataclass
class LogcatLine:
    utc: float
    pid: int
    level: str
    tag: str
    message: str


_LOGCAT = re.compile(r"^\s*(\d{9,}\.\d+)\s+(\d+)\s+(\d+)\s+([VDIWEF])\s+(.*?)\s*: (.*)$")


def parse_logcat(text: str | None) -> list[LogcatLine]:
    """`logcat -v epoch`."""
    lines = []
    for raw in (text or "").splitlines():
        match = _LOGCAT.match(raw)
        if match:
            lines.append(LogcatLine(float(match.group(1)), int(match.group(2)), match.group(4),
                                    match.group(5), match.group(6)))
    return lines


def dof_boot_total_ms(lines: list[LogcatLine]) -> int | None:
    """`[dof-boot] total_ms=...`: how long the campaign scene took to build, by the game's count."""
    for line in reversed(lines):
        match = re.search(r"\[dof-boot\] total_ms=(\d+)", line.message)
        if match:
            return int(match.group(1))
    return None
