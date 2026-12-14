"""Search local DoF decisions without copying conversations into the repository or the index."""
import argparse
from collections import Counter
from contextlib import closing
from hashlib import blake2s
import json
from pathlib import Path
import re
import sqlite3
import sys
from urllib.parse import unquote
import uuid

ROOT = Path(__file__).resolve().parents[2]
HOME = Path.home()
INDEX = HOME / ".codex" / "dof" / ROOT.name / "references.sqlite"
SNAPSHOT = INDEX.with_name("snapshot.sqlite")
WORD = re.compile(r"[^\W_]+")
PRIVATE = re.compile(
    r"(?i)api.?key|access.?token|secret|password|authorization|bearer |credentials|"
    r"private.key|sk-[a-z0-9_-]{12}|gh[pousr]_|github_pat_|xox[baprs]-|://[^/\s]+:[^/\s]+@|"
    r"(?:[a-z0-9+/=_-]{48,})"
)


def connect(path):
    return closing(sqlite3.connect(path.as_uri() + "?mode=ro", uri=True))


def read(path):
    return path.read_text(encoding="utf-8-sig", errors="replace")


def fields(data, wanted):
    """Read only length-delimited fields on a known protobuf path. Skip unknown wire layouts."""
    i = 0

    def varint():
        nonlocal i
        x = 0
        for shift in range(0, 70, 7):
            if i >= len(data):
                raise ValueError("short field")
            value = data[i]
            i += 1
            x |= (value & 127) << shift
            if value < 128:
                return x
        raise ValueError("bad varint")

    while i < len(data):
        key = varint()
        kind = key & 7
        if kind == 0:
            varint()
        elif kind in (1, 5):
            i += 8 if kind == 1 else 4
        elif kind == 2:
            size = varint()
            end = i + size
            if end > len(data):
                raise ValueError("short data")
            if key >> 3 == wanted[0]:
                part = data[i:end]
                if len(wanted) == 1:
                    yield part.decode("utf-8")
                else:
                    yield from fields(part, wanted[1:])
            i = end
        else:
            raise ValueError("unsupported field")


def ag_text(step, payload):
    # Only visible user text and the answer. Skip metadata, tool calls and internal steps.
    return " ".join(fields(payload, {14: (19, 3, 1), 15: (20, 1)}[step]))


def chat_text(message):
    content = message.get("content", message.get("text", ""))
    if isinstance(content, str):
        return content
    return "\n".join(x.get("text", "") for x in content or []
                     if isinstance(x, dict) and x.get("type") == "text")


def words(text):
    return WORD.findall(text.casefold().replace("ё", "е"))


def token(word):
    return blake2s(word.encode(), digest_size=12).hexdigest()


def project_paths():
    # Claude's Windows directory name has each punctuation character replaced separately.
    name = re.sub(r"[^A-Za-z0-9]", "-", str(ROOT))
    parent = HOME / ".claude/projects"
    yield parent / name
    yield from parent.glob(name + "--claude-worktrees-*")


def records(stats):
    for project in project_paths():
        for p in (project / "memory").glob("*.md"):
            yield "memory", p, "", "note", read(p)
        for p in project.rglob("*.jsonl"):
            stats["claude_files"] += 1
            with p.open("rb") as stream:
                while True:
                    offset = stream.tell()
                    line = stream.readline()
                    if not line:
                        break
                    try:
                        # A sparse Windows log may have a zero-filled gap before a record.
                        if line.startswith(b"\x00"):
                            line = line.lstrip(b"\x00")
                            if not line.strip():
                                stats["claude_empty_gaps"] += 1
                                continue
                            stats["claude_gap_prefixes"] += 1
                        row = json.loads(line)
                        role = row.get("type")
                        if role in ("user", "assistant") and not row.get("isMeta"):
                            yield "claude", p, offset, role, chat_text(row["message"])
                    except (ValueError, KeyError, TypeError):
                        stats["claude_skipped"] += 1

    p = HOME / ".local/share/opencode/opencode.db"
    if p.is_file():
        with connect(p) as conn:
            sessions = conn.execute("""select id from session_v2 where project_id in
                (select id from project where lower(worktree)=lower(?))""", (ROOT.as_posix(),))
            for (sid,) in sessions:
                stats["opencode_sessions"] += 1
                for key, role, data in conn.execute("""select id,type,data from session_message
                    where session_id=? and type in ('assistant','user')""", (sid,)):
                    yield "opencode", p, key, role, chat_text(json.loads(data))
                for key, data in conn.execute("""select rowid,data from session_part
                    where session_id=? and type='text'""", (sid,)):
                    yield "opencode", p, key, "part", chat_text(json.loads(data))

    for variant in ("antigravity", "antigravity-ide"):
        base = HOME / ".gemini" / variant
        summary = base / "conversation_summaries.db"
        if not summary.is_file():
            continue
        with connect(summary) as conn:
            for sid, uris, title in conn.execute(
                    "select conversation_id,workspace_uris,title from conversation_summaries"):
                if not uris or not any(unquote(u).rstrip("/").casefold() == unquote(ROOT.as_uri()).casefold()
                                       for u in json.loads(uris)):
                    continue
                sid = str(uuid.UUID(sid))
                stats["ag_sessions"] += 1
                yield "antigravity", summary, sid, "title", title
                for p in (base / "brain" / sid).glob("*.md"):
                    yield "artifact", p, "", "note", read(p)
                p = base / "conversations" / (sid + ".db")
                if not p.is_file():
                    stats["ag_missing"] += 1
                    continue
                with connect(p) as history:
                    for idx, step, payload in history.execute("""select idx,step_type,step_payload
                            from steps where step_type in (14,15) and step_format=0"""):
                        try:
                            yield "antigravity", p, idx, "user" if step == 14 else "assistant", ag_text(step, payload)
                        except (ValueError, TypeError):
                            stats["ag_unsupported"] += 1
    for p in (HOME / ".config/opencode/skills").glob("deal-or-force-*/SKILL.md"):
        yield "rule", p, "", "note", read(p)
    for p in (ROOT / ".agents/rules").glob("*.md"):
        yield "rule", p, "", "note", read(p)


def fetch(source, path, key, role):
    p = Path(path)
    if role == "note":
        return read(p)
    if source == "claude":
        with p.open("rb") as stream:
            stream.seek(int(key))
            return chat_text(json.loads(stream.readline().lstrip(b"\x00"))["message"])
    with connect(p) as conn:
        if source == "opencode":
            sql = ("select data from session_part where rowid=?" if role == "part"
                   else "select data from session_message where id=?")
            return chat_text(json.loads(conn.execute(sql, (key,)).fetchone()[0]))
        if role == "title":
            return conn.execute("select title from conversation_summaries where conversation_id=?", (key,)).fetchone()[0]
        return ag_text(*conn.execute("select step_type,step_payload from steps where idx=?", (key,)).fetchone())


def filtered(text):
    return "\n".join("[filtered]" if PRIVATE.search(line) else line for line in text.splitlines())


def build(snapshot=False):
    target = SNAPSHOT if snapshot else INDEX
    if snapshot:
        from archive_text import protect, restore
        if target.exists():
            raise SystemExit("Keep the previous snapshot. Rename it before making another.")
    target.parent.mkdir(parents=True, exist_ok=True)
    tmp = target.with_suffix("." + uuid.uuid4().hex + ".tmp")
    stats = Counter()
    seen = set()
    try:
        with closing(sqlite3.connect(tmp)) as out:
            out.execute("create table refs(source, path, loc, role, digest)")
            out.execute("create virtual table terms using fts5(tokens,content='',detail=none)")
            if snapshot:
                out.execute("create table protected(id integer primary key, payload blob)")
            for source, p, loc, role, text in records(stats):
                if not text or not text.strip():
                    continue
                digest = token(text)
                if (source, role, digest) in seen:
                    stats["same_text"] += 1
                    continue
                seen.add((source, role, digest))
                if snapshot:
                    text = filtered(text)
                    if not text.replace("[filtered]", "").strip():
                        stats["omitted_private_only"] += 1
                        continue
                    digest = token(text)
                terms = set(words(text))
                if not terms:
                    continue
                row = out.execute("insert into refs values(?,?,?,?,?)",
                                  (source, str(p), loc, role, digest)).lastrowid
                out.execute("insert into terms(rowid,tokens) values(?,?)",
                            (row, " ".join(token(w) for w in terms)))
                if snapshot:
                    payload = protect(text)
                    if restore(payload) != text:
                        raise ValueError("Snapshot verification failed")
                    out.execute("insert into protected values(?,?)", (row, payload))
                    stats["verified"] += 1
                stats[source + "_" + role] += 1
            if not seen:
                raise SystemExit("No sources found, existing index kept")
            out.commit()
        if snapshot:
            tmp.rename(target)
        else:
            tmp.replace(target)
    finally:
        tmp.unlink(missing_ok=True)
    print(json.dumps(stats, sort_keys=True))


def excerpt(text, query):
    clean = " ".join(line for line in text.splitlines() if not PRIVATE.search(line))
    clean = " ".join(clean.split())
    norm = clean.casefold().replace("ё", "е")
    if not query.issubset(words(clean)):
        return ""
    start = max(0, norm.find(max(query, key=len)) - 95)
    return clean[start:start + 360]


def get_text(db, offline, ident, src, path, loc, who):
    if offline:
        from archive_text import restore
        return restore(db.execute("select payload from protected where id=?", (ident,)).fetchone()[0])
    return fetch(src, path, loc, who)


def open_record(ident, start, offline=False):
    if start < 0:
        raise SystemExit("Use a non-negative offset")
    with connect(SNAPSHOT if offline else INDEX) as db:
        row = db.execute("select * from refs where rowid=?", (ident,)).fetchone()
        if not row:
            raise SystemExit("Unknown reference")
        src, path, loc, who, digest = row
        text = get_text(db, offline, ident, src, path, loc, who)
    if not text or token(text) != digest:
        raise SystemExit("Source has changed. Rebuild the index.")
    clean = filtered(text)
    print(f"Local archive, {src} {who} {path} {loc}, {len(clean)} characters")
    print(clean[start:start + 3800])


def search(term, source=None, limit=4, role=None, offline=False):
    query = set(words(term))
    if not query or len(query) > 12:
        raise SystemExit("Use 1–12 words")
    path_to_db = SNAPSHOT if offline else INDEX
    if not path_to_db.is_file():
        raise SystemExit("Create the snapshot with --snapshot" if offline else "Build the index with --build")
    with connect(path_to_db) as db:
        rows = db.execute("""select r.rowid,r.* from terms join refs r on terms.rowid=r.rowid
            where terms match ? and (? is null or r.source=?) and (? is null or r.role=?)
            order by case r.role when 'note' then 0 when 'user' then 1 else 2 end, r.rowid desc
            limit 100""", (" ".join(token(w) for w in query), source, source, role, role))
        shown = 0
        for ident, src, path, loc, who, digest in rows:
            try:
                text = get_text(db, offline, ident, src, path, loc, who)
                if not text or token(text) != digest:
                    continue
                sample = excerpt(text, query)
            except (OSError, sqlite3.Error, ValueError, TypeError, KeyError):
                continue
            if sample:
                name = Path(path).name
                origin = f"{name}:{loc}" if loc != "" else str(Path(path).parent.name + "/" + name)
                print(f"[{ident} {src} {who} {origin}] {sample}")
                shown += 1
                if shown >= limit:
                    break
        if not shown:
            if offline:
                print("No readable matches in this snapshot. Try fewer words or search the live index.")
            else:
                print("No readable matches. Try fewer words, use --offline or refresh with --build.")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("query", nargs="?")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--build", action="store_true")
    mode.add_argument("--snapshot", action="store_true", help="make a separate filtered DPAPI snapshot")
    mode.add_argument("--offline", action="store_true", help="use only the snapshot, ignoring source files")
    parser.add_argument("--id", type=int, help="read one result from the current index")
    parser.add_argument("--start", type=int, default=0, help="character offset for --id")
    parser.add_argument("--source", choices=("claude", "opencode", "antigravity", "rule", "artifact", "memory"))
    parser.add_argument("--role", choices=("user", "assistant", "title", "note", "part"))
    parser.add_argument("--limit", type=int, choices=range(1, 9), default=4)
    args = parser.parse_args()
    if args.build or args.snapshot:
        build(args.snapshot)
    elif args.id is not None:
        open_record(args.id, args.start, args.offline)
    elif args.query:
        search(args.query, args.source, args.limit, args.role, args.offline)
    else:
        parser.print_help()
