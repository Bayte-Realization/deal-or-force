"""frames.py <package> <seconds> [swipe]: time between presented frames from SurfaceFlinger."""
import os
import subprocess
import sys
import threading
import time

ADB = os.path.join(os.environ["LOCALAPPDATA"], "Android", "Sdk", "platform-tools", "adb.exe")
pkg, seconds, swipe = sys.argv[1], float(sys.argv[2]), len(sys.argv) > 3


def sh(cmd):
    return subprocess.run([ADB, "shell", cmd], capture_output=True, text=True, encoding="utf8", errors="replace").stdout


layers = [l.strip() for l in sh("dumpsys SurfaceFlinger --list").splitlines() if pkg in l and "SurfaceView" in l and "BLAST" in l]
if not layers:
    layers = [l.strip() for l in sh("dumpsys SurfaceFlinger --list").splitlines() if pkg in l]
layer = layers[-1]
if layer.startswith("RequestedLayerState{"):
    layer = layer[len("RequestedLayerState{"):].split(" parentId")[0]
sh(f"dumpsys SurfaceFlinger --latency-clear '{layer}'")
stop = False


def swiping():
    while not stop:
        sh("input swipe 900 600 1500 600 900; input swipe 1500 600 900 600 900")


if swipe:
    threading.Thread(target=swiping, daemon=True).start()
seen = set()
t0 = time.time()
while time.time() - t0 < seconds:
    time.sleep(1.2)
    for line in sh(f"dumpsys SurfaceFlinger --latency '{layer}'").splitlines()[1:]:
        f = line.split()
        if len(f) == 3 and 0 < int(f[1]) < 1 << 62:
            seen.add(int(f[1]))
stop = True
t = sorted(seen)
gaps = sorted((b - a) / 1e6 for a, b in zip(t, t[1:]))
if len(gaps) < 20:
    print("too few frames", len(gaps), layer)
    sys.exit()
at = lambda q: gaps[min(len(gaps) - 1, int(len(gaps) * q))]
span = (t[-1] - t[0]) / 1e9
print(f"frames {len(gaps)} in {span:.1f} s = {len(gaps) / span:.1f} fps; median {at(.5):.1f}, p95 {at(.95):.1f}, p99 {at(.99):.1f}, worst {gaps[-1]:.0f} ms; "
      f"over 50 ms: {sum(g > 50 for g in gaps)}")
