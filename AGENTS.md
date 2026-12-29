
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

## CodeScene

- After editing code, run CodeHealth MCP `code_health_review` on each changed source file it supports.
  Include new files. Compare against the starting revision and identify issues introduced by the change.
- Fix regressions, repeat the review and confirm the result with `code_health_score`. Before committing,
  run `pre_commit_code_health_safeguard` in the relevant worktree. Check its verdict and file count.
  Use `analyze_change_set` against the stated base for a branch review.
- Keep a dated record under `tmp_logs/codehealth/` with relative paths, the baseline and reviewed revisions
  or file hashes, before and after results, findings, changes and verification. Include a short summary
  in the development pass or handoff. Record any unavailable checks and remaining risks explicitly.
  Keep secrets, private paths and source excerpts out of reports.
- Keep thresholds, exclusions and unrelated edits intact. Run the relevant game tests as well.
  When citing CodeScene Cloud, identify its analyzed revision separately from local results.

## Start with the current state

- For status, check Git, `GameVersion.props`, the newest `docs/DEVELOPMENT_PASS_*_RU.md` and the top of
  `docs/MASTER_DEVELOPMENT_PLAN_RU.md`. Read only matching rows. Old plans and chat history are historical evidence.
- Simulation stays independent of Godot. Use campaign commands, saves and fingerprints. Keep player and AI rules
  aligned. For UI, read `.agents/rules/atlas-interface.md` when available. Use theme tokens and check translations.
- For local history, skills and MCP setup see `docs/CODEX_RU.md`. Prefer a narrow search, one relevant skill and
  short log excerpts (about 4,000 characters). For 3-studio coordination (`antigravity`, `codex`, `claude`) via
  `deal-or-force-studio`, use `board(studio="codex", compact=true)` (shows unread note counts without mutating the board),
  `inbox(studio="codex")`, `studios(studio="codex", ...)` and `note`/`notify_codex`.
- See `docs/AGENT_RUNBOOK.md` for commands, the screens tour, simulation checks, helper servers and skills.
  Read the relevant section before running a procedure. Use `Tools/dev.ps1` for the daily build and tests.
- When the editor is open, use its Play via Godot MCP Pro. Never start a second project instance beside it.
  Stop only what you started. Use an exported build for separate captures.
- Before installing REA, universal-modder or Co-op Anything read `docs/AI_TOOLING_ASSESSMENT_RU.md`.
  The multiplayer checklist is `docs/COOP_ANYTHING_WORKFLOW_RU.md`.
