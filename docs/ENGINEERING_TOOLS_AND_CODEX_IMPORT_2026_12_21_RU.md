# Инженерные инструменты и импорт плагинов Codex в Antigravity (21 декабря 2026)

> **Статус:** проверено на живой конфигурации Antigravity (`GetAllPlugins`: 56 → 58 плагинов) и живыми stdio JSON-RPC рукопожатиями (`initialize` + `tools/list` + `tools/call`) 21 декабря 2026 года.
> **Безопасность:** секреты, API-ключи и токены не копировались и не печатались; `~/.gemini/config/config.json` вручную не редактировался; рабочий каталог `d:\Godot Projects\deal-or-force-godot-4-8` и worktree Codex не затрагивались.

---

## 1. Установленные и проверенные CLI-инструменты

Для работы с WASM-моддингом, структурным рефакторингом, графами зависимостей и локальными MCP-серверами проверены и доустановлены общие CLI-пререквизиты (кэши `TEMP`/`TMP` и `UV_CACHE_DIR` направлены на диск `D:`, свободное место на `C:` сохранено > 7.8 ГБ):

| Инструмент | Версия / состояние | Путь | Назначение |
| :--- | :--- | :--- | :--- |
| `rustc` / `rustup` | `rustc 1.100.0 (0ef1bc386 2026-11-09)` + установлен target **`wasm32-unknown-unknown`** | `C:\Users\User\.cargo\bin\rustc.exe` | Сборка нативных ядер и WASM-модов (`wasm32-unknown-unknown` подтверждён через `rustup target list --installed`) |
| `ast-grep` (`sg`) | **`ast-grep 0.51.4`** (установлен через `uv tool install ast-grep-cli`) | `C:\Users\User\.local\bin\ast-grep.exe` (`sg.exe`) | Структурный AST-поиск и YAML-правила рефакторинга (C#, Rust, Python, JS/TS, Go) |
| `rust-anything` | `rust-anything 6.0.0` | `C:\Users\User\.cargo\bin\rust-anything.exe` | Профилирование, генерация Rust-мостов, запись/дифф/бенчмарк и gate-проверки портирования |
| `serena` | `Serena 2.1.0` | `C:\Users\User\.local\bin\serena.exe` | Семантическая LSP-навигация и точечное редактирование символов |
| `code-review-graph` | `code-review-graph 2.4.0` | `C:\Users\User\.local\bin\code-review-graph.exe` | Инкрементальный граф зависимостей, радиус влияния (`impact`), поиск мёртвого кода |
| `desloppify` | `desloppify 1.0` (Python 3.13.14) | `C:\Users\User\.local\bin\desloppify.exe` | Аудит качества кода, дублирования и структурного «слопа» |
| `uv` | `uv 0.12.0` | `C:\Users\User\.local\bin\uv.exe` | Установка и изоляция Python CLI-инструментов |

Для запуска этих CLI из PowerShell в чистой сессии добавляйте пользовательские каталоги в `PATH`:

```powershell
$env:PATH = "C:\Program Files\dotnet;$env:USERPROFILE\.cargo\bin;$env:USERPROFILE\.local\bin;$env:PATH"
```

---

## 2. Плагин 1: `codex-engineering-suite`

- **Каталог установки:** `C:\Users\User\.gemini\config\plugins\codex-engineering-suite\`
- **Файлы:** `plugin.json`, `mcp_config.json`, `README.md`, `skills/{ctx-doctor,ctx-stats,ctx-upgrade,codex-engineering-suite}/SKILL.md`
- **Статус по умолчанию:** `"disabled": true` (по аналогии с `ported-extra-mcp` — чтобы не загружать 291 MCP-схему инструментов, из которых 207 принадлежат `rea`, в каждую лёгкую сессию Deal or Force; включается живым тумблером без перезапуска).
- **Проверка live-реестра Antigravity (`GetAllPlugins`):** обнаружен как `codex-engineering-suite` (`isGlobal: true`, `skillCount: 4`, `mcpCount: 6`, префиксы серверов `codex-engineering-suite_*`).

### 2.1. Результаты живых stdio JSON-RPC smoke-тестов MCP-серверов

Все 6 кандидатов протестированы напрямую по stdio протоколом MCP (`initialize` → `notifications/initialized` → `tools/list`, плюс живой `tools/call` для `context-mode` и `ast-grep`) с использованием **точных** `command`, `args` и `env` из `mcp_config.json`:

| MCP-сервер | Статус | Инструментов | `serverInfo` | Время отклика | Команда запуска и особенности |
| :--- | :--- | ---: | :--- | ---: | :--- |
| **`context-mode`** | **PASS** (`initialize` + `tools/list` + `tools/call(ctx_doctor)` `isError=False`) | **9** | `context-mode` (`2.2.21`, `serverInfo.version: dev`, Node `v24.22.3`) | 201–1509 мс | `C:\Users\User\.codex\tools\context-mode\node_modules\node-win-x64\bin\node.exe` + `...\context-mode\server.mjs --agent gemini` *(см. примечание ниже)* |
| **`ast-grep`** | **PASS** (`initialize` + `tools/list` + `tools/call(test_match_code_rule)` `isError=False`) | **4** | `ast-grep` | 555–2476 мс | `D:\Godot Projects\deal-or-force-tools\ast-grep-mcp\.venv\Scripts\python.exe` + `main.py`, `env.AST_GREP_PATH = C:\Users\User\.local\bin\ast-grep.exe` *(проверено даже без `.local\bin` в `PATH`)* |
| **`serena`** | **PASS** (`initialize` + `tools/list`) | **3** (`activate_project`, `initial_instructions`, `serena_repl`) | `Serena` `2.1.0` | 959 мс | `C:\Users\User\.local\bin\serena.exe start-mcp-server --enable-web-dashboard false --enable-gui-log-window false` *(без всплывающих окон и вкладок браузера)* |
| **`rust-anything`** | **PASS** (`initialize` + `tools/list`) | **38** | `rust-anything` `6.0.0` | 101 мс | `C:\Users\User\.cargo\bin\rust-anything.exe mcp` |
| **`code-review-graph`** | **PASS** (`initialize` + `tools/list`) | **30** | `code-review-graph` `2.4.0` | 862 мс | `C:\Users\User\.local\bin\code-review-graph.exe serve` |
| **`rea`** | **PASS** (`initialize` + `tools/list`) | **207** | `rea` `6.7.0` | 1125 мс | `C:\Users\User\.cache\codex-runtimes\codex-primary-runtime\dependencies\node\bin\node.exe` + `...\rea-agents\scripts\rea.mjs mcp` |

#### Важные технические находки при проверке MCP

1. **`context-mode` (`2.2.21`) в Antigravity — живая диагностика `D1`–`D11` и известные ограничения (`#1410`, `#1556`, `#1610`):**
   - Команда `cli.mjs doctor --agents antigravity` явно сообщает: `Antigravity is not a supported host today` (поддерживаются `claude-code, codex, gemini, qwen, copilot-cli, vscode, kiro, zcode, pi, opencode, omp`).
   - При запуске `server.mjs --agent antigravity` рукопожатие `initialize` и `tools/list` проходят (9 инструментов), но живой вызов `tools/call(ctx_doctor)` возвращает ошибку `isError=True` (`context-mode: unknown --agent antigravity` / `Project source --agent is missing`).
   - При запуске **`server.mjs --agent gemini`** с `clientInfo.name = "antigravity"` и **`cwd = C:\Users\User\.gemini\config\plugins\codex-engineering-suite`** (имитация запуска плагина из Antigravity):
     - **`D2 node` (`Node v24.22.3`), `D4`, `D5b`, `D6 MCP`, `D7 project and worktree`, `D8 context.db`, `D9 index`, `D10 enforcement mode`, `D11 shell` (`Git Bash: C:\Program Files\Git\bin\bash.exe`) — все `PASS`.**
     - **`D1 version` — `WARN`** (`2.2.21 (b149b2a)`, на npm есть `2.2.23`); **`D3 host config` и `D5 hook round trip` — `WARN`** (`Antigravity is not a supported host today. The MCP server runs here; hooks are not checked`).
     - Живой вызов **`ctx_execute`** (`javascript`, `console.log(2+2)`) отработал чисто (`isError=False`, вывод `4`).
   - **Ограничения, о которых нужно помнить:**
     - Хуки формата Gemini CLI (`BeforeTool`/`AfterTool`) **несовместимы** со схемой хуков Antigravity, поэтому `hooks.json` в `codex-engineering-suite` намеренно **не установлен** — сервер работает в безопасном режиме MCP по запросу (как и в Codex).
     - В upstream (`mksglu/context-mode` `#1410`/`#1556`/`#1610`) отмечено, что Antigravity запускает плагинные MCP-серверы с `process.cwd()` внутри папки плагина. Хотя на локальной версии `2.2.21` `D7` и `ctx_execute` с таким `cwd` не падают, относительные пути и привязка сессионного журнала (`spawn-cwd` / `NO_PROJECT` / `ctx_resume`) могут указывать на каталог плагина вместо репозитория проекта — в командах `ctx_execute` и `ctx_index` всегда передавайте **абсолютные пути** к целевому workspace.
2. **`ast-grep-mcp` и `AST_GREP_PATH`:**
   - В `env` сервера явно задан `"AST_GREP_PATH": "C:\\Users\\User\\.local\\bin\\ast-grep.exe"`, благодаря чему MCP находит `ast-grep` независимо от того, унаследовал ли процесс Antigravity пользовательский `PATH`.
   - Живой вызов `test_match_code_rule` на C#-сниппете `int x = 1;` вернул валидный JSON-матч с диапазоном байтов `0..10`.
   - Примечание по upstream `ast-grep-mcp`: инструмент `dump_syntax_tree` запускает `ast-grep run` без явного `stdin=DEVNULL`, что в Windows stdio-режиме может блокировать вызов на чтении stdin; для поиска и проверки правил используйте `find_code`, `find_code_by_rule` и `test_match_code_rule` (или CLI `ast-grep --debug-query=cst`).
3. **`code-review-graph` (`2.4.0`):**
   - Поддерживает инкрементальный граф для **C# и Rust** и интеграцию с Antigravity через stdio MCP.
   - Живое рукопожатие подтверждено для команды `code-review-graph.exe serve` (**30 инструментов**, 862 мс; альтернативный алиас — `code-review-graph mcp`).
4. **Коллизии имён MCP:** проверены все 14 глобальных MCP-серверов (`~/.gemini/config/mcp_config.json`) и все 44 MCP-сервера из 56 существующих плагинов — ни один из 6 добавленных серверов не дублирует уже активные MCP.

### 2.2. Навыки в составе `codex-engineering-suite` (4 навыка)

- `ctx-doctor` — диагностическая таблица `context-mode`.
- `ctx-stats` — отчёт по объёму сэкономленного контекста `context-mode`.
- `ctx-upgrade` — проверка/обновление `context-mode`.
- `codex-engineering-suite` — краткая матрица выбора инструментов (`context-mode`, `ast-grep`, `serena`, `rust-anything`, `code-review-graph`, `rea`, `desloppify`) и правила безопасности для Windows/Deal or Force.

---

## 3. Плагин 2: `codex-imported-skills`

- **Каталог установки:** `C:\Users\User\.gemini\config\plugins\codex-imported-skills\`
- **Файлы:** `plugin.json`, `README.md`, `skills/<77 каталогов навыков>/SKILL.md` (+ сопровождающие `references/`, `scripts/`, `assets/` из исходных пакетов)
- **Статус по умолчанию:** `"disabled": true` (по аналогии с `ported-other-stacks` — чтобы индекс навыков в обычных сессиях Deal or Force оставался компактным; включается одним кликом).
- **Дедупликация:** проверено против всех 441 существующих навыков (все 56 плагинов в `~/.gemini/config/plugins/`, встроенные навыки `builtin/skills/`, глобальные `~/.agents/skills/`) — **0 коллизий имён**, **0 ошибок валидации** YAML frontmatter и JSON.
- **Проверка live-реестра Antigravity (`GetAllPlugins`):** обнаружен как `codex-imported-skills` (`isGlobal: true`, `skillCount: 77`).

### 3.1. Состав импортированных навыков по источникам (итого 77)

| Источник Codex | Импортировано (шт.) | Навыки |
| :--- | ---: | :--- |
| `openai-primary-runtime/template-creator` | 1 | `template-creator` |
| `openai-bundled/visualize` | 1 | `visualize` |
| `openai-bundled/plan` | 1 | `plan` |
| `openai-bundled/latex` | 3 | `latex-compile`, `latex-doctor`, `texlive-runtime-installer` |
| `openai-curated-remote/test-android-apps` | 2 | `android-emulator-qa`, `android-performance` |
| `openai-curated-remote/autonom` (Android-подмножество) | 8 | `android-app-actions`, `android-debugger-agent`, `android-emulator-browser`, `android-memory-leaks`, `android-project-setup`, `android-runtime-performance`, `compose-performance-audit`, `toolchain-doctor` |
| `openai-curated-remote/game-development-studio` | 2 | `game-asset-vendoring`, `game-development-studio` |
| `openai-curated-remote/game-studio` | 6 | `game-studio`, `sprite-pipeline`, `web-game-foundations`, `phaser-2d-game`, `three-webgl-game`, `web-3d-asset-pipeline` |
| `openai-curated-remote/pr-completion` | 4 | `commit-workspace-changes`, `gh-review-comment-triage`, `merge-conflict-resolution`, `take-pr-to-completion` |
| `openai-curated-remote/la-review` | 1 | `loupe` |
| `openai-curated-remote/groundwork` | 1 | `settle` |
| `openai-curated-remote/software-data-ai-copilot` | 13 | `debug-failure`, `design-and-run-tests`, `harden-llm-integration`, `implement-feature`, `migrate-dependencies`, `migrate-interfaces-and-schemas`, `optimize-performance`, `prepare-release`, `refactor-safely`, `review-code`, `secure-code`, `triage-incident`, `understand-repository` |
| `openai-curated-remote/engineering-suite` | 18 | `api-and-interface-design`, `code-review-and-quality`, `code-simplification`, `codebase-design`, `debugging-and-error-recovery`, `deprecation-and-migration`, `diagnosing-bugs`, `documentation-and-adrs`, `domain-modeling`, `git-workflow-and-versioning`, `improve-codebase-architecture`, `incremental-implementation`, `observability-and-instrumentation`, `performance-optimization`, `planning-and-task-breakdown`, `security-and-hardening`, `spec-driven-development`, `test-driven-development` |
| `openai-curated-remote/cino-toolkit` | 3 | `grill-me`, `cino-automation-opportunity-audit`, `cino-product-design-review` |
| `openai-curated-remote/mcp-boundary` | 1 | `mcp-boundary` |
| `openai-curated-remote/mcp-precheck` | 1 | `mcp-precheck` |
| `openai-curated-remote/engineering-skills-for-go` | 8 | `go-language-engineering`, `go-performance-and-diagnostics`, `go-production-operations`, `go-project-and-api-design`, `go-security-hardening`, `go-service-boundaries`, `go-testing-and-verification`, `review-go-engineering-change` |
| `openai-curated-remote/app-696e890a45388191b24c4a36d2177201` | 3 | `compose-ui-theme`, `direct-creative-palette`, `extract-image-palette` |

---

## 4. Пропущенные пакеты и причины исключения

| Пакет / навык Codex | Причина пропуска |
| :--- | :--- |
| `openai-primary-runtime`: `documents`, `pdf`, `presentations`, `spreadsheets`, `excel-live-control` | Уже присутствуют в Antigravity внутри плагина `ported-other-stacks` (`~/.gemini/config/plugins/ported-other-stacks/skills/`). |
| `~/.codex/skills`: `bailian-*` (9 навыков) | Уже присутствуют в плагине `ported-other-stacks`. |
| `~/.codex/skills/.system`: `create-statusline`, `imagegen`, `match-settings-to-the-task`, `openai-docs`, `review-agent`, `skill-creator`, `skill-installer` | Внутренние системные навыки Codex CLI и OpenAI API-специфичные обёртки. |
| `openai-bundled`: `codex-app-tools`, `computer-use`, `unified-computer-use` | Зависят от приватного именованного канала `SKY_CUA_NATIVE_PIPE` и внутренних CUA-интерфейсов Codex. |
| `openai-bundled`: `browser`, `chrome` | Не содержат `SKILL.md` (внутренние обёртки Codex). |
| `openai-curated-remote`: `game-asset-production`, `game-performance-optimization`, `game-visual-debugging`, `game-playtest`, `game-ui-frontend`, `tmc-ui-master`, `unslop`, `cino-critical-review`, `superdesign`, `route-agents`, `build-brand-palette`, `generate-design-tokens`, `harmonize-palette` | Уже присутствуют в активном плагине `dof-creative-engineering`. |
| `openai-curated-remote`: `unity`, `unity-workbench`, `music-as-code`, `coderabbit`, `world-flag-map`, `tokeneconomizer`, `universal-modder` | Уже присутствуют в существующих плагинах Antigravity (`unity`, `ported-other-stacks`, `coderabbit`, `tokeneconomizer`, `universal-modder`, `dof-creative-engineering`). |
| `openai-curated-remote`: `twilio-developer-kit` (57 навыков), `figma`, `canva`, `frontend-design-premium`, `graphicdesignstudio`, `animationmaker`, `game` (видео-промты), `uiuxdesigner`, `vibecoder`, `codeassistant`, `programming-hub`, `openai-templates`, `openai-developers`, `work-pets`, `invideo`/`creativeclaw` доп. ad-навыки, пустые `app-*` | Зависят от внешних SaaS/OAuth MCP или несут маркетинговый/общий шум, раздувающий индекс навыков без пользы для инженерной работы над Deal or Force. |

---

## 5. Рекомендуемые дополнительные OSS-инструменты для Rust/WASM и качества кода

Для полного цикла разработки нативных Rust-ядер, WASM-модов и контроля качества монолитов в Deal or Force рекомендуется дополнять установленный набор следующими утилитами:

| Инструмент | Область | Рекомендуемое применение в Deal or Force |
| :--- | :--- | :--- |
| **`Binaryen` (`wasm-opt`)** | Оптимизация `.wasm` | Постобработка `wasm-opt -Oz` / `-O3` для уменьшения размера и инструкций WASM-модов (`mods/_templates/wasm_rust_mod/`). |
| **`wasm-tools` (`validate` / `strip`)** | Валидация и очистка `.wasm` | Проверка соответствия профилю поддерживаемых WASM-расширений (`wasm-tools validate`) и удаление отладочных секций (`wasm-tools strip`) перед публикацией мода. |
| **`twiggy`** | Профиль размера `.wasm` | Разбор вклада функций/данных в размер скомпилированного `.wasm` (помогает убирать лишнюю панику/форматирование из `no_std`/Rust-модов). |
| **`cargo-bloat`** | Профиль размера нативных `.dll`/`.so` | Анализ размера `dof_kernels.dll` / `libdof_kernels.so` по крейтам и функциям (особенно важно для Android ARM64 сборки). |
| **`desloppify` (уже установлен `1.0`)** | Гигиена и декомпозиция кода | **Лучшая практика:** сканировать C# (`--path Scripts`) и Rust (`--path native/dof_kernels`) **раздельными** вызовами `--path`, чтобы языковые детекторы и метрики долга не смешивались между `.cs` и `.rs`. |

---

## 6. Как включить и использовать плагины в Antigravity

Antigravity автоматически обнаруживает плагины в `%USERPROFILE%\.gemini\config\plugins\<dir>\plugin.json` — дополнительная регистрация в `installed_plugins.json` или ручная правка `config.json` **не требуются** (ручное редактирование `config.json` запрещено правилами Antigravity).

1. **Включение / выключение через UI:**
   - Откройте страницы плагинов в **Customizations → Plugins**:
     - [codex-engineering-suite](customization://codex-engineering-suite)
     - [codex-imported-skills](customization://codex-imported-skills)
   - Переключите тумблер **Enable** — изменение применяется на лету. Если интерфейс рабочего стола ещё не обновил кэш новых директорий на диске, обновите список плагинов или перезапустите приложение Antigravity.
2. **Проверка активных MCP-серверов:**
   - После включения `codex-engineering-suite` перейдите в **Additional Options (...) → MCP Servers** и убедитесь, что подключены серверы `codex-engineering-suite_context-mode`, `codex-engineering-suite_ast-grep`, `codex-engineering-suite_serena`, `codex-engineering-suite_rust-anything`, `codex-engineering-suite_code-review-graph` и `codex-engineering-suite_rea`.
   - Для быстрой проверки `context-mode` вызовите навык `ctx-doctor` или `ctx-stats`.
3. **Экономия токенов:**
   - Держите `codex-engineering-suite` выключенным в обычных диалогах, когда не нужны `rea` (207 инструментов) или `rust-anything` / `code-review-graph`, и включайте на время инженерных проходов по рефакторингу, портированию на Rust или реверс-инжинирингу.
   - При необходимости оставить постоянно активным только `context-mode` и `ast-grep` без 207 инструментов `rea`, достаточно вынести `rea` из `codex-engineering-suite/mcp_config.json` в отдельный toggle-плагин (например, `ported-extra-mcp`).
