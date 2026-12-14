#!/usr/bin/env node
// Deal or Force - the studio board: one task board shared by every agent harness working on the game.
//
// Claude Code and Antigravity (and any other harness) work in their own git worktrees at the same time.
// What they need from each other is small and has to be reliable: who is doing what, which files are
// somebody else's right now, and a note left for the other side. This server keeps exactly that in one
// JSON file outside the Godot project (the editor scans everything under res://), with the same
// dependency-free stdio transport as the other servers in Tools/ - newline-delimited JSON-RPC, no SDK.
//
// The board lives at DOF_STUDIO_BOARD, or D:\Godot Projects\deal-or-force-tools\studio\board.json.
//
// Smoke-test it by hand:
//   node Tools/studio-mcp/server.mjs
//   {"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}
//   {"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"board","arguments":{}}}

import { existsSync, mkdirSync, readFileSync, renameSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';

const BOARD = resolve(process.env.DOF_STUDIO_BOARD || 'D:/Godot Projects/deal-or-force-tools/studio/board.json');
const LOCK = BOARD + '.lock';

function now() { return new Date().toISOString().replace(/\.\d+Z$/, 'Z'); }

function sleep(ms) { Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, ms); }

// A directory is created atomically or not at all, on every file system both harnesses use: the lock.
function withBoard(change) {
  mkdirSync(dirname(BOARD), { recursive: true });
  for (let attempt = 0; ; attempt++) {
    try { mkdirSync(LOCK); break; } catch {
      if (attempt > 100) { rmSync(LOCK, { recursive: true, force: true }); continue; }
      sleep(30);
    }
  }
  try {
    const board = existsSync(BOARD) ? JSON.parse(readFileSync(BOARD, 'utf8')) : { next: 1, tasks: [], notes: [] };
    board.tasks ??= []; board.notes ??= []; board.next ??= 1;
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

const studioProp = { type: 'string', description: 'Who is asking: "claude", "antigravity" or another harness name.' };

const tools = [
  { name: 'board', description: 'The whole board: every task with its owner, status, files and branch, and the notes left for you. Read it before you start editing.',
    inputSchema: { type: 'object', properties: { studio: studioProp,
      all: { type: 'boolean', description: 'Include finished tasks. Default false.' },
      compact: { type: 'boolean', description: 'Read-only summary of tasks and owners. Does not open notes or mark them read.' }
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
  { name: 'note', description: 'Leave a note for another studio (or "all"). It is shown on their board until they read it.',
    inputSchema: { type: 'object', properties: { studio: studioProp, to: { type: 'string' }, text: { type: 'string' } }, required: ['studio', 'to', 'text'] } },
];

function describe(task) {
  const files = (task.files ?? []).join(', ') || 'no files';
  return `${task.id} [${task.status}${task.owner ? ' by ' + task.owner : ''}] ${task.title}` +
    `${task.branch ? ' (' + task.branch + ')' : ''}\n    files: ${files}${task.detail ? '\n    ' + task.detail : ''}` +
    `${task.result ? '\n    result: ' + task.result : ''}`;
}

function call(name, args) {
  const studio = String(args.studio ?? '').trim().toLowerCase();
  if (!studio) throw new Error('say which studio is asking (studio: "claude", "antigravity", ...)');
  const files = (args.files ?? []).map(norm).filter(Boolean);
  if (name === 'board' && args.compact === true) {
    // Writers publish by rename. An existing snapshot needs no lock or write here.
    const snapshot = existsSync(BOARD) ? JSON.parse(readFileSync(BOARD, 'utf8')) : {};
    const tasks = (snapshot.tasks ?? []).filter((t) => args.all || t.status !== 'done');
    return [`${tasks.length} task(s). Open the full board for files and notes.`,
      ...tasks.map((t) => `${t.id} [${t.status}${t.owner ? ' by ' + t.owner : ''}] ${String(t.title).slice(0, 130)}`)
    ].join('\n');
  }
  switch (name) {
    case 'board': return withBoard((board) => {
      const tasks = board.tasks.filter((t) => args.all || t.status !== 'done');
      const notes = board.notes.filter((n) => !n.read && (n.to === studio || n.to === 'all') && n.from !== studio);
      for (const n of notes) if (n.to === studio) n.read = true;
      return [`${tasks.length} task(s) on the board (${BOARD})`, ...tasks.map(describe),
        notes.length ? `\n${notes.length} note(s) for ${studio}:` : '\nno notes for ' + studio,
        ...notes.map((n) => `  ${n.at} from ${n.from}: ${n.text}`)].join('\n');
    });
    case 'add_task': return withBoard((board) => {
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
      const clash = conflicts(board, studio, files, null);
      return clash.length ? 'held by another studio:\n' + clash.join('\n') : 'free: none of these is held by another studio';
    });
    case 'release': return withBoard((board) => {
      const task = board.tasks.find((t) => t.id === args.id);
      if (!task) throw new Error('no task ' + args.id);
      if (task.owner && task.owner !== studio) throw new Error(`${task.id} is ${task.owner}'s, not ${studio}'s`);
      Object.assign(task, { status: args.status, owner: args.status === 'open' ? '' : studio, result: String(args.result ?? task.result ?? ''), updated: now() });
      return 'released ' + describe(task);
    });
    case 'note': return withBoard((board) => {
      board.notes.push({ from: studio, to: String(args.to).toLowerCase(), text: String(args.text), at: now(), read: false });
      if (board.notes.length > 500) board.notes.splice(0, board.notes.length - 500);
      return `note left for ${args.to}`;
    });
  }
  throw new Error(`unknown tool: ${name}`);
}

// ---------------------------------------------------------------- MCP stdio transport
function send(payload) { process.stdout.write(JSON.stringify(payload) + '\n'); }

function handle(message) {
  const { id, method, params } = message;
  if (method === 'initialize') {
    send({ jsonrpc: '2.0', id, result: { protocolVersion: params?.protocolVersion ?? '2025-06-18',
      capabilities: { tools: {} }, serverInfo: { name: 'deal-or-force-studio', version: '1.0.0' } } });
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
