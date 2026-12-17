"""python count_sources.py REPOSITORY [COMMIT] · Python 3.9+, Git. Only tracked .rs and .cs."""
import hashlib
import pathlib
import re
import subprocess
import sys
from collections import Counter

SKIP = {".git", ".godot", ".nuget", "third_party", "thirdparty", "third-party",
        "vendor", "vendored", "external", "extern", "node_modules", "packages",
        "addons", "obj", "bin", "target", "generated"}
# A single pass skips quoted text before looking for comments. Rust lifetimes are not characters.
COMMON = r"""//|/\*|'(?:\\(?:u\{[\da-fA-F]+\}|u[\da-fA-F]{4}|x[\da-fA-F]{2}|.)|[^\\'\n])'"""
RUST = re.compile(COMMON + r'|r#*"|"')
CS = re.compile(COMMON + r'|@\$?"|"{3,}|"')
STRING_END = re.compile(r'\\[\s\S]|"')
VERBATIM_END = re.compile(r'""|"')
BLOCK = re.compile(r'/\*|\*/')


def code_lines(text, rust):
    """Physical nonblank lines after dropping comments. Interpolation expressions are approximate."""
    lexer = RUST if rust else CS
    kept, start, pos = [], 0, 0
    while match := lexer.search(text, pos):
        kind, pos = match.group(), match.end()
        if kind in ("//", "/*"):
            kept.append(text[start:match.start()])
            if kind == "//":
                end = text.find("\n", pos)
                pos = len(text) if end < 0 else end
            elif not rust:
                end = text.find("*/", pos)
                pos = len(text) if end < 0 else end + 2
                kept.append("\n" * text.count("\n", match.start(), pos))
            else:
                depth = 1
                while depth:
                    token = BLOCK.search(text, pos)
                    if not token:
                        pos = len(text)
                        break
                    pos = token.end()
                    depth += 1 if token.group() == "/*" else -1
                kept.append("\n" * text.count("\n", match.start(), pos))
            start = pos
        elif kind.startswith("'"):
            continue
        elif kind == '"' or kind.startswith("@"):
            close = STRING_END if kind == '"' else VERBATIM_END
            while token := close.search(text, pos):
                pos = token.end()
                if token.group() == '"':
                    break
            else:
                pos = len(text)
        else:
            delimiter = '"' + kind[1:-1] if rust else kind
            end = text.find(delimiter, pos)
            pos = len(text) if end < 0 else end + len(delimiter)
    kept.append(text[start:])
    return sum(bool(line.strip()) for line in "".join(kept).splitlines())


def main(repo, revision=None):
    cmd = ["git", "-C", repo]
    def git(*args):
        return subprocess.check_output(cmd + list(args))

    base = pathlib.Path(git("rev-parse", "--show-toplevel").decode().rstrip("\r\n"))
    base = base.resolve()
    cmd[2] = str(base)
    sha = git("rev-parse", "--verify", "--end-of-options", (revision or "HEAD") + "^{commit}").decode().strip()
    if revision:
        rows = git("ls-tree", "-r", "-z", "--full-tree", sha)
    else:
        rows = git("ls-files", "-z", "--stage", "--", "*.rs", "*.cs")
    excluded, files = Counter(), []
    for row in rows.split(b"\0"):
        if not row:
            continue
        header, name = row.split(b"\t", 1)
        if not name.endswith((b".cs", b".rs")):
            continue
        mode, second, third = header.split()
        if not revision and third != b"0":
            raise ValueError(f"Unmerged index entry: {name!r}")
        path = pathlib.PurePosixPath(name.decode("utf-8", "surrogateescape"))
        if mode not in (b"100644", b"100755") or SKIP.intersection(p.lower() for p in path.parts[:-1]):
            excluded["external/build/nonregular"] += 1
        elif path.name.lower().endswith((".g.cs", ".g.i.cs", ".generated.cs", ".generated.rs")):
            excluded["generated"] += 1
        else:
            files.append((name, path, third if revision else second))

    digest, totals = hashlib.sha256(), Counter()
    batch = subprocess.Popen(cmd + ["cat-file", "--batch"], stdin=subprocess.PIPE, stdout=subprocess.PIPE) if revision else None
    try:
        for name, path, oid in sorted(files):
            if batch:
                batch.stdin.write(oid + b"\n")
                batch.stdin.flush()
                obj, typ, size = batch.stdout.readline().split()
                if obj != oid or typ != b"blob":
                    raise IOError(f"Unexpected git object for {path}")
                data = batch.stdout.read(int(size))
                if len(data) != int(size) or batch.stdout.read(1) != b"\n":
                    raise IOError(f"Incomplete git blob for {path}")
            else:
                file = base / path
                if file.is_symlink() or not file.is_file() or not file.resolve().is_relative_to(base):
                    excluded["missing/symlink"] += 1
                    continue
                data = file.read_bytes()
            if b"\0" in data:
                excluded["binary/NUL"] += 1
                continue
            text = data.decode("utf-8-sig", "replace")
            if re.search(r"(?im)^\s*(?://|/\*)\s*<auto-?generated\b", text[:1024]):
                excluded["generated"] += 1
                continue
            digest.update(name + b"\0" + hashlib.sha256(data).digest())
            part = "production" if name.startswith((b"Scripts/", b"native/dof_kernels/src/")) else \
                   "tools" if name.startswith(b"Tools/") else "other"
            rust = path.suffix == ".rs"
            counts = (1, code_lines(text, rust), len(data))
            for group in (part, "all"):
                for metric, value in zip(("files", "code", "bytes"), counts):
                    totals[group, metric, rust] += value
    finally:
        if batch:
            batch.stdin.close()
            batch.stdout.close()
            if batch.wait() != 0:
                raise RuntimeError("git cat-file failed")

    print(("Commit objects " if revision else "Tracked working files, HEAD ") + sha)
    print("Source digest SHA256", digest.hexdigest())
    print("production = Scripts/ + native/dof_kernels/src/ (includes inline tests)")
    print("tools = Tools/ including tests, verification and launcher. other = remaining tracked sources.")
    print("Physical code lines exclude blanks and approximate comments. Bytes include comments, BOM and line endings.")
    print("Rust share = Rust / (Rust + C#) by metric. No inference about gameplay coverage or port completion.")
    print("group       metric        Rust          C#    combined   Rust %")
    for group in ("production", "tools", "other", "all"):
        for metric in ("files", "code", "bytes"):
            r, c = (totals[group, metric, lang] for lang in (True, False))
            share = f"{100 * r / (r + c):.4f}" if r + c else "-"
            print(f"{group:11} {metric:6} {r:11} {c:11} {r+c:11} {share:>8}")
    print("Excluded:", dict(excluded))


if __name__ == "__main__":
    if len(sys.argv) not in (2, 3):
        raise SystemExit("Usage: python count_sources.py REPOSITORY [COMMIT]")
    main(*sys.argv[1:])
