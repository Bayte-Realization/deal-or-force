"""Compare the game JSON in a Windows export ZIP, an Android APK and optionally game/."""
import argparse
import hashlib
import shutil
import sys
import tempfile
from pathlib import Path
from zipfile import ZipFile


def inventory(entries, read, normalize=False):
    result = {}
    seen = set()
    for name, handle in entries:
        if not name.lower().endswith(".json"):
            continue
        if not name or "\\" in name or any(k in ("", ".", "..") for k in name.split("/")):
            raise ValueError(f"Bad game path {name!r}")
        if name.casefold() in seen:
            raise ValueError(f"Duplicate or case collision {name!r}")
        seen.add(name.casefold())
        data = read(handle)
        if normalize:
            data = data.replace(b"\r\n", b"\n")
        result[name] = hashlib.sha256(data).digest()
    if not result:
        raise ValueError("No game JSON found")
    return result


def compare(left, right, pair):
    missing = sorted(left.keys() - right.keys())
    extra = sorted(right.keys() - left.keys())
    changed = sorted(k for k in left.keys() & right.keys() if left[k] != right[k])
    print(f"{pair}   {len(left)} / {len(right)}   missing={len(missing)} extra={len(extra)} changed={len(changed)}")
    for label, paths in (("missing", missing), ("extra", extra), ("changed", changed)):
        for path in paths[:12]:
            print(f"  {label} {path}")
    return not (missing or extra or changed)


def check(windows, android, game=None):
    with ZipFile(windows) as pc:
        roots = [x.filename[:-len("Deal or Force.exe")] for x in pc.infolist()
                 if x.filename.split("/")[-1] == "Deal or Force.exe"]
        if len(roots) != 1:
            raise ValueError("Expected one Windows game executable")
        prefix = roots[0] + "game/"
        entries = [(x.filename[len(prefix):], x) for x in pc.infolist() if x.filename.startswith(prefix)]
        strict = inventory(entries, pc.read)
        source_form = inventory(entries, pc.read, True) if game else None

    with ZipFile(android) as apk, tempfile.TemporaryFile() as fs:
        [asset] = [x for x in apk.infolist() if x.filename == "assets/android_game_fs.zip"]
        with apk.open(asset) as f:
            shutil.copyfileobj(f, fs)
        fs.seek(0)
        with ZipFile(fs) as core:
            mobile = inventory(((x.filename, x) for x in core.infolist()), core.read)
    ok = compare(strict, mobile, "Windows / Android (bytes)")
    if game:
        paths = ((x.relative_to(game).as_posix(), x) for x in game.rglob("*")
                 if x.suffix.lower() == ".json" and x.is_file())
        source = inventory(paths, Path.read_bytes, True)
        ok = compare(source_form, source, "Windows / game (LF)") and ok
    return ok


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("windows", type=Path)
    parser.add_argument("android", type=Path)
    parser.add_argument("--game", type=Path, help="Compare source data, allowing CRLF vs LF only")
    args = parser.parse_args()
    sys.exit(0 if check(args.windows, args.android, args.game) else 1)
