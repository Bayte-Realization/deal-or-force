# XeSS-SR на Windows для Deal or Force

[Патч](godot-4.8-xess-status.patch) добавляет один доступный игре метод `Viewport.get_xess_status()` в [форк JyarlJung/godot](https://github.com/JyarlJung/godot/tree/25930e4ced84c522da64e65f20271e900fbc43ab). База — тег [4.8-stable-xess](https://github.com/JyarlJung/godot/releases/tag/4.8-stable-xess), коммит `25930e4ced84c522da64e65f20271e900fbc43ab`. Сам XeSS, создание контекста и интеграцию в Forward+ предоставляет форк. В штатном Godot 4.8 этого метода нет. Патч не содержит библиотек Intel.

## Как читать состояние

Опросить именно SubViewport с глобусом. При отсутствии метода возвращать 0. Сигнал привязан к текущим буферам этого окна. При смене разрешения или режима старая запись в очереди рендера не может подтвердить новый контекст.

| Код | Смысл |
|---:|---|
| 0 | Нет доступного в этом рендерере XeSS runtime. |
| 1 / 2 | Загрузились точки входа Vulkan / D3D12. Можно попробовать активировать XeSS. Выполнение ещё не подтверждено. |
| 3 / 4 | Для текущих буферов успешно записаны команды XeSS через Vulkan / D3D12 для всех видов первого прохода. Это результат вызова SDK, без ожидания завершения GPU. |
| −1 | Контекст, регистрация callback или вызов SDK завершились ошибкой. Состояние сохраняется до перенастройки буферов. |

```csharp
static int XeSSStatus(Godot.Viewport viewport) =>
    viewport.HasMethod("get_xess_status") ? (int)viewport.Call("get_xess_status") : 0;
```

Число режима извлекать через `ClassDB.ClassHasIntegerConstant` / `ClassDB.ClassGetIntegerConstant` для `Viewport` и `SCALING_3D_MODE_XESS`. В официальной сборке индекс 6 соответствует `Max`. Проверять Windows, Forward+ и активный драйвер. После выбора дождаться нескольких **отрисованных** кадров с непустой камерой. У выключенного или замороженного окна новых команд нет. При −1 или отсутствии подтверждения за время пробы вернуть прежний режим и показать фактически применённый вариант. Опрос идёт через RenderingServer, поэтому не стоит оставлять его в каждом кадре.

## Отдельная сборка Godot Mono

В [готовом релизе форка](https://github.com/JyarlJung/godot/releases/tag/4.8-stable-xess) поддержка .NET не заявлена. Для пробы через `Call` достаточно отдельно скомпилированного шаблона и обычного GodotSharp 4.8.0. Для типизированной обёртки понадобятся редактор и сгенерированные привязки. Подготовьте [среду сборки Godot для Windows](https://docs.godotengine.org/en/4.8/engine_details/development/compiling/compiling_for_windows.html), SCons, Python, SDK .NET для [модуля Mono](https://docs.godotengine.org/en/4.8/engine_details/development/compiling/compiling_with_dotnet.html) и целевой .NET 10 игры.

Пример для PowerShell 7.3+ из корня игры, Vulkan x64. Каталог для исходников должен быть новым. При наличии отдельно подготовленных зависимостей D3D12 можно заменить `d3d12=no` на `d3d12=yes` для всех трёх целей. Команды ничего не устанавливают в основной редактор.

Для сборки только проверенного Vulkan-шаблона из Developer PowerShell VS 2026 с [SCons 4.10.1](https://pypi.org/project/SCons/4.10.1/) и Python 3.14 выполнить следующий блок. Для этого отдельного теста отключены AccessKit и ANGLE. Учитывать это ограничение при подготовке публичной сборки.

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$patch = (Resolve-Path 'Tools/Graphics/XeSS/godot-4.8-xess-status.patch').Path
$src = Join-Path $env:LOCALAPPDATA 'DoF-Builds\godot-4.8-xess-25930e4'
if (Test-Path -LiteralPath $src) { throw 'Choose an empty location for the fork.' }
git clone --branch 4.8-stable-xess --depth 1 --single-branch https://github.com/JyarlJung/godot.git $src
Push-Location $src
try {
    if ((git rev-parse HEAD) -ne '25930e4ced84c522da64e65f20271e900fbc43ab') { throw 'Unexpected revision' }
    git apply --check --whitespace=error-all $patch
    git apply $patch
    $build = @('platform=windows', 'arch=x86_64', 'module_mono_enabled=yes',
               'vulkan=yes', 'd3d12=no', 'use_xess=yes')
    python -m SCons @build target=template_release accesskit=no angle=no debug_symbols=no lto=none msvc_version=14.5 -j8
} finally {
    Pop-Location
}
```

Для сборки собственного редактора и типизированных привязок можно продолжить в том же сеансе. Этот дополнительный путь не проверялся.

```powershell
Push-Location $src
try {
    scons @build target=editor
    $editors = @(Get-ChildItem bin -Filter 'godot.windows.editor*.exe' |
        Where-Object { $_.Name -match '\.mono\.' -and $_.Name -notmatch '\.console\.' })
    if ($editors.Count -ne 1) { throw 'Expect one Mono editor.' }
    New-Item -ItemType File -Path 'bin\._sc_' | Out-Null
    Start-Process -FilePath $editors[0].FullName -ArgumentList '--headless','--generate-mono-glue','modules/mono/glue' -WorkingDirectory $src -WindowStyle Hidden -Wait -PassThru |
        ForEach-Object { if ($_.ExitCode) { throw "Mono glue exit $($_.ExitCode)" } }
    python modules/mono/build_scripts/build_assemblies.py --godot-output-dir=./bin
    scons @build target=template_debug
    scons @build target=template_release
} finally {
    Pop-Location
}
```

Метка [`._sc_`](https://docs.godotengine.org/en/4.8/tutorials/io/data_paths.html#self-contained-mode) изолирует настройки редактора. В копии проекта укажите собственные Windows-шаблоны из `bin`. Проверьте согласованность привязок GodotSharp редактора и игры при восстановлении NuGet. Для проверки метода через `Call` новые типизированные свойства в коде игры не требуются.

## Проверка

1. Без доступной библиотеки в Forward+ проверить код 0. В штатном редакторе и на Android обработать отсутствие метода.
2. Для пробы с [совместимой библиотекой Intel](https://github.com/intel/xess/releases/tag/v3.0.2) использовать только уже разрешённую для проекта поставку. [Инструкция форка](https://github.com/JyarlJung/godot/blob/25930e4ced84c522da64e65f20271e900fbc43ab/XESS.md) описывает `libxess.dll` рядом с бинарником. Для экспорта при переключении в рантайме проверить выбор `Export Xess` и наличие библиотеки в конечной папке.
3. Два окна с 3D-камерами, масштаб 0,67. Активировать XeSS только в первом. Ожидать 1 → 3 или 2 → 4, во втором остаётся 1 или 2. Сменить масштаб, переключить на FSR2, проверить сброс. Сравнить кадры с движением камеры, переход из глобуса в плоскую карту, тонкие границы и разборчивость подписей.

**Что проверено 15 декабря.** Все 12 исходных файлов совпали по Git blob ID с указанным коммитом. Прошли `git apply --check --whitespace=error-all` и `git diff --check`. Собран Windows x64 `template_release` с MSVC 14.5 и Windows SDK 10.0.26100.0. Изолированная C#-сцена запустилась на GeForce RTX 3060, Forward+, Vulkan 1.4.341, .NET 10.0.16 и штатном GodotSharp 4.8.0. Без Intel DLL проверены код 0 в обоих окнах, наличие изображения, смена масштаба и переключение на FSR2. Штатный шаблон Godot 4.8 ожидаемо не имеет этого метода. D3D12 и мобильные платформы в прогон не входили.

С подписанной библиотекой Intel из SDK 3.0.2 (версия XeSS-SR в логе 2.0.2) на той же сцене получены следующие состояния.

| Этап | Тестовый SubViewport | Контрольный SubViewport |
|---|---:|---:|
| До включения | 1 | 1 |
| 428×241 → 640×360 | 3 | 1 |
| После смены масштаба | 1 | 1 |
| 480×270 → 640×360 | 3 | 1 |
| Переключение на FSR2 | 1 | 1 |

Результат кадра считан с тестового окна после первого переключения. Код 3 подтвердил успешный вызов `xessVKExecute`, а изображение содержало объект сцены. Этот тест проверяет работу интерфейса и изоляцию окон. Для сравнения частоты кадров и качества карты нужен отдельный прогон самой игры.
