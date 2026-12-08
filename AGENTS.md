
# Fennara MCP Guidelines

This project uses Fennara MCP for Godot-aware inspection, editing, runtime error capture, diagnostics, scene validation, screenshots, and project settings.

When working on Godot-specific files or behavior, always read `addons/fennara/ai/guidelines.md` first. This includes work involving `.tscn`, `.tres`, `.res`, `.gd`, `.cs`, `.gdshader`, `project.godot`, scenes, nodes, resources, shaders, project settings, gameplay, UI, animation, rendering, Fennara addon behavior, or Fennara MCP behavior.

For specialized visual, runtime, operational, or client-specific work, use `addons/fennara/ai/index.md` to find the one relevant page. Do not read every linked page by default. Live tool schemas define exact calls and results.

# Development tooling

This is the short form. The full text, with the history and reasons behind each rule, is
`docs/TOOLING_NOTES.md`: read it when a tool misbehaves or a rule needs its reason.

**Publication target** (from release 0.8.7.3): publish game changes to `PortAlpha`. Preserve
the historical `ReimAlpha` and `EntertAlpha` branches; never reset them or force-push without a
specific user-approved historical target. A shared worktree can hold newer, unverified edits
beyond a published build.

## Rules on this shared machine

- **Never stop a Godot process you did not start.** The editor is somebody's working session.
  Keep the PIDs you launched and close only those; `Tools/close-godot.ps1 -Daemons` (Fennara
  and godot-ai helpers) is the only kind an agent may close on its own initiative. Everything
  else is asked for. `Get-Process *odot* | Stop-Process` once closed the owner's editor again and
  again (30 Oct 2026).
- **Long runs go hidden and detached**, or they die with the shell (killed at ~30 s) and open a
  visible terminal window that stays after an error (46 of them, 15 Nov 2026):
  `Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{CommandLine='cmd.exe /c <script.bat>'; ProcessStartupInformation=(New-CimInstance -ClassName Win32_ProcessStartup -ClientOnly -Property @{ShowWindow=[uint16]0})}`
  Write the output to a log and read it afterwards.
- **Keep scratch out of `res://`**, or give a new scratch folder an empty `.gdignore` the same
  day: the editor scans and imports everything under the project, through junctions too.
  `Tools/BtaBridge` and `Tools/UniversalModder` live in `D:\Godot Projects\deal-or-force-tools\`.
- **Release gate:** `Tools/build.ps1` → `Tools/verify-build.ps1`, which runs the in-game
  `ExportVerification` probe inside the exported executable (game code, compiled into the
  assembly on purpose; see `DealOrForce.csproj`).
- **Linux:** `Tools/build.ps1 -Platform linux` exports the "Linux" preset to
  `build/linux/<stamp>/` and a `.tar.gz`; it cannot run the probe on Windows. `libdof_kernels.so`
  is built inside Linux (`Tools/build-native-kernels.sh`). `--case-paths-only` guards file-name
  case. How the owner tests it in WSL: `docs/LINUX.md`.
- **Keep command output short** (agents' tool output was 60% shell text on 28 Nov 2026, and 43%
  of that came from commands printing over 8,000 characters): cap any command at 200 lines or
  8,000 characters, send long output to a log under `tmp_logs/` and read the part you need (exit
  code first, then `grep` the failures, then the surrounding lines). Never hide a failing exit
  code behind a pipe (`set -o pipefail` or `${PIPESTATUS[0]}`).
- **Find code with the language server before reading whole files:** the `LSP` tool where you
  have one (csharp-ls here, 11-23 s for its first load) answers "where is this used" and "where is it defined"; read only the
  lines it points at. Text search stays right for strings, data and other languages.
- **Secrets:** the OpenRouter key comes from `OPENROUTER_API_KEY` (set by the owner with
  `setx`); never write it anywhere.

## The daily loop

- **`Tools/dev.ps1`**: `-Build`, `-Test [-TestArgs '--identity-only']`, `-Import`,
  `-Game [-CaptureDirectory <dir>] [-Headless]`, `-All`, `-Doctor` (engine, SDK, every autoload,
  languages, adapters, content and save sizes). It finds Godot itself and reports test counts,
  failures and `EXPORT_VERIFY failures=N`.
  Example: `powershell -ExecutionPolicy Bypass -File Tools\dev.ps1 -All`.
- **`Tools/audit-localization.ps1`** checks the translation tables for one key translated two
  ways, a dropped `{0}` and empty values; `-Fail` makes it a gate. Report:
  `tmp_logs/localization-audit.csv`.
- **`Tools/editor-doctor.ps1`**: files each top folder puts in front of the editor, size of
  `.godot/imported`, a stale C# assembly, running editors; `-Clean` and `-Time` refuse while an
  editor holds the project.
- **`Tools/close-godot.ps1`** lists Godot processes by kind (`editor`, `run`, `daemon`) and
  closes `-Daemons`, `-Runs`, `-Editors` (asks first) or `-All -Yes`.
- **`Tools/game-folders.ps1`** puts everything the game writes into
  `Documents\Bayte Realization\Deal or Force` (needs Godot closed; `-WhatIf` prints the plan).
- **`Tools/profile-tracy.ps1 -Save <copy.dofsave> -Days 30`**: a headless Tracy timeline of a
  save (build switch `-p:DofTracy=true`, records with `DOF_TRACY=1`). How to read it and
  dotnet-trace/counters: `docs/PROFILING_2026_11_17_RU.md`.

## Looking at the running game

- **With the editor open, use the editor's own Play through Godot MCP Pro** (`addons/godot_mcp`,
  server in `D:\Godot Projects\deal-or-force-tools\godot-mcp-pro-v1.17.1\server`). Without an MCP
  client: `node <server>\build\cli.js scene play`, wait about a minute, `editor screenshot`,
  `input click --x --y`, `input key --key`, `runtime exec --code "<GDScript>"`, `scene stop`.
  The map node has `FocusOn(latitude, longitude, distance)`. Stop only the game you started.
- **A second Godot cannot start beside an open editor**: the editor holds the `~lib*.dll`
  copies of every GDExtension, so the second process stops before the game loads.
  `Tools/game-capture.ps1` (Fennara runtime helper, `-Script res://path.gd`) and
  `dev.ps1 -Game` refuse in that case. Ways out: ask the owner for a window with the editor
  closed, or photograph an exported build.
- **Does every window fit?** The screens tour's fit pass, on an exported build:
  `DOF_TOUR_SCREENS=1 DOF_TOUR_FIT=1 DOF_TOUR_SCALES=1/1.2 DOF_EMULATE_PHONE=1` with `--rendering-method gl_compatibility`
  (the phone's renderer: without it the map takes the PC branch, a flat dark land; the game warns once; the S22's 1560x720
  canvas and touch profile on a PC; `1280x720` for a 16:9 phone) prints `FIT` lines per window: body
  height, squeezed scrolls, controls off the screen (`Tools/ExportVerification/SpaceFitVerification.cs`).
  The release gate checks the same at 175% on a monitor.
- **`Tools/probe-project.ps1`** builds `tmp\probe_run\`: the real project through junctions with
  only `BootGuard` autoloaded, for the `ExportVerification` probe without Fennara.

## Checking the simulation

- **`Tools/FormableTests --replay-save <file.dofsave> [days]`**: a player's campaign run forward
  read-only, stopping at the first day the simulation refuses (`REPLAY_OK` / `REPLAY_CRASH`).
  Use it before and after fixing a runtime report.
- **`Tools/SimBench <days> <seed> --soak`** (world health over ten years) and **`--kin`**
  (what kin statecraft did, flows counted by chronicle sequence): measurement, not a smoke test.
  A mechanic with one outcome looks exactly like a working mechanic in a log.
- **`Tools/SimBench <days> <seed> --wars`**: every war older than a year, every 90 days, with the
  numbers each peace decision is made of.
- **Bug reports**: Settings → `Report a problem` or the console command `report` write
  `reports/DealOrForce-report-YYYYMMDD-HHMMSS.zip`; `FormableTests --support-report-only` runs the
  same code without the engine.

## Helper servers and scripts

All deliberately plain: no SDK, no installed package. MCP servers are read when the client
window starts, so restart the window after changing one.
- **`Tools/game-mcp/server.mjs`** (`deal-or-force-dev`): `build_game`, `run_tests`, `game_verify`,
  `capture_screenshots`, `list_technologies`, `localization_audit`.
- **`Tools/knowledge-mcp/server.mjs`** (`deal-or-force-knowledge`): `search_docs`, `plan_status`,
  `list_defines`, `backlog_ideas`, `recent_work`, `data_stats`.
- **`Tools/advisor-mcp/server.mjs`** (`deal-or-force-advisor`): a second model through OpenRouter.
  `--ask` for an independent review or a bulk read; `--judge <questions.json>`
  (`google/gemini-decision-1`) for cheap yes/no, choice or score triage. It classifies and does
  not explain; its votes are not evidence, and its "safe" is not a safety review.
- **`Tools/harness-sync.mjs`** keeps skill copies in step (`.agents` → `.cursor`/`.devin`);
  `--apply` copies missing ones. **`Tools/mcp-survey.mjs`** is a read-only inventory of MCP
  servers and skills across harnesses (`--emit <harness>`, `--json`; no `--apply` on purpose).
- **External AI tooling** (REA, universal-modder, Co-op Anything): read
  `docs/AI_TOOLING_ASSESSMENT_RU.md` before installing any of them; none is registered in
  `.mcp.json`. The multiplayer checklist is `docs/COOP_ANYTHING_WORKFLOW_RU.md`.

# Agent skills

Local shared skills live in `.agents/skills/` (Antigravity), `.cursor/skills/` (Cursor/Devin) and
`.devin/skills/` (Devin): `deal-or-force-dev`, `deal-or-force-modding`, `fennara-godot`, plus
`dof-verify` (which checks prove which change), `dof-balance-ab` (multi-seed SimBench A/B with
`--define`), `dof-mechanic-block` (acceptance pipeline for a new mechanic) and `dof-plan-sync`
(read the plan, record a pass). `Tools/harness-sync.mjs` keeps the copies in step. `.agents/` is
local and ignored by Git; it is not needed to build or play the game.
