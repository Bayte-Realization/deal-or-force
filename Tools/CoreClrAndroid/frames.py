"""frames.py <package> <seconds> [swipe]: time between presented frames from SurfaceFlinger.

Where the phone shows its card's counters (Samsung: /sys/kernel/gpu) it also prints how busy the card
was, at what clock, and how many million of its cycles a frame took. A hot phone lowers the clock by a
third and more, so frames per second alone compare the clocks, not the pictures: two builds are compared
by the cycles a frame takes.
"""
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
GPU = "/sys/kernel/gpu/gpu_busy"
counters = subprocess.Popen([ADB, "shell", f"while [ -r {GPU} ]; do echo $(cat {GPU}) $(cat /sys/kernel/gpu/gpu_clock); sleep 0.1; done"],
                            stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True, encoding="utf8", errors="replace")
card = []


def counting():
    for line in counters.stdout:
        f = line.replace("%", " ").split()
        if len(f) == 2 and all(x.isdigit() for x in f):
            card.append((int(f[0]) / 100, int(f[1]) / 1000))


threading.Thread(target=counting, daemon=True).start()
seen = set()
t0 = time.time()
while time.time() - t0 < seconds:
    time.sleep(1.2)
    for line in sh(f"dumpsys SurfaceFlinger --latency '{layer}'").splitlines()[1:]:
        f = line.split()
        if len(f) == 3 and 0 < int(f[1]) < 1 << 62:
            seen.add(int(f[1]))
stop = True
counters.kill()
t = sorted(seen)
gaps = sorted((b - a) / 1e6 for a, b in zip(t, t[1:]))
if len(gaps) < 20:
    print("too few frames", len(gaps), layer)
    sys.exit()
at = lambda q: gaps[min(len(gaps) - 1, int(len(gaps) * q))]
span = (t[-1] - t[0]) / 1e9
told = (f"frames {len(gaps)} in {span:.1f} s = {len(gaps) / span:.1f} fps; median {at(.5):.1f}, p95 {at(.95):.1f}, p99 {at(.99):.1f}, worst {gaps[-1]:.0f} ms; "
        f"over 50 ms: {sum(g > 50 for g in gaps)}")
if len(card) >= 10:
    busy, clock = sum(b for b, _ in card) / len(card), sum(c for _, c in card) / len(card)
    told += f"; card busy {busy:.0%} at {clock:.0f} MHz, {sum(b * c for b, c in card) / len(card) / (len(gaps) / span):.2f} million cycles a frame"
print(told)
