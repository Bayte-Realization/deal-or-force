"""Stage and review a fresh Deal or Force Windows QA extraction (Python 3.13+)."""

import argparse
import hashlib
import json
import os
import re
import shutil
import stat
import sys
import uuid
import zipfile
from contextlib import ExitStack
from pathlib import Path

if sys.platform != "win32" or sys.version_info < (3, 13):
    raise SystemExit("Requires Windows and Python 3.13 or newer")
from winfiles import locked

DATA = "data_DealOrForce_windows_x86_64"
RUNTIME = {"DealOrForce.deps.json", "DealOrForce.runtimeconfig.json"}
PLAYER = {"Deal or Force.exe", "Deal or Force.pck", "Deal or Force Launcher.exe"}
MARKER = ".dof-qa-v1.json"
MODES = ("r2r", "preview")
RESERVE = 256 * 1024**2


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def local(path):
    path = Path(path)
    require(path.is_absolute() and re.fullmatch("[A-Za-z]:", path.drive)
            and ".." not in path.parts and not os.path.isreserved(path), "expected a local absolute path")
    return path


def pin(stack, folder):
    for path in (*reversed(folder.parents), folder):
        info = stack.enter_context(locked(path, "directory"))
    return info.identity


def digest(source, dest=None):
    h = hashlib.sha256()
    while chunk := source.read(1024 * 1024):
        if dest is not None:
            dest.write(chunk)
        h.update(chunk)
    return h.hexdigest()


def outputs(package, mode):
    """Derive destinations exclusively from the ZIP. No caller-supplied deletion list."""
    require(mode in MODES, "unknown layout")
    names, roots, result = set(), set(), {}
    for item in package.infolist():
        name = item.orig_filename.replace("\\", "/")
        parts = name.removesuffix("/").split("/")
        require(all(p not in ("", ".", "..") and ":" not in p and not os.path.isreserved(p) for p in parts),
                f"unsafe ZIP name {name!r}")
        require(not item.external_attr & 0x400 and
                stat.S_IFMT(item.external_attr >> 16) in (0, stat.S_IFREG, stat.S_IFDIR),
                f"link or special member {name!r}")
        key = "/".join(parts).casefold()
        require(key not in names, f"duplicate ZIP name {name!r}")
        names.add(key)
        roots.add(parts.pop(0))
        if item.is_dir():
            continue
        require(parts and len(parts) < 64 and not item.flag_bits & 1, f"invalid ZIP layout {name!r}")
        rel = "/".join(parts)
        runtime = (len(parts) == 2 and parts[0] == DATA and
                   (parts[1].lower().endswith(".dll") or parts[1] in RUNTIME))
        if mode == "preview" or runtime:
            result[rel] = (item, runtime or rel in PLAYER)
    require(len(roots) == 1 and f"{DATA}/DealOrForce.dll" in result, "missing Windows runtime")
    if mode == "preview":
        require({"Deal or Force.exe", "Deal or Force.pck"} <= result.keys(), "missing Windows player")
    return result


def proof(stack, archive):
    archive = local(archive)
    require(archive.suffix.lower() == ".zip", "expected external ZIP")
    pin(stack, archive.parent)
    handle = stack.enter_context(locked(archive, "proof"))
    fingerprint = [str(archive), handle.identity, digest(handle.stream)]
    return stack.enter_context(zipfile.ZipFile(handle.stream)), fingerprint


def encode(value):
    return json.dumps(value, sort_keys=True, ensure_ascii=False).encode("utf-8")


def prepare(parent, archive, mode):
    parent = local(parent)
    with ExitStack() as stack:
        pin(stack, parent)
        require(not any((p / "project.godot").exists() or (p / MARKER).exists()
                        for p in (parent, *parent.parents)), "choose a scratch parent outside the project and other runs")
        run = parent / ("qa-" + uuid.uuid4().hex)
        run.mkdir()
        identity = stack.enter_context(locked(run, "directory")).identity
        files = {}
        try:
            package, source = proof(stack, archive)
            plan = outputs(package, mode)
            size = sum((i.file_size + 4095) // 4096 * 4096 for i, _ in plan.values())
            require(len(plan) <= 50000 and size + RESERVE <= shutil.disk_usage(run).free,
                    "insufficient space for extraction and reserve or too many files")
            base = run / mode
            folders = {}
            for rel, (item, eligible) in plan.items():
                target = base / rel
                path = run
                for part in target.relative_to(run).parent.parts:
                    path /= part
                    if path in folders:
                        continue
                    path.mkdir()
                    folders[path] = stack.enter_context(locked(path, "directory")).identity
                with package.open(item) as src, locked(target, "create") as out:
                    sha = digest(src, out.stream)
                    files[rel] = [item.file_size]
                    if eligible:
                        files[rel].extend((sha, out.identity, folders[target.parent]))
            with locked(run / MARKER, "create") as marker:
                manifest = dict(root=str(run), identity=identity, marker=marker.identity, mode=mode,
                                archive=source, base=folders[base], files=files)
                marker.stream.write(encode(manifest))
            return dict(status="ready", run=str(run), archive=source[0], files=len(files))
        except Exception as error:
            report = run / ("failed-" + uuid.uuid4().hex + ".json")
            with locked(report, "create") as out:
                out.stream.write(encode(dict(error=str(error), created=files)))
            raise ValueError(f"{error} (retained failure report {report})") from error


def review(run, archive, apply=None, details=False):
    run, archive = local(run), local(archive)
    require(re.fullmatch(r"qa-[0-9a-f]{32}", run.name) and not archive.is_relative_to(run),
            "expected a generated run and a separate ZIP")
    before = shutil.disk_usage(run.drive + "\\").free
    with ExitStack() as stack:
        root_id = pin(stack, run)
        marker = stack.enter_context(locked(run / MARKER, "proof"))
        raw = marker.stream.read(32 * 1024**2 + 1)
        require(len(raw) <= 32 * 1024**2, "oversized marker")
        record = json.loads(raw)
        require(record["root"] == str(run) and record["identity"] == root_id
                and record["marker"] == marker.identity, "replaced root or marker")
        token = hashlib.sha256(raw).hexdigest()
        require(apply is None or token == apply, "receipt mismatch, review the run again")
        package, source = proof(stack, archive)
        require(record["archive"] == source, "ZIP changed or replaced")
        plan = outputs(package, record["mode"])
        files = record["files"]
        require(isinstance(files, dict) and plan.keys() == files.keys(), "manifest does not match archive")
        base = run / record["mode"]
        base_id = stack.enter_context(locked(base, "directory")).identity
        require(record["base"] == base_id, "replaced extraction directory")
        runtime_id = stack.enter_context(locked(base / DATA, "directory")).identity

        # Keep every candidate open until the entire group has passed. A live client
        # or a changed member vetoes the group before any file is marked for deletion.
        chosen = []
        with ExitStack() as handles:
            for rel, (item, eligible) in plan.items():
                if not eligible:
                    continue
                target = base / rel
                try:
                    file = handles.enter_context(locked(target, "candidate"))
                    size, sha, identity, directory = files[rel]
                    require(identity == file.identity and directory == (base_id if target.parent == base else runtime_id),
                            "replaced file or directory")
                    require(os.fstat(file.stream.fileno()).st_size == size == item.file_size, "size changed")
                    with package.open(item) as src:
                        require(digest(file.stream) == sha == digest(src), "content differs from ZIP")
                    chosen.append((rel, file))
                except (OSError, ValueError) as error:
                    raise ValueError(f"keep group: {rel}: {error}") from error
            result = dict(status="applied" if apply else "dry-run", run=str(run),
                          candidates=len(chosen), allocated_bytes=sum(f.allocated for _, f in chosen),
                          retained_archive_entries=len(plan) - len(chosen), free_before=before,
                          reason="only unchanged player binaries and runtime outputs verified against ZIP")
            if details:
                result["allocation_by_file"] = {name: f.allocated for name, f in chosen}
            if apply is None:
                result["receipt"] = token
            else:
                # Windows can still reject disposition of a mapped executable
                # after opening it. Try images first and stop on any OS failure.
                for count, (name, file) in enumerate(sorted(chosen, key=lambda row: not row[0].endswith(".exe"))):
                    try:
                        file.discard()
                    except (OSError, ValueError) as error:
                        raise ValueError(f"stopped at {name} after marking {count} outputs: {error}") from error
        result["free_after"] = shutil.disk_usage(run).free
        return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    subs = parser.add_subparsers(dest="command", required=True)
    new = subs.add_parser("prepare")
    new.add_argument("parent")
    new.add_argument("archive")
    new.add_argument("--mode", choices=MODES, required=True)
    inspect = subs.add_parser("review", allow_abbrev=False)
    inspect.add_argument("run")
    inspect.add_argument("archive")
    inspect.add_argument("--details", action="store_true")
    inspect.add_argument("--apply", metavar="RECEIPT")
    args = vars(parser.parse_args())
    action = prepare if args.pop("command") == "prepare" else review
    try:
        print(json.dumps(action(**args), ensure_ascii=False, indent=2))
    except (OSError, ValueError, KeyError, TypeError, RuntimeError, zipfile.BadZipFile) as error:
        print(json.dumps({"status": "stopped", "reason": str(error)}, ensure_ascii=False), file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
