# Файлы истории сценария · Scenario history files

[English instructions](#english) · [Пример файлов / Example files](#files)

## Русский

### Как изменить начало кампании

1. Откройте **Сценарии и мастерская**, выберите мод назначения и сценарий 1619, 1854, 1986 или 2024 года. Нажмите **Файлы истории**.
2. Дайте копии имя. Выберите **Дипломатия**, **Фракции** или **Конфликты**, затем файл в списке справа. Поиск находит тег страны или текст в текущем файле. Переключение между файлами сохраняет правки в черновике.
3. Для примера откройте в 2024 году **Конфликты → 05_opening_wars.json**. Внутри `opening_wars` измените `name` у первой войны. Нажмите **Проверить файл**, затем **Сохранить копию**.
4. Вернитесь **К сценариям**. Игра выделит копию. Выберите страну и откройте список войн в новой кампании. При повторном сохранении той же копии в том же моде игра сохранит её ID.

**Хотите начать без союзов, пактов и войн?** Включите одноимённый переключатель перед сохранением. Страны сохранят контроль над своими землями. Файлы истории останутся на месте. Чтобы снова применять записанные в них договоры и войны, выключите переключатель и начните новую кампанию. У готового варианта **2024 · Нейтральный старт** он уже включён.

### Что можно править

| Раздел | Данные |
| --- | --- |
| `diplomacy` | В `pacts` каждая пара содержит два разных тега стран. В `alliances` список участников называется `members`. Другие файлы содержат гарантии, зависимые государства, организации и соглашения. |
| `factions` | Поля `tag` и `parent` задают фракцию и родительскую страну. `relation` принимает `war`, `truce` или `peace`. Проверьте также территории и долю армии. |
| `conflicts` | Игра открывает войны из `opening_wars`. Укажите `attacker` и `defender`. Отдельный список `wars` в исторических сценариях служит справочником. При изменении сторон проверьте ещё `tensions` и `sponsorships`. |

Проверка распознаёт ошибки синтаксиса и структуры, а при сохранении ищет повторяющиеся пары в пактах и стартовых войнах всех файлов. Реальные страны и границы зависят от эпохи и активных модов. Проверьте результат в новой кампании.

### Как устроена копия

Игра берёт список стран, границы и данные эпохи из установленного исходного сценария. Три раздела истории читает из папок копии. Туда можно добавить свои файлы JSON, YAML или YML непосредственно в папку с ID. Откройте сценарий заново после ручных правок. Файл описания — `scenarios/<id>/scenario.json`. Поле `workshop_history.files` перечисляет обязательные файлы. Если хотите убрать все войны, оставьте нужный файл и укажите `"opening_wars": []`. Не добавляйте к этому формату снимок `world.json` или дублирующие списки `starting_*`.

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
```

`scenarios/harbour/scenario.json` (2024)

```json
{
  "id": "harbour",
  "name": "Harbour",
  "player_country": "SRB",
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
      "conflicts/05_opening_wars.json"
    ]
  }
}
```

## English

### Edit a campaign opening

1. Open **Scenarios & workshop**, select the destination mod and choose 1619, 1854, 1986 or 2024. Select **History files**.
2. Name your copy. Pick **Diplomacy**, **Factions** or **Conflicts**, then use the file menu on the right. Search for a country tag or text in the current document. You can switch documents while keeping edits in the draft.
3. For a first change, open **Conflicts → 05_opening_wars.json** in 2024. Change the first war’s `name` under `opening_wars`. Select **Check file**, then **Save a copy**.
4. Select **Back to scenarios**. The browser selects your copy. Choose a country and check the war list in a new campaign. Saving this copy again in the same mod keeps its ID.

**Want a peaceful opening?** Turn on **No alliances, pacts or wars** before saving. Each country keeps control of its own land. The files retain the authored treaties and wars. Turn the switch off and start a new campaign to use them again. The **2024 · Neutral start** preset already has this switch enabled.

### What the files control

| Folder | Data |
| --- | --- |
| `diplomacy` | Each pair in `pacts` needs two distinct country tags. Entries in `alliances` use `members`. Other files cover guarantees, subjects, organizations and agreements. |
| `factions` | Use `tag` for the faction and `parent` for its parent country. Set `relation` to `war`, `truce` or `peace`. Review the territories and army share too. |
| `conflicts` | The campaign starts wars listed in `opening_wars`. Set `attacker` and `defender`. The separate `wars` lists in historical scenarios are reference material. Review `tensions` and `sponsorships` if you change the participants. |

Validation checks syntax and row structure. Saving checks all files for repeated pact pairs and opening wars. The actual countries and borders depend on the era and enabled mods. Test your changes in a new campaign.

### What you need to keep

The installed source scenario supplies the roster, borders and era content. The copy supplies the three opening folders. Add JSON, YAML or YML files directly under the respective scenario ID folders and reopen after manual edits. The scenario description lives in `scenarios/<id>/scenario.json`. The `workshop_history.files` list names required files. To remove the initial wars, keep the required file and use `"opening_wars": []`. Keep this format separate from a `world.json` snapshot and inline `starting_*` lists.

For a world that already has deployed armies, use **Edit map**. That editor saves snapshots and supports the earlier starting relations. A standalone generated mod can edit an existing history folder in place when the folder matches the scenario ID and the author has selected that mod.

Saving checks the entire set. If another editor changed, added or removed a file, copy your outstanding edits before reopening the scenario. Replaced files retain their previous version in a neighbouring `.bak` file. To continue a campaign later, keep its scenario ID, enable the mod and retain a compatible installed source scenario.
