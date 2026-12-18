# Правила имён и форм данных (`DATA_RULES_RU`)

Единый стандарт для каталогов `game/` и `mods/_templates/` (а также для новых модов).
Автоматический замок против новых отступлений — тест `ContentShapeTests` (`Tools/FormableTests --content-shape-only`).

## 1. Имена файлов

- Стандартное имя файла данных: **`NN_тема.json`** (или `.yml` / `.yaml`), где `NN` — две цифры порядка загрузки (`00`..`99`), а `тема` — латиница в `snake_case` (`^[0-9]{2}_[a-z0-9_]+\.(json|yml|yaml)$`).
- Загрузка на один уровень в пределах каталога вида:
  - `common/<вид>/*.json|yml|yaml`, `events/*.json|yml|yaml`, `interface/*.json|yml|yaml`, `gui/*.json|yml|yaml`, `fonts/*.json|yml|yaml`, `sound/*.json|yml|yaml`, `music/*.json|yml|yaml`, `presentation/*.json|yml|yaml`;
  - явно допускается один тематический подуровень там, где он задан структурой:
    - `history/{countries,states,diplomacy,conflicts,factions,units}/<сценарий>/` (например `2024/`) и `history/provinces/terrain/`;
    - `localization/<язык>/`;
    - `map_data/{cities,crossings,lakes,townspeople,state_regions,hydrography}/`;
    - `scenarios/<id>/scenario.json`, `skins/<id>/skin.json` и ресурсы под `gfx/**`.
- Вложенные глубже подпапки не подхватываются втихую: `GameDataLoader.TopLevelDataFiles` пишет явное предупреждение в `package.Errors` и пропускает файл.

### Файлы с закреплёнными именами

При замене отдельного файла через `exclude_paths` важен его полный путь. Поэтому ниже у поставляемых данных сохраняются исходные имена. Проверка сверяет типы значений и назначение каждого такого файла. Обычным дополнениям по-прежнему подходит имя `NN_тема.json`.

- В `common/defines` файлы `112_service_eligibility.json` и `113_service_pool.json` читаются вслед за `111_frontier_peace.json` и до `11_research.json`. Игра сортирует имена как текст. Первый файл определяет три доли, второй содержит переключатель и три численных параметра призыва.
- В `gui` слой `zz_821_army_roster.json` задаёт прямоугольник `hud.army_panel.touch` после числовых слоёв. Образец `mods/_templates/placement_queues/gui/placement_queues.json` заменяет четыре цвета и четыре размера из `game/gui/94_placement_queues.json`.
- В `gfx/models/districts` имена базовых файлов образованы из роли (`capital` или `town`) и периода (`sail`, `steam` или `container`). Например, `town_steam.json` содержит `"kind": "town"`, `"period": "steam"` и две сетки, `mesh` и `detail`. Проверяются обе сетки.

### Модели городов и гаваней в модах

Положите файл модели прямо в `gfx/models/districts`, `gfx/models/harbors` или `gfx/models/harbor_detail` внутри пакета. Игра читает базовые модели, содержимое сценария, затем подключённые пакеты в порядке их загрузки. Сортировка имён действует внутри одного пакета. Более поздняя корректная модель заменяет предыдущую по роли и периоду. При ошибке в геометрии игра оставляет предыдущую модель и указывает путь к проблемному файлу в предупреждении.

Для кварталов одна запись заменяет обе степени детализации. При отсутствии `detail` прежняя ближняя сетка снимается. Запись `{"kind":"town","period":"sail","enabled":false}` отключает обе сетки этой пары. Для гаваней обычный и детальный виды загружаются отдельно. Например, `{"period":"steam","enabled":false}` в `gfx/models/harbor_detail/90_no_steam_close.json` отключает только подробный вариант парового периода.

## 2. Идентификаторы (`id`)

- Стандартный идентификатор верхнего уровня — **`snake_case`** (латиница/цифры/`_`; для токенов интерфейса, шрифтов и локализации допускаются разделённые точкой сегменты вроде `text.accent` или `ui.display`).
- Регулярное выражение для ключей: `^[a-z0-9_]+(\.[a-z0-9_]+)*$`.

## 3. Форма корня файла

- По умолчанию каждый файл данных — это плоский JSON/YAML-объект формата **«`id` → объект»**:
  ```json
  {
    "my_entry": {
      "name": "Example"
    }
  }
  ```
- **Новые внешние обёртки запрещены.** Нельзя заворачивать записи нового каталога в `{ "items": { ... } }`, `{ "entries": { ... } }` или `{ "<имя_папки>": { ... } }`.

## 4. Удаление записей

- Единственный канонический способ удалить запись из базового каталога или раннего мода:
  ```json
  {
    "existing_id": {
      "remove": true
    }
  }
  ```
- Через общую проверку `GameDataLoader.TryReadRemoveFlag` / `GameDataLoader.IsRemoved` ключ `"remove": true` работает единообразно во всех словарных каталогах, принимающих моды.
- Устаревшие псевдонимы `"removed": true` и `"disabled": true` поддерживаются только как совместимость для старых сторонних пакетов (с обязательной записью предупреждения в `ModLoader.Log`) и **строго запрещены** в `game/` и `mods/_templates/`.

## 5. Принятые исторические исключения

Исторические отступления оставлены в явном белом списке в `ContentShapeTests.cs`, чтобы не ломать существующие кампании и сохранения. Новые файлы за пределами этого закрытого перечня тест отклоняет.

1. **Имена файлов**:
   - `history/states/<сценарий>/<ISO3>.json` (по коду страны) и четыре исторических сводки в `history/states/2024/` (`lakes.json`, `unclaimed.json`, `zz_strategic_deposits.json`, `zz_world_resources.json`);
   - трёхзначные и буквенные исторические файлы базы в `common/defines/100_*..111_*`, `common/modifiers/49b_*`, `49c_*`, `common/opinion_modifiers/100_*..101_*`
   - служебные/геометрические файлы `map_data/*.json`, `map_data/hydrography/*.json`, `gfx/interface/icons/*_palette.json`, `gfx/leaders/anonymous_portrait.source.json`, `gfx/models/trade/*.json`;
   - старые примеры в `mods/_templates/` до рефакторинга (явный закрытый список из 18 файлов).
2. **Регистр ключей (`PascalCase` / `UPPER_TAG`)**:
   - `PascalCase` / legacy: `common/defines`, `common/goods`, `common/buildings`, `common/peace_terms` (переход товаров и зданий на `snake_case` с псевдонимами — отдельный этап после E10);
   - ISO-теги `UPPER_TAG`: `common/countries`, `common/country_merges`, `history/countries/*`, `history/units/*`;
   - ключи секций инспектора `common/editor` и метаданные `anonymous_portrait.source.json`, `_comment`.
3. **Необъектные таблицы и исторические обёртки**:
   - плоские таблицы чисел/флагов/настроек: `common/defines`, `common/attention`, `common/inflation`, `common/militia`, `common/secession`, `common/stability`, `common/programme`, `common/world_layers`, `common/diagnostics`, `common/performance`, `common/deterrence`, `common/coups`, `common/news`, `common/flags`, `common/governance`, `history/units/*`, `map_data/*`;
   - многоколлекционные/исторические форматы и слои облика: `common/ai_strategy` (`profiles`, `country_profiles`), `common/budget` (`taxation`, `revenues`, `expenses`), `common/deals` (`answer_kinds`, `trade_presets`), `common/deal_terms` (`trade_agreement`), `common/dynasties` (`dynasties`), `common/editor` (`country`, `region`), `common/event_pictures` (`events`, `keywords`), `common/flag_designs` (`flag_designs`), `common/flags` (`qualifiers`, `flag_context`, `fallbacks`, `identities`), `common/governance` (`transitions`, `base`), `common/handbook` (`topics`, `articles`), `common/naming` (`lands`), `common/organizations` (`charters`, `doctrines`), `common/peace_terms` (`terms`), `common/programme` (`lines`), `common/rulers` (`offices`, `traits`, `portfolios`, `names`), `history/conflicts`, `history/diplomacy`, `history/factions`, `history/pops`, `history/faiths`, `interface`, `gui`, `fonts`, `sound`, `music`, `presentation`, `gfx`, `skins/<id>/skin.json`.

## 6. Проверка и запуск

- Перед правкой или добавлением данных в `game/` или `mods/_templates/` запускайте:
  ```powershell
  FormableTests.exe --content-shape-only
  FormableTests.exe --mod-reach-only
  FormableTests.exe --modder-examples-only
  powershell -ExecutionPolicy Bypass -File Tools\audit-localization.ps1 -Fail
  ```
- В документации и шаблонах `mods/_templates/` не допускаются ссылки на сторонние коммерческие игры/движки и устаревшие пути вроде `net8.0` или `game/interface/skin.json` (актуально: `net10.0`, `game/interface/00_skin.json`).
