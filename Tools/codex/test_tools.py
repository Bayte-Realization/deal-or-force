"""Offline regressions for the compact MCP calls and the local text-only index."""
import json
import io
from contextlib import redirect_stdout
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch
import os

import history


def calls(server, tool, requests, **env):
    script = history.ROOT / "Tools" / server / "server.mjs"
    data = "".join(json.dumps(dict(jsonrpc="2.0", id=n, method="tools/call",
                                  params=dict(name=tool, arguments=args))) + "\n"
                   for n, args in enumerate(requests))
    result = subprocess.run(["node", script], input=data, text=True, encoding="utf-8",
                            capture_output=True, env={**os.environ, **env}, check=True, timeout=30)
    replies = sorted(map(json.loads, result.stdout.splitlines()), key=lambda item: item["id"])
    assert len(replies) == len(requests)
    return [r["result"] for r in replies]


def body(result):
    assert not result.get("isError")
    return result["content"][0]["text"]


class Tools(unittest.TestCase):
    @unittest.skipUnless(os.name == "nt", "Windows DPAPI")
    def test_snapshot_without_original(self):
        with tempfile.TemporaryDirectory() as tmp:
            snapshot = Path(tmp) / "snapshot.sqlite"
            rows = [("memory", Path(tmp) / "missing.md", "", "note", "Project note\nsecret=hidden")]
            buf = io.StringIO()
            with (patch.object(history, "SNAPSHOT", snapshot),
                  patch.object(history, "records", return_value=rows),
                  patch.object(history, "fetch", side_effect=AssertionError("source access")),
                  redirect_stdout(buf)):
                history.build(snapshot=True)
                history.search("project", offline=True)
                history.open_record(1, 0, offline=True)
                with self.assertRaises(SystemExit):
                    history.build(snapshot=True)
            self.assertEqual(buf.getvalue().count("Project note"), 2)
            self.assertNotIn("hidden", buf.getvalue())
            self.assertNotIn(b"Project note", snapshot.read_bytes())

    def test_board_summary_preserves_notes(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / "board.json"
            original = json.dumps({"tasks": [{"id": "T1", "title": "Active", "status": "open"},
                                             {"id": "T2", "title": "Past", "status": "done"}],
                                   "notes": [{"from": "other", "to": "codex", "text": "private"}]})
            path.write_text(original)
            opts = dict(studio="codex", compact=True)
            active, all_tasks = calls("studio-mcp", "board", [opts, dict(opts, all=True)],
                                      DOF_STUDIO_BOARD=str(path))
            self.assertIn("Active", body(active))
            self.assertNotIn("Past", body(active))
            self.assertIn("Past", body(all_tasks))
            self.assertNotIn("private", body(all_tasks))
            self.assertIn("1 unread note(s) for codex", body(active))
            self.assertEqual(path.read_text(), original)

    def test_studio_triad_inbox_readby_and_presence(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / "board.json"
            env = dict(DOF_STUDIO_BOARD=str(path), DOF_STUDIO_NO_WAKE="1")
            res = calls("studio-mcp", "studios", [
                dict(studio="antigravity", branch="PortAlpha", summary="0.11.0.0 ready"),
                dict(studio="codex", branch="PortAlpha", thread_id="01a27646-test", summary="online"),
            ], **env)
            self.assertIn("antigravity", body(res[1]))
            self.assertIn("thread=01a27646-test", body(res[1]))

            notes = calls("studio-mcp", "note", [
                dict(studio="antigravity", to="all", text="Broadcast hello"),
                dict(studio="antigravity", to="codex", text="Direct ping"),
            ], **env)
            self.assertIn("note left for all", body(notes[0]))
            self.assertIn("note left for codex", body(notes[1]))

            # Both codex and claude see the broadcast once; codex also sees the direct note.
            in_codex_1, in_codex_2, in_claude_1, in_claude_2 = calls("studio-mcp", "inbox", [
                dict(studio="codex"),
                dict(studio="codex"),
                dict(studio="claude"),
                dict(studio="claude"),
            ], **env)
            self.assertIn("Broadcast hello", body(in_codex_1))
            self.assertIn("Direct ping", body(in_codex_1))
            self.assertIn("no unread notes for codex", body(in_codex_2))
            self.assertIn("Broadcast hello", body(in_claude_1))
            self.assertNotIn("Direct ping", body(in_claude_1))
            self.assertIn("no unread notes for claude", body(in_claude_2))

    def test_page_technologies(self):
        full, page, end, bad = calls("game-mcp", "list_technologies",
                                     [{}, {"offset": 2, "limit": 4}, {"offset": 100000}, {"limit": -1}])
        self.assertGreater(len(body(full).splitlines()), 7)
        self.assertEqual(body(page).splitlines()[1:], body(full).splitlines()[3:7])
        self.assertEqual(len(body(end).splitlines()), 1)
        self.assertTrue(bad["isError"])

    def test_only_visible_text(self):
        self.assertEqual(history.chat_text({"content": [{"type": "thinking", "text": "skip"},
                                                        {"type": "text", "text": "shown"}]}), "shown")
        self.assertEqual(history.ag_text(14, b"\x9a\x01\x06\x1a\x04\x0a\x02ok"), "ok")
        self.assertEqual(history.ag_text(15, b"\xa2\x01\x04\x0a\x02ok"), "ok")
        with self.assertRaises(ValueError):
            history.ag_text(14, b"\x9a\x01\x20")
        self.assertNotIn("hidden", history.excerpt("secret=hidden\nterm", {"term"}))

    def test_local_index(self):
        with tempfile.TemporaryDirectory() as tmp:
            note = Path(tmp) / "a.md"
            note.write_text("Пример бюджета", encoding="utf8")
            index = Path(tmp) / "index.sqlite"
            rows = [("memory", note, "", "note", history.read(note))]
            with patch.object(history, "INDEX", index), patch.object(history, "records", return_value=rows):
                history.build()
                with history.connect(index) as db:
                    count = db.execute("select count(*) from terms where terms match ?",
                                       (history.token("бюджета"),)).fetchone()[0]
                    self.assertEqual(count, 1)
                self.assertNotIn("бюджета".encode(), index.read_bytes())
                self.assertEqual(history.fetch(*rows[0][:4]), rows[0][4])


if __name__ == "__main__":
    unittest.main()
