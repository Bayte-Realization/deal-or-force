"""days.py <package> <out> <seconds> <step>: date strips, CPU time per thread, memory, temperature while the game runs."""
import io
import os
import subprocess
import sys
import time
from PIL import Image, ImageDraw

ADB = os.path.join(os.environ["LOCALAPPDATA"], "Android", "Sdk", "platform-tools", "adb.exe")
pkg, out, seconds, step = sys.argv[1], sys.argv[2], float(sys.argv[3]), float(sys.argv[4])
here = os.getcwd()


def sh(cmd):
    return subprocess.run([ADB, "shell", cmd], capture_output=True, text=True, encoding="utf8", errors="replace").stdout


pid = sh(f"pidof {pkg}").strip()


def threads():
    rows = {}
    for line in sh(f"cd /proc/{pid}/task && for t in *; do read -r l < $t/stat && echo \"$l\"; done 2>/dev/null").splitlines():
        a, b = line.find("("), line.rfind(")")
        if a < 0:
            continue
        f = line[b + 2:].split()
        rows[line[:a].strip()] = (line[a + 1:b], int(f[11]) + int(f[12]))
    return rows


strips, notes = [], []
t0 = time.time()
cpu0 = threads()
while True:
    t = time.time() - t0
    png = subprocess.run([ADB, "exec-out", "screencap", "-p"], capture_output=True).stdout
    img = Image.open(io.BytesIO(png)).convert("RGB").crop((1620, 15, 2240, 160)).resize((465, 109))
    ImageDraw.Draw(img).text((5, 92), f"{t:.1f} s", fill=(255, 255, 0))
    strips.append(img)
    if t >= seconds:
        break
    time.sleep(max(0, step - (time.time() - t0 - t)))
wall = time.time() - t0
cpu1 = threads()
cols = 3
rows = (len(strips) + cols - 1) // cols
sheet = Image.new("RGB", (465 * cols, 109 * rows))
for i, s in enumerate(strips):
    sheet.paste(s, (465 * (i % cols), 109 * (i // cols)))
sheet.save(os.path.join(here, out + ".jpg"), quality=80)
use = {}
for k, (name, v) in cpu1.items():
    d = v - cpu0.get(k, ("", 0))[1]
    use[name] = use.get(name, 0) + d
print(f"pid {pid} wall {wall:.1f} s, process cpu {sum(use.values()) / wall:.0f} % of one core")
for name, v in sorted(use.items(), key=lambda x: -x[1])[:10]:
    print(f"  {v / wall:6.1f} %  {name}")
mem = sh(f"dumpsys meminfo {pkg}")
for line in mem.splitlines():
    if any(k in line for k in ("TOTAL PSS", "Native Heap:", "Graphics:", "Private Other:", "Code:", "System:")):
        print(" ", line.strip()[:110])
print(" ", sh("dumpsys battery | grep temperature | head -1; dumpsys thermalservice | grep -m1 'Thermal Status'").replace("\n", " ")[:100])
