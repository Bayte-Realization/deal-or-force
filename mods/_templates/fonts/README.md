# Шрифты Deal or Force

Откройте [Мастерскую шрифтов](../../../docs/FONT_WORKSHOP_RU.html) в браузере. Добавьте локальные TTF или OTF. Первый файл назначается всему интерфейсу. Для карты и отдельных частей игры можно выбрать другие начертания. Скачайте ZIP, распакуйте в папку `mods`, включите мод в лаунчере и перезапустите лаунчер. На одном уровне должны оказаться `manifest.json` и папка `fonts`. Лаунчер читает распакованные моды.

### Один файл на всю игру

Скопируйте ваш файл в `fonts/Book.ttf`. Сохраните этот текст в `fonts/50_fonts.json`.

```json
{"fonts":{"*":"Book.ttf"}}
```

### Разные начертания

```json
{
  "fonts": {
    "*": "Book.ttf",
    "map.*": "Atlas.otf",
    "map.countries": { "file": "Heading.ttf", "scale": 1.1 },
    "map.rivers": "Italic.otf",
    "ui.numbers": "Ledger.ttf",
    "launcher.heading": "Heading.ttf"
  }
}
```

В одном файле сначала применяются общие правила, затем группы и точные имена. Поздние файлы и моды могут переопределять ранние. Для замены только одной подписи оставьте одну строку с её именем. У старых модов с единственной ролью `map.cities` шрифт городов наследуют регионы и реки. Отдельное правило для региона или реки отключает это наследование. Масштаб для карты можно задать без файла. Игра учитывает доступную ширину надписи.

| Группа | Имена после точки | Назначение |
|---|---|---|
| `ui.*` | `default`, `display`, `buttons`, `inputs`, `tooltips`, `numbers`, `charts` | Основной текст, заголовки, обычные кнопки, ввод, подсказки, табличные числа, графики |
| `shell.*` | `sans`, `serif`, `serif_semibold`, `serif_bold` | Списки, статьи, заголовки и выделения в оформленных панелях |
| `map.*` | `countries`, `cities`, `regions`, `rivers`, `movements`, `counters` | Страны, города, регионы, реки, движения и счётчики |
| `launcher.*` | `default`, `heading` | Текст и заголовки лаунчера |

У элемента с собственным оформлением приоритет есть у его роли. Например, кнопка с явным заголовочным шрифтом панели сохраняет его. В списках языков и отсутствующих символах действуют подстановки. Для кода в лаунчере оставлен моноширинный шрифт. Windows-лаунчер принимает локальные шрифты до 32 МиБ из папки мода. Относительные пути `Book.ttf` и `fonts/Book.ttf` равнозначны. Не включайте чужие файлы в публикуемый мод без права на их распространение.

### English

Use a folder mod with `manifest.json`, `fonts/50_fonts.json` and your licensed TTF or OTF files in `fonts/`. The examples above apply a single family or different faces by role. Enable the unpacked mod and restart the launcher. The game also accepts `system_families` as shown in the sample JSON. The launcher loads local files only. Check the right to redistribute any font before sharing it.
