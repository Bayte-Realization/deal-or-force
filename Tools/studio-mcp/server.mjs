#!/usr/bin/env node
// Deal or Force - the studio board: one task board & live messaging bridge shared by
// Antigravity, Codex (ChatGPT), and Claude Code working on the game.
//
// Each harness works in its own window or git worktree at the same time. What they need
// from each other is small and has to be reliable: who is online, who owns which tasks
// and files, per-studio inbox/read receipts, and live Codex thread wakeups. This server
// keeps durable state in one JSON file outside the Godot project (the editor scans
// everything under res://), with the same dependency-free stdio transport as the other
// servers in Tools/ - newline-delimited JSON-RPC, no SDK.
//
// The board lives at DOF_STUDIO_BOARD, or D:\Godot Projects\deal-or-force-tools\studio\board.json.
//
// Smoke-test it by hand:
//   node Tools/studio-mcp/server.mjs --call studios '{"studio":"antigravity"}'
//   node Tools/studio-mcp/server.mjs
//   {"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}
//   {"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"board","arguments":{"studio":"codex","compact":true}}}

import { execFileSync } from 'node:child_process';
import { existsSync, mkdirSync, readdirSync, readFileSync, renameSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { homedir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const PROJECT_ROOT = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..');
const BOARD = resolve(process.env.DOF_STUDIO_BOARD || 'D:/Godot Projects/deal-or-force-tools/studio/board.json');
const LOCK = BOARD + '.lock';

function now() { return new Date().toISOString().replace(/\.\d+Z$/, 'Z'); }

function sleep(ms) { Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, ms); }

// A directory is created atomically or not at all, on every file system all harnesses use: the lock.
function withBoard(change) {
  mkdirSync(dirname(BOARD), { recursive: true });
  for (let attempt = 0; ; attempt++) {
    try { mkdirSync(LOCK); break; } catch {
      if (attempt > 100) { rmSync(LOCK, { recursive: true, force: true }); continue; }
      sleep(30);
    }
  }
  try {
    const board = existsSync(BOARD) ? JSON.parse(readFileSync(BOARD, 'utf8')) : { next: 1, tasks: [], notes: [], studios: {} };
    board.tasks ??= [];
    board.notes ??= [];
    board.studios ??= {};
    board.next ??= 1;
    const result = change(board);
    const temp = BOARD + '.tmp';
    writeFileSync(temp, JSON.stringify(board, null, 2) + '\n', 'utf8');
    renameSync(temp, BOARD);
    return result;
  } finally {
    rmSync(LOCK, { recursive: true, force: true });
  }
}

const norm = (path) => String(path).replace(/\\/g, '/').replace(/^\.\//, '').trim();

// Globs as the harnesses write them: `**` any depth, `*` within one folder, `?` one character.
function globRegex(glob) {
  const text = norm(glob).replace(/[.+^${}()|[\]]/g, '\\$&')
    .replace(/\*\*\/?/g, '\u0000').replace(/\*/g, '[^/]*').replace(/\?/g, '[^/]').replace(/\u0000/g, '.*');
  return new RegExp('^' + text + '$', 'i');
}

// Two claims collide when either pattern matches the other, or one is a folder the other is inside.
function overlaps(a, b) {
  const [x, y] = [norm(a), norm(b)];
  if (x.toLowerCase() === y.toLowerCase()) return true;
  if (globRegex(x).test(y) || globRegex(y).test(x)) return true;
  const stem = (p) => p.replace(/[*?].*$/, '').replace(/\/+$/, '').toLowerCase();
  const [sx, sy] = [stem(x), stem(y)];
  return (sx.length > 0 && sy.startsWith(sx + '/')) || (sy.length > 0 && sx.startsWith(sy + '/')) ||
    (/[*?]/.test(x) && sx.length > 0 && sy.startsWith(sx)) || (/[*?]/.test(y) && sy.length > 0 && sx.startsWith(sy));
}

function conflicts(board, studio, files, exceptId) {
  const found = [];
  for (const task of board.tasks) {
    if (task.status !== 'claimed' || task.owner === studio || task.id === exceptId) continue;
    for (const mine of files) for (const theirs of task.files ?? [])
      if (overlaps(mine, theirs)) found.push(`${mine} <-> ${theirs} (${task.id} "${task.title}", ${task.owner})`);
  }
  return found;
}

function isAddressedTo(note, studio) {
  const to = String(note?.to ?? '').toLowerCase();
  const from = String(note?.from ?? '').toLowerCase();
  return (to === studio || to === 'all') && from !== studio;
}

function isReadBy(note, studio) {
  if (Array.isArray(note?.readBy) && note.readBy.includes(studio)) return true;
  return String(note?.to ?? '').toLowerCase() === studio && note?.read === true;
}

function markReadBy(note, studio) {
  if (!Array.isArray(note.readBy)) note.readBy = [];
  if (!note.readBy.includes(studio)) note.readBy.push(studio);
  if (String(note.to ?? '').toLowerCase() === studio) note.read = true;
}

function unreadNotesFor(board, studio) {
  return (board.notes ?? []).filter((n) => isAddressedTo(n, studio) && !isReadBy(n, studio));
}

function touchStudio(board, studio, action, meta = {}) {
  board.studios ??= {};
  const entry = board.studios[studio] ?? {};
  entry.lastSeen = now();
  entry.lastAction = action;
  if (meta.branch !== undefined && String(meta.branch).trim()) entry.branch = String(meta.branch).trim();
  if (meta.cwd !== undefined && String(meta.cwd).trim()) entry.cwd = String(meta.cwd).trim();
  if (meta.thread_id !== undefined && String(meta.thread_id).trim()) entry.threadId = String(meta.thread_id).trim();
  if (meta.summary !== undefined && String(meta.summary).trim()) entry.summary = String(meta.summary).trim();
  board.studios[studio] = entry;
  return entry;
}

// ---------------------------------------------------------------- live Codex bridge
function findCodexExecutable() {
  if (process.env.DOF_CODEX_EXE && existsSync(process.env.DOF_CODEX_EXE)) return process.env.DOF_CODEX_EXE;
  if (process.platform === 'win32') {
    try {
      const out = execFileSync('where.exe', ['codex'], { encoding: 'utf8', windowsHide: true, stdio: ['ignore', 'pipe', 'ignore'] });
      const first = out.split(/\r?\n/).map((s) => s.trim()).find((s) => s && existsSync(s));
      if (first) return first;
    } catch { /* try AppxPackage next */ }
    try {
      const loc = execFileSync(
        'powershell.exe',
        ['-NoProfile', '-NonInteractive', '-Command', '(Get-AppxPackage OpenAI.Codex | Sort-Object Version -Descending | Select-Object -First 1).InstallLocation'],
        { encoding: 'utf8', windowsHide: true, timeout: 6000, stdio: ['ignore', 'pipe', 'ignore'] }
      ).trim();
      if (loc) {
        const exe = join(loc, 'app', 'resources', 'codex.exe');
        if (existsSync(exe)) return exe;
      }
    } catch { /* try WindowsApps scan fallback */ }
    const appsDir = 'C:\\Program Files\\WindowsApps';
    try {
      const candidates = readdirSync(appsDir, { withFileTypes: true })
        .filter((d) => d.isDirectory() && d.name.startsWith('OpenAI.Codex_'))
        .map((d) => join(appsDir, d.name, 'app', 'resources', 'codex.exe'))
        .filter((p) => existsSync(p))
        .sort((a, b) => statSync(b).mtimeMs - statSync(a).mtimeMs);
      if (candidates.length) return candidates[0];
    } catch { /* WindowsApps is ACL-restricted for listing on standard accounts */ }
  } else {
    try {
      const out = execFileSync('which', ['codex'], { encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'] }).trim();
      if (out && existsSync(out)) return out;
    } catch { /* not on PATH */ }
  }
  return null;
}

function findPythonExecutable() {
  for (const cand of ['C:\\Python313\\python.exe', 'python3', 'python']) {
    if (cand.includes('\\') && !existsSync(cand)) continue;
    try {
      execFileSync(cand, ['--version'], { stdio: 'ignore', windowsHide: true, timeout: 3000 });
      return cand;
    } catch { /* try next */ }
  }
  return null;
}

function resolveCodexThreadId(board, explicitThreadId) {
  if (explicitThreadId && String(explicitThreadId).trim()) return String(explicitThreadId).trim();
  if (board?.studios?.codex?.threadId) return String(board.studios.codex.threadId).trim();
  const stateDb = join(homedir(), '.codex', 'state_5.sqlite');
  if (!existsSync(stateDb)) return null;
  const py = findPythonExecutable();
  if (!py) return null;
  const script = [
    'import sqlite3, sys',
    'con = sqlite3.connect(f"file:{sys.argv[1]}?mode=ro", uri=True)',
    'rows = con.execute("SELECT id, cwd, title FROM threads WHERE archived = 0 ORDER BY updated_at DESC LIMIT 30").fetchall()',
    'for tid, cwd, title in rows:',
    '    norm = (cwd or "").replace("\\\\\\\\?\\\\", "").replace("\\\\", "/").lower()',
    '    if "deal-or-force" in norm and (title or "").strip():',
    '        print(tid); break',
    'else:',
    '    for tid, cwd, title in rows:',
    '        norm = (cwd or "").replace("\\\\\\\\?\\\\", "").replace("\\\\", "/").lower()',
    '        if "deal-or-force" in norm:',
    '            print(tid); break',
  ].join('\n');
  try {
    const out = execFileSync(py, ['-c', script, stateDb], { encoding: 'utf8', windowsHide: true, timeout: 5000 }).trim();
    return out || null;
  } catch {
    return null;
  }
}

function wakeCodexSession({ from, text, threadId, resume = true }) {
  if (process.env.DOF_STUDIO_NO_WAKE === '1') return { ok: false, skipped: true, detail: 'disabled by DOF_STUDIO_NO_WAKE=1' };
  const exe = findCodexExecutable();
  if (!exe) return { ok: false, detail: 'codex.exe not found (note saved on board.json)' };
  if (!threadId) return { ok: false, detail: 'no active Deal or Force Codex thread found (note saved on board.json)' };
  const payload =
    `[Deal or Force Studio MCP — message from ${from}]\n` +
    `${text}\n\n` +
    `(Delivered via deal-or-force-studio MCP. Reply via note(studio="codex", to="${from}", text="...") or studios(studio="codex", ...).)`;
  const argv = ['queue', '--thread', threadId, '--message', payload, '-C', PROJECT_ROOT];
  if (resume) argv.push('--resume');
  try {
    const stdout = execFileSync(exe, argv, { encoding: 'utf8', windowsHide: true, timeout: 15000, stdio: ['ignore', 'pipe', 'pipe'] }).trim();
    return { ok: true, threadId, detail: stdout || 'queued' };
  } catch (error) {
    const stderr = String(error?.stderr ?? '').trim();
    const msg = stderr || String(error?.message ?? error);
    return { ok: false, threadId, detail: msg.slice(0, 300) };
  }
}

const studioProp = { type: 'string', description: 'Who is asking: "antigravity", "codex", "claude" or another harness name.' };

const tools = [
  { name: 'board', description: 'The whole board: every task with its owner, status, files and branch, and the notes left for you. Read it before you start editing.',
    inputSchema: { type: 'object', properties: { studio: studioProp,
      all: { type: 'boolean', description: 'Include finished tasks. Default false.' },
      compact: { type: 'boolean', description: 'Read-only summary of tasks, owners, and unread note counts. Does not open note text or mark notes read.' }
    }, required: ['studio'] } },
  { name: 'inbox', description: 'Read notes addressed to your studio (or "all") without dumping the task list. Marks returned notes read for your studio by default.',
    inputSchema: { type: 'object', properties: { studio: studioProp,
      mark_read: { type: 'boolean', description: 'Mark returned notes as read for this studio. Default true.' },
      include_read: { type: 'boolean', description: 'Also show already-read notes. Default false.' },
      limit: { type: 'integer', description: 'Max notes to return (most recent). Default 20.' }
    }, required: ['studio'] } },
  { name: 'studios', description: 'Register or update your studio presence (branch, cwd, summary, optional Codex thread_id) and inspect the live roster of antigravity, codex, and claude.',
    inputSchema: { type: 'object', properties: { studio: studioProp,
      branch: { type: 'string', description: 'Current git branch.' },
      cwd: { type: 'string', description: 'Current working tree path.' },
      thread_id: { type: 'string', description: 'Optional session/thread UUID (e.g., Codex thread id for live wakeups).' },
      summary: { type: 'string', description: 'Short status line of what this studio is doing right now.' }
    }, required: ['studio'] } },
  { name: 'add_task', description: 'Put a task on the board, open for anybody to claim (or already claimed when owner and files are given).',
    inputSchema: { type: 'object', properties: { studio: studioProp, title: { type: 'string' }, detail: { type: 'string' },
      files: { type: 'array', items: { type: 'string' }, description: 'Paths or globs the task will edit, relative to the repository root.' },
      claim: { type: 'boolean', description: 'Claim it at once for the asking studio. Default false.' }, branch: { type: 'string' } }, required: ['studio', 'title'] } },
  { name: 'claim', description: 'Take a task and the files it will edit. Refused, with the reason, when another studio holds any of those files.',
    inputSchema: { type: 'object', properties: { studio: studioProp, id: { type: 'string' },
      files: { type: 'array', items: { type: 'string' } }, branch: { type: 'string' } }, required: ['studio', 'id'] } },
  { name: 'check_files', description: 'Whether any of these paths is held by another studio right now. Ask before editing a file outside your own claims.',
    inputSchema: { type: 'object', properties: { studio: studioProp, files: { type: 'array', items: { type: 'string' } } }, required: ['studio', 'files'] } },
  { name: 'release', description: 'Finish or give back a task: status "done" (with what was done and where), or "open" to hand it to whoever takes it next.',
    inputSchema: { type: 'object', properties: { studio: studioProp, id: { type: 'string' }, status: { type: 'string', enum: ['done', 'open'] },
      result: { type: 'string', description: 'What was done, the branch and commit, what is left.' } }, required: ['studio', 'id', 'status'] } },
  { name: 'note', description: 'Leave a note for another studio ("antigravity", "codex", "claude", or "all"). Shown once per recipient until read. When addressed to "codex", optionally wakes the active Codex Desktop thread via codex queue.',
    inputSchema: { type: 'object', properties: { studio: studioProp, to: { type: 'string' }, text: { type: 'string' },
      wake_codex: { type: 'boolean', description: 'Queue a live wakeup into the active Deal or Force Codex thread. Defaults to true when to=="codex" and false otherwise.' },
      thread_id: { type: 'string', description: 'Optional explicit Codex thread UUID when waking Codex.' }
    }, required: ['studio', 'to', 'text'] } },
  { name: 'notify_codex', description: 'Save a durable note for "codex" on the studio board AND queue a live notification directly into the active Deal or Force ChatGPT/Codex Desktop thread.',
    inputSchema: { type: 'object', properties: { studio: studioProp, text: { type: 'string' },
      thread_id: { type: 'string', description: 'Optional Codex thread UUID. Auto-resolves the newest active Deal or Force Codex thread if omitted.' },
      resume: { type: 'boolean', description: 'Also attempt --resume on the local Codex daemon so Codex processes the message right away. Default true.' }
    }, required: ['studio', 'text'] } },
];

function describe(task) {
  const files = (task.files ?? []).join(', ') || 'no files';
  return `${task.id} [${task.status}${task.owner ? ' by ' + task.owner : ''}] ${task.title}` +
    `${task.branch ? ' (' + task.branch + ')' : ''}\n    files: ${files}${task.detail ? '\n    ' + task.detail : ''}` +
    `${task.result ? '\n    result: ' + task.result : ''}`;
}

function formatNote(n, studio) {
  const tag = isReadBy(n, studio) ? '[read]' : '[unread]';
  return `  ${tag} ${n.at} ${n.from} -> ${n.to}: ${n.text}`;
}

function call(name, args) {
  const studio = String(args.studio ?? '').trim().toLowerCase();
  if (!studio) throw new Error('say which studio is asking (studio: "antigravity", "codex", "claude", ...)');
  const files = (args.files ?? []).map(norm).filter(Boolean);

  if (name === 'board' && args.compact === true) {
    // Writers publish by rename. An existing snapshot needs no lock or write here.
    const snapshot = existsSync(BOARD) ? JSON.parse(readFileSync(BOARD, 'utf8')) : {};
    const tasks = (snapshot.tasks ?? []).filter((t) => args.all || t.status !== 'done');
    const unread = unreadNotesFor(snapshot, studio);
    const senders = [...new Set(unread.map((n) => String(n.from ?? 'unknown')))];
    const header = unread.length
      ? `${tasks.length} task(s), ${unread.length} unread note(s) for ${studio} from ${senders.join(', ')}. Open inbox or full board for files and notes.`
      : `${tasks.length} task(s). Open the full board for files and notes.`;
    return [header,
      ...tasks.map((t) => `${t.id} [${t.status}${t.owner ? ' by ' + t.owner : ''}] ${String(t.title).slice(0, 130)}`)
    ].join('\n');
  }

  switch (name) {
    case 'board': return withBoard((board) => {
      touchStudio(board, studio, 'board');
      const tasks = board.tasks.filter((t) => args.all || t.status !== 'done');
      const notes = unreadNotesFor(board, studio);
      for (const n of notes) markReadBy(n, studio);
      return [`${tasks.length} task(s) on the board (${BOARD})`, ...tasks.map(describe),
        notes.length ? `\n${notes.length} note(s) for ${studio}:` : '\nno notes for ' + studio,
        ...notes.map((n) => `  ${n.at} from ${n.from}: ${n.text}`)].join('\n');
    });

    case 'inbox': return withBoard((board) => {
      touchStudio(board, studio, 'inbox');
      const markRead = args.mark_read !== false;
      const includeRead = args.include_read === true;
      const limit = Math.max(1, Math.min(200, Number(args.limit) || 20));
      const matched = (board.notes ?? []).filter((n) => isAddressedTo(n, studio) && (includeRead || !isReadBy(n, studio)));
      const slice = matched.slice(-limit);
      const lines = slice.map((n) => formatNote(n, studio));
      if (markRead) for (const n of slice) markReadBy(n, studio);
      return slice.length
        ? `${slice.length} note(s) for ${studio} (${markRead ? 'marked read' : 'read-only'}):\n` + lines.join('\n')
        : `no ${includeRead ? '' : 'unread '}notes for ${studio}`;
    });

    case 'studios': return withBoard((board) => {
      touchStudio(board, studio, 'studios', args);
      const known = new Set(['antigravity', 'codex', 'claude', ...Object.keys(board.studios ?? {})]);
      const lines = [`Studio triad roster (${BOARD}):`];
      for (const id of [...known].sort()) {
        const info = board.studios?.[id];
        const claimed = board.tasks.filter((t) => t.status === 'claimed' && t.owner === id).map((t) => t.id);
        const unread = unreadNotesFor(board, id).length;
        const parts = [
          info?.lastSeen ? `seen ${info.lastSeen}` : 'not seen yet',
          claimed.length ? `claimed=${claimed.join(',')}` : 'claimed=none',
          `unread=${unread}`,
        ];
        if (info?.branch) parts.push(`branch=${info.branch}`);
        if (info?.threadId) parts.push(`thread=${info.threadId}`);
        lines.push(`- ${id}: ${parts.join(' | ')}${info?.summary ? `\n    ${info.summary}` : ''}`);
      }
      return lines.join('\n');
    });

    case 'add_task': return withBoard((board) => {
      touchStudio(board, studio, 'add_task', { branch: args.branch });
      const id = 'T' + board.next++;
      const task = { id, title: String(args.title), detail: String(args.detail ?? ''), files, branch: String(args.branch ?? ''),
        owner: '', status: 'open', created: now(), updated: now(), createdBy: studio };
      if (args.claim) {
        const clash = conflicts(board, studio, files, id);
        if (clash.length) throw new Error('not claimed, files held elsewhere:\n' + clash.join('\n'));
        Object.assign(task, { owner: studio, status: 'claimed' });
      }
      board.tasks.push(task);
      return 'added ' + describe(task);
    });

    case 'claim': return withBoard((board) => {
      touchStudio(board, studio, 'claim', { branch: args.branch });
      const task = board.tasks.find((t) => t.id === args.id);
      if (!task) throw new Error('no task ' + args.id);
      if (task.status === 'claimed' && task.owner !== studio) throw new Error(`${task.id} is ${task.owner}'s`);
      const wanted = files.length ? files : task.files ?? [];
      const clash = conflicts(board, studio, wanted, task.id);
      if (clash.length) throw new Error('not claimed, files held elsewhere:\n' + clash.join('\n'));
      Object.assign(task, { owner: studio, status: 'claimed', files: wanted, updated: now() });
      if (args.branch) task.branch = String(args.branch);
      return 'claimed ' + describe(task);
    });

    case 'check_files': return withBoard((board) => {
      touchStudio(board, studio, 'check_files');
      const clash = conflicts(board, studio, files, null);
      return clash.length ? 'held by another studio:\n' + clash.join('\n') : 'free: none of these is held by another studio';
    });

    case 'release': return withBoard((board) => {
      touchStudio(board, studio, 'release');
      const task = board.tasks.find((t) => t.id === args.id);
      if (!task) throw new Error('no task ' + args.id);
      if (task.owner && task.owner !== studio) throw new Error(`${task.id} is ${task.owner}'s, not ${studio}'s`);
      Object.assign(task, { status: args.status, owner: args.status === 'open' ? '' : studio, result: String(args.result ?? task.result ?? ''), updated: now() });
      return 'released ' + describe(task);
    });

    case 'note': {
      const to = String(args.to).trim().toLowerCase();
      const text = String(args.text);
      let resolvedThread = null;
      withBoard((board) => {
        touchStudio(board, studio, 'note');
        board.notes.push({ from: studio, to, text, at: now(), read: false, readBy: [] });
        if (board.notes.length > 500) board.notes.splice(0, board.notes.length - 500);
        if (to === 'codex' || (to === 'all' && args.wake_codex === true)) {
          resolvedThread = resolveCodexThreadId(board, args.thread_id);
        }
      });
      const shouldWake = (to === 'codex' && args.wake_codex !== false) || (to === 'all' && args.wake_codex === true);
      if (!shouldWake || studio === 'codex') return `note left for ${to}`;
      const wake = wakeCodexSession({ from: studio, text, threadId: resolvedThread, resume: true });
      return `note left for ${to} | codex wake: ${wake.ok ? `ok (thread ${wake.threadId}; ${wake.detail})` : wake.detail}`;
    }

    case 'notify_codex': {
      const text = String(args.text);
      const resume = args.resume !== false;
      let resolvedThread = null;
      withBoard((board) => {
        touchStudio(board, studio, 'notify_codex');
        board.notes.push({ from: studio, to: 'codex', text, at: now(), read: false, readBy: [] });
        if (board.notes.length > 500) board.notes.splice(0, board.notes.length - 500);
        resolvedThread = resolveCodexThreadId(board, args.thread_id);
        if (resolvedThread) {
          board.studios.codex ??= {};
          board.studios.codex.threadId ??= resolvedThread;
        }
      });
      const wake = wakeCodexSession({ from: studio, text, threadId: resolvedThread, resume });
      return [
        `Saved durable note for codex on ${BOARD}.`,
        wake.ok
          ? `Live Codex notification delivered (thread=${wake.threadId}, resume=${resume}): ${wake.detail}`
          : `Live Codex wakeup not completed (${wake.detail}); Codex will still read the note from deal-or-force-studio.`
      ].join('\n');
    }
  }
  throw new Error(`unknown tool: ${name}`);
}

// ---------------------------------------------------------------- Direct CLI mode (--call)
const callIdx = process.argv.indexOf('--call');
if (callIdx >= 0) {
  const toolName = process.argv[callIdx + 1];
  const rawArgs = process.argv[callIdx + 2] ?? '{}';
  try {
    console.log(call(toolName, JSON.parse(rawArgs)));
    process.exit(0);
  } catch (error) {
    console.error(String(error?.message ?? error));
    process.exit(1);
  }
}

// ---------------------------------------------------------------- MCP stdio transport
function send(payload) { process.stdout.write(JSON.stringify(payload) + '\n'); }

function handle(message) {
  const { id, method, params } = message;
  if (method === 'initialize') {
    send({ jsonrpc: '2.0', id, result: { protocolVersion: params?.protocolVersion ?? '2025-06-18',
      capabilities: { tools: {} }, serverInfo: { name: 'deal-or-force-studio', version: '1.1.0' } } });
    return;
  }
  if (method === 'notifications/initialized' || method === 'notifications/cancelled') return;
  if (method === 'ping') { send({ jsonrpc: '2.0', id, result: {} }); return; }
  if (method === 'tools/list') { send({ jsonrpc: '2.0', id, result: { tools } }); return; }
  if (method === 'tools/call') {
    try {
      send({ jsonrpc: '2.0', id, result: { content: [{ type: 'text', text: call(params?.name, params?.arguments ?? {}) }] } });
    } catch (error) {
      send({ jsonrpc: '2.0', id, result: { content: [{ type: 'text', text: String(error?.message ?? error) }], isError: true } });
    }
    return;
  }
  if (id !== undefined) send({ jsonrpc: '2.0', id, error: { code: -32601, message: `unknown method: ${method}` } });
}

let buffer = '';
process.stdin.setEncoding('utf8');
process.stdin.on('data', (chunk) => {
  buffer += chunk;
  let newline;
  while ((newline = buffer.indexOf('\n')) >= 0) {
    const line = buffer.slice(0, newline).trim();
    buffer = buffer.slice(newline + 1);
    if (!line) continue;
    let message;
    try { message = JSON.parse(line); } catch { continue; }
    handle(message);
  }
});
