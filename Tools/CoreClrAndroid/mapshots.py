"""mapshots.py <package> <out folder> <step> [...]: the same pictures and numbers of the map, twice.

Drives a running test app through adb so a change to the map can be shown before and after from the
same places. Steps, in the order given:

  start            stop the app, start it, tap "Continue" on the main menu, wait for the world
  shots            fly to each point of POINTS with the console (`camera LAT LON DISTANCE`), save a PNG
  console:<text>   type a console command and save a picture of its answer, e.g. "console:memory 30"
  frames:<label>   frames.py for 40 s at rest and 40 s swiping, at the speed already set
  swipe:<label>,<seconds>   frames.py while swiping only, for as long as asked
  speed:<n>        press the digit: the speed changes, a paused clock stays paused
  pause            press space: pause or let time run
  mem              dumpsys meminfo: total PSS and its graphics part
  wait:<seconds>

Read-only for the game's saves: it never saves and never touches another package.
"""
import os
import subprocess
import sys
import time

ADB = os.path.join(os.environ["LOCALAPPDATA"], "Android", "Sdk", "platform-tools", "adb.exe")
HERE = os.path.dirname(os.path.abspath(__file__))
# Name, latitude, longitude, distance (5.25 closest, 24 farthest).
POINTS = [
    ("alps_po_close", 45.6, 9.6, 5.6),
    ("alps_po", 45.6, 9.6, 6.6),
    ("himalaya", 29.5, 84.0, 6.6),
    ("donbass_close", 48.2, 37.8, 5.6),
    ("europe_far", 50.0, 12.0, 11.0),
    ("globe", 30.0, 60.0, 20.0),
]


def sh(cmd, text=True):
    return subprocess.run([ADB, "shell", cmd], capture_output=True, text=text, encoding="utf8" if text else None, errors="replace" if text else None).stdout


def key(code):
    sh(f"input keyevent {code}")


def console(command):
    """Grave opens the console with its line focused; Escape leaves the line, a second one closes it."""
    key(68)
    time.sleep(0.8)
    sh("input text '" + command.replace(" ", "%s") + "'")
    time.sleep(0.3)
    key(66)
    time.sleep(0.5)


def close_console():
    key(111)
    time.sleep(0.3)
    key(111)
    time.sleep(0.5)


def shot(path):
    png = subprocess.run([ADB, "exec-out", "screencap", "-p"], capture_output=True).stdout
    with open(path, "wb") as f:
        f.write(png)


def main():
    pkg, out = sys.argv[1], sys.argv[2]
    os.makedirs(out, exist_ok=True)
    for step in sys.argv[3:]:
        name, _, arg = step.partition(":")
        if name == "start":
            sh(f"am force-stop {pkg}")
            time.sleep(1)
            sh("input keyevent 224; wm dismiss-keyguard")
            sh(f"monkey -p {pkg} -c android.intent.category.LAUNCHER 1")
            time.sleep(28)
            sh("input tap 448 525")
            time.sleep(float(arg or 90))
        elif name == "shots":
            for label, lat, lon, distance in POINTS:
                console(f"camera {lat} {lon} {distance}")
                close_console()
                time.sleep(4)
                shot(os.path.join(out, f"{arg + '_' if arg else ''}{label}.png"))
        elif name == "console":
            console(arg)
            time.sleep(1.5)
            shot(os.path.join(out, "console_" + "".join(c if c.isalnum() else "_" for c in arg)[:40] + ".png"))
            close_console()
        elif name == "speed":
            key(7 + int(arg))
            time.sleep(1)
        elif name == "pause":
            key(62)
            time.sleep(1)
        elif name == "frames":
            for mode in ("rest", "swipe"):
                cmd = [sys.executable, os.path.join(HERE, "frames.py"), pkg, "40"] + (["swipe"] if mode == "swipe" else [])
                print(f"{arg} {mode}: " + subprocess.run(cmd, capture_output=True, text=True).stdout.strip(), flush=True)
        elif name == "swipe":
            label, _, seconds = arg.partition(",")
            cmd = [sys.executable, os.path.join(HERE, "frames.py"), pkg, seconds or "60", "swipe"]
            print(f"{label} swipe: " + subprocess.run(cmd, capture_output=True, text=True).stdout.strip(), flush=True)
        elif name == "mem":
            for line in sh(f"dumpsys meminfo {pkg}").splitlines():
                if any(k in line for k in ("TOTAL PSS", "Native Heap:", "Graphics:", "GL mtrack", "EGL mtrack", "Java Heap:", "Private Other:")):
                    print(f"{arg} " + " ".join(line.split())[:120], flush=True)
            print(f"{arg} " + sh("dumpsys battery | grep -m1 temperature").strip(), flush=True)
        elif name == "wait":
            time.sleep(float(arg))
        else:
            sys.exit("unknown step " + step)


if __name__ == "__main__":
    main()
