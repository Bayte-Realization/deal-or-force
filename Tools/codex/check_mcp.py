"""Smoke-test the trusted, local DoF stdio servers. No editor actions or model requests."""
from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
from queue import Queue, Empty
import subprocess
import sys
from threading import Thread
import time
import tomllib

ROOT = Path(__file__).resolve().parents[2]
LOCAL = ROOT / ".codex/config.toml"
CHECKS = {
    "deal-or-force-dev": ("list_technologies", {"limit": 12}),
    "deal-or-force-knowledge": ("data_stats", {"category": "technologies"}),
    "deal-or-force-studio": ("board", {"studio": "codex", "compact": True}),
    "memory": ("search_nodes", {"query": "Deal or Force"}),
}
OTHER = {"deal-or-force-advisor", "godot-mcp-pro", "godot-coding-solo",
         "godot-mcp-toolkit", "context7", "playwright", "gitkraken", "ast-grep-mcp",
         "rust-anything", "code-review-graph", "serena", "ziva-godot"}


def check(item):
    name, config = item
    if not config.get("enabled", True):
        print(name, "disabled", flush=True)
        return False
    env = {k: v for k, v in os.environ.items() if k.upper() in {
        "SYSTEMROOT", "SYSTEMDRIVE", "WINDIR", "PATH", "PATHEXT", "COMSPEC", "PROGRAMFILES",
        "PROGRAMFILES(X86)", "PROGRAMDATA", "USERPROFILE", "HOMEDRIVE", "HOMEPATH", "HOME",
        "LOCALAPPDATA", "APPDATA", "TEMP", "TMP", "USERNAME", "OS", "DOTNET_ROOT", "PROCESSOR_ARCHITECTURE"
    }}
    env.update(config.get("env", {}))
    queue = Queue()
    t0 = time.monotonic()
    proc = None

    def reader():
        for line in proc.stdout:
            try:
                value = json.loads(line)
                if isinstance(value, dict) and "id" in value:
                    queue.put(value)
            except ValueError:
                pass
        queue.put(None)

    def rpc(method, args, ident=None):
        message = dict(jsonrpc="2.0", method=method, params=args)
        if ident is not None:
            message["id"] = ident
        proc.stdin.write(json.dumps(message).encode() + b"\n")
        proc.stdin.flush()
        if ident is None:
            return
        result = queue.get(timeout=45)
        if result is None:
            raise RuntimeError("EOF")
        if result["id"] != ident or "error" in result or result["result"].get("isError"):
            raise RuntimeError("RPC failed: " + method)
        return result["result"]

    try:
        proc = subprocess.Popen([config["command"], *config.get("args", [])],
                                cwd=config.get("cwd", ROOT), env=env, stdin=subprocess.PIPE,
                                stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        Thread(target=reader, daemon=True).start()
        rpc("initialize", {"protocolVersion": "2024-11-05", "capabilities": {},
                           "clientInfo": {"name": "dof-local-check", "version": "1"}}, 1)
        rpc("notifications/initialized", {})
        tools = rpc("tools/list", {}, 2)["tools"]
        names = {t["name"] for t in tools}
        if not names:
            raise RuntimeError("no tools")
        extra = ""
        if name in CHECKS:
            tool, args = CHECKS[name]
            if tool not in names:
                raise RuntimeError("missing " + tool)
            result = rpc("tools/call", {"name": tool, "arguments": args}, 3)
            text = "\n".join(v.get("text", "") for v in result.get("content", []))
            if not text or text.lower().startswith("error"):
                raise RuntimeError("empty or invalid response")
            extra = f"{tool} {len(text)} chars"
        print(name, "OK", len(names), f"{time.monotonic() - t0:.1f}s", extra, flush=True)
        return True
    except (OSError, Empty, RuntimeError, KeyError) as error:
        print(name, "FAIL", type(error).__name__, str(error)[:90], flush=True)
        return False
    finally:
        if proc is not None:
            try:
                proc.stdin.close()
                proc.wait(timeout=4)
            except (OSError, subprocess.TimeoutExpired):
                if proc.poll() is None:
                    proc.kill()
                    proc.wait()


if __name__ == "__main__":
    servers = tomllib.loads(LOCAL.read_text(encoding="utf8"))["mcp_servers"]
    selected = set(sys.argv[1:]) or OTHER.union(CHECKS)
    if not selected <= OTHER.union(CHECKS) or not selected <= servers.keys():
        raise SystemExit("Missing or unknown DoF configuration entry")
    with ThreadPoolExecutor(max_workers=3) as pool:
        results = list(pool.map(check, ((name, servers[name]) for name in sorted(selected))))
    print("PASS", sum(results), "/", len(results))
    sys.exit(0 if all(results) else 1)
