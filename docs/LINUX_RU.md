# Deal or Force в Linux

Как собирается версия для Linux, как попробовать её на этом компьютере с Windows через WSL и что
такая проверка может и чего не может сказать. Английская версия: `docs/LINUX.md`.

## Что такое сборка для Linux

- Предустановка экспорта **«Linux»** в `export_presets.cfg`: x86_64, .NET, те же фильтры
  исключения, что у Windows, плюс `*.dll, *.exe`; пакет `.pck` лежит рядом с исполняемым файлом,
  а не внутри него (как в Windows).
- `Tools\build.ps1 -Platform linux` экспортирует её в Windows и создаёт
  `build\linux\<дата_время>\Deal or Force\` и `build\linux\Deal or Force <дата_время> linux-x86_64.tar.gz`.
  В папке: `Deal or Force.x86_64` (сама игра), `Deal or Force.pck`,
  `data_DealOrForce_linuxbsd_x86_64\` (сборки игры и среда .NET для linux-x64), `game\`, `mods\`,
  `BUILD_INFO.json`, лицензии, `README-LINUX.md` / `README-LINUX.ru.md` и `Deal or Force.png`
  (значок для ярлыка). Архив сохраняет право на запуск.
- Лаунчера нет: он написан на WPF, а WPF есть только в Windows. Игра запускается напрямую.
- Внутриигровая проверка при сборке не запускается: файл для Linux не стартует в Windows.
  Её запускают в Linux (см. ниже).

Для сборки нужны .NET 10 SDK, Godot 4.8 stable .NET и шаблоны `4.8.stable.mono` (см. [BUILDING_RU.md](BUILDING_RU.md)).
Выполните команду из корня репозитория в PowerShell 7, указав свой путь к Godot.

```powershell
pwsh -File Tools\build.ps1 -Platform linux -Godot "C:\GodotEngineNet 4.8-stable\Godot_v4.8-stable_mono_win64.exe"
```

**Первая сборка для Linux скачивает среду .NET для Linux.** Godot запускает
`dotnet publish -r linux-x64 --self-contained`, и NuGet скачивает с nuget.org пакеты, которых на
этом компьютере ещё нет (проверено 7 декабря 2026 года восстановлением без сети):

| Пакет | Версия |
|---|---|
| Microsoft.NETCore.App.Runtime.linux-x64 | 10.0.15 и 8.0.34 |
| Microsoft.NETCore.App.Host.linux-x64 | 10.0.15 и 8.0.34 |
| Microsoft.AspNetCore.App.Runtime.linux-x64 | 10.0.15 и 8.0.34 |

10.0.15 нужна самой игре (net10.0), 8.0.34 — библиотеке `DealOrForce.Rules` (F#, net8.0). В
сборку попадает только среда выполнения; два других пакета SDK запрашивает при восстановлении.
После первого раза они лежат в `%USERPROFILE%\.nuget\packages`, и больше ничего не скачивается.
Ключ `-OfflineRestore` запрещает скачивание: тогда сборка называет недостающие пакеты, а экспорт
заканчивается сообщением «Build has no C#».

### Нативные ядра

`libdof_kernels.so` (сборка `native\dof_kernels` для Linux) необязателен. В Windows нет
компоновщика для Linux, поэтому сборка в Windows его не делает: без него версия для Linux
выходит со всеми ядрами на C#, сборка печатает предупреждение, в `BUILD_INFO.json` пишется
`"native_kernels": "none: every kernel runs as C#"`, а игра пишет в журнал
`[dof-kernels] available=False`. Если библиотека есть (собрана в Linux, см. ниже), сборка кладёт
её в `data_DealOrForce_linuxbsd_x86_64\`, предварительно проверив, что это разделяемая библиотека
ELF для x86-64 с нужными точками входа и что она новее исходников на Rust. Игра ищет её в своей
папке данных и рядом с `Deal or Force.x86_64`, а раньше всего — по путям из `DOF_KERNELS_PATH` и
`DOF_KERNELS_DIR`.

## Проверка в WSL (Ubuntu на этом компьютере с Windows)

### 1. Установите Ubuntu

В PowerShell, **запущенном от имени администратора**:

```powershell
wsl --install -d Ubuntu-24.04
```

Если Windows попросит перезагрузку, перезагрузитесь. При первом запуске Ubuntu спросит имя
пользователя Linux и пароль: придумайте их сами (это не ваши имя и пароль в Windows). Затем в том
же PowerShell:

```powershell
wsl --update
wsl --version
```

В выводе `wsl --version` должна быть строка `WSLg version`: именно WSLg показывает окна Linux на
рабочем столе Windows (в Windows 11 он есть).

### 2. Библиотеки, нужные игре

В Ubuntu (меню «Пуск» → «Ubuntu 24.04»):

```sh
sudo apt update
sudo apt install -y libx11-6 libxcursor1 libxinerama1 libxrandr2 libxi6 libxext6 libxrender1 \
  libxkbcommon0 libwayland-client0 libwayland-cursor0 libwayland-egl1 libgl1 libegl1 libgl1-mesa-dri \
  libvulkan1 mesa-vulkan-drivers libfontconfig1 libasound2t64 libpulse0 libicu74 \
  fonts-noto-core fonts-noto-cjk mesa-utils
```

Большая часть уже установлена, apt их пропустит. `libicu74` нужен .NET, шрифты — для китайского
текста и хинди, `mesa-utils` даёт команду `glxinfo` для проверки ниже.

Проверьте, что работает видеокарта:

```sh
glxinfo -B | grep "OpenGL renderer"
```

Там должно быть `D3D12 (<ваша видеокарта>)`. `llvmpipe` означает программную отрисовку: для
быстрой проверки подойдёт, но медленно. В этом случае обновите драйвер видеокарты в Windows.

### 3. Скопируйте сборку в файловую систему Linux

Не в `/mnt/d`: Linux читает диск Windows через медленный мост, а игра при запуске читает тысячи
файлов. Распакуйте архив в домашнюю папку Linux:

```sh
mkdir -p ~/games
tar -xzf "/mnt/d/Godot Projects/dof-linux/build/linux/Deal or Force <дата_время> linux-x86_64.tar.gz" -C ~/games
```

(Подставьте рабочую папку и имя файла, которые напечатала сборка.) tar сохраняет право на запуск.
Если вы скопировали папку иначе (Проводником в `\\wsl.localhost\Ubuntu-24.04\home\<пользователь>\games`),
разрешите запуск вручную:

```sh
chmod +x ~/games/"Deal or Force"/"Deal or Force.x86_64"
```

### 4. Запустите

```sh
cd ~/games/"Deal or Force"
./"Deal or Force.x86_64" 2>&1 | tee ~/dof-run.log
```

Окно откроется на рабочем столе Windows через WSLg.

**Графика в WSL.** В `project.godot` отрисовщик не задан, поэтому игра стартует на Forward+ через
Vulkan. В WSL Vulkan — это `dzn` из Mesa (Vulkan поверх Direct3D 12), он неполный: Godot может
выдать предупреждение, показать чёрный экран или не запуститься. Стартовый сторож игры
(`Scripts/Boot/boot_guard.gd`, цепочка для Linux: `vulkan`, затем `opengl3`) замечает запуск, не
дошедший до меню, или чёрное меню и сам перезапускает игру на OpenGL. Чтобы сразу начать с OpenGL:

```sh
./"Deal or Force.x86_64" --rendering-method gl_compatibility --rendering-driver opengl3
```

OpenGL работает только с отрисовщиком Compatibility, а в настройках проекта стоит Forward+,
поэтому указаны оба. Игра поддерживает Compatibility: это её путь для телефонов и запасной путь,
и сторож при переходе вниз записывает ту же пару. В WSL OpenGL работает через драйвер `d3d12` из Mesa на
настоящей видеокарте, и это надёжный вариант. Выбор, сделанный в настройках («Графический движок»)
или сторожем, хранится в `~/.local/share/godot/app_userdata/Deal or Force/graphics_override.cfg`;
удалите этот файл, чтобы начать заново.

### 5. Где журналы и сохранения

| Что | Где |
|---|---|
| Сохранения, настройки, журналы игры, снимки экрана, отчёты, моды | `~/Documents/Bayte Realization/Deal or Force/`, если у рабочего стола есть папка «Документы»; в Ubuntu из WSL (нет рабочего стола и `~/Documents`) — `~/.local/share/Bayte Realization/Deal or Force/` |
| Файлы движка: выбранный отрисовщик, `logs/godot.log` | `~/.local/share/godot/app_userdata/Deal or Force/` |
| Вывод терминала | `~/dof-run.log` (через `tee` выше) |

Правило (`GameFolders.LinuxDocuments`): `XDG_DOCUMENTS_DIR`, иначе папка «Документы» из
`~/.config/user-dirs.dirs`, иначе существующая `~/Documents`, иначе `$XDG_DATA_HOME` (по
умолчанию `~/.local/share`). Никогда не папка, из которой запустили игру. Из Windows эти папки
видны в `\\wsl.localhost\Ubuntu-24.04\home\<пользователь>\`.

### 6. Внутриигровая проверка

Та же проверка выпуска, что у сборки для Windows, но в Linux (она создаёт себе временный профиль):

```sh
cd ~/games/"Deal or Force"
DOF_VERIFICATION_DOCUMENTS=/tmp/dof-verify ./"Deal or Force.x86_64" --headless -- --verify-build > ~/dof-verify.log 2>&1
tail -3 ~/dof-verify.log
```

Удачный прогон заканчивается строкой `EXPORT_VERIFY failures=0`. В Linux её ещё ни разу не
запускали; любая ошибка — новые сведения, о которых стоит сообщить.

## Сборка libdof_kernels.so в Ubuntu

Один раз, в Ubuntu:

```sh
sudo apt install -y build-essential curl
curl --proto '=https' --tlsv1.2 -sSf https://sh.rustup.rs | sh -s -- -y
source ~/.cargo/env
```

(Это скачивает Rust с rustup.rs.) У крейта нет зависимостей, поэтому сама сборка ничего не
скачивает. Затем — каждый раз, когда меняются исходники на Rust:

```sh
cd "/mnt/d/Godot Projects/dof-linux"
CARGO_TARGET_DIR=~/.cache/dof-kernels-target bash Tools/build-native-kernels.sh
```

Скрипт запускает тесты Rust, собирает `x86_64-unknown-linux-gnu` в режиме release, удаляет
лишние символы, проверяет три точки входа, печатает самую новую версию glibc, которая нужна
библиотеке, и кладёт её в `tmp_logs/native_kernels/linux-x64/libdof_kernels.so`, откуда её
возьмёт следующая `Tools\build.ps1 -Platform linux` в Windows. `CARGO_TARGET_DIR` держит
промежуточные файлы компилятора на диске Linux: это гораздо быстрее, чем `/mnt/d`. Чтобы сразу
положить библиотеку в распакованную сборку:
`bash Tools/build-native-kernels.sh --skip-test --install ~/games/"Deal or Force"`.
В Linux то же делает `pwsh Tools/build-native-kernels.ps1 -Targets linux`, если установлен
PowerShell; в Windows эта цель останавливается с объяснением.

Библиотеке, собранной в Ubuntu 24.04, нужна glibc того же поколения или новее. В более старой
системе загрузчик не сможет её открыть, и игра возьмёт ядра на C#; ничего не сломается.

## Ограничения

- WSL годится для быстрых проверок: игра запускается, меню рисуется, кампания загружается, текст
  на всех языках, сохранения и папки, нативные ядра загружаются (`[dof-kernels] available=True`
  в журнале).
- Скорость в WSL ничего не говорит о Linux: отрисовка идёт через слой перевода в Direct3D 12, а
  Vulkan там неполный. Настоящую производительность покажет только компьютер с Linux или Steam
  Deck (режим рабочего стола: распакуйте игру в домашнюю папку и запустите её или добавьте в Steam
  как стороннюю игру).
- Результаты симуляции могут отличаться от Windows в последних битах там, где используется
  математика библиотеки C (`libm` из glibc вместо виндовой); загрузчик карты это уже учитывает
  (`MapRasterCatalog.ReconcileCrossArchitectureRegions`). Сохранения одной и той же кампании в
  Linux и Windows не обязаны совпадать бит в бит.
- На этом компьютере не проверено (Linux здесь нет): что файл игры запускается, что загружается
  среда .NET, отрисовка через Vulkan и OpenGL, звук, шрифты, диалоги выбора файла
  (`xdg-desktop-portal`), открытие папок (`xdg-open`), буфер обмена, проверка из раздела 6.
