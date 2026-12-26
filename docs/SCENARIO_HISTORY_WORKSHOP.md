# Файлы истории сценария · Scenario history files

[English instructions](#english) · [Пример файлов / Example files](#files)

## Русский

### Как изменить начало кампании

1. Откройте **Сценарии и мастерская**, выберите мод назначения и сценарий 1619, 1854, 1986 или 2024 года. Нажмите **Страна и история**.
2. Для примера выберите 2024 год. Введите слева `KOR`, укажите казну `145,75`, налог `41` и численность армии `76543`. Нажмите **Начать за эту страну**. В файл попадёт ставка `0.41`. Пустые поля с подсказкой «По правилам игры» оставляют расчёт игре.
3. Справа найдите `JPN`, выберите **Пакт о ненападении** и нажмите **Добавить**. Кнопка **К файлу** покажет запись. В списке также есть союз и война. Для войны нападающей будет страна слева. Многосторонний союз правится в файле, чтобы случайно не убрать всех его участников.
4. Дайте копии имя. При желании откройте **EN / RU** и заполните названия на двух языках. Чтобы оставить исходное описание, не меняйте оба поля описания. Если добавляете своё, заполните оба.
5. Нажмите **Сохранить копию** и вернитесь **К сценариям**. Игра выделит копию. При повторном сохранении в том же моде её ID сохранится. Для запуска на другом устройстве перенесите весь мод и включите его на экране модов.

**Хотите начать без союзов, пактов и войн?** Включите одноимённый переключатель перед сохранением. Страны сохранят контроль над своими землями. Файлы истории останутся на месте. Чтобы снова применять записанные в них договоры и войны, выключите переключатель и начните новую кампанию. У готового варианта **2024 · Нейтральный старт** он уже включён.

### Как изменить область или столицу

В обычном или нейтральном 2024 году выберите `KOR` на вкладке **Страна**, затем **Области и столица**. Найдите Канвондо (`kr_42`). Попробуйте указать население `3187100`, грамотность `96`, инфраструктуру `4` и гражданскую промышленность `2`. Справа можно переименовать столицу и указать широту и долготу в градусах. Столица относится ко всей стране. Границы и владелец области сохранятся.

Сверьте старые и новые значения и нажмите **Применить**. Кнопки **Отменить** и **Повторить** помнят до 32 таких правок, пока вы не сохраните сценарий или не измените файл областей или столиц вручную. **Файл области** и **Файл столиц** покажут соответствующие записи.

Координаты помогают игре выбрать город на своей территории. На карте положение столицы уточняется по городу и провинции, а заданное название сохраняется. Правки в файлах столиц сценария имеют приоритет над исходным городом из `common/countries`. Остальные страны сохраняют свои города, даже если вы скопировали общую таблицу целиком. В прежних эпохах откройте данные через **Другие файлы**. В них игра может распределять население по весам и брать столицу из списка стран.

### Как передать одну провинцию

1. В обычном или нейтральном 2024 году выберите **Страна → ISL**, затем **Границы**. Выберите стандартную карту. Коснитесь суши в Исландии или введите `6857` и нажмите **Найти**. Это номер в штатной стандартной карте.
2. Укажите владельца `DNK`. Чтобы датские власти сами контролировали провинцию, оставьте **У владельца**. Для примера отдельного контроля укажите `NOR`. Переключатель над картой раскрашивает её по владельцу или по контролёру. Проверьте обе строки сравнения и нажмите **Применить**.
3. Кнопки **Отменить** и **Повторить** действуют до сохранения или ручной правки CSV. Нажмите **К файлу CSV**, чтобы посмотреть запись. При нейтральном начале владелец получит контроль даже при указанном `NOR`. Сама запись останется для запуска с конфликтами.
4. Для переноса правок этой карты выберите другой формат справа и нажмите **Показать перенос**. Сверьте номера провинций и обе пары стран. Пометка «наибольшее перекрытие» означает, что исходная провинция нигде не заняла большую часть целевой. При несовместимых назначениях или конфликте с местной записью перенос остановится. После **Перенести** весь набор можно отменить одним действием.
5. Сохраните сценарий. Изменения попадают в `history/provinces/<id>/<карта>/zz_workshop.csv`. Можно проверить их в разделе **Другие файлы → Границы CSV**. Обычный запуск на другом формате использует его собственные записи.

Карта показывает политические таблицы до применения правил контроля, особых соглашений и размещения новых стран. Игра сама определит состав областей по новой границе. Чтобы указать конкретную область, изменить развёрнутую армию или сохранить уже собранный мир, используйте **Править карту**.

### Что можно править

Вкладки **Дипломатия**, **Фракции** и **Конфликты** открывают файлы начала кампании. Например, чтобы переименовать войну, откройте **Конфликты → 05_opening_wars.json**, найдите её в `opening_wars`, измените `name` и нажмите **Проверить файл**. Для остальных разделов используйте **Другие файлы**. Поиск находит текст в текущем документе. При переходе между вкладками правки остаются в черновике.

| Раздел | Данные |
| --- | --- |
| `diplomacy` | В `pacts` каждая пара содержит два разных тега стран. В `alliances` список участников называется `members`. Другие файлы содержат гарантии, зависимые государства, организации и соглашения. |
| `factions` | Поля `tag` и `parent` задают фракцию и родительскую страну. `relation` принимает `war`, `truce` или `peace`. Проверьте также территории и долю армии. |
| `conflicts` | Игра открывает войны из `opening_wars`. Укажите `attacker` и `defender`. Отдельный список `wars` в исторических сценариях служит справочником. При изменении сторон проверьте ещё `tensions` и `sponsorships`. |
| `countries`, `units` | Показатели, правители, политика, законы, армия и флот. Вкладка страны записывает только изменённые числа в `zz_workshop.json` соответствующего раздела. |
| `states`, `capitals` | Области и столицы. Для примера откройте `states/SRB.json` и найдите `rs_00`. Для назначения владельца провинции служит таблица `ownership.csv`, поле `owner` региона допускает только `none`. |
| `deterrence`, `deposits`, `dynasties` | Сдерживание, ресурсы и династии. Видны доступные для этой эпохи разделы. |

Проверка распознаёт ошибки синтаксиса и структуры, а при сохранении ищет повторяющиеся пары в пактах и стартовых войнах всех файлов. Реальные страны и границы зависят от эпохи и активных модов. Проверьте результат в новой кампании.

### Как устроена копия

Игра берёт список стран, границы и данные эпохи из установленного исходного сценария. Дипломатия, фракции и конфликты читаются из папок копии. В остальных разделах открытие файла ничего не копирует. При первой правке файл получает собственную версию в моде. Одноимённый документ занимает место исходного в порядке чтения. Файл с новым именем добавляется после исходных документов. При изменении области, унаследованной из 2024 года, сохраняется способ распределения населения выбранной эпохи.

Файл описания — `scenarios/<id>/scenario.json`. Поле `workshop_history.files` перечисляет обязательные файлы. Свои JSON, YAML и YML добавляйте прямо в `history/<раздел>/<id>/`. После ручных правок откройте сценарий заново. Для удаления всех войн оставьте обязательный файл и укажите `"opening_wars": []`. В этом формате не нужны ни снимок `world.json`, ни дублирующие списки `starting_*`.

Для уже собранного мира используйте **Править карту**. Этот редактор сохраняет снимок с размещёнными армиями и поддерживает прежние стартовые отношения. Самостоятельный мод с собственным генератором можно править на месте в выбранном моде, если его папка истории совпадает с ID сценария и в ней уже есть файлы.

Сохранение проверяет весь набор. Внешнее изменение, добавление или удаление файла останавливает запись. Скопируйте нужные правки из открытого черновика и откройте сценарий заново. Предыдущая версия каждого изменённого файла остаётся рядом с расширением `.bak`. Для продолжения кампании сохраните ID, включите мод и оставьте доступным совместимый исходный сценарий.

## Files

Example for a copy named `harbour` / Пример для копии с ID `harbour`.

```text
manifest.json
scenarios/harbour/scenario.json
history/diplomacy/harbour/00_pacts.json
history/diplomacy/harbour/10_relations.json
history/diplomacy/harbour/20_subjects.json
history/diplomacy/harbour/30_organizations.json
history/diplomacy/harbour/40_arrangements.json
history/factions/harbour/00_factions.json
history/conflicts/harbour/00_tensions_and_backers.json
history/conflicts/harbour/05_opening_wars.json
history/countries/harbour/zz_workshop.json
history/units/harbour/zz_workshop.json
history/states/harbour/zz_workshop.json
history/capitals/harbour/zz_workshop.json
localization/english/scenario_harbour.json
localization/russian/scenario_harbour.json
```

`scenarios/harbour/scenario.json` (2024)

```json
{
  "id": "harbour",
  "name": "scenario.workshop.harbour.name",
  "description": "scenario.workshop.harbour.brief",
  "player_country": "KOR",
  "generated_world": true,
  "history": "2024",
  "neutral_start": false,
  "defines": { "ServicePoolEnabled": true },
  "workshop_history": {
    "stock": "2024",
    "files": [
      "diplomacy/00_pacts.json",
      "diplomacy/10_relations.json",
      "diplomacy/20_subjects.json",
      "diplomacy/30_organizations.json",
      "diplomacy/40_arrangements.json",
      "factions/00_factions.json",
      "conflicts/00_tensions_and_backers.json",
      "conflicts/05_opening_wars.json",
      "countries/zz_workshop.json",
      "units/zz_workshop.json",
      "states/zz_workshop.json",
      "capitals/zz_workshop.json"
    ]
  }
}
```

`history/countries/harbour/zz_workshop.json`

```json
{ "KOR": { "treasury": 145.75, "tax_rate": 0.41 } }
```

`history/units/harbour/zz_workshop.json`

```json
{ "KOR": 76543 }
```

`history/states/harbour/zz_workshop.json`

```json
{
  "kr_42": {
    "population": 3187100,
    "literacy": 0.96,
    "buildings": { "Infrastructure": 4, "CivilianIndustry": 2 }
  }
}
```

`history/capitals/harbour/zz_workshop.json`

```json
{ "KOR": { "name": "Northern port", "latitude": 37.5, "longitude": 127.25 } }
```

Optional border file / Необязательная таблица границ

`history/provinces/harbour/world_standard/zz_workshop.csv`

```csv
province;owner;controller
6857;DNK;NOR
```

For the example above, a saved workshop change adds `provinces/world_standard/zz_workshop.csv` to `workshop_history.files`. A file at `history/provinces/harbour/ownership.csv` uses standard IDs and the game's normal map conversion. Files under `world_standard/`, `world_compact/` or `world_tactical/` apply only to that format, after the common table.

Для этого примера редактор добавит `provinces/world_standard/zz_workshop.csv` в список `workshop_history.files`. Таблица `history/provinces/harbour/ownership.csv` использует стандартные номера и обычный пересчёт между картами. Файлы в папках `world_standard/`, `world_compact/` и `world_tactical/` читаются только на своей карте, после общей таблицы.

`localization/english/scenario_harbour.json`

```json
{ "scenario.workshop.harbour.name": "Harbour council", "scenario.workshop.harbour.brief": "Choose your first partner." }
```

`localization/russian/scenario_harbour.json`

```json
{ "scenario.workshop.harbour.name": "Совет гавани", "scenario.workshop.harbour.brief": "Выберите первого партнёра." }
```

## English

### Edit a campaign opening

1. Open **Scenarios & workshop**, select the destination mod and choose 1619, 1854, 1986 or 2024. Select **Country & history**.
2. Try 2024. Enter `KOR` on the left. Set the treasury to `145.75`, the tax rate to `41` and active personnel to `76543`. Pick **Start as this country**. The editor writes `0.41` to the file. Fields showing **Game default** let the game calculate their values.
3. Find `JPN` on the right, select **Non-aggression pact** and choose **Add**. Use **Open file** to inspect the entry. You can also add an alliance or a war. The country on the left attacks the one on the right. Review group alliances in the source file to avoid removing all members by accident.
4. Name your copy. To include translations, open **EN / RU** and fill in both titles. Leave both descriptions empty to use the original brief, or enter your own in each language.
5. Choose **Save a copy**, then **Back to scenarios**. The browser selects your copy. Saving it again in the same mod keeps its ID. To play on another device, transfer the whole mod and enable it there.

**Want a peaceful opening?** Turn on **No alliances, pacts or wars** before saving. Each country keeps control of its own land. The files retain the authored treaties and wars. Turn the switch off and start a new campaign to use them again. The **2024 · Neutral start** preset already has this switch enabled.

### Edit a region or capital

In the standard or neutral 2024 bookmark, choose `KOR` under **Country**, then select **Regions & capital**. Pick Gangwon (`kr_42`). Try a population of `3187100`, literacy of `96`, infrastructure of `4` and civilian industry of `2`. On the right you can rename the national capital and enter its latitude and longitude in degrees. The region keeps its borders and owner.

Compare the old and new values and choose **Apply figures**. **Undo** and **Redo** remember up to 32 such changes until you save the scenario or manually edit a region or capital file. Use **Region file** and **Capital file** to inspect the entries.

Coordinates guide the choice of a city on the country's own land. The map places the capital at the selected city and province and keeps your name. Changes in the scenario's capital files take precedence over the original city from `common/countries`. Other countries keep their cities even when you copy the entire table. For earlier eras, use **More files** to inspect the source data. The game may distribute populations by weight and take the capital from the country roster.

### Transfer one province

1. In a regular or neutral 2024 opening, choose **Country → ISL**, then **Borders**. Select the standard map. Tap land in Iceland, or enter `6857` and choose **Find**. That is the province number on the stock standard map.
2. Set the owner to `DNK`. Keep **Same as owner** for Danish control or choose `NOR` to give control to another country. Use the selector above the map to colour it by owner or controller. Check both comparisons and select **Apply border**.
3. Use **Undo** and **Redo** until you save or edit a CSV manually. **Open CSV** shows the entry. A neutral opening gives the owner control even with `NOR` in the file. The file retains your choice for a game with conflicts.
4. To carry the edits in this map’s workshop table to another format, select a destination on the right and choose **Preview transfer**. Compare province numbers and both pairs of countries. A “best overlap” mark means the source province was never the largest contributor to a destination province. Incompatible assignments and conflicting local rows stop the transfer. Choose **Accept transfer** to stage the batch. One undo reverses it.
5. Save the scenario. The editor writes `history/provinces/<id>/<map>/zz_workshop.csv`. Inspect the result under **More files → Province tables**. Starting on another map uses that format’s own rows.

This map shows the opening political tables before control rules, special agreements and the placement of new countries. The game reconciles regional boundaries with the new owners. For exact region assignments, deployed armies or a world already in play, use **Edit map**.

### What the files control

Open **Diplomacy**, **Factions** or **Conflicts** for the opening documents. For example, in **Conflicts → 05_opening_wars.json**, find the first war’s `name` under `opening_wars`. Edit the name and select **Check file**. Use **More files** to browse the other categories. Search looks inside the current document. You can switch tabs without losing draft changes.

| Folder | Data |
| --- | --- |
| `diplomacy` | Each pair in `pacts` needs two distinct country tags. Entries in `alliances` use `members`. Other files cover guarantees, subjects, organizations and agreements. |
| `factions` | Use `tag` for the faction and `parent` for its parent country. Set `relation` to `war`, `truce` or `peace`. Review the territories and army share too. |
| `conflicts` | The campaign starts wars listed in `opening_wars`. Set `attacker` and `defender`. The separate `wars` lists in historical scenarios are reference material. Review `tensions` and `sponsorships` if you change the participants. |
| `countries`, `units` | Figures, rulers, politics, laws, armies and fleets. The country sheet saves the changed numbers in each category's `zz_workshop.json`. |
| `states`, `capitals` | Regions and capitals. Try `states/SRB.json` and find `rs_00`. The province ownership table is `ownership.csv`. The only valid value of a region’s `owner` field is `none`. |
| `deterrence`, `deposits`, `dynasties` | Deterrence, resources and dynasties. Available categories depend on the bookmark. |

Validation checks syntax and row structure. Saving checks all files for repeated pact pairs and opening wars. The actual countries and borders depend on the era and enabled mods. Test your changes in a new campaign.

### What you need to keep

The installed source scenario supplies the roster, borders and era content. The copy supplies diplomacy, factions and conflicts. The editor copies files in other categories only when you change them. A matching filename replaces its original in the same position in the load order. Files with new names follow the original documents. A region inherited from 2024 keeps the selected era’s population weighting.

Add JSON, YAML or YML files directly under `history/<category>/<id>/` and reopen after manual edits. The scenario description lives in `scenarios/<id>/scenario.json`. The `workshop_history.files` list names required files. To remove the initial wars, keep the required file and use `"opening_wars": []`. This format needs neither a `world.json` snapshot nor inline `starting_*` lists.

For a world that already has deployed armies, use **Edit map**. That editor saves snapshots and supports the earlier starting relations. A standalone generated mod can edit an existing history folder in place when the folder matches the scenario ID and the author has selected that mod.

Saving checks the entire set. If another editor changed, added or removed a file, copy your outstanding edits before reopening the scenario. Replaced files retain their previous version in a neighbouring `.bak` file. To continue a campaign later, keep its scenario ID, enable the mod and retain a compatible installed source scenario.
