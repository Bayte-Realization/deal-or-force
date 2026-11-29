"""Runs every variant in turn, several rounds, and prints the median of the rounds' medians.

Interleaved on purpose: a machine that slows down for a minute slows every language alike.
  python run.py pc <folder> [rounds]      python run.py phone <folder> [rounds] [cpu mask]
"""
import re
import statistics
import subprocess
import sys
import time
from collections import defaultdict

where, folder = sys.argv[1], sys.argv[2]
rounds = int(sys.argv[3]) if len(sys.argv) > 3 else 5
mask = sys.argv[4] if len(sys.argv) > 4 else "80"
ADB = None
if where == "phone":
    import os
    ADB = os.path.expandvars(r"%LOCALAPPDATA%\Android\Sdk\platform-tools\adb.exe")
R = "/data/local/tmp/dofbench"


def shell(command):
    return subprocess.run([ADB, "shell", command], capture_output=True, text=True, timeout=300).stdout


def jobs():
    if where == "pc":
        for name in ("c_gcc", "c_clang", "rust", "nim", "nim_clang", "zig", "odin"):
            yield name, lambda n=name: subprocess.run([f"{folder}/pc/driver.exe", f"{folder}/pc/{n}.dll", f"{folder}/graph.bin", "4"],
                                                      capture_output=True, text=True, timeout=300).stdout
        yield "cs", lambda: subprocess.run(["dotnet", f"{folder}/cs/bin/LanguageBench/release/LanguageBench.dll", f"{folder}/graph.bin"],
                                           capture_output=True, text=True, timeout=300).stdout
    else:
        for name in ("c_clang", "rust", "nim", "zig", "odin"):
            yield name, lambda n=name: shell(f"cd {R} && taskset {mask} ./driver ./{n}.so graph.bin")
        for key, lib, label in (("mono.android", "libmonosgen-2.0.so", "cs-mono"), ("android", "libcoreclr.so", "cs-coreclr")):
            yield label, lambda k=key, l=lib, b=label: shell(
                f"cd {R} && export LD_LIBRARY_PATH={R}/rt_{k} && taskset {mask} ./host {R}/rt_{k} {R}/rt_{k}/{l} "
                f"{R}/rt_{k}/LanguageBench.dll {R}/graph.bin {R}/{b}.txt >/dev/null; cat {b}.txt")


seen = defaultdict(list)
hashes = defaultdict(set)
for r in range(rounds):
    for label, job in jobs():
        text = job()
        for line in text.splitlines():
            m = re.match(r"(?:(game|safe|unsafe|scalar|vector)\s+)?(df\d|num).*med=([\d.]+).*hash=(\w+)", line)
            if m:
                kind = f"{label} {m.group(1)}" if m.group(1) else label
                seen[(kind, m.group(2))].append(float(m.group(3)))
                hashes[m.group(2)].add(m.group(4))
        if where == "phone":
            time.sleep(2)
    if where == "phone":
        heat = shell("dumpsys thermalservice | grep -m1 'Thermal Status'; cat /sys/class/power_supply/battery/temp").split()
        print("round", r + 1, "heat", heat, flush=True)

kinds = sorted({k for k, _ in seen})
tests = ["df0", "df1", "df2", "num"]
print(f"{'':18}" + "".join(f"{t:>12}" for t in tests) + "   spread df1")
for k in kinds:
    row = [statistics.median(seen[(k, t)]) if seen[(k, t)] else float("nan") for t in tests]
    d = seen[(k, "df1")] or seen[(k, "num")]
    print(f"{k:18}" + "".join(f"{v:12.1f}" for v in row) + f"   {min(d):.0f}-{max(d):.0f}")
print("results identical:", {t: len(h) == 1 for t, h in hashes.items()})
