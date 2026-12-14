"""Local per-project counts. No chat text, prompts, paths or credentials in the report."""
from collections import Counter
import json
from pathlib import Path
import sqlite3
import sys

ROOT = Path(__file__).resolve().parents[2]
HOME = Path.home()


def codex(path):
    with path.open("rb") as stream:
        try:
            meta = json.loads(stream.readline())["payload"]
            if Path(meta.get("cwd", "")) != ROOT:
                return
        except (ValueError, KeyError):
            return
        counts = Counter()
        first = last = None
        for line in stream:
            try:
                item = json.loads(line)
            except ValueError:
                counts["partial"] += 1
                continue
            p = item.get("payload") or {}
            if not isinstance(p, dict):
                continue
            kind = p.get("type")
            if item.get("type") == "event_msg" and kind == "token_count":
                record = (p.get("info") or {}).get("total_token_usage")
                if record:
                    first = first or record
                    last = record
            if item.get("type") != "response_item":
                continue
            if kind in ("function_call_output", "custom_tool_call_output"):
                output = p.get("output", "")
                blocks = output if isinstance(output, list) else [output]
                n = 0
                for block in blocks:
                    if isinstance(block, str):
                        n += len(block)
                    elif isinstance(block, dict):
                        n += len(block.get("text") or "")
                        if "image" in block.get("type", ""):
                            counts["images"] += 1
                counts["outputs"] += 1
                counts["chars"] += n
                counts["over_8000"] += int(n > 8000)
                counts["chars_over_8000"] += n if n > 8000 else 0
                counts["excess_if_4000"] += max(0, n - 4000)
                counts["excess_if_8000"] += max(0, n - 8000)
        if last:
            # A resumed log can start with inherited totals. Compare the two snapshots.
            for k in ["input_tokens", "cached_input_tokens", "output_tokens", "reasoning_output_tokens"]:
                counts[k] = last.get(k, 0) - first.get(k, 0)
        print("Codex", path.name[8:27], json.dumps(counts, sort_keys=True), flush=True)


def opencode():
    p = HOME / ".local/share/opencode/opencode.db"
    if p.is_file():
        with sqlite3.connect(p.as_uri() + "?mode=ro", uri=True) as d:
            row = d.execute("""select count(*),sum(tokens_input),sum(tokens_cache_read),
                sum(tokens_cache_write),sum(tokens_output),sum(tokens_reasoning)
                from session_v2 where project_id in
                (select id from project where lower(worktree)=lower(?))""", (ROOT.as_posix(),)).fetchone()
            print("OpenCode sessions/input/cache_read/cache_write/output/reasoning", *row, flush=True)


if __name__ == "__main__":
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")
    opencode()
    for file in sorted((HOME / ".codex/sessions").glob("*/*/*/*.jsonl")):
        codex(file)
