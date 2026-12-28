# Harbour Gazette · Портовая газета

Copy this folder into `mods/` outside `_templates/`, give it a unique `id` in
`manifest.json` and enable the mod. In **Settings → Interface → Dispatch style**,
try **Harbour gazette** on a pending event. You can switch back while reading.

**From the era** uses the event's authored period or the campaign's recorded
era when the dispatch appeared. An unknown era or **Base look always** keeps
the normal panel. The sample wins only for `industrial` because its priority
is 20 and the built-in priority is 10. The highest valid positive priority
wins, with ties going to the first option in the list.

* In `common/settings/`, keep the full `values` and `labels` lists in matching
  order. They replace the previous lists. Translate new labels in `localization/`.
* In `interface/`, use a common prefix such as `dispatch.gazette.` for all
  tokens. Set `paper`, `ink`, `accent` and `rule` as opaque `#RRGGBB` colours.
  Both ink and accent need at least 4.5:1 contrast against paper.
* `heading_face` and `body_face` select an existing typeface from the table
  below. Set `capitals` to 1 for uppercase event titles or 0 for normal case.
  `frame` chooses the border, and `era.<id>` sets the automatic priority.
  Incomplete or low-contrast styles are skipped. The controls, response
  period and campaign remain unchanged.

## Как установить и настроить

Скопируй папку в `mods/` за пределы `_templates/`, укажи уникальный `id`
в `manifest.json` и включи мод. В меню **Настройки → Интерфейс → Оформление
сводок** выбери **Портовая газета**. Оформление можно сменить, пока событие
ждёт ответа.

Режим **По эпохе** берёт эпоху из самого события или из истории кампании
на день появления сводки. Если эпоха неизвестна или выбран облик **Всегда
базовый**, окно сохраняет обычный вид. В примере приоритет 20 задан только
для `industrial`. Он выше штатного приоритета 10. Побеждает наибольший
положительный приоритет среди подходящих вариантов. При равенстве игра
берёт первый по списку.

* В `common/settings/` сохрани полные списки `values` и `labels` в одном
  порядке. Они целиком заменяют предыдущие списки. Переводы добавь в
  `localization/`.
* В `interface/` дай всем ключам общий префикс, например `dispatch.gazette.`.
  Для бумаги `paper`, текста `ink`, акцента `accent` и линий `rule` задай
  непрозрачные цвета в формате `#RRGGBB`. Контраст текста и акцента с бумагой
  должен быть не ниже 4,5:1.
* `heading_face` и `body_face` задают шрифты заголовка и текста по таблице.
  Значение `capitals` 1 переводит заголовок события в верхний регистр,
  0 сохраняет авторский. Рамку задаёт `frame`, приоритет для эпохи —
  `era.<id>`. Игра пропускает неполные и малоконтрастные варианты. Кнопки,
  срок ответа и ход кампании остаются прежними.

| ID | Typeface · Шрифт | Frame · Рамка |
|---|---|---|
| 1 | `shell.serif_bold` | Double rule · Двойная линия |
| 2 | `shell.serif` | Cable strip · Полоса телеграммы |
| 3 | `shell.sans` | Clipped corners · Срезанные углы |
| 4 | `ui.display` | Newspaper rules · Газетные линейки |

For frame 4, translate `dispatch.<id>.masthead` for `era_choice` stories and
`dispatch.<id>.review` for general era features. With no translation or room
beside the drag hint, only the rules appear. Letters and diplomatic offers keep
their own headings.

В рамке 4 название для сюжетов `era_choice` задаёт перевод `dispatch.<id>.masthead`,
а для обычных историй эпохи — `dispatch.<id>.review`. Если перевода или места
рядом с подсказкой перетаскивания нет, останутся только линейки. У писем и
дипломатических предложений сохраняются собственные заголовки.
