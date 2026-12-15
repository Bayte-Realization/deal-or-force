# Внешние ресурсы Deal or Force · 15 декабря 2026

**Перед Google Play** стоит сверить атрибуцию материалов и состав фактической поставки. Для скорости на Android полезнее всего связать длинные кадры на S22 с конкретными задачами CPU и GPU. Оснований добавлять ещё один фреймворк в релиз по итогам аудита нет.

В обзоре отдельно указаны инструменты разработки, содержимое проверенной сборки и эксперименты. Перечень относится к состоянию проекта на 15 декабря.

## Инструменты студии

| Область | Проверенный статус |
|---|---|
| Инструменты разработки | [Настройка и проверка](CODEX_RU.md). Факт регистрации сервера MCP сам по себе не подтверждает соединение с приложением. |
| Godot и совместная работа | [В настройках](../project.godot) 14 включённых плагинов редактора. Во время проверки нашлись все 14 файлов. [Studio](../Tools/studio-mcp/server.mjs), Dev, Knowledge и Advisor имеют разные роли. |
| Работа с кодом | Для навигации по C# применяются csharp-ls и поиск по структуре кода. У [TokenEconomizer](https://github.com/microsoft/TokenEconomizer) экономия на этом проекте не измерена. |
| Внешние модели и моддинг | [Perplexity и Gemini Decision](RESEARCH_2026_11_21_RU.md) уже использовали для исследования и оценки предложений. Платные вызовы в аудите не делались. [REA, Universal Modder, Co-op Anything](AI_TOOLING_ASSESSMENT_RU.md) доступны для разработки. [Сетевая памятка](COOP_ANYTHING_WORKFLOW_RU.md) отделяет их от сетевого кода игры. |

## Что вошло в игру

- В проверенном Win64-релизе 0.11.0.0 присутствуют все 15 постоянных [**NuGet-зависимостей**](../Scripts/Simulation/StructuredData.Dependencies.props). В метаданных `DealOrForce.dll` есть прямые ссылки на 14. `K4os.Compression.LZ4.Streams` поставляется без прямой ссылки. Перед исключением проверить косвенное использование и старые сохранения. [Кэш карты](../Scripts/Simulation/MapBootCache.cs) использует LZ4 и BitFaster, [поиск объектов](../Scripts/Simulation/AiStatecraft.Diplomacy.cs) — RBush. [Tracy](PROFILING_2026_11_17_RU.md) подключается отдельно и в этой поставке отсутствует.
- В [**LanguageKit**](../LanguageKit/) есть 12 каталогов адаптеров. [Проверки Beta3](../LanguageKit/reports/beta3-2026-11-16.md) охватывали F#, Rust, Luau, Lua, Go, Zig, Nim, Odin, Kotlin и Sandbox. В старой пробе py4godot вернул 1 вместо 4 294 967 297. Для Python-Meson проверили парсер. В игре используются C#, [правила F#](../Scripts/Rules/) и [ядро Rust](../native/dof_kernels/). [Нативный Luau](../Tools/LanguageAdapters/README.md) экспериментальный. Сверить старое ограничение на Rust со свежим `GUIDE.md` отдельного комплекта, коммит `5311c3a`.
- В **сравнениях производительности** [Friflo и Arch](DATA_LAYOUT_AND_NATIVE_BENCH_2026_11_17_RU.md), [MemoryPack и MessagePack](SAVE_FORMAT_BENCH_2026_11_17_RU.md), [Nim, Zig и Odin](LANGUAGE_AND_RUNTIME_BENCH_2026_11_29_RU.md) участвовали в отдельных замерах. Встраивание [godot-bevy](https://github.com/bytemeadow/godot-bevy), RoutingKit, CORE-MATH, OpenBLAS и Rayon в релиз не подтверждено. [ADPF и Swappy](SPEED_AND_GRAPHICS_PROGRAMME_2026_11_29_RU.md) остаются кандидатами для отдельной проверки. [SimBench и dotnet-trace](PORTALPHA_PERFORMANCE_2026_12_15_RU.md) уже применялись. Следующий шаг — Perfetto на проблемных кадрах.
- Для **масштабирования карты** проверили [FSR 1/2, NVIDIA NIS и дополнительные режимы](UPSCALING_2026_12_15_RU.md). [XeSS-SR](../Tools/Graphics/XeSS/README.md) выполнил кадр на RTX 3060 в отдельном Windows-шаблоне. В штатную сборку эта возможность не вошла. Для FSR 3/4 нужен другой движковый модуль. NGX отложен владельцем. Генерацию кадров на Android эти проверки не подтверждают.

## Графика и авторство

В [обзоре инструментов графики](ART_TOOLS_2026_12_15_RU.md) описаны Cuvara `024402e` и четыре проверенных вызова. В этом аудите локальная проверка `dof-art` прошла для двух превью 1920×960, расхождений с палитрой нет. Проверка размеров и альфа-канала не оценивает художественное качество. Проверять обрезку и подписи в игре отдельно.

Сохранились [примеры работы Creative Claw](TODAY_QUEUE_2026_11_06_RU.md) и [материалы Blender](THIRD_PARTY_MEDIA.md). Отложены Retro Diffusion, PixelLab, Scenario MCP и его навыки, Aseprite MCP, ComfyUI MCP и Text-to-3D, Tripo/Meshy, Spiffy, GripForge и Glob Game Forge. Доступный Game Asset Studio не подтверждает установку одноимённого стороннего проекта. Из каталога игровых навыков выбрана локальная проверка эталонов.

В [README](../README.ru.md), [титрах](../Scripts/ui/CreditsModalView.cs) и [уведомлениях игры](../game/THIRD_PARTY_NOTICES.md) уже есть авторы и источники. Версия SDK в [корневом файле](../THIRD_PARTY_NOTICES.md) и [проекте](../DealOrForce.csproj) теперь совпадает — 4.8.0. Перед выпуском сопоставить [реестр флагов](../game/gfx/CREDITS.md) с фактическими файлами и уточнить происхождение звука и десяти иллюстраций эпох. Указанный ранее 21 вариант флагов с пробелами в атрибуции — исторический подсчёт. [Реестр карт и данных](HISTORICAL_SOURCES_AND_LICENSES_RU.md) требует отдельной сверки для каждого нового сценария.
