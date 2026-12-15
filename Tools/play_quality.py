"""Local indicators for the Google Play *games* preview. No device state changes."""

import argparse
from collections import defaultdict
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import time
import zipfile


SOURCE = "https://support.google.com/googleplay/android-developer/answer/18852573?hl=en"
# Inclusive lower bounds of Total Memory, foreground GB, service/background GB.
TIERS = (
    (0, None, None),
    (3200, 2.25, 2.0),
    (4800, 2.75, 2.5),
    (6800, 3.5, 2.75),
    (9216, 4, 3.2),
    (14336, 5, 3.5),
    (18432, None, None),
)
BITMAP_MB = {"foreground": None, "service": 200, "background": 200, "cached": 400}
DEX_TRIGGER = 50_000_000  # decimal MB, conservative local screen


def inspect_bundle(path):
    with zipfile.ZipFile(path) as archive:
        dex = [{"entry": entry.filename, "bytes": entry.file_size}
               for entry in archive.infolist()
               if re.fullmatch(r"[^/]+/dex/[^/]+\.dex", entry.filename)]
    if not dex or any(entry["bytes"] == 0 for entry in dex):
        raise ValueError(f"{path}: missing or empty module DEX in AAB")
    total = sum(entry["bytes"] for entry in dex)
    return {
        "bundle": path.name, "bundle_bytes": path.stat().st_size,
        "uncompressed_dex": dex, "dex_bytes": total,
        "above_game_dex_threshold": total > DEX_TRIGGER,
        "minimum_pct_per_available_metric": 25 if total > DEX_TRIGGER else None,
        "obfuscation_pct": None, "optimization_pct": None, "shrinking_pct": None,
        "confirm_in": "Play Console / App bundle explorer",
    }


def proc_kib(contents, field):
    match = re.search(rf"^{field}:\s*(\d+)\s+kB\s*$", contents, re.MULTILINE)
    if not match:
        raise ValueError(f"unavailable /proc field {field}")
    return int(match[1])


def sample_device(adb, package, state, samples, interval):
    if not re.fullmatch(r"[a-zA-Z0-9_]+(?:\.[a-zA-Z0-9_]+)+", package):
        raise ValueError("invalid Android package")

    def shell(*args):
        result = subprocess.run([*adb, "shell", *args], capture_output=True, timeout=10,
                                text=True, encoding="utf-8", errors="replace")
        if result.returncode:
            raise ValueError(result.stderr.strip() or f"ADB {args[0]} failed for {package}")
        return result.stdout.strip()

    pid = shell("pidof", package)
    if not re.fullmatch(r"[0-9]+", pid):
        raise ValueError(f"expected one running main process of {package}")
    mem = proc_kib(shell("cat", "/proc/meminfo"), "MemTotal")
    model = shell("getprop", "ro.product.model")
    rows = []
    for i in range(samples):
        if i:
            time.sleep(interval)
        status = shell("cat", f"/proc/{pid}/status")
        rows.append({
            "utc": datetime.now(timezone.utc).isoformat(timespec="milliseconds"),
            "model": model, "package": package, "pid": int(pid),
            "state": state, "total_kib": mem,
            "rss_anon_kib": proc_kib(status, "RssAnon"),
            "swap_kib": proc_kib(status, "VmSwap"),
        })
    if shell("pidof", package) != pid:
        raise ValueError("process changed during sampling")
    return rows


def summarize(rows):
    groups = defaultdict(list)
    for row in rows:
        state = row["state"]
        if state not in BITMAP_MB or any(
                type(row[k]) is not int or row[k] < 0
                for k in ("total_kib", "rss_anon_kib", "swap_kib")) or not row["total_kib"]:
            raise ValueError("invalid sample")
        tier = next(t for t in reversed(TIERS) if row["total_kib"] >= t[0] * 1024)
        groups[row["package"], tier, state].append(row["rss_anon_kib"] + row["swap_kib"])

    for (package, (lower, foreground, background), state), values in sorted(groups.items()):
        limit = {"foreground": foreground, "service": background,
                 "background": background, "cached": None}[state]
        values.sort()
        # Nearest rank over local observations. Sum within each observation first.
        p90 = values[(9 * len(values) - 1) // 10]
        yield {
            "package": package, "total_memory_tier_lower_mb": lower, "state": state,
            "observations": len(values), "local_p90_kib": p90, "peak_kib": values[-1],
            "dynamic_limit_gb": limit,
            "local_p90_over_limit": p90 * 1024 > limit * 1_000_000_000 if limit else None,
            "bitmap_limit_mb": BITMAP_MB[state], "bitmap_usage_mb": None,
        }


def adb_path():
    sdk = os.getenv("ANDROID_HOME") or os.getenv("ANDROID_SDK_ROOT")
    if not sdk and os.getenv("LOCALAPPDATA"):
        sdk = Path(os.environ["LOCALAPPDATA"]) / "Android" / "Sdk"
    if sdk and (Path(sdk) / "platform-tools" / "adb.exe").is_file():
        return str(Path(sdk) / "platform-tools" / "adb.exe")
    return shutil.which("adb") or "adb"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--aab", type=Path)
    parser.add_argument("--package", help="already-running Android main process to sample")
    parser.add_argument("--state", choices=BITMAP_MB, help="manual label, service = user-perceived")
    parser.add_argument("--samples", type=int, default=1)
    parser.add_argument("--interval", type=float, default=1, help="seconds between readings")
    parser.add_argument("--adb", default=adb_path())
    parser.add_argument("--serial")
    parser.add_argument("--read", action="append", type=Path, default=[],
                        help="include samples from an earlier JSON report, repeatable")
    parser.add_argument("--output", type=Path, help="write a new JSON file instead of stdout")
    args = parser.parse_args()
    if not (args.aab or args.package or args.read):
        parser.error("supply --aab, --package with --state, or --read")
    if bool(args.package) != bool(args.state):
        parser.error("--package and --state must be used together")
    if args.samples < 1 or not 0 <= args.interval <= 3600:
        parser.error("use positive --samples and --interval between 0 and 3600")
    report = {"source": SOURCE, "scope": "Local game checks only. Confirm in Play Console."}
    try:
        if args.aab:
            report["dex"] = inspect_bundle(args.aab)
        if args.package or args.read:
            rows = []
            for path in args.read:
                rows.extend(json.loads(path.read_text(encoding="utf-8"))["samples"])
            if args.package:
                adb = [args.adb] + (["-s", args.serial] if args.serial else [])
                rows.extend(sample_device(adb, args.package, args.state, args.samples, args.interval))
            if not rows:
                raise ValueError("no measurements")
            report["method"] = (
                "Manually labelled main-process RssAnon + VmSwap. Total Memory tiers use "
                "MemTotal / 1024, limits use decimal GB. Local nearest rank, no bitmap data. "
                "Check daily P90 over seven days and bitmap usage in Android vitals.")
            report["groups"] = list(summarize(rows))
            report["samples"] = rows
        result = json.dumps(report, indent=2, ensure_ascii=False)
        if args.output:
            with args.output.open("x", encoding="utf-8") as file:
                file.write(result + "\n")
        else:
            print(result)
    except (OSError, ValueError, TypeError, KeyError, zipfile.BadZipFile, subprocess.TimeoutExpired) as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
