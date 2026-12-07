# Редакторы Deal or Force 0.10.0.5 / PortAlpha 0.10.1.5: инженерный и UX-проект («лучше Age of History 3 на ПК и Android»)

> **Обновление целевого релиза (`2026-12-07`):** владелец повысил целевой релиз этого цикла до **`PortAlpha 0.10.1.5`** (в дополнение к официально утверждённому визуальному стилю **Draft A — Sovereign Brass & Parchment Slate**).
>
> **Назначение документа:** практический инженерный и UX-проект развития внутриигровых редакторов и мод-студии для цикла **0.10.0.5 / `PortAlpha 0.10.1.5`** (дополнение к [IDEAS_BACKLOG_RU.md](IDEAS_BACKLOG_RU.md) № 67–70 и [MODDING_GUIDE_RU.md](MODDING_GUIDE_RU.md)).
> **Принцип:** ни одного параллельного формата сохранений, экономики или скриптов. Всё строится поверх существующих каталогов `game/` и `mods/`, `ICampaignCommand` / `ContentWorkbench`, `ScenarioMapDraft`, `ProvinceCrosswalk`, `ScriptVocabulary`, `ModPackageTools` и `PlatformProfile` без нарушения детерминизма и `CampaignFingerprint`.

---

## 0. Аудит текущей базы редакторов (что уже есть в коде и где разрывы)

По состоянию ветки `PortAlpha` / `work/gemini` в игре уже реализована сильная фундаментальная прослойка, на которую опирается 0.10.0.5:

| Узел | Реализовано сейчас | Главные разрывы для UX «ПК + Android» |
|---|---|---|
| **Страны и карта** | `CountryEditorDocument` + `CountryEditorUI.cs` (`partial class DealOrForceGame`: `common/countries/90_editor_<tag>.json`, `history/countries/`, `history/rulers/`, `localization/<lang>/`, `history/provinces/<mapId>/`), `NewCountries` (`Declare`, `LayOnGround`, `Settle`), `ScenarioMapDraft` (undo/redo до 128 шагов, `StartingRelations`), `ProvinceCrosswalk` + `ScenarioMapConversion`, `ScenarioMapEditor` + `ScenarioMapCanvas` (1 палец/ЛКМ — кисть, 2 пальца — pan/pinch). | Нет пошагового мастера новой страны **прямо на карте**; нельзя создать/разделить регион кистью в `ScenarioMapEditor`; `CountryEditorUI.cs` выбирает регионы только выпадающим списком `OptionButton` и вводит координаты столицы вручную (`LineEdit` lat/lon); нет явного тумблера блокировки кисти (pan-lock) на телефоне. |
| **События и цепочки** | `ScriptVocabulary` (**69 эффектов** и **97 условий**, `DescribeConditions`, `DescribeEffects`, `CheckConditions`), `ScriptBlockEditor`, `EventFileDocument` (undo/redo до 100 шагов, `Links()`, `RenameEvent()`, проверка `EVENT_CHAIN_MISSING` и однодневных петель), `EventChains` + `Campaign.ScheduledEvents` (в `CampaignFingerprint`), `EventEditorUI.cs` (`GraphEdit` + `TryEventInGame`). | `GraphEdit` в `EventEditorUI.cs` только читает граф (узлы не соединяются мышью/пальцем, координаты не сохраняются); **нет визуального редактора дерева миссий/фокусов**; `TryEventInGame` только открывает окно события, но не тестирует условия (`Matches`/`Shortfall`) по шагам. В `ModContentStudioUI.cs` (`RefreshStudioScriptedReference`) перечислены ключи триггеров (`not_tags`, `continent`, `capital_in_region`, `has_government`), которых `ScriptedTrigger.Parse` фактически не поддерживает. |
| **Студия контента и переводы** | `ModContentStudioUI.cs` + `ModStudioDocument` (17 `ModStudioCategory` в 5 секциях, `ModStudioScaffolder`, `ModStudioSnippets`, `HotReloadCatalogs`), `ModValidator`, `Tools/audit-localization.ps1`. | `ModStudioDocument.RenderLocalizationStubs` и `ModValidator.ValidateLocalizationParity` работают только с `english` и `russian`. В `0.10.0.5` (`T3` `work/lang-0100` + `T4`) игра переходит на **12 языков**, и у авторов нет табличной матрицы перевода с защитой `{0}`. |
| **Флаги, медиа и цикл проверки** | `FlagDesign` + `FlagDesignCatalog` (`common/flag_designs/`), `FlagEditorUI.cs` (предпросмотр 160/48/20 px, экспорт PNG), `SpriteCatalog.LoadTree`, `EventPictures`, `ModPackageTools` (`.dofmod` zip-экспорт/импорт), `ModManagerRows` (`WaitingModFiles`, `PickModFile`). | Нет импортёра собственных картинок (PNG/WebP/JPEG) для флагов, портретов (`gfx/leaders/`) и картинок событий (`gfx/events/` — `EventPictures.Resolve` не использует `SpriteCatalog`); нет быстрого цикла «Сыграть отсюда → Вернуться в редактор»; в `CountryEditorUI.cs`, `FlagEditorUI.cs`, `EventEditorUI.cs`, `ModContentStudioUI.cs` высоты кнопок (32–42 px), многоколоночные сплиты (520+420 px) и прямые вызовы `OS.ShellOpen(AuthorRoot)` ломают Android UX. |

---

## 1. Мастер новой страны на карте и кисть создания / деления регионов

### 1.1. Почему это важно относительно Age of History 3

В AoH3 создание новой страны и перекройка провинций привязаны к фиксированной сценарной карте и ручным формам без живого переноса между нарезками карты. В Deal or Force есть три совместимых формата мира из единого растра `5760×2880` (`MapCatalog.StandardId = "world_standard"` — 34 138 провинций, `TacticalId = "world_tactical"` — 18 493, `CompactId = "world_compact"` — 10 370), плюс готовые механизмы `ProvinceCrosswalk`, `NewCountries` и `StatePartition`. Задача 0.10.0.5 — свести их в один бесшовный рабочий поток на карте `ScenarioMapEditor`.

### 1.2. Пошаговый «Мастер новой страны на карте» (`On-map New Country Wizard`)

Мастер запускается прямо из боковой панели `ScenarioMapEditor` (кнопка `NewCountryWizard` рядом с `EditScenarioCountry`) и из `CountryEditorUI` («Выбрать территорию и столицу на карте»), работая в контексте `ScenarioMapDraft` (для сценария) или `CountryEditorDocument` (для дата-мода):

1. **Шаг 1 — Идентичность (`Tag`, названия, цвет, строй):**
   - Проверка `NewCountries.IsTag(tag)` в реальном времени (`2–8` заглавных латинских букв/цифр, без коллизий с `Draft.Countries` и `Campaign.Nations`).
   - Автоподбор контрастного цвета (`ColorPickerButton` + HEX `#rrggbb`) с проверкой дистанции цвета от уже соседствующих стран на границе.
   - Базовые поля: название и прилагательное (минимум на активном языке + английском ключе, с дальнейшим заполнением в матрице 12 языков), `Government` (`GovernmentCatalog.All`), `Ideology` (`IdeologyCatalog.All`), `PrimaryCultures` (`DemographyCatalog.Cultures`).
   - Встроенный выбор флага: готовый превью-бейдж `FlagDesignCatalog` / `SpriteCatalog` + кнопка «Конструктор флага» (`OpenFlagEditor(tag)` поверх мастера) и кнопка «Импорт PNG/WebP» (раздел 4.1).
2. **Шаг 2 — Выделение территории кистью прямо на карте:**
   - Мастер переводит `ScenarioMapCanvas` в режим **Wizard Territory Brush** (выбранный тег становится временным целевым владельцем в `ScenarioMapDraft` или в буфере выделения `CountryEditorDocument`):
     - **Режим «Целые регионы» (по умолчанию, особенно для data-модов):** один тап/мазок по карте закрашивает весь `ScenarioState` (`StateAt(p)`), сразу добавляя `state.Id` в `CountryEditorDocument.Regions`. Это гарантирует стопроцентную совместимость с `NewCountries.LayOnGround` на всех трёх форматах карты без единой «осиротевшей» провинции.
     - **Режим «По провинциям» (кисть / заливка области):** рисует отдельные провинции (`ScenarioMapDraft.Paint` или заливка связной области региона), автоматически помечая разрезанные регионы на разделение (`StatePartition`, см. п. 1.3).
   - Прозрачная панель счётчика на карте: число выбранных провинций, затронутых регионов, оценочное население и доля ВВП донора (по формуле `NewCountries.Settle`: пропорционально `people / donor.Population` и провинциям доноров).
3. **Шаг 3 — Выбор столицы / резиденции правительства на карте:**
   - Клик по кнопке «Указать столицу на карте» включает однократный прицел на `ScenarioMapCanvas`.
   - При клике по провинции `p` (должна принадлежать новой стране и не быть водой по `Surface.WaterByProvince[p]`):
     - Берётся центр провинции `cell = Surface.ProvinceCenterCell[p]`;
     - Вычисляются географические координаты прямо из растра `Surface.Width × Surface.Height` (`5760×2880`):
       - `lon = ((cell % width + 0.5f) / width) * 360f - 180f`
       - `lat = 90f - ((cell / width + 0.5f) / height) * 180f`
     - Записываются `CapitalName`, `CapitalLatitude`, `CapitalLongitude` (для `CountryEditorDocument` / `common/countries/90_editor_<tag>.json`) и `CapitalProvinceId` в объекте нации внутри `ScenarioMapDraft._world["Nations"]` (для сценариев).
     - **Кросс-картовая гарантия:** поскольку `ScenarioMapConversion.IsProvinceScalar` автоматически переносит `CapitalProvinceId` через `ProvinceCrosswalk.ToTarget(province)` при открытии сценария на другой карте, а `CapitalLatitude`/`CapitalLongitude` вообще не зависят от нарезки провинций, столица остаётся в правильном городе на `world_standard`, `world_tactical` и `world_compact`.
4. **Шаг 4 — Предпросмотр и сохранение с валидацией:**
   - В `ScenarioMapDraft`: создаётся новая запись в `_world["Nations"]` с безопасным свободным `MapIndex >= StatePartition.FirstDynamicMapIndex` (`4000+`, аналогично `SecessionEvents.FreeMapIndex`), применяются провинции и регионы как один шаг undo/redo.
   - В `CountryEditorDocument` (мод): записываются `common/countries/90_editor_<tag>.json` (с `regions` и координатами столицы), `history/countries/90_editor_<tag>.json`, `localization/<lang>/90_editor_<tag>.json` и `history/provinces/<MapId>/90_editor_<tag>.csv` + автоматический перенос на две другие карты через `ProvinceCrosswalk.Between(MapId, other)` (`AllMaps = true`).

### 1.3. Кисть создания и деления регионов (`Region Create / Split Brush`)

Сейчас в `ScenarioMapEditor.cs` и `ScenarioMapDraft.cs` (строки 350–358) жёстко зашито правило:
`if (!Countries.Any(c => c.MapIndex == owner) || !Regions.Any(r => r.MapIndex == state && r.Owner == owner)) throw ...`
То есть кисть может перекрасить провинцию только в **уже существующий** регион целевой страны, а нового региона в `ScenarioMapDraft` создать нельзя.

Чтобы сделать **создание и деление регионов** без ломки формата `world.json`, `Campaign` и всех 3 карт:

1. **Две чёткие границы (не смешивать уровни!):**
   - **Сценарий / черновик мира (`ScenarioMapDraft`):** правит политическую и региональную разбивку уже существующих провинций (`ProvinceState`, `ProvinceOwner`, массив `States` в `_world`). Геометрия растра `provinces.png` при этом не меняется — работает мгновенно и без `Tools/MapDataCompiler`.
   - **Постоянная перекройка базового растра (`map_data/region_overrides.json` / `TerritorialTopology`):** только для случаев, когда нужно разрезать сами ячейки провинции (`Partitions` / `carve_from_iso` / `polygon` / `seed_points`), что требует офлайн-пересборки `Tools/MapDataCompiler`. В UI это честно разделяется: кисть в редакторе работает с существующими провинциями на лету; экспорт в `region_overrides.json` (полигон/затравка) вынесен как отдельная опция для карт-паков.
2. **Три инструмента кисти в `ScenarioMapEditor`:**
   - **Создать новый регион из выделения / мазка (`RegionCreateBrush`):**
     - Автор задаёт имя нового региона, тип (`kind`: `Region`, `Oblast`, `Province`, `Department` — из `StateDefinitions`) и страну-владельца (или оставляет владельца текущей кисти).
     - В `ScenarioMapDraft` выделяется новый `MapIndex >= StatePartition.FirstDynamicMapIndex` (`4000..65534`, совпадает с соглашением `StatePartition.NextMapIndex`) и уникальный строковый `Id` вида `editor_reg_<slug>`.
     - Экономика, население, постройки и залежи ресурсов (`Population`, `Buildings`, `ResourceDeposits`, `SocialClasses`) **пропорционально переносятся** из донорского региона(ов) тем же алгоритмом доли провинций/населения, что и `StatePartition.Carve` / `PeopleShare` (обязательный инвариант: сумма населения и ВВП мира не удваивается «из воздуха»!).
   - **Разделить существующий регион (`RegionSplitBrush`):**
     - Позволяет распилить крупный регион (например, для создания буферной зоны или исторического графства) по проведённой кистью границе или по компонентам связности (`StatePartition.Components`), оставляя родительский `Id` за большей частью и создавая дочерний `ScenarioState` для отрезанной части.
     - Опционально — кнопка «Объединить регионы одной страны» (обратная операция к `StatePartition.Reunify` внутри черновика).
   - **Заливка связной области («Ведро» / Flood Fill по графу соседства провинций):**
     - На `ScenarioMapSurface` (или через `ProvinceTopology.Neighbors` для активной карты и одноразово построенный граф 4-соседства ячеек для неактивных карт) заливка перекрашивает только связные провинции внутри текущего владельца или текущего региона, не перепрыгивая через моря и границы.
3. **Кросс-картовый перенос через `ProvinceCrosswalk`:**
   - В `ScenarioMapConversion.Convert` (`PoliticalLayer`) уже переносятся оба массива `ProvinceOwner` и `ProvinceState` для каждой целевой провинции по `walk.FromSource(target)`!
   - Поскольку `States` лежит в JSON-массиве мира (`_world["States"]`) и `ProvinceCrosswalk` переносит `ProvinceState[p]`, **любой созданный или разделённый в `ScenarioMapDraft` регион автоматически переносится на `world_standard`, `world_tactical` и `world_compact`** при нажатии переключателя «Формат карты» (`ScenarioMapEditor.Maps.cs`).
   - **Улучшение для 0.10.0.5:** в `ScenarioMapConversion.Convert` добавить проверку после переноса `ProvinceState`: если очень мелкий новый регион (1–2 провинции на `world_standard`) на `world_compact` не получил ни одной мажоритарной провинции (`count == 0` в `AuditDraft`), выдавать явное предупреждение в `CarryReport` (`EmptyRegions`) с кнопкой «Назначить ближайшую провинцию по центру региона», а не молча оставлять пустой регион.

### 1.4. Стек Undo/Redo и предсохранительная валидация

- **Единый стек `ScenarioMapDraft._undo` / `_redo` (до 128 шагов):**
  - Сейчас `Edit` хранит `Before`/`After` по провинциям (`Dictionary<int, Cell>`), плюс метаданные (`$scenario`, `$manifest`, `Nations`/`States` при `ReplaceEntity`).
  - Расширяем `Edit` поддержкой **коллекционных операций** (добавление/удаление записи в `Nations` или `States` при работе Мастера страны и Кисти регионов) — один мазок кисти или один шаг «Создать/разделить регион» откатывается целиком одним нажатием Undo (`Ctrl+Z` или кнопкой в тулбаре), возвращая и `ProvinceState`/`ProvinceOwner`, и пропорционально разделённое население/здания в `States`.
  - В режиме `CarryTo` на другую карту в шапке `ScenarioMapEditor` явно предупреждать (уже есть в `ScenarioMapDraft.cs:268`), что переключение карты сбрасывает стек Undo провинций.
- **Жёсткий pre-save чек-лист (`ValidateBeforeSave`):**
  - Объединяет `CountryEditorDocument.Problems()`, `ModStudioDocument.AuditDraft(Draft, Surface)` и `ModValidator.ValidateMod(ModRoot)`:
    1. У каждой земельной страны (`Owner` или `regions`) есть хотя бы 1 сухопутная провинция (или явный флаг безземельного движения `Movement`); нет «мёртвых» пустых регионов с `Population > 0` и `0` провинций;
    2. Столица страны (`CapitalProvinceId` или `CapitalLatitude/Longitude`) лежит на территории этой страны, а не в море и не у соседа;
    3. Суммарное население и стартовая казна в пределах `float.IsFinite` и без отрицательных зданий;
    4. Все ссылки `starting_wars`, `starting_alliances`, `starting_subjects`, `starting_guarantees`, `starting_pacts`, `starting_truces` указывают на реально присутствующие в сценарии теги;
    5. Запись строго через `ContentWorkbench.WriteBatch` с проверкой `expected` baseline и созданием `.bak`.

---

## 2. Визуальный редактор деревьев миссий/фокусов и цепочек событий

### 2.1. Реальная база в коде: `ScriptVocabulary`, `EventChains` и форматы каталогов

Проверка кода подтвердила точный объём скриптового языка, на котором обязан работать редактор без единого «придуманного» ключа:

- **`ScriptVocabulary.Effects` — ровно 69 терминов**, собранных программно в `ScriptVocabulary.BuildEffects()`:
  - **49 числовых полей** из `ScriptedEffects.FieldCatalogue` (`treasury`, `public_debt`, `stability`, `war_support`, `gdp`, `state.*`, `army.*`, `fleet.*`, `movement.*`, `social.*`, `research` и др.), каждое из которых через `ScriptOperation` поддерживает до 4 форм (`Add`, `_percent`, `_mult`, `_set`);
  - **12 складских резервов** `stockpile.<good>` из `StrategicStockpiles.TrackedGoods` (`Arms`, `Ammunition`, `Oil`, `Steel`, `MotorVehicles`, `Electronics`, `Food`, `Tanks`, `Artillery`, `Drones`, `CombatAircraft`, `Missiles`);
  - **6 специальных эффектов** из `ScriptedEffects.Vocabulary` (`income_share`, `gdp_share`, `grand_project_progress`, `unlock_feature`, `restrict_feature`, `income_penalty`);
  - **2 эффекта модификаторов** (`add_modifier`, `remove_modifier`).
- **`ScriptVocabulary.Conditions` — ровно 97 терминов**, собранных в `ScriptVocabulary.BuildConditions()`:
  - **9 дискретных условий**: `at_war`, `is_movement`, `tags`, `has_feature`, `missing_feature`, `has_grand_project`, `completed_grand_project`, `squeezed_chokepoint`, `nuclear_doctrine`;
  - **88 числовых условий** (с префиксами `min_` / `max_` через `ScriptVocabulary.ConditionKey`), объединённых из 28 ключей `ScriptedValues.ReadOnlyKeys`, 49 полей `ScriptedEffects.FieldCatalogue` (минус пересечение `nuclear_posture`), 12 `TrackedGoods` и `"year"` (минус `nuclear_doctrine`).
- **Цепочки событий (`EventChains.cs`):**
  - Варианты ответа `options[i]` используют `"next": "<event_id>"` и `"next_days": N`.
  - Если `next_days <= 0` у страны игрока, следующее событие поднимается немедленно при выборе ответа (`EventChains.FollowUp` -> `EventSystem.RaiseDefinition`); если `next_days > 0` (или у ИИ — минимум 1 день во избежание зацикливания за день), запланированная глава кладётся в `Campaign.ScheduledEvents` (`ScheduledCampaignEvent { NationId, EventId, Day }`), сериализуется в сейвах и входит в `CampaignFingerprint` (подтверждено `EventEditorTests.Chains`).
  - Условие `trigger` следующего события проверяется **в день его наступления** (`EventChains.RaiseDue`), что позволяет строить ветвящиеся истории по состоянию мира.
- **Техническая расчистка перед расширением:** убрать из `ModContentStudioUI.RefreshStudioScriptedReference` устаревшие/нереализованные примеры директив (`not_tags`, `continent`, `capital_in_region`, `has_government`, `has_ideology`, `has_law`, `has_modifier`, `has_tech`) и генерировать справку строго из `ScriptVocabulary.Effects` / `ScriptVocabulary.Conditions` и `ScriptedTrigger.Parse`, чтобы справочник и редактор никогда не расходились с парсером.

### 2.2. Единая модель графа для цепочек событий и деревьев миссий / фокусов

В Age of History 3 игрокам не хватает встроенного визуального редактора деревьев миссий. В Deal or Force вместо изобретения отдельного скриптового движка мы используем **два совместимых уровня поверх уже работающих систем**:

1. **Режим «Цепочки событий» (`events/*.json` — полностью на текущем движке):**
   - Узлы — объекты событий из `EventFileDocument`; рёбра — `(From, OptionIndex, To, Days)` из `EventFileDocument.Links()`.
   - Каждый `GraphNode` в `GraphEdit` показывает: заголовок, `id`, число условий `trigger`, список вариантов ответа с **индивидуальными выходными слотами** (по одному слоту на каждый `options[i]`, а не один общий слот 0 на всё событие, как сейчас в `EventEditorUI.cs:163`!), а на соединительной кривой/бейдж-метке — `+N дн.` (`"мгновенно"` если `0`, `"через 14 дн."` если `14`).
2. **Режим «Дерево миссий / национальных фокусов» (поверх `common/decisions` + `common/goals` + `events`):**
   - Каждый узел миссии/фокуса компилируется и хранится как стандартное решение (`DecisionDefinition` в `common/decisions/*.json` с `cooldown_days`, `pp_cost`/`gdp_cost_share`, `trigger`, `effects` — либо этап в `common/goals/*.json` для пассивных целей без кнопки) + опциональный триггерный флаг/модификатор завершения (уже существующий `add_modifier` с `"days": 0` или пререквизит `"completed_mission.<id>"` / `"use"` в `ScriptLibrary`), плюс необязательное поле `"next_event"` / вызов события по эффекту!
   - Если для визуального дерева в `common/missions/*.json` (или в секции `layout` внутри файла) добавляется дерево узлов:
     - `prerequisites` (массив `id` родительских миссий: режим `AND` или `any_of` `OR`), `mutually_exclusive` (взаимоисключающие ветки), `days` (срок выполнения фокуса/миссии), `trigger` (строго `ScriptedTrigger` из `ScriptVocabulary.Conditions`), `effects` (строго `ScriptedEffects` из `ScriptVocabulary.Effects`), `ai_will_do`, и координаты узла `{ "x": ..., "y": ... }` для графа.
     - **Важно по архитектуре:** если добавляется каталог `common/missions` (по образцу `GoalCatalog` и `DecisionCatalog`), он обязан читать условия/эффекты через `ScriptedTrigger.Parse` / `ScriptedEffects.Parse`, сериализовать активные/выполненные миссии в `Campaign` и примешиваться в `CampaignFingerprint` (только при наличии непустого состояния, чтобы ванильные фингерпринты 2024 года не сдвинулись). До внедрения отдельного `MissionCatalog` этот же визуальный граф может сразу редактировать цепочки `events` и цепочки `decisions` через `add_modifier` / `ScriptLibrary`!

### 2.3. Интерактивный граф: перетаскивание, соединения, двойной вид и мобильный тулбар

Преобразуем левую/верхнюю область `EventEditorUI` из статичного предпросмотра в полноценный **Node Graph Editor** на Godot `GraphEdit` + `GraphNode`, совмещая два синхронизированных представления поверх одного документа (`EventFileDocument` / `ModStudioDocument`):

- **Переключатель «Простая форма» ⇄ «Граф узлов»:** по опыту моддинга AoH2/AoH3, часть авторов быстрее собирает ветки на карточках формы (`ScriptBlockEditor`), а часть — на графе. Оба вида работают с одним и тем же JSON-документом; при переключении вкладок или промежуточном невалидном вводе в боковой панели несохранённые правки **не затираются и не блокируют форму** (по образцу `reversingTransition` и `error.Text` в `ScenarioMapEditor.EditEntity`), а просто подсвечиваются до исправления.
- **Drag & Move с сохранением координат:** при `node.PositionOffsetChanged` (или по окончании перетаскивания) координаты узла сохраняются в метаданные редактора (`//_graph_layout` в корне JSON-объекта файла — `EventCatalog` и `ModValidator` уже игнорируют ключи на `//` — либо в sidecar `.graph.json`), с 1 шагом `EventFileDocument.Change` для Undo/Redo. Кнопка «Авто-раскладка» пересчитывает DAG по уровням (как текущий алгоритм `RefreshGraph` в `EventEditorUI.cs:144-166`), если координат ещё нет.
- **Drag-to-Connect (`connection_request` / `disconnection_request`):**
  - Протягивание от выходного пина ответа `Answer i` к входному пину события `Target` сразу записывает `option["next"] = Target` (сохраняя `next_days`) через `EventFileDocument.Change`.
  - Протягивание в пустое место открывает мини-меню «Создать новое событие и связать» (мгновенно создаёт узел через `AddEvent` в точке курсора и связывает ответ).
  - В режиме дерева миссий/решений соединение выходного слота `Prerequisites ->` рисует ступенчатые/ортогональные связи пререквизитов (`prerequisites`), а взаимоисключающие ветки (`mutually_exclusive`) соединяются контрастным красным/янтарным цветом с отметкой `≠`, чтобы структура дерева читалась с первого взгляда.
- **Цветовое кодирование и диагностика прямо на графе:**
  - Зелёная линия — задержка `next_days > 0` (безопасный переход по времени).
  - Золотая/янтарная пунктирная линия — `next_days == 0` (мгновенное событие в тот же день).
  - Красная рамка узла / мигающий слот — ошибка из `EventFileDocument.Problems()` (однодневный цикл «Event A -> Event B -> Event A» с `days == 0`, ссылка на несуществующее событие, ошибка в `trigger`/`effects`).
  - Серый узел со значком внешней ссылки — событие из другого файла (`another file`), при двойном тапе/клике открывает тот файл в редакторе.
- **Touch-управление графом на Android:** вместо скрытых long-press меню (которые игроки не находят на сенсорном экране) — явная верхняя панель графа с кнопками ≥ 48 dp (`Добавить`, `Удалить`, `Отменить`, `Вписать вид`, `Меню узла`) и разделением жестов: 2 пальца — панорама/щипок, 1 палец — перетаскивание узла или протяжка связи (либо переключение на `Панорама` в общем touch-тулбаре).

### 2.4. Живой тестер условий («Проверить в игре» + пошаговый инспектор триггеров)

Сейчас `EventEditorUI.TryEventInGame` (`EventEditorUI.cs:513-541`) лишь загружает текст файла в `EventCatalog` и вызывает `EventSystem.RaiseDefinition(campaign, campaign.Player.Id, definition)` (ошибка, если уже висит другое событие, и нет никакой информации, **почему** триггер бы не сработал сам).

В 0.10.0.5 добавляем **Живой тестер триггеров прямо внутри редактора и поверх игры**:

1. **Инспектор условий в реальном времени (`TriggerLiveProbe`):**
   - Выбор тестируемой страны из `_campaign.Nations` (по умолчанию `_campaign.Player` или `_selectedNation`).
   - Для каждой строки `trigger` в `ScriptBlockEditor` показывается живая плашка напротив условия:
     - зелёный значок `✓` или красный `✗`;
     - фактическое значение в выбранной стране прямо сейчас через `ScriptedValues.TryRead(_campaign, testNation, term.Key, out var current)` (например: `Стабильность ≥ 60% · сейчас: 54% ✗`, `Находится в войне · сейчас: Нет ✗`, `Вкл. механика: Авиация · сейчас: Вкл ✓`);
     - общий вердикт `ScriptedTrigger.Parse(...).Matches(_campaign, testNation)` и дистанция до выполнения `Shortfall(_campaign, testNation)`.
2. **Улучшение кнопки «Проверить в игре» (`TryEventInGame`):**
   - Выбор режима запуска:
     - **«Показать сейчас (игнорировать триггер)»** — текущее поведение `RaiseDefinition`, но с предварительным авто-закрытием или очередью, если у игрока уже висит тестовое событие;
     - **«Проверить как в кампании (с триггером)»** — проверяет `Suits` + `Trigger.Matches`, и если условие ложно, показывает точный список проваленных строк без закрытия редактора;
     - **«Промотать N дней цепочки (песочница)»** — опциональная проверка в клонированном/тестовом прогоне («Сыграть отсюда», раздел 4.2), чтобы не ломать текущую кампанию.

### 2.5. Человекочитаемое превью (`Human-Readable Preview`)

На основе уже существующих `ScriptVocabulary.DescribeConditions`, `ScriptVocabulary.DescribeEffects` (`ScriptedEffects.Lines`) и `EventEditorUI.RefreshPreview`:
- Карточка **«Как это увидит игрок»** рисуется в стиле настоящего игрового модала события (`EventUI`), а не сырым многострочным `Label`: заголовок события, баннер-картинка из `EventPictures` / `SpriteCatalog`, литературный текст (`Loc.Get`), кнопки ответов с **точными тултипами/подстроками последствий** и пометкой цепочки (`→ «Ответ Берлина», через 3 дн.`) — переведённые на язык интерфейса через `Loc.Get`.

---

## 3. Матрица перевода на 12 языков прямо в `ModContentStudioUI`

### 3.1. Сопряжение с фундаментом языков Claude (`T3` `work/lang-0100` и `T4`)

В `0.10.0.5` игра расширяется с 2 языков (`english`, `russian`) до **12 официальных языков**:
`english`, `russian`, `french`, `spanish`, `german`, `italian`, `portuguese`, `turkish`, `hindi`, `chinese_simplified`, `chinese_traditional`, `cantonese` (плюс любые языки, добавленные модами через `localization/<id>/_language.json` в ветке `work/lang-0100`).

Сейчас:
- `ModStudioDocument.RenderLocalizationStubs` генерирует только `enJson` и `ruJson` (`localization/english/99_studio_<id>.json` и `localization/russian/99_studio_<id>.json`);
- `ModContentStudioUI` на вкладке `LiveLocPreview` (`_studioLocPreview`) показывает read-only текст `// EN ... // RU ...`;
- `ModValidator.ValidateLocalizationParity` проверяет только пару `english` ↔ `russian`.

### 3.2. Архитектура «Таблицы перевода по ключам» (Key-Grid View)

В `ModContentStudioUI.cs` добавляется полноценная **вкладка / режим «Матрица переводов (12 языков)»** (новый компонент `ModStudioTranslationMatrix`), использующий `Loc.Languages` (а после слияния ветки `T3` `work/lang-0100` — также `Loc.Describe(lang)` и `LanguageDescriptor`):

1. **Модель данных (`ModLocalizationMatrixDocument` в `Scripts/Simulation/`):**
   - Сканирует все ключи мода в `AuthorRoot/localization/english/*.json` (плюс ключи, сгенерированные `ModStudioDocument.RenderLocalizationStubs`, `CountryEditorDocument`, `EventFileDocument`, `ScenarioMapDraft`).
   - Английская строка (или строковый ID-ключ вроде `studio.ev.<id>.title`) считается **неизменяемым эталоном ключа** (`StringComparer.Ordinal` — **строго регистрозависимо**, как в `Tools/audit-localization.ps1`, потому что `"Market"` и `"MARKET"` в игре — разные ключи!).
   - Для каждого языка из списка 12 языков (плюс языки активных модов) читает файлы `AuthorRoot/localization/<lang>/*.json` с сохранением имени файла (`99_studio_<id>.json`, `00_<mod>.json`, `90_editor_<tag>.json`), чтобы правки записывались обратно в свой файл через `ContentWorkbench.WriteBatch`, не смешивая всё в одну кучу.
2. **UI-сетка (`Key-Grid`) и эргономика:**
   - **На ПК:** таблица с замороженной левой колонкой `Ключ / Английский эталон` (с указанием файла и индекса `{0}` слотов) и прокручиваемыми колонками языков. В шапке каждой колонки: флаг из `LanguageDescriptor.Flag` (`FlagBadge`), нативное название (`Français`, `Español`, `Deutsch`, `繁體中文`, `粵語`…), индикатор прогресса `42/48 (87%)` и счётчик ошибок.
   - **На телефоне / узком экране:** вместо широкой таблицы 12 колонок — **режим «Ключ за ключом / Карточка языка»**: сверху выбор целевого языка (или фильтра «Только непереведённые в выбранном языке»), под ним карточка ключа с эталоном EN + референсом RU + полем ввода высотой ≥ 48 dp и кнопкой «Следующий пустой ключ».
   - **Фильтры таблицы:** `Все ключи`, `Пустые / отсутствующие`, `Ошибки {0}`, `Конфликты дубликатов`, `Слишком длинные (> 140% от EN)` (критично для кнопок интерфейса!).
   - **Опциональный черновой авто-перенос / глоссарий:** быстрая копия значения из EN/RU для имён собственных (например, названий стран или тегов) одной кнопкой, но **никогда** авто-подстановка без явного действия автора (чтобы не маскировать непереведённые строки как переведённые).
   - **Отрисовка всех 12 письменностей в одной таблице:** по устройству `PresentationFonts.LanguageChain` (в ветке `T3` `work/lang-0100`) интерфейс держит в памяти fallback-шрифты только *текущего* активного языка (`Loc.FontsOf(Loc.Language)`), чтобы не тратить ~20 МБ на каждый CJK-шрифт во время игры. В самой матрице 12 языков на ПК это означает, что соседние колонки (Devanagari/Hindi с надстрочными матрами, турецкое `İ`, CJK/Cantonese) должны использовать динамический TTF/OTF + HarfBuzz (без MSDF для UI-ячеек!) и локально подключать цепочку шрифтов целевого языка из `LanguageDescriptor.Fonts` только на время открытой вкладки матрицы, выравнивая `baseline_offset` / высоту строки, чтобы верхние диакритики хинди и турецкие точки не обрезались.

### 3.3. Защита плейсхолдеров `{0}` и паритет с `Tools/audit-localization.ps1`

Все 3 проверки из `Tools/audit-localization.ps1` переносятся в чистый C# (`LocalizationAudit` в `Scripts/Simulation/`, используемый и в `ModValidator`, и в живой матрице `ModContentStudioUI`):

1. **Проверка 1 — Дубликат ключа с разным переводом в одном языке (`ERR_LOC_CONFLICT` / предупреждение):**
   - По правилам `audit-localization.ps1`: если один и тот же точный (case-sensitive `Ordinal`) ключ встречается в двух файлах одного языка (например, `00_mod.json` и `99_studio_x.json`) с разными строками, загрузчик `Loc.LoadLanguageLocked` молча перезапишет первый вторым в порядке имён файлов.
   - Матрица подсвечивает такие ключи жёлтым бейджем `×2`, показывает оба файла и даёт кнопку «Синхронизировать во всех файлах языка» или «Удалить дубликат».
2. **Проверка 2 — Точное совпадение плейсхолдеров (`ERR_LOC_PLACEHOLDER_MISMATCH`):**
   - Используется проверка не только простых `\{\d+\}`, но и форматных слотов вроде `{1:N0}`, `{2:0.00}` (`PlaceholderRx` из `ModValidator.cs:69`, `\{(\d+)(?:[^}]*)\}`), плюс проверка BBCode-тегов (`[b]`, `[/b]`, `[color=...]`, `[/color]`) и переносов `\n`.
   - При редактировании ячейки в реальном времени кнопка сохранения файла блокируется (или ячейка подсвечивается `Ui.Colour("state.negative")`), если автор случайно стёр `{0}` или ввёл лишний `{1}`.
3. **Проверка 3 — Пустые значения (`WARN_LOC_EMPTY_VALUE`):**
   - Пустая строка `""` или состоящая только из пробелов считается дефектом: либо ключ удаляется из файла языка (тогда `Loc.Get` чисто упадёт на английский fallback), либо автор должен заполнить его осмысленным текстом. Сохранение пустых строк-заглушек в `localization/<lang>/*.json` запрещено переключателем «Не записывать пустые ключи».
4. **Расширение `ModValidator.ValidateLocalizationParity`:**
   - Уйти от жёсткой пары `english` + `russian` в `ModValidator.cs:790-828`: проверять **все** папки языков внутри `<mod>/localization/*/`, сравнивая каждую с `english` (или с эталоном `Loc.Keys("english")` для ключей, переопределяющих базовую игру), с едиными кодами `ERR_LOC_PLACEHOLDER_MISMATCH`, `WARN_LOC_EMPTY_VALUE`, `WARN_LOC_DUPLICATE_CONFLICT` и `WARN_LOC_MISSING_KEY`.
   - Экспорт готового отчёта по 12 языкам в том же CSV-формате, что и `tmp_logs/localization-audit.csv`.

---

## 4. Импортёр изображений/флагов, цикл «Сыграть отсюда → Вернуться в редактор» и Mobile Touch UX

### 4.1. Импортёр пользовательских изображений и флагов (`Custom Image & Flag Importer`)

Игроки, делающие моды в духе TNO / Red Flood / The Fire Rises, в первую очередь хотят загрузить свои флаги PNG, портреты лидеров и иллюстрации событий — не копаясь вручную в папках и форматах `res://`.

1. **Единое хранилище без нового формата — конвенция `mods/<id>/gfx/`:**
   - В `SpriteCatalog.cs` уже заложен идеальный принцип «имя файла = имя спрайта» (`SpriteCatalog.LoadTreeInto`):
     - Флаг страны/идеологии/режима: `gfx/flags/flag_<tag>[_<qualifier>].png` (читается `FlagCatalog`);
     - Портрет лидера: `gfx/leaders/<portrait_id>.png` (автоматически подхватывается в `CountryEditorUI.PortraitChoice`, строка 136);
     - Иконка идеологии/интерфейса/эмблемы флага: `gfx/interface/icons/icon_<name>.png` (подхватывается `FlagEditorUI`, строка 286, и `FlagEmblemRaster`);
     - Иллюстрация события: `gfx/events/event_<name>.jpg` / `.png` / `.webp`;
     - Карточка сценария: `gfx/interface/scenarios/scenario_<id>.jpg` / `.png` (`ScenarioWorkbenchUI.ScenarioPicture`).
   - **Обязательный багфикс в `EventPictures.cs` и `EventEditorUI.cs`:**
     - Сейчас `EventPictures.Resolve(string picture)` при коротком имени (`"finance"`) жёстко возвращает `"res://game/gfx/events/event_" + picture + ".jpg"`, игнорируя `SpriteCatalog` и модовые картинки в `user://mods/.../gfx/events/`! А `EventEditorUI.EventPictureNames()` сканирует только `DirAccess.GetFilesAt("res://game/gfx/events")`.
     - **Решение:** `EventPictures.Resolve` должен сначала спрашивать `SpriteCatalog.TextureOf("event_" + picture)` и `SpriteCatalog.TextureOf(picture)` (если картинка есть в активном моде или базовом индексе), и лишь затем падать в `res://game/gfx/events/event_<picture>.jpg`. Аналогично `EventPictureNames()` должен дополняться из `SpriteCatalog.Names` с префиксом `event_` и путей `/events/`.
2. **Поток работы импортёра (`ModImageImporter`):**
   - Кнопки «Загрузить картинку…» встраиваются в 4 места: `FlagEditorUI` (импорт готового флага PNG *или* кастомной эмблемы-иконки), `CountryEditorUI` (портрет главы государства/правительства), `EventEditorUI` (картинка события) и `ScenarioMapEditor` (превью-обложка сценария `scenario_<id>`).
   - **Конвейер обработки (`Godot.Image`):**
     1. Чтение байтов с диска или из Android content URI через `OpenAnywhere` (как в `ModManagerRows.cs:283-289`) -> `Image.LoadFromFile` / `LoadPngFromBuffer` / `LoadJpgFromBuffer` / `LoadWebpFromBuffer`.
     2. Проверка размеров (лимит против случайной загрузки 8K-текстуры с телефона: например, макс. 4096×4096 на входе) и **автоматический даунскейл с выбором кадрирования/подгонки**:
        - Флаг: целевая высота `256 px` (`FlagDesignHeight` в `FlagEditorUI.cs:18`), пропорции 3:2 / выбранные, формат RGBA8 PNG -> `gfx/flags/flag_<id>.png`;
        - Эмблема флага: до `256 px` по длинной стороне (`FlagEmblemRaster`), прозрачный фон -> `gfx/interface/icons/icon_<name>.png`;
        - Портрет: соотношение `5:6` (например, `250×300 px`) -> `gfx/leaders/<id>.png`;
        - Иллюстрация события / сценария: до `960×540` (или `640×360` при компактном бюджете) -> `gfx/events/event_<id>.png` или `.jpg`.
     3. Запись через `ContentWorkbench.RejectLinks` в `AuthorRoot/gfx/...`.
     4. Мгновенная регистрация в рантайме без перезапуска игры: `SpriteCatalog.LoadTree(Path.Combine(AuthorRoot, "gfx"), ...)` + очистка `FlagEmblemRasters` и сброс кеша текстур, чтобы новый флаг/портрет/картинка тут же показались в превью и в игре!
   - Важное правило приоритета из `SpriteCatalog.cs:122`: если для тега существует и JSON-описание `FlagDesignCatalog`, и импортированный PNG, диалог импорта предупреждает автора и предлагает отключить/удалить старый `common/flag_designs/flag_<tag>.json` (или наоборот), чтобы не возникло путаницы «почему мой PNG не показался».

### 4.2. Живой цикл «Сыграть отсюда → Вернуться в редактор» (`Play From Here -> Return to Editor`)

Сейчас проверка изменений из `ScenarioMapEditor`, `CountryEditorUI`, `EventEditorUI` или `ModContentStudioUI` требует многошагового выхода, перезапуска или ручного поиска сценария в библиотеке. Для уровня AoH3+ нужен цикл в **одно нажатие**:

1. **Что делает «Сыграть отсюда»:**
   - **Из `ScenarioMapEditor`:**
     - Сохраняет черновик на место (`Draft.Save(ModRoot)`) **или** (для быстрого теста без перезаписи релиза) экспортирует во временную точку запуска в память (`Draft.Export()` + `_manifest`), строит `ScenarioEntry` в памяти / временном слоте мастерской.
     - Перезагружает модовые каталоги через уже существующий `ModStudioDocument.HotReloadCatalogs(AuthorRoot, ScenarioRoots, null, out errors)` (подхватывает свежие события, решения, модификаторы, юниты, технологии и флаги из `AuthorRoot`).
     - Вызывает конвейер, аналогичный `RebuildAuthoredScenarioWithLoading(entry)` (`ScenarioWorkbenchUI.cs:412`), с одной разницей:
       - Сохраняет в поле класса игры дескриптор возврата **`EditorPlaytestSession`**:
         - Какой редактор вызвал тест (`MapEditor`, `EventEditor`, `CountryEditor`, `ModStudio`);
         - Снимок прежней игровой кампании (если тест запущен поверх уже идущей партии — ссылка на `PreviousCampaign` в оперативной памяти или путь временного сейва возврата, либо флаг `FromMainMenu`), плюс индекс выбранного экрана/файла/тега (`_authorScenarioId`, `_eventSelected`, `Draft` или путь к сохранённому черновику);
         - Изоляция автосохранений: в режиме тестового прогона `Campaign` помечается как `IsEditorPlaytest = true` (рантайм-флаг презентации, **не** попадающий в `CampaignFingerprint` и отключающий перезапись `SaveSystem.AutoSlot` / `SuspendSlot`).
     - Передаёт управление игроку: либо на выбор страны (`OpenCountryPicker`), либо сразу на старт кампании за выбранную в редакторе страну (`TargetOwner` / `_pickerNation` -> `ConfigureSinglePlayer`) — два варианта: «Выбрать страну и играть» и «Играть сразу за `<TAG>`».
2. **Что делает «Вернуться в редактор» (`Return to Editor`):**
   - Кнопка появляется в двух местах (и только когда `EditorPlaytestSession` активен!):
     1. В компактной плашке вверху/в меню паузы (`PauseMenu` / правый край HUD), чтобы игрок мог в любой момент остановить время и вернуться;
     2. Рядом с обычными пунктами меню.
   - При нажатии:
     - Останавливает `_simRunner` (в безопасном окне записи/остановки, без зависания потока симуляции);
     - Восстанавливает `PreviousCampaign` (или чистый контекст меню) и откатывает временные каталоги обратно к активным пакетам (`ModStudioDocument.HotReloadCatalogs`) если тестировался не включённый в постоянный профиль мод;
     - Открывает тот же редактор на том же месте (`MountScenarioMapEditor`, `OpenEventEditor`, `OpenCountryEditor`, `OpenModContentStudio`), **сохранив состояние черновика** до запуска теста!
   - **Гарантия целостности:** если игрок во время теста захотел оставить эту партию себе навсегда, в меню паузы рядом есть действие «Сохранить как обычную кампанию» (снимает флаг `IsEditorPlaytest`, если модификации сохранены в `mods/`). Никакие сохранения обычных кампаний не меняют формат.

### 4.3. Мобильный Touch UX (`PlatformProfile` + данные `ANDROID_UI_PASS_2026_12_03_RU.md`)

По замерам на Samsung Galaxy S22 (`2340×1080`, холст `1560×720`, где `1 px холста ≈ 0.5 dp`, и `48 dp` пальца = `96 px` холста!) из `ANDROID_UI_PASS_2026_12_03_RU.md` и проверке `PlatformProfile.cs`:

1. **Честные 48 dp цели касания и единый помощник для всех редакторов:**
   - Сейчас `PlatformProfile.Evaluate` вычисляет `MinimumTouchTargetPx` (`48..96 px` для `AndroidPhone`, `44..84 px` для `AndroidTablet`), но `RecommendedCloseButtonPx` зажимает максимум в `64 px` (`32 dp` на S22), а сами редакторы задают высоты вручную (`32 px` в `CountryEditorUI`, `32–40 px` в `FlagEditorUI`, `32–42 px` в `EventEditorUI`, `40–46 px` в `ModContentStudioUI`).
   - **Стандарт 0.10.0.5 для всех редакторов (`EditorMetrics` поверх `PlatformProfile`):**
     - Использовать `PlatformProfile.ClampTouchTarget(48f)` для всех кнопок действий, вкладок, строк списков и крестиков закрытия (`48 dp` на телефоне, `44 dp` на планшете, `32–36 px` на ПК).
     - Переводить абсолютные координаты с учётом `PlatformProfile.Current.SafeArea` (вырез фронтальной камеры / жестовая полоса в `AuthorWindow`).
     - Убирать ПК-подсказки про клавиши (`Ctrl+Z`, `Ctrl+S`, `Alt+Wheel`, `Middle mouse`) на `IsTouchPrimary == true` через `Loc.TextAdapter` / `MobileTextAdapter` (как уже требуется в задаче № 70 бэклога для дерева технологий).
2. **Адаптивные раскладки вместо фиксированных сплитов 1920×1080:**
   - На `1280×720` / `1560×720` фиксированные ширины `FlagEditorUI` (`520 + 420 = 940 px` без учёта отступов) и 3 колонки `ModContentStudioUI` (`228` + `1.65f` + `0.85f`) либо `EventEditorUI` (`320` + форма) превращают поля ввода в узкие полоски.
   - **Правило раскладки для `IsTouchPrimary` / узкого вьюпорта:**
     - `ModContentStudioUI`: на телефоне заменяет 3 колонки на **верхний компактный селектор категории (кнопка-дровер) + вкладки по центру + сворачиваемую нижнюю/всплывающую плашку валидации и «Сохранить»**.
     - `FlagEditorUI`: на телефоне превью (`160/48/20`) и форма переходят во вкладки `Дизайн | Предпросмотр и JSON`, вместо двух параллельных колонок.
     - `EventEditorUI` / Граф миссий: переключатель верхнего уровня `Граф цепочки | Список | Редактор узла` вместо сжатия `GraphEdit` в окно `300×320` слева.
     - `ScenarioMapEditor`: боковая панель инспектора (`_inspectorScroll`) убирается в **выдвижной левый ящик (drawer)**, оставляя 90%+ экрана под карту `ScenarioMapCanvas`!
3. **Щипок / сдвиг vs Блокировка кисти (`Pinch/Pan vs Brush Lock Toggle`):**
   - В `ScenarioMapCanvas.cs` и `TreeViewport.cs` (которому сейчас вообще не хватает touch pinch/pan — в `TreeViewport.cs` только мышь и колёсико!) вводится единая схема управления одним и двумя пальцами:
     - **Режим «Палец / Навигация» (по умолчанию при открытии редактора на телефоне!):** 1 палец двигает карту/граф (`Pan`), тап выбирает провинцию/узел, 2 пальца масштабируют (`Pinch`). Случайно испортить границы при прокрутке невозможно.
     - **Режим «Кисть / Рисование» + тумблер-замок (`Brush Lock`, аналог `ShellTouchModeBarView`):**
       - Однократный или заблокированный режим кисти (`Кисть` / `Кисть 🔒` + кнопка `Отменить` прямо в плавающем углу карты `48 dp`, чтобы не тянуться в верхнюю панель).
       - Пока `Brush Lock` активен, 1 палец рисует провинции или соединяет узлы графа; **2 пальца всегда сбрасывают незавершённый штрих (`CancelGesture()`) и переходят в щипок/панорамирование**, после отпускания возвращаясь к кисти без переключения режима.
     - **Граф событий/миссий и дерево технологий (`TreeViewport` + `GraphEdit`):** перенести математику `StartPinch`/`Pinch` из `ScenarioMapCanvas` в `TreeViewport` (для экрана технологий/доктрин — п. 70 бэклога — и для графа миссий), добавить плавающие touch-кнопки `+`, `−`, `Вписать`, `К выбранному`, двойной тап для зума.
4. **Выбор файлов ПК vs Android и поток публикации `.dofmod` (`PlatformProfile` + `ModPackageTools`):**
   - **Исправление утечки ПК-кнопок на Android:** во всех пяти файлах редакторов (`CountryEditorUI.cs:293`, `EventEditorUI.cs:223`, `FlagEditorUI.cs:597`, `ModContentStudioUI.cs:393`, `ScenarioWorkbenchUI.cs:635`) заменить прямой вызов `OS.ShellOpen(AuthorRoot)` проверкой `PlatformProfile.Current.IsDesktopFileDialogSupported` (или `GodotPlatformBridge.TryOpenLocalFolderSafely(AuthorRoot)`). На Android вместо «Открыть папку мода» показывать кнопку **«Экспорт .dofmod»** (`ModPackageTools.Export`) и путь `GamePaths.ReachableMods` (`Android/data/<пакет>/files/mods`), доступный по USB.
   - **Единый файловый выбор для картинок и модов (`ModAssetPicker` по образцу `ModManagerRows.PickModFile`):**
     - На ПК и Android с системным диалогом: `DisplayServer.HasFeature(DisplayServer.Feature.NativeDialogFile)` -> `DisplayServer.FileDialogShow` с фильтрами `*.png, *.webp, *.jpg` (для картинок) или `*.dofmod, *.zip` (для модов);
     - Чтение через `ModManagerRows.OpenAnywhere` (через `System.IO.File` для обычных путей и `Godot.FileAccess.Open` для Android SAF `content://` URI);
     - Fallback, если системный пикер недоступен на прошивке Android: встроенный список файлов из `GamePaths.ReachableMods` + подпапки `imports/` (как уже работает `WaitingModFiles()` в `ModManagerRows.cs:251-260`) и встроенный `FileDialog` для песочницы.
   - **`.dofmod` Share Flow на Android:**
     - При экспорте мода прямо из `ModContentStudioUI` или `ModManagerRows` (`ModPackageTools.Export(AuthorRoot, exportDir)`): на ПК открывается папка с архивом через `TryOpenLocalFolderSafely`; на Android файл пишется в публичную доступную директорию (по аналогии с `GamePaths.Films` / `ReachableMods`) и вызывается нативный Android Share Sheet (`ACTION_SEND` / `FileProvider` через платформенный плагин/JNI-мост, как запланировано в п. 68 бэклога), чтобы мод можно было в 1 тап отправить в Telegram/Discord/Диск. Для входящих `.dofmod` — регистрация Intent-фильтра / `OS.GetCmdlineArgs()` на открытие файла с авто-вызовом `ModPackageTools.Import(..., replace: false/confirm)` в `ModManagerRows`.

---

## 5. Приоритизированный план реализации для `0.10.0.5` (согласование с ветками Claude)

Текущие активные ветки Claude по `studio/board.json`:
- **`T1` (`work/unions`)** — мирные союзы и объединения (уже влито в `work/gemini` как база `21709b93`);
- **`T2` (`work/pacts-0100`)** — договоры и ультиматумы по субъектам;
- **`T3` (`work/lang-0100`)** — фундамент 12 языков (`Loc*.cs`, `_language.json`, `SettingsApply.cs`, `PresentationFonts.cs`, `Tools/audit-localization.ps1`);
- **`T4` (Antigravity)** — переводы Wave-1+ на 10 новых языков (сначала staged в `deal-or-force-tools/studio/i18n/`, затем в `game/localization/<lang>/` после освобождения `T3`).

Чтобы не создавать конфликтов с `T2`/`T3` и уложиться в требования к мобильной эргономике (`ANDROID_UI_PASS_2026_12_03_RU.md`) и единому стилю оболочки (`CRITICAL_REVIEW_2026_12_05_RU.md`):

| Волна | Задача | Затрагиваемые файлы (ориентир) | Зависимости и правила координации | Приёмка / тесты |
|---|---|---|---|---|
| **Волна A (Сразу, без конфликтов с T2/T3)** | **A1. Touch-гигиена и фикс `ShellOpen` во всех редакторах + `Brush Lock` на карте.** Привести `CountryEditorUI`, `FlagEditorUI`, `EventEditorUI`, `ModContentStudioUI`, `ScenarioMapEditor` к `PlatformProfile.ClampTouchTarget(48f)`, добавить `Brush Lock` тумблер в `ScenarioMapCanvas`, выдвижной инспектор на телефоне и заменить `OS.ShellOpen` на `TryOpenLocalFolderSafely`. | `Scripts/ui/CountryEditorUI.cs`, `FlagEditorUI.cs`, `EventEditorUI.cs`, `ModContentStudioUI.cs`, `ScenarioMapEditor.cs`, `ScenarioMapCanvas.cs`, `TreeViewport.cs` | Не трогает `Localization.cs` (`T3`) и `Deal*`/`Union*` (`T1`/`T2`). Убрать устаревшие ключи триггеров из `ModContentStudioUI.RefreshStudioScriptedReference`. | `DOF_EMULATE_PHONE=1` на 2340×1080 + `--touch-audit` (`0` кнопок < 44 dp в редакторах) + `ScenarioDraftTests`. |
| **Волна A (Параллельно)** | **A2. Импортёр PNG/WebP/JPEG для флагов, портретов и событий + фикс `EventPictures`.** Добавить `ModImageImporter` и привязать `EventPictures.Resolve` к `SpriteCatalog`. | `Scripts/Simulation/EventPictures.cs`, `Scripts/ui/FlagEditorUI.cs`, `CountryEditorUI.cs`, `EventEditorUI.cs`, новый `ModImageImporter.cs` | Использует `ModManagerRows.OpenAnywhere` (SAFE для Android `content://`) и `ContentWorkbench.RejectLinks`. | Unit-тесты в `Tools/FormableTests`: загрузка PNG мода в `gfx/events/`, `gfx/flags/`, `gfx/leaders/` и резолв без рестарта. |
| **Волна B (Ядро геополитического редактора)** | **B1. Мастер новой страны на карте + Кисть создания/деления регионов + выбор столицы на карте.** Интеграция `NewCountries`, `StatePartition`-подобной пропорциональной резки в `ScenarioMapDraft`, выбор столицы кликом, предсохранительная валидация и проверка `ProvinceCrosswalk` (3 карты). | `Scripts/Simulation/ScenarioMapDraft.cs`, `ScenarioMapConversion.cs`, `CountryEditorDocument.cs`, `Scripts/ui/ScenarioMapEditor.cs`, `CountryEditorUI.cs` | Следит за `CampaignFingerprint` (новая история сценария валидна по `SaveSystem.ImportScenarioJson`), переносит `CapitalProvinceId` и `ProvinceState` через `ProvinceCrosswalk`. | `FormableTests`: `--new-countries-only` + `--scenario-map-conversion-only` + тест создания/деления региона на `world_standard` и переноса на `world_tactical` и `world_compact` с Undo/Redo. |
| **Волна B (Параллельно)** | **B2. Интерактивный граф событий и живой тестер условий.** Слоты на каждый `option[i]` в `GraphEdit`, drag-to-connect (`next`/`next_days`), сохранение координат в `//_graph_layout`, live-инспектор триггеров через `ScriptedValues.TryRead` и `ScriptedTrigger.Shortfall`. | `Scripts/Simulation/EventFileDocument.cs`, `Scripts/ui/EventEditorUI.cs`, `ScriptBlockEditor.cs` | Опирается строго на `ScriptVocabulary` (**69** эффектов / **97** условий) и `EventChains`. | `FormableTests --event-editor-only` + live-проверка соединения узлов и тестера условий на запущенной кампании. |
| **Волна C (После слияния `T3` `work/lang-0100`)** | **C1. Матрица перевода на 12 языков в `ModContentStudioUI` + аудит `{0}` в `ModValidator`.** Табличный редактор по `Loc.Languages` / `Loc.Describe`, защита `{0}`/`[b]`/пустот/дубликатов (полный паритет с `Tools/audit-localization.ps1`). | `Scripts/Simulation/ModStudioDocument.cs`, `Scripts/Simulation/Modding/ModValidator.cs`, `Scripts/ui/ModContentStudioUI.cs` | **Ждёт завершения `T3` (`work/lang-0100`)**, чтобы опираться на `LanguageDescriptor` (`_language.json`) и не конфликтовать в `Localization.cs` и `audit-localization.ps1`. | `Tools/audit-localization.ps1 -Fail` по всем 12 языкам + `ModStudioTests` с проверкой 12-язычной матрицы и отлова `{0}`-ошибок. |
| **Волна D (Интеграция и полировка)** | **D1. Цикл «Сыграть отсюда → Вернуться в редактор» + `.dofmod` Android Share Flow.** Изолированная тестовая сессия с возвратом к несохранённому черновику и нативный Share лист на Android. | `Scripts/ui/ScenarioWorkbenchUI.cs`, `ScenarioMapLauncher.cs`, `ModManagerRows.cs`, `PauseMenu`/HUD, `Scripts/Platform/` | Проверять `IsEditorPlaytest` строго вне `CampaignFingerprint` и `AutoSlot`. После `D1` — проектирование схемы `common/missions` (дерево фокусов/миссий с `prerequisites` поверх `DecisionCatalog` / `GoalCatalog` / `ScriptVocabulary`). | Ручной прогон на ПК и Galaxy S22 (`tools/dev.ps1 -All`, `DOF_TOUR_SCREENS=1`, экспорт/импорт `.dofmod` между ПК и телефоном). |
