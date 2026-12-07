# Переход на Godot 4.8 RC2 .NET — 7 декабря 2026

## Что установлено

- **Источник:** официальный выпуск `godotengine/godot-builds` 4.8-rc2 (опубликован 4 декабря 2026), страница https://godotengine.org/download/archive/4.8-rc2/.
- **Файлы:**
  - `Godot_v4.8-rc2_mono_win64.zip`, 96 МБ;
  - `Godot_v4.8-rc2_mono_export_templates.tpz`, 1 130 МБ.

  SHA-512 обоих совпал с `SHA512-SUMS.txt` выпуска.
- **Редактор:** `C:\GodotEngineNet 4.8-RC2\`. Команда `--version` печатает `4.8.rc2.mono.official.5ba7e0ac4`.
- **Шаблоны экспорта:** `%APPDATA%\Godot\export_templates\4.8.rc2.mono\` (27 файлов, Windows и Android).
- Архивы лежат в `D:\Godot Projects\deal-or-force-tools\godot-4.8-rc2\downloads\`, их можно удалить.
- RC1 (`C:\GodotEngineNet 4.8-RC1\` и `export_templates\4.8.rc1.mono\`) не тронут.

## Что изменено

1. В `DealOrForce.csproj` SDK `Godot.NET.Sdk/4.8.0-rc.1` заменён на `4.8.0-rc.2`. Пакеты GodotSharp 4.8.0-rc.2 восстановились, сборка `ExportRelease` проходит.
2. Путь к движку по умолчанию теперь `C:\GodotEngineNet 4.8-RC2\Godot_v4.8-rc2_mono_win64_console.exe`. Он прописан в `Tools/dev.ps1`, `Tools/EngineVersion.ps1`, `Tools/godot.cmd`, `Tools/game-mcp/server.mjs`, `Tools/HeapStat/capture-game.ps1`, `Tools/CaptureHookExitCase/Run-CaptureHookExitCase.ps1`, `Tools/build-android.ps1` и `Tools/TerrainCompiler/bake_ground_phone.py`.
3. `Tools/EngineVersion.ps1` выводит ожидаемую версию движка из SDK (`4.8.rc2.`). Поэтому `build.ps1` и `dev.ps1` не дадут собрать проект редактором RC1.
4. В Android-проекте (`deal-or-force-android`) обновлены `DealOrForceAndroid.csproj`, `Tools/build-apk.ps1` и `README.md`.
5. Исторические отчёты и списки изменений с упоминанием RC1 не правились: они описывают свои выпуски.

## Что ещё проверяется

Этим займётся сборка выпуска 0.10.1.5:

- импорт и экспорт с проверкой `EXPORT_VERIFY` внутри собранной игры;
- APK и копии на CoreCLR;
- нативные ядра `dof_kernels`.

Языковой комплект (`LanguageKit`) в последний раз проверялся на Beta3. С 7 декабря 2026 года он живёт в отдельном репозитории [Bayte-Realization/godot-language-kit](https://github.com/Bayte-Realization/godot-language-kit). Перегенерировать связки под RC2 нужно отдельно, как в разделе «Языковой комплект» документа `GODOT_BETA3_SWITCH_2026_11_15_RU.md`.

## Как переключиться (владелец)

1. Сохранить сцены и закрыть редактор RC1.
2. Открыть проект из `C:\GodotEngineNet 4.8-RC2\Godot_v4.8-rc2_mono_win64.exe`. При первом запуске он переимпортирует ресурсы.
3. Аддоны из `addons/` (вне git) проверить так же, как при переходе на Beta3.
