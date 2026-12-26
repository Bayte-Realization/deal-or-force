# Одна реформа · One reform

[English](#english) · [Файлы / Files](#files)

## Русский

### От идеи до первой партии

1. Откройте **Сценарии и мастерская → Студия модов → Одна реформа**. Вы создаёте отдельный мод. Выбранная ранее рабочая папка остаётся нетронутой.
2. Оставьте `night_school` или введите свободный ID. По умолчанию событие придёт Сербии (`SRB`). Чтобы сменить страну, введите тег или часть названия и выберите строку.
3. Напишите название события на обоих языках. Выберите бюджет вечерних школ, например 2% годовых доходов. Справа появятся результаты обоих решений. Там же задайте ответ ИИ на случай, если страной управляет компьютер.
4. Нажмите **Проверить**, затем **Создать выключенный мод**. В игре появятся четыре файла. Кнопка **Открыть в студии** возвращает вас к обычным полям события. Там можно исправить описание и ответы, а во вкладке JSON увидеть дату, страну и дополнительные эффекты.
5. Вернитесь в главное меню, откройте **Моды**, включите созданный мод и сохраните выбор. Начните обычный или нейтральный 2024 год за выбранную страну с включёнными событиями. Снимите паузу. В первую игровую неделю откроется выбор. На решение есть 21 день.
6. Сохраните игру перед ответом. Выберите открытие школ по всей стране, затем загрузите это сохранение и попробуйте одно депо. Для следующей кампании без реформы выключите мод в меню и начните новую партию.

При бюджете 2% полная программа заберёт 2% расчётных годовых доходов и 4 очка политической власти. Она добавит 0,2 процентного пункта грамотности в каждой области, один пункт стабильности и 2 престижа. Пробные занятия обойдутся без новых расходов и дадут 0,5 пункта стабильности ценой единицы престижа. Действуют обычные пределы игровых показателей.

### Как найти конфликт

Введите в поле ID `year_of_elections_2024` и нажмите **Проверить**. Студия укажет на `events/60_dated_history.json`. Измените ID. Мастер создания пропускает только свободные имена и сохраняет старые папки и настройки запуска.

Игра читает базовые события, затем события из указанных в `content` папок текущего сценария, затем включённые пакеты в порядке загрузки. Для одного ID побеждает последняя запись. Поле `"remove": true` убирает событие. Префикс `99_` меняет порядок только внутри папки. Номер строки указывается по исходному JSON. Для YAML при проверке совпадений показывается имя файла.

Если вы исправляете созданный JSON вручную, оставьте окно открытым и выберите **Проверить файл события**. Например, при опечатке в `trigger.tags` проверка укажет файл и строку. Она ничего не перезаписывает. Перед дальнейшей правкой в студии откройте файл заново.

## Files

```text
night_school/
  manifest.json
  events/99_studio_night_school.json
  localization/english/99_studio_night_school.json
  localization/russian/99_studio_night_school.json
```

`scenarios/<id>/scenario.json` · extract for a standalone generated scenario / фрагмент для самостоятельного сценария с генератором

```json
{ "content": ["content/"] }
```

`scenarios/<id>/content/events/20_local.json` · example override / пример замены

```json
{
  "year_of_elections_2024": {
    "title": "The year of elections",
    "description": "A shorter campaign season.",
    "date": "2024-01-01",
    "effects": { "political_points": 2 }
  }
}
```

## English

### Build and play a mod

1. Open **Scenarios & workshop → Mod Content Studio → One reform**. This creates a separate mod and leaves the previously selected workspace intact.
2. Keep `night_school` or enter an unused ID. The default country is Serbia (`SRB`). Enter another tag or part of a name to find a different country.
3. Give the event a title in both languages. Choose a grant for evening classes, for example 2% of annual revenue. The right side shows both outcomes. Select the answer to use when the AI governs that country.
4. Choose **Check**, then **Create disabled mod**. This writes the four files above. **Open in Studio** takes you to the normal event editor. Edit the description or answers there. The JSON tab shows the date, country and extra effects.
5. Return to the main menu, open **Mods**, enable the package and save your selection. Start the regular or neutral 2024 bookmark as the chosen country with events enabled. Unpause. The prompt arrives in the first week and allows 21 days for a decision.
6. Save before answering. Fund the full programme, then reload that save and try the pilot. To play without the reform, disable the mod in the menu before starting a new campaign.

At 2% funding the full programme costs 2% of baseline annual revenue and 4 political points. It adds 0.2 percentage points of literacy in each region, one point of stability and 2 prestige. The pilot has no new cost and adds 0.5 points of stability at the price of 1 prestige. Normal limits on these figures still apply.

### Find a conflict

Try `year_of_elections_2024` as the ID and choose **Check**. The report names `events/60_dated_history.json`. Pick another ID. The wizard only creates a new package and keeps existing folders and launch settings intact.

The game reads base events, events in the active scenario's declared `content` folders, then enabled packages in load order. For any one ID the last declaration wins. The field `"remove": true` removes the event. A filename prefix such as `99_` orders files only within the same folder. The report lists the original JSON line. For YAML conflicts it shows the filename.

If you edit the generated JSON by hand, leave the wizard open and select **Check saved event**. A mistake in `trigger.tags`, for example, gives the file and line. Checking leaves your file unchanged. Reopen it before making further changes in Studio.
