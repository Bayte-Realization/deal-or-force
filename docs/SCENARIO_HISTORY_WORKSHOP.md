# Файлы истории сценария · Scenario history files

[English instructions](#english) · [Пример файлов / Example files](#files)

## Русский

### Как изменить начало кампании

1. Откройте **Сценарии и мастерская**, выберите мод назначения и сценарий 1619, 1854, 1986 или 2024 года. Нажмите **Страна и история**.
2. Для примера выберите 2024 год. Введите слева `KOR`, укажите казну `145,75`, налог `41` и численность армии `76543`. Нажмите **Начать за эту страну**. В файл попадёт ставка `0.41`. Пустые поля с подсказкой «По правилам игры» оставляют расчёт игре.
3. Справа найдите `JPN`, выберите **Пакт о ненападении** и нажмите **Добавить**. Кнопка **К файлу** выделит запись. В списке **Все связи страны** можно сразу открыть существующий договор, конфликт или отношения. **Изменить** показывает записи выбранной пары.
4. Дайте копии имя. При желании откройте **EN / RU** и заполните названия на двух языках. Чтобы оставить исходное описание, не меняйте оба поля описания. Если добавляете своё, заполните оба.
5. Нажмите **Сохранить копию** и вернитесь **К сценариям**. Игра выделит копию. При повторном сохранении в том же моде её ID сохранится. Для запуска на другом устройстве перенесите весь мод и включите его на экране модов.

**Хотите начать без союзов, пактов и войн?** Включите одноимённый переключатель перед сохранением. Страны сохранят контроль над своими землями. Файлы истории останутся на месте. Чтобы снова применять записанные в них договоры и войны, выключите переключатель и начните новую кампанию. Готовые нейтральные старты есть для 1986 и 2024 годов.

### Как изменить отношения, сохранив остальные договоры

1. Укажите `KOR` и `PRK`, выберите **Напряжённость → Изменить**. В начале 2024 года напряжённость равна 66. Введите 62 и запишите претензии как `8 / 31`. Порядок задаётся подписями стран над полями. Нажмите **Применить и вернуться**.
2. Для гарантии откройте **Все связи страны KOR → Гарантия · USA**. Кнопка **Исключить KOR** убирает только этого получателя. **Удалить всю группу** отменяет строку для всех участников. В обоих случаях редактор просит подтверждение.
3. Выберите **Право прохода** или **Эмбарго**. Стрелка показывает направление. Обратное действие оформляется отдельной записью. Изменить порядок можно до применения.
4. Для договора о торговле укажите срок и снижение пошлин двух сторон, например `0,25 / 0,75`. Пустой список импорта означает все товары. Срок 0 означает бессрочный договор. В стандартных правилах шаг равен 0,25.
5. Если нужно изменить поля, которых нет в форме, откройте **К файлу**. В JSON редактор выделит нужную запись целиком. YAML редактируется в исходном виде. Предыдущая версия изменённого файла сохраняется рядом с расширением `.bak`.

### Перемирие до конкретной даты

В сценарии 1854 года выберите `GBR` и `PRU`, затем **Перемирие → Добавить**. Заполните обе даты, оставив срок по умолчанию. При подписании `1854-01-01` и окончании `1854-01-03` перемирие продлится два дня. В файл попадут `parties`, `start_date` и `end_date`. Для обычного срока в днях оставьте даты пустыми. Тогда используются `between` и `days`.

Дата подписания входит в срок, дата окончания исключается. Если на первый день кампании срок уже истёк или ещё не начался, запись останется только в истории. Автоматического вступления в силу позднее нет. В сценарии 1619 года у `ESP` и `NLD` отдельно записан пакт о ненападении. Чтобы начать войну после истечения перемирия, снимите также этот пакт. Прошлые перемирия можно сохранить.

### Как исправить противоречивые связи

В 1854 году выберите `GBR` и `FRA`. В списке одной пары есть дружба, пакт и союз. При добавлении `RUS` в союз редактор укажет на войну `OTT` и `RUS`. Любого участника старой записи можно исключить, открыв союз от его имени.

Чтобы сменить сюзерена `CAN`, откройте **Зависимость** для `GBR` и `CAN` и удалите прежнюю запись. Затем выберите нового сюзерена слева, а `CAN` справа. Если в моде уже записаны обе зависимости, форма покажет обе пары. Уберите только лишнюю запись. У фракции проверьте также поля **Тег сюзерена** и вида зависимости.

### Как задать отношения с движением или фракцией

В обычном сценарии 2024 года на вкладке **Страна** введите слева `PSE`, справа `GZA`. Нажмите **Изменить** и выберите **Напряжённость**. Игра обновит строку в `history/factions/<id>/00_factions.json`. Для новой связи выберите, например, `HMS` и `QAT` и добавьте пакт. Тег движения можно указывать с любой стороны.

Действующие на старте фракции и движения участвуют в дипломатии. Первоначальную принадлежность провинций по-прежнему задают страны, существующие до их появления. Для зависимости от исходной страны и её войны с фракцией проверьте условия самой фракции. Даты появления и дополнительные территориальные условия могут влиять на состав участников.

Новые записи используют обычные разделы файлов дипломатии и конфликтов. Загрузчик ждёт, пока на карте появятся все участники, затем применяет целую запись один раз. После загрузки сохранения сценарные приказы не повторяются.

### Как изменить положение фракции

1. В редакторе **Страна и история** откройте **Фракции → Изменить фракции**. Нужен сценарий с фракциями, например обычный 2024 год. Нейтральный старт пропускает их создание.
2. Найдите `GZA / ISR`. Выберите **Перемирие**, укажите 135 дней и нажмите **Применить к черновику**. Чтобы проверить новое начало, сохраните копию и запустите её. Для мира без срока выберите **Мир**.
3. Через ту же форму меняются состав покровителей, санкции, зависимость, войска, население и даты. Теги перечисляйте через запятую. Для общей войны сначала установите мир с исходной страной. Если фракция поддерживает её в совместной войне, игра считает их союзниками.

В обычном сценарии 1986 года введите в поиске `CUB` и откройте `UNI / AGO`. Фракцию можно найти по названию войны, тегу союзника или покровителя. В поле **За фракцию в войне** уже указана `ZAF`, а в поле **За исходную страну** — `CUB=35000`. Тег без числа означает участие в войне без отдельного контингента. Чтобы изменить численность кубинских войск, введите `CUB=22000`. Чтобы добавить союзника, допишите его через запятую. При смене стороны уберите тег из одного списка и внесите в другой до применения. Саму фракцию и исходную страну указывать не нужно.

В файле `history/factions/<id>/*.json` этим полям соответствуют `allies` и `parent_allies`. Например, `["ZAF", {"tag":"SWE","fighters":2500}]` в форме выглядит как `ZAF, SWE=2500`. Форма меняет только указанные поля существующей записи. Новую фракцию и контуры владений можно задать в исходном файле. Для YAML используйте текстовый редактор. Повторный запуск копии читает сохранённые правки, текущая партия остаётся прежней.

### Как изменить область или столицу

В обычном или нейтральном 2024 году выберите `KOR` на вкладке **Страна**, затем **Области и столица**. Найдите Канвондо (`kr_42`). Попробуйте указать население `3187100`, грамотность `96`, инфраструктуру `4` и гражданскую промышленность `2`. Справа можно переименовать столицу и указать широту и долготу в градусах. Столица относится ко всей стране. Границы и владелец области сохранятся.

Сверьте старые и новые значения и нажмите **Применить**. Кнопки **Отменить** и **Повторить** помнят до 32 таких правок, пока вы не сохраните сценарий или не измените файл областей или столиц вручную. **Файл области** и **Файл столиц** покажут соответствующие записи.

Координаты помогают игре выбрать город на своей территории. На карте положение столицы уточняется по городу и провинции, а заданное название сохраняется. Правки в файлах столиц сценария имеют приоритет над исходным городом из `common/countries`. Остальные страны сохраняют свои города, даже если вы скопировали общую таблицу целиком. В прежних эпохах откройте данные через **Другие файлы**. В них игра может распределять население по весам и брать столицу из списка стран.

### Как передать одну провинцию

Кнопка **Границы** на странице сценария сразу открывает его таблицы. Для 1619 и 1854 годов, а также для обычного и нейтрального старта 1986 года нужна собственная история мода. Выберите встроенный сценарий и сохраните копию из этой страницы. Старые моды, которые ссылаются на установленную историю через `workshop_history`, сохраняют прежнюю схему.

В 1986 году на стандартной карте найдите `34140`. Изначально Восточный Берлин принадлежит ГДР (`DDR`). В тестовой копии выберите `DEU` и `SOV` как владельца и контролирующую сторону, примените и сохраните изменения. Первая строка остаётся в `ownership.csv`, поправка пишется в `world_standard/zz_workshop.csv`. В нейтральной партии владелец получит контроль, а выбранный контролёр останется в файле. В 1619 и 1854 годах вариант `UNORG` оставляет землю без государства.

1. В обычном или нейтральном 2024 году выберите **Страна → ISL**, затем **Границы**. Выберите стандартную карту. Коснитесь суши в Исландии или введите `6857` и нажмите **Найти**. Это номер в штатной стандартной карте.
2. Укажите владельца `DNK`. Чтобы датские власти сами контролировали провинцию, оставьте **У владельца**. Для примера отдельного контроля укажите `NOR`. Переключатель над картой раскрашивает её по владельцу или по контролёру. Проверьте обе строки сравнения и нажмите **Применить**.
3. Кнопки **Отменить** и **Повторить** действуют до сохранения или ручной правки CSV. Нажмите **К файлу CSV**, чтобы посмотреть запись. При нейтральном начале владелец получит контроль даже при указанном `NOR`. Сама запись останется для запуска с конфликтами.
4. Для переноса правок этой карты выберите другой формат справа и нажмите **Показать перенос**. Сверьте номера провинций и обе пары стран. Пометка «наибольшее перекрытие» означает, что исходная провинция нигде не заняла большую часть целевой. При несовместимых назначениях или конфликте с местной записью перенос остановится. После **Перенести** весь набор можно отменить одним действием.
5. Сохраните сценарий. Изменения попадают в `history/provinces/<id>/<карта>/zz_workshop.csv`. Можно проверить их в разделе **Другие файлы → Границы CSV**. Обычный запуск на другом формате использует его собственные записи.

Карта показывает политические таблицы до применения правил контроля, особых соглашений и размещения новых стран. Игра сама определит состав областей по новой границе. Чтобы указать конкретную область, изменить развёрнутую армию или сохранить уже собранный мир, используйте **Снимок карты**.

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

Новые копии из **Страна и история** используют `scenarios/<id>/scenario.json` и обычные папки `history/<категория>/<id>/`. Первая запись переносит собственные данные выбранного старта, таблицы владельцев и состав стран, когда они заданы, а также слои JSON эпохи. При последующем сохранении редактор перезаписывает только изменённые файлы.

`history_inherits.identities` выбирает исходную эпоху для названий, флагов и движений. Папку данных задаёт `history`. В 1986 году `states` и `capitals` по-прежнему наследуются от 2024 года. Это сохраняет пропорции населения и не подменяет численность 1986 года. Старые копии с `workshop_history` остаются в своём формате и требуют исходного сценария.

Для уже собранного мира используйте **Снимок карты**. Этот редактор сохраняет снимок с размещёнными армиями и поддерживает прежние стартовые отношения. Самостоятельный мод с собственным генератором можно править на месте в выбранном моде, если его папка истории совпадает с ID сценария и в ней уже есть файлы.

**Снимок карты → Записи мира** позволяет найти существующую запись по названию, тегу страны, ID или имени участника. Например, выберите «Войны», найдите RUS / UKR и укажите поддержку войны у обеих сторон. В полях доли задаются в процентах. Во вкладке JSON они записаны от 0 до 1. День 0 — дата начала кампании. Дата доступности переговоров для ИИ сама по себе не заканчивает войну.

В 14 разделах доступны существующие войны, организации, территориальные договоры, военная помощь, дивизии, штабы, дальнобойные войска, флоты, набор, заказы поддержки, стройки, торговые пути, предложения и ультиматумы. Идентификаторы и ссылки на другие записи защищены в обоих режимах. Пустой раздел означает, что в снимке таких записей нет. Торговые пути игра пересчитывает при изменениях рынка.

Нажмите **Применить к черновику** и сохраните сценарий. Одно действие «Отменить» возвращает запись целиком. Просмотр и проверка снимка не меняют культуры в открытой партии.

Перед записью редактор проверяет исходники и останавливается, если другой редактор изменил их на диске. Перед повторным открытием скопируйте несохранённые правки. Для продолжения партии сохраните ID сценария и включите мод.

## Files

Selected files for the `harbour` copy / Часть файлов копии с ID `harbour`.

```text
manifest.json
scenarios/harbour/scenario.json
history/diplomacy/harbour/00_pacts.json
history/diplomacy/harbour/10_relations.json
history/diplomacy/harbour/20_subjects.json
history/diplomacy/harbour/30_organizations.json
history/diplomacy/harbour/40_arrangements.json
history/diplomacy/harbour/zz_workshop.json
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
  "history": "harbour",
  "history_inherits": { "identities": "2024" },
  "neutral_start": false,
  "defines": { "ServicePoolEnabled": true }
}
```

`history/diplomacy/harbour/zz_workshop.json`

```json
{
  "trade_agreements": [
    { "between": ["KOR", "JPN"], "years": 3, "cuts": [0.25, 0.75],
      "goods_first": ["Oil", "Steel"], "goods_second": ["Energy"] }
  ],
  "military_access": [{ "host": "JPN", "guest": "KOR" }],
  "truces": [{ "between": ["ISL", "URY"], "days": 143 }],
  "embargoes": [{ "by": "BHR", "against": "ISL" }]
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

A file at `history/provinces/harbour/ownership.csv` uses standard IDs and the game's normal map conversion. Files under `world_standard/`, `world_compact/` or `world_tactical/` apply only to that format, after the common table.

Таблица `history/provinces/harbour/ownership.csv` использует стандартные номера и обычный пересчёт между картами. Файлы в папках `world_standard/`, `world_compact/` и `world_tactical/` читаются только на своей карте, после общей таблицы.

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
3. Find `JPN` on the right, select **Non-aggression pact** and choose **Add**. Use **Open file** to inspect the entry. **All opening records** lists the selected country’s commitments. **Edit** opens the records for a particular pair.
4. Name your copy. To include translations, open **EN / RU** and fill in both titles. Leave both descriptions empty to use the original brief, or enter your own in each language.
5. Choose **Save a copy**, then **Back to scenarios**. The browser selects your copy. Saving it again in the same mod keeps its ID. To play on another device, transfer the whole mod and enable it there.

**Want a peaceful opening?** Turn on **No alliances, pacts or wars** before saving. Each country keeps control of its own land. The files retain the authored treaties and wars. Turn the switch off and start a new campaign to use them again. Both 1986 and 2024 have neutral presets.

### Change one relationship

1. Pick `KOR` and `PRK`, then **Tensions → Edit**. In the 2024 opening change tension from 66 to 62 and enter `8 / 31` for grievances. The country names above the fields show the order. Choose **Apply and return**.
2. Choose **All opening records for KOR → Guarantee · USA**. **Remove KOR** leaves other beneficiaries covered. **Remove whole group** deletes the entire entry. Both actions require confirmation.
3. For **Military access** and **Embargo**, the arrow identifies who grants access or applies a restriction. Use a second entry for the opposite direction.
4. Enter tariff cuts in country order, for example `0.25 / 0.75`. An empty import basket covers every good. A term of 0 is open-ended. The default tariff step is 0.25.
5. **Open file** selects the relevant JSON row for edits beyond the form. YAML stays editable in the original document. The previous version of each replaced file is retained as a neighbouring `.bak`.

### Set a truce by date

In 1854 select `GBR` and `PRU`, then choose **Truce → Add**. Enter both dates and leave the duration at its default. Signing on `1854-01-01` and ending on `1854-01-03` gives two days. The file uses `parties`, `start_date` and `end_date`. For a duration in days, leave both dates blank. The file then uses `between` and `days`.

The signing date counts and the end date does not. A truce that expired before the campaign or starts after the opening remains a historical record. It will not start automatically later. In 1619, `ESP` and `NLD` also have a separate non-aggression pact. Remove that pact too before starting a war after the truce expires. The expired truce can stay in history.

### Repair inconsistent relations

In 1854 select `GBR` and `FRA`. The pair has a friendship, a pact and an alliance. Adding `RUS` to the alliance flags the war between `OTT` and `RUS`. To remove one member from an existing group, open the alliance from that member’s side.

To change the overlord of `CAN`, open the **Dependency** between `GBR` and `CAN` and remove the old entry. Put the new overlord on the left and `CAN` on the right. If a mod already contains both dependencies, the form identifies both pairs. Remove only the unwanted entry. For a faction, also check its **Overlord tag** and dependency type.

### Set a relationship with a movement or faction

In the regular 2024 scenario, open **Country**, enter `PSE` on the left and `GZA` on the right, then choose **Edit** and select tension. This updates the entry in `history/factions/<id>/00_factions.json`. For a new relationship, try adding a pact between `HMS` and `QAT`. You can choose a movement on either side.

Factions and movements present at the opening can be diplomatic partners. The border painter still lists the countries that exist before they form. For a faction’s war with its parent or its dependency, check the founding conditions below. Start dates and territorial conditions can affect which actors appear.

New records use the ordinary diplomacy and conflict sections. The loader waits for the participants to appear on the map, then applies the entire record once. Loading a save preserves later player changes.

### Change a faction’s opening status

1. In **Country & history**, open **Factions → Edit factions**. Choose a scenario with factions, such as the regular 2024 start. A neutral start skips faction creation.
2. Search for `GZA / ISR`. Choose **Truce**, set 135 days and apply the change to your draft. Save the copy and start a new campaign to check it. For peace without a deadline, choose **Peace**.
3. The form also covers patrons, sanctions, subject status, troops, population and dates. Separate country tags with commas. Set peace with the parent before adding a joint enemy. The game treats the two sides as allies when they fight together.

In the regular 1986 start, search for `CUB` and open `UNI / AGO`. You can find a faction by war name, ally or patron tag. **Faction’s war allies** contains `ZAF` and **Parent’s war allies** contains `CUB=35000`. A tag alone means the ally joins the war without sending a separate contingent. To change the size of the Cuban force, enter `CUB=22000`. Separate additional allies with commas. To switch sides, remove the tag from one list and add it to the other before applying. Leave out the faction and its parent.

The corresponding fields in `history/factions/<id>/*.json` are `allies` and `parent_allies`. For example, `["ZAF", {"tag":"SWE","fighters":2500}]` appears as `ZAF, SWE=2500` in the form. The form updates only the fields you change in an existing entry. Use the source editor for new factions, territorial outlines and YAML. Starting the same copy again picks up the changes. A running campaign keeps its original data.

### Edit a region or capital

In the standard or neutral 2024 bookmark, choose `KOR` under **Country**, then select **Regions & capital**. Pick Gangwon (`kr_42`). Try a population of `3187100`, literacy of `96`, infrastructure of `4` and civilian industry of `2`. On the right you can rename the national capital and enter its latitude and longitude in degrees. The region keeps its borders and owner.

Compare the old and new values and choose **Apply figures**. **Undo** and **Redo** remember up to 32 such changes until you save the scenario or manually edit a region or capital file. Use **Region file** and **Capital file** to inspect the entries.

Coordinates guide the choice of a city on the country's own land. The map places the capital at the selected city and province and keeps your name. Changes in the scenario's capital files take precedence over the original city from `common/countries`. Other countries keep their cities even when you copy the entire table. For earlier eras, use **More files** to inspect the source data. The game may distribute populations by weight and take the capital from the country roster.

### Transfer one province

Use **Borders** on the scenario page to open the tables directly. For 1619, 1854 and both versions of 1986, start from the built-in scenario and save a copy with its own history. Older mods referring to installed files via `workshop_history` keep their original layout.

In 1986, find `34140` on the standard map. East Berlin initially belongs to East Germany (`DDR`). Try choosing `DEU` as owner and `SOV` as controller. Apply and save. The base row stays in `ownership.csv` and your edit goes to `world_standard/zz_workshop.csv`. On a neutral start the owner takes control while your controller remains in the file. In 1619 and 1854, select `UNORG` to leave a province unclaimed.

1. In a regular or neutral 2024 opening, choose **Country → ISL**, then **Borders**. Select the standard map. Tap land in Iceland, or enter `6857` and choose **Find**. That is the province number on the stock standard map.
2. Set the owner to `DNK`. Keep **Same as owner** for Danish control or choose `NOR` to give control to another country. Use the selector above the map to colour it by owner or controller. Check both comparisons and select **Apply border**.
3. Use **Undo** and **Redo** until you save or edit a CSV manually. **Open CSV** shows the entry. A neutral opening gives the owner control even with `NOR` in the file. The file retains your choice for a game with conflicts.
4. To carry the edits in this map’s workshop table to another format, select a destination on the right and choose **Preview transfer**. Compare province numbers and both pairs of countries. A “best overlap” mark means the source province was never the largest contributor to a destination province. Incompatible assignments and conflicting local rows stop the transfer. Choose **Accept transfer** to stage the batch. One undo reverses it.
5. Save the scenario. The editor writes `history/provinces/<id>/<map>/zz_workshop.csv`. Inspect the result under **More files → Province tables**. Starting on another map uses that format’s own rows.

This map shows the opening political tables before control rules, special agreements and the placement of new countries. The game reconciles regional boundaries with the new owners. For exact region assignments, deployed armies or a world already in play, use **Map snapshot**.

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

New **Country & history** copies use `scenarios/<id>/scenario.json` and the standard `history/<category>/<id>/` layout. The first save includes the opening’s own data, roster and ownership tables where used, and the scenario’s JSON content layers. Later saves replace changed documents.

`history_inherits.identities` selects period names, flags and movements independently of the mod folder. In 1986 the inherited 2024 state data supplies population weights. Existing `workshop_history` drafts retain their original format and require the underlying stock bookmark. Reopen after manual edits to local files.

For a world that already has deployed armies, use **Map snapshot**. That editor saves snapshots and supports the earlier starting relations. A standalone generated mod can edit an existing history folder in place when the folder matches the scenario ID and the author has selected that mod.

Use **Map snapshot → World records** to search existing entries by name, country tag or ID. For example, choose **Wars**, search for RUS / UKR and set both sides’ war support. Forms display percentages and JSON stores fractions from 0 to 1. Campaign days count from the start date. Changing the first day for AI talks does not end a war.

The fourteen categories cover wars, organizations, territorial agreements, wartime aid, divisions, headquarters, long-range forces, fleets, recruitment, support orders, construction, trade routes, offers and ultimatums. The same fields can be edited in the form and JSON. Identifiers and references are protected. Empty lists mean no entries of that kind exist in this world. The market can recalculate trade routes during play.

Choose **Apply to draft** and save the scenario. One undo restores the entire entry. Inspecting and validating the snapshot leaves the current campaign’s cultures unchanged.

The editor checks files before writing. Copy any pending edits before reopening after an external change. Keep the scenario ID and enable the mod when resuming a campaign.
